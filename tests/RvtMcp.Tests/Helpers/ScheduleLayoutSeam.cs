namespace RvtMcp.Tests;

/// <summary>
/// Shared test-only Revit API seam for the schedule layout handlers (SetScheduleAppearanceHandler
/// and PlaceScheduleOnSheetHandler). Models ViewSchedule, ScheduleSheetInstance, TextNoteType and
/// Transaction enough to verify control flow, readback, style-aware text matching, Revit 2022.0
/// fallback, transaction rollback on early exit, and idempotent re-placement.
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
    public enum BuiltInParameter { TEXT_SIZE = 1, TEXT_FONT = 2, TEXT_STYLE_BOLD = 3, TEXT_STYLE_ITALIC = 4 }
    public enum ElementTypeGroup { TextNoteType = 1 }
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
        public string StringValue;
        public int IntValue;
        public bool IsReadOnly;
        public double AsDouble() => Value;
        public string AsString() => StringValue;
        public int AsInteger() => IntValue;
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
        public Parameter Font = new Parameter { StringValue = "Arial" };
        public Parameter Bold = new Parameter { IntValue = 0 };
        public Parameter Italic = new Parameter { IntValue = 0 };

        public override Parameter get_Parameter(BuiltInParameter parameter)
        {
            if (parameter == BuiltInParameter.TEXT_SIZE) return Size;
            if (parameter == BuiltInParameter.TEXT_FONT) return Font;
            if (parameter == BuiltInParameter.TEXT_STYLE_BOLD) return Bold;
            if (parameter == BuiltInParameter.TEXT_STYLE_ITALIC) return Italic;
            return null;
        }

        public Element Duplicate(string name)
        {
            var copy = new TextNoteType
            {
                Name = name,
                Size = new Parameter { Value = Size.Value },
                Font = new Parameter { StringValue = Font.StringValue },
                Bold = new Parameter { IntValue = Bold.IntValue },
                Italic = new Parameter { IntValue = Italic.IntValue }
            };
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
        public ElementId CategoryId = new ElementId(-1);
        public List<ScheduleField> Fields = new List<ScheduleField>();
        public IList<ScheduleFieldId> GetFieldOrder() => Enumerable.Range(0, Fields.Count).Select(i => new ScheduleFieldId(i)).ToList();
        public ScheduleField GetField(ScheduleFieldId id) => Fields[id.Value];
    }

    public class ViewSchedule : View
    {
        public ScheduleDefinition Definition = new ScheduleDefinition();
        public ElementId BodyTextTypeId;
        public ElementId HeaderTextTypeId;
        public ElementId TitleTextTypeId;
        public int SegmentCount = 1;
        public bool ThrowMissingMethodOnSegmentApi;

        public int GetSegmentCount()
        {
            if (ThrowMissingMethodOnSegmentApi) throw new MissingMethodException("ViewSchedule.GetSegmentCount");
            return SegmentCount;
        }
    }

    public class ScheduleSheetInstance : Element
    {
        public ElementId ScheduleId;
        public int SegmentIndex;
        public XYZ Point;
        public bool IsTitleblockRevisionSchedule;

        public static ScheduleSheetInstance Create(Document doc, ElementId sheetId, ElementId scheduleId, XYZ point)
        {
            doc.FourArgCreateCalls++;
            var instance = new ScheduleSheetInstance { ScheduleId = scheduleId, SegmentIndex = -1, Point = point, Owner = sheetId.IntegerValue };
            doc.Add(instance);
            return instance;
        }

        public static ScheduleSheetInstance Create(Document doc, ElementId sheetId, ElementId scheduleId, XYZ point, int segmentIndex)
        {
            doc.FiveArgCreateCalls++;
            if (doc.ThrowMissingMethodOnFiveArgCreate) throw new MissingMethodException("ScheduleSheetInstance.Create(5)");
            var instance = new ScheduleSheetInstance { ScheduleId = scheduleId, SegmentIndex = segmentIndex, Point = point, Owner = sheetId.IntegerValue };
            doc.Add(instance);
            return instance;
        }
    }

    public class Document
    {
        public List<Element> Elements = new List<Element>();
        public View ActiveView;
        public ElementId DefaultTextTypeId = ElementId.InvalidElementId;
        public bool CommitFails;
        public bool ThrowMissingMethodOnFiveArgCreate;
        public int Transactions;
        public int Committed;
        public int RolledBack;
        public int FourArgCreateCalls;
        public int FiveArgCreateCalls;
        private int _nextId = 100;

        public Element Add(Element element, int? explicitId = null)
        {
            element.Id = new ElementId(explicitId ?? _nextId++);
            element.Document = this;
            Elements.Add(element);
            return element;
        }

        public Element GetElement(ElementId id) => Elements.FirstOrDefault(e => e.Id == id);
        public ElementId GetDefaultElementTypeId(ElementTypeGroup group) => group == ElementTypeGroup.TextNoteType ? DefaultTextTypeId : ElementId.InvalidElementId;
    }

    public class FilteredElementCollector : IEnumerable<Element>
    {
        private readonly Document _doc;
        private readonly int? _owner;
        private Type _type;
        public FilteredElementCollector(Document doc) { _doc = doc; }
        public FilteredElementCollector(Document doc, ElementId owner) { _doc = doc; _owner = owner.IntegerValue; }
        public FilteredElementCollector OfClass(Type type) { _type = type; return this; }
        public IEnumerator<Element> GetEnumerator() => _doc.Elements
            .Where(e => (_owner == null || e.Owner == _owner) && (_type == null || _type.IsInstanceOfType(e)))
            .GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class Transaction : IDisposable
    {
        private readonly Document _doc;
        private bool _active;
        private int _elementCountAtStart;
        public Transaction(Document doc, string name) { _doc = doc; }
        public void Start() { _doc.Transactions++; _elementCountAtStart = _doc.Elements.Count; _active = true; }
        public bool HasStarted() => _active;
        public void RollBack()
        {
            if (!_active) return;
            _doc.RolledBack++;
            if (_doc.Elements.Count > _elementCountAtStart)
                _doc.Elements.RemoveRange(_elementCountAtStart, _doc.Elements.Count - _elementCountAtStart);
            _active = false;
        }
        public TransactionStatus Commit()
        {
            if (_doc.CommitFails) { RollBack(); return TransactionStatus.RolledBack; }
            _doc.Committed++;
            _active = false;
            return TransactionStatus.Committed;
        }
        public void Dispose() { if (_active) RollBack(); }
    }
}

namespace Autodesk.Revit.UI
{
    public class UIDocument { public Document Document; }
    public class UIApplication { public UIDocument ActiveUIDocument; }
}

namespace RvtMcp.Plugin
{
    public interface IRevitCommand
    {
        string Name { get; }
        string Description { get; }
        string ParametersSchema { get; }
        CommandResult Execute(UIApplication app, string paramsJson);
    }

    public class CommandResult
    {
        public bool Success;
        public object Data;
        public string Error;
        public static CommandResult Ok(object data) => new CommandResult { Success = true, Data = data };
        public static CommandResult Fail(string error) => new CommandResult { Error = error };
    }
}

public static class Probe
{
    public static string Run(string scenario)
    {
        var doc = new Document();
        var defaultText = (TextNoteType)doc.Add(new TextNoteType { Name = "Arial 3mm" }, 5);
        doc.DefaultTextTypeId = defaultText.Id;
        var sheet = (ViewSheet)doc.Add(new ViewSheet { Name = "Plan Sheet", SheetNumber = "A101" }, 10);
        var schedule = (ViewSchedule)doc.Add(new ViewSchedule { Name = "Door Schedule" }, 20);
        schedule.Definition.Fields.Add(new ScheduleField { FieldName = "Mark", SheetColumnWidth = 40.0 / 304.8 });
        schedule.Definition.Fields.Add(new ScheduleField { FieldName = "Volume", SheetColumnWidth = 30.0 / 304.8 });

        var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
        RvtMcp.Plugin.CommandResult result;

        switch (scenario)
        {
            case "appearance_normal":
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20,\"bodyTextSizeMm\":2.5,\"columnWidths\":{\"Mark\":74}}");
                break;
            case "appearance_skips_bold_mismatch":
                doc.Add(new TextNoteType { Name = "Callout Bold 2.5mm", Size = new Parameter { Value = 2.5 / 304.8 }, Bold = new Parameter { IntValue = 1 } }, 6);
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20,\"bodyTextSizeMm\":2.5}");
                break;
            case "appearance_reuses_matching_style":
                doc.Add(new TextNoteType { Name = "Arial 2.5mm", Size = new Parameter { Value = 2.5 / 304.8 } }, 7);
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20,\"bodyTextSizeMm\":2.5}");
                break;
            case "appearance_no_text_types_rolls_back":
                doc.Elements.Remove(defaultText);
                doc.DefaultTextTypeId = ElementId.InvalidElementId;
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20,\"bodyTextSizeMm\":2.5}");
                break;
            case "appearance_unknown_field":
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20,\"columnWidths\":{\"Nope\":40}}");
                break;
            case "appearance_no_change":
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20}");
                break;
            case "appearance_missing_schedule":
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"bodyTextSizeMm\":2.5}");
                break;
            case "appearance_uncommitted":
                doc.CommitFails = true;
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20,\"bodyTextSizeMm\":2.5}");
                break;
            case "appearance_row_height":
                result = new RvtMcp.Plugin.Handlers.SetScheduleAppearanceHandler().Execute(app,
                    "{\"scheduleId\":20,\"rowHeightMm\":6.0}");
                break;
            case "place_unsplit_uses_four_arg":
                result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app,
                    "{\"sheet_id\":10,\"schedule_id\":20,\"x_mm\":100,\"y_mm\":50}");
                break;
            case "place_normal":
                schedule.SegmentCount = 2;
                result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app,
                    "{\"sheet_id\":10,\"schedule_id\":20,\"segmentIndex\":1,\"x_mm\":100,\"y_mm\":50}");
                break;
            case "place_out_of_range":
                result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app,
                    "{\"sheet_id\":10,\"schedule_id\":20,\"segmentIndex\":1,\"x_mm\":100,\"y_mm\":50}");
                break;
            case "place_duplicate":
                doc.Add(new ScheduleSheetInstance
                {
                    ScheduleId = schedule.Id,
                    SegmentIndex = -1,
                    Owner = sheet.Id.IntegerValue,
                    Point = new XYZ(250.0 / 304.8, 120.0 / 304.8, 0)
                }, 70);
                result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app,
                    "{\"sheet_id\":10,\"schedule_id\":20,\"segmentIndex\":0,\"x_mm\":100,\"y_mm\":50}");
                break;
            case "place_uncommitted":
                doc.CommitFails = true;
                result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app,
                    "{\"sheet_id\":10,\"schedule_id\":20,\"x_mm\":100,\"y_mm\":50}");
                break;
            case "place_r22_0_unsplit_ok":
                schedule.ThrowMissingMethodOnSegmentApi = true;
                doc.ThrowMissingMethodOnFiveArgCreate = true;
                result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app,
                    "{\"sheet_id\":10,\"schedule_id\":20,\"segmentIndex\":0,\"x_mm\":100,\"y_mm\":50}");
                break;
            case "place_r22_0_segmented_refused":
                schedule.ThrowMissingMethodOnSegmentApi = true;
                doc.ThrowMissingMethodOnFiveArgCreate = true;
                result = new RvtMcp.Plugin.Handlers.PlaceScheduleOnSheetHandler().Execute(app,
                    "{\"sheet_id\":10,\"schedule_id\":20,\"segmentIndex\":1,\"x_mm\":100,\"y_mm\":50}");
                break;
            default:
                throw new ArgumentException("Unknown scenario: " + scenario);
        }

        return JsonConvert.SerializeObject(new
        {
            success = result.Success,
            data = result.Data,
            error = result.Error,
            transactions = doc.Transactions,
            committed = doc.Committed,
            rolledBack = doc.RolledBack,
            fourArgCreates = doc.FourArgCreateCalls,
            fiveArgCreates = doc.FiveArgCreateCalls,
            textTypes = doc.Elements.OfType<TextNoteType>().Count(),
            textTypeNames = doc.Elements.OfType<TextNoteType>().Select(t => t.Name).ToArray(),
            instances = doc.Elements.OfType<ScheduleSheetInstance>().Count()
        });
    }
}
""";
}
