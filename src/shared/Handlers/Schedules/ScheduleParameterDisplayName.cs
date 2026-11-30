using System;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Resolves schedule parameter ids to the names shown by the active Revit
    /// document. The schedule's own SchedulableField labels are authoritative;
    /// LabelUtils alone returns invariant enum names for some built-in fields.
    /// </summary>
    internal static class ScheduleParameterDisplayName
    {
        internal static string Resolve(Document doc, ScheduleDefinition definition, ElementId parameterId)
        {
            if (doc == null || parameterId == null || parameterId == ElementId.InvalidElementId)
                return null;

            if (definition != null)
            {
                try
                {
                    foreach (var schedulable in definition.GetSchedulableFields())
                    {
                        if (schedulable.ParameterId != parameterId) continue;
                        var name = schedulable.GetName(doc);
                        if (!string.IsNullOrEmpty(name)) return name;
                    }
                }
                catch { }
            }

            try
            {
                var parameterElement = doc.GetElement(parameterId);
                if (parameterElement != null && !string.IsNullOrEmpty(parameterElement.Name))
                    return parameterElement.Name;
            }
            catch { }

            try
            {
                var rawId = RevitCompat.GetId(parameterId);
                if (rawId < 0 && rawId >= int.MinValue)
                {
                    // The BuiltInParameter overload is GetLabelFor; only the ForgeTypeId
                    // variant is named GetLabelForBuiltInParameter.
                    var label = LabelUtils.GetLabelFor((BuiltInParameter)(int)rawId);
                    if (!string.IsNullOrEmpty(label)) return label;
                }
            }
            catch { }

            return "param:" + RevitCompat.GetId(parameterId);
        }
    }
}
