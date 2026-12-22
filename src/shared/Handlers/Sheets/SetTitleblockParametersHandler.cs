using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetTitleblockParametersHandler : IRevitCommand
    {
        public string Name => "set_titleblock_parameters";
        public string Description => "Set titleblock instance and type parameters for a sheet";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""required"": [""parameters""],
  ""properties"": {
    ""sheet_id"": { ""type"": ""integer"" },
    ""sheet_number"": { ""type"": ""string"" },
    ""target"": { ""type"": ""string"", ""enum"": [""instance"", ""type"", ""both""], ""default"": ""instance"" },
    ""parameters"": { ""type"": ""object"", ""additionalProperties"": true },
    ""dry_run"": { ""type"": ""boolean"", ""default"": false }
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
            catch (Exception ex)
            {
                return CommandResult.Fail($"Parameters must be a JSON object: {ex.Message}");
            }

            var sheetId = request.Value<long?>("sheet_id") ?? request.Value<long?>("sheetId");
            var sheetNumber = request.Value<string>("sheet_number") ?? request.Value<string>("sheetNumber") ?? "";
            var target = request.Value<string>("target") ?? "instance";
            var parametersToken = request["parameters"] as JObject;

            if (parametersToken == null || !parametersToken.Properties().Any())
                return CommandResult.Fail("parameters is required and must be a non-empty object.");

            if (!target.Equals("instance", StringComparison.OrdinalIgnoreCase) &&
                !target.Equals("type", StringComparison.OrdinalIgnoreCase) &&
                !target.Equals("both", StringComparison.OrdinalIgnoreCase))
            {
                return CommandResult.Fail("target must be one of: instance, type, both.");
            }

            // Resolve sheet
            ViewSheet sheet = null;
            if (sheetId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(sheetId.Value))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(sheetId.Value));

                sheet = doc.GetElement(RevitCompat.ToElementId(sheetId.Value)) as ViewSheet;
            }
            else if (!string.IsNullOrEmpty(sheetNumber))
            {
                sheet = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .FirstOrDefault(s => s.SheetNumber.Equals(sheetNumber, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                sheet = doc.ActiveView as ViewSheet;
            }

            if (sheet == null)
                return CommandResult.Fail("Sheet could not be resolved. Provide valid sheet_id, sheet_number, or ensure active view is a sheet.");

            if (sheet.IsPlaceholder)
                return CommandResult.Fail("Placeholder sheets do not have titleblocks.");

            // Resolve title block
            var titleBlockInstance = new FilteredElementCollector(doc, sheet.Id)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType()
                .Cast<FamilyInstance>()
                .FirstOrDefault();

            if (titleBlockInstance == null)
                return CommandResult.Fail("No titleblock instance found on the resolved sheet.");

            var titleBlockType = doc.GetElement(titleBlockInstance.GetTypeId()) as FamilySymbol;

            var dryRun = request.Value<bool?>("dry_run") ?? false;
            var doneStatus = dryRun ? "planned" : "set";
            var results = new Dictionary<string, object>();

            using (var tx = new Transaction(doc, "RvtMcp: set titleblock parameters"))
            {
                if (!dryRun) tx.Start();
                try
                {
                    foreach (var property in parametersToken.Properties())
                    {
                        string name = property.Name;
                        JToken valueToken = property.Value;

                        bool found = false;
                        string errorMsg = null;
                        bool anySet = false;
                        bool anyReadOnly = false;
                        var targetResults = new Dictionary<string, object>();

                        // 1. Try instance parameter if target is "instance" or "both"
                        if (target.Equals("instance", StringComparison.OrdinalIgnoreCase) || target.Equals("both", StringComparison.OrdinalIgnoreCase))
                        {
                            var param = FindParameter(titleBlockInstance, name);
                            if (param != null)
                            {
                                found = true;
                                if (param.IsReadOnly)
                                {
                                    anyReadOnly = true;
                                    targetResults["instance"] = new { status = "skipped", reason = "read-only", storage_type = param.StorageType.ToString() };
                                }
                                else
                                {
                                    if (!TrySetSingleParameter(param, valueToken, dryRun, out var planned, out errorMsg))
                                    {
                                        if (tx.HasStarted()) tx.RollBack();
                                        return CommandResult.Fail($"Failed to set instance parameter '{name}': {errorMsg}");
                                    }
                                    anySet = true;
                                    targetResults["instance"] = TargetResult(doneStatus, param, planned);
                                }
                            }
                        }

                        // 2. Try type parameter independently so target="both" really applies both scopes.
                        if (titleBlockType != null && (target.Equals("type", StringComparison.OrdinalIgnoreCase) || target.Equals("both", StringComparison.OrdinalIgnoreCase)))
                        {
                            var param = FindParameter(titleBlockType, name);
                            if (param != null)
                            {
                                found = true;
                                if (param.IsReadOnly)
                                {
                                    anyReadOnly = true;
                                    targetResults["type"] = new { status = "skipped", reason = "read-only", storage_type = param.StorageType.ToString() };
                                }
                                else
                                {
                                    if (!TrySetSingleParameter(param, valueToken, dryRun, out var planned, out errorMsg))
                                    {
                                        if (tx.HasStarted()) tx.RollBack();
                                        return CommandResult.Fail($"Failed to set type parameter '{name}': {errorMsg}");
                                    }
                                    anySet = true;
                                    targetResults["type"] = TargetResult(doneStatus, param, planned);
                                }
                            }
                        }

                        if (!found)
                        {
                            if (tx.HasStarted()) tx.RollBack();
                            return CommandResult.Fail($"Parameter '{name}' not found on the titleblock.");
                        }

                        if (!anySet && anyReadOnly)
                        {
                            results[name] = new { status = "skipped", reason = "read-only", targets = targetResults };
                        }
                        else
                        {
                            results[name] = new
                            {
                                status = anyReadOnly ? "partial" : doneStatus,
                                targets = targetResults
                            };
                        }
                    }

                    if (!dryRun)
                    {
                        var status = tx.Commit();
                        if (status != TransactionStatus.Committed)
                            return CommandResult.Fail($"Transaction did not commit. Status: {status}.");
                    }
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Unexpected error setting titleblock parameters: {ex.Message}");
                }
            }

            return CommandResult.Ok(new
            {
                dry_run = dryRun,
                updated = !dryRun,
                sheet_id = RevitCompat.GetId(sheet.Id),
                sheet_number = sheet.SheetNumber,
                title_block_instance_id = RevitCompat.GetId(titleBlockInstance.Id),
                title_block_type_id = titleBlockType != null ? RevitCompat.GetId(titleBlockType.Id) : (long?)null,
                parameters = results,
                error = (string)null
            });
        }

        private static Parameter FindParameter(Element elem, string name)
        {
            var p = elem.LookupParameter(name);
            if (p != null) return p;

            foreach (Parameter param in elem.Parameters)
            {
                if (param.Definition != null && param.Definition.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return param;
            }
            return null;
        }

        // The value Revit holds after the call, plus the one a dry run would write in the same unit.
        private static JObject TargetResult(string status, Parameter parameter, object planned)
        {
            var result = ParameterWriter.Stored(parameter);
            result["status"] = status;
            result["storage_type"] = parameter.StorageType.ToString();
            if (status == "planned")
                result["planned_value"] = ParameterWriter.Describe(parameter, planned)["value"];
            return result;
        }

        private static bool TrySetSingleParameter(Parameter parameter, JToken valueToken, bool dryRun, out object planned, out string error)
        {
            error = null;
            planned = null;
            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        {
                            planned = valueToken.Type == JTokenType.Null ? "" : InvariantNumber.Text(valueToken);
                            break;
                        }
                    case StorageType.Integer:
                        {
                            if (valueToken.Type == JTokenType.Boolean)
                            {
                                planned = valueToken.Value<bool>() ? 1 : 0;
                                break;
                            }
                            if (!int.TryParse(valueToken.ToString(), out int val))
                            {
                                error = "Value must be an integer.";
                                return false;
                            }
                            planned = val;
                            break;
                        }
                    case StorageType.Double:
                        {
                            if (!InvariantNumber.TryRead(valueToken, out double val))
                            {
                                error = "Value must be a number. " + InvariantNumber.FormatHint;
                                return false;
                            }
                            planned = ConvertDoubleToInternal(parameter, val);
                            break;
                        }
                    case StorageType.ElementId:
                        {
                            if (!long.TryParse(valueToken.ToString(), out long val))
                            {
                                error = "Value must be a valid ElementId (integer).";
                                return false;
                            }
                            if (!RevitCompat.CanRepresentElementId(val))
                            {
                                error = RevitCompat.ElementIdRangeError(val);
                                return false;
                            }
                            planned = RevitCompat.ToElementId(val);
                            break;
                        }
                    default:
                        error = $"Unsupported parameter storage type: {parameter.StorageType}";
                        return false;
                }
                return ParameterWriter.TryWrite(parameter, planned, dryRun, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static double ConvertDoubleToInternal(Parameter parameter, double value)
        {
            ParameterSpecResolver.Resolve(parameter, out _, out var spec);
            switch (spec)
            {
                case ParameterUnitConverter.SpecLength:
                    return value / ParameterUnitConverter.MillimetersPerFoot;
                case ParameterUnitConverter.SpecArea:
                    return value / ParameterUnitConverter.SquareMetersPerSquareFoot;
                case ParameterUnitConverter.SpecVolume:
                    return value / ParameterUnitConverter.CubicMetersPerCubicFoot;
                case ParameterUnitConverter.SpecAngle:
                    return value * Math.PI / 180.0;
                default:
                    // Titleblock parameters do not expose valueType='display'/'internal' overrides;
                    // pass through dimensionless and any rare unmapped physical values unchanged.
                    return value;
            }
        }
    }
}
