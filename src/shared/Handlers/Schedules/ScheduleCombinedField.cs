using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Combined-parameter schedule fields for add_schedule_field, create_schedule and update_schedule_field.
    /// Live Revit 2022 (2026-12-10): <c>TableCellCombinedParameterData.Create()</c> takes no arguments, so the old
    /// reflection lookup for <c>Create(ElementId)</c> found nothing and every combined field failed.
    /// </summary>
    internal static class ScheduleCombinedField
    {
        internal const string NotAccepted = "Revit does not accept these parameters as one combined field.";

        /// <summary>Inserts a combined field; <paramref name="path"/> names the field argument in errors, such as "field" or "fields[2]".</summary>
        internal static ScheduleField Insert(Document doc, ScheduleDefinition definition, string name, JArray segments, int index, string path)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException(path + ".name is required for type 'combined'.");
            var data = Build(doc, definition.GetSchedulableFields(), segments, path + ".segments");
            if (!definition.IsValidCombinedParameters(data))
                throw new InvalidOperationException(path + ".segments: " + NotAccepted);
            var field = definition.InsertCombinedParameterField(data, name, index);
            if (field == null)
                throw new InvalidOperationException("InsertCombinedParameterField returned null; no combined field was created.");
            if (!field.IsCombinedParameterField)
                throw new InvalidOperationException("Revit did not mark the new field as a combined-parameter field.");
            var retained = field.GetCombinedParameters();
            if (retained == null || retained.Count != data.Count)
                throw new InvalidOperationException(
                    $"Revit did not retain all combined segments (requested {data.Count}, retained {retained?.Count ?? 0}).");
            return field;
        }

        /// <summary>Replaces the segment list of an existing combined field and verifies readback.</summary>
        internal static void SetSegments(ScheduleDefinition definition, ScheduleField field, IList<TableCellCombinedParameterData> data)
        {
            if (!definition.IsValidCombinedParameters(data))
                throw new InvalidOperationException("combinedParameters: " + NotAccepted);
            field.SetCombinedParameters(data);
            var retained = field.GetCombinedParameters();
            var appliedCount = retained?.Count ?? 0;
            if (appliedCount != data.Count)
                throw new InvalidOperationException(
                    $"Revit did not apply the new combined segment list (requested {data.Count}, field now has {appliedCount}).");
        }

        /// <summary>Builds segment data; <paramref name="path"/> names the segment array in errors.</summary>
        internal static List<TableCellCombinedParameterData> Build(Document doc, IList<SchedulableField> schedulable, JArray segments, string path)
        {
            if (segments == null || segments.Count == 0)
                throw new InvalidOperationException(path + " must be a non-empty array.");
            // Live Revit 2022 (2026-12-10): IsValidCombinedParameters is false for one parameter and
            // SetCombinedParameters throws a bare "Parameter name: data"; two parameters are accepted.
            if (segments.Count < 2)
                throw new InvalidOperationException(path + " needs at least two parameters: Revit does not accept a combined field with one parameter.");

            var data = new List<TableCellCombinedParameterData>();
            for (var i = 0; i < segments.Count; i++)
            {
                var segment = segments[i] as JObject;
                if (segment == null)
                    throw new InvalidOperationException($"{path}[{i}] must be an object.");

                if (segment["truncated"] != null || segment["truncate"] != null || segment["numberOfCharacters"] != null)
                    throw new InvalidOperationException(
                        $"{path}[{i}]: truncated/numberOfCharacters are not supported. " +
                        "The Revit API (TableCellCombinedParameterData) has no truncation members in any version, so truncation can only be set in the Revit UI.");

                var item = TableCellCombinedParameterData.Create();
                item.ParamId = ResolveParameterId(doc, schedulable, segment, $"{path}[{i}]");
                item.Prefix = segment.Value<string>("prefix") ?? string.Empty;
                item.Separator = segment.Value<string>("separator") ?? string.Empty;
                item.Suffix = segment.Value<string>("suffix") ?? string.Empty;
                data.Add(item);
            }
            return data;
        }

        private static ElementId ResolveParameterId(Document doc, IList<SchedulableField> schedulable, JObject segment, string path)
        {
            var idToken = segment["parameterId"];
            if (idToken != null && idToken.Type != JTokenType.Null)
            {
                if (idToken.Type != JTokenType.Integer)
                    throw new InvalidOperationException(path + ".parameterId must be an integer.");
                var id = idToken.Value<long>();
                if (!RevitCompat.CanRepresentElementId(id))
                    throw new InvalidOperationException(path + ": " + RevitCompat.ElementIdRangeError(id));
                return RevitCompat.ToElementId(id);
            }

            var parameterName = segment.Value<string>("parameterName");
            if (string.IsNullOrWhiteSpace(parameterName))
                throw new InvalidOperationException(path + " requires parameterName or parameterId.");
            if (schedulable != null)
            {
                foreach (var field in schedulable)
                {
                    string fieldName;
                    try { fieldName = field.GetName(doc); } catch { continue; }
                    if (string.Equals(fieldName, parameterName, StringComparison.OrdinalIgnoreCase))
                        return field.ParameterId;
                }
            }
            throw new InvalidOperationException($"{path}: parameter '{parameterName}' is not a schedulable field of this schedule. " +
                "Call revit_get_schedulable_fields to list them.");
        }
    }
}
