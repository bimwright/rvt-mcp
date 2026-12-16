using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    public class McpCallEntry
    {
        public int Index { get; set; }
        /// <summary>Per-execution identity shared by memory and the persistent call log.</summary>
        public string CallId { get; set; }
        public DateTime Timestamp { get; set; }
        public string ToolName { get; set; }
        public bool Success { get; set; }
        public long DurationMs { get; set; }
        public string ParamsJson { get; set; }
        public string ErrorMessage { get; set; }
        public string CodeSnippet { get; set; }
        // New fields for History redesign
        public string ResultJson { get; set; }
        public string Summary { get; set; }
        public string ToolDescription { get; set; }
        /// <summary>Full description exposed by the MCP server to the agent, when known.</summary>
        public string ServerDescription { get; set; }
        /// <summary>Exact UTF-8 byte length of the raw input payload before in-memory truncation.</summary>
        public int? InputBytes { get; set; }
        /// <summary>Exact UTF-8 byte length of the wire output/error (or pre-spill payload size when spilled).</summary>
        public int? OutputBytes { get; set; }
        /// <summary>ResultJson exceeded the 10 KiB in-memory display cap and was truncated.</summary>
        public bool OutputTruncated { get; set; }
        /// <summary>Oversized output was spilled to a local file rather than returned inline.</summary>
        public bool OutputSpilled { get; set; }
        /// <summary>Trusted local spill path set directly by the host when <see cref="OutputSpilled"/> is true (never parsed from untrusted JSON).</summary>
        public string SpillPath { get; set; }
        public int? RerunOfIndex { get; set; }
        /// <summary>ParamsJson exceeded the in-memory cap and was truncated — entry cannot be re-run.</summary>
        public bool ParamsTruncated { get; set; }
        /// <summary>Summary cannot be regenerated from stored fields (redacted result,
        /// or text not produced by SummaryGenerator) — RefreshSummary must keep it.</summary>
        public bool PreserveSummary { get; set; }
        /// <summary>Loaded from mcp-calls.jsonl (a previous session) — read-only, never re-runnable.</summary>
        public bool IsHistorical { get; set; }
        /// <summary>Short session tag for historical entries (e.g. "0923-1442").</summary>
        public string SessionTag { get; set; }
        public JObject Script { get; set; }
        public JObject Task { get; set; }
        public JObject Operation { get; set; }
        /// <summary>Non-null for synthetic child rows expanded beneath a <c>batch_execute</c> call.</summary>
        public McpCallEntry BatchParent { get; set; }
        /// <summary>1-based position inside the parent <c>batch_execute</c> (e.g. 1 → "15.1").</summary>
        public int BatchChildIndex { get; set; }
        /// <summary>True when an earlier failure stopped the batch before this sub-command ran.</summary>
        public bool BatchSkipped { get; set; }
        /// <summary>True when per-subcommand result data was unavailable (e.g. parent batch output was spilled or truncated).</summary>
        public bool BatchOutcomeUnknown { get; set; }
        public bool IsBatchChild => BatchParent != null;
        /// <summary>Sort tie-breaker keeping expanded batch children immediately after their parent in order.</summary>
        public int BatchChildOrder => BatchParent != null ? BatchChildIndex : 0;
        /// <summary>Grid label: historical rows get a date prefix; batch children show a subtle nesting marker.</summary>
        public string TimeLabel => IsBatchChild
            ? "↳"
            : IsHistorical
                ? Timestamp.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
                : Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public class McpSessionLog
    {
        private const int MaxParamsJsonLength = 64 * 1024;
        private const int MaxCodeSnippetLength = 128 * 1024;
        private const int MaxEntries = 1000;
        private int _nextIndex = 1;
        internal static Func<RvtMcpConfig> ConfigLoader = () => RvtMcpConfig.Load();

        public ObservableCollection<McpCallEntry> Entries { get; } = new ObservableCollection<McpCallEntry>();

        public event Action<McpCallEntry> EntryAdded;

        public void Add(McpCallEntry entry)
        {
            ApplyPrivacyPolicy(entry);
            if (string.IsNullOrEmpty(entry.CallId)) entry.CallId = Guid.NewGuid().ToString("N");
            entry.Index = _nextIndex++;
            if (entry.Timestamp == default)
                entry.Timestamp = DateTime.Now;
            // Historical rows are pinned, view-only, and have a separate loader cap.
            // Loading them must not evict live rows or make the next Add discard history.
            if (!entry.IsHistorical)
                while (Count >= MaxEntries)
                    Entries.Remove(Entries.First(e => !e.IsHistorical));
            Entries.Add(entry);
            EntryAdded?.Invoke(entry);
        }

        public void Clear()
        {
            // UI reset only; the persistent call log is retained for Load Latest.
            Entries.Clear();
            _nextIndex = 1;
        }

        public void RefreshHistory(System.Collections.Generic.IEnumerable<McpCallEntry> history, int limit = 200)
        {
            // Keep live objects (and their rerun identities) when also present in the file.
            var existing = Entries.Where(e => !string.IsNullOrEmpty(e.CallId))
                .GroupBy(e => e.CallId).ToDictionary(g => g.Key, g => g.First());
            var latest = Entries.Where(e => !e.IsHistorical).Concat(history)
                .GroupBy(e => e.CallId ?? "memory:" + e.Index.ToString(CultureInfo.InvariantCulture))
                .Select(g => g.First()).OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Index)
                .Take(Math.Max(0, limit))
                .Select(e => e.IsHistorical && e.CallId != null && existing.TryGetValue(e.CallId, out var old) ? old : e)
                .ToArray();
            var keep = new System.Collections.Generic.HashSet<McpCallEntry>(latest);
            for (var i = Entries.Count - 1; i >= 0; i--)
                if (!keep.Contains(Entries[i])) Entries.RemoveAt(i);
            foreach (var entry in latest)
                if (!Entries.Contains(entry)) Entries.Add(entry);
        }

        // Entries is also edited directly by the history loader, so derive the live
        // count instead of maintaining a counter that can drift from the collection.
        public int Count => Entries.Count(e => !e.IsHistorical);

        private static void ApplyPrivacyPolicy(McpCallEntry entry)
        {
            if (entry == null)
                return;

            var isSendCode = string.Equals(entry.ToolName, "send_code_to_revit", StringComparison.OrdinalIgnoreCase);
            if (isSendCode && entry.Script == null)
            {
                try
                {
                    if (RvtMcp.Scripting.ScriptWireRequest.HasEnhancedOptions(JObject.Parse(entry.ParamsJson ?? "{}")))
                        entry.Script = RvtMcp.Scripting.ScriptTelemetry.Create(null, entry.ParamsJson);
                }
                catch { entry.Script = new JObject { ["execution_kind"] = "script" }; }
            }
            entry.Script = RvtMcp.Scripting.ScriptTelemetry.BoundScript(entry.Script);
            entry.Task = RvtMcp.Scripting.ScriptTelemetry.BoundTask(entry.Task);
            if (entry.Script != null)
            {
                entry.Summary = ScriptSummary(entry);
                entry.PreserveSummary = true;
            }
            entry.ErrorMessage = McpResponsePrivacy.RedactErrorForResponse(entry.ErrorMessage);
            entry.Summary = BakeRedactor.RedactForBake(entry.Summary);
            entry.ResultJson = BakeRedactor.RedactForBake(entry.ResultJson, redactResultFields: isSendCode);

            if (!isSendCode)
            {
                // Bound in-memory size for fat payloads (e.g. batch_execute); the
                // file log caps params separately at 2KB.
                if (entry.ParamsJson != null && entry.ParamsJson.Length > MaxParamsJsonLength)
                {
                    entry.ParamsJson = entry.ParamsJson.Substring(0, MaxParamsJsonLength) + "... (truncated)";
                    entry.ParamsTruncated = true;
                }
                return;
            }

            var cacheBodies = false;
            try { cacheBodies = ConfigLoader?.Invoke()?.CacheSendCodeBodiesOrDefault ?? false; }
            catch { }

            if (cacheBodies)
            {
                // Runtime inputs are never cached as replayable params. P12 must provide a new input/identity flow.
                if (entry.Script != null)
                {
                    // The opt-in still permits a source display copy, but never caches runtime data/module bodies.
                    try
                    {
                        var parameters = JObject.Parse(entry.ParamsJson ?? "{}");
                        entry.CodeSnippet = parameters["code"]?.Type == JTokenType.String ? parameters.Value<string>("code") : null;
                    }
                    catch { entry.CodeSnippet = null; }
                    entry.ParamsJson = RvtMcp.Scripting.ScriptTelemetry.SafeArguments(entry.ParamsJson, entry.CodeSnippet).ToString(Formatting.None);
                    if (entry.CodeSnippet != null && entry.CodeSnippet.Length > MaxCodeSnippetLength)
                        entry.CodeSnippet = entry.CodeSnippet.Substring(0, MaxCodeSnippetLength) + "... (truncated)";
                    return;
                }
                // Re-run entries can omit the display copy. Recover it from the
                // executed params, never from an older (possibly truncated) snippet.
                if (string.IsNullOrEmpty(entry.CodeSnippet))
                {
                    try { entry.CodeSnippet = JObject.Parse(entry.ParamsJson ?? "{}").Value<string>("code"); }
                    catch { } // malformed/redacted params do not become executable code
                }
                // ParamsJson keeps the full body so re-run still works; bound only
                // the display copy (CodeSnippet feeds the INPUT code view).
                if (entry.CodeSnippet != null && entry.CodeSnippet.Length > MaxCodeSnippetLength)
                    entry.CodeSnippet = entry.CodeSnippet.Substring(0, MaxCodeSnippetLength) + "... (truncated)";
                // ResultJson fields were bake-redacted (<result_N>) while params stay
                // whole — regenerating would turn "Walls: 42" into a placeholder.
                entry.PreserveSummary = true;
                return;
            }

            var code = ExtractCodeBody(entry.ParamsJson, entry.CodeSnippet);
            entry.ParamsJson = RvtMcp.Scripting.ScriptTelemetry.SafeArguments(entry.ParamsJson, code).ToString(Formatting.None);
            entry.CodeSnippet = null;
            // Recompute through the single summary path — the redacted params
            // carry code_hash, so Generate emits the locked security note.
            if (entry.Script == null)
                entry.Summary = SummaryGenerator.Generate(
                    entry.ToolName, entry.ParamsJson, entry.ResultJson, entry.Success, entry.ErrorMessage);
        }

        /// <summary>
        /// Recompute Summary in the current language (L.Changed). Truncated params
        /// can't be reparsed — keep the stored summary. Output goes through the
        /// same bake-redaction as Add so recovered text can't leak paths/secrets.
        /// </summary>
        internal static void RefreshSummary(McpCallEntry entry)
        {
            if (entry?.Script != null)
            {
                entry.Summary = BakeRedactor.RedactForBake(ScriptSummary(entry));
                return;
            }
            if (entry == null || entry.ParamsTruncated || entry.PreserveSummary)
                return;
            var summary = SummaryGenerator.Generate(
                entry.ToolName, entry.ParamsJson, entry.ResultJson, entry.Success, entry.ErrorMessage);
            entry.Summary = BakeRedactor.RedactForBake(summary);
        }

        private static string ScriptSummary(McpCallEntry entry)
            => RvtMcp.Scripting.ScriptPresentation.Label(entry.Script, entry.Operation, key => Localization.L.T(key)) + ": "
                + (entry.Success ? entry.Task?.Value<string>("status") ?? Localization.L.T("history.footer.ok")
                    : entry.ErrorMessage ?? Localization.L.T("history.footer.fail"));

        private static string ExtractCodeBody(string paramsJson, string codeSnippet)
        {
            if (!string.IsNullOrEmpty(codeSnippet))
                return codeSnippet;
            if (string.IsNullOrEmpty(paramsJson))
                return string.Empty;

            try
            {
                var obj = JObject.Parse(paramsJson);
                var code = obj["code"];
                if (code == null || code.Type == JTokenType.Null)
                    return string.Empty;
                if (code.Type == JTokenType.String)
                    return code.Value<string>() ?? string.Empty;
                return code.ToString(Formatting.None);
            }
            catch
            {
                return paramsJson;
            }
        }
    }
}
