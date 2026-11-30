using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    public class SchemaValidationResult
    {
        public bool IsValid { get; set; }
        public string Error { get; set; }
        public string Suggestion { get; set; }
        public string Hint { get; set; }

        public static SchemaValidationResult Ok() =>
            new SchemaValidationResult { IsValid = true };

        public static SchemaValidationResult Fail(string error, string suggestion, string hint) =>
            new SchemaValidationResult
            {
                IsValid = false,
                Error = error,
                Suggestion = suggestion,
                Hint = hint,
            };
    }

    /// <summary>
    /// S6 strict schema validator (aspect #5 §S6) — fails fast with error-as-teacher response.
    /// Handles the subset of JSON Schema actually produced by handler <c>ParametersSchema</c>:
    /// <c>type</c>, <c>required</c>, <c>enum</c>, <c>array.items.type</c>, and for object items one
    /// level of <c>required</c>, property <c>type</c> and <c>enum</c>. The hint repeats what the
    /// schema allows for the failing field.
    /// Avoids the commercial Newtonsoft.Json.Schema dependency so Apache-2.0 redistribution stays clean.
    /// </summary>
    public static class SchemaValidator
    {
        private const string DefaultHint = "See tool description Example section";

        private static readonly HashSet<string> SafetyOrScopeKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "dryrun",
            "confirm",
            "scope",
            "viewid",
            "viewonly",
            "cascadedeleteinstances",
            "overwriteexisting",
            "allowinplace",
            "force",
            "limit",
            "maxviews"
        };

        public static SchemaValidationResult Validate(string schemaJson, string paramsJson)
            => Validate(schemaJson, paramsJson, rejectUnknownKeys: false, rejectSafetyScopeKeys: false);

        public static SchemaValidationResult Validate(
            string schemaJson,
            string paramsJson,
            bool rejectUnknownKeys,
            bool rejectSafetyScopeKeys = false)
        {
            // Empty schema = accept any params (matches handlers that declare "{}")
            if (string.IsNullOrWhiteSpace(schemaJson) || schemaJson.Trim() == "{}")
                return SchemaValidationResult.Ok();

            JObject schema;
            try { schema = JObject.Parse(schemaJson); }
            catch { return SchemaValidationResult.Ok(); } // malformed schema = fail-open (internal bug, not user's fault)

            JObject parameters;
            try
            {
                parameters = string.IsNullOrWhiteSpace(paramsJson)
                    ? new JObject()
                    : JObject.Parse(paramsJson);
            }
            catch (JsonException ex)
            {
                return SchemaValidationResult.Fail(
                    "Parameters must be a JSON object: " + ex.Message,
                    "Pass params as a JSON object: {\"field\": value, ...}",
                    DefaultHint);
            }

            var requiredSet = new HashSet<string>(GetRequiredFields(schema), StringComparer.Ordinal);
            foreach (var required in requiredSet)
            {
                if (parameters[required] == null)
                    return SchemaValidationResult.Fail(
                        $"Parameter validation failed: required field '{required}' is missing",
                        $"Add '{required}' to your params: {BuildHint(schema, required)}",
                        FieldHint(schema, required));
            }

            var properties = schema["properties"] as JObject;
            if (properties == null) return SchemaValidationResult.Ok();

            var extraAllowed = schema["additionalProperties"] != null
                && schema["additionalProperties"].Type == JTokenType.Boolean
                && schema["additionalProperties"].Value<bool>();
            if (!extraAllowed && (rejectUnknownKeys || rejectSafetyScopeKeys))
            {
                var declaredNames = properties.Properties().Select(p => p.Name).ToList();
                foreach (var incoming in parameters.Properties())
                {
                    if (properties[incoming.Name] != null) continue;
                    var suggestion = SuggestDeclaredName(incoming.Name, declaredNames);
                    var isSafetyScope = SafetyOrScopeKeys.Contains(NormalizeKey(incoming.Name))
                        || (suggestion != null && SafetyOrScopeKeys.Contains(NormalizeKey(suggestion)));
                    if (!rejectUnknownKeys && !isSafetyScope) continue;

                    var fixHint = suggestion != null
                        ? $"Rename '{incoming.Name}' to '{suggestion}'."
                        : $"Remove unrecognized field '{incoming.Name}'.";
                    return SchemaValidationResult.Fail(
                        $"INVALID_ARGUMENT: Parameter validation failed: unknown field '{incoming.Name}' is not declared for this command",
                        fixHint,
                        "Declared fields: " + string.Join(", ", declaredNames));
                }
            }

            foreach (var prop in properties.Properties())
            {
                var name = prop.Name;
                var actual = parameters[name];
                if (actual == null) continue; // optional + absent = OK
                if (actual.Type == JTokenType.Null && !requiredSet.Contains(name)) continue;

                var propSchema = prop.Value as JObject;
                if (propSchema == null) continue;

                var expectedTypes = GetExpectedTypes(propSchema);
                var expectedTypeLabel = expectedTypes.Count > 0 ? string.Join("|", expectedTypes) : null;
                if (!IsTypeMatch(expectedTypes, actual))
                    return SchemaValidationResult.Fail(
                        $"Parameter validation failed: field '{name}' must be {expectedTypeLabel}, got {GetJsonType(actual)}",
                        $"Pass {name} as {expectedTypeLabel}: {BuildHint(schema, name)}",
                        FieldHint(schema, name));

                var enumArr = propSchema["enum"] as JArray;
                if (enumArr != null && enumArr.Count > 0 && expectedTypes.Contains("string") && actual.Type == JTokenType.String)
                {
                    var value = actual.Value<string>();
                    var matched = false;
                    foreach (var item in enumArr)
                    {
                        if (string.Equals(item.Value<string>(), value, StringComparison.Ordinal))
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (!matched)
                    {
                        var allowed = string.Join(", ", FormatEnum(enumArr));
                        return SchemaValidationResult.Fail(
                            $"Parameter validation failed: field '{name}' = '{value}' not in allowed values [{allowed}]",
                            $"Pick one of: [{allowed}]",
                            FieldHint(schema, name));
                    }
                }

                if (expectedTypes.Contains("array") && actual.Type == JTokenType.Array)
                {
                    var items = propSchema["items"] as JObject;
                    var itemType = items?.Value<string>("type");
                    if (!string.IsNullOrEmpty(itemType))
                    {
                        var arr = (JArray)actual;
                        for (var i = 0; i < arr.Count; i++)
                        {
                            if (!IsTypeMatch(itemType, arr[i]))
                                return SchemaValidationResult.Fail(
                                    $"Parameter validation failed: field '{name}[{i}]' must be {itemType}, got {GetJsonType(arr[i])}",
                                    $"Pass {name} as array of {itemType}",
                                    FieldHint(schema, name));
                            if (itemType == "object")
                            {
                                var itemError = ValidateObjectItem(items, (JObject)arr[i], $"{name}[{i}]");
                                if (itemError != null)
                                    return SchemaValidationResult.Fail(itemError.Value.Error, itemError.Value.Suggestion, FieldHint(schema, name));
                            }
                        }
                    }
                }
            }

            return SchemaValidationResult.Ok();
        }

        /// <summary>One level of an object item: required fields, property types and string enums.</summary>
        private static (string Error, string Suggestion)? ValidateObjectItem(JObject itemSchema, JObject item, string path)
        {
            foreach (var required in GetRequiredFields(itemSchema))
            {
                if (item[required] == null)
                    return ($"Parameter validation failed: required field '{path}.{required}' is missing",
                        $"Add '{required}' to each item: {Describe(itemSchema)}");
            }

            var properties = itemSchema["properties"] as JObject;
            if (properties == null) return null;
            foreach (var prop in properties.Properties())
            {
                var actual = item[prop.Name];
                var propSchema = prop.Value as JObject;
                if (actual == null || propSchema == null) continue;

                var expectedType = propSchema.Value<string>("type");
                if (!IsTypeMatch(expectedType, actual))
                    return ($"Parameter validation failed: field '{path}.{prop.Name}' must be {expectedType}, got {GetJsonType(actual)}",
                        $"Pass {prop.Name} as {expectedType}");

                var enumArr = propSchema["enum"] as JArray;
                if (enumArr != null && enumArr.Count > 0 && expectedType == "string"
                    && !enumArr.Any(e => string.Equals(e.Value<string>(), actual.Value<string>(), StringComparison.Ordinal)))
                {
                    var allowed = string.Join(", ", FormatEnum(enumArr));
                    return ($"Parameter validation failed: field '{path}.{prop.Name}' = '{actual.Value<string>()}' not in allowed values [{allowed}]",
                        $"Pick one of: [{allowed}]");
                }
            }
            return null;
        }

        /// <summary>What the schema allows for one top-level field, or the default hint when it is not described.</summary>
        private static string FieldHint(JObject schema, string fieldName)
        {
            var prop = (schema["properties"] as JObject)?[fieldName] as JObject;
            return prop == null ? DefaultHint : fieldName + ": " + Describe(prop);
        }

        /// <summary>
        /// A short description of a property schema: its allowed values, the fields of an object
        /// (required ones marked) or the items of an array.
        /// </summary>
        private static string Describe(JObject propSchema)
        {
            var enumArr = propSchema["enum"] as JArray;
            if (enumArr != null && enumArr.Count > 0)
                return "one of [" + string.Join(", ", FormatEnum(enumArr)) + "]";

            var types = GetExpectedTypes(propSchema);
            var type = types.Count > 0 ? string.Join("|", types) : "any";
            if (type == "array" && propSchema["items"] is JObject items)
                return "array of " + Describe(items);
            if (type == "object" && propSchema["properties"] is JObject props && props.HasValues)
            {
                var required = new HashSet<string>(GetRequiredFields(propSchema), StringComparer.Ordinal);
                var fields = props.Properties().Select(p =>
                    p.Name + (required.Contains(p.Name) ? " (required)" : "") + ": "
                    + (p.Value is JObject s ? DescribeShallow(s) : "any"));
                return "{" + string.Join(", ", fields) + "}";
            }
            return type;
        }

        // Nested objects and arrays inside an item are named by type only, to keep the hint short.
        private static string DescribeShallow(JObject propSchema)
        {
            var enumArr = propSchema["enum"] as JArray;
            if (enumArr != null && enumArr.Count > 0)
                return "one of [" + string.Join(", ", FormatEnum(enumArr)) + "]";
            return propSchema.Value<string>("type") ?? "any";
        }

        private static List<string> GetRequiredFields(JObject schema)
        {
            var result = new List<string>();
            var arr = schema["required"] as JArray;
            if (arr == null) return result;
            foreach (var t in arr)
            {
                var s = t.Value<string>();
                if (!string.IsNullOrEmpty(s)) result.Add(s);
            }
            return result;
        }

        private static List<string> GetExpectedTypes(JObject propSchema)
        {
            var result = new List<string>();
            var typeToken = propSchema["type"];
            if (typeToken == null) return result;
            if (typeToken.Type == JTokenType.String)
            {
                var s = typeToken.Value<string>();
                if (!string.IsNullOrEmpty(s)) result.Add(s);
            }
            else if (typeToken is JArray arr)
            {
                foreach (var item in arr)
                {
                    var s = item.Value<string>();
                    if (!string.IsNullOrEmpty(s)) result.Add(s);
                }
            }
            return result;
        }

        private static bool IsTypeMatch(List<string> expectedTypes, JToken token)
        {
            if (expectedTypes == null || expectedTypes.Count == 0) return true;
            foreach (var expected in expectedTypes)
            {
                if (IsTypeMatch(expected, token)) return true;
            }
            return false;
        }

        private static bool IsTypeMatch(string expected, JToken token)
        {
            if (string.IsNullOrEmpty(expected)) return true;
            switch (expected)
            {
                case "string":  return token.Type == JTokenType.String;
                case "number":  return token.Type == JTokenType.Float || token.Type == JTokenType.Integer;
                case "integer": return token.Type == JTokenType.Integer;
                case "boolean": return token.Type == JTokenType.Boolean;
                case "array":   return token.Type == JTokenType.Array;
                case "object":  return token.Type == JTokenType.Object;
                case "null":    return token.Type == JTokenType.Null;
                default:        return true; // unknown schema type = accept (future-compat)
            }
        }

        private static string GetJsonType(JToken token)
        {
            switch (token.Type)
            {
                case JTokenType.String:  return "string";
                case JTokenType.Float:   return "number";
                case JTokenType.Integer: return "integer";
                case JTokenType.Boolean: return "boolean";
                case JTokenType.Array:   return "array";
                case JTokenType.Object:  return "object";
                case JTokenType.Null:    return "null";
                default:                 return token.Type.ToString().ToLower();
            }
        }

        private static IEnumerable<string> FormatEnum(JArray enumArr)
        {
            foreach (var item in enumArr)
                yield return "\"" + item.Value<string>() + "\"";
        }

        private static string NormalizeKey(string key) =>
            (key ?? string.Empty).Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();

        private static string SuggestDeclaredName(string key, List<string> declaredNames)
        {
            var normalized = NormalizeKey(key);
            foreach (var name in declaredNames)
            {
                if (NormalizeKey(name) == normalized)
                    return name;
            }
            return null;
        }

        private static string BuildHint(JObject schema, string fieldName)
        {
            var prop = (schema["properties"] as JObject)?[fieldName] as JObject;
            if (prop == null) return "{\"" + fieldName + "\": ...}";

            var types = GetExpectedTypes(prop);
            var primaryType = types.Count > 0 ? types[0] : null;
            string example;
            switch (primaryType)
            {
                case "string":  example = "\"value\""; break;
                case "number":  example = "3000"; break;
                case "integer": example = "42"; break;
                case "boolean": example = "true"; break;
                case "array":   example = "[...]"; break;
                case "object":  example = "{...}"; break;
                default:        example = "..."; break;
            }
            return "{\"" + fieldName + "\": " + example + "}";
        }
    }
}
