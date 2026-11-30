using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class GetScheduleDefinitionHandler : IRevitCommand
    {
        public string Name => "get_schedule_definition";
        public string Description => "Get a schedule's fields, filters, sort/group and settings. Each field includes its actual sheet columnWidth in millimeters. Identify by scheduleId or scheduleName.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""scheduleId"":{""type"":""integer""},""scheduleName"":{""type"":""string"",""properties"":{}}}}".Replace(@""",""properties"":{}", string.Empty);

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
                return CommandResult.Fail("Parameters must be a JSON object: " + ex.Message);
            }

            var scheduleIdToken = request["scheduleId"];
            var scheduleName = request.Value<string>("scheduleName");

            ViewSchedule schedule = null;

            if (scheduleIdToken != null && scheduleIdToken.Type == JTokenType.Integer)
            {
                var id = scheduleIdToken.Value<long>();
                if (!RevitCompat.CanRepresentElementId(id))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(id));

                try
                {
                    schedule = doc.GetElement(RevitCompat.ToElementId(id)) as ViewSchedule;
                }
                catch (Exception ex)
                {
                    return CommandResult.Fail("Failed to resolve schedule by id: " + ex.Message);
                }

                if (schedule == null)
                    return CommandResult.Fail("No ViewSchedule found with id " + id + ".");
            }
            else if (!string.IsNullOrWhiteSpace(scheduleName))
            {
                var matches = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .Where(s => s.Name != null && s.Name.Equals(scheduleName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matches.Count == 0)
                    return CommandResult.Fail("No ViewSchedule found with name '" + scheduleName + "'.");
                if (matches.Count > 1)
                    return CommandResult.Fail("Ambiguous schedule name '" + scheduleName + "': " + matches.Count + " matches found. Use scheduleId.");

                schedule = matches[0];
            }
            else
            {
                return CommandResult.Fail("Either scheduleId or scheduleName must be provided.");
            }

            var definition = schedule.Definition;
            if (definition == null)
                return CommandResult.Fail("Schedule has no definition.");

            string categoryName = null;
            try
            {
                if (definition.CategoryId == ElementId.InvalidElementId)
                    categoryName = "<multi-category>";
                else
                    categoryName = Category.GetCategory(doc, definition.CategoryId)?.Name;
            }
            catch
            {
                categoryName = null;
            }

            // Fields
            var fields = new List<object>();
            IList<ScheduleFieldId> fieldOrder = null;
            try { fieldOrder = definition.GetFieldOrder(); } catch { }

            if (fieldOrder != null)
            {
                for (var i = 0; i < fieldOrder.Count; i++)
                {
                    fields.Add(BuildFieldDto(doc, definition, fieldOrder[i], i));
                }
            }

            // Filters
            var filters = new List<object>();
            int filterCount = 0;
            try { filterCount = definition.GetFilterCount(); } catch { }
            for (var i = 0; i < filterCount; i++)
            {
                filters.Add(BuildFilterDto(doc, definition, i, fieldOrder));
            }

            // Sort/Group
            var sortGroup = new List<object>();
            int sortCount = 0;
            try { sortCount = definition.GetSortGroupFieldCount(); } catch { }
            for (var i = 0; i < sortCount; i++)
            {
                sortGroup.Add(BuildSortGroupDto(definition, i, fieldOrder));
            }

            // Settings
            bool isItemized = false;
            bool showGrandTotal = false;
            bool showHeaders = false;
            bool showTitle = false;
            bool isKey = false;

            try { isItemized = definition.IsItemized; } catch { }
            try { showGrandTotal = definition.ShowGrandTotal; } catch { }
            try { showHeaders = definition.ShowHeaders; } catch { }
            try { showTitle = definition.ShowTitle; } catch { }
            try { isKey = definition.IsKeySchedule; } catch { }

            return CommandResult.Ok(new
            {
                id = RevitCompat.GetId(schedule.Id),
                name = schedule.Name,
                categoryName = categoryName,
                isKey = isKey,
                isItemized = isItemized,
                showGrandTotal = showGrandTotal,
                showHeaders = showHeaders,
                showTitle = showTitle,
                fields = fields.ToArray(),
                filters = filters.ToArray(),
                sortGroup = sortGroup.ToArray()
            });
        }

        private static int FindFieldIndex(IList<ScheduleFieldId> fieldOrder, ScheduleFieldId fieldId)
        {
            if (fieldOrder == null || fieldId == null) return -1;
            for (var i = 0; i < fieldOrder.Count; i++)
            {
                if (object.Equals(fieldOrder[i], fieldId)) return i;
            }
            return -1;
        }

        private static object BuildFieldDto(Document doc, ScheduleDefinition definition, ScheduleFieldId fieldId, int fieldIndex)
        {
            try
            {
                var field = definition.GetField(fieldId);
                if (field == null)
                    return new { _error = "Field is null." };

                string fieldType;
                bool isCalculated = false;
                bool isCombined = false;
                string fieldKindName = null;
                try { isCalculated = field.IsCalculatedField; } catch { }
                try { fieldKindName = field.FieldType.ToString(); } catch { }
                try { isCombined = field.IsCombinedParameterField; } catch { }

                if (isCalculated
                    && (string.Equals(fieldKindName, "Formula", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(fieldKindName, "Percentage", StringComparison.OrdinalIgnoreCase)))
                    fieldType = fieldKindName.ToLowerInvariant();
                else if (isCombined) fieldType = "combined";
                else fieldType = "parameter";

                string fieldName = null;
                try { fieldName = field.GetName(); } catch { }

                string columnHeading = null;
                try { columnHeading = field.ColumnHeading; } catch { }

                string parameterName = null;
                long? parameterId = null;
                try
                {
                    var pId = field.ParameterId;
                    if (pId != null && pId != ElementId.InvalidElementId)
                    {
                        parameterId = RevitCompat.GetIdOrNull(pId);

                        parameterName = ScheduleParameterDisplayName.Resolve(doc, definition, pId);
                    }
                }
                catch { }

                string formula = TryGetFormula(field);

                var combinedSegments = new List<object>();
                if (isCombined)
                {
                    try
                    {
                        var combined = field.GetCombinedParameters();
                        if (combined != null)
                        {
                            foreach (var seg in combined)
                            {
                                combinedSegments.Add(BuildCombinedSegmentDto(doc, definition, seg));
                            }
                        }
                    }
                    catch { }
                }

                string specTypeId = null;
                try { specTypeId = field.GetSpecTypeId()?.TypeId; } catch { }

                bool hidden = false;
                try { hidden = field.IsHidden; } catch { }

                double columnWidthMm = ScheduleColumnWidth.GetMillimeters(field);

                bool isTotal = field.DisplayType == ScheduleFieldDisplayType.Totals;

                // Percentage is an intrinsic field type, not a writable boolean.
                bool isPercentage = string.Equals(fieldKindName, "Percentage", StringComparison.OrdinalIgnoreCase);

                string displayType = null;
                try { displayType = field.DisplayType.ToString(); } catch { }

                string horizontalAlignment = null;
                try { horizontalAlignment = field.HorizontalAlignment.ToString(); } catch { }

                string headingOrientation = null;
                try { headingOrientation = field.HeadingOrientation.ToString(); } catch { }

                return new
                {
                    fieldId = fieldIndex,
                    fieldIndex = fieldIndex,
                    name = fieldName,
                    columnHeading = columnHeading,
                    type = fieldType,
                    parameterName = parameterName,
                    parameterId = parameterId,
                    formula = formula,
                    combinedSegments = combinedSegments.ToArray(),
                    specTypeId = specTypeId,
                    hidden = hidden,
                    columnWidth = columnWidthMm,
                    isTotal = isTotal,
                    isPercentage = isPercentage,
                    displayType = displayType,
                    horizontalAlignment = horizontalAlignment,
                    headingOrientation = headingOrientation
                };
            }
            catch (Exception ex)
            {
                return new { _error = ex.Message };
            }
        }

        private static string TryGetFormula(ScheduleField field)
        {
            // Direct property
            try
            {
                var prop = typeof(ScheduleField).GetProperty("Formula", BindingFlags.Public | BindingFlags.Instance);
                if (prop != null)
                {
                    var v = prop.GetValue(field);
                    if (v is string s && !string.IsNullOrEmpty(s))
                        return s;
                }
            }
            catch { }

            // Reflection fallback: GetFormula()
            try
            {
                var method = typeof(ScheduleField).GetMethod("GetFormula", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (method != null)
                {
                    var v = method.Invoke(field, null);
                    if (v is string s && !string.IsNullOrEmpty(s))
                        return s;
                }
            }
            catch { }

            return null;
        }

        private static object BuildCombinedSegmentDto(Document doc, ScheduleDefinition definition, object segment)
        {
            try
            {
                if (segment == null) return new { _error = "Segment is null." };

                var type = segment.GetType();

                string segParamName = null;
                long? segParamId = null;
                try
                {
                    var paramIdProp = type.GetProperty("ParamId", BindingFlags.Public | BindingFlags.Instance)
                                      ?? type.GetProperty("ParameterId", BindingFlags.Public | BindingFlags.Instance);
                    if (paramIdProp != null)
                    {
                        var paramId = paramIdProp.GetValue(segment) as ElementId;
                        segParamId = RevitCompat.GetIdOrNull(paramId);
                        segParamName = ScheduleParameterDisplayName.Resolve(doc, definition, paramId);
                    }
                }
                catch { }

                var prefix = SafeGetStringProperty(segment, "Prefix");
                var separator = SafeGetStringProperty(segment, "Separator");
                var suffix = SafeGetStringProperty(segment, "Suffix");
                var sampleValue = SafeGetStringProperty(segment, "SampleValue");
                // TableCellCombinedParameterData has no Truncated/NumberOfCharacters members in
                // any Revit version; nothing to read, so those keys are not emitted.

                return new
                {
                    parameterName = segParamName,
                    parameterId = segParamId,
                    prefix = prefix,
                    separator = separator,
                    suffix = suffix,
                    sampleValue = sampleValue
                };
            }
            catch (Exception ex)
            {
                return new { _error = ex.Message };
            }
        }

        private static string SafeGetStringProperty(object source, string name)
        {
            try
            {
                var prop = source.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (prop == null) return null;
                var v = prop.GetValue(source);
                return v as string;
            }
            catch
            {
                return null;
            }
        }

        private static object BuildFilterDto(Document doc, ScheduleDefinition definition, int index, IList<ScheduleFieldId> fieldOrder)
        {
            try
            {
                var f = definition.GetFilter(index);

                var dto = new JObject();

                int fieldIndex = -1;
                string fieldName = null;
                ForgeTypeId fieldSpec = null;
                try
                {
                    var fId = f.FieldId;
                    fieldIndex = FindFieldIndex(fieldOrder, fId);
                    try
                    {
                        var fld = definition.GetField(fId);
                        if (fld != null)
                        {
                            fieldName = fld.GetName();
                            try { fieldSpec = fld.GetSpecTypeId(); } catch { }
                        }
                    }
                    catch { }
                }
                catch { }

                dto["fieldId"] = fieldIndex;
                dto["fieldIndex"] = fieldIndex;
                dto["fieldName"] = fieldName;

                try { dto["operator"] = f.FilterType.ToString(); } catch { dto["operator"] = null; }

                JToken value = JValue.CreateNull();

                try { var s = f.GetStringValue(); if (s != null) value = new JValue(s); } catch { }
                if (value.Type == JTokenType.Null)
                {
                    try { value = new JValue(ConvertFromInternalUnits(f.GetDoubleValue(), fieldSpec)); } catch { }
                }
                if (value.Type == JTokenType.Null)
                {
                    try { value = new JValue(f.GetIntegerValue()); } catch { }
                }
                if (value.Type == JTokenType.Null)
                {
                    try
                    {
                        var elemId = f.GetElementIdValue();
                        if (elemId != null && elemId != ElementId.InvalidElementId)
                            value = new JValue(RevitCompat.GetId(elemId));
                    }
                    catch { }
                }

                dto["value"] = value;
                dto["valueUnits"] = UnitLabel(fieldSpec);
                return dto;
            }
            catch (Exception ex)
            {
                return new { _error = ex.Message };
            }
        }

        private static object BuildSortGroupDto(ScheduleDefinition definition, int index, IList<ScheduleFieldId> fieldOrder)
        {
            try
            {
                var s = definition.GetSortGroupField(index);

                int fieldIndex = -1;
                string fieldName = null;
                try
                {
                    var fId = s.FieldId;
                    fieldIndex = FindFieldIndex(fieldOrder, fId);
                    try
                    {
                        var fld = definition.GetField(fId);
                        if (fld != null) fieldName = fld.GetName();
                    }
                    catch { }
                }
                catch { }

                string sortOrder = null;
                try { sortOrder = s.SortOrder.ToString(); } catch { }

                bool showHeader = false;
                bool showFooter = false;
                bool showBlankLine = false;
                try { showHeader = s.ShowHeader; } catch { }
                try { showFooter = s.ShowFooter; } catch { }
                try { showBlankLine = s.ShowBlankLine; } catch { }

                return new
                {
                    fieldId = fieldIndex,
                    fieldIndex = fieldIndex,
                    fieldName = fieldName,
                    sortOrder = sortOrder,
                    showHeader = showHeader,
                    showFooter = showFooter,
                    showBlankLine = showBlankLine
                };
            }
            catch (Exception ex)
            {
                return new { _error = ex.Message };
            }
        }

        private static double ConvertFromInternalUnits(double value, ForgeTypeId spec)
        {
            if (spec == null) return value;
            try
            {
                if (spec == SpecTypeId.Length) return value * 304.8;
                if (spec == SpecTypeId.Area) return value * 0.092903;
                if (spec == SpecTypeId.Volume) return value * 0.0283168;
                if (spec == SpecTypeId.Angle) return value * (180.0 / Math.PI);
            }
            catch { }
            return value;
        }

        private static string UnitLabel(ForgeTypeId spec)
        {
            if (spec == null) return null;
            try
            {
                if (spec == SpecTypeId.Length) return "mm";
                if (spec == SpecTypeId.Area) return "m²";
                if (spec == SpecTypeId.Volume) return "m³";
                if (spec == SpecTypeId.Angle) return "degrees";
            }
            catch { }
            return null;
        }

    }
}
