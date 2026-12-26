using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    /// <summary>
    /// Host-free MRTR elicitation coordinator for <c>revit_save_sync(action="sync")</c>.
    /// Holds short-lived opaque state keys mapped to pending sync approval context so the
    /// server can ask the user directly in an elicitation-capable MCP client (Claude Code,
    /// Codex, Antigravity) without suspending a handler or leaking full paths in the prompt.
    /// </summary>
    internal sealed class SyncApprovalSession
    {
        internal const string DefaultSyncComment = "sync with agents";
        internal const string DecisionField = "decision";
        internal const string AllowChoice = "Allow this sync once";
        internal const string AllowProjectChoice = "Always allow for this project";
        internal const string AllowAllChoice = "Always allow for all";
        internal const string DeclineChoice = "Do not sync";
        internal const string InputKey = "sync_approval";
        internal static readonly TimeSpan PendingTtl = TimeSpan.FromMinutes(10);
        internal const int MaxPendingEntries = 64;

        internal static readonly SyncApprovalSession Shared = new SyncApprovalSession();

        private readonly object _gate = new object();
        private readonly Dictionary<string, PendingSyncApproval> _pending = new Dictionary<string, PendingSyncApproval>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset> _expiredTokens = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private readonly Func<DateTimeOffset> _utcNow;

        internal SyncApprovalSession(Func<DateTimeOffset> utcNow = null)
        {
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        }

        internal sealed class BlockedSyncPrompt
        {
            public string ApprovalId;
            public string IncidentId;
            public string ModelScopeKey;
            public string ModelTitle;
            public string CentralFileName;
        }

        internal sealed class PendingSyncApproval
        {
            public string Token;
            public string SessionId;
            public string TargetId;
            public string ApprovalId;
            public string IncidentId;
            public string ModelScopeKey;
            public string Action;
            public string SaveAsPath;
            public string Comment;
            public bool RelinquishUserWorksets;
            public bool AllowFormatUpgrade;
            public string OriginalErrorResponse;
            public DateTimeOffset ExpiresUtc;
        }

        internal enum ElicitationOutcomeKind
        {
            AllowOnce,
            AllowProject,
            AllowAll,
            Declined,
            FallbackToIssues
        }

        internal static bool IsAllow(ElicitationOutcomeKind outcome) =>
            outcome == ElicitationOutcomeKind.AllowOnce
            || outcome == ElicitationOutcomeKind.AllowProject
            || outcome == ElicitationOutcomeKind.AllowAll;

        internal static string ToWireDecision(ElicitationOutcomeKind outcome) =>
            outcome switch
            {
                ElicitationOutcomeKind.AllowOnce => "native_grant",
                ElicitationOutcomeKind.AllowProject => "allow_project",
                ElicitationOutcomeKind.AllowAll => "allow_all",
                ElicitationOutcomeKind.Declined => "abandon",
                _ => null
            };

        internal static bool SupportsFormElicitation(ElicitationCapability capability) =>
            capability != null && (capability.Form != null || capability.Url == null);

        internal static bool CanElicit(McpServer server, bool addInSupportsNativeApproval) =>
            server != null
            && server.IsMrtrSupported
            && SupportsFormElicitation(server.ClientCapabilities?.Elicitation)
            && addInSupportsNativeApproval;

        internal static bool TryExtractBlockedSync(string responseJson, out BlockedSyncPrompt prompt)
        {
            prompt = null;
            if (string.IsNullOrWhiteSpace(responseJson)) return false;
            try
            {
                var obj = JObject.Parse(responseJson);
                if (obj.Value<bool?>("success") != false) return false;

                // Clean preflight path (no open Issues incident created on turn 1).
                if (obj.Value<bool?>("awaiting_approval") == true)
                {
                    var preflight = obj["nativeApproval"] as JObject;
                    if (preflight == null) return false;
                    if (!string.Equals(preflight.Value<string>("action"), "synchronize", StringComparison.Ordinal))
                        return false;
                    var approvalId = preflight.Value<string>("approvalId");
                    var scopeKey = preflight.Value<string>("modelScopeKey");
                    if (string.IsNullOrWhiteSpace(approvalId) || string.IsNullOrWhiteSpace(scopeKey))
                        return false;

                    prompt = new BlockedSyncPrompt
                    {
                        ApprovalId = approvalId,
                        ModelScopeKey = scopeKey,
                        ModelTitle = SanitizeDisplayName(preflight.Value<string>("modelTitle"), "the active model"),
                        CentralFileName = SanitizeBasename(preflight.Value<string>("centralFileName"))
                    };
                    return true;
                }

                // Legacy / fallback REVIT_OPERATION_REQUIRES_USER path (backed by an open Issues incident).
                var error = obj.Value<string>("error");
                if (string.IsNullOrEmpty(error) || !error.StartsWith("REVIT_OPERATION_REQUIRES_USER", StringComparison.Ordinal))
                    return false;
                var nativeApproval = obj["_failure"]?["nativeApproval"] as JObject;
                if (nativeApproval == null) return false;
                if (!string.Equals(nativeApproval.Value<string>("action"), "synchronize", StringComparison.Ordinal))
                    return false;
                var incidentId = nativeApproval.Value<string>("incidentId");
                var modelScopeKey = nativeApproval.Value<string>("modelScopeKey");
                if (string.IsNullOrWhiteSpace(incidentId) || string.IsNullOrWhiteSpace(modelScopeKey))
                    return false;

                prompt = new BlockedSyncPrompt
                {
                    IncidentId = incidentId,
                    ModelScopeKey = modelScopeKey,
                    ModelTitle = SanitizeDisplayName(nativeApproval.Value<string>("modelTitle"), "the active model"),
                    CentralFileName = SanitizeBasename(nativeApproval.Value<string>("centralFileName"))
                };
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static string BuildPromptMessage(string modelTitle, string centralFileName, string comment, bool relinquishUserWorksets)
        {
            var safeModel = SanitizeDisplayName(modelTitle, "the active model");
            var safeCentral = SanitizeBasename(centralFileName);
            var safeComment = SanitizeComment(string.IsNullOrWhiteSpace(comment) ? DefaultSyncComment : comment.Trim());
            var centralPhrase = string.IsNullOrEmpty(safeCentral)
                ? "its central model"
                : "central \"" + safeCentral + "\"";
            var worksetsPhrase = relinquishUserWorksets
                ? "also releases your user-created worksets"
                : "keeps your worksets";
            var message =
                $"Sync \"{safeModel}\" → {centralPhrase}?\n" +
                "Publishes local changes to the whole team (cannot be undone).\n" +
                $"Comment: \"{safeComment}\" · Releases borrowed elements; {worksetsPhrase} · Expires in 10m (declined if unanswered).";
            return message.Length <= 3800 ? message : message.Substring(0, 3800) + "...";
        }

        internal static ElicitRequestParams BuildElicitRequest(string message) =>
            new ElicitRequestParams
            {
                Mode = "form",
                Message = message,
                RequestedSchema = new ElicitRequestParams.RequestSchema
                {
                    Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>(StringComparer.Ordinal)
                    {
                        [DecisionField] = new ElicitRequestParams.UntitledSingleSelectEnumSchema
                        {
                            Title = "Sync permission",
                            Description = "Choose whether to allow this sync once, always allow syncs for this project or all projects, or refuse without changing central.",
                            Enum = new List<string> { AllowChoice, AllowProjectChoice, AllowAllChoice, DeclineChoice },
                            Default = null
                        }
                    },
                    Required = new List<string> { DecisionField }
                }
            };

        internal string Store(PendingSyncApproval entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            var now = _utcNow();
            var bytes = new byte[32];
            RandomNumberGenerator.Fill(bytes);
            var token = Convert.ToHexString(bytes).ToLowerInvariant();
            entry.Token = token;
            entry.ExpiresUtc = now + PendingTtl;
            lock (_gate)
            {
                EvictExpiredLocked(now);
                while (_pending.Count >= MaxPendingEntries)
                {
                    var oldest = _pending.OrderBy(kv => kv.Value.ExpiresUtc).First().Key;
                    _pending.Remove(oldest);
                }
                _pending[token] = entry;
            }
            return token;
        }

        internal bool TryConsume(string token, string sessionId, out PendingSyncApproval entry) =>
            TryConsume(token, sessionId, out entry, out _);

        internal bool TryConsume(string token, string sessionId, out PendingSyncApproval entry, out bool expired)
        {
            entry = null;
            expired = false;
            if (string.IsNullOrWhiteSpace(token)) return false;
            var now = _utcNow();
            lock (_gate)
            {
                EvictExpiredLocked(now);
                if (!_pending.TryGetValue(token, out var found))
                {
                    if (_expiredTokens.Remove(token))
                        expired = true;
                    return false;
                }
                if (!string.Equals(found.SessionId ?? string.Empty, sessionId ?? string.Empty, StringComparison.Ordinal))
                    return false;
                _pending.Remove(token);
                entry = found;
                return true;
            }
        }

        internal void Clear()
        {
            lock (_gate)
            {
                _pending.Clear();
                _expiredTokens.Clear();
            }
        }

        internal static bool ArgumentsMatch(PendingSyncApproval pending, string action, string saveAsPath,
            string comment, bool relinquishUserWorksets, bool allowFormatUpgrade) =>
            pending != null
            && string.Equals(pending.Action, action, StringComparison.Ordinal)
            && string.Equals(pending.SaveAsPath, saveAsPath, StringComparison.Ordinal)
            && string.Equals(pending.Comment, comment, StringComparison.Ordinal)
            && pending.RelinquishUserWorksets == relinquishUserWorksets
            && pending.AllowFormatUpgrade == allowFormatUpgrade;

        internal static ElicitationOutcomeKind ClassifyResponse(CallToolRequestParams requestParams)
        {
            if (requestParams?.InputResponses == null
                || !requestParams.InputResponses.TryGetValue(InputKey, out var response)
                || response == null)
            {
                return ElicitationOutcomeKind.FallbackToIssues;
            }

            ElicitResult elicit;
            try
            {
                elicit = response.Deserialize(InputResponse.ElicitResultJsonTypeInfo);
            }
            catch
            {
                return ElicitationOutcomeKind.FallbackToIssues;
            }

            if (elicit == null) return ElicitationOutcomeKind.FallbackToIssues;
            if (string.Equals(elicit.Action, "decline", StringComparison.OrdinalIgnoreCase))
                return ElicitationOutcomeKind.Declined;
            if (!elicit.IsAccepted)
                return ElicitationOutcomeKind.FallbackToIssues;
            if (elicit.Content == null || !elicit.Content.TryGetValue(DecisionField, out var decisionElement)
                || decisionElement.ValueKind != JsonValueKind.String)
            {
                return ElicitationOutcomeKind.FallbackToIssues;
            }

            var value = decisionElement.GetString();
            if (string.Equals(value, AllowChoice, StringComparison.Ordinal))
                return ElicitationOutcomeKind.AllowOnce;
            if (string.Equals(value, AllowProjectChoice, StringComparison.Ordinal))
                return ElicitationOutcomeKind.AllowProject;
            if (string.Equals(value, AllowAllChoice, StringComparison.Ordinal))
                return ElicitationOutcomeKind.AllowAll;
            if (string.Equals(value, DeclineChoice, StringComparison.Ordinal))
                return ElicitationOutcomeKind.Declined;
            return ElicitationOutcomeKind.FallbackToIssues;
        }

        internal static async Task<string> ExecuteSaveSyncAsync(
            string action,
            string saveAsPath,
            string comment,
            bool relinquishUserWorksets,
            bool allowFormatUpgrade,
            int timeoutSeconds)
        {
            var payload = new
            {
                action,
                save_as_path = saveAsPath,
                comment,
                relinquish_user_worksets = relinquishUserWorksets,
                allow_format_upgrade = allowFormatUpgrade
            };
            var targetCtx = TargetCallContext.Current;
            var callParams = targetCtx?.CallToolParams;
            var mcpServer = targetCtx?.McpServer;
            var sessionId = mcpServer?.SessionId ?? "stdio";

            // MRTR retry turn: client is returning the user's elicitation choice alongside the opaque requestState key.
            if (!string.IsNullOrEmpty(callParams?.RequestState))
            {
                if (!Shared.TryConsume(callParams.RequestState, sessionId, out var pending, out var expired))
                {
                    return expired
                        ? ApprovalTimedOutResponse()
                        : ApprovalStaleResponse("This sync approval request has expired or was already used. Call revit_save_sync(action=\"sync\") again to ask again.");
                }

                if (!ArgumentsMatch(pending, action, saveAsPath, comment, relinquishUserWorksets, allowFormatUpgrade))
                    return ApprovalStaleResponse("The sync arguments changed after the approval prompt was shown. Call revit_save_sync(action=\"sync\") again to ask again.");

                var outcome = ClassifyResponse(callParams);
                if (outcome == ElicitationOutcomeKind.FallbackToIssues)
                {
                    // Clean preflight created no Issues incident yet; fall back to Revit Issues only when the client prompt was dismissed.
                    if (!string.IsNullOrEmpty(pending.ApprovalId))
                    {
                        var supportsFallback = ToolGateway.CurrentTargetSupportsNativeApproval(out var fallbackTargetId);
                        if (!supportsFallback || !string.Equals(fallbackTargetId, pending.TargetId, StringComparison.Ordinal))
                            return ApprovalStaleResponse("The pinned Revit target changed while waiting for sync approval. Call revit_save_sync(action=\"sync\") again to ask again.");
                        return await ToolGateway.CallAsync("save_sync", payload, timeoutSeconds);
                    }
                    return pending.OriginalErrorResponse;
                }

                var supportsNative = ToolGateway.CurrentTargetSupportsNativeApproval(out var currentTargetId);
                var sameNativeTarget = supportsNative && string.Equals(currentTargetId, pending.TargetId, StringComparison.Ordinal);
                if (IsAllow(outcome))
                {
                    if (!sameNativeTarget)
                        return ApprovalStaleResponse("The pinned Revit target changed while waiting for sync approval. Call revit_save_sync(action=\"sync\") again to ask again.");
                }
                else if (!sameNativeTarget)
                {
                    // Never forward abandon to a different Revit target or leak the internal awaiting_approval preflight envelope.
                    return SyncDeclinedResponse();
                }

                var approvalPayload = new JObject
                {
                    ["decision"] = ToWireDecision(outcome),
                    ["client"] = targetCtx.ClientName
                };
                if (!string.IsNullOrEmpty(pending.ApprovalId))
                    approvalPayload["approval_id"] = pending.ApprovalId;
                if (!string.IsNullOrEmpty(pending.IncidentId))
                    approvalPayload["incident_id"] = pending.IncidentId;
                targetCtx.NativeApproval = approvalPayload;
                try
                {
                    return await ToolGateway.CallAsync("save_sync", payload, timeoutSeconds);
                }
                finally
                {
                    targetCtx.NativeApproval = null;
                }
            }

            // First turn: tell an elicitation-capable add-in so it can preflight cleanly without creating an open Issues incident.
            var isSync = string.Equals(action, "sync", StringComparison.OrdinalIgnoreCase);
            var addInSupportsBefore = isSync && ToolGateway.CurrentTargetSupportsNativeApproval(out _);
            var canElicitBefore = isSync && CanElicit(mcpServer, addInSupportsBefore);
            string firstResponse;
            if (canElicitBefore && targetCtx != null)
            {
                targetCtx.ElicitationCapable = true;
                try
                {
                    firstResponse = await ToolGateway.CallAsync("save_sync", payload, timeoutSeconds);
                }
                finally
                {
                    targetCtx.ElicitationCapable = false;
                }
            }
            else
            {
                firstResponse = await ToolGateway.CallAsync("save_sync", payload, timeoutSeconds);
            }
            if (!isSync)
                return firstResponse;

            var addInSupports = ToolGateway.CurrentTargetSupportsNativeApproval(out var boundTargetId);
            if (!CanElicit(mcpServer, addInSupports))
                return firstResponse;

            if (!TryExtractBlockedSync(firstResponse, out var prompt))
                return firstResponse;

            var stateToken = Shared.Store(new PendingSyncApproval
            {
                SessionId = sessionId,
                TargetId = boundTargetId,
                ApprovalId = prompt.ApprovalId,
                IncidentId = prompt.IncidentId,
                ModelScopeKey = prompt.ModelScopeKey,
                Action = action,
                SaveAsPath = saveAsPath,
                Comment = comment,
                RelinquishUserWorksets = relinquishUserWorksets,
                AllowFormatUpgrade = allowFormatUpgrade,
                OriginalErrorResponse = firstResponse
            });

            var message = BuildPromptMessage(prompt.ModelTitle, prompt.CentralFileName, comment, relinquishUserWorksets);
            var elicitParams = BuildElicitRequest(message);
            targetCtx.PendingInputRequired = new InputRequiredException(
                new Dictionary<string, InputRequest>(StringComparer.Ordinal)
                {
                    [InputKey] = InputRequest.ForElicitation(elicitParams)
                },
                stateToken);
            return firstResponse;
        }

        internal static string ApprovalStaleResponse(string detail) =>
            JsonConvert.SerializeObject(new
            {
                success = false,
                stale = true,
                error = "APPROVAL_STALE: " + detail
            }, Formatting.Indented);

        internal static string SyncDeclinedResponse() =>
            JsonConvert.SerializeObject(new
            {
                success = false,
                declined = true,
                stale = false,
                timed_out = false,
                error = "SYNC_DECLINED: The user declined to synchronize with central. Do not call revit_save_sync(action=\"sync\") again unless the user asks."
            }, Formatting.Indented);

        internal static string ApprovalTimedOutResponse() =>
            JsonConvert.SerializeObject(new
            {
                success = false,
                declined = true,
                timed_out = true,
                error = "SYNC_DECLINED: Sync approval timed out after 10 minutes with no response. Treated as declined; central was not changed. Do not call revit_save_sync(action=\"sync\") again unless the user asks."
            }, Formatting.Indented);

        private void EvictExpiredLocked(DateTimeOffset now)
        {
            List<string> expired = null;
            foreach (var kv in _pending)
            {
                if (kv.Value.ExpiresUtc <= now)
                    (expired ??= new List<string>()).Add(kv.Key);
            }
            if (expired != null)
            {
                foreach (var key in expired)
                {
                    var expiresUtc = _pending[key].ExpiresUtc;
                    _pending.Remove(key);
                    _expiredTokens[key] = expiresUtc;
                }
            }

            if (_expiredTokens.Count > 0)
            {
                var cutoff = now - TimeSpan.FromHours(24);
                List<string> old = null;
                foreach (var kv in _expiredTokens)
                {
                    if (kv.Value <= cutoff)
                        (old ??= new List<string>()).Add(kv.Key);
                }
                if (old != null)
                {
                    foreach (var key in old) _expiredTokens.Remove(key);
                }
                while (_expiredTokens.Count > MaxPendingEntries * 2)
                {
                    var oldest = _expiredTokens.OrderBy(kv => kv.Value).First().Key;
                    _expiredTokens.Remove(oldest);
                }
            }
        }

        private static string SanitizeDisplayName(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            var cleaned = StripControlChars(value).Trim();
            if (cleaned.Length == 0) return fallback;
            return cleaned.Length <= 200 ? cleaned : cleaned.Substring(0, 200);
        }

        private static string SanitizeBasename(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var cleaned = StripControlChars(value).Trim();
            if (cleaned.Length == 0) return null;
            // Defense in depth: even if a path were ever supplied, keep basename only.
            var lastSlash = Math.Max(cleaned.LastIndexOf('\\'), cleaned.LastIndexOf('/'));
            if (lastSlash >= 0 && lastSlash < cleaned.Length - 1)
                cleaned = cleaned.Substring(lastSlash + 1);
            var fileName = Path.GetFileName(cleaned);
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            return fileName.Length <= 200 ? fileName : fileName.Substring(0, 200);
        }

        private static string SanitizeComment(string value)
        {
            var cleaned = StripControlChars(value ?? string.Empty).Trim();
            return cleaned.Length <= 300 ? cleaned : cleaned.Substring(0, 300) + "...";
        }

        private static string StripControlChars(string value)
        {
            var chars = value.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (char.IsControl(chars[i])) chars[i] = ' ';
            }
            return new string(chars);
        }
    }
}
