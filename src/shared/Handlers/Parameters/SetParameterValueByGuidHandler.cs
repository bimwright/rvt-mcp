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
    public class SetParameterValueByGuidHandler : IRevitCommand
    {
        public string Name => "set_parameter_value_by_guid";
        public string Description => "Set shared parameter value by its GUID for one or more elements.";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""required"": [""elementIds"", ""guid"", ""value""],
  ""properties"": {
    ""elementIds"": { ""type"": ""array"", ""items"": { ""type"": ""integer"" } },
    ""guid"": { ""type"": ""string"" },
    ""value"": {
      ""type"": ""string"",
      ""description"": ""String transport value parsed according to parameter storage type.""
    },
    ""valueType"": {
      ""type"": ""string"",
      ""enum"": [""auto"", ""string"", ""integer"", ""double"", ""elementId"", ""display"", ""internal""],
      ""default"": ""auto""
    },
    ""unit"": {
      ""type"": ""string"",
      ""enum"": [""auto"", ""internal"", ""mm"", ""cm"", ""m"", ""in"", ""ft"", ""mm2"", ""cm2"", ""m2"", ""in2"", ""ft2"", ""mm3"", ""m3"", ""in3"", ""ft3"", ""deg"", ""rad""],
      ""default"": ""auto""
    },
    ""target"": {
      ""type"": ""string"",
      ""enum"": [""auto"", ""instance"", ""type""],
      ""default"": ""auto""
    },
    ""allOrNothing"": { ""type"": ""boolean"", ""default"": true },
    ""dryRun"": { ""type"": ""boolean"", ""default"": false }
  }
}";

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

            var elementIdsInput = request["elementIds"]?.ToObject<long[]>();
            var guidInput = request.Value<string>("guid");
            var valueToken = request["value"];
            var valueType = request.Value<string>("valueType") ?? "auto";
            var unit = request.Value<string>("unit") ?? "auto";
            var target = request.Value<string>("target") ?? "auto";
            var allOrNothing = request.Value<bool?>("allOrNothing") ?? true;
            var dryRun = request.Value<bool?>("dryRun") ?? false;

            if (elementIdsInput == null || elementIdsInput.Length == 0)
                return CommandResult.Fail("elementIds is required and cannot be empty.");

            if (string.IsNullOrWhiteSpace(guidInput) || !Guid.TryParse(guidInput, out var guidObj))
                return CommandResult.Fail("A valid guid is required.");

            if (valueToken == null || valueToken.Type != JTokenType.String)
                return CommandResult.Fail("value is required and must be a string.");

            var valueStr = valueToken.Value<string>();

            // Pre-validate all element IDs can be represented
            foreach (var idVal in elementIdsInput)
            {
                if (!RevitCompat.CanRepresentElementId(idVal))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(idVal));
            }

            var updated = new List<object>();
            var failed = new List<object>();
            var skippedDuplicateTypeIds = new List<long>();
            var processedTypeIds = new HashSet<long>();
            var warnings = new List<string>();

            // 1. Resolve target parameter for each element, check existence & write-ability
            var targets = new List<ParameterTargetInfo>();
            for (int i = 0; i < elementIdsInput.Length; i++)
            {
                var elId = elementIdsInput[i];
                var element = doc.GetElement(RevitCompat.ToElementId(elId));
                if (element == null)
                {
                    failed.Add(new { elementId = elId, error = "Element not found." });
                    continue;
                }

                Parameter parameter = null;
                string targetUsed = "instance";
                Element resolvedTargetElement = element;

                if (string.Equals(target, "instance", StringComparison.OrdinalIgnoreCase))
                {
                    parameter = element.get_Parameter(guidObj);
                }
                else if (string.Equals(target, "type", StringComparison.OrdinalIgnoreCase))
                {
                    var typeId = element.GetTypeId();
                    if (typeId != ElementId.InvalidElementId)
                    {
                        var typeElement = doc.GetElement(typeId);
                        if (typeElement != null)
                        {
                            parameter = typeElement.get_Parameter(guidObj);
                            targetUsed = "type";
                            resolvedTargetElement = typeElement;
                        }
                    }
                }
                else // auto
                {
                    parameter = element.get_Parameter(guidObj);
                    if (parameter == null)
                    {
                        var typeId = element.GetTypeId();
                        if (typeId != ElementId.InvalidElementId)
                        {
                            var typeElement = doc.GetElement(typeId);
                            if (typeElement != null)
                            {
                                parameter = typeElement.get_Parameter(guidObj);
                                if (parameter != null)
                                {
                                    targetUsed = "type";
                                    resolvedTargetElement = typeElement;
                                }
                            }
                        }
                    }
                    else
                    {
                        // Check if type parameter also exists to warn
                        var typeId = element.GetTypeId();
                        if (typeId != ElementId.InvalidElementId)
                        {
                            var typeElement = doc.GetElement(typeId);
                            if (typeElement != null && typeElement.get_Parameter(guidObj) != null)
                            {
                                warnings.Add($"Element {elId} has both instance and type parameter for GUID {guidInput}. Preferring instance.");
                            }
                        }
                    }
                }

                if (parameter == null)
                {
                    failed.Add(new { elementId = elId, error = $"Parameter GUID {guidInput} not found on this element or its type." });
                    continue;
                }

                if (parameter.IsReadOnly)
                {
                    failed.Add(new { elementId = elId, error = "Parameter is read-only." });
                    continue;
                }

                if (targetUsed == "type")
                {
                    long typeIdVal = RevitCompat.GetId(resolvedTargetElement.Id);
                    if (processedTypeIds.Contains(typeIdVal))
                    {
                        skippedDuplicateTypeIds.Add(typeIdVal);
                        continue;
                    }
                    processedTypeIds.Add(typeIdVal);
                }

                targets.Add(new ParameterTargetInfo
                {
                    ElementId = elId,
                    ElementName = element.Name,
                    CategoryName = element.Category?.Name,
                    Parameter = parameter,
                    TargetUsed = targetUsed,
                    TargetElement = resolvedTargetElement
                });
            }

            // If allOrNothing=true and we have any pre-validation failures, return Fail
            if (allOrNothing && failed.Count > 0)
            {
                var firstErr = failed[0] as dynamic;
                return CommandResult.Fail($"Validation failed for element {firstErr.elementId}: {firstErr.error}");
            }

            var planned = new List<object>();
            if (dryRun)
            {
                foreach (var t in targets)
                {
                    if (!TrySetParameterValue(t.Parameter, valueStr, valueType, unit, true, out var unitUsed, out var typeUsed, out _, out var specKind, out var plannedValue, out var err))
                    {
                        if (allOrNothing)
                            return CommandResult.Fail($"Validation failed for element {t.ElementId}: {err}");
                        failed.Add(new { elementId = t.ElementId, error = err });
                        continue;
                    }

                    var plan = JObject.FromObject(new
                    {
                        elementId = t.ElementId,
                        name = t.ElementName,
                        category = t.CategoryName,
                        parameterName = t.Parameter.Definition.Name,
                        specKind,
                        oldValue = GetRawValue(t.Parameter),
                        oldDisplayValue = GetDisplayValue(doc, t.Parameter),
                        valueTypeUsed = typeUsed,
                        unitUsed,
                        targetUsed = t.TargetUsed
                    });
                    ParameterWriter.AddPlan(plan, t.Parameter, plannedValue);
                    planned.Add(plan);
                }
            }
            // 2. Perform transaction / mutations
            else if (allOrNothing)
            {
                using (var tx = new Transaction(doc, "RvtMcp: set parameter by GUID"))
                {
                    tx.Start();

                    foreach (var t in targets)
                    {
                        var oldVal = GetRawValue(t.Parameter);
                        var oldDisplay = GetDisplayValue(doc, t.Parameter);

                        if (!TrySetParameterValue(t.Parameter, valueStr, valueType, unit, false, out var unitUsed, out var typeUsed, out var specId, out var specKind, out _, out var err))
                        {
                            tx.RollBack();
                            return CommandResult.Fail($"Failed to set parameter value for element {t.ElementId}: {err}");
                        }

                        var newVal = GetRawValue(t.Parameter);
                        var newDisplay = GetDisplayValue(doc, t.Parameter);

                        updated.Add(new
                        {
                            elementId = t.ElementId,
                            name = t.ElementName,
                            category = t.CategoryName,
                            parameterName = t.Parameter.Definition.Name,
                            storageType = t.Parameter.StorageType.ToString(),
                            specId,
                            specKind,
                            oldValue = oldVal,
                            oldDisplayValue = oldDisplay,
                            newValue = newVal,
                            newDisplayValue = newDisplay,
                            valueTypeUsed = typeUsed,
                            unitUsed = unitUsed,
                            targetUsed = t.TargetUsed
                        });
                    }

                    var commitStatus = tx.Commit();
                    if (commitStatus != TransactionStatus.Committed)
                    {
                        return CommandResult.Fail($"Transaction commit failed: {commitStatus}");
                    }
                }
            }
            else
            {
                using (var tx = new Transaction(doc, "RvtMcp: set parameter by GUID"))
                {
                    tx.Start();

                    foreach (var t in targets)
                    {
                        using (var subTx = new SubTransaction(doc))
                        {
                            subTx.Start();

                            var oldVal = GetRawValue(t.Parameter);
                            var oldDisplay = GetDisplayValue(doc, t.Parameter);

                            if (!TrySetParameterValue(t.Parameter, valueStr, valueType, unit, false, out var unitUsed, out var typeUsed, out var specId, out var specKind, out _, out var err))
                            {
                                subTx.RollBack();
                                failed.Add(new { elementId = t.ElementId, error = err });
                            }
                            else
                            {
                                var subStatus = subTx.Commit();
                                if (subStatus != TransactionStatus.Committed)
                                {
                                    failed.Add(new { elementId = t.ElementId, error = "Subtransaction did not commit: " + subStatus });
                                    continue;
                                }
                                var newVal = GetRawValue(t.Parameter);
                                var newDisplay = GetDisplayValue(doc, t.Parameter);

                                updated.Add(new
                               {
                                   elementId = t.ElementId,
                                   name = t.ElementName,
                                   category = t.CategoryName,
                                   parameterName = t.Parameter.Definition.Name,
                                   storageType = t.Parameter.StorageType.ToString(),
                                   specId,
                                   specKind,
                                   oldValue = oldVal,
                                   oldDisplayValue = oldDisplay,
                                   newValue = newVal,
                                   newDisplayValue = newDisplay,
                                   valueTypeUsed = typeUsed,
                                   unitUsed = unitUsed,
                                   targetUsed = t.TargetUsed
                               });
                            }
                        }
                    }

                    var commitStatus = tx.Commit();
                    if (commitStatus != TransactionStatus.Committed)
                    {
                        return CommandResult.Fail($"Transaction commit failed: {commitStatus}");
                    }
                }
            }

            return CommandResult.Ok(new
            {
                requested = elementIdsInput.Length,
                updatedCount = updated.Count,
                failedCount = failed.Count,
                guid = guidObj.ToString("d"),
                value = valueStr,
                valueType,
                unit,
                target,
                allOrNothing,
                dryRun,
                updated,
                plannedCount = planned.Count,
                planned,
                failed,
                skippedDuplicateTypeIds = skippedDuplicateTypeIds.ToArray(),
                warnings = warnings.ToArray()
            });
        }

        private static bool TrySetParameterValue(
            Parameter parameter,
            string value,
            string requestedValueType,
            string requestedUnit,
            bool dryRun,
            out string unitUsed,
            out string typeUsed,
            out string specId,
            out string specKind,
            out object plannedValue,
            out string error)
        {
            error = null;
            plannedValue = null;
            unitUsed = null;
            typeUsed = requestedValueType;
            ParameterSpecResolver.Resolve(parameter, out specId, out specKind);

            if (string.Equals(requestedValueType, "display", StringComparison.OrdinalIgnoreCase))
            {
                typeUsed = "display";
                if (!ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit(requestedValueType, requestedUnit, out error))
                {
                    return false;
                }
                unitUsed = "projectDisplay";
                var written = ParameterWriter.TryWriteDisplay(parameter, value, dryRun, out var number, out error);
                plannedValue = number;
                return written;
            }

            if (string.Equals(requestedValueType, "internal", StringComparison.OrdinalIgnoreCase))
            {
                typeUsed = "internal";
                if (parameter.StorageType != StorageType.Double)
                {
                    error = $"valueType internal is incompatible with storage type {parameter.StorageType}.";
                    return false;
                }
                if (!ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit(requestedValueType, requestedUnit, out error))
                {
                    return false;
                }
                if (!ParameterUnitConverter.TryParseInternalDouble(value, out var parsedInternal, out error))
                {
                    return false;
                }
                unitUsed = "internal";
                plannedValue = parsedInternal;
                return ParameterWriter.TryWrite(parameter, plannedValue, dryRun, out error);
            }

            var effectiveValueType = ResolveValueType(parameter.StorageType, requestedValueType, out error);
            if (error != null)
                return false;

            typeUsed = effectiveValueType;

            switch (effectiveValueType)
            {
                case "string":
                    if (parameter.StorageType != StorageType.String)
                    {
                        error = $"valueType string is incompatible with storage type {parameter.StorageType}.";
                        return false;
                    }
                    plannedValue = value;
                    return ParameterWriter.TryWrite(parameter, plannedValue, dryRun, out error);

                case "integer":
                    if (parameter.StorageType != StorageType.Integer)
                    {
                        error = $"valueType integer is incompatible with storage type {parameter.StorageType}.";
                        return false;
                    }
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                    {
                        error = "Value must be an integer.";
                        return false;
                    }
                    plannedValue = parsedInt;
                    return ParameterWriter.TryWrite(parameter, plannedValue, dryRun, out error);

                case "double":
                    if (parameter.StorageType != StorageType.Double)
                    {
                        error = $"valueType double is incompatible with storage type {parameter.StorageType}.";
                        return false;
                    }
                    if (!ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                            value,
                            specKind,
                            requestedUnit,
                            out var internalDouble,
                            out unitUsed,
                            out error))
                    {
                        return false;
                    }

                    plannedValue = internalDouble;
                    return ParameterWriter.TryWrite(parameter, plannedValue, dryRun, out error);

                case "elementId":
                    if (parameter.StorageType != StorageType.ElementId)
                    {
                        error = $"valueType elementId is incompatible with storage type {parameter.StorageType}.";
                        return false;
                    }
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedElId))
                    {
                        error = "Value must be an element id integer.";
                        return false;
                    }
                    if (!RevitCompat.CanRepresentElementId(parsedElId))
                    {
                        error = "Element ID is outside the Revit integer range.";
                        return false;
                    }
                    plannedValue = RevitCompat.ToElementId(parsedElId);
                    return ParameterWriter.TryWrite(parameter, plannedValue, dryRun, out error);

                default:
                    error = "Unsupported parameter storage type: " + parameter.StorageType;
                    return false;
            }
        }

        private static string ResolveValueType(StorageType storageType, string requestedValueType, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(requestedValueType) || string.Equals(requestedValueType, "auto", StringComparison.OrdinalIgnoreCase))
            {
                switch (storageType)
                {
                    case StorageType.String: return "string";
                    case StorageType.Integer: return "integer";
                    case StorageType.Double: return "double";
                    case StorageType.ElementId: return "elementId";
                    default:
                        error = "Unsupported parameter storage type: " + storageType;
                        return null;
                }
            }
            return requestedValueType.ToLowerInvariant();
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
                        var id = parameter.AsElementId();
                        return id == null ? JValue.CreateNull() : new JValue(RevitCompat.GetId(id));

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
            catch { }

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
                        if (id == null) return null;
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

        private class ParameterTargetInfo
        {
            public long ElementId { get; set; }
            public string ElementName { get; set; }
            public string CategoryName { get; set; }
            public Parameter Parameter { get; set; }
            public string TargetUsed { get; set; }
            public Element TargetElement { get; set; }
        }
    }
}
