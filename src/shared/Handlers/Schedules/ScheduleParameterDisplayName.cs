using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Resolves schedule parameter ids to the display names shown by the active Revit document.
    /// The schedule's own SchedulableField names are authoritative (localized); doc.GetElement
    /// covers project/shared parameters and LabelUtils.GetLabelFor covers built-in parameters.
    /// </summary>
    internal static class ScheduleParameterDisplayName
    {
        internal static Dictionary<long, string> BuildSchedulableMap(Document doc, ScheduleDefinition definition)
        {
            var map = new Dictionary<long, string>();
            if (doc == null || definition == null) return map;

            try
            {
                var schedulable = definition.GetSchedulableFields();
                if (schedulable == null) return map;

                foreach (var sf in schedulable)
                {
                    if (sf == null) continue;
                    ElementId pid;
                    try { pid = sf.ParameterId; }
                    catch { continue; }
                    if (pid == null || pid == ElementId.InvalidElementId) continue;

                    var rawId = RevitCompat.GetId(pid);
                    if (map.ContainsKey(rawId)) continue;

                    string name = null;
                    try { name = sf.GetName(doc); } catch { name = null; }
                    if (!string.IsNullOrEmpty(name))
                        map[rawId] = name;
                }
            }
            catch { }

            return map;
        }

        internal static string Resolve(Document doc, IDictionary<long, string> schedulableNames, ElementId parameterId)
        {
            if (doc == null || parameterId == null || parameterId == ElementId.InvalidElementId)
                return null;

            var rawId = RevitCompat.GetId(parameterId);
            if (schedulableNames != null
                && schedulableNames.TryGetValue(rawId, out var schedName)
                && !string.IsNullOrEmpty(schedName))
                return schedName;

            try
            {
                var parameterElement = doc.GetElement(parameterId);
                if (parameterElement != null && !string.IsNullOrEmpty(parameterElement.Name))
                    return parameterElement.Name;
            }
            catch { }

            try
            {
                if (rawId < 0 && rawId >= int.MinValue)
                {
                    var bip = (BuiltInParameter)(int)rawId;
                    if (bip != BuiltInParameter.INVALID)
                    {
                        var label = LabelUtils.GetLabelFor(bip);
                        if (!string.IsNullOrEmpty(label)) return label;
                    }
                }
            }
            catch { }

            return "param:" + rawId;
        }
    }
}
