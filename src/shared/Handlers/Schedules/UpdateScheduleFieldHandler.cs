using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class UpdateScheduleFieldHandler : IRevitCommand
    {
        public string Name => "update_schedule_field";

        public string Description =>
            "Modify an existing schedule field's properties: columnHeading, hidden, columnWidth, " +
            "horizontalAlignment, headingOrientation, combinedParameters (only if combined), " +
            "isTotal (maps to DisplayType=Totals/Standard with readback) and displayType. " +
            "isPercentage is read-only from FieldType. The formula change key is rejected: Revit's public " +
            "API exposes no formula text getter/setter for calculated fields. Cannot change the underlying " +
            "parameter of a parameter field — use remove + add instead.";

        public string ParametersSchema =>
            @"{""type"":""object"",""properties"":{""scheduleId"":{""type"":""integer""},""scheduleName"":{""type"":""string""},""fieldRef"":{""type"":""object"",""properties"":{""fieldId"":{""type"":""integer""},""fieldName"":{""type"":""string""}}},""changes"":{""type"":""object""}},""required"":[""fieldRef"",""changes""]}";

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

            // Resolve ViewSchedule
            var scheduleIdToken = request["scheduleId"];
            var scheduleName = request.Value<string>("scheduleName");

            ViewSchedule schedule = null;
            if (scheduleIdToken != null && scheduleIdToken.Type != JTokenType.Null)
            {
                long idValue;
                try { idValue = scheduleIdToken.Value<long>(); }
                catch { return CommandResult.Fail("scheduleId must be an integer."); }

                if (!RevitCompat.CanRepresentElementId(idValue))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(idValue));

                Element el = null;
                try { el = doc.GetElement(RevitCompat.ToElementId(idValue)); }
                catch (Exception ex) { return CommandResult.Fail("Failed to resolve schedule by id: " + ex.Message); }

                schedule = el as ViewSchedule;
                if (schedule == null)
                    return CommandResult.Fail("Element " + idValue + " is not a ViewSchedule or not found.");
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
                return CommandResult.Fail("Either scheduleId or scheduleName is required.");
            }

            var definition = schedule.Definition;
            if (definition == null)
                return CommandResult.Fail("Schedule has no definition.");

            // Resolve fieldRef
            var fieldRefToken = request["fieldRef"] as JObject;
            if (fieldRefToken == null)
                return CommandResult.Fail("fieldRef is required.");

            var fieldIdToken = fieldRefToken["fieldIndex"] ?? fieldRefToken["fieldId"];
            var fieldNameRef = fieldRefToken.Value<string>("fieldName");

            IList<ScheduleFieldId> fieldOrder;
            try { fieldOrder = definition.GetFieldOrder(); }
            catch (Exception ex) { return CommandResult.Fail("Failed to read field order: " + ex.Message); }
            if (fieldOrder == null) fieldOrder = new List<ScheduleFieldId>();

            ScheduleField targetField = null;
            ScheduleFieldId targetFieldId = null;

            if (fieldIdToken != null && fieldIdToken.Type != JTokenType.Null)
            {
                int fieldIndex;
                try { fieldIndex = fieldIdToken.Value<int>(); }
                catch { return CommandResult.Fail("fieldRef.fieldIndex/fieldId must be an integer field index."); }

                if (fieldIndex < 0 || fieldIndex >= fieldOrder.Count)
                    return CommandResult.Fail("Field index " + fieldIndex + " is outside the schedule field range 0.." + (fieldOrder.Count - 1) + ".");

                targetFieldId = fieldOrder[fieldIndex];
                try { targetField = definition.GetField(targetFieldId); }
                catch (Exception ex) { return CommandResult.Fail("Failed to resolve field index " + fieldIndex + ": " + ex.Message); }

                if (targetField == null)
                    return CommandResult.Fail("Field at index " + fieldIndex + " not found in schedule.");
            }
            else if (!string.IsNullOrWhiteSpace(fieldNameRef))
            {
                foreach (var fid in fieldOrder)
                {
                    ScheduleField sf;
                    try { sf = definition.GetField(fid); }
                    catch { continue; }
                    if (sf == null) continue;

                    string nm = null;
                    try { nm = sf.GetName(); } catch { nm = null; }
                    if (nm != null && nm.Equals(fieldNameRef, StringComparison.OrdinalIgnoreCase))
                    {
                        targetField = sf;
                        targetFieldId = fid;
                        break;
                    }
                }

                if (targetField == null)
                    return CommandResult.Fail("Field with name '" + fieldNameRef + "' not found in schedule.");
            }
            else
            {
                return CommandResult.Fail("fieldRef requires either fieldId or fieldName.");
            }

            // Validate changes
            var changes = request["changes"] as JObject;
            if (changes == null)
                return CommandResult.Fail("changes must be a JSON object.");

            if (changes["parameterName"] != null || changes["parameterId"] != null)
                return CommandResult.Fail(
                    "Cannot change a field's underlying parameter. There is no remove-field tool; " +
                    "delete the field in the Revit schedule field editor and then call revit_add_schedule_field " +
                    "with the desired parameter.");

            var applied = new List<string>();
            var skipped = new List<object>();

            using (var tx = new Transaction(doc, "MCP: Update Schedule Field"))
            {
                tx.Start();
                try
                {
                    foreach (var prop in changes.Properties())
                    {
                        var key = prop.Name;
                        var val = prop.Value;

                        try
                        {
                            switch (key)
                            {
                                case "columnHeading":
                                {
                                    var s = val.Type == JTokenType.Null ? null : val.Value<string>();
                                    targetField.ColumnHeading = s ?? string.Empty;
                                    applied.Add(key);
                                    break;
                                }
                                case "hidden":
                                {
                                    if (val.Type != JTokenType.Boolean)
                                    {
                                        skipped.Add(new { key, reason = "Expected boolean." });
                                        break;
                                    }
                                    targetField.IsHidden = val.Value<bool>();
                                    applied.Add(key);
                                    break;
                                }
                                case "columnWidth":
                                {
                                    if (val.Type != JTokenType.Float && val.Type != JTokenType.Integer)
                                    {
                                        skipped.Add(new { key, reason = "Expected number (mm)." });
                                        break;
                                    }
                                    var mm = val.Value<double>();
                                    ScheduleColumnWidth.SetMillimeters(targetField, mm);
                                    applied.Add(key);
                                    break;
                                }
                                case "horizontalAlignment":
                                {
                                    var s = val.Value<string>();
                                    if (string.IsNullOrWhiteSpace(s))
                                    {
                                        skipped.Add(new { key, reason = "Expected non-empty string." });
                                        break;
                                    }
                                    ScheduleHorizontalAlignment ha;
                                    if (!Enum.TryParse<ScheduleHorizontalAlignment>(s, true, out ha))
                                    {
                                        skipped.Add(new { key, reason = "Invalid value '" + s + "'. Expected Left|Center|Right." });
                                        break;
                                    }
                                    targetField.HorizontalAlignment = ha;
                                    applied.Add(key);
                                    break;
                                }
                                case "headingOrientation":
                                {
                                    var s = val.Value<string>();
                                    if (string.IsNullOrWhiteSpace(s))
                                    {
                                        skipped.Add(new { key, reason = "Expected non-empty string." });
                                        break;
                                    }
                                    ScheduleHeadingOrientation ho;
                                    if (!Enum.TryParse<ScheduleHeadingOrientation>(s, true, out ho))
                                    {
                                        skipped.Add(new { key, reason = "Invalid value '" + s + "'. Expected Horizontal|Vertical." });
                                        break;
                                    }
                                    targetField.HeadingOrientation = ho;
                                    applied.Add(key);
                                    break;
                                }
                                case "formula":
                                {
                                    skipped.Add(new { key, reason = ScheduleFieldCapability.FormulaNotAuthorable });
                                    break;
                                }
                                case "combinedParameters":
                                {
                                    bool isCombined = false;
                                    try { isCombined = targetField.IsCombinedParameterField; } catch { isCombined = false; }
                                    if (!isCombined)
                                    {
                                        skipped.Add(new { key, reason = "Field is not a combined-parameter field." });
                                        break;
                                    }
                                    if (val.Type != JTokenType.Array)
                                    {
                                        skipped.Add(new { key, reason = "combinedParameters must be an array." });
                                        break;
                                    }

                                    if (!ScheduleCombinedFieldSupport.IsAvailable(definition))
                                    {
                                        skipped.Add(new { key, reason = ScheduleFieldCapability.CombinedUnavailable });
                                        break;
                                    }

                                    if (!TryBuildCombinedParameters(doc, definition, (JArray)val, out var combinedSegments, out var buildErr))
                                    {
                                        skipped.Add(new { key, reason = buildErr });
                                        break;
                                    }

                                    try
                                    {
                                        ScheduleCombinedFieldSupport.SetSegments(definition, targetField, combinedSegments);
                                        applied.Add(key);
                                    }
                                    catch (Exception ex)
                                    {
                                        skipped.Add(new { key, reason = "SetCombinedParameters failed: " + ex.Message });
                                    }
                                    break;
                                }
                                case "isTotal":
                                {
                                    if (val.Type != JTokenType.Boolean)
                                    {
                                        skipped.Add(new { key, reason = "Expected boolean." });
                                        break;
                                    }
                                    if (val.Value<bool>() && !targetField.CanTotal())
                                    {
                                        skipped.Add(new { key, reason = "Revit ScheduleField.CanTotal() is false for this field." });
                                        break;
                                    }
                                    targetField.DisplayType = val.Value<bool>()
                                        ? ScheduleFieldDisplayType.Totals
                                        : ScheduleFieldDisplayType.Standard;
                                    var retainedDisplayType = targetField.DisplayType;
                                    var expectedDisplayType = val.Value<bool>()
                                        ? ScheduleFieldDisplayType.Totals
                                        : ScheduleFieldDisplayType.Standard;
                                    if (retainedDisplayType != expectedDisplayType)
                                        throw new InvalidOperationException("Revit did not retain the requested totals display type.");
                                    applied.Add(key);
                                    break;
                                }
                                case "isPercentage":
                                {
                                    skipped.Add(new
                                    {
                                        key,
                                        reason = "isPercentage is read-only and derived from ScheduleField.FieldType. Create percentage fields in the Revit UI; use displayType for Standard/Totals/Min/Max/MinMax."
                                    });
                                    break;
                                }
                                case "displayType":
                                {
                                    var s = val.Value<string>();
                                    if (string.IsNullOrWhiteSpace(s))
                                    {
                                        skipped.Add(new { key, reason = "Expected non-empty string." });
                                        break;
                                    }
                                    ScheduleFieldDisplayType dt;
                                    if (!Enum.TryParse<ScheduleFieldDisplayType>(s, true, out dt))
                                    {
                                        skipped.Add(new { key, reason = "Invalid value '" + s + "'." });
                                        break;
                                    }
                                    try
                                    {
                                        targetField.DisplayType = dt;
                                        applied.Add(key);
                                    }
                                    catch (Exception ex)
                                    {
                                        skipped.Add(new { key, reason = "Set DisplayType failed: " + ex.Message });
                                    }
                                    break;
                                }
                                default:
                                    skipped.Add(new { key, reason = "Unknown change key." });
                                    break;
                            }
                        }
                        catch (Exception ex)
                        {
                            if (tx.HasStarted()) tx.RollBack();
                            return CommandResult.Fail("Failed to apply change '" + key + "': " + ex.Message);
                        }
                    }

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail("Failed to update schedule field: " + ex.Message);
                }
            }

            string finalFieldName = null;
            try { finalFieldName = targetField.GetName(); } catch { finalFieldName = null; }
            var finalFieldIndex = FindFieldIndex(fieldOrder, targetFieldId);

            return CommandResult.Ok(new
            {
                scheduleId = RevitCompat.GetId(schedule.Id),
                fieldId = finalFieldIndex,
                fieldIndex = finalFieldIndex,
                fieldName = finalFieldName,
                columnWidth = ScheduleColumnWidth.GetMillimeters(targetField),
                applied = applied.ToArray(),
                skipped = skipped.ToArray()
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

        /// <summary>
        /// Build a typed combined-parameter segment list from JSON specs. Resolves parameter names
        /// against the ScheduleDefinition's schedulable fields to obtain ParameterIds.
        /// </summary>
        private static bool TryBuildCombinedParameters(
            Document doc,
            ScheduleDefinition definition,
            JArray segments,
            out List<ScheduleCombinedFieldSupport.SegmentInput> result,
            out string error)
        {
            result = null;
            error = null;

            if (segments.Count == 0)
            {
                error = "combinedParameters array is empty.";
                return false;
            }
            if (segments.Count < 2)
            {
                error = "combinedParameters needs at least two segments (Revit rejects single-segment lists: IsValidCombinedParameters=false). Use a parameter field for a single parameter.";
                return false;
            }

            // Build paramName → ParameterId map from schedulable fields.
            IList<SchedulableField> schedulable = null;
            try { schedulable = definition.GetSchedulableFields(); }
            catch (Exception ex) { error = "Failed to read schedulable fields: " + ex.Message; return false; }
            if (schedulable == null) schedulable = new List<SchedulableField>();

            var nameToParamId = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
            foreach (var sf in schedulable)
            {
                try
                {
                    var nm = sf.GetName(doc);
                    if (string.IsNullOrEmpty(nm)) continue;
                    if (!nameToParamId.ContainsKey(nm))
                        nameToParamId[nm] = sf.ParameterId;
                }
                catch { }
            }

            var list = new List<ScheduleCombinedFieldSupport.SegmentInput>();

            for (int i = 0; i < segments.Count; i++)
            {
                var segTok = segments[i] as JObject;
                if (segTok == null)
                {
                    error = "combinedParameters[" + i + "] must be an object.";
                    return false;
                }

                ElementId paramId = ElementId.InvalidElementId;

                var paramName = segTok.Value<string>("parameterName");
                var paramIdToken = segTok["parameterId"];

                if (paramIdToken != null && paramIdToken.Type != JTokenType.Null)
                {
                    long pidVal;
                    try { pidVal = paramIdToken.Value<long>(); }
                    catch { error = "combinedParameters[" + i + "].parameterId must be an integer."; return false; }
                    if (!RevitCompat.CanRepresentElementId(pidVal))
                    {
                        error = "combinedParameters[" + i + "]: " + RevitCompat.ElementIdRangeError(pidVal);
                        return false;
                    }
                    paramId = RevitCompat.ToElementId(pidVal);
                }
                else if (!string.IsNullOrEmpty(paramName))
                {
                    if (!nameToParamId.TryGetValue(paramName, out paramId))
                    {
                        error = "combinedParameters[" + i + "]: parameter '" + paramName + "' is not a schedulable field of this schedule.";
                        return false;
                    }
                }
                else
                {
                    error = "combinedParameters[" + i + "] requires parameterName or parameterId.";
                    return false;
                }

                if (segTok["truncated"] != null || segTok["truncate"] != null || segTok["numberOfCharacters"] != null)
                {
                    error = "combinedParameters[" + i + "]: truncated/numberOfCharacters are not supported. " +
                            "The Revit API (TableCellCombinedParameterData) has no truncation members in any version, " +
                            "so truncation can only be set in the Revit UI.";
                    return false;
                }

                list.Add(new ScheduleCombinedFieldSupport.SegmentInput
                {
                    ParameterId = paramId,
                    Prefix = segTok.Value<string>("prefix"),
                    Separator = segTok.Value<string>("separator"),
                    Suffix = segTok.Value<string>("suffix"),
                });
            }

            result = list;
            return true;
        }
    }
}
