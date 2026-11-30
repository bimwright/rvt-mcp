using System;
using System.Reflection;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    internal static class ScheduleColumnWidth
    {
        internal const double MillimetersPerFoot = ScheduleColumnWidthContract.MillimetersPerFoot;

        internal static void SetMillimeters(ScheduleField field, double millimeters)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            var feet = ScheduleColumnWidthContract.ToFeet(millimeters);
            var sheet = GetWritableWidthProperty("SheetColumnWidth");
            var grid = GetWritableWidthProperty("GridColumnWidth");
            sheet.SetValue(field, feet);
            grid.SetValue(field, feet);

            if (!ScheduleColumnWidthContract.Matches(field.SheetColumnWidth, feet) || !ScheduleColumnWidthContract.Matches(field.GridColumnWidth, feet))
                throw new InvalidOperationException("Revit did not retain the requested schedule column width.");
        }

        internal static double GetMillimeters(ScheduleField field)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            var property = typeof(ScheduleField).GetProperty("SheetColumnWidth", BindingFlags.Public | BindingFlags.Instance);
            if (property == null || !property.CanRead || property.PropertyType != typeof(double))
                throw new InvalidOperationException("This Revit API version does not expose ScheduleField.SheetColumnWidth.");
            return ScheduleColumnWidthContract.ToMillimeters((double)property.GetValue(field));
        }

        private static PropertyInfo GetWritableWidthProperty(string name)
        {
            var property = typeof(ScheduleField).GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property == null || !property.CanWrite || property.PropertyType != typeof(double))
                throw new InvalidOperationException("This Revit API version does not expose a writable ScheduleField." + name + ".");
            return property;
        }

    }
}
