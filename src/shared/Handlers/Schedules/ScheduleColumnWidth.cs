using System;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    internal static class ScheduleColumnWidth
    {
        internal static void SetMillimeters(ScheduleField field, double millimeters)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            var feet = ScheduleColumnWidthContract.ToFeet(millimeters);
            field.SheetColumnWidth = feet;
            field.GridColumnWidth = feet;

            if (!ScheduleColumnWidthContract.Matches(field.SheetColumnWidth, feet)
                || !ScheduleColumnWidthContract.Matches(field.GridColumnWidth, feet))
                throw new InvalidOperationException("Revit did not retain the requested schedule column width.");
        }

        internal static double GetMillimeters(ScheduleField field)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            return ScheduleColumnWidthContract.ToMillimeters(field.SheetColumnWidth);
        }
    }
}
