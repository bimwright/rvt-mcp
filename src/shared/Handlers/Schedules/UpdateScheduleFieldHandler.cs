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
            "horizontalAlignment, headingOrientation, combinedParameters (only if combined; at least two segments), isTotal, " +
            "isPercentage, displayType. The Revit API cannot change a calculated field's formula. Cannot change " +
            "the underlying parameter of a parameter field — use remove + add instead.";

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
            if (!changes.HasValues)
                return CommandResult.Fail("changes must name at least one property, e.g. {\"hidden\":true}.");

            if (changes["parameterName"] != null || changes["parameterId"] != null)
                return CommandResult.Fail(
                    "Cannot change a field's underlying parameter. Remove the field and add a new one with the desired parameter.");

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
                                    if (mm <= 0)
                                    {
                                        skipped.Add(new { key, reason = "columnWidth must be > 0." });
                                        break;
                                    }
                                    TrySetDoubleMember(targetField, "ColumnWidth", mm / 304.8);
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
                                    skipped.Add(new { key, reason = ScheduleFieldKindInput.FormulaNotEditable });
                                    break;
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

                                    IList<TableCellCombinedParameterData> combinedList;
                                    try { combinedList = ScheduleCombinedField.Build(doc, definition.GetSchedulableFields(), (JArray)val, "combinedParameters"); }
                                    catch (Exception ex)
                                    {
                                        skipped.Add(new { key, reason = ex.Message });
                                        break;
                                    }
                                    if (!definition.IsValidCombinedParameters(combinedList))
                                    {
                                        skipped.Add(new { key, reason = "combinedParameters: " + ScheduleCombinedField.NotAccepted });
                                        break;
                                    }

                                    try
                                    {
                                        targetField.SetCombinedParameters(combinedList);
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
                                    if (!IsNumericSpec(targetField))
                                    {
                                        skipped.Add(new { key, reason = "isTotal only applies to numeric fields (Length/Area/Volume/Number/Integer/Currency)." });
                                        break;
                                    }
                                    if (!TrySetBoolMember(targetField, "IsTotal", val.Value<bool>(), out var totalErr))
                                    {
                                        skipped.Add(new { key, reason = totalErr });
                                        break;
                                    }
                                    applied.Add(key);
                                    break;
                                }
                                case "isPercentage":
                                {
                                    if (val.Type != JTokenType.Boolean)
                                    {
                                        skipped.Add(new { key, reason = "Expected boolean." });
                                        break;
                                    }
                                    if (!TrySetBoolMember(targetField, "IsPercentage", val.Value<bool>(), out var pctErr))
                                    {
                                        skipped.Add(new { key, reason = pctErr });
                                        break;
                                    }
                                    applied.Add(key);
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

                    // Every change skipped: report a failure, not success with nothing done.
                    if (applied.Count == 0)
                    {
                        tx.RollBack();
                        var reasons = skipped.Select(s => JObject.FromObject(s)).Select(s => s.Value<string>("key") + ": " + s.Value<string>("reason"));
                        return new CommandResult
                        {
                            Success = false,
                            Error = "No change was applied: " + string.Join("; ", reasons),
                            Data = new { applied = applied.ToArray(), skipped = skipped.ToArray() }
                        };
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

        private static void TrySetDoubleMember(object target, string memberName, double value)
        {
            try
            {
                var prop = target.GetType().GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);
                if (prop != null && prop.CanWrite) prop.SetValue(target, value);
            }
            catch { }
        }

        /// <summary>
        /// Detect whether the field's spec type is "numeric" enough to legally support IsTotal.
        /// </summary>
        private static bool IsNumericSpec(ScheduleField field)
        {
            try
            {
                var spec = field.GetSpecTypeId();
                if (spec == null) return false;
                if (spec == SpecTypeId.Length) return true;
                if (spec == SpecTypeId.Area) return true;
                if (spec == SpecTypeId.Volume) return true;
                if (spec == SpecTypeId.Number) return true;
                if (spec == SpecTypeId.Currency) return true;

                // SpecTypeId.Int.Integer — reflection-tolerant lookup; the nested "Int" class
                // exists in newer Revit API surfaces and we want to remain version-safe.
                try
                {
                    var intNested = typeof(SpecTypeId).GetNestedType("Int", BindingFlags.Public | BindingFlags.Static);
                    if (intNested != null)
                    {
                        var intProp = intNested.GetProperty("Integer", BindingFlags.Public | BindingFlags.Static);
                        if (intProp != null)
                        {
                            var v = intProp.GetValue(null) as ForgeTypeId;
                            if (v != null && spec == v) return true;
                        }
                    }
                }
                catch { }

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Sets a bool-typed property on ScheduleField via reflection. Returns false with
        /// a reason if the property does not exist / isn't writable / throws.
        /// </summary>
        private static bool TrySetBoolMember(ScheduleField field, string memberName, bool value, out string error)
        {
            error = null;
            try
            {
                var prop = typeof(ScheduleField).GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);
                if (prop == null || !prop.CanWrite)
                {
                    error = memberName + " is not writable in this Revit version.";
                    return false;
                }
                prop.SetValue(field, value);
                return true;
            }
            catch (Exception ex)
            {
                error = "Set " + memberName + " failed: " + ex.Message;
                return false;
            }
        }

    }
}
