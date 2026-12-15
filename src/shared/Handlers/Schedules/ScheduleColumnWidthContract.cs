using System;

namespace RvtMcp.Plugin.Handlers
{
    internal static class ScheduleColumnWidthContract
    {
        internal const double MillimetersPerFoot = ParameterUnitConverter.MillimetersPerFoot;

        internal static double ToFeet(double millimeters)
        {
            if (double.IsNaN(millimeters) || double.IsInfinity(millimeters) || millimeters <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(millimeters), "columnWidth must be a finite number greater than zero (mm).");
            return millimeters / MillimetersPerFoot;
        }

        internal static double ToMillimeters(double feet)
        {
            return feet * MillimetersPerFoot;
        }

        internal static bool Matches(double actualFeet, double expectedFeet)
        {
            return Math.Abs(actualFeet - expectedFeet) <= Math.Max(1e-9, Math.Abs(expectedFeet) * 1e-9);
        }
    }
}
