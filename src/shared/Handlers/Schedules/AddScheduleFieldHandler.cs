using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class AddScheduleFieldHandler : IRevitCommand
    {
        public string Name => "add_schedule_field";
        public string Description => "Add one new field to an existing schedule. Call get_schedulable_fields first and use its actual localized parameterName (e.g. '注释' in Chinese). Supports parameter and combined kinds; Revit's public API cannot create formula fields, so type='formula' is rejected with an explanation. Optional insertIndex, columnHeading, hidden, columnWidth (mm).";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""scheduleId"":{""type"":""integer""},""scheduleName"":{""type"":""string""},""field"":{""type"":""object""},""insertIndex"":{""type"":""integer""},""columnHeading"":{""type"":""string""},""hidden"":{""type"":""boolean"",""default"":false},""columnWidth"":{""type"":""number""}},""required"":[""field""]}";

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
            var fieldToken = request["field"] as JObject;
            var insertIndexToken = request["insertIndex"];
            var columnHeading = request.Value<string>("columnHeading");
            var hiddenToken = request["hidden"];
            var columnWidthToken = request["columnWidth"];

            if (fieldToken == null)
                return CommandResult.Fail("field is required (object).");

            var fieldKind = fieldToken.Value<string>("type");
            if (string.IsNullOrEmpty(fieldKind))
                return CommandResult.Fail("field.type is required: one of 'parameter', 'formula', 'combined'.");

            fieldKind = fieldKind.ToLowerInvariant();
            if (fieldKind != "parameter" && fieldKind != "formula" && fieldKind != "combined")
                return CommandResult.Fail($"field.type must be one of 'parameter', 'formula', 'combined'. Got '{fieldKind}'.");

            // Resolve ViewSchedule by id or name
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
                    return CommandResult.Fail("Ambiguous schedule name '" + scheduleName + "': " + matches.Count + " matches. Use scheduleId.");

                schedule = matches[0];
            }
            else
            {
                return CommandResult.Fail("Either scheduleId or scheduleName is required.");
            }

            var definition = schedule.Definition;
            if (definition == null)
                return CommandResult.Fail("Schedule has no definition.");

            using (var tx = new Transaction(doc, "MCP: Add Schedule Field"))
            {
                tx.Start();
                try
                {
                    ScheduleField addedField = null;
                    switch (fieldKind)
                    {
                        case "parameter":
                            addedField = AddParameterField(doc, definition, fieldToken);
                            break;
                        case "formula":
                            throw new NotSupportedException(ScheduleFieldCapability.FormulaNotAuthorable);
                        case "combined":
                            addedField = AddCombinedField(doc, definition, fieldToken);
                            break;
                    }

                    if (addedField == null)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        return CommandResult.Fail("Field addition returned null.");
                    }

                    // Apply optional properties
                    if (!string.IsNullOrEmpty(columnHeading))
                    {
                        try { addedField.ColumnHeading = columnHeading; } catch { }
                    }

                    if (hiddenToken != null && hiddenToken.Type == JTokenType.Boolean)
                    {
                        try { addedField.IsHidden = hiddenToken.Value<bool>(); } catch { }
                    }

                    if (columnWidthToken != null)
                    {
                        if (columnWidthToken.Type != JTokenType.Float && columnWidthToken.Type != JTokenType.Integer)
                            throw new InvalidOperationException("columnWidth must be a finite number greater than zero (mm).");
                        var widthMm = columnWidthToken.Value<double>();
                        ScheduleColumnWidth.SetMillimeters(addedField, widthMm);
                    }

                    // Insert at clamped index, if requested
                    int finalIndex;
                    if (insertIndexToken != null && insertIndexToken.Type == JTokenType.Integer)
                    {
                        finalIndex = MoveFieldToIndex(definition, addedField, insertIndexToken.Value<int>());
                    }
                    else
                    {
                        finalIndex = GetFieldIndex(definition, addedField);
                    }

                    string finalName = null;
                    try { finalName = addedField.GetName(); } catch { }

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");

                    return CommandResult.Ok(new
                    {
                        scheduleId = RevitCompat.GetId(schedule.Id),
                        fieldId = finalIndex,
                        fieldIndex = finalIndex,
                        fieldName = finalName,
                        columnWidth = ScheduleColumnWidth.GetMillimeters(addedField),
                        type = fieldKind
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to add schedule field: {ex.Message}");
                }
            }
        }

        // ---- field kinds ----

        private static ScheduleField AddParameterField(Document doc, ScheduleDefinition definition, JObject spec)
        {
            var parameterName = spec.Value<string>("parameterName");
            if (string.IsNullOrEmpty(parameterName))
                throw new InvalidOperationException("field.parameterName is required for type 'parameter'.");

            var fieldTypeStr = spec.Value<string>("fieldType"); // optional

            IList<SchedulableField> all;
            try { all = definition.GetSchedulableFields(); }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to enumerate schedulable fields: " + ex.Message);
            }
            if (all == null) all = new List<SchedulableField>();

            SchedulableField match = null;
            var availableNames = new List<string>();
            foreach (var sf in all)
            {
                string name = null;
                try { name = sf.GetName(doc); } catch { name = null; }
                if (string.IsNullOrEmpty(name)) continue;
                availableNames.Add(name);

                if (!name.Equals(parameterName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrEmpty(fieldTypeStr))
                {
                    if (!sf.FieldType.ToString().Equals(fieldTypeStr, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                match = sf;
                break;
            }

            if (match == null)
            {
                var sorted = availableNames
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .Take(20)
                    .ToArray();
                var listStr = sorted.Length == 0 ? "(none)" : string.Join(", ", sorted);
                throw new InvalidOperationException(
                    $"SchedulableField '{parameterName}'" +
                    (string.IsNullOrEmpty(fieldTypeStr) ? "" : $" (fieldType={fieldTypeStr})") +
                    $" not found. Available (first 20): {listStr}");
            }

            return definition.AddField(match);
        }

        private static ScheduleField AddCombinedField(Document doc, ScheduleDefinition definition, JObject spec)
        {
            var name = spec.Value<string>("name");
            if (string.IsNullOrEmpty(name))
                throw new InvalidOperationException("field.name is required for type 'combined'.");

            var segmentsToken = spec["segments"] as JArray;
            if (segmentsToken == null || segmentsToken.Count == 0)
                throw new InvalidOperationException("field.segments (non-empty array) is required for type 'combined'.");

            if (!ScheduleCombinedFieldSupport.IsAvailable(definition))
                throw new NotSupportedException(ScheduleFieldCapability.CombinedUnavailable +
                    " This host does not expose it (it exists since at least Revit 2022).");

            IList<SchedulableField> all;
            try { all = definition.GetSchedulableFields(); }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to enumerate schedulable fields: " + ex.Message);
            }
            if (all == null) all = new List<SchedulableField>();

            var segments = new List<ScheduleCombinedFieldSupport.SegmentInput>();
            for (int i = 0; i < segmentsToken.Count; i++)
            {
                var segObj = segmentsToken[i] as JObject;
                if (segObj == null)
                    throw new InvalidOperationException("field.segments[" + i + "] must be an object.");

                var segParamName = segObj.Value<string>("parameterName");
                var segParamIdToken = segObj["parameterId"];

                ElementId paramId = null;
                if (segParamIdToken != null && segParamIdToken.Type != JTokenType.Null)
                {
                    long pidVal;
                    try { pidVal = segParamIdToken.Value<long>(); }
                    catch { throw new InvalidOperationException("field.segments[" + i + "].parameterId must be an integer."); }
                    if (!RevitCompat.CanRepresentElementId(pidVal))
                        throw new InvalidOperationException("field.segments[" + i + "]: " + RevitCompat.ElementIdRangeError(pidVal));
                    paramId = RevitCompat.ToElementId(pidVal);
                }
                else
                {
                    if (string.IsNullOrEmpty(segParamName))
                        throw new InvalidOperationException(
                            "field.segments[" + i + "] requires parameterName (the schedule's localized name) or parameterId.");
                    paramId = ResolveSegmentParameterId(doc, all, segParamName);
                    if (paramId == null)
                        throw new InvalidOperationException(
                            "Combined segment parameter '" + segParamName + "' not found among this schedule's schedulable fields. " +
                            "Call get_schedulable_fields and use the exact localized name.");
                }

                if (segObj["truncated"] != null || segObj["truncate"] != null || segObj["numberOfCharacters"] != null)
                    throw new InvalidOperationException(
                        "field.segments[" + i + "]: truncated/numberOfCharacters are not supported. " +
                        "The Revit API (TableCellCombinedParameterData) has no truncation members in any version, so " +
                        "truncation can only be set in the Revit UI.");

                segments.Add(new ScheduleCombinedFieldSupport.SegmentInput
                {
                    ParameterId = paramId,
                    Prefix = segObj.Value<string>("prefix"),
                    Separator = segObj.Value<string>("separator"),
                    Suffix = segObj.Value<string>("suffix"),
                });
            }

            int insertAt = definition.GetFieldOrder().Count;
            return ScheduleCombinedFieldSupport.Insert(definition, segments, name, insertAt);
        }

        private static ElementId ResolveSegmentParameterId(Document doc, IList<SchedulableField> all, string paramName)
        {
            foreach (var sf in all)
            {
                string n = null;
                try { n = sf.GetName(doc); } catch { n = null; }
                if (string.IsNullOrEmpty(n)) continue;
                if (n.Equals(paramName, StringComparison.OrdinalIgnoreCase))
                {
                    try { return sf.ParameterId; } catch { return null; }
                }
            }
            return null;
        }

        // ---- helpers ----

        private static int GetFieldIndex(ScheduleDefinition definition, ScheduleField field)
        {
            try
            {
                var order = definition.GetFieldOrder();
                if (order == null) return -1;
                for (int i = 0; i < order.Count; i++)
                {
                    var candidate = definition.GetField(order[i]);
                    if (candidate == null) continue;
                    if (ReferenceEquals(candidate, field)) return i;
                    if (candidate.FieldId != null && field.FieldId != null &&
                        object.Equals(candidate.FieldId, field.FieldId))
                        return i;
                }
            }
            catch { }
            return -1;
        }

        private static int MoveFieldToIndex(ScheduleDefinition definition, ScheduleField field, int requestedIndex)
        {
            IList<ScheduleFieldId> order;
            try { order = definition.GetFieldOrder(); }
            catch { return GetFieldIndex(definition, field); }
            if (order == null || order.Count == 0) return GetFieldIndex(definition, field);

            // Identify the just-added field — newest field is normally at the end.
            ScheduleFieldId addedId = null;
            for (int i = order.Count - 1; i >= 0; i--)
            {
                ScheduleField candidate = null;
                try { candidate = definition.GetField(order[i]); } catch { candidate = null; }
                if (candidate == null) continue;
                if (ReferenceEquals(candidate, field) ||
                    (candidate.FieldId != null && field.FieldId != null &&
                     object.Equals(candidate.FieldId, field.FieldId)))
                {
                    addedId = order[i];
                    break;
                }
            }
            if (addedId == null) return GetFieldIndex(definition, field);

            // Clamp index to [0, count-1] (count stays the same since we move, not insert).
            int count = order.Count;
            int clamped = requestedIndex;
            if (clamped < 0) clamped = 0;
            if (clamped > count - 1) clamped = count - 1;

            var newOrder = new List<ScheduleFieldId>(order);
            newOrder.Remove(addedId);
            newOrder.Insert(clamped, addedId);

            try
            {
                definition.SetFieldOrder(newOrder);
            }
            catch
            {
                // Silently keep original order — return current index.
                return GetFieldIndex(definition, field);
            }

            // Verify the reorder actually took effect instead of assuming success.
            IList<ScheduleFieldId> appliedOrder = null;
            try { appliedOrder = definition.GetFieldOrder(); } catch { }
            if (appliedOrder == null || appliedOrder.Count != count || !appliedOrder[clamped].Equals(addedId))
                return GetFieldIndex(definition, field);

            return clamped;
        }
    }
}
