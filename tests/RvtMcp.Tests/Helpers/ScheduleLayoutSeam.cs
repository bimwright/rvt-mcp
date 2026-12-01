namespace RvtMcp.Tests;

/// <summary>
/// Shared test-only Revit API seam for the schedule layout handlers. It models just enough of
/// ViewSchedule, ScheduleSheetInstance, TextNoteType and Transaction to prove the handlers'
/// control flow: which segment is placed, when a split is rejected, what is read back, and that
/// an uncommitted transaction never reports success. It does not model native Revit behaviour.
/// </summary>
internal static class ScheduleLayoutSeam
{
    internal static readonly string[] Sources =
    {
        "src/shared/Handlers/Schedules/ScheduleLayoutContract.cs",
        "src/shared/Handlers/Schedules/ScheduleLayoutTarget.cs",
        "src/shared/Handlers/Schedules/ScheduleColumnWidthContract.cs",
        "src/shared/Handlers/Schedules/ScheduleColumnWidth.cs",
        "src/shared/Handlers/Schedules/SetScheduleAppearanceHandler.cs",
        "src/shared/Handlers/Schedules/SplitScheduleHandler.cs",
        "src/shared/Handlers/Sheets/PlaceScheduleOnSheetHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    };

    internal const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autodesk.Revit.DB
{
    public enum BuiltInCategory { INVALID = -1, OST_Revisions = -2000240, OST_KeynoteTags = -2005008, OST_Sheets = -2003100 }
    public enum BuiltInParameter { TEXT_SIZE = 1 }
    public enum ElementTypeGroup { TextNoteType = 1 }
    public enum SectionType { Body = 1 }
    public enum RowHeightOverrideOptions { None = 0, All = 1 }
    public enum TransactionStatus { Uninitialized, Started, Committed, RolledBack }

    public class ElementId
    {
        public int IntegerValue;
        public long Value => IntegerValue;
        public ElementId(int id) { IntegerValue = id; }
        public ElementId(long id) { IntegerValue = (int)id; }
        public static ElementId InvalidElementId = new ElementId(-1);
        public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
        public override int GetHashCode() => IntegerValue;
        public static bool operator ==(ElementId a, ElementId b) => Equals(a, b);
        public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b);
    }

    public class XYZ { public double X, Y, Z; public XYZ(double x, double y, double z) { X = x; Y = y; Z = z; } }
    public class Category { public ElementId Id; }

    public class Parameter
    {
        public double Value;
        public bool IsReadOnly;
        public double AsDouble() => Value;
        public bool Set(double value) { if (IsReadOnly) return false; Value = value; return true; }
    }

    public class Element
    {
        public ElementId Id;
        public virtual string Name { get; set; } = "";
        public Category Category;
        public int Owner = -1;
        public Document Document;
        public virtual Parameter get_Parameter(BuiltInParameter parameter) => null;
    }

    public class ElementType : Element { }

    public class TextNoteType : ElementType
    {
        public Parameter Size = new Parameter { Value = 3.0 / 304.8 };

        public override Parameter get_Parameter(BuiltInParameter parameter)
            => parameter == BuiltInParameter.TEXT_SIZE ? Size : null;

        public Element Duplicate(string name)
        {
            var copy = new TextNoteType { Name = name, Size = new Parameter { Value = Size.Value } };
            Document.Add(copy);
            return copy;
        }
    }

    public class View : Element { public bool IsTemplate; }

    public class ViewSheet : View
    {
        public string SheetNumber = "";
        public bool IsPlaceholder;
    }

    public class ScheduleFieldId
    {
        public int Value;
        public ScheduleFieldId(int value) { Value = value; }
    }

    public class ScheduleField
    {
        public string FieldName = "";
        public double SheetColumnWidth { get; set; }
        public double GridColumnWidth { get; set; }
        public string GetName() => FieldName;
    }

    public class ScheduleDefinition
    {
        public ElementId CategoryId;
        public bool IsFilteredBySheet;
        public List<ScheduleField> Fields = new List<ScheduleField>();
        public IList<ScheduleFieldId> GetFieldOrder()
            => Enumerable.Range(0, Fields.Count).Select(i => new ScheduleFieldId(i)).ToList();
        public ScheduleField GetField(ScheduleFieldId id)
            => id != null && id.Value >= 0 && id.Value < Fields.Count ? Fields[id.Value] : null;
    }

    public class ScheduleHeightsOnSheet
    {
        public double TitleHeight;
        public double ColumnHeaderHeight;
        public IList<double> BodyRowHeights = new List<double>();
        public IList<double> GetBodyRowHeights() => BodyRowHeights;
    }

    public class TableSectionData { public int NumberOfRows; }

    public class TableData
    {
        public TableSectionData Body = new TableSectionData();
        public TableSectionData GetSectionData(SectionType type) => Body;
    }

    public class ViewSchedule : View
    {
        public ScheduleDefinition Definition;
        public TableData Table = new TableData();
        public ScheduleHeightsOnSheet Heights = new ScheduleHeightsOnSheet();
        public ElementId BodyTextTypeId, HeaderTextTypeId, TitleTextTypeId;
        public int SegmentCount = 1;
        public List<double> SplitHeights = new List<double>();

        public double RowHeight { get; set; }
        public RowHeightOverrideOptions RowHeightOverride { get; set; }

        public ScheduleHeightsOnSheet GetScheduleHeightsOnSheet() => Heights;
        public TableData GetTableData() => Table;
        public int GetSegmentCount() => SegmentCount;

        // The last segment has no fixed height; Revit reports double.MaxValue for it.
        public double GetSegmentHeight(int index)
            => index >= 0 && index < SplitHeights.Count ? SplitHeights[index] : double.MaxValue;

        public void Split(IList<double> heights)
        {
            if (SegmentCount > 1) throw new InvalidOperationException("The schedule is already split.");
            SplitHeights = new List<double>(heights);
            SegmentCount = heights.Count + 1;
        }

        public void MergeSegments(int movedIndex, int targetIndex)
        {
            SegmentCount = 1;
            SplitHeights.Clear();
        }
    }

    public class ScheduleSheetInstance : Element
    {
        public ElementId ScheduleId;
        public int SegmentIndex;
        public bool IsTitleblockRevisionSchedule;

        public static ScheduleSheetInstance Create(Document doc, ElementId sheetId, ElementId scheduleId, XYZ point, int segmentIndex)
            => doc.Add(new ScheduleSheetInstance
            {
                ScheduleId = scheduleId,
                SegmentIndex = segmentIndex,
                Owner = sheetId.IntegerValue
            });
    }

    public class Document
    {
        public Dictionary<int, Element> Items = new Dictionary<int, Element>();
        public int Transactions, NextId = 1000;
        public bool FailCommit;
        public View ActiveView;
        public ElementId DefaultTextTypeId = ElementId.InvalidElementId;

        public T Add<T>(T element) where T : Element
        {
            if (element.Id == null) element.Id = new ElementId(NextId++);
            element.Document = this;
            Items[element.Id.IntegerValue] = element;
            return element;
        }

        public Element GetElement(ElementId id)
            => id != null && Items.TryGetValue(id.IntegerValue, out var element) ? element : null;

        public ElementId GetDefaultElementTypeId(ElementTypeGroup group) => DefaultTextTypeId;
        public void Regenerate() { }
    }

    public class FilteredElementCollector : IEnumerable<Element>
    {
        private readonly Document _doc;
        private readonly ElementId _view;
        private readonly List<Func<Element, bool>> _rules = new List<Func<Element, bool>>();

        public FilteredElementCollector(Document doc) { _doc = doc; }
        public FilteredElementCollector(Document doc, ElementId view) { _doc = doc; _view = view; }

        public FilteredElementCollector OfClass(Type type)
        {
            _rules.Add(element => type.IsAssignableFrom(element.GetType()));
            return this;
        }

        public IEnumerator<Element> GetEnumerator()
            => _doc.Items.Values
                .Where(element => _view == null || element.Owner == _view.IntegerValue)
                .Where(element => _rules.All(rule => rule(element)))
                .ToList()
                .GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class Transaction : IDisposable
    {
        private readonly Document _doc;
        private TransactionStatus _status;
        private Dictionary<int, Element> _snapshot;
        private List<Tuple<ViewSchedule, int, List<double>>> _scheduleSnapshot;

        public Transaction(Document doc, string name) { _doc = doc; }

        public TransactionStatus Start()
        {
            _doc.Transactions++;
            _snapshot = new Dictionary<int, Element>(_doc.Items);
            // The element dictionary is a shallow copy, so the schedule's own split state has to
            // be captured separately for a rollback to restore it.
            _scheduleSnapshot = _doc.Items.Values.OfType<ViewSchedule>()
                .Select(schedule => Tuple.Create(schedule, schedule.SegmentCount, new List<double>(schedule.SplitHeights)))
                .ToList();
            return _status = TransactionStatus.Started;
        }

        public bool HasStarted() => _status == TransactionStatus.Started;

        private void Restore()
        {
            _doc.Items = _snapshot;
            foreach (var saved in _scheduleSnapshot)
            {
                saved.Item1.SegmentCount = saved.Item2;
                saved.Item1.SplitHeights = new List<double>(saved.Item3);
            }
        }

        public TransactionStatus RollBack()
        {
            Restore();
            return _status = TransactionStatus.RolledBack;
        }

        public TransactionStatus Commit()
        {
            if (!_doc.FailCommit) return _status = TransactionStatus.Committed;
            // A refused commit rolls the document back, as Revit does.
            Restore();
            return _status = TransactionStatus.RolledBack;
        }

        public void Dispose() { if (HasStarted()) RollBack(); }
    }
}

namespace Autodesk.Revit.UI
{
    public class UIDocument { public Document Document; }
    public class UIApplication { public UIDocument ActiveUIDocument; }
}

namespace RvtMcp.Plugin
{
    public interface IRevitCommand { }

    public class CommandResult
    {
        public bool Success;
        public string Error;
        public object Data;
        public static CommandResult Fail(string error) => new CommandResult { Error = error };
        public static CommandResult Ok(object data) => new CommandResult { Success = true, Data = data };
    }
}

public static class Probe
{
    private const double Mm = 304.8;
    private const int Rows = 32;

    private static Document NewDocument()
    {
        var doc = new Document();
        var defaultType = doc.Add(new TextNoteType { Id = new ElementId(20), Name = "Text 3mm" });
        defaultType.Size.Value = 3.0 / Mm;
        doc.DefaultTextTypeId = defaultType.Id;
        return doc;
    }

    private static ViewSchedule NewSchedule(Document doc)
    {
        var schedule = doc.Add(new ViewSchedule { Id = new ElementId(50), Name = "Door Schedule" });
        schedule.Definition = new ScheduleDefinition { CategoryId = new ElementId((int)BuiltInCategory.OST_Sheets) };
        schedule.Definition.Fields.Add(new ScheduleField { FieldName = "Mark" });
        schedule.Definition.Fields.Add(new ScheduleField { FieldName = "Volume" });
        schedule.Table.Body.NumberOfRows = Rows;
        schedule.Heights = new ScheduleHeightsOnSheet
        {
            TitleHeight = 10 / Mm,
            ColumnHeaderHeight = 6 / Mm,
            BodyRowHeights = Enumerable.Repeat(5 / Mm, Rows).ToList()
        };
        return schedule;
    }

    public static string Run(string scenario)
    {
        var doc = NewDocument();
        var schedule = NewSchedule(doc);
        var sheet = doc.Add(new ViewSheet { Id = new ElementId(60), SheetNumber = "A-101" });
        doc.ActiveView = sheet;

        if (scenario.StartsWith("place_", StringComparison.Ordinal)) return RunPlace(doc, schedule, sheet, scenario);
        if (scenario.StartsWith("split_", StringComparison.Ordinal)) return RunSplit(doc, schedule, scenario);
        return RunAppearance(doc, schedule, scenario);
    }

    private static string RunAppearance(Document doc, ViewSchedule schedule, string scenario)
    {
        var request = new JObject { ["scheduleId"] = 50 };
        switch (scenario)
        {
            case "appearance_normal":
                request["columnWidths"] = new JObject { ["mark"] = 74 };
                request["bodyTextSizeMm"] = 2.5;
                break;
            case "appearance_unknown_field":
                request["columnWidths"] = new JObject { ["Nope"] = 74 };
                break;
            case "appearance_no_change":
                break;
            case "appearance_missing_schedule":
                request.Remove("scheduleId");
                request["bodyTextSizeMm"] = 2.5;
                break;
            case "appearance_row_height":
                request["rowHeightMm"] = 5;
                break;
            case "appearance_uncommitted":
                request["titleTextSizeMm"] = 4;
                doc.FailCommit = true;
                break;
        }

        var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
        var result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app, request.ToString());
        return Describe(doc, result);
    }

    private static string RunSplit(Document doc, ViewSchedule schedule, string scenario)
    {
        var request = new JObject { ["scheduleId"] = 50 };
        switch (scenario)
        {
            case "split_normal":
                request["rowCounts"] = new JArray(12, 12, 8);
                break;
            case "split_uncommitted":
                request["rowCounts"] = new JArray(12, 12, 8);
                doc.FailCommit = true;
                break;
            case "split_mismatch":
                request["rowCounts"] = new JArray(12, 12, 9);
                break;
            case "split_rows_per_segment":
                request["rowsPerSegment"] = 10;
                request["segmentCount"] = 3;
                break;
            case "split_merge":
                schedule.SegmentCount = 3;
                schedule.SplitHeights.AddRange(new[] { 76 / Mm, 76 / Mm });
                request["merge"] = true;
                break;
            case "split_sheet_filtered":
                schedule.Definition.IsFilteredBySheet = true;
                request["rowCounts"] = new JArray(16, 16);
                break;
            case "split_no_input":
                break;
        }

        var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
        var result = new RvtMcp.Plugin.Handlers.SplitScheduleHandler().Execute(app, request.ToString());
        return Describe(doc, result);
    }

    private static string RunPlace(Document doc, ViewSchedule schedule, ViewSheet sheet, string scenario)
    {
        var request = new JObject { ["sheet_id"] = 60, ["schedule_id"] = 50, ["x_mm"] = 100, ["y_mm"] = 50 };
        switch (scenario)
        {
            case "place_normal":
                schedule.SegmentCount = 2;
                schedule.SplitHeights.Add(76 / Mm);
                request["segmentIndex"] = 1;
                break;
            case "place_out_of_range":
                request["segmentIndex"] = 2;
                break;
            case "place_duplicate":
                doc.Add(new ScheduleSheetInstance
                {
                    Id = new ElementId(70),
                    ScheduleId = schedule.Id,
                    SegmentIndex = -1,
                    Owner = sheet.Id.IntegerValue
                });
                request["segmentIndex"] = 0;
                break;
            case "place_uncommitted":
                doc.FailCommit = true;
                break;
        }

        var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
        var result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app, request.ToString());
        return Describe(doc, result);
    }

    private static string Describe(Document doc, RvtMcp.Plugin.CommandResult result)
    {
        var json = JObject.FromObject(new { success = result.Success, error = result.Error, data = result.Data });
        json["transactions"] = doc.Transactions;
        json["instances"] = doc.Items.Values.Count(element => element is ScheduleSheetInstance);
        json["textTypes"] = doc.Items.Values.Count(element => element is TextNoteType);
        var schedule = doc.Items.Values.OfType<ViewSchedule>().FirstOrDefault();
        json["segments"] = schedule == null ? 0 : schedule.GetSegmentCount();
        return json.ToString();
    }
}
""";
}
