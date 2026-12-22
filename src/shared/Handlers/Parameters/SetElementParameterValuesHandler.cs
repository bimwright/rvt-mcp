using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetElementParameterValuesHandler : IRevitCommand
    {
        public string Name => "set_element_parameter_values";
        public string Description => "Set an instance parameter value for one or more elements.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""elementIds"":{""type"":""array"",""items"":{""type"":""integer""}},""parameterName"":{""type"":""string""},""value"":{""type"":""string""},""valueType"":{""type"":""string"",""enum"":[""auto"",""string"",""integer"",""double"",""elementId"",""display"",""internal""],""default"":""auto""},""dryRun"":{""type"":""boolean"",""default"":false}},""required"":[""elementIds"",""parameterName"",""value""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try
            {
                request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (JsonException ex)
            {
                return CommandResult.Fail("Parameters must be a JSON object: " + ex.Message);
            }

            if (!TryReadElementIds(request, out var elementIds, out var idError))
                return CommandResult.Fail(idError);

            if (elementIds.Count == 0)
                return CommandResult.Fail("elementIds array is required.");

            var parameterName = request.Value<string>("parameterName");
            if (string.IsNullOrWhiteSpace(parameterName))
                return CommandResult.Fail("parameterName is required.");

            var valueToken = request["value"];
            if (valueToken == null || valueToken.Type != JTokenType.String)
                return CommandResult.Fail("value is required and must be a string.");

            var value = valueToken.Value<string>();
            var requestedValueType = request.Value<string>("valueType") ?? "auto";
            requestedValueType = CanonicalizeValueType(requestedValueType.Trim());
            if (!IsSupportedValueType(requestedValueType))
                return CommandResult.Fail("valueType must be one of: auto, string, integer, double, elementId, display, internal.");

            var dryRun = request.Value<bool?>("dryRun") ?? false;
            var updated = new JArray();
            var failed = new JArray();
            var errors = new JArray();

            using (var tx = new Transaction(doc, "MCP: Set element parameter values"))
            {
                try
                {
                    if (!dryRun) tx.Start();

                    foreach (var elementId in elementIds)
                        SetElementParameter(doc, elementId, parameterName, value, requestedValueType, dryRun, updated, failed, errors);

                    // Nothing was set: report a failure instead of a committed no-op (live Revit 2022, 2026-12-10).
                    if (updated.Count == 0)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        return CommandResult.Fail(ParameterUpdateSummary.NoneUpdated("element", elementIds.Count, errors.Values<string>().ToList()));
                    }

                    if (!dryRun)
                    {
                        var status = tx.Commit();
                        if (status != TransactionStatus.Committed)
                            return CommandResult.Fail("Revit did not commit parameter updates. Transaction status: " + status);
                    }
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted())
                        tx.RollBack();

                    return CommandResult.Fail("Failed to set parameter values: " + ex.Message);
                }
            }

            return CommandResult.Ok(new
            {
                requested = elementIds.Count,
                parameterName,
                value,
                valueType = requestedValueType,
                dryRun,
                updatedCount = dryRun ? 0 : updated.Count,
                plannedCount = dryRun ? updated.Count : 0,
                failedCount = failed.Count,
                updated = dryRun ? new JArray() : updated,
                planned = dryRun ? updated : new JArray(),
                failed,
                errors
            });
        }

        private static void SetElementParameter(
            Document doc,
            long elementId,
            string parameterName,
            string value,
            string requestedValueType,
            bool dryRun,
            JArray updated,
            JArray failed,
            JArray errors)
        {
            var result = new JObject
            {
                ["elementId"] = elementId
            };

            try
            {
                var element = doc.GetElement(RevitCompat.ToElementId(elementId));
                if (element == null)
                {
                    AddFailure(result, failed, errors, "Element not found.");
                    return;
                }

                result["name"] = element.Name;
                result["category"] = element.Category?.Name;

                var parameter = element.LookupParameter(parameterName);
                if (parameter == null)
                {
                    AddFailure(result, failed, errors, "Parameter not found.");
                    return;
                }

                result["storageType"] = parameter.StorageType.ToString();
                result["isReadOnly"] = SafeIsReadOnly(parameter);
                result["oldValue"] = GetRawValue(parameter);
                result["oldDisplayValue"] = GetDisplayValue(doc, parameter);

                if (SafeIsReadOnly(parameter))
                {
                    result["newValue"] = result["oldValue"]?.DeepClone();
                    result["newDisplayValue"] = result["oldDisplayValue"]?.DeepClone();
                    AddFailure(result, failed, errors, "Parameter is read-only.");
                    return;
                }

                if (!TrySetParameterValue(parameter, value, requestedValueType, dryRun, result, out var error))
                {
                    result["newValue"] = GetRawValue(parameter);
                    result["newDisplayValue"] = GetDisplayValue(doc, parameter);
                    AddFailure(result, failed, errors, error);
                    return;
                }

                if (dryRun)
                {
                    updated.Add(result);
                    return;
                }

                result["newValue"] = GetRawValue(parameter);
                result["newDisplayValue"] = GetDisplayValue(doc, parameter);
                updated.Add(result);
            }
            catch (Exception ex) when (ParameterWriter.CanContinueAfter(ex))
            {
                if (result["oldDisplayValue"] != null && result["newDisplayValue"] == null)
                    result["newDisplayValue"] = result["oldDisplayValue"]?.DeepClone();

                AddFailure(result, failed, errors, ex.Message);
            }
        }

        private static bool TrySetParameterValue(
            Parameter parameter,
            string value,
            string requestedValueType,
            bool dryRun,
            JObject result,
            out string error)
        {
            error = null;

            var effectiveValueType = ResolveValueType(parameter.StorageType, requestedValueType, out error);
            if (error != null)
                return false;

            result["valueTypeUsed"] = effectiveValueType;

            switch (effectiveValueType)
            {
                case "display":
                    return SetDisplay(parameter, value, dryRun, result, out error);

                case "internal":
                    return SetInternalDouble(parameter, value, dryRun, result, out error);

                case "string":
                    return SetString(parameter, value, dryRun, result, out error);

                case "integer":
                    return SetInteger(parameter, value, dryRun, result, out error);

                case "double":
                    return SetDouble(parameter, value, dryRun, result, out error);

                case "elementId":
                    return SetElementId(parameter, value, dryRun, result, out error);

                default:
                    error = "Unsupported parameter storage type: " + parameter.StorageType;
                    return false;
            }
        }

        private static bool SetDisplay(Parameter parameter, string value, bool dryRun, JObject result, out string error)
        {
            error = null;
            ParameterSpecResolver.Resolve(parameter, out var specId, out var specKind);
            if (specId != null) result["specId"] = specId;
            result["specKind"] = specKind;
            result["inputUnit"] = "projectDisplay";

            if (!ParameterWriter.TryWriteDisplay(parameter, value, dryRun, out var number, out error))
                return false;
            if (dryRun)
                ParameterWriter.AddPlan(result, parameter, number);
            return true;
        }

        private static bool SetInternalDouble(Parameter parameter, string value, bool dryRun, JObject result, out string error)
        {
            error = null;

            if (parameter.StorageType != StorageType.Double)
            {
                error = "valueType internal is incompatible with parameter storage type " + parameter.StorageType + ".";
                return false;
            }

            ParameterSpecResolver.Resolve(parameter, out var specId, out var specKind);
            if (specId != null) result["specId"] = specId;
            result["specKind"] = specKind;

            if (!ParameterUnitConverter.TryParseInternalDouble(value, out var parsed, out error))
                return false;

            result["inputDouble"] = parsed;
            result["inputUnit"] = "internal";
            result["internalDouble"] = parsed;

            return Write(parameter, parsed, dryRun, result, out error);
        }

        private static bool SetString(Parameter parameter, string value, bool dryRun, JObject result, out string error)
        {
            error = null;

            if (parameter.StorageType != StorageType.String)
            {
                error = "valueType string is incompatible with parameter storage type " + parameter.StorageType + ".";
                return false;
            }

            return Write(parameter, value, dryRun, result, out error);
        }

        private static bool SetInteger(Parameter parameter, string value, bool dryRun, JObject result, out string error)
        {
            error = null;

            if (parameter.StorageType != StorageType.Integer)
            {
                error = "valueType integer is incompatible with parameter storage type " + parameter.StorageType + ".";
                return false;
            }

            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                error = "Value must be an integer.";
                return false;
            }

            return Write(parameter, parsed, dryRun, result, out error);
        }

        private static bool SetDouble(Parameter parameter, string value, bool dryRun, JObject result, out string error)
        {
            error = null;

            if (parameter.StorageType != StorageType.Double)
            {
                error = "valueType double is incompatible with parameter storage type " + parameter.StorageType + ".";
                return false;
            }

            ParameterSpecResolver.Resolve(parameter, out var specId, out var specKind);
            if (specId != null) result["specId"] = specId;
            result["specKind"] = specKind;

            if (!ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                    value,
                    specKind,
                    specId,
                    out var parsed,
                    out var internalValue,
                    out var interpretedUnit,
                    out error))
            {
                return false;
            }

            result["inputDouble"] = parsed;
            result["inputUnit"] = interpretedUnit;
            result["internalDouble"] = internalValue;

            return Write(parameter, internalValue, dryRun, result, out error);
        }

        private static bool SetElementId(Parameter parameter, string value, bool dryRun, JObject result, out string error)
        {
            error = null;

            if (parameter.StorageType != StorageType.ElementId)
            {
                error = "valueType elementId is incompatible with parameter storage type " + parameter.StorageType + ".";
                return false;
            }

            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                error = "Value must be an element id integer.";
                return false;
            }

#if !REVIT2024_OR_GREATER
            if (parsed < int.MinValue || parsed > int.MaxValue)
            {
                error = "Element id is outside the Revit 2022 integer range.";
                return false;
            }
#endif

            return Write(parameter, RevitCompat.ToElementId(parsed), dryRun, result, out error);
        }

        private static bool Write(Parameter parameter, object value, bool dryRun, JObject result, out string error)
        {
            if (!ParameterWriter.TryWrite(parameter, value, dryRun, out error))
                return false;
            if (dryRun)
                ParameterWriter.AddPlan(result, parameter, value);
            return true;
        }

        private static string ResolveValueType(StorageType storageType, string requestedValueType, out string error)
        {
            error = null;

            var normalized = CanonicalizeValueType(requestedValueType);
            if (normalized != "auto")
                return normalized;

            switch (storageType)
            {
                case StorageType.String:
                    return "string";
                case StorageType.Integer:
                    return "integer";
                case StorageType.Double:
                    return "double";
                case StorageType.ElementId:
                    return "elementId";
                default:
                    error = "Unsupported parameter storage type: " + storageType + ".";
                    return null;
            }
        }

        private static JToken GetRawValue(Parameter parameter)
        {
            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        var stringValue = parameter.AsString();
                        return stringValue == null ? JValue.CreateNull() : new JValue(stringValue);

                    case StorageType.Integer:
                        return new JValue(parameter.AsInteger());

                    case StorageType.Double:
                        return new JValue(parameter.AsDouble());

                    case StorageType.ElementId:
                        return ToJToken(RevitCompat.GetIdOrNull(parameter.AsElementId()));

                    default:
                        return JValue.CreateNull();
                }
            }
            catch
            {
                return JValue.CreateNull();
            }
        }

        private static string GetDisplayValue(Document doc, Parameter parameter)
        {
            try
            {
                var valueString = parameter.AsValueString();
                if (!string.IsNullOrEmpty(valueString))
                    return valueString;
            }
            catch
            {
            }

            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        return parameter.AsString();

                    case StorageType.Integer:
                        return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);

                    case StorageType.Double:
                        return parameter.AsDouble().ToString("G17", CultureInfo.InvariantCulture);

                    case StorageType.ElementId:
                        var id = parameter.AsElementId();
                        if (id == null)
                            return null;

                        var idValue = RevitCompat.GetId(id);
                        var referencedElement = doc.GetElement(id);
                        return referencedElement == null
                            ? idValue.ToString(CultureInfo.InvariantCulture)
                            : referencedElement.Name + " (" + idValue.ToString(CultureInfo.InvariantCulture) + ")";

                    default:
                        return null;
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool TryReadElementIds(JObject request, out List<long> elementIds, out string error)
        {
            elementIds = new List<long>();
            error = null;

            var token = request["elementIds"];
            if (token == null || token.Type != JTokenType.Array)
            {
                error = "elementIds must be an array of integers.";
                return false;
            }

            var array = (JArray)token;
            for (var i = 0; i < array.Count; i++)
            {
                if (array[i].Type != JTokenType.Integer)
                {
                    error = "elementIds[" + i.ToString(CultureInfo.InvariantCulture) + "] must be an integer.";
                    return false;
                }

                var elementId = array[i].Value<long>();
                if (!RevitCompat.CanRepresentElementId(elementId))
                {
                    error = "elementIds[" + i.ToString(CultureInfo.InvariantCulture) + "] " + RevitCompat.ElementIdRangeError(elementId);
                    return false;
                }

                elementIds.Add(elementId);
            }

            return true;
        }

        private static bool IsSupportedValueType(string valueType)
        {
            return string.Equals(valueType, "auto", StringComparison.OrdinalIgnoreCase)
                || string.Equals(valueType, "string", StringComparison.OrdinalIgnoreCase)
                || string.Equals(valueType, "integer", StringComparison.OrdinalIgnoreCase)
                || string.Equals(valueType, "double", StringComparison.OrdinalIgnoreCase)
                || string.Equals(valueType, "elementId", StringComparison.OrdinalIgnoreCase)
                || string.Equals(valueType, "display", StringComparison.OrdinalIgnoreCase)
                || string.Equals(valueType, "internal", StringComparison.OrdinalIgnoreCase);
        }

        private static string CanonicalizeValueType(string valueType)
        {
            if (string.Equals(valueType, "elementId", StringComparison.OrdinalIgnoreCase))
                return "elementId";

            return (valueType ?? "auto").ToLowerInvariant();
        }

        private static bool SafeIsReadOnly(Parameter parameter)
        {
            try
            {
                return parameter?.IsReadOnly ?? false;
            }
            catch
            {
                return false;
            }
        }

        private static void AddFailure(JObject result, JArray failed, JArray errors, string reason)
        {
            result["error"] = reason;
            failed.Add(result);

            var elementId = result["elementId"]?.ToString(Formatting.None) ?? "(unknown)";
            errors.Add(elementId + ": " + reason);
        }

        private static JToken ToJToken(long? value)
        {
            return value.HasValue ? new JValue(value.Value) : JValue.CreateNull();
        }
    }
}
