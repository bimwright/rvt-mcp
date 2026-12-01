using System;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Resolves a ViewSchedule from a request that carries either scheduleId/schedule_id or
    /// scheduleName/schedule_name. Shared by the schedule layout handlers so every one of them
    /// rejects missing, unknown and ambiguous selectors with the same wording.
    /// </summary>
    internal static class ScheduleLayoutTarget
    {
        internal static ViewSchedule Resolve(Document doc, JObject request, out string error)
        {
            error = null;
            var idToken = request["scheduleId"] ?? request["schedule_id"];
            var name = request.Value<string>("scheduleName") ?? request.Value<string>("schedule_name") ?? "";

            if (idToken != null && idToken.Type != JTokenType.Null)
            {
                long id;
                try { id = idToken.Value<long>(); }
                catch { error = "scheduleId must be an integer."; return null; }

                if (!RevitCompat.CanRepresentElementId(id))
                {
                    error = RevitCompat.ElementIdRangeError(id);
                    return null;
                }

                Element element;
                try { element = doc.GetElement(RevitCompat.ToElementId(id)); }
                catch (Exception ex) { error = "Failed to resolve schedule by id: " + ex.Message; return null; }

                var schedule = element as ViewSchedule;
                if (schedule == null)
                {
                    error = "Element " + id + " is not a schedule, or no longer exists.";
                    return null;
                }
                return schedule;
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                error = "Either scheduleId or scheduleName is required.";
                return null;
            }

            var matches = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSchedule))
                .Cast<ViewSchedule>()
                .Where(candidate => candidate.Name != null && candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matches.Count == 0)
            {
                error = "No schedule found with name '" + name + "'.";
                return null;
            }
            if (matches.Count > 1)
            {
                error = "Ambiguous schedule name '" + name + "': " + matches.Count + " schedules match. Use scheduleId.";
                return null;
            }
            return matches[0];
        }

        /// <summary>Rejects schedules that Revit will not let us lay out on a sheet.</summary>
        internal static string RejectUnlayoutable(ViewSchedule schedule)
        {
            if (schedule == null) return "Schedule is null.";
            if (schedule.IsTemplate) return "Cannot lay out a schedule template.";

            var definition = schedule.Definition;
            if (definition == null) return "This schedule has no definition.";

            try
            {
                long categoryId = RevitCompat.GetId(definition.CategoryId);
                if (categoryId == (long)BuiltInCategory.OST_Revisions)
                    return "Cannot lay out a titleblock revision schedule; edit the titleblock family instead.";
                if (categoryId == (long)BuiltInCategory.OST_KeynoteTags)
                    return "Cannot lay out a keynote legend.";
            }
            catch
            {
                // Category lookup is best effort; Revit's own Split/Create calls still validate.
            }
            return null;
        }

        internal static bool IsSheetSpecific(ViewSchedule schedule)
        {
#if REVIT2022
            // ScheduleDefinition.IsFilteredBySheet was added in Revit 2023.
            return false;
#else
            try { return schedule.Definition != null && schedule.Definition.IsFilteredBySheet; }
            catch { return false; }
#endif
        }
    }
}
