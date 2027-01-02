using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Bimwright.Targeting;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Handlers;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("meta")]
    public class MetaTools
    {
        [McpServerTool(Name = "revit_get_document_state", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Inspect the active or all open documents, including project display units (Metric/Imperial and per-spec FormatOptions), file version, backup and checkpoint state and the save policy. Use before saving or checking for unsaved changes. Works at Revit Home with no document. Example: revit_get_document_state(scope=\"active\").")]
        public static async Task<string> GetDocumentState([System.ComponentModel.Description("active (default) or all; all excludes documents loaded only as Revit links.")] string scope = "active")
            => await ToolGateway.CallAsync("get_document_state", new { scope });

        [McpServerTool(Name = "revit_list_recent_models", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "List up to 50 recent model paths from this Revit's Revit.ini, most recent first, even without an open document. " +
            "Confirm the intended absolute path before calling revit_open_model.")]
        public static async Task<string> ListRecentModels()
            => await ToolGateway.CallAsync("list_recent_models");

        [McpServerTool(Name = "revit_open_model", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description(
            "Open a confirmed absolute path on the Revit machine, including when no document is open; older files may upgrade in memory, reaching disk only if saved. " +
            "Workshared models create a new local from central under Revit.ini ProjectPath, may rename an existing safe local aside, and refuse unknown/unsafe headers; activate=false opens in background, timeout_seconds is 1-900 (default 600), and a timeout must not be retried blindly.")]
        public static async Task<string> OpenModel(string path, bool activate = true, bool audit = false, string worksets = null, int timeout_seconds = 600)
        {
            var blocked = ServerState.BlockIfReadOnly("open_model");
            if (blocked != null) return blocked;

            var timeoutError = ToolGateway.ValidateTimeoutSeconds(timeout_seconds);
            if (timeoutError != null) return timeoutError;

            return await ToolGateway.CallAsync("open_model", new { path, activate, audit, worksets }, timeout_seconds);
        }

        [McpServerTool(Name = "revit_show_message", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Show a Revit TaskDialog. Message echo is off by default; opt in with echoMessage and cap it with maxEchoChars.")]
        public static async Task<string> ShowMessage(string message = null, string title = null, bool echoMessage = false, int maxEchoChars = 1024)
        {
            try
            {
                var parameters = new { message, title, echo_message = echoMessage, max_echo_chars = maxEchoChars };
                var result = await ToolGateway.SendToRevit("show_message", parameters);
                return JsonConvert.SerializeObject(result);
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        /// <summary>§6.9 binding block shared by get_current_target and switch_target.</summary>
        internal static JObject BindingJson(BindingSnapshot snap, IReadOnlyList<TargetCandidate> live)
        {
            var record = snap.Record;
            var windowTitle = record != null
                ? live.FirstOrDefault(c => c.Pid == record.Pid)?.WindowTitle
                : null;
            return new JObject
            {
                ["selector"] = snap.Selector.Canonical,
                ["binding"] = snap.State == BindingState.None || record == null
                    ? "none"
                    : record.Kind == BindingKind.Explicit ? "explicit" : "implicit",
                ["binding_state"] = snap.State switch
                {
                    BindingState.Bound => "bound",
                    BindingState.Lost => "lost",
                    _ => "none",
                },
                ["generation"] = snap.Generation,
                ["bound_target_id"] = record?.TargetId,
                ["bound_pid"] = record != null ? (JToken)record.Pid : JValue.CreateNull(),
                ["bound_host_year"] = record != null ? (JToken)record.HostYear : JValue.CreateNull(),
                ["identity_verified"] = record?.IdentityVerified ?? false,
                ["window_title"] = windowTitle != null ? (JToken)windowTitle : JValue.CreateNull(),
                ["next_target_id"] = (JToken)RevitTargetBinding.NextTargetId(live) ?? JValue.CreateNull(),
                ["confirmation_required"] = snap.ConfirmationRequired,
                ["selection_confirmed"] = record?.SelectionConfirmed ?? false,
                ["confirmed_document_id"] = record?.DocumentId,
                ["expected_document_id"] = record?.ExpectedDocumentId,
                ["last_switch"] = snap.LastSwitch != null
                    ? new JObject
                    {
                        ["from"] = snap.LastSwitch.From,
                        ["to"] = snap.LastSwitch.To,
                        ["at_utc"] = snap.LastSwitch.AtUtc.ToString("o")
                    }
                    : JValue.CreateNull()
            };
        }

        /// <summary>FC-TGT-01: a failed verification put back the state from before the switch.</summary>
        private static string SelectionUnchanged(BindingSnapshot before)
        {
            var record = before.Record;
            if (before.State != BindingState.Bound || record == null)
                return $"The selection is unchanged: no Revit instance is selected (selector {before.Selector.Canonical}).";
            return $"The selection is unchanged: this session still uses {record.TargetId}" +
                (string.IsNullOrEmpty(record.DocumentId) ? "." : $" with confirmed document {record.DocumentId}.");
        }

        /// <summary>§6.10 rvt envelope around a target payload: {success:false, error:"CODE: …", target:{…}}.</summary>
        internal static JObject TargetEnvelope(TargetPayload payload, JObject operation = null, bool? discoveryEmpty = null)
        {
            var json = payload.ToJson();
            var message = payload.Message;
            if (ServerState.IsReadOnly &&
                (payload.RecommendedNextTool == "revit_switch_target"
                 || payload.NextStep.Contains("revit_switch_target")
                 || message.Contains("revit_switch_target")))
            {
                json["recommended_next_tool"] = "revit_list_available_targets";
                json["next_step"] = ServerState.ReadOnlyTargetGuidance;
                if (message.Contains("revit_switch_target"))
                    message = TargetPayload.CodeName(payload.Code) + ": " + ServerState.ReadOnlyTargetGuidance;
            }
            FillWindowTitles(json);
            if (payload.Code == TargetCode.ClientSandboxed)
            {
                var sandbox = ClientSandbox.ForPipeAccessDenied();
                json["sandbox"] = ClientSandboxGuidance.SandboxJson(sandbox.Detected ? sandbox : ClientSandbox.LowIntegrityResult);
            }
            else if (ClientSandboxGuidance.Replaces(payload, discoveryEmpty))
            {
                // FC-TGT-07: inside the client's AppContainer, NO_TARGET is reported as CLIENT_SANDBOXED.
                json["code"] = ClientSandboxGuidance.Code;
                json["recommended_next_tool"] = JValue.CreateNull();
                json["next_step"] = ClientSandboxGuidance.NextStep;
                json["sandbox"] = ClientSandboxGuidance.SandboxJson(ClientSandbox.Current);
                message = ClientSandboxGuidance.Message;
            }
            var envelope = new JObject
            {
                ["success"] = false,
                ["error"] = message,
                ["target"] = json
            };
            if (operation != null) envelope["_operation"] = operation.DeepClone();
            return envelope;
        }

        /// <summary>
        /// The connect path scans without window titles (probe skips MainWindowTitle);
        /// fill them here from the live process so error payloads still carry
        /// <c>window_title</c> for agent disambiguation (§6.9).
        /// </summary>
        internal static void FillWindowTitles(JObject targetJson)
        {
            Fill(targetJson["previous"] as JObject);
            Fill(targetJson["current"] as JObject);
            if (targetJson["candidates"] is JArray candidates)
                foreach (var c in candidates.OfType<JObject>()) Fill(c);

            static void Fill(JObject o)
            {
                if (o == null || o["window_title"] != null || o["pid"] is not JValue pidTok) return;
                var title = RevitTargetBinding.WindowTitle(pidTok.Value<int>());
                if (title != null) o["window_title"] = title;
            }
        }

        /// <summary>The update this process still reports as available is already on disk: only a restart is missing.</summary>
        private static void AttachGatewayRestart(JObject json)
        {
            json["update_available"] = JValue.CreateNull();
            json["gateway_restart_required"] = GatewayFile.Message;
        }

        [McpServerTool(Name = "revit_list_available_targets", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "List discovered live Revit instances with pid, window_title, target identity and connection state. " +
            "Identify the intended PID; multiple instances may share a year. Use revit_switch_target in writable sessions; in --read-only, set --target pid:<n> at gateway startup and restart it to change the target.")]
        public static string ListAvailableTargets()
        {
            try
            {
                var dir = AuthToken.DiscoveryDir();
                var scan = RevitTargetBinding.Scan();
                var snap = RevitTargetBinding.Snapshot();
                var connectedId = ToolGateway.ConnectedTargetId;
                var targets = scan.Live.Select(c => new
                {
                    year = c.HostYear.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    transport = c.Descriptor.Transport,
                    port = c.Descriptor.Transport == "tcp" ? c.Descriptor.Port : null,
                    pipe_name = c.Descriptor.Transport == "pipe" ? c.Descriptor.PipeName : null,
                    pid = c.Pid,
                    discovery_file = Path.Combine(dir, c.Descriptor.FileName),
                    is_currently_connected = string.Equals(c.TargetId, connectedId, StringComparison.OrdinalIgnoreCase),
                    target_id = c.TargetId,
                    host_year = c.HostYear,
                    process_start_utc = c.ObservedStartUtc?.ToString("o"),
                    identity_verified = c.IdentityVerified,
                    source = c.Descriptor.Source == DescriptorSource.PerInstance ? "per_instance" : "legacy",
                    is_current = snap.Record != null && string.Equals(snap.Record.TargetId, c.TargetId, StringComparison.OrdinalIgnoreCase),
                    window_title = c.WindowTitle
                }).ToArray();
                var sandbox = targets.Length == 0 ? ClientSandbox.Current : ClientSandboxResult.NotDetected;
                var listing = new
                {
                    discovery_dir = dir,
                    count = targets.Length,
                    targets,
                    note = targets.Length == 0
                        ? sandbox.Detected ? ClientSandboxGuidance.Message
                        : "No revit-*.json descriptors found. Start Revit and ensure the rvt-mcp plugin is loaded (Add-Ins ribbon)."
                        : ServerState.IsReadOnly ? ServerState.ReadOnlyTargetGuidance
                        : "Pin an instance with revit_switch_target — 'version' accepts a 4-digit year, 'pid:<n>' or 'id:<target_id>'. When several instances share a year, always pin with pid:<n>.",
                    update_available = UpdateStatus.ForStatusResult()
                };
                var restart = GatewayFile.Replaced;
                if (!sandbox.Detected && !restart) return JsonConvert.SerializeObject(listing, Formatting.Indented);
                // FC-TGT-07: same success shape, plus why nothing can be discovered here.
                var json = JObject.Parse(JsonConvert.SerializeObject(listing));
                if (sandbox.Detected) json["sandbox"] = ClientSandboxGuidance.SandboxJson(sandbox);
                if (restart) AttachGatewayRestart(json);
                return json.ToString(Formatting.Indented);
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool(Name = "revit_get_current_target", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Read the next command's Revit binding, connected pid, generation and confirmation state. " +
            "Before writes, select and verify the intended instance/document with revit_switch_target. In --read-only, choose --target pid:<n> at gateway startup; restart it to change the binding.")]
        public static string GetCurrentTarget()
        {
            try
            {
                var snap = RevitTargetBinding.Snapshot();
                var live = RevitTargetBinding.Scan().Live;
                var block = BindingJson(snap, live);
                block["pinned_target"] = snap.Selector.Canonical;
                block["currently_connected_year"] = ToolGateway.ConnectedTargetId != null
                    ? ToolGateway.CurrentRevitVersion
                    : null;
                block["currently_connected_pid"] = ToolGateway.ConnectedPid;
                block["discovery_dir"] = AuthToken.DiscoveryDir();
                block["update_available"] = UpdateStatus.ForStatusResult() is { } upd
                    ? JToken.FromObject(upd)
                    : JValue.CreateNull();
                if (GatewayFile.Replaced) AttachGatewayRestart(block);
                return JsonConvert.SerializeObject(block, Formatting.Indented);
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool(Name = "revit_switch_target", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description(
            "Pin an instance listed by revit_list_available_targets using pid:<n>, id:revit-<year>-<pid>, auto or a calendar year (never R-codes); verify=true confirms the document for writes. " +
            "Switching closes the old connection and may interrupt in-flight calls; rebind=true leaves a live confirmed target, expectedDocumentId checks identity, and verify=false permits open_model but requires re-verification before model writes. Subagents must never switch or rebind the parent's target. Example: {version: \"pid:1234\"}.")]
        public static async Task<string> SwitchTarget(string version, bool verify = true, bool rebind = false, string expectedDocumentId = null)
        {
            var blocked = ServerState.BlockIfReadOnly("switch_target");
            if (blocked != null) return blocked;
            try
            {
                // Parse the selector first — an invalid one changes nothing (§6.8).
                if (!SelectorParser.TryParse(HostProduct.Revit, version, out var selector, out var selError, out var selMessage))
                {
                    var payload = TargetPayload.InvalidSelector(HostProduct.Revit, version,
                        selError == SelectorError.RCode
                            ? "Invalid version format '" + version + "'. v0.5+ uses 4-digit calendar years, NOT R-codes. " +
                              "Translate: R22=2022, R23=2023, R24=2024, R25=2025, R26=2026, R27=2027. " +
                              "BEFORE calling this tool again, call revit_list_available_targets to see exactly which instances are running on this machine (pid, window_title). " +
                              "Do not guess."
                            : "Invalid version '" + version + "'. Allowed: auto | 2022..2027 | pid:<n> | id:revit-<year>-<pid>. " +
                              (selMessage != null ? "(" + selMessage + ") " : "") +
                              "Call revit_list_available_targets first to see which instances are actually running on this machine.");
                    var invalidEnv = TargetEnvelope(payload);
                    invalidEnv["ok"] = false;
                    invalidEnv["allowed_versions"] = new JArray(AuthToken.AllVersions);
                    invalidEnv["recommended_next_tool"] = "revit_list_available_targets";
                    return JsonConvert.SerializeObject(invalidEnv, Formatting.Indented);
                }

                var live = RevitTargetBinding.Scan().Live;
                var result = ToolGateway.SwitchBinding(selector, live, out var snapBefore, out var interruptedInFlight, rebind, expectedDocumentId);
                if (!result.Ok)
                {
                    var failEnv = TargetEnvelope(result.Failure, discoveryEmpty: live.Count == 0);
                    failEnv["ok"] = false;
                    failEnv["allowed_versions"] = new JArray(AuthToken.AllVersions);
                    failEnv["recommended_next_tool"] = failEnv["target"]?["recommended_next_tool"]?.DeepClone() ?? JValue.CreateNull();
                    return JsonConvert.SerializeObject(failEnv, Formatting.Indented);
                }

                // This call's pinned generation follows the binding it just established,
                // so the verify probe below is sent under the new generation.
                var callCtx = TargetCallContext.Current;
                if (callCtx != null) callCtx.PinnedGeneration = RevitTargetBinding.Snapshot().Generation;

                var previous = result.Previous != null
                    ? (JToken)new JObject { ["target_id"] = result.Previous.TargetId, ["pid"] = result.Previous.Pid }
                    : JValue.CreateNull();
                var previousTarget = snapBefore.Record?.HostYear.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "auto";
                var newTarget = result.Current?.HostYear.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "auto";

                if (!verify)
                {
                    var unverified = JObject.FromObject(new
                    {
                        ok = true,
                        previous,
                        binding = BindingJson(RevitTargetBinding.Snapshot(), live),
                        verified = false,
                        previousTarget,
                        newTarget,
                        note = "Target updated. Next tool call will connect to new target."
                    });
                    AttachInterruptedInFlightWarning(unverified, interruptedInFlight);
                    return JsonConvert.SerializeObject(unverified, Formatting.Indented);
                }

                try
                {
                    var probe = await ToolGateway.SendToRevit("get_current_view_info", requireWriteCapabilities: true);
                    var stamp = probe["_target"] as JObject;
                    var expectedDocument = result.Current.ExpectedDocumentId;
                    var verified = !ToolGateway.IsFailureOrPending(probe)
                        && (expectedDocument == null || stamp?.Value<string>("document_id") == expectedDocument)
                        && ToolGateway.ConfirmDocument(result.Current.Generation, stamp);
                    var restored = !verified && ToolGateway.RestoreAfterFailedVerification(snapBefore, result.Current.Generation);
                    var verification = JObject.FromObject(new
                    {
                        ok = verified,
                        previous,
                        binding = BindingJson(RevitTargetBinding.Snapshot(), live),
                        verified,
                        restored_previous = restored,
                        document = verified ? stamp : null,
                        activeView = verified ? probe.Value<string>("viewName") : null,
                        previousTarget,
                        newTarget
                    });
                    if (!verified)
                    {
                        var activeDocument = stamp?.Value<string>("document_id");
                        var verifyError = probe["error"] ?? (expectedDocument != null && !string.IsNullOrEmpty(activeDocument) && activeDocument != expectedDocument
                            ? $"DOCUMENT_CHANGED: the active document {stamp.Value<string>("document_title")} ({activeDocument}) does not match the confirmed or expected document {expectedDocument}. Review it and provide expectedDocumentId or rebind=true to confirm a different document. No model write was sent."
                            : "DOCUMENT_UNCONFIRMED: the selected instance's active document could not be verified. Open the intended model and call revit_switch_target(verify=true) again.");
                        verification["verifyError"] = restored && verifyError.Type == JTokenType.String
                            ? verifyError.Value<string>() + " " + SelectionUnchanged(snapBefore)
                            : verifyError;
                        SafetyResponseMetadata.Attach(verification, probe);
                    }
                    // The probe is a real Revit call: what it reports once (dialogs the user handled,
                    // operations that finished after their receipt) must reach the agent through this response.
                    ToolGateway.CarryOnce(probe, verification);
                    AttachInterruptedInFlightWarning(verification, interruptedInFlight);
                    return JsonConvert.SerializeObject(verification, Formatting.Indented);
                }
                catch (Exception verifyEx)
                {
                    // The switch itself succeeded; a verify failure must not replace this
                    // meta-tool response with the probe's target envelope.
                    if (callCtx != null) { callCtx.Payload = null; callCtx.Operation = null; }
                    var restored = ToolGateway.RestoreAfterFailedVerification(snapBefore, result.Current.Generation);
                    var verification = JObject.FromObject(new
                    {
                        ok = false,
                        previous,
                        binding = BindingJson(RevitTargetBinding.Snapshot(), live),
                        verified = false,
                        restored_previous = restored,
                        verifyError = restored ? verifyEx.Message + " " + SelectionUnchanged(snapBefore) : verifyEx.Message,
                        verify_target = (verifyEx as TargetException)?.Payload is { } vp
                            ? MetaTools.TargetEnvelope(vp)["target"] : null,
                        previousTarget,
                        newTarget,
                        note = restored ? "Verification failed. " + SelectionUnchanged(snapBefore)
                            : "Verification failed; the current binding is reported above. Writes require a confirmed document."
                    });
                    if (verifyEx is TargetException targetEx && targetEx.Operation != null)
                        verification["_operation"] = targetEx.Operation.DeepClone();
                    AttachInterruptedInFlightWarning(verification, interruptedInFlight);
                    return JsonConvert.SerializeObject(verification, Formatting.Indented);
                }
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        private static void AttachInterruptedInFlightWarning(JObject response, int interruptedInFlight)
        {
            if (interruptedInFlight <= 0) return;
            response["interrupted_in_flight_calls"] = interruptedInFlight;
            response["warning"] =
                $"{interruptedInFlight} in-flight call(s) on the previous Revit instance were interrupted and may still be running there. " +
                "Never call revit_switch_target in parallel with other tools; wait for switch_target to finish before calling tools on the new target.";
        }

        [McpServerTool(Name = "revit_batch_execute", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description(
            "Run up to 20 MCP commands atomically inside one Revit TransactionGroup (single undo on success); subcommands may also overwrite files or shared parameter data that Revit Undo cannot restore, so back up affected files first. " +
            "send_code_to_revit and run_baked_tool must be called directly, outside a batch. " +
            "At most 20 commands; split larger jobs. " +
            "Input: commands - JSON array of {command, params}, e.g. " +
            "'[{\"command\":\"create_level\",\"params\":{\"elevation\":3000}}, " +
            "{\"command\":\"create_grid\",\"params\":{\"startX\":0,\"startY\":0,\"endX\":5000,\"endY\":0}}]'. " +
            "Step outputs can be bound into later steps' params with \"$step[i].field\" (whole-token, preserves JSON type) or \"${step[i].field}\" (string interpolation), supporting nested paths and array indexes like \"$step[0].results[0].element_id\". " +
            "References must point to earlier steps and are validated before execution; referencing a failed step fails and rolls back unless continueOnError=true. " +
            "On any failure the whole group rolls back unless continueOnError=true. " +
            "Returns: {results: [{index, ok, data|error}], rolledBack}. With inline output a failed command makes the call an error (success=false, BATCH_ROLLED_BACK, or BATCH_STEP_FAILED when continueOnError kept the other commands' changes) that still lists every result. output=file writes NDJSON to a local same-machine absolute path with bounded preview (check each command's ok there); remote clients receive preview only. " +
            "Check revit_get_operation_status before retrying after a timeout. Call revit_survey_change_impact before modifying existing elements and read back the result.")]
        public static async Task<string> BatchExecute(string commands, bool continueOnError = false, string output = "inline")
        {
            if (ServerState.Config?.IsConfigCorrupt == true)
            {
                return JsonConvert.SerializeObject(new
                {
                    success = false,
                    error = ToolReadPolicy.Rejection("batch_execute",
                        readOnly: true,
                        enableSendCode: false,
                        enableToolbaker: false,
                        enableAdaptiveBake: false,
                        configCorrupt: true)
                }, Formatting.Indented);
            }

            var blocked = ServerState.BlockIfReadOnly("batch_execute");
            if (blocked != null) return blocked;

            try
            {
                var parsed = JArray.Parse(commands, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
                if (parsed.Count == 0)
                {
                    return JsonConvert.SerializeObject(new
                    {
                        success = false,
                        error = "'commands' must be a non-empty array."
                    }, Formatting.Indented);
                }

                if (parsed.Count > BatchExecutor.MaxCommands)
                {
                    return JsonConvert.SerializeObject(new
                    {
                        success = false,
                        error = BatchExecutor.TooManyCommandsMessage(parsed.Count)
                    }, Formatting.Indented);
                }

                var validationError = ValidateBatchSubcommands(parsed);
                if (validationError != null)
                {
                    return JsonConvert.SerializeObject(new
                    {
                        success = false,
                        error = validationError
                    }, Formatting.Indented);
                }

                var result = await ToolGateway.SendToRevit("batch_execute", new { commands = parsed, continueOnError, output });
                MarkFailedBatch(result, parsed);
                return JsonConvert.SerializeObject(result, Formatting.Indented);
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        /// <summary>
        /// Q1/A2: a batch with a failed command is a failed call, rolled back or not. The add-in
        /// answers with its own per-command results ({index, ok, data|error}) and rolledBack; any
        /// ok=false or rolledBack=true makes the outer result success=false with a BATCH_ROLLED_BACK
        /// or BATCH_STEP_FAILED error. The results and receipts stay as they are. A command's own
        /// data is never read: an ok field inside it is host data, not a batch failure.
        /// </summary>
        private static void MarkFailedBatch(JObject result, JArray commands)
        {
            // Already a failure (failure-policy stop, transport or pending receipt).
            if (result == null || result.Value<bool?>("success") == false) return;
            if (!(result["results"] is JArray results)) return;
            var failed = results.OfType<JObject>()
                .Where(step => step["ok"]?.Type == JTokenType.Boolean && !step.Value<bool>("ok")).ToList();
            var rolledBack = result["rolledBack"]?.Type == JTokenType.Boolean && result.Value<bool>("rolledBack");
            if (failed.Count == 0 && !rolledBack) return;

            var first = failed.FirstOrDefault();
            var index = first?["index"]?.Type == JTokenType.Integer ? first.Value<int>("index") : -1;
            var name = index >= 0 && index < commands.Count ? commands[index]?.Value<string>("command") : null;
            var step = first == null ? "a command" : name == null ? $"command index {index}" : $"command index {index} ('{name}')";
            var notRun = Math.Max(0, commands.Count - results.Count);
            var error = rolledBack
                ? $"BATCH_ROLLED_BACK: {step} failed, so the TransactionGroup was rolled back and no command's changes were kept; {notRun} command(s) did not run."
                : $"BATCH_STEP_FAILED: {failed.Count} of {results.Count} command(s) failed, first {step}; the changes of the other commands were kept.";
            result.Remove("success");
            result.Remove("error");
            result.AddFirst(new JProperty("error", error + " Each command's outcome is in results."));
            result.AddFirst(new JProperty("success", false));
        }

        private static string ValidateBatchSubcommands(JArray parsed)
        {
            var effectiveConfig = ServerState.Config ?? new RvtMcpConfig();
            var activeTools = ResolveActiveBatchToolNames(effectiveConfig);

            for (var i = 0; i < parsed.Count; i++)
            {
                if (parsed[i] is not JObject cmdObj)
                    return $"Batch command at index {i} must be a JSON object.";

                var cmdToken = cmdObj["command"];
                if (cmdToken is not JValue cmdVal || cmdVal.Type != JTokenType.String)
                    return $"Batch command at index {i} is missing a string 'command' field.";

                var cmdName = cmdVal.Value<string>()?.Trim();
                if (string.IsNullOrEmpty(cmdName))
                    return $"Batch command at index {i} is missing a non-empty 'command' field.";

                var paramsToken = cmdObj["params"];
                if (paramsToken != null && paramsToken.Type != JTokenType.Null && paramsToken is not JObject)
                    return $"Batch command at index {i} ('{cmdName}') has invalid 'params'; expected a JSON object.";

                var disallowedError = BatchExecutor.GetDisallowedSubcommandError(cmdName);
                if (disallowedError != null)
                    return $"Batch command at index {i}: {disallowedError}";

                var policyError = ToolReadPolicy.Rejection(
                    cmdName,
                    effectiveConfig.ReadOnlyOrDefault,
                    effectiveConfig.EnableSendCodeOrDefault,
                    effectiveConfig.EnableToolbakerOrDefault,
                    effectiveConfig.EnableAdaptiveBakeOrDefault,
                    effectiveConfig.IsConfigCorrupt);
                if (policyError != null)
                    return $"{policyError} (batch_execute subcommand '{cmdName}' at index {i})";

                var mcpName = "revit_" + cmdName;
                if (!activeTools.Contains(mcpName))
                {
                    var prefixHint = cmdName.StartsWith("revit_", StringComparison.OrdinalIgnoreCase)
                        ? " Omit the 'revit_' prefix inside batch_execute."
                        : string.Empty;
                    return $"TOOL_DISABLED: batch_execute subcommand '{cmdName}' (index {i}) is not enabled in the active toolsets or session policy.{prefixHint}";
                }

                cmdObj["command"] = cmdName;
            }

            if (!BatchStepBinding.ValidateStatic(parsed, out _, out var bindingError))
                return bindingError;

            return null;
        }

        private static HashSet<string> ResolveActiveBatchToolNames(RvtMcpConfig config)
        {
            var enabled = ToolsetFilter.Resolve(config);
            return new HashSet<string>(
                Program.ResolveRegisteredToolMethods(enabled, config)
                    .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
                    .Where(name => !string.IsNullOrWhiteSpace(name)),
                StringComparer.Ordinal);
        }

        [McpServerTool(Name = "revit_set_project_info", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Replace project information fields; restore them with Revit Undo. Set typed fields on doc.ProjectInformation. Params: name, number, client_name, address, status, issue_date (all optional, at least one required). Before editing, survey the Project Information element with revit_survey_change_impact when its ID is known; read back parameters using the returned project_info_id. dry_run=true checks without writing. Also returns changed_fields and skipped reasons for read-only/missing parameters.")]
        public static async Task<string> SetProjectInfo(
            string name = null, string number = null,
            string client_name = null, string address = null,
            string status = null, string issue_date = null, bool dry_run = false)
        {
            var blocked = ServerState.BlockIfReadOnly("set_project_info");
            if (blocked != null) return blocked;

            return await ToolGateway.CallAsync("set_project_info", new
            {
                name,
                number,
                client_name,
                address,
                status,
                issue_date,
                dry_run
            });
        }

        [McpServerTool(Name = "revit_purge_unused", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Delete unused family symbols; restore them with Revit Undo. Conservative purge of unused loadable family symbols. MVP supports targets=['families'] only. Skips in-place families and symbols with any placed instance. dry_run defaults to true. Call revit_survey_change_impact before modifying existing elements and read back the result.")]
        public static async Task<string> PurgeUnused(
            string[] targets = null, bool dry_run = true, int limit = 500)
        {
            if (!dry_run)
            {
                var blocked = ServerState.BlockIfReadOnly("purge_unused");
                if (blocked != null) return blocked;
            }

            return await ToolGateway.CallWithParamsAsync("purge_unused", () => new
            {
                targets = targets ?? new[] { "families" },
                dry_run,
                limit
            });
        }

        [McpServerTool(Name = "revit_analyze_usage_patterns", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Analyze MCP tool usage. Returns session stats (call counts, success rates, top tools, flags) " +
            "plus historical data from journal files. " +
            "Params: days (int, default 1) — days of history to include. " +
            "Use to spot most-used tools, frequent failures, repeated patterns.")]
        public static string AnalyzeUsagePatterns(int days = 1)
        {
            try
            {
                var session = ToolGateway.Session;
                if (session == null) return JsonConvert.SerializeObject(new { error = "No active session" });

                var report = session.GetPatternReport();

                var journal = session.Journal;
                var historicalTools = new Dictionary<string, int>();
                var historicalErrors = new Dictionary<string, int>();
                int historicalTotal = 0;

                var dates = journal.ListDates();
                var cutoff = DateTime.UtcNow.AddDays(-days).ToString("yyyy-MM-dd");

                foreach (var date in dates)
                {
                    if (string.Compare(date, cutoff, StringComparison.Ordinal) < 0) continue;
                    var entries = journal.ReadDayEntries(date);
                    foreach (var entry in entries)
                    {
                        historicalTotal++;
                        if (!historicalTools.ContainsKey(entry.Tool)) historicalTools[entry.Tool] = 0;
                        historicalTools[entry.Tool]++;
                        if (!entry.Success)
                        {
                            if (!historicalErrors.ContainsKey(entry.Tool)) historicalErrors[entry.Tool] = 0;
                            historicalErrors[entry.Tool]++;
                        }
                    }
                }

                var result = new
                {
                    session = new
                    {
                        total_calls = report.TotalCalls,
                        total_errors = report.TotalErrors,
                        top_tools = report.TopTools.Select(t => new { t.Tool, t.CallCount, t.ErrorCount, error_rate = Memory.PatternDetector.PercentText(t.ErrorRate) }),
                        error_prone = report.ErrorProne.Select(t => new { t.Tool, t.CallCount, t.ErrorCount, error_rate = Memory.PatternDetector.PercentText(t.ErrorRate) }),
                        flags = report.Flags
                    },
                    history = new
                    {
                        days_included = days,
                        total_calls = historicalTotal,
                        top_tools = historicalTools.OrderByDescending(kv => kv.Value).Take(10)
                            .Select(kv => new { tool = kv.Key, count = kv.Value }),
                        error_tools = historicalErrors.OrderByDescending(kv => kv.Value).Take(5)
                            .Select(kv => new { tool = kv.Key, errors = kv.Value })
                    }
                };

                return JsonConvert.SerializeObject(result, Formatting.Indented);
            }
            catch (Exception ex)
            {
                return $"Error: {ex.Message}";
            }
        }
    }
}
