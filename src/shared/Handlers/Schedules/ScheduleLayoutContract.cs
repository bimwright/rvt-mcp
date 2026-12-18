using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Pure arithmetic and validation for schedule sheet layout: millimetre/foot conversion,
    /// segment index checks, text-size matching and field-name formatting. Never touches the
    /// Revit API so it can be unit-tested without Revit.
    /// </summary>
    internal static class ScheduleLayoutContract
    {
        internal const double MillimetersPerFoot = ScheduleColumnWidthContract.MillimetersPerFoot;

        /// <summary>A TextNoteType counts as the requested size when it is within this many millimetres.</summary>
        internal const double TextSizeToleranceMm = 0.01;

        internal static double ToFeet(double millimeters)
        {
            if (double.IsNaN(millimeters) || double.IsInfinity(millimeters) || millimeters <= 0)
                throw new ArgumentOutOfRangeException(nameof(millimeters), "The value must be a finite number greater than zero (mm).");
            return millimeters / MillimetersPerFoot;
        }

        internal static double ToMillimeters(double feet)
        {
            return feet * MillimetersPerFoot;
        }

        internal static bool TextSizeMatches(double actualMm, double requestedMm)
        {
            return Math.Abs(actualMm - requestedMm) <= TextSizeToleranceMm;
        }

        internal static string ValidateSegmentIndex(int segmentIndex, int segmentCount)
        {
            if (segmentCount < 1) segmentCount = 1;
            if (segmentIndex < 0 || segmentIndex >= segmentCount)
                return "segmentIndex " + segmentIndex + " is out of range: this schedule has " + segmentCount +
                       " segment" + (segmentCount == 1 ? "" : "s") + " (0.." + (segmentCount - 1) + "). " +
                       "Split the schedule in Revit first if you need more segments.";
            return null;
        }

        /// <summary>Distinct field names for an "unknown field" message, in schedule order.</summary>
        internal static string DescribeAvailableFields(IEnumerable<string> fieldNames)
        {
            var names = (fieldNames ?? Enumerable.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return names.Count == 0 ? "(none)" : string.Join(", ", names);
        }
    }
}
