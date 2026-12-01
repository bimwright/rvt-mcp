using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Splits a schedule into sheet segments by row counts, or merges it back into one segment.
    /// The whole layout change runs in one transaction and rolls back if any segment would have
    /// no height, so the schedule is never left half split.
    /// </summary>
    public class SplitScheduleHandler : IRevitCommand
    {
        public string Name => "split_schedule";

        public string Description =>
            "Split a schedule into sheet segments by rowCounts (per-segment body rows) or rowsPerSegment + segmentCount; " +
            "merge=true merges every segment back into one. Returns each segment's row count and height in mm. Revit Undo restores the layout.";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""properties"": {
    ""schedule_id"": { ""type"": ""integer"" },
    ""schedule_name"": { ""type"": ""string"" },
    ""rowCounts"": { ""type"": ""array"", ""items"": { ""type"": ""integer"" } },
    ""rowsPerSegment"": { ""type"": ""integer"" },
    ""segmentCount"": { ""type"": ""integer"" },
    ""merge"": { ""type"": ""boolean"", ""default"": false }
  }
}";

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

            var merge = ReadBool(request, "merge");

            var rowCountsToken = request["rowCounts"] ?? request["row_counts"];
            List<int> requestedRowCounts = null;
            if (rowCountsToken != null && rowCountsToken.Type != JTokenType.Null)
            {
                if (rowCountsToken.Type != JTokenType.Array)
                    return CommandResult.Fail("rowCounts must be a JSON array of positive integers, e.g. [12,12,8].");

                requestedRowCounts = new List<int>();
                var index = 0;
                foreach (var item in (JArray)rowCountsToken)
                {
                    if (item.Type != JTokenType.Integer)
                        return CommandResult.Fail("rowCounts[" + index + "] must be an integer number of rows.");
                    var rows = item.Value<int>();
                    if (rows <= 0)
                        return CommandResult.Fail("rowCounts[" + index + "] must be a positive number of rows.");
                    requestedRowCounts.Add(rows);
                    index++;
                }
            }

            var rowsPerSegment = ReadInt(request, "rowsPerSegment", "rows_per_segment", out var intError);
            if (intError != null) return CommandResult.Fail(intError);
            var segmentCount = ReadInt(request, "segmentCount", "segment_count", out intError);
            if (intError != null) return CommandResult.Fail(intError);

            var schedule = ScheduleLayoutTarget.Resolve(doc, request, out var resolveError);
            if (schedule == null) return CommandResult.Fail(resolveError);

            var reject = ScheduleLayoutTarget.RejectUnlayoutable(schedule);
            if (reject != null) return CommandResult.Fail(reject);

            if (ScheduleLayoutTarget.IsSheetSpecific(schedule))
                return CommandResult.Fail("A schedule filtered by sheet cannot be split or merged. Remove the sheet filter in Revit first.");

            var totalRows = CountBodyRows(schedule);
            if (totalRows < 0)
                return CommandResult.Fail("Failed to read the schedule's body rows.");

            List<int> rowCounts = null;
            if (!merge)
            {
                if (requestedRowCounts != null && (rowsPerSegment.HasValue || segmentCount.HasValue))
                    return CommandResult.Fail("Pass either rowCounts or rowsPerSegment + segmentCount, not both.");

                if (requestedRowCounts != null)
                {
                    var rowError = ScheduleLayoutContract.ValidateRowCounts(requestedRowCounts, totalRows);
                    if (rowError != null) return CommandResult.Fail(rowError);
                    rowCounts = requestedRowCounts;
                }
                else if (rowsPerSegment.HasValue || segmentCount.HasValue)
                {
                    if (!rowsPerSegment.HasValue || !segmentCount.HasValue)
                        return CommandResult.Fail("rowsPerSegment and segmentCount must be passed together.");
                    var built = ScheduleLayoutContract.BuildRowCounts(rowsPerSegment.Value, segmentCount.Value, totalRows, out var buildError);
                    if (built == null) return CommandResult.Fail(buildError);
                    rowCounts = built.ToList();
                }
                else
                {
                    return CommandResult.Fail("Nothing to do. Pass rowCounts, or rowsPerSegment + segmentCount, or merge=true.");
                }
            }

            var warnings = new List<string>();
            var rowHeightFeet = MeasureRowHeight(schedule, totalRows, warnings);
            if (rowCounts != null && rowHeightFeet <= 0)
                return CommandResult.Fail("The schedule's body row height could not be measured, so segment heights cannot be planned. " +
                                          "Set a row height with revit_set_schedule_appearance first, or split it in the Revit UI.");

            using (var tx = new Transaction(doc, "RvtMcp: split schedule"))
            {
                tx.Start();
                try
                {
                    MergeToSingleSegment(schedule, warnings);

                    if (rowCounts != null)
                    {
                        // Revit takes the height limit of every segment except the last; the last
                        // segment is sized by the rest of the schedule.
                        var heights = new List<double>();
                        for (var i = 0; i < rowCounts.Count - 1; i++)
                        {
                            var height = ScheduleLayoutContract.SegmentHeightFeet(
                                TitleHeightFeet(schedule), HeaderHeightFeet(schedule), rowCounts[i], rowHeightFeet);
                            var heightError = ScheduleLayoutContract.ValidateSegmentHeight(height, i);
                            if (heightError != null)
                            {
                                if (tx.HasStarted()) tx.RollBack();
                                return CommandResult.Fail(heightError);
                            }
                            heights.Add(height);
                        }

                        schedule.Split(heights);
                    }

                    var actualCount = schedule.GetSegmentCount();
                    if (rowCounts != null && actualCount != rowCounts.Count)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        return CommandResult.Fail("Revit produced " + actualCount + " schedule segments instead of the " + rowCounts.Count +
                                                   " requested. Nothing was kept; try a different row distribution.");
                    }

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; the split was not applied.");
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail("Failed to split the schedule: " + ex.Message);
                }
            }

            var segments = new List<object>();
            var count = SafeSegmentCount(schedule);
            var titleFeet = TitleHeightFeet(schedule);
            var headerFeet = HeaderHeightFeet(schedule);
            for (var i = 0; i < count; i++)
            {
                var rows = rowCounts != null && i < rowCounts.Count ? rowCounts[i] : 0;
                var heightFeet = ReadSegmentHeightFeet(schedule, i, titleFeet, headerFeet, rows, rowHeightFeet);
                segments.Add(new
                {
                    index = i,
                    rows,
                    heightMm = Math.Round(ScheduleLayoutContract.ToMillimeters(heightFeet), 1)
                });
            }

            return CommandResult.Ok(new
            {
                schedule_id = RevitCompat.GetId(schedule.Id),
                schedule_name = schedule.Name,
                merged = merge,
                segmentCount = count,
                totalRows = totalRows,
                rowHeightMm = Math.Round(ScheduleLayoutContract.ToMillimeters(rowHeightFeet), 1),
                segments = segments.ToArray(),
                warnings = warnings.ToArray(),
                error = (string)null
            });
        }

        /// <summary>Merges adjacent segments until one remains. No-op when the schedule is unsplit.</summary>
        private static void MergeToSingleSegment(ViewSchedule schedule, List<string> warnings)
        {
            var guard = 0;
            while (schedule.GetSegmentCount() > 1)
            {
                if (++guard > ScheduleLayoutContract.MaxSegmentCount)
                {
                    warnings.Add("Stopped merging after " + ScheduleLayoutContract.MaxSegmentCount + " passes; the schedule may still be split.");
                    return;
                }
                schedule.MergeSegments(0, 1);
            }
        }

        private static int SafeSegmentCount(ViewSchedule schedule)
        {
            try
            {
                var count = schedule.GetSegmentCount();
                return count < 1 ? 1 : count;
            }
            catch { return 1; }
        }

        /// <summary>
        /// Height of a segment on the sheet. Revit reports the last segment's limit as double.MaxValue,
        /// so that one is computed from its rows instead.
        /// </summary>
        private static double ReadSegmentHeightFeet(ViewSchedule schedule, int index, double titleFeet, double headerFeet,
            int rows, double rowHeightFeet)
        {
            double reported;
            try { reported = schedule.GetSegmentHeight(index); }
            catch { reported = double.MaxValue; }

            if (reported > 0 && reported < ScheduleLayoutContract.MaxSegmentHeightFeet)
                return reported;

            if (rows > 0)
                return ScheduleLayoutContract.SegmentHeightFeet(titleFeet, headerFeet, rows, rowHeightFeet);

            try
            {
                var heights = schedule.GetScheduleHeightsOnSheet();
                if (heights != null)
                {
                    var body = 0.0;
                    var rowHeights = heights.GetBodyRowHeights();
                    if (rowHeights != null)
                        foreach (var height in rowHeights)
                            if (height > 0) body += height;
                    return heights.TitleHeight + heights.ColumnHeaderHeight + body;
                }
            }
            catch { }
            return 0;
        }

        private static double MeasureRowHeight(ViewSchedule schedule, int totalRows, List<string> warnings)
        {
            double wholeHeight = 0;
            ScheduleHeightsOnSheet heights = null;
            try { heights = schedule.GetScheduleHeightsOnSheet(); }
            catch (Exception ex)
            {
                warnings.Add("Could not read the schedule's on-sheet heights: " + ex.Message);
                return 0;
            }
            if (heights == null) return 0;

            IList<double> bodyRowHeights = null;
            try { bodyRowHeights = heights.GetBodyRowHeights(); }
            catch { bodyRowHeights = null; }

            if (bodyRowHeights != null)
                foreach (var height in bodyRowHeights)
                    if (height > 0) wholeHeight += height;

            double overrideHeight = 0;
            var overrideApplies = false;
#if REVIT2024_OR_GREATER
            try
            {
                overrideApplies = schedule.RowHeightOverride == RowHeightOverrideOptions.All;
                if (overrideApplies) overrideHeight = schedule.RowHeight;
            }
            catch { overrideApplies = false; }
#endif

            var resolved = ScheduleLayoutContract.ResolveRowHeightFeet(
                overrideHeight, overrideApplies, bodyRowHeights,
                heights.TitleHeight, heights.ColumnHeaderHeight, totalRows,
                heights.TitleHeight + heights.ColumnHeaderHeight + wholeHeight,
                out var derived);

            if (derived)
                warnings.Add("The schedule has no uniform body row height, so the height was derived from its rendered rows. " +
                             "Segment heights are estimates; set rowHeightMm with revit_set_schedule_appearance for exact splits.");

            return resolved;
        }

        private static double TitleHeightFeet(ViewSchedule schedule)
        {
            try
            {
                var heights = schedule.GetScheduleHeightsOnSheet();
                return heights == null ? 0 : heights.TitleHeight;
            }
            catch { return 0; }
        }

        private static double HeaderHeightFeet(ViewSchedule schedule)
        {
            try
            {
                var heights = schedule.GetScheduleHeightsOnSheet();
                return heights == null ? 0 : heights.ColumnHeaderHeight;
            }
            catch { return 0; }
        }

        /// <summary>Body rows in the rendered schedule, counted the same way revit_get_schedule_data reports them.</summary>
        private static int CountBodyRows(ViewSchedule schedule)
        {
            try
            {
                var tableData = schedule.GetTableData();
                if (tableData == null) return -1;
                var body = tableData.GetSectionData(SectionType.Body);
                return body == null ? 0 : body.NumberOfRows;
            }
            catch { return -1; }
        }

        private static bool ReadBool(JObject request, string camel)
        {
            var token = request[camel];
            if (token == null || token.Type == JTokenType.Null) return false;
            try { return token.Value<bool>(); }
            catch { return false; }
        }

        private static int? ReadInt(JObject request, string camel, string snake, out string error)
        {
            error = null;
            var token = request[camel] ?? request[snake];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Integer)
            {
                error = camel + " must be an integer.";
                return null;
            }
            return token.Value<int>();
        }
    }
}
