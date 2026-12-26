using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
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
        internal const string DeclineChoice = "Do not sync";
        internal const string InputKey = "sync_approval";
        internal static readonly TimeSpan PendingTtl = TimeSpan.FromMinutes(10);
        internal const int MaxPendingEntries = 64;

        internal static readonly SyncApprovalSession Shared = new SyncApprovalSession();

        private readonly object _gate = new object();
        private readonly Dictionary<string, PendingSyncApproval> _pending = new Dictionary<string, PendingSyncApproval>(StringComparer.Ordinal);
        private readonly Func<DateTimeOffset> _utcNow;

        internal SyncApprovalSession(Func<DateTimeOffset> utcNow = null)
        {
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        }

        internal sealed class BlockedSyncPrompt
        {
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
            Declined,
            FallbackToIssues
        }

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
                ? "Also releases your user-created worksets."
                : "Keeps your worksets.";
            var message = $"Synchronize \"{safeModel}\" with {centralPhrase}? " +
                "The whole team receives these changes and this cannot be undone. " +
                $"Comment: \"{safeComment}\". " +
                $"Releases borrowed elements. {worksetsPhrase}";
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
                            Title = "Decision",
                            Description = "Choose whether to synchronize this model with central.",
                            Enum = new List<string> { AllowChoice, DeclineChoice },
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

        internal bool TryConsume(string token, string sessionId, out PendingSyncApproval entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(token)) return false;
            var now = _utcNow();
            lock (_gate)
            {
                EvictExpiredLocked(now);
                if (!_pending.TryGetValue(token, out var found)) return false;
                if (!string.Equals(found.SessionId ?? string.Empty, sessionId ?? string.Empty, StringComparison.Ordinal))
                    return false;
                _pending.Remove(token);
                entry = found;
                return true;
            }
        }

        internal void Clear()
        {
            lock (_gate) _pending.Clear();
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
            if (string.Equals(value, DeclineChoice, StringComparison.Ordinal))
                return ElicitationOutcomeKind.Declined;
            return ElicitationOutcomeKind.FallbackToIssues;
        }

        internal static string ApprovalStaleResponse(string detail) =>
            JsonConvert.SerializeObject(new
            {
                success = false,
                stale = true,
                error = "APPROVAL_STALE: " + detail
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
                foreach (var key in expired) _pending.Remove(key);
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
