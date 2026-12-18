using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class PlaceScheduleOnSheetHandler : IRevitCommand
    {
        public string Name => "place_schedule_on_sheet";
        public string Description => "Place a schedule on a sheet using sheet paper coordinates in millimeters";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""required"": [""x_mm"", ""y_mm""],
  ""properties"": {
    ""sheet_id"": { ""type"": ""integer"" },
    ""sheet_number"": { ""type"": ""string"" },
    ""schedule_id"": { ""type"": ""integer"" },
    ""schedule_name"": { ""type"": ""string"" },
    ""segmentIndex"": { ""type"": ""integer"", ""default"": 0, ""description"": ""Which split segment to place. 0 when the schedule is not split."" },
    ""x_mm"": { ""type"": ""number"" },
    ""y_mm"": { ""type"": ""number"" }
  }
}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app?.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try
            {
                request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (Exception ex)
            {
                return CommandResult.Fail($"Parameters must be a JSON object: {ex.Message}");
            }

            var sheetId = request.Value<long?>("sheet_id") ?? request.Value<long?>("sheetId");
            var sheetNumber = request.Value<string>("sheet_number") ?? request.Value<string>("sheetNumber") ?? "";
            var scheduleId = request.Value<long?>("schedule_id") ?? request.Value<long?>("scheduleId");
            var scheduleName = request.Value<string>("schedule_name") ?? request.Value<string>("scheduleName") ?? "";
            var xMm = request.Value<double?>("x_mm") ?? request.Value<double?>("xMm");
            var yMm = request.Value<double?>("y_mm") ?? request.Value<double?>("yMm");

            var segmentIndexToken = request["segmentIndex"] ?? request["segment_index"];
            var segmentIndex = 0;
            if (segmentIndexToken != null && segmentIndexToken.Type != JTokenType.Null)
            {
                if (segmentIndexToken.Type != JTokenType.Integer)
                    return CommandResult.Fail("segmentIndex must be an integer.");

                try { segmentIndex = segmentIndexToken.Value<int>(); }
                catch { return CommandResult.Fail("segmentIndex must be an integer."); }
            }

            if (!xMm.HasValue || !yMm.HasValue)
                return CommandResult.Fail("x_mm and y_mm coordinates are required.");

            if (double.IsNaN(xMm.Value) || double.IsInfinity(xMm.Value) || double.IsNaN(yMm.Value) || double.IsInfinity(yMm.Value))
                return CommandResult.Fail("x_mm and y_mm must be finite numbers.");

            // Resolve sheet
            ViewSheet sheet = null;
            if (sheetId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(sheetId.Value))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(sheetId.Value));

                sheet = doc.GetElement(RevitCompat.ToElementId(sheetId.Value)) as ViewSheet;
            }
            else if (!string.IsNullOrEmpty(sheetNumber))
            {
                sheet = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .FirstOrDefault(s => s.SheetNumber.Equals(sheetNumber, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                sheet = doc.ActiveView as ViewSheet;
            }

            if (sheet == null)
                return CommandResult.Fail("Sheet could not be resolved. Provide valid sheet_id, sheet_number, or ensure active view is a sheet.");

            if (sheet.IsPlaceholder)
                return CommandResult.Fail("Cannot place a schedule on a placeholder sheet.");

            // Resolve schedule
            ViewSchedule schedule = null;
            if (scheduleId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(scheduleId.Value))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(scheduleId.Value));

                schedule = doc.GetElement(RevitCompat.ToElementId(scheduleId.Value)) as ViewSchedule;
            }
            else if (!string.IsNullOrEmpty(scheduleName))
            {
                schedule = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .FirstOrDefault(vs => vs.Name.Equals(scheduleName, StringComparison.OrdinalIgnoreCase));
            }

            if (schedule == null)
                return CommandResult.Fail("Schedule could not be resolved. Provide valid schedule_id or schedule_name.");

            // Reject schedule templates, titleblock revision schedules, and internal keynote schedules
            if (schedule.IsTemplate)
                return CommandResult.Fail("Cannot place a schedule template on a sheet.");

            try
            {
                if (schedule.Definition != null)
                {
                    long catId = RevitCompat.GetId(schedule.Definition.CategoryId);
                    if (catId == (long)BuiltInCategory.OST_Revisions)
                        return CommandResult.Fail("Cannot place a titleblock revision schedule directly on a sheet.");
                    if (catId == (long)BuiltInCategory.OST_KeynoteTags)
                        return CommandResult.Fail("Cannot place a keynote legend directly on a sheet.");
                }
            }
            catch { }

            var segmentsSupported = TryGetSegmentCount(schedule, out var segmentCount);
            if (!segmentsSupported && segmentIndex > 0)
                return CommandResult.Fail("Placing a non-zero schedule segmentIndex requires Revit 2022.1 or later.");

            var segmentError = ScheduleLayoutContract.ValidateSegmentIndex(segmentIndex, segmentCount);
            if (segmentError != null)
                return CommandResult.Fail(segmentError);

            // An unsplit schedule is segment 0; Revit also treats -1 as the whole schedule.
            var effectiveSegmentIndex = segmentCount == 1 ? 0 : segmentIndex;

            // Check for an existing placement before opening a transaction so an idempotent
            // re-place never opens or rolls back a Revit transaction.
            var existing = FindExistingInstance(doc, sheet, schedule, effectiveSegmentIndex, segmentsSupported);
            if (existing != null)
            {
                var actualPoint = existing.Point;
                return CommandResult.Ok(new
                {
                    placed = false,
                    already_present = true,
                    sheet_id = RevitCompat.GetId(sheet.Id),
                    sheet_number = sheet.SheetNumber,
                    schedule_id = RevitCompat.GetId(schedule.Id),
                    schedule_name = schedule.Name,
                    schedule_instance_id = RevitCompat.GetId(existing.Id),
                    segmentIndex = effectiveSegmentIndex,
                    segmentCount,
                    point = new
                    {
                        x_mm = actualPoint != null ? Math.Round(ScheduleLayoutContract.ToMillimeters(actualPoint.X), 3) : xMm.Value,
                        y_mm = actualPoint != null ? Math.Round(ScheduleLayoutContract.ToMillimeters(actualPoint.Y), 3) : yMm.Value
                    },
                    error = (string)null
                });
            }

            var point = new XYZ(xMm.Value / ScheduleLayoutContract.MillimetersPerFoot, yMm.Value / ScheduleLayoutContract.MillimetersPerFoot, 0);

            using (var tx = new Transaction(doc, "RvtMcp: place schedule on sheet"))
            {
                tx.Start();
                try
                {
                    var instance = segmentCount == 1 && effectiveSegmentIndex == 0
                        ? ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, point)
                        : CreateSegmentedInstance(doc, sheet.Id, schedule.Id, point, effectiveSegmentIndex);
                    if (instance == null)
                        throw new Exception("ScheduleSheetInstance.Create returned null.");

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");

                    return CommandResult.Ok(new
                    {
                        placed = true,
                        already_present = false,
                        sheet_id = RevitCompat.GetId(sheet.Id),
                        sheet_number = sheet.SheetNumber,
                        schedule_id = RevitCompat.GetId(schedule.Id),
                        schedule_name = schedule.Name,
                        schedule_instance_id = RevitCompat.GetId(instance.Id),
                        segmentIndex = effectiveSegmentIndex,
                        segmentCount,
                        point = new { x_mm = xMm.Value, y_mm = yMm.Value },
                        error = (string)null
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Ok(new
                    {
                        placed = false,
                        already_present = false,
                        segmentIndex = effectiveSegmentIndex,
                        segmentCount,
                        error = ex.Message
                    });
                }
            }
        }

        // Kept out of Execute() with NoInlining so Revit 2022.0 (where ViewSchedule.GetSegmentCount,
        // ScheduleSheetInstance.SegmentIndex and the 5-arg Create overload do not exist yet) never
        // fails JIT compilation of Execute() when placing an unsplit schedule.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ReadSegmentCountApi(ViewSchedule schedule) => schedule.GetSegmentCount();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ReadInstanceSegmentIndexApi(ScheduleSheetInstance instance) => instance.SegmentIndex;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ScheduleSheetInstance CreateSegmentedInstance(Document doc, ElementId sheetId, ElementId scheduleId, XYZ point, int segmentIndex)
            => ScheduleSheetInstance.Create(doc, sheetId, scheduleId, point, segmentIndex);

        private static bool TryGetSegmentCount(ViewSchedule schedule, out int segmentCount)
        {
            try
            {
                segmentCount = ReadSegmentCountApi(schedule);
                if (segmentCount < 1) segmentCount = 1;
                return true;
            }
            catch (MissingMethodException)
            {
                segmentCount = 1;
                return false;
            }
            catch
            {
                segmentCount = 1;
                return true;
            }
        }

        /// <summary>
        /// The instance already showing this schedule's segment on this sheet, if any. Segment 0 and
        /// -1 both mean "the whole, unsplit schedule", so they are treated as the same segment.
        /// </summary>
        private static ScheduleSheetInstance FindExistingInstance(Document doc, ViewSheet sheet, ViewSchedule schedule, int segmentIndex, bool segmentsSupported)
        {
            var wanted = segmentIndex <= 0 ? 0 : segmentIndex;
            return new FilteredElementCollector(doc, sheet.Id)
                .OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>()
                .FirstOrDefault(instance =>
                {
                    try
                    {
                        if (instance.IsTitleblockRevisionSchedule) return false;
                        if (RevitCompat.GetId(instance.ScheduleId) != RevitCompat.GetId(schedule.Id)) return false;
                        var existingIndex = segmentsSupported ? ReadInstanceSegmentIndexApi(instance) : 0;
                        if (existingIndex < 0) existingIndex = 0;
                        return existingIndex == wanted;
                    }
                    catch
                    {
                        return false;
                    }
                });
        }
    }
}
