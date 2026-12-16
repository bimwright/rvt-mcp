using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Presentation.History
{
    public enum ActivityInputValueState
    {
        Passed,
        Default,
        Omitted,
        Unknown
    }

    public sealed class ActivityInputParameter
    {
        public string Name { get; }
        public string TypeDisplay { get; }
        public bool IsRequired { get; }
        public bool IsExtra { get; }
        public bool HasDefault { get; }
        public string DefaultDisplay { get; }
        public string Description { get; }
        public ActivityInputValueState State { get; }
        public string ValueDisplay { get; }
        public bool IsMultiline { get; }
        public bool IsStringValue { get; }

        public ActivityInputParameter(
            string name,
            string typeDisplay,
            bool isRequired,
            bool isExtra,
            bool hasDefault,
            string defaultDisplay,
            string description,
            ActivityInputValueState state,
            string valueDisplay,
            bool isMultiline,
            bool isStringValue = false)
        {
            Name = name ?? string.Empty;
            TypeDisplay = typeDisplay ?? "any";
            IsRequired = isRequired;
            IsExtra = isExtra;
            HasDefault = hasDefault;
            DefaultDisplay = defaultDisplay;
            Description = description;
            State = state;
            ValueDisplay = valueDisplay;
            IsMultiline = isMultiline;
            IsStringValue = isStringValue;
        }
    }

    public sealed class ActivityInputModel
    {
        public bool HasSchema { get; }
        public bool TakesNoInput { get; }
        public bool ParamsTruncated { get; }
        public bool ParseFailed { get; }
        public string RawParamsFallback { get; }
        public int PassedCount { get; }
        public int DefaultCount { get; }
        public int OmittedCount { get; }
        public IReadOnlyList<ActivityInputParameter> Parameters { get; }

        public ActivityInputModel(
            bool hasSchema,
            bool takesNoInput,
            bool paramsTruncated,
            bool parseFailed,
            string rawParamsFallback,
            IReadOnlyList<ActivityInputParameter> parameters)
        {
            HasSchema = hasSchema;
            TakesNoInput = takesNoInput;
            ParamsTruncated = paramsTruncated;
            ParseFailed = parseFailed;
            RawParamsFallback = rawParamsFallback;
            Parameters = parameters ?? Array.Empty<ActivityInputParameter>();

            var passed = 0;
            var defaulted = 0;
            var omitted = 0;
            for (var i = 0; i < Parameters.Count; i++)
            {
                switch (Parameters[i].State)
                {
                    case ActivityInputValueState.Passed: passed++; break;
                    case ActivityInputValueState.Default: defaulted++; break;
                    case ActivityInputValueState.Omitted: omitted++; break;
                }
            }
            PassedCount = passed;
            DefaultCount = defaulted;
            OmittedCount = omitted;
        }
    }

    /// <summary>
    /// Host-free inspector that combines a tool's JSON Schema (<c>IRevitCommand.ParametersSchema</c>)
    /// with the actual <c>ParamsJson</c> passed by the agent to produce typed signature &amp; call rows.
    /// </summary>
    public static class ActivityInputInspector
    {
        public static ActivityInputModel Inspect(string schemaJson, string paramsJson, bool paramsTruncated = false)
        {
            var hasSchema = TryParseSchema(schemaJson, out var schemaProps, out var requiredNames);
            var takesNoInput = hasSchema && schemaProps.Count == 0;

            var hasRawParams = !string.IsNullOrWhiteSpace(paramsJson);
            JObject passedObj = null;
            var parseFailed = false;
            if (hasRawParams)
            {
                try
                {
                    var token = JToken.Parse(paramsJson);
                    passedObj = token as JObject;
                    if (passedObj == null)
                        parseFailed = true;
                }
                catch
                {
                    parseFailed = true;
                }
            }

            if (parseFailed)
            {
                var schemaOnlyRows = hasSchema
                    ? BuildSchemaOnlyRows(schemaProps, requiredNames)
                    : Array.Empty<ActivityInputParameter>();
                return new ActivityInputModel(
                    hasSchema: hasSchema,
                    takesNoInput: takesNoInput,
                    paramsTruncated: paramsTruncated,
                    parseFailed: true,
                    rawParamsFallback: paramsJson,
                    parameters: schemaOnlyRows);
            }

            var passedMap = new Dictionary<string, JProperty>(StringComparer.Ordinal);
            var passedOrder = new List<JProperty>();
            if (passedObj != null)
            {
                foreach (var prop in passedObj.Properties())
                {
                    passedMap[prop.Name] = prop;
                    passedOrder.Add(prop);
                }
            }

            var passedRows = new List<ActivityInputParameter>();
            var defaultRows = new List<ActivityInputParameter>();
            var omittedRows = new List<ActivityInputParameter>();
            var matchedKeys = new HashSet<string>(StringComparer.Ordinal);

            if (hasSchema)
            {
                for (var i = 0; i < schemaProps.Count; i++)
                {
                    var sp = schemaProps[i];
                    var isRequired = requiredNames.Contains(sp.Name);
                    var typeDisplay = FormatSchemaType(sp.Schema);
                    JToken defaultToken = null;
                    var hasDefault = sp.Schema != null && sp.Schema.TryGetValue("default", out defaultToken);
                    var defaultDisplay = hasDefault ? FormatValueCompact(defaultToken) : null;
                    var description = ReadString(sp.Schema, "description");

                    if (passedMap.TryGetValue(sp.Name, out var passedProp))
                    {
                        matchedKeys.Add(sp.Name);
                        var formatted = FormatPassedValue(passedProp.Value, out var multiline);
                        var isString = passedProp.Value != null && passedProp.Value.Type == JTokenType.String;
                        passedRows.Add(new ActivityInputParameter(
                            sp.Name, typeDisplay, isRequired, isExtra: false,
                            hasDefault, defaultDisplay, description,
                            ActivityInputValueState.Passed, formatted, multiline, isString));
                    }
                    else if (hasDefault)
                    {
                        defaultRows.Add(new ActivityInputParameter(
                            sp.Name, typeDisplay, isRequired, isExtra: false,
                            hasDefault: true, defaultDisplay, description,
                            ActivityInputValueState.Default, defaultDisplay, isMultiline: false));
                    }
                    else
                    {
                        omittedRows.Add(new ActivityInputParameter(
                            sp.Name, typeDisplay, isRequired, isExtra: false,
                            hasDefault: false, defaultDisplay: null, description,
                            ActivityInputValueState.Omitted, valueDisplay: null, isMultiline: false));
                    }
                }
            }

            // Append any passed parameters not declared in the schema (or all passed params when no schema).
            for (var i = 0; i < passedOrder.Count; i++)
            {
                var prop = passedOrder[i];
                if (matchedKeys.Contains(prop.Name)) continue;
                var inferredType = InferValueType(prop.Value);
                var formatted = FormatPassedValue(prop.Value, out var multiline);
                var isString = prop.Value != null && prop.Value.Type == JTokenType.String;
                passedRows.Add(new ActivityInputParameter(
                    prop.Name, inferredType, isRequired: false, isExtra: hasSchema,
                    hasDefault: false, defaultDisplay: null, description: null,
                    ActivityInputValueState.Passed, formatted, multiline, isString));
            }

            var combined = new List<ActivityInputParameter>(passedRows.Count + defaultRows.Count + omittedRows.Count);
            combined.AddRange(passedRows);
            combined.AddRange(defaultRows);
            combined.AddRange(omittedRows);

            return new ActivityInputModel(
                hasSchema: hasSchema,
                takesNoInput: takesNoInput,
                paramsTruncated: paramsTruncated,
                parseFailed: false,
                rawParamsFallback: paramsTruncated ? paramsJson : null,
                parameters: combined);
        }

        private static IReadOnlyList<ActivityInputParameter> BuildSchemaOnlyRows(
            List<(string Name, JObject Schema)> schemaProps,
            HashSet<string> requiredNames)
        {
            var rows = new List<ActivityInputParameter>(schemaProps.Count);
            for (var i = 0; i < schemaProps.Count; i++)
            {
                var sp = schemaProps[i];
                var isRequired = requiredNames.Contains(sp.Name);
                var typeDisplay = FormatSchemaType(sp.Schema);
                JToken defaultToken = null;
                var hasDefault = sp.Schema != null && sp.Schema.TryGetValue("default", out defaultToken);
                var defaultDisplay = hasDefault ? FormatValueCompact(defaultToken) : null;
                var description = ReadString(sp.Schema, "description");
                rows.Add(new ActivityInputParameter(
                    sp.Name, typeDisplay, isRequired, isExtra: false,
                    hasDefault, defaultDisplay, description,
                    ActivityInputValueState.Unknown,
                    valueDisplay: null,
                    isMultiline: false));
            }
            return rows;
        }

        private static bool TryParseSchema(
            string schemaJson,
            out List<(string Name, JObject Schema)> properties,
            out HashSet<string> required)
        {
            properties = new List<(string, JObject)>();
            required = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(schemaJson))
                return false;

            try
            {
                var root = JObject.Parse(schemaJson);
                if (root["required"] is JArray reqArray)
                {
                    foreach (var item in reqArray)
                    {
                        if (item.Type != JTokenType.String) continue;
                        var name = item.Value<string>();
                        if (!string.IsNullOrWhiteSpace(name))
                            required.Add(name);
                    }
                }

                if (root["properties"] is JObject propsObj)
                {
                    foreach (var prop in propsObj.Properties())
                        properties.Add((prop.Name, prop.Value as JObject));
                    return true;
                }

                // Bare "{}" or {"type":"object"} without properties means no parameters.
                var rootType = ReadString(root, "type");
                return root.Count == 0 || string.Equals(rootType, "object", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string FormatSchemaType(JObject propSchema)
        {
            if (propSchema == null) return "any";

            if (propSchema["enum"] is JArray enumArr && enumArr.Count > 0)
            {
                var values = new List<string>();
                var cap = Math.Min(enumArr.Count, 5);
                for (var i = 0; i < cap; i++)
                    values.Add(FormatValueCompact(enumArr[i]));
                var suffix = enumArr.Count > cap ? " | …" : string.Empty;
                return "enum(" + string.Join(" | ", values) + suffix + ")";
            }

            var typeToken = propSchema["type"];
            string baseType;
            if (typeToken is JArray typeArr && typeArr.Count > 0)
            {
                baseType = string.Join(" | ", typeArr
                    .Where(t => t.Type == JTokenType.String)
                    .Select(t => t.Value<string>())
                    .Where(s => !string.IsNullOrEmpty(s)));
                if (string.IsNullOrEmpty(baseType)) baseType = "any";
            }
            else if (typeToken != null && typeToken.Type == JTokenType.String)
            {
                baseType = typeToken.Value<string>() ?? "any";
            }
            else
            {
                baseType = "any";
            }

            if (string.Equals(baseType, "array", StringComparison.OrdinalIgnoreCase))
            {
                var itemSchema = propSchema["items"] as JObject;
                var itemType = itemSchema != null ? FormatSchemaType(itemSchema) : "any";
                return "list<" + itemType + ">";
            }

            var min = propSchema["minimum"];
            var max = propSchema["maximum"];
            if (min != null || max != null)
            {
                var minStr = min != null ? Convert.ToString(min, CultureInfo.InvariantCulture) : null;
                var maxStr = max != null ? Convert.ToString(max, CultureInfo.InvariantCulture) : null;
                if (minStr != null && maxStr != null) return baseType + " [" + minStr + ".." + maxStr + "]";
                if (minStr != null) return baseType + " [>=" + minStr + "]";
                return baseType + " [<=" + maxStr + "]";
            }

            return baseType;
        }

        public static string InferValueType(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "null";
            switch (token.Type)
            {
                case JTokenType.String: return "string";
                case JTokenType.Integer: return "integer";
                case JTokenType.Float: return "number";
                case JTokenType.Boolean: return "boolean";
                case JTokenType.Object: return "object";
                case JTokenType.Array:
                    var arr = (JArray)token;
                    if (arr.Count == 0) return "list<any>";
                    var distinct = arr.Select(InferValueType).Distinct(StringComparer.Ordinal).ToList();
                    return distinct.Count == 1 ? "list<" + distinct[0] + ">" : "list<any>";
                default:
                    return "any";
            }
        }

        private static string FormatPassedValue(JToken token, out bool isMultiline)
        {
            isMultiline = false;
            if (token == null || token.Type == JTokenType.Null)
                return "null";

            if (token.Type == JTokenType.String)
            {
                var raw = token.Value<string>() ?? string.Empty;
                if (raw.IndexOf('\n') >= 0 || raw.IndexOf('\r') >= 0)
                {
                    isMultiline = true;
                    return raw;
                }
                return JsonConvert.SerializeObject(raw);
            }

            if (token.Type == JTokenType.Boolean)
                return token.Value<bool>() ? "true" : "false";

            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
                return Convert.ToString(((JValue)token).Value, CultureInfo.InvariantCulture);

            if (token.Type == JTokenType.Array)
            {
                var arr = (JArray)token;
                var allSimple = arr.All(t => t.Type != JTokenType.Object && t.Type != JTokenType.Array);
                if (allSimple)
                {
                    var compact = JsonConvert.SerializeObject(arr, Formatting.None);
                    if (compact.Length <= 72)
                        return compact;
                }
                isMultiline = true;
                return JsonConvert.SerializeObject(arr, Formatting.Indented);
            }

            if (token.Type == JTokenType.Object)
            {
                var obj = (JObject)token;
                if (obj.Count == 0) return "{}";
                var compact = JsonConvert.SerializeObject(obj, Formatting.None);
                if (compact.Length <= 64 && obj.Properties().All(p => p.Value.Type != JTokenType.Object && p.Value.Type != JTokenType.Array))
                    return compact;
                isMultiline = true;
                return JsonConvert.SerializeObject(obj, Formatting.Indented);
            }

            return JsonConvert.SerializeObject(token, Formatting.None);
        }

        private static string ReadString(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        private static string FormatValueCompact(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "null";
            if (token.Type == JTokenType.Boolean) return token.Value<bool>() ? "true" : "false";
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
                return Convert.ToString(((JValue)token).Value, CultureInfo.InvariantCulture);
            return JsonConvert.SerializeObject(token, Formatting.None);
        }
    }
}
