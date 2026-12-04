using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.ToolBaker
{
    public sealed class BakedToolRuntimeSpec
    {
        public string Kind { get; set; }
        public string Tool { get; set; }
        public string FixedArgsJson { get; set; } = "{}";
        public string[] Sequence { get; set; } = Array.Empty<string>();
    }

    public static class BakedToolRuntimeSource
    {
        private const string MarkerPrefix = "// BIMWRIGHT_BAKED_RUNTIME_SPEC ";

        private static readonly HashSet<string> BlockedRuntimeTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "send_code_to_revit",
            "apply_bake",
            "run_baked_tool",
            "batch_execute",
            "save_code_module",
            "delete_code_module",
            "open_model",
            "save_document",
            "save_checkpoint",
            "manage_checkpoints",
            "report_task_result",
            "get_change_records"
        };

        internal static IReadOnlyCollection<string> BlockedTargets => BlockedRuntimeTargets;

        public static bool IsBlockedRuntimeTarget(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName))
                return true;
            return BlockedRuntimeTargets.Contains(commandName.Trim());
        }

        public static string BuildPreset(string tool, JObject fixedArgs)
        {
            var payload = new JObject
            {
                ["kind"] = "preset",
                ["tool"] = tool ?? string.Empty,
                ["fixed_args"] = fixedArgs == null ? new JObject() : fixedArgs.DeepClone()
            };
            return MarkerPrefix + payload.ToString(Formatting.None);
        }

        public static string BuildMacro(string[] sequence)
        {
            var payload = new JObject
            {
                ["kind"] = "macro",
                ["sequence"] = new JArray((sequence ?? Array.Empty<string>())
                    .Where(s => !string.IsNullOrWhiteSpace(s)))
            };
            return MarkerPrefix + payload.ToString(Formatting.None);
        }

        public static bool HasMarker(string sourceCode)
        {
            return (sourceCode ?? string.Empty)
                .TrimStart()
                .StartsWith(MarkerPrefix, StringComparison.Ordinal);
        }

        public static bool IsAllowedForSuggestionSource(string source)
        {
            return string.Equals(source, "preset", StringComparison.Ordinal) ||
                   string.Equals(source, "macro", StringComparison.Ordinal);
        }

        public static bool TryParse(string sourceCode, out BakedToolRuntimeSpec spec)
        {
            spec = null;
            var text = (sourceCode ?? string.Empty).Trim();
            if (!text.StartsWith(MarkerPrefix, StringComparison.Ordinal))
                return false;

            try
            {
                var payload = JObject.Parse(
                    text.Substring(MarkerPrefix.Length).Trim(),
                    new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                var kind = payload["kind"] is JValue kv && kv.Type == JTokenType.String
                    ? kv.Value<string>()
                    : string.Empty;

                var fixedArgsToken = payload["fixed_args"];
                if (fixedArgsToken != null && fixedArgsToken.Type != JTokenType.Null && fixedArgsToken is not JObject)
                    return false;
                var fixedArgs = fixedArgsToken as JObject ?? new JObject();

                var seqRawToken = payload["sequence"];
                if (seqRawToken != null && seqRawToken.Type != JTokenType.Null && seqRawToken is not JArray)
                    return false;
                var sequenceToken = seqRawToken as JArray;
                var sequenceItems = new List<string>();
                if (sequenceToken != null)
                {
                    foreach (var item in sequenceToken)
                    {
                        // Preserve backward compatibility with specs containing null sequence slots.
                        if (item == null || item.Type == JTokenType.Null)
                            continue;
                        if (item is not JValue sv || sv.Type != JTokenType.String)
                            return false;
                        var textItem = sv.Value<string>();
                        if (!string.IsNullOrWhiteSpace(textItem))
                            sequenceItems.Add(textItem.Trim());
                    }
                }
                var sequence = sequenceItems.ToArray();

                if (kind != "preset" && kind != "macro")
                    return false;

                var toolToken = payload["tool"];
                if (toolToken != null && toolToken.Type != JTokenType.Null && toolToken.Type != JTokenType.String)
                    return false;

                spec = new BakedToolRuntimeSpec
                {
                    Kind = kind,
                    Tool = (toolToken?.Type == JTokenType.String ? toolToken.Value<string>() : string.Empty).Trim(),
                    FixedArgsJson = fixedArgs.ToString(Formatting.None),
                    Sequence = sequence
                };
                return true;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException || ex is FormatException)
            {
                return false;
            }
        }

        /// <summary>
        /// Host-free spec parser and target authorizer used by <c>BakedToolRuntimeCommandFactory.TryCreate</c>.
        /// Rejects malformed specs, restricted targets (e.g. <c>send_code_to_revit</c>, <c>apply_bake</c>,
        /// <c>batch_execute</c>), and nested baked-tool targets.
        /// </summary>
        public static bool TryValidateSpec(
            string sourceCode,
            Func<string, bool> isBakedCommand,
            out BakedToolRuntimeSpec spec,
            out string error)
        {
            error = null;
            if (!TryParse(sourceCode, out spec))
            {
                error = "Invalid baked runtime source.";
                return false;
            }

            if (spec.Kind == "preset")
            {
                if (string.IsNullOrWhiteSpace(spec.Tool))
                {
                    spec = null;
                    error = "Preset baked tool is missing handler tool.";
                    return false;
                }

                if (IsBlockedRuntimeTarget(spec.Tool) || (isBakedCommand != null && isBakedCommand(spec.Tool)))
                {
                    var blocked = spec.Tool;
                    spec = null;
                    error = "Preset baked tool cannot target restricted command: " + blocked;
                    return false;
                }

                return true;
            }

            if (spec.Kind == "macro")
            {
                if (spec.Sequence == null || spec.Sequence.Length == 0)
                {
                    spec = null;
                    error = "Macro baked tool is missing sequence.";
                    return false;
                }

                foreach (var step in spec.Sequence)
                {
                    if (IsBlockedRuntimeTarget(step) || (isBakedCommand != null && isBakedCommand(step)))
                    {
                        spec = null;
                        error = "Macro baked tool cannot target restricted command: " + step;
                        return false;
                    }
                }

                return true;
            }

            spec = null;
            error = "Unsupported baked runtime source kind.";
            return false;
        }
    }
}
