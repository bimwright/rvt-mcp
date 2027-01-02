using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ModelContextProtocol.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;
using RvtMcp.Server.Memory;

namespace RvtMcp.Server
{
    internal static class RuntimeToolFilter
    {
        internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, RvtMcpConfig config, SessionContext session)
            => Register(mcp, config, session, null);

        internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, RvtMcpConfig config, SessionContext session,
            ResponseSpillWriter writer, AgentReportReminder reportReminder = null)
            => mcp.WithRequestFilters(filters => filters.AddCallToolFilter(next => async (request, ct) =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                // The toast names the agent. Track it per request on TargetCallContext so a concurrent
                // call, or one without client info, never inherits another call's client name.
                var clientName = request.Server?.ClientInfo?.Name;
                var normalizedClient = string.IsNullOrWhiteSpace(clientName) ? null : clientName;
                ToolGateway.ClientName = normalizedClient;
                // Pin the binding generation at call entry (spec §6.6/§8). When the
                // binding layer produced a §6.10 payload the tool result is replaced
                // with the target envelope — regardless of how the tool formatted it.
                var targetCtx = TargetCallContext.Begin();
                targetCtx.ClientName = normalizedClient;
                targetCtx.ClientNameResolved = true;
                targetCtx.McpServer = request.Server;
                targetCtx.CallToolParams = request.Params;
                targetCtx.Cancellation = ct;
                PromptRequestLogging.CurrentSessionId = request.Server?.SessionId ?? "stdio";
                try
                {
                    using (var capture = new ChangeCaptureContext())
                    {
                        CallToolResult result;
                        string rejectedArguments = null;
                        try
                        {
                            // BW-ARGS-001: innermost step, so a rejection takes the same result path as any tool error.
                            (result, rejectedArguments) = await ToolArgumentGuard.InvokeAsync(request, next, ct);
                        }
                        catch (InputRequiredException)
                        {
                            throw;
                        }
                        catch when (targetCtx.Payload != null)
                        {
                            // Even an uncaught TargetException leaves its payload on the
                            // context — surface the §6.10 envelope, not a bare exception.
                            result = TextResult(MetaTools.TargetEnvelope(targetCtx.Payload, targetCtx.Operation), failed: true);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException && GatewayFile.Replaced)
                        {
                            // A tool that needs a library this process can no longer load fails before its own error handling.
                            result = TextResult(new JObject { ["success"] = false, ["error"] = GatewayFile.Message }, failed: true);
                        }
                        if (targetCtx.PendingInputRequired != null)
                            throw targetCtx.PendingInputRequired;
                        if (targetCtx.Payload != null)
                            result = TextResult(MetaTools.TargetEnvelope(targetCtx.Payload, targetCtx.Operation), failed: true);
                        return Apply(request.Params, result, config, session, durationMs: clock.ElapsedMilliseconds,
                            changes: capture.Changes, history: capture.History, previousOperations: ToolGateway.PreviousOperations,
                            loggedArguments: rejectedArguments, writer: writer, reportReminder: reportReminder, reportCaptures: capture.ReportCaptures);
                    }
                }
                finally
                {
                    TargetCallContext.End(targetCtx);
                    RevitTaskContext.Current = null;
                    PromptRequestLogging.CurrentSessionId = null;
                }
            }));

        internal static CallToolResult Apply(CallToolRequestParams request, CallToolResult result,
            RvtMcpConfig config, SessionContext session = null, ResponseSpillWriter writer = null, long durationMs = 0,
            JObject changes = null, JObject history = null, PreviousOperationTracker previousOperations = null,
            string loggedArguments = null, AgentReportReminder reportReminder = null, JArray reportCaptures = null)
        {
            var name = request?.Name ?? "";
            var command = name.StartsWith("revit_", StringComparison.Ordinal) ? name.Substring(6) : name;
            // A rejected call logs its key-only payload instead of the raw arguments (BW-ARGS-001 A9).
            var arguments = loggedArguments ?? System.Text.Json.JsonSerializer.Serialize(request?.Arguments);
            var text = result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text;
            if (TargetCallContext.Current?.ActualTarget is JObject actualTarget)
            {
                JObject routed;
                try { routed = JObject.Parse(text ?? "{}"); }
                catch { routed = new JObject { ["result"] = text }; }
                SafetyResponseMetadata.Attach(routed, new JObject { ["_target"] = actualTarget });
                result = TextResult(routed, result.IsError == true);
                text = routed.ToString(Formatting.None);
            }
            JObject safety = null;
            try { safety = JObject.Parse(text ?? "{}"); } catch { }
            if (reportCaptures?.Count > 0)
            {
                safety = safety ?? new JObject();
                safety["_report_captures"] = reportCaptures.DeepClone();
                safety["_report_capture"] = reportCaptures.Last.DeepClone();
            }
            var failed = result.IsError == true || IsFailure(text, command);
            if (failed) result.IsError = true;
            var wire = Serialize(result);
            // Reserve room for the JSON-RPC envelope. Measurement includes JSON escaping,
            // content blocks, structured content and metadata, rather than only text length.
            // At the supported 1 KiB minimum, a fixed 512-byte reserve leaves too little
            // room for both safety receipts. Keep envelope headroom proportional there.
            var envelopeReserve = Math.Min(512, config.MaxResponseBytesOrDefault / 4);
            var limit = Math.Min(config.MaxResponseBytesOrDefault - envelopeReserve,
                config.EnableResponseGuardOrDefault ? config.ResponseBudgetBytesOrDefault : int.MaxValue);
            var bytes = Encoding.UTF8.GetByteCount(wire);
            if (bytes > limit || (config.EnableResponseGuardOrDefault && bytes >= config.ResponseWarnBytesOrDefault))
            {
                JToken data;
                try { data = JToken.Parse(text ?? "{}"); }
                catch { data = new JObject { ["message"] = text ?? "" }; }
                if (result.Content?.Count != 1 || result.Content[0] is not TextContentBlock)
                    data = JObject.Parse(wire);
                var effective = config.ToRuntimeOptions();
                // The guard sees the exact MCP result bytes; its emergency envelope must
                // also fit the transport, even when optional warnings are disabled.
                effective.MaxResponseBytes = Math.Max(1024, limit);
                effective.ResponseBudgetBytes = Math.Max(1024, limit);
                effective.ResponseStrongWarnBytes = Math.Min(config.ResponseStrongWarnBytesOrDefault, effective.ResponseBudgetBytes.Value);
                effective.ResponseWarnBytes = Math.Min(config.ResponseWarnBytesOrDefault, effective.ResponseStrongWarnBytes.Value);
                var envelope = ResponseEnvelopeGuard.Apply(command, arguments, new JObject
                {
                    ["success"] = !failed,
                    ["data"] = data,
                    ["error"] = failed ? text : null
                }, effective, writer, wire);
                if (!envelope.Value<bool>("success"))
                {
                    result = TextResult(new JObject { ["success"] = false, ["error"] = envelope["error"] }, true);
                }
                else
                {
                    var guarded = envelope["data"] as JObject ?? new JObject { ["result"] = envelope["data"] };
                    if (envelope["warning"] != null) guarded["_response_warning"] = envelope["warning"];
                    result = TextResult(guarded, failed);
                }
                if (Encoding.UTF8.GetByteCount(Serialize(result)) > limit)
                {
                    var guarded = envelope["data"] as JObject;
                    result = TextResult(new JObject
                    {
                        ["success"] = !failed && envelope.Value<bool>("success"),
                        ["mutation_applied"] = ToolReadPolicy.IsReadOnly(command) ? new JValue(false)
                            : guarded?["mutation_applied"] ?? JValue.CreateNull(),
                        ["response_compacted"] = true,
                        ["original_byte_count"] = guarded?["original_byte_count"] ?? new JValue(bytes),
                        ["path"] = guarded?["path"] ?? guarded?["output_path"] ?? guarded?["summary"]?["output_path"],
                        ["error"] = failed ? "Operation failed; oversized error detail omitted."
                            : envelope.Value<bool>("success") ? null : "RESPONSE_TOO_LARGE: narrow the request; do not repeat the same unscoped call."
                    }, failed || !envelope.Value<bool>("success"));
                    if (Encoding.UTF8.GetByteCount(Serialize(result)) > limit)
                    {
                        var minimal = JObject.Parse(((TextContentBlock)result.Content[0]).Text);
                        minimal.Remove("path");
                        minimal["note"] = "Detail omitted to fit the response cap. Inspect local spill storage; do not rerun the command.";
                        result = TextResult(minimal, result.IsError == true);
                    }
                }
            }
            changes = ChangeSummary.ForAgent(changes);
            if (changes != null || history != null)
            {
                JObject data;
                var currentText = result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text;
                try { data = JObject.Parse(currentText ?? "{}"); }
                catch { data = new JObject { [result.IsError == true ? "error" : "result"] = currentText }; }
                if (changes != null) data["_changes"] = changes;
                if (history != null) data["_history"] = history;
                result = TextResult(data, result.IsError == true);
                if (Encoding.UTF8.GetByteCount(Serialize(result)) > limit)
                {
                    if (changes != null) data["_changes"] = ChangeSummary.Omitted();
                    result = TextResult(data, result.IsError == true);
                    if (Encoding.UTF8.GetByteCount(Serialize(result)) > limit)
                        result = TextResult(new JObject
                        {
                            ["success"] = result.IsError != true,
                            ["response_compacted"] = true,
                            ["mutation_applied"] = JValue.CreateNull(),
                            ["_changes"] = changes == null ? null : ChangeSummary.Omitted(),
                            ["_history"] = history == null ? null : new JObject { ["status"] = history["status"], ["callId"] = history["callId"], ["modelKey"] = history["modelKey"], ["identityStatus"] = history["identityStatus"] }
                        }, result.IsError == true);
                }
            }
            if (safety?["_failure"] != null || safety?["_operation"] != null || safety?["_target"] != null || safety?["_script"] != null || safety?["_task"] != null || safety?["_report_capture"] != null)
            {
                JObject preserved;
                try { preserved = JObject.Parse(result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "{}"); }
                catch { preserved = new JObject { ["success"] = !failed }; }
                SafetyResponseMetadata.Attach(preserved, safety);
                if (safety["target"] != null) preserved["target"] = safety["target"].DeepClone();
                if (failed) { preserved["success"] = false; preserved["error"] = safety["error"] ?? preserved["error"]; }
                result = TextResult(preserved, failed || result.IsError == true);
                if (Encoding.UTF8.GetByteCount(Serialize(result)) > limit)
                {
                    preserved = new JObject { ["success"] = !failed, ["error"] = safety["error"], ["response_compacted"] = true };
                    SafetyResponseMetadata.Attach(preserved, safety, compact: true);
                    if (safety["target"] is JObject target)
                        preserved["target"] = new JObject { ["code"] = target["code"], ["sent"] = target["sent"],
                            ["outcome"] = target["outcome"], ["summaryTruncated"] = true };
                    if (history != null) preserved["_history"] = new JObject { ["status"] = history["status"], ["callId"] = history["callId"] };
                    if (changes != null) preserved["_changes"] = ChangeSummary.Omitted();
                    result = McpSafetyResponseCompactor.Fit(preserved, failed || result.IsError == true, limit);
                }
            }
            CarryOnceFields(result, safety, previousOperations, limit);
            RemindToReport(result, command, changes, reportReminder, limit);
            text = result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text;
            if (IsFailure(text, command)) result.IsError = true;
            var journalWritten = session?.TryRecordCall(command, arguments, result.IsError != true, durationMs,
                error: result.IsError == true ? text : null, resultJson: text, changes: changes,
                rejectedArguments: loggedArguments, metadataReceipt: safety?["_script"] != null ? safety : null);
            if (journalWritten == false)
            {
                JObject final;
                try { final = JObject.Parse(text ?? "{}"); } catch { final = null; }
                if (final?["_script"] is JObject script)
                {
                    script["telemetry_status"] = "write_failed";
                    result = McpSafetyResponseCompactor.Fit(final, result.IsError == true, limit);
                }
            }
            var transportLimit = config.MaxResponseBytesOrDefault - envelopeReserve;
            AttachCaptureImage(command, result, transportLimit,
                includeImage: WantsCaptureImage(request), captureRoots: config.CaptureRootsOrEmpty);
            AttachReportImage(command, request, result, transportLimit,
                includeImage: WantsCaptureImage(request), dataRootOverride: ReportTools.DataRootOverrideForTests);
            return result;
        }

        private static bool HasAttachmentIdArgument(CallToolRequestParams request)
        {
            if (request?.Arguments == null) return false;
            if (!request.Arguments.TryGetValue("attachment_id", out var value)) return false;
            return value.ValueKind == System.Text.Json.JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString());
        }

        private static bool WantsCaptureImage(CallToolRequestParams request)
        {
            if (request?.Arguments == null) return true;
            if (!request.Arguments.TryGetValue("include_image", out var value)) return true;
            if (value.ValueKind == System.Text.Json.JsonValueKind.False) return false;
            if (value.ValueKind == System.Text.Json.JsonValueKind.String
                && bool.TryParse(value.GetString(), out var parsed))
                return parsed;
            return true;
        }

        // A capture also goes back as an MCP image block, so an agent that cannot open the gateway's local files
        // (a remote client, a sandboxed one) still sees the view. It is added last because the guards above rebuild
        // the result as one text block, and only within the transport cap; otherwise the text says why it is missing.
        internal static void AttachCaptureImage(string command, CallToolResult result, int limit,
            bool includeImage = true, IReadOnlyList<string> captureRoots = null)
        {
            if ((command != "capture_view_image" && command != "preview_changes") || result.IsError == true || !includeImage) return;
            var block = result.Content?.OfType<TextContentBlock>().FirstOrDefault();
            JObject data;
            try { data = JObject.Parse(block?.Text ?? ""); } catch (JsonException) { return; }
            if (command == "capture_view_image")
            {
                AttachSavedImage(result, block, data, data, limit, captureRoots);
                return;
            }

            // Most useful first, in case they do not all fit. Image blocks carry no name, so the text lists their order.
            var attached = new JArray();
            foreach (var name in new[] { "after", "diff", "before" })
                if (data["images"]?[name] is JObject image
                    && AttachSavedImage(result, block, data, image, limit - InlineImagesReserve, captureRoots))
                    attached.Add(name);
            data["inline_images"] = attached;
            TrySetText(result, block, data, limit);
        }

        private const int InlineImagesReserve = 128;
        private const int ReportImageOverheadReserve = 256;

        internal static void AttachReportImage(string command, CallToolRequestParams request, CallToolResult result, int limit,
            bool includeImage = true, string dataRootOverride = null)
        {
            if (command != "get_report" || result.IsError == true || !includeImage || !HasAttachmentIdArgument(request)) return;
            AttachReportImage(command, result, limit, includeImage, dataRootOverride);
        }

        // Attaches one verified ImageContentBlock for revit_get_report(report_id, attachment_id) within the
        // transport cap (BW-REPORT-002 RV-MCP / FC-RSP-05). Oversized or unavailable files stay text-only with an
        // explicit image_delivery receipt so the agent can retry with variant="thumbnail" without failing the call.
        internal static void AttachReportImage(string command, CallToolResult result, int limit,
            bool includeImage = true, string dataRootOverride = null)
        {
            if (command != "get_report" || result.IsError == true || !includeImage) return;
            var block = result.Content?.OfType<TextContentBlock>().FirstOrDefault();
            JObject data;
            try { data = JObject.Parse(block?.Text ?? ""); } catch (JsonException) { return; }
            if (string.IsNullOrWhiteSpace(data.Value<string>("attachment_id"))) return;

            var status = data.Value<string>("status");
            var variant = data.Value<string>("variant") ?? "full";
            var savedPath = data.Value<string>("saved_path");
            var expectedSha = data.Value<string>("expected_sha256") ?? data.Value<string>("sha256");
            var mimeType = data.Value<string>("mime_type");
            var metadataByteSize = data.Value<long?>("byte_size");
            var thumbnailAvailable = data.Value<bool?>("thumbnail_available") == true;

            if (!string.Equals(status, "available", StringComparison.OrdinalIgnoreCase))
            {
                var unavailableReason = string.Equals(status, "pruned", StringComparison.OrdinalIgnoreCase) ? "pruned"
                    : string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase) ? "expired"
                    : "missing";
                SetReportImageDeliveryFailure(result, block, data, limit, unavailableReason, variant,
                    byteSize: metadataByteSize, maxInlineBytes: null, savedPath: null, thumbnailAvailable: thumbnailAvailable);
                return;
            }

            if (string.IsNullOrWhiteSpace(savedPath)
                || (!string.Equals(mimeType, "image/png", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(mimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
                || !ReportAttachmentLimits.IsValidSha256(expectedSha?.Trim()))
            {
                SetReportImageDeliveryFailure(result, block, data, limit, "invalid_metadata", variant,
                    byteSize: metadataByteSize, maxInlineBytes: null, savedPath: null, thumbnailAvailable: thumbnailAvailable);
                return;
            }

            var trustedMediaRoot = new ReportMediaStore(dataRootOverride).MediaRoot;
            var textOnlyBytes = Encoding.UTF8.GetByteCount(Serialize(result));
            var rawCap = Math.Max(0, ((limit - textOnlyBytes) / 4) * 3);
            var maxInlineBytes = Math.Max(0, ((limit - textOnlyBytes - ReportImageOverheadReserve) / 4) * 3);

            if (rawCap <= 0)
            {
                var pathFailure = CheckReportMediaPathOutsideRootOrReparse(savedPath, trustedMediaRoot);
                if (pathFailure != null)
                {
                    SetReportImageDeliveryFailure(result, block, data, limit, pathFailure, variant,
                        byteSize: metadataByteSize, maxInlineBytes: null, savedPath: null, thumbnailAvailable: thumbnailAvailable);
                    return;
                }
                SetReportImageDeliveryFailure(result, block, data, limit, "exceeds_response_cap", variant,
                    byteSize: metadataByteSize, maxInlineBytes: 0, savedPath: savedPath, thumbnailAvailable: thumbnailAvailable);
                return;
            }

            if (!ReportMediaStore.TryReadBoundedBytes(savedPath, trustedMediaRoot, rawCap, out var bytes, out var readError))
            {
                if (string.Equals(readError, "too_large", StringComparison.Ordinal))
                {
                    SetReportImageDeliveryFailure(result, block, data, limit, "exceeds_response_cap", variant,
                        byteSize: metadataByteSize, maxInlineBytes: maxInlineBytes, savedPath: savedPath, thumbnailAvailable: thumbnailAvailable);
                    return;
                }

                var failureReason = string.Equals(readError, "reparse_point", StringComparison.Ordinal) ? "reparse_point"
                    : string.Equals(readError, "outside_root", StringComparison.Ordinal) ? "outside_root"
                    : !File.Exists(savedPath) ? "missing"
                    : "read_failed";
                SetReportImageDeliveryFailure(result, block, data, limit, failureReason, variant,
                    byteSize: metadataByteSize, maxInlineBytes: null, savedPath: null, thumbnailAvailable: thumbnailAvailable);
                return;
            }

            if (bytes == null || bytes.Length == 0)
            {
                SetReportImageDeliveryFailure(result, block, data, limit, "empty_file", variant,
                    byteSize: 0, maxInlineBytes: null, savedPath: null, thumbnailAvailable: thumbnailAvailable);
                return;
            }

            var actualSha = ReportMediaStore.ComputeSha256Hex(bytes);
            if (!string.Equals(actualSha, expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                SetReportImageDeliveryFailure(result, block, data, limit, "sha256_mismatch", variant,
                    byteSize: bytes.Length, maxInlineBytes: null, savedPath: null, thumbnailAvailable: thumbnailAvailable);
                return;
            }

            if (!ReportAttachmentLimits.TryInspectImageHeader(bytes, out _, out var detectedMime, out _, out _, out _)
                || !string.Equals(detectedMime, mimeType, StringComparison.OrdinalIgnoreCase))
            {
                SetReportImageDeliveryFailure(result, block, data, limit, "mime_mismatch", variant,
                    byteSize: bytes.Length, maxInlineBytes: null, savedPath: null, thumbnailAvailable: thumbnailAvailable);
                return;
            }

            var beforeText = block.Text;
            var textOnlyContent = result.Content;
            data["image_delivery"] = new JObject
            {
                ["attached"] = true,
                ["variant"] = variant,
                ["byte_size"] = bytes.Length,
                ["sha256"] = actualSha
            };
            block.Text = data.ToString(Formatting.None);
            result.Content = textOnlyContent.Append(ImageContentBlock.FromBytes(bytes, detectedMime)).ToList();
            if (Encoding.UTF8.GetByteCount(Serialize(result)) <= limit) return;

            result.Content = textOnlyContent;
            block.Text = beforeText;
            SetReportImageDeliveryFailure(result, block, data, limit, "exceeds_response_cap", variant,
                byteSize: bytes.Length, maxInlineBytes: maxInlineBytes, savedPath: savedPath, thumbnailAvailable: thumbnailAvailable);
        }

        private static string CheckReportMediaPathOutsideRootOrReparse(string path, string trustedMediaRoot)
        {
            var adsOrReparse = ExportPathPolicy.ValidateNoAdsOrReparsePoint(path, "path");
            if (adsOrReparse != null)
            {
                return adsOrReparse.IndexOf("reparse", StringComparison.OrdinalIgnoreCase) >= 0
                    || adsOrReparse.IndexOf("symbolic link", StringComparison.OrdinalIgnoreCase) >= 0
                    || adsOrReparse.IndexOf("junction", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "reparse_point"
                    : "outside_root";
            }
            try
            {
                var canonicalRoot = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(trustedMediaRoot));
                var canonicalPath = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(path));
                return PathAllowlist.IsUnderRoot(canonicalPath, canonicalRoot) ? null : "outside_root";
            }
            catch
            {
                return "outside_root";
            }
        }

        private static void SetReportImageDeliveryFailure(CallToolResult result, TextContentBlock block, JObject data, int limit,
            string reason, string variant, long? byteSize, int? maxInlineBytes, string savedPath, bool thumbnailAvailable)
        {
            var delivery = new JObject
            {
                ["attached"] = false,
                ["reason"] = reason,
                ["variant"] = variant,
                ["thumbnail_available"] = thumbnailAvailable
            };
            if (byteSize.HasValue) delivery["byte_size"] = byteSize.Value;
            if (maxInlineBytes.HasValue) delivery["max_inline_bytes"] = maxInlineBytes.Value;
            if (!string.IsNullOrEmpty(savedPath)) delivery["saved_path"] = savedPath;
            data["image_delivery"] = delivery;
            if (TrySetText(result, block, data, limit)) return;

            // If a tight test cap cannot even hold saved_path in image_delivery, drop saved_path and retry.
            delivery.Remove("saved_path");
            TrySetText(result, block, data, limit);
        }

        // image holds saved_path and sha256, and receives the reason when the file is not attached. It is data itself or a part of it.
        private static bool AttachSavedImage(CallToolResult result, TextContentBlock block, JObject data, JObject image, int limit,
            IReadOnlyList<string> captureRoots)
        {
            var path = image.Value<string>("saved_path");
            var mimeType = Path.GetExtension(path ?? "").ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => null
            };
            if (mimeType == null) return false;

            var roots = captureRoots ?? CaptureOutputPath.ConfiguredRoots();
            if (CaptureOutputPath.Validate(path, roots) != null)
            {
                image["image"] = "Not attached: saved_path is outside allowed capture folders or uses a link. Open saved_path instead.";
                TrySetText(result, block, data, limit);
                return false;
            }

            var textOnlyBytes = Encoding.UTF8.GetByteCount(Serialize(result));
            var maxRawBytes = Math.Max(0, ((limit - textOnlyBytes) / 4) * 3);
            byte[] bytes;
            long overCapBytes = -1;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.CanSeek)
                {
                    if (stream.Length <= 0)
                    {
                        image["image"] = "Not attached: the saved file is empty. Open saved_path instead.";
                        TrySetText(result, block, data, limit);
                        return false;
                    }
                    if (stream.Length > maxRawBytes)
                    {
                        overCapBytes = stream.Length;
                        bytes = null;
                    }
                    else
                    {
                        bytes = ReadBounded(stream, maxRawBytes, out overCapBytes);
                    }
                }
                else
                {
                    bytes = ReadBounded(stream, maxRawBytes, out overCapBytes);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                image["image"] = "Not attached: the saved file could not be read. Open saved_path instead.";
                TrySetText(result, block, data, limit);
                return false;
            }

            if (bytes == null)
            {
                image["image"] = $"Not attached: {overCapBytes} bytes exceeds the response cap. Capture again with a smaller pixel_size or image_format='jpeg', or open saved_path.";
                TrySetText(result, block, data, limit);
                return false;
            }
            if (bytes.Length == 0)
            {
                image["image"] = "Not attached: the saved file is empty. Open saved_path instead.";
                TrySetText(result, block, data, limit);
                return false;
            }

            var expectedSha = image.Value<string>("sha256");
            if (!string.IsNullOrWhiteSpace(expectedSha))
            {
                var actualSha = Convert.ToHexString(SHA256.HashData(bytes));
                if (!string.Equals(actualSha, expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    image["image"] = "Not attached: the saved file changed after capture (checksum mismatch). Capture again or open saved_path.";
                    TrySetText(result, block, data, limit);
                    return false;
                }
            }

            var withImage = result.Content.Append(ImageContentBlock.FromBytes(bytes, mimeType)).ToList();
            var textOnly = result.Content;
            result.Content = withImage;
            if (Encoding.UTF8.GetByteCount(Serialize(result)) <= limit) return true;
            result.Content = textOnly;
            image["image"] = $"Not attached: {bytes.Length} bytes exceeds the response cap. Capture again with a smaller pixel_size or image_format='jpeg', or open saved_path.";
            TrySetText(result, block, data, limit);
            return false;
        }

        private static byte[] ReadBounded(Stream stream, int maxBytes, out long exceededBytes)
        {
            exceededBytes = -1;
            using var ms = new MemoryStream(Math.Min(maxBytes, 65536));
            var buffer = new byte[Math.Min(Math.Max(maxBytes, 1), 81920)];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (ms.Length + read > maxBytes)
                {
                    exceededBytes = ms.Length + read;
                    return null;
                }
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }

        // Reported once, so they are added last, to the response the agent receives: dialogs the user handled (the
        // add-in has already let go of them), operations that finished after their pending receipt, and dialog answers
        // dropped by a target or document change. A plain-text response carries none of them. An item that does not fit
        // waits for the next response.
        private static void CarryOnceFields(CallToolResult result, JObject original, PreviousOperationTracker previousOperations, int limit)
        {
            var block = result.Content?.OfType<TextContentBlock>().FirstOrDefault();
            JObject data;
            try { data = JObject.Parse(block?.Text ?? ""); } catch (JsonException) { return; }
            var userDialogs = original?["_userDialogs"] as JObject ?? (original?["data"] as JObject)?["_userDialogs"] as JObject;
            if (userDialogs != null && data["_userDialogs"] == null)
            {
                data["_userDialogs"] = userDialogs.DeepClone();
                if (!TrySetText(result, block, data, limit)) data.Remove("_userDialogs");
            }
            var taken = previousOperations?.Attach(data);
            if (taken?.Count > 0 && !TrySetText(result, block, data, limit)) previousOperations.Return(taken);
            // Production responses only: tests that pass no tracker do not drain the gateway's notice.
            var notice = previousOperations == null ? null : ToolGateway.TakeDialogAnswerNotice();
            if (notice != null)
            {
                data = JObject.Parse(block.Text); // drop fields above that did not fit
                data["_dialogAnswers"] = notice;
                if (!TrySetText(result, block, data, limit)) { data.Remove("_dialogAnswers"); ToolGateway.ReturnDialogAnswerNotice(notice); }
            }
        }

        // Until a report is sent, every response that changed the model asks for one, and a check's first answer asks
        // when it found something; a sent report starts the next job. A plain-text response, or one with no room left,
        // leaves the reminder for the next response.
        private static void RemindToReport(CallToolResult result, string command, JObject changes, AgentReportReminder reminder, int limit)
        {
            if (reminder == null) return;
            if (command == "report_task_result")
            {
                if (result.IsError != true) reminder.Reported();
                return;
            }
            var reminderText = reminder.For(command, changes, result.IsError == true);
            if (reminderText == null) return;
            var block = result.Content?.OfType<TextContentBlock>().FirstOrDefault();
            JObject data;
            try { data = JObject.Parse(block?.Text ?? ""); } catch (JsonException) { return; }
            data["_report"] = reminderText;
            if (TrySetText(result, block, data, limit)) reminder.Reminded(reminderText);
        }

        private static bool TrySetText(CallToolResult result, TextContentBlock block, JObject data, int limit)
        {
            var before = block.Text;
            block.Text = data.ToString(Formatting.None);
            if (Encoding.UTF8.GetByteCount(Serialize(result)) <= limit) return true;
            block.Text = before;
            return false;
        }

        internal static bool IsFailure(string text, string command = null)
        {
            if (text?.TrimStart().StartsWith("Error:", StringComparison.OrdinalIgnoreCase) == true) return true;
            try
            {
                var obj = JObject.Parse(text ?? "{}");
                return ToolGateway.IsFailureOrPending(obj)
                    // A successful binding change is distinct from its unsuccessful probe.
                    || (command == "switch_target" && obj.Value<bool?>("verified") == false && obj.Value<string>("verifyError") != null)
                    || ResponseSizePolicyCatalog.GetOperationError(command, obj) != null;
            }
            catch { return false; }
        }

        internal static string Serialize(CallToolResult result) => System.Text.Json.JsonSerializer.Serialize(
            result, ModelContextProtocol.McpJsonUtilities.DefaultOptions);

        private static CallToolResult TextResult(JObject data, bool failed) => new CallToolResult
        {
            Content = new[] { new TextContentBlock { Text = data.ToString(Formatting.None) } },
            IsError = failed
        };
    }
}
