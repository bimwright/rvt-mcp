using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class GetScheduleFormulasHandler : IRevitCommand
    {
        public string Name => "get_schedule_formulas";
        public string Description => "Extract calculated (formula/percentage) and combined-parameter fields from a schedule. Revit's public API does not expose calculated-field formula text (reports formulaTextAvailable=false; percentage fields report percentageOfFieldName/percentageByFieldName); combined fields return segments.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""scheduleId"":{""type"":""integer""},""scheduleName"":{""type"":""string""}}}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var scheduleIdToken = request["scheduleId"];
            var scheduleName = request.Value<string>("scheduleName");

            // Resolve ViewSchedule by id or name
            ViewSchedule schedule = null;
            if (scheduleIdToken != null && scheduleIdToken.Type != JTokenType.Null)
            {
                long idValue;
                try { idValue = scheduleIdToken.Value<long>(); }
                catch { return CommandResult.Fail("scheduleId must be an integer."); }

                if (!RevitCompat.CanRepresentElementId(idValue))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(idValue));

                var el = doc.GetElement(RevitCompat.ToElementId(idValue));
                schedule = el as ViewSchedule;
                if (schedule == null)
                    return CommandResult.Fail($"Element {idValue} is not a ViewSchedule or not found.");
            }
            else if (!string.IsNullOrEmpty(scheduleName))
            {
                var matches = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .Where(s => s.Name != null &&
                                s.Name.Equals(scheduleName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matches.Count == 0)
                    return CommandResult.Fail($"Schedule '{scheduleName}' not found.");
                if (matches.Count > 1)
                    return CommandResult.Fail($"Ambiguous schedule name '{scheduleName}': {matches.Count} matches found. Use scheduleId.");
                schedule = matches[0];
            }
            else
            {
                return CommandResult.Fail("Either scheduleId or scheduleName is required.");
            }

            var definition = schedule.Definition;
            if (definition == null)
                return CommandResult.Fail("Schedule has no definition.");

            IList<ScheduleFieldId> fieldOrder = null;
            try { fieldOrder = definition.GetFieldOrder(); }
            catch (Exception ex)
            {
                return CommandResult.Fail($"Failed to read field order: {ex.Message}");
            }
            if (fieldOrder == null)
                fieldOrder = new List<ScheduleFieldId>();

            // Extract calculated (formula/percentage) + combined-parameter fields.
            var schedulableNames = ScheduleParameterDisplayName.BuildSchedulableMap(doc, definition);
            var formulaItems = new List<object>();
            int totalFormulaFields = 0;
            int totalCombinedFields = 0;

            for (var fieldIndex = 0; fieldIndex < fieldOrder.Count; fieldIndex++)
            {
                ScheduleField field = null;
                try { field = definition.GetField(fieldOrder[fieldIndex]); }
                catch { field = null; }
                if (field == null) continue;
                string fieldName = null;
                try { fieldName = field.GetName(); } catch { fieldName = null; }

                bool isCalculated = false;
                ScheduleFieldType rawFieldType = ScheduleFieldType.Instance;
                bool hasFieldType = false;
                try { isCalculated = field.IsCalculatedField; } catch { isCalculated = false; }
                try { rawFieldType = field.FieldType; hasFieldType = true; } catch { hasFieldType = false; }

                bool isPercentage = hasFieldType && rawFieldType == ScheduleFieldType.Percentage;
                bool isFormulaField = isCalculated || isPercentage || (hasFieldType && rawFieldType == ScheduleFieldType.Formula);

                bool isCombined = false;
                try { isCombined = field.IsCombinedParameterField; } catch { isCombined = false; }

                string specTypeId = null;
                try { specTypeId = field.GetSpecTypeId()?.TypeId; } catch { specTypeId = null; }

                if (isFormulaField)
                {
                    totalFormulaFields++;

                    // Revit's public API does not expose calculated-field formula text.
                    string formulaText = null;
                    string percentageOfFieldName = isPercentage ? ResolvePercentageOperand(definition, SafeGet(() => field.PercentageOf)) : null;
                    string percentageByFieldName = isPercentage ? ResolvePercentageOperand(definition, SafeGet(() => field.PercentageBy)) : null;

                    formulaItems.Add(new
                    {
                        fieldId = fieldIndex,
                        fieldIndex = fieldIndex,
                        name = fieldName,
                        kind = isPercentage ? "percentage" : "formula",
                        formulaTextAvailable = false,
                        formula = formulaText,
                        specTypeId = specTypeId,
                        isPercentage = isPercentage,
                        percentageOfFieldName = percentageOfFieldName,
                        percentageByFieldName = percentageByFieldName,
                        dependsOn = Array.Empty<string>()
                    });
                }
                else if (isCombined)
                {
                    totalCombinedFields++;

                    var combinedSegments = new List<object>();
                    IList<TableCellCombinedParameterData> combined = null;
                    try { combined = field.GetCombinedParameters(); }
                    catch { combined = null; }

                    if (combined != null)
                    {
                        foreach (var c in combined)
                        {
                            if (c == null) continue;

                            string segParamName = null;
                            long? segParamId = null;
                            try
                            {
                                var paramId = c.ParamId;
                                segParamName = ScheduleParameterDisplayName.Resolve(doc, schedulableNames, paramId);
                                segParamId = RevitCompat.GetIdOrNull(paramId);
                            }
                            catch
                            {
                                segParamName = null;
                                segParamId = null;
                            }

                            string prefix = null;
                            string separator = null;
                            string suffix = null;
                            string sampleValue = null;

                            try { prefix = c.Prefix; } catch { prefix = null; }
                            try { separator = c.Separator; } catch { separator = null; }
                            try { suffix = c.Suffix; } catch { suffix = null; }
                            try { sampleValue = c.SampleValue; } catch { sampleValue = null; }

                            // TableCellCombinedParameterData has no Truncated/NumberOfCharacters members in any Revit version.
                            combinedSegments.Add(new
                            {
                                parameterName = segParamName,
                                parameterId = segParamId,
                                prefix = prefix,
                                separator = separator,
                                suffix = suffix,
                                sampleValue = sampleValue
                            });
                        }
                    }

                    formulaItems.Add(new
                    {
                        fieldId = fieldIndex,
                        fieldIndex = fieldIndex,
                        name = fieldName,
                        kind = "combined",
                        specTypeId = specTypeId,
                        combinedSegments = combinedSegments.ToArray()
                    });
                }
            }

            return CommandResult.Ok(new
            {
                scheduleId = RevitCompat.GetId(schedule.Id),
                scheduleName = schedule.Name,
                totalFormulaFields = totalFormulaFields,
                totalCombinedFields = totalCombinedFields,
                formulas = formulaItems.ToArray()
            });
        }

        private static ScheduleFieldId SafeGet(Func<ScheduleFieldId> getter)
        {
            try { return getter(); }
            catch { return null; }
        }

        private static string ResolvePercentageOperand(ScheduleDefinition definition, ScheduleFieldId operandId)
        {
            if (definition == null || operandId == null || operandId == ScheduleFieldId.InvalidScheduleFieldId)
                return null;
            try
            {
                return definition.GetField(operandId)?.GetName();
            }
            catch
            {
                return null;
            }
        }
    }
}
