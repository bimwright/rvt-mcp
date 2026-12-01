using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Pure arithmetic and validation for schedule sheet layout: millimetre/foot conversion,
    /// segment row distribution, segment heights and text-size matching. It never touches the
    /// Revit API so it can be unit-tested without Revit.
    /// </summary>
    internal static class ScheduleLayoutContract
    {
        internal const double MillimetersPerFoot = ScheduleColumnWidthContract.MillimetersPerFoot;

        /// <summary>A TextNoteType counts as the requested size when it is within this many millimetres.</summary>
        internal const double TextSizeToleranceMm = 0.01;

        /// <summary>Revit's own limit for one schedule segment height.</summary>
        internal const double MaxSegmentHeightFeet = 30000.0;

        /// <summary>Revit rejects a split that would create this many segments or more.</summary>
        internal const int MaxSegmentCount = 10000;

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

        /// <summary>
        /// Validates an explicit per-segment row distribution. Returns null when it is usable,
        /// otherwise an explanation that names the actual row count.
        /// </summary>
        internal static string ValidateRowCounts(IList<int> rowCounts, int totalRows)
        {
            if (rowCounts == null || rowCounts.Count == 0)
                return "rowCounts must contain at least one segment.";
            if (rowCounts.Count == 1)
                return "rowCounts names a single segment, which is no split. Pass two or more counts, or merge=true to merge segments.";
            if (rowCounts.Count >= MaxSegmentCount)
                return "rowCounts requests " + rowCounts.Count + " segments; Revit allows fewer than " + MaxSegmentCount + ".";
            for (var i = 0; i < rowCounts.Count; i++)
                if (rowCounts[i] <= 0)
                    return "rowCounts[" + i + "] must be a positive number of rows.";

            long sum = 0;
            for (var i = 0; i < rowCounts.Count; i++) sum += rowCounts[i];
            if (sum != totalRows)
                return "rowCounts sums to " + sum + " rows but the schedule currently has " + totalRows +
                       " body rows. Pass counts that add up to " + totalRows + ".";
            return null;
        }

        /// <summary>
        /// Expands rowsPerSegment × segmentCount into a row distribution. The last segment takes
        /// the remainder. Returns null and sets <paramref name="error"/> when it cannot fit.
        /// </summary>
        internal static IList<int> BuildRowCounts(int rowsPerSegment, int segmentCount, int totalRows, out string error)
        {
            error = null;
            if (rowsPerSegment <= 0)
            {
                error = "rowsPerSegment must be greater than zero.";
                return null;
            }
            if (segmentCount <= 1)
            {
                error = "segmentCount must be at least 2; a single segment needs no split.";
                return null;
            }
            if (segmentCount >= MaxSegmentCount)
            {
                error = "segmentCount must be fewer than " + MaxSegmentCount + ".";
                return null;
            }

            var counts = new List<int>(segmentCount);
            for (var i = 0; i < segmentCount - 1; i++) counts.Add(rowsPerSegment);
            var last = totalRows - (long)rowsPerSegment * (segmentCount - 1);
            if (last <= 0)
            {
                error = rowsPerSegment + " rows × " + (segmentCount - 1) + " full segments needs more than the " +
                        totalRows + " body rows this schedule has. Lower rowsPerSegment or segmentCount.";
                return null;
            }
            if (last > int.MaxValue)
            {
                error = "The last segment would hold too many rows.";
                return null;
            }
            counts.Add((int)last);
            return counts;
        }

        /// <summary>
        /// Height of one schedule segment on the sheet: title, column header and its body rows.
        /// The last segment has no fixed height in Revit; this value is the expected height.
        /// </summary>
        internal static double SegmentHeightFeet(double titleFeet, double headerFeet, int rows, double rowHeightFeet)
        {
            return titleFeet + headerFeet + rows * rowHeightFeet;
        }

        internal static string ValidateSegmentHeight(double heightFeet, int index)
        {
            if (double.IsNaN(heightFeet) || double.IsInfinity(heightFeet) || heightFeet <= 0)
                return "Segment " + index + " would have no height. Give it at least one row, or make sure the " +
                       "schedule shows a title or column header.";
            if (heightFeet > MaxSegmentHeightFeet)
                return "Segment " + index + " would be taller than Revit's " + (int)MaxSegmentHeightFeet +
                       "-foot limit. Use more segments.";
            return null;
        }

        internal static string ValidateSegmentIndex(int segmentIndex, int segmentCount)
        {
            if (segmentCount < 1) segmentCount = 1;
            if (segmentIndex < 0 || segmentIndex >= segmentCount)
                return "segmentIndex " + segmentIndex + " is out of range: this schedule has " + segmentCount +
                       " segment" + (segmentCount == 1 ? "" : "s") + " (0.." + (segmentCount - 1) + "). " +
                       "Split it first with revit_split_schedule if you need more segments.";
            return null;
        }

        /// <summary>
        /// Row height in feet used for segment arithmetic. Returns <c>false</c> when the value was
        /// derived from rendered body rows rather than read from the row-height override.
        /// </summary>
        internal static double ResolveRowHeightFeet(double overrideRowHeightFeet, bool overrideAppliesToAllRows,
            IList<double> bodyRowHeights, double titleFeet, double headerFeet, int totalRows, double wholeScheduleHeightFeet,
            out bool derived)
        {
            if (overrideAppliesToAllRows && overrideRowHeightFeet > 0)
            {
                derived = false;
                return overrideRowHeightFeet;
            }

            derived = true;
            if (bodyRowHeights != null && bodyRowHeights.Count > 0)
            {
                var sum = 0.0;
                var count = 0;
                foreach (var height in bodyRowHeights)
                {
                    if (double.IsNaN(height) || double.IsInfinity(height) || height <= 0) continue;
                    sum += height;
                    count++;
                }
                if (count > 0) return sum / count;
            }

            if (totalRows > 0 && wholeScheduleHeightFeet > 0 && wholeScheduleHeightFeet < double.MaxValue)
            {
                var body = wholeScheduleHeightFeet - titleFeet - headerFeet;
                if (body > 0) return body / totalRows;
            }

            return 0;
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
