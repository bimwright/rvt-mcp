using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Host-free static validation and runtime resolution for <c>$step[i]</c> and
    /// <c>${step[i]...}</c> variable bindings inside <c>batch_execute</c> / <c>preview_changes</c>
    /// command parameter trees.
    /// </summary>
    public static class BatchStepBinding
    {
        public const int MaxPathSegments = 16;
        public const int MaxDepth = 32;

        private const string WholeTokenPrefix = "$step[";
        private const string InterpolationPrefix = "${step";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex WholeTokenRegex = new Regex(
            @"\A\$step\[([0-9]+)\]((?:\.[A-Za-z_][A-Za-z0-9_]*|\[[0-9]+\])+)\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex InterpolationExprRegex = new Regex(
            @"\A\$\{step\[([0-9]+)\]((?:\.[A-Za-z_][A-Za-z0-9_]*|\[[0-9]+\])+)\}\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RegexTimeout);

        private sealed class PathSegment
        {
            public bool IsArrayIndex { get; }
            public string PropertyName { get; }
            public int ArrayIndex { get; }

            private PathSegment(bool isArrayIndex, string propertyName, int arrayIndex)
            {
                IsArrayIndex = isArrayIndex;
                PropertyName = propertyName;
                ArrayIndex = arrayIndex;
            }

            public static PathSegment ForProperty(string name) =>
                new PathSegment(false, name, -1);

            public static PathSegment ForIndex(int index) =>
                new PathSegment(true, null, index);

            public string Format() =>
                IsArrayIndex
                    ? "[" + ArrayIndex.ToString(CultureInfo.InvariantCulture) + "]"
                    : "." + PropertyName;
        }

        private sealed class ParsedReference
        {
            public int StepIndex { get; }
            public List<PathSegment> Segments { get; }
            public string RawExpression { get; }

            public ParsedReference(int stepIndex, List<PathSegment> segments, string rawExpression)
            {
                StepIndex = stepIndex;
                Segments = segments;
                RawExpression = rawExpression;
            }
        }

        /// <summary>
        /// Returns <c>true</c> when <paramref name="token"/> contains any <c>$step[</c> or
        /// <c>${step</c> binding marker inside a string value (up to <see cref="MaxDepth"/>).
        /// Fails closed (<c>true</c>) if nesting exceeds <see cref="MaxDepth"/> so deeply nested
        /// payloads cannot bypass capability gating.
        /// </summary>
        public static bool ContainsBinding(JToken token)
        {
            return ContainsBindingCore(token, 0);
        }

        private static bool ContainsBindingCore(JToken token, int depth)
        {
            if (token == null || token.Type == JTokenType.Null)
                return false;

            if (depth > MaxDepth)
                return true;

            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                {
                    if (ContainsBindingCore(prop.Value, depth + 1))
                        return true;
                }
                return false;
            }

            if (token is JArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                {
                    if (ContainsBindingCore(arr[i], depth + 1))
                        return true;
                }
                return false;
            }

            if (token is JValue val && val.Type == JTokenType.String)
                return HasBindingMarker(val.Value<string>());

            return false;
        }

        /// <summary>
        /// Pre-validates all <c>$step[...]</c> and <c>${step[...]}</c> bindings across every command's
        /// <c>params</c> before any <c>TransactionGroup</c> starts or any command executes.
        /// Rejects malformed syntax, excessive depth/segments, negative indices, self-references,
        /// forward references, and out-of-range step indices.
        /// </summary>
        public static bool ValidateStatic(JArray commandsArr, out int errorIndex, out string error)
        {
            errorIndex = -1;
            error = null;
            if (commandsArr == null)
                return true;

            var totalCount = commandsArr.Count;
            for (var i = 0; i < totalCount; i++)
            {
                var cmdObj = commandsArr[i] as JObject;
                if (cmdObj == null)
                    continue;

                var paramsToken = cmdObj["params"];
                if (paramsToken == null || paramsToken.Type == JTokenType.Null)
                    continue;

                if (!ValidateTokenStatic(paramsToken, i, totalCount, 0, out error))
                {
                    errorIndex = i;
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Resolves all <c>$step[...]</c> and <c>${step[...]}</c> bindings within a cloned copy of
        /// <paramref name="paramsToken"/> using outputs from earlier completed steps.
        /// Never mutates <paramref name="paramsToken"/>.
        /// </summary>
        public static bool TryResolve(
            JToken paramsToken,
            int currentStepIndex,
            JToken[] stepOutputs,
            bool[] stepSucceeded,
            out JToken resolvedToken,
            out string error)
        {
            resolvedToken = null;
            error = null;

            if (paramsToken == null || paramsToken.Type == JTokenType.Null)
            {
                resolvedToken = paramsToken == null ? null : paramsToken.DeepClone();
                return true;
            }

            var clone = paramsToken.DeepClone();
            if (!TryResolveNode(clone, currentStepIndex, stepOutputs, stepSucceeded, 0, out var result, out error))
                return false;

            resolvedToken = result;
            return true;
        }

        private static bool ValidateTokenStatic(
            JToken token,
            int currentStepIndex,
            int totalSteps,
            int depth,
            out string error)
        {
            error = null;
            if (depth > MaxDepth)
            {
                error = $"Step {currentStepIndex} binding error: parameter nesting exceeds maximum depth of {MaxDepth}.";
                return false;
            }

            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                {
                    if (!ValidateTokenStatic(prop.Value, currentStepIndex, totalSteps, depth + 1, out error))
                        return false;
                }
                return true;
            }

            if (token is JArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                {
                    if (!ValidateTokenStatic(arr[i], currentStepIndex, totalSteps, depth + 1, out error))
                        return false;
                }
                return true;
            }

            if (token is JValue val && val.Type == JTokenType.String)
            {
                var raw = val.Value<string>();
                if (!HasBindingMarker(raw))
                    return true;

                if (raw.IndexOf(WholeTokenPrefix, StringComparison.Ordinal) >= 0)
                {
                    if (!TryParseWholeToken(raw, out var reference, out var parseError))
                    {
                        error = $"Step {currentStepIndex} binding error: {parseError}";
                        return false;
                    }

                    return ValidateStepReferenceBounds(reference, currentStepIndex, totalSteps, out error);
                }

                if (!TryScanInterpolations(raw, out var refs, out var scanError))
                {
                    error = $"Step {currentStepIndex} binding error: {scanError}";
                    return false;
                }

                for (var r = 0; r < refs.Count; r++)
                {
                    if (!ValidateStepReferenceBounds(refs[r], currentStepIndex, totalSteps, out error))
                        return false;
                }
            }

            return true;
        }

        private static bool TryResolveNode(
            JToken node,
            int currentStepIndex,
            JToken[] stepOutputs,
            bool[] stepSucceeded,
            int depth,
            out JToken resolved,
            out string error)
        {
            resolved = node;
            error = null;

            if (depth > MaxDepth)
            {
                error = $"Step {currentStepIndex} binding error: parameter nesting exceeds maximum depth of {MaxDepth}.";
                return false;
            }

            if (node is JObject obj)
            {
                var properties = new List<JProperty>(obj.Properties());
                for (var i = 0; i < properties.Count; i++)
                {
                    var prop = properties[i];
                    if (!TryResolveNode(prop.Value, currentStepIndex, stepOutputs, stepSucceeded, depth + 1, out var childResolved, out error))
                        return false;
                    if (!ReferenceEquals(childResolved, prop.Value))
                        prop.Value = childResolved;
                }
                return true;
            }

            if (node is JArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                {
                    var item = arr[i];
                    if (!TryResolveNode(item, currentStepIndex, stepOutputs, stepSucceeded, depth + 1, out var childResolved, out error))
                        return false;
                    if (!ReferenceEquals(childResolved, item))
                        arr[i] = childResolved;
                }
                return true;
            }

            if (node is JValue val && val.Type == JTokenType.String)
            {
                var raw = val.Value<string>();
                if (!HasBindingMarker(raw))
                    return true;

                if (raw.IndexOf(WholeTokenPrefix, StringComparison.Ordinal) >= 0)
                {
                    if (!TryParseWholeToken(raw, out var reference, out var parseError))
                    {
                        error = $"Step {currentStepIndex} binding error: {parseError}";
                        return false;
                    }

                    if (!TryResolveReference(reference, currentStepIndex, stepOutputs, stepSucceeded, out var target, out error))
                        return false;

                    resolved = target.DeepClone();
                    return true;
                }

                if (!TryResolveInterpolations(raw, currentStepIndex, stepOutputs, stepSucceeded, out var interpolated, out error))
                    return false;

                resolved = new JValue(interpolated);
                return true;
            }

            return true;
        }

        private static bool HasBindingMarker(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return false;

            return raw.IndexOf(WholeTokenPrefix, StringComparison.Ordinal) >= 0
                || raw.IndexOf(InterpolationPrefix, StringComparison.Ordinal) >= 0;
        }

        private static bool ValidateStepReferenceBounds(
            ParsedReference reference,
            int currentStepIndex,
            int totalSteps,
            out string error)
        {
            error = null;
            var refIndex = reference.StepIndex;

            if (refIndex == currentStepIndex)
            {
                var allowed = currentStepIndex == 0
                    ? "no earlier steps are available for step 0"
                    : $"only earlier steps (0..{currentStepIndex - 1}) can be referenced";
                error = $"Step {currentStepIndex} cannot reference itself via '{reference.RawExpression}'; {allowed}.";
                return false;
            }

            if (refIndex >= totalSteps)
            {
                var allowed = currentStepIndex == 0
                    ? "none for step 0"
                    : $"0..{currentStepIndex - 1}";
                error = $"Step {currentStepIndex} references out-of-range step {refIndex} via '{reference.RawExpression}' (batch has {totalSteps} command(s); valid earlier indices: {allowed}).";
                return false;
            }

            if (refIndex > currentStepIndex)
            {
                var allowed = currentStepIndex == 0
                    ? "none for step 0"
                    : $"0..{currentStepIndex - 1}";
                error = $"Step {currentStepIndex} cannot forward-reference step {refIndex} via '{reference.RawExpression}'; only earlier steps ({allowed}) can be referenced.";
                return false;
            }

            return true;
        }

        private static bool TryParseWholeToken(string raw, out ParsedReference reference, out string error)
        {
            reference = null;
            error = null;

            if (!raw.StartsWith(WholeTokenPrefix, StringComparison.Ordinal))
            {
                error = $"Invalid step reference syntax in '{raw}': '$step[...]' is only allowed as the entire string value; use '${{step[<index>].<path>}}' for string interpolation.";
                return false;
            }

            var match = WholeTokenRegex.Match(raw);
            if (!match.Success)
            {
                error = $"Invalid step reference syntax '{raw}': expected '$step[<non-negative-int>]' followed by 1..{MaxPathSegments} '.property' or '[index]' path segments.";
                return false;
            }

            return TryBuildParsedReference(raw, match.Groups[1].Value, match.Groups[2].Value, out reference, out error);
        }

        private static bool TryScanInterpolations(string raw, out List<ParsedReference> references, out string error)
        {
            references = new List<ParsedReference>();
            error = null;

            var pos = 0;
            while (pos < raw.Length)
            {
                var start = raw.IndexOf(InterpolationPrefix, pos, StringComparison.Ordinal);
                if (start < 0)
                    break;

                var end = raw.IndexOf('}', start + InterpolationPrefix.Length);
                if (end < 0)
                {
                    error = $"Malformed step interpolation in '{raw}': missing closing '}}' for '{raw.Substring(start)}'.";
                    return false;
                }

                var expr = raw.Substring(start, end - start + 1);
                if (!TryParseInterpolationExpr(expr, out var reference, out error))
                    return false;

                references.Add(reference);
                pos = end + 1;
            }

            return true;
        }

        private static bool TryResolveInterpolations(
            string raw,
            int currentStepIndex,
            JToken[] stepOutputs,
            bool[] stepSucceeded,
            out string result,
            out string error)
        {
            result = null;
            error = null;

            var sb = new StringBuilder(raw.Length + 16);
            var pos = 0;

            while (pos < raw.Length)
            {
                var start = raw.IndexOf(InterpolationPrefix, pos, StringComparison.Ordinal);
                if (start < 0)
                {
                    sb.Append(raw, pos, raw.Length - pos);
                    break;
                }

                if (start > pos)
                    sb.Append(raw, pos, start - pos);

                var end = raw.IndexOf('}', start + InterpolationPrefix.Length);
                if (end < 0)
                {
                    error = $"Step {currentStepIndex} binding error: malformed step interpolation in '{raw}': missing closing '}}' for '{raw.Substring(start)}'.";
                    return false;
                }

                var expr = raw.Substring(start, end - start + 1);
                if (!TryParseInterpolationExpr(expr, out var reference, out var parseError))
                {
                    error = $"Step {currentStepIndex} binding error: {parseError}";
                    return false;
                }

                if (!TryResolveReference(reference, currentStepIndex, stepOutputs, stepSucceeded, out var target, out error))
                    return false;

                if (!TryFormatScalarForInterpolation(target, out var scalarText))
                {
                    var refIndex = reference.StepIndex;
                    var output = stepOutputs != null && refIndex >= 0 && refIndex < stepOutputs.Length
                        ? stepOutputs[refIndex]
                        : null;
                    error = $"Step {currentStepIndex} cannot interpolate '{expr}': expected a scalar value (string, integer, float, boolean, guid, or date) from step {refIndex}, got {DescribeTokenType(target)}.{FormatAvailableTopLevelKeys(output, refIndex)}";
                    return false;
                }

                sb.Append(scalarText);
                pos = end + 1;
            }

            result = sb.ToString();
            return true;
        }

        private static bool TryParseInterpolationExpr(string expr, out ParsedReference reference, out string error)
        {
            reference = null;
            error = null;

            var match = InterpolationExprRegex.Match(expr);
            if (!match.Success)
            {
                error = $"Invalid step interpolation syntax '{expr}': expected '${{step[<non-negative-int>]}}' followed by 1..{MaxPathSegments} '.property' or '[index]' path segments before '}}'.";
                return false;
            }

            return TryBuildParsedReference(expr, match.Groups[1].Value, match.Groups[2].Value, out reference, out error);
        }

        private static bool TryBuildParsedReference(
            string rawExpression,
            string indexText,
            string pathText,
            out ParsedReference reference,
            out string error)
        {
            reference = null;
            error = null;

            if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out var stepIndex) || stepIndex < 0)
            {
                error = $"Invalid step index '{indexText}' in '{rawExpression}'.";
                return false;
            }

            if (!TryParsePathSegments(rawExpression, pathText, out var segments, out error))
                return false;

            reference = new ParsedReference(stepIndex, segments, rawExpression);
            return true;
        }

        private static bool TryParsePathSegments(
            string rawExpression,
            string pathText,
            out List<PathSegment> segments,
            out string error)
        {
            segments = new List<PathSegment>();
            error = null;

            var pos = 0;
            while (pos < pathText.Length)
            {
                if (segments.Count >= MaxPathSegments)
                {
                    error = $"Step reference '{rawExpression}' exceeds the maximum of {MaxPathSegments} path segments.";
                    return false;
                }

                var ch = pathText[pos];
                if (ch == '.')
                {
                    var nameStart = pos + 1;
                    var nameEnd = nameStart;
                    while (nameEnd < pathText.Length && pathText[nameEnd] != '.' && pathText[nameEnd] != '[')
                        nameEnd++;

                    var propName = pathText.Substring(nameStart, nameEnd - nameStart);
                    segments.Add(PathSegment.ForProperty(propName));
                    pos = nameEnd;
                }
                else if (ch == '[')
                {
                    var close = pathText.IndexOf(']', pos + 1);
                    if (close < 0)
                    {
                        error = $"Invalid array index segment in '{rawExpression}'.";
                        return false;
                    }

                    var digits = pathText.Substring(pos + 1, close - pos - 1);
                    if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var arrayIndex) || arrayIndex < 0)
                    {
                        error = $"Invalid array index '{digits}' in '{rawExpression}'.";
                        return false;
                    }

                    segments.Add(PathSegment.ForIndex(arrayIndex));
                    pos = close + 1;
                }
                else
                {
                    error = $"Invalid path segment in '{rawExpression}'.";
                    return false;
                }
            }

            if (segments.Count == 0)
            {
                error = $"Step reference '{rawExpression}' must specify at least one property or array index segment.";
                return false;
            }

            return true;
        }

        private static bool TryResolveReference(
            ParsedReference reference,
            int currentStepIndex,
            JToken[] stepOutputs,
            bool[] stepSucceeded,
            out JToken target,
            out string error)
        {
            target = null;
            error = null;

            var totalSteps = stepOutputs != null ? stepOutputs.Length : 0;
            if (reference.StepIndex >= currentStepIndex || reference.StepIndex < 0 || reference.StepIndex >= totalSteps)
            {
                ValidateStepReferenceBounds(reference, currentStepIndex, totalSteps, out error);
                if (error == null)
                    error = $"Step {currentStepIndex} references invalid step index {reference.StepIndex} via '{reference.RawExpression}'.";
                return false;
            }

            var refIndex = reference.StepIndex;
            if (stepSucceeded == null || refIndex >= stepSucceeded.Length || !stepSucceeded[refIndex])
            {
                error = $"Step {currentStepIndex} cannot resolve '{reference.RawExpression}': referenced step {refIndex} failed or did not succeed.";
                return false;
            }

            var stepOutput = stepOutputs[refIndex];
            if (stepOutput == null || stepOutput.Type == JTokenType.Null)
            {
                error = $"Step {currentStepIndex} cannot resolve '{reference.RawExpression}': step {refIndex} returned no data.";
                return false;
            }

            var current = stepOutput;
            var trace = new StringBuilder("$step[");
            trace.Append(refIndex.ToString(CultureInfo.InvariantCulture));
            trace.Append(']');

            for (var s = 0; s < reference.Segments.Count; s++)
            {
                var seg = reference.Segments[s];
                if (seg.IsArrayIndex)
                {
                    if (!(current is JArray arr))
                    {
                        error = $"Step {currentStepIndex} cannot resolve '{reference.RawExpression}': cannot index [{seg.ArrayIndex}] into {DescribeTokenType(current)} value at '{trace}' in step {refIndex} output.{FormatAvailableTopLevelKeys(stepOutput, refIndex)}";
                        return false;
                    }

                    if (seg.ArrayIndex < 0 || seg.ArrayIndex >= arr.Count)
                    {
                        error = $"Step {currentStepIndex} cannot resolve '{reference.RawExpression}': array index {seg.ArrayIndex} is out of range (length {arr.Count}) at '{trace}' in step {refIndex} output.{FormatAvailableTopLevelKeys(stepOutput, refIndex)}";
                        return false;
                    }

                    current = arr[seg.ArrayIndex];
                    trace.Append(seg.Format());
                }
                else
                {
                    if (!(current is JObject obj))
                    {
                        error = $"Step {currentStepIndex} cannot resolve '{reference.RawExpression}': cannot access property '{seg.PropertyName}' on {DescribeTokenType(current)} value at '{trace}' in step {refIndex} output.{FormatAvailableTopLevelKeys(stepOutput, refIndex)}";
                        return false;
                    }

                    JToken next;
                    if (!obj.TryGetValue(seg.PropertyName, out next))
                    {
                        error = $"Step {currentStepIndex} cannot resolve '{reference.RawExpression}': property '{seg.PropertyName}' not found at '{trace}' in step {refIndex} output.{FormatAvailableTopLevelKeys(stepOutput, refIndex)}";
                        return false;
                    }

                    current = next;
                    trace.Append(seg.Format());
                }

                if (current == null || current.Type == JTokenType.Null)
                {
                    error = $"Step {currentStepIndex} cannot resolve '{reference.RawExpression}': value is null at '{trace}' in step {refIndex} output.{FormatAvailableTopLevelKeys(stepOutput, refIndex)}";
                    return false;
                }
            }

            target = current;
            return true;
        }

        private static bool TryFormatScalarForInterpolation(JToken token, out string text)
        {
            text = null;
            if (!(token is JValue val))
                return false;

            switch (val.Type)
            {
                case JTokenType.String:
                    text = val.Value<string>() ?? string.Empty;
                    return true;
                case JTokenType.Boolean:
                    text = val.Value<bool>() ? "true" : "false";
                    return true;
                case JTokenType.Integer:
                case JTokenType.Float:
                    text = Convert.ToString(val.Value, CultureInfo.InvariantCulture);
                    return text != null;
                case JTokenType.Guid:
                    text = val.Value<Guid>().ToString("D");
                    return true;
                case JTokenType.Date:
                    if (val.Value is DateTime dt)
                    {
                        text = dt.ToString("O", CultureInfo.InvariantCulture);
                        return true;
                    }
                    if (val.Value is DateTimeOffset dto)
                    {
                        text = dto.ToString("O", CultureInfo.InvariantCulture);
                        return true;
                    }
                    text = Convert.ToString(val.Value, CultureInfo.InvariantCulture);
                    return text != null;
                default:
                    return false;
            }
        }

        private static string FormatAvailableTopLevelKeys(JToken stepOutput, int refIndex)
        {
            if (stepOutput is JObject obj)
            {
                var keys = new List<string>();
                foreach (var prop in obj.Properties())
                {
                    keys.Add(prop.Name);
                    if (keys.Count >= 50)
                        break;
                }

                if (keys.Count == 0)
                    return $" Step {refIndex} output object has no properties.";

                return $" Available top-level keys from step {refIndex}: {string.Join(", ", keys)}.";
            }

            if (stepOutput is JArray arr)
                return $" Step {refIndex} output is an array of length {arr.Count}.";

            if (stepOutput != null)
                return $" Step {refIndex} output type is {DescribeTokenType(stepOutput)}.";

            return string.Empty;
        }

        private static string DescribeTokenType(JToken token)
        {
            if (token == null)
                return "null";

            switch (token.Type)
            {
                case JTokenType.Object: return "object";
                case JTokenType.Array: return "array";
                case JTokenType.Integer: return "integer";
                case JTokenType.Float: return "float";
                case JTokenType.String: return "string";
                case JTokenType.Boolean: return "boolean";
                case JTokenType.Null: return "null";
                default: return token.Type.ToString().ToLowerInvariant();
            }
        }
    }
}
