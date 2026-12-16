using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Views.Toast;

namespace RvtMcp.Plugin.Presentation.History
{
    public sealed class ActivityRunField
    {
        public string Label { get; }
        public string Value { get; }
        public UiTone Tone { get; }
        public bool Emphasize { get; }
        public string Tooltip { get; }

        public ActivityRunField(
            string label,
            string value,
            UiTone tone = UiTone.Neutral,
            bool emphasize = false,
            string tooltip = null)
        {
            Label = label ?? string.Empty;
            Value = value ?? string.Empty;
            Tone = tone;
            Emphasize = emphasize;
            Tooltip = tooltip;
        }
    }

    public sealed class ActivityRunSummary
    {
        public IReadOnlyList<ActivityRunField> Fields { get; }
        public string CopyText { get; }
        public int EstimatedInputTokens { get; }
        public int EstimatedOutputTokens { get; }
        public string TokensCompact { get; }

        public ActivityRunSummary(
            IReadOnlyList<ActivityRunField> fields,
            string copyText,
            int estimatedInputTokens = 0,
            int estimatedOutputTokens = 0,
            string tokensCompact = null)
        {
            Fields = fields ?? Array.Empty<ActivityRunField>();
            CopyText = copyText ?? string.Empty;
            EstimatedInputTokens = estimatedInputTokens;
            EstimatedOutputTokens = estimatedOutputTokens;
            TokensCompact = tokensCompact ?? string.Empty;
        }

        public static ActivityRunSummary Build(McpCallEntry entry)
        {
            if (entry == null)
                return new ActivityRunSummary(Array.Empty<ActivityRunField>(), string.Empty);

            var fields = new List<ActivityRunField>();

            // Pair 1: Status | Kind
            var statusText = entry.BatchOutcomeUnknown
                ? "? " + L.T("history.batch.outcomeUnknown")
                : entry.BatchSkipped
                    ? "– " + L.T("history.batch.skipped")
                    : entry.Success
                        ? "✓ " + L.T("history.footer.ok")
                        : "✗ " + L.T("history.footer.fail");
            fields.Add(new ActivityRunField(
                L.T("history.run.status"),
                statusText,
                entry.BatchOutcomeUnknown || entry.BatchSkipped ? UiTone.Review : entry.Success ? UiTone.Neutral : UiTone.Error,
                emphasize: !entry.BatchSkipped && !entry.BatchOutcomeUnknown));

            var kind = ToolActivityClassifier.Classify(entry.ToolName);
            fields.Add(new ActivityRunField(
                L.T("history.run.kind"),
                L.T(kind == ToolActivityKind.Write ? "history.kind.write" : "history.kind.read")));

            // Pair 2: Duration | Est. tokens (agent context)
            fields.Add(new ActivityRunField(
                L.T("history.run.duration"),
                entry.IsBatchChild ? "—" : FormatDuration(entry.DurationMs)));

            var inputBytes = ResolveInputBytes(entry);
            var outputBytes = ResolveOutputBytes(entry);
            var inTokens = EstimateTokens(inputBytes);
            var inlineOutputBytes = entry.OutputSpilled
                ? Encoding.UTF8.GetByteCount((entry.Success ? entry.ResultJson : entry.ErrorMessage) ?? string.Empty)
                : outputBytes;
            var outTokens = EstimateTokens(inlineOutputBytes);
            var fullOutputTokens = EstimateTokens(outputBytes);

            var tokensValue = entry.OutputSpilled
                ? $"~{FormatTokens(inTokens)} in / ~{FormatTokens(outTokens)} inline (~{FormatTokens(fullOutputTokens)} spilled)"
                : $"~{FormatTokens(inTokens)} in / ~{FormatTokens(outTokens)} out";
            var tokensCompact = $"~{FormatTokens(inTokens + outTokens)} tok";
            fields.Add(new ActivityRunField(
                L.T("history.run.tokens"),
                tokensValue,
                entry.OutputSpilled ? UiTone.Review : UiTone.Neutral,
                tooltip: L.T("history.run.tokensTooltip")));

            // Pair 3: Input size | Output size
            var inputText = FormatBytes(inputBytes);
            if (entry.ParamsTruncated)
                inputText += " (" + L.T("history.run.truncated") + ")";
            fields.Add(new ActivityRunField(
                L.T("history.run.inputSize"),
                inputText,
                entry.ParamsTruncated ? UiTone.Review : UiTone.Neutral));

            var outputText = FormatBytes(outputBytes);
            var outputTone = UiTone.Neutral;
            if (entry.OutputSpilled)
            {
                outputText += " (" + L.T("history.run.spilled") + ")";
                outputTone = UiTone.Review;
            }
            else if (entry.OutputTruncated)
            {
                outputText += " (" + L.T("history.run.truncated") + ")";
                outputTone = UiTone.Review;
            }
            fields.Add(new ActivityRunField(L.T("history.run.outputSize"), outputText, outputTone));

            // Optional Pair 4+: Mode / Operation / Origin
            if (entry.Script != null)
            {
                var modeParts = new List<string>();
                var execKind = entry.Script.Value<string>("execution_kind");
                if (!string.IsNullOrWhiteSpace(execKind)) modeParts.Add(execKind);
                if (entry.Script.Value<bool?>("compile_only") == true) modeParts.Add("compile_only");
                var mode = entry.Script.Value<string>("mode");
                if (!string.IsNullOrWhiteSpace(mode) && !modeParts.Contains(mode)) modeParts.Add(mode);
                if (modeParts.Count > 0)
                    fields.Add(new ActivityRunField(L.T("history.run.mode"), string.Join(" · ", modeParts)));
            }

            if (entry.Operation != null)
            {
                var opParts = new List<string>();
                var outcome = entry.Operation.Value<string>("outcome");
                var opId = entry.Operation.Value<string>("operationId");
                if (!string.IsNullOrWhiteSpace(outcome)) opParts.Add(outcome);
                if (!string.IsNullOrWhiteSpace(opId)) opParts.Add(opId);
                if (opParts.Count > 0)
                    fields.Add(new ActivityRunField(L.T("history.run.operation"), string.Join(" · ", opParts)));
            }

            var originParts = new List<string>();
            if (entry.RerunOfIndex.HasValue)
                originParts.Add(L.T("history.footer.rerunOf", ("index", entry.RerunOfIndex.Value)).TrimStart(' ', '·'));
            if (entry.IsHistorical && !string.IsNullOrEmpty(entry.SessionTag))
                originParts.Add(L.T("history.footer.session", ("tag", entry.SessionTag)).TrimStart(' ', '·'));
            if (originParts.Count > 0)
                fields.Add(new ActivityRunField(L.T("history.run.origin"), string.Join(" · ", originParts)));

            var sb = new StringBuilder();
            for (var i = 0; i < fields.Count; i++)
            {
                if (i > 0) sb.AppendLine();
                sb.Append(fields[i].Label).Append(": ").Append(fields[i].Value);
            }

            return new ActivityRunSummary(fields, sb.ToString(), inTokens, outTokens, tokensCompact);
        }

        /// <summary>
        /// Rule-of-thumb BPE token estimate for JSON/code payloads (~4 UTF-8 bytes per token).
        /// </summary>
        public static int EstimateTokens(int utf8Bytes)
        {
            if (utf8Bytes <= 0) return 0;
            return Math.Max(1, (int)Math.Ceiling(utf8Bytes / 4.0));
        }

        public static string FormatTokens(int tokens)
        {
            if (tokens < 0) tokens = 0;
            if (tokens < 1000) return tokens.ToString(CultureInfo.InvariantCulture);
            if (tokens < 10000) return (tokens / 1000d).ToString("0.0", CultureInfo.InvariantCulture) + "K";
            if (tokens < 1000000) return Math.Round(tokens / 1000d).ToString("0", CultureInfo.InvariantCulture) + "K";
            return (tokens / 1000000d).ToString("0.0", CultureInfo.InvariantCulture) + "M";
        }

        public static int ResolveInputBytes(McpCallEntry entry)
        {
            if (entry == null) return 0;
            if (entry.InputBytes.HasValue && entry.InputBytes.Value >= 0) return entry.InputBytes.Value;
            var source = entry.ToolName == "send_code_to_revit" && !string.IsNullOrEmpty(entry.CodeSnippet)
                ? entry.CodeSnippet
                : entry.ParamsJson;
            return string.IsNullOrEmpty(source) ? 0 : Encoding.UTF8.GetByteCount(source);
        }

        public static int ResolveOutputBytes(McpCallEntry entry)
        {
            if (entry == null) return 0;
            if (entry.OutputBytes.HasValue && entry.OutputBytes.Value >= 0) return entry.OutputBytes.Value;
            var source = entry.Success ? entry.ResultJson : entry.ErrorMessage;
            return string.IsNullOrEmpty(source) ? 0 : Encoding.UTF8.GetByteCount(source);
        }

        public static string FormatDuration(long durationMs)
        {
            if (durationMs < 0) durationMs = 0;
            if (durationMs < 1000)
                return durationMs.ToString(CultureInfo.InvariantCulture) + " ms";
            var seconds = durationMs / 1000d;
            return seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s ("
                + durationMs.ToString("N0", CultureInfo.InvariantCulture) + " ms)";
        }

        public static string FormatBytes(int bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1024 * 1024)
                return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return (bytes / (1024d * 1024d)).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
        }
    }
}
