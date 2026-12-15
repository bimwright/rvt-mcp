using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class GetScheduleDefinitionHandler : IRevitCommand
    {
        public string Name => "get_schedule_definition";
        public string Description => "Get a schedule's fields (including sheet columnWidth in mm), filters, sort/group, and settings. Identify by scheduleId or scheduleName.";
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
            var schedulableNames = ScheduleParameterDisplayName.BuildSchedulableMap(doc, definition);
            var fields = new List<object>();
            IList<ScheduleFieldId> fieldOrder = null;
            try { fieldOrder = definition.GetFieldOrder(); } catch { }

            if (fieldOrder != null)
            {
                for (var i = 0; i < fieldOrder.Count; i++)
                {
                    fields.Add(BuildFieldDto(doc, definition, schedulableNames, fieldOrder[i], i));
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

        private static object BuildFieldDto(Document doc, ScheduleDefinition definition, IDictionary<long, string> schedulableNames, ScheduleFieldId fieldId, int fieldIndex)
        {
            try
            {
                var field = definition.GetField(fieldId);
                if (field == null)
                    return new { _error = "Field is null." };

                bool isCalculated = false;
                ScheduleFieldType rawFieldType = ScheduleFieldType.Instance;
                bool hasFieldType = false;
                bool isCombined = false;
                try { isCalculated = field.IsCalculatedField; } catch { }
                try { rawFieldType = field.FieldType; hasFieldType = true; } catch { }
                try { isCombined = field.IsCombinedParameterField; } catch { }

                bool isPercentage = hasFieldType && rawFieldType == ScheduleFieldType.Percentage;
                string fieldType;
                if (isPercentage) fieldType = "percentage";
                else if (isCalculated || (hasFieldType && rawFieldType == ScheduleFieldType.Formula)) fieldType = "formula";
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
                        parameterName = ScheduleParameterDisplayName.Resolve(doc, schedulableNames, pId);
                    }
                }
                catch { }

                // Revit's public API does not expose calculated-field formula text.
                string formula = null;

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
                                combinedSegments.Add(BuildCombinedSegmentDto(doc, schedulableNames, seg));
                            }
                        }
                    }
                    catch { }
                }

                string specTypeId = null;
                try { specTypeId = field.GetSpecTypeId()?.TypeId; } catch { }

                bool hidden = false;
                try { hidden = field.IsHidden; } catch { }

                double columnWidthMm = 0.0;
                try { columnWidthMm = ScheduleColumnWidth.GetMillimeters(field); } catch { }

                bool isTotal = false;
                try { isTotal = field.DisplayType == ScheduleFieldDisplayType.Totals; } catch { }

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

        private static object BuildCombinedSegmentDto(Document doc, IDictionary<long, string> schedulableNames, TableCellCombinedParameterData segment)
        {
            try
            {
                if (segment == null) return new { _error = "Segment is null." };

                string segParamName = null;
                long? segParamId = null;
                try
                {
                    var paramId = segment.ParamId;
                    if (paramId != null && paramId != ElementId.InvalidElementId)
                    {
                        segParamId = RevitCompat.GetIdOrNull(paramId);
                        segParamName = ScheduleParameterDisplayName.Resolve(doc, schedulableNames, paramId);
                    }
                }
                catch { }

                string prefix = null;
                string separator = null;
                string suffix = null;
                string sampleValue = null;
                try { prefix = segment.Prefix; } catch { }
                try { separator = segment.Separator; } catch { }
                try { suffix = segment.Suffix; } catch { }
                try { sampleValue = segment.SampleValue; } catch { }

                // TableCellCombinedParameterData has no Truncated/NumberOfCharacters members in any Revit version.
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
                switch (ParameterSpecResolver.ResolveDataType(spec))
                {
                    case ParameterUnitConverter.SpecLength: return value * ParameterUnitConverter.MillimetersPerFoot;
                    case ParameterUnitConverter.SpecArea: return value * ParameterUnitConverter.SquareMetersPerSquareFoot;
                    case ParameterUnitConverter.SpecVolume: return value * ParameterUnitConverter.CubicMetersPerCubicFoot;
                    case ParameterUnitConverter.SpecAngle: return value * (180.0 / Math.PI);
                }
            }
            catch { }
            return value;
        }

        private static string UnitLabel(ForgeTypeId spec)
        {
            if (spec == null) return null;
            try
            {
                switch (ParameterSpecResolver.ResolveDataType(spec))
                {
                    case ParameterUnitConverter.SpecLength: return "mm";
                    case ParameterUnitConverter.SpecArea: return "m²";
                    case ParameterUnitConverter.SpecVolume: return "m³";
                    case ParameterUnitConverter.SpecAngle: return "degrees";
                }
            }
            catch { }
            return null;
        }
    }
}
