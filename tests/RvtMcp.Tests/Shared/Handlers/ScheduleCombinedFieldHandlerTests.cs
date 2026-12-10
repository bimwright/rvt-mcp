using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests;

// Live Revit 2022 (2026-12-10): every combined field failed. add_schedule_field said "CombinedParameterData.Create
// failed for 'Mark'", create_schedule "Could not invoke CombinedParameterData.Create with any known signature":
// Revit's TableCellCombinedParameterData.Create() takes no arguments. create_schedule also still accepted
// type=formula and failed deep inside with "does not expose AddField(ScheduleFieldType, string, ForgeTypeId)".
// The seam below copies the Revit 2022 API shape that revit_describe_api reported on that host.
public class ScheduleCombinedFieldHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Schedules/AddScheduleFieldHandler.cs",
        "src/shared/Handlers/Schedules/CreateScheduleHandler.cs",
        "src/shared/Handlers/Schedules/UpdateScheduleFieldHandler.cs",
        "src/shared/Handlers/Schedules/ScheduleCombinedField.cs",
        "src/shared/Handlers/Schedules/ScheduleFieldKindInput.cs",
        "src/shared/Handlers/Schedules/ScheduleSortInput.cs",
        "src/shared/Infrastructure/ParameterSpecResolver.cs",
        "src/shared/Infrastructure/ParameterUnitConverter.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    private const string MarkAndComments =
        "[{\"parameterName\":\"Mark\",\"separator\":\"-\"},{\"parameterName\":\"Comments\",\"prefix\":\"(\",\"suffix\":\")\"}]";

    private static JObject Run(string handler, string request) =>
        Probe.Value(new JObject { ["handler"] = handler, ["request"] = JObject.Parse(request) }.ToString());

    private static void AssertMarkAndCommentsSegments(JToken field)
    {
        Assert.True(field.Value<bool>("combined"));
        var segments = (JArray)field["segments"]!;
        Assert.Equal(2, segments.Count);
        Assert.Equal("-1001203||-|", segments[0]!.Value<string>("text"));
        Assert.Equal("-1010106|(||)", segments[1]!.Value<string>("text"));
    }

    [Fact]
    public void Add_schedule_field_inserts_a_combined_field_with_its_segments_in_order()
    {
        var result = Run("add", "{\"scheduleId\":500,\"field\":{\"type\":\"combined\",\"name\":\"Tag\",\"segments\":" + MarkAndComments + "}}");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("committed", result.Value<string>("transaction"));
        Assert.Equal("Tag", result["data"]!.Value<string>("fieldName"));
        var field = Assert.Single(result["fields"]!, f => f.Value<string>("name") == "Tag");
        AssertMarkAndCommentsSegments(field);
    }

    [Fact]
    public void Create_schedule_adds_a_combined_field_after_the_parameter_fields()
    {
        var result = Run("create", "{\"category\":\"Walls\",\"name\":\"S\",\"fields\":[{\"parameterName\":\"Type\"},{\"type\":\"combined\",\"name\":\"Tag\",\"segments\":" + MarkAndComments + "}]}");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("committed", result.Value<string>("transaction"));
        Assert.Equal(new[] { "Type", "Tag" }, result["fields"]!.Select(f => f.Value<string>("name")));
        AssertMarkAndCommentsSegments(result["fields"]![1]!);
    }

    [Fact]
    public void Create_schedule_refuses_a_formula_field_and_rolls_back()
    {
        var result = Run("create", "{\"category\":\"Walls\",\"name\":\"S\",\"fields\":[{\"parameterName\":\"Type\"},{\"type\":\"formula\",\"name\":\"F\",\"specType\":\"Length\",\"formula\":\"Length * 2\"}]}");

        Assert.False(result.Value<bool>("success"));
        Assert.Equal("fields[1]: " + ScheduleFieldKindInput.FormulaUnsupported, result.Value<string>("error"));
        Assert.Equal("rolled_back", result.Value<string>("transaction"));
    }

    [Fact]
    public void A_segment_naming_an_unknown_parameter_is_refused_with_its_position()
    {
        var result = Run("add", "{\"scheduleId\":500,\"field\":{\"type\":\"combined\",\"name\":\"Tag\",\"segments\":[{\"parameterName\":\"Mark\"},{\"parameterName\":\"Nope\"}]}}");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("field.segments[1]: parameter 'Nope' is not a schedulable field of this schedule.", result.Value<string>("error"));
        Assert.Equal("rolled_back", result.Value<string>("transaction"));
        Assert.DoesNotContain(result["fields"]!, f => f.Value<string>("name") == "Tag");
    }

    [Fact]
    public void Update_schedule_field_replaces_the_segments_of_a_combined_field()
    {
        var result = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Existing Tag\"},\"changes\":{\"combinedParameters\":" + MarkAndComments + "}}");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(new[] { "combinedParameters" }, result["data"]!["applied"]!.Values<string>());
        Assert.Empty((JArray)result["data"]!["skipped"]!);
        AssertMarkAndCommentsSegments(Assert.Single(result["fields"]!, f => f.Value<string>("name") == "Existing Tag"));
    }

    // Live Revit 2022 (2026-12-10): one segment made SetCombinedParameters throw a bare "Parameter name: data".
    [Fact]
    public void Update_schedule_field_refuses_a_combined_field_with_one_parameter_and_says_why()
    {
        var result = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Existing Tag\"},\"changes\":{\"combinedParameters\":[{\"parameterName\":\"Comments\"}]}}");

        Assert.False(result.Value<bool>("success"));
        Assert.Equal("rolled_back", result.Value<string>("transaction"));
        Assert.Equal("combinedParameters needs at least two parameters: Revit does not accept a combined field with one parameter.",
            Assert.Single((JArray)result["data"]!["skipped"]!)!.Value<string>("reason"));
    }

    [Fact]
    public void Add_schedule_field_refuses_a_combined_field_with_one_parameter()
    {
        var result = Run("add", "{\"scheduleId\":500,\"field\":{\"type\":\"combined\",\"name\":\"Tag\",\"segments\":[{\"parameterName\":\"Mark\"}]}}");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("field.segments needs at least two parameters", result.Value<string>("error"));
    }

    [Fact]
    public void Update_schedule_field_applies_other_changes_and_skips_the_formula_with_the_reason()
    {
        var result = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Existing Tag\"},\"changes\":{\"formula\":\"Length * 2\",\"hidden\":true}}");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("committed", result.Value<string>("transaction"));
        Assert.Equal(new[] { "hidden" }, result["data"]!["applied"]!.Values<string>());
        var skipped = Assert.Single((JArray)result["data"]!["skipped"]!);
        Assert.Equal("formula", skipped!.Value<string>("key"));
        Assert.Equal(ScheduleFieldKindInput.FormulaNotEditable, skipped.Value<string>("reason"));
    }

    // Live sweep pattern (PR #132): a call that changed nothing reported success.
    [Fact]
    public void Update_schedule_field_fails_and_rolls_back_when_no_change_applies()
    {
        var result = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Existing Tag\"},\"changes\":{\"formula\":\"Length * 2\"}}");

        Assert.False(result.Value<bool>("success"));
        Assert.Equal("No change was applied: formula: " + ScheduleFieldKindInput.FormulaNotEditable, result.Value<string>("error"));
        Assert.Equal("rolled_back", result.Value<string>("transaction"));
        Assert.Equal("formula", Assert.Single((JArray)result["data"]!["skipped"]!)!.Value<string>("key"));
    }

    // Schedule 500 has a parameter field "Type" and a combined field "Existing Tag" (segments: Type, Mark).
    // Schedulable fields: Type (-1002), Mark (-1001203), Comments (-1010106).
    private const string Seam = """
using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
namespace Autodesk.Revit.DB {
 public enum BuiltInParameter { INVALID = -1, VIEW_PHASE = 1 }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public enum ScheduleFieldType { Instance, ElementType, Count, Formula, CombinedParameter }
 public enum ScheduleFieldDisplayType { Standard, Totals, Min, Max, MinMax }
 public enum ScheduleHeadingOrientation { Horizontal, Vertical }
 public enum ScheduleHorizontalAlignment { Left, Center, Right }
 public enum ScheduleFilterType { Equal, NotEqual, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, Contains, NotContains, BeginsWith, NotBeginsWith, EndsWith, NotEndsWith, HasParameter, HasNoParameter, HasValue, HasNoValue }
 public enum ScheduleSortOrder { Ascending, Descending }
 public class Definition { public string Name; public ForgeTypeId Spec; public ForgeTypeId GetDataType() => Spec; }
 public class Parameter { public Definition Definition; public StorageType StorageType; public bool IsReadOnly; public ElementId AsElementId() => ElementId.InvalidElementId; public bool Set(ElementId id) => true; }
 public static class LabelUtils { public static string GetLabelFor(BuiltInParameter p) => p.ToString(); }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ElementId a, ElementId b) => Equals(a, b);
  public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b);
 }
""" + RvtMcp.Tests.Shared.Handlers.SpecUnitHandlerTests.CommonRevitUnitTypes + """
 public class Element { public ElementId Id = new ElementId(500); public string Name = "Sched"; public Parameter get_Parameter(BuiltInParameter p) => null; }
 public class Phase : Element {}
 public class Category { public ElementId Id = new ElementId(-2000011); }
 public class ScheduleFieldId { public int IntegerValue; public ScheduleFieldId(int id) { IntegerValue = id; }
  public override bool Equals(object o) => o is ScheduleFieldId s && s.IntegerValue == IntegerValue; public override int GetHashCode() => IntegerValue; }
 public class ScheduleFilter {
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t) {}
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, double v) {}
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, int v) {}
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, string v) {}
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, ElementId v) {}
 }
 public class ScheduleSortGroupField {
  public bool ShowHeader, ShowFooter, ShowBlankLine;
  public ScheduleSortGroupField(ScheduleFieldId f, ScheduleSortOrder o) {}
 }
 // Revit 2022 shape: static Create() without arguments and settable members.
 public class TableCellCombinedParameterData {
  private TableCellCombinedParameterData() {}
  public static TableCellCombinedParameterData Create() => new TableCellCombinedParameterData();
  public ElementId CategoryId { get; set; } = ElementId.InvalidElementId;
  public ElementId ParamId { get; set; } = ElementId.InvalidElementId;
  public string Prefix { get; set; } = "";
  public string Separator { get; set; } = "";
  public string Suffix { get; set; } = "";
 }
 public class SchedulableField {
  public string Name; public ElementId ParameterId; public ScheduleFieldType FieldType = ScheduleFieldType.Instance;
  public string GetName(Document d) => Name;
 }
 public class ScheduleField {
  public ScheduleFieldId FieldId; public string Name; public string ColumnHeading = ""; public bool IsHidden;
  public ScheduleHorizontalAlignment HorizontalAlignment; public ScheduleFieldDisplayType DisplayType; public ScheduleHeadingOrientation HeadingOrientation;
  public bool IsCombinedParameterField { get; set; }
  public IList<TableCellCombinedParameterData> Segments = new List<TableCellCombinedParameterData>();
  public string GetName() => Name;
  public ForgeTypeId GetSpecTypeId() => new ForgeTypeId("autodesk.spec:spec.string-2.0.0");
  public IList<TableCellCombinedParameterData> GetCombinedParameters() => Segments;
  public void SetCombinedParameters(IList<TableCellCombinedParameterData> data) {
   if (!IsCombinedParameterField) throw new InvalidOperationException("not combined");
   if (data.Count < 2) throw new ArgumentException("\r\nParameter name: data");
   Segments = data.ToList();
  }
 }
 public class ScheduleDefinition {
  public bool IsItemized = true;
  public List<ScheduleField> Fields = new List<ScheduleField>();
  public IList<SchedulableField> Schedulable = new List<SchedulableField> {
   new SchedulableField { Name = "Type", ParameterId = new ElementId(-1002) },
   new SchedulableField { Name = "Mark", ParameterId = new ElementId(-1001203) },
   new SchedulableField { Name = "Comments", ParameterId = new ElementId(-1010106) } };
  private int _nextId = 1;
  private ScheduleField Insert(ScheduleField f, int index) { f.FieldId = new ScheduleFieldId(_nextId++); Fields.Insert(index, f); return f; }
  public int GetFieldCount() => Fields.Count;
  public IList<ScheduleFieldId> GetFieldOrder() => Fields.Select(f => f.FieldId).ToList();
  public void SetFieldOrder(IList<ScheduleFieldId> order) { Fields = order.Select(id => Fields.First(f => f.FieldId.Equals(id))).ToList(); }
  public ScheduleField GetField(ScheduleFieldId id) => Fields.FirstOrDefault(f => f.FieldId.Equals(id));
  public ScheduleField GetField(int index) => Fields[index];
  public IList<SchedulableField> GetSchedulableFields() => Schedulable;
  public ScheduleField AddField(SchedulableField s) => Insert(new ScheduleField { Name = s.Name }, Fields.Count);
  public bool IsValidCombinedParameters(IList<TableCellCombinedParameterData> data) => data.Count > 1 && data.All(d => d.ParamId != ElementId.InvalidElementId);
  public ScheduleField InsertCombinedParameterField(IList<TableCellCombinedParameterData> data, string name, int index) {
   if (!IsValidCombinedParameters(data)) throw new ArgumentException("invalid combined parameters");
   return Insert(new ScheduleField { Name = name, ColumnHeading = name, IsCombinedParameterField = true, Segments = data.ToList() }, index);
  }
  public void AddFilter(ScheduleFilter f) {}
  public void AddSortGroupField(ScheduleSortGroupField f) {}
 }
 public class ViewSchedule : Element {
  public ScheduleDefinition Definition = new ScheduleDefinition();
  public static ViewSchedule Created;
  public static ViewSchedule CreateSchedule(Document d, ElementId categoryId) => Created = new ViewSchedule();
 }
 public class Transaction : IDisposable {
  public static string Outcome = "none";
  public Transaction(Document d, string n) {}
  public TransactionStatus Start() { Outcome = "started"; return TransactionStatus.Started; }
  public TransactionStatus Commit() { Outcome = "committed"; return TransactionStatus.Committed; }
  public TransactionStatus RollBack() { Outcome = "rolled_back"; return TransactionStatus.RolledBack; }
  public bool HasStarted() => Outcome == "started";
  public void Dispose() {}
 }
 public class Document {
  public Element ActiveView = new Element();
  public ViewSchedule Schedule;
  public Element GetElement(ElementId id) => id.IntegerValue == 500 ? Schedule : null;
 }
 public class FilteredElementCollector : IEnumerable<Element> {
  public FilteredElementCollector(Document d) {}
  public FilteredElementCollector OfClass(Type t) => this;
  public IEnumerator<Element> GetEnumerator() => new List<Element>().GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult {
  public bool Success; public string Error; public object Data;
  public static CommandResult Fail(string e) => new CommandResult { Error = e };
  public static CommandResult Ok(object d) => new CommandResult { Success = true, Data = d };
 }
}
namespace RvtMcp.Plugin.Handlers {
 internal static class ScheduleElementIdFilter {
  public static ElementId Resolve(Document d, ViewSchedule s, ScheduleFieldId f, JToken v) => null;
 }
 internal static class CategoryLookup {
  public static Category FindByName(Document d, string name) => new Category();
 }
}
public static class Probe {
 public static string Run(string scenario) {
  var input = JObject.Parse(scenario);
  var request = input["request"].ToString();
  var schedule = new ViewSchedule();
  var type = schedule.Definition.AddField(schedule.Definition.Schedulable[0]);
  schedule.Definition.InsertCombinedParameterField(new List<TableCellCombinedParameterData> {
   Seg(schedule.Definition.Schedulable[0].ParameterId), Seg(schedule.Definition.Schedulable[1].ParameterId) }, "Existing Tag", 1);
  var doc = new Document { Schedule = schedule };
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  Transaction.Outcome = "none";
  ViewSchedule.Created = null;
  CommandResult result;
  switch ((string)input["handler"]) {
   case "add": result = new RvtMcp.Plugin.Handlers.AddScheduleFieldHandler().Execute(app, request); break;
   case "create": result = new RvtMcp.Plugin.Handlers.CreateScheduleHandler().Execute(app, request); break;
   default: result = new RvtMcp.Plugin.Handlers.UpdateScheduleFieldHandler().Execute(app, request); break;
  }
  var target = (string)input["handler"] == "create" ? ViewSchedule.Created : schedule;
  var fields = new JArray();
  if (target != null)
   foreach (var f in target.Definition.Fields)
    fields.Add(new JObject {
     ["name"] = f.Name,
     ["combined"] = f.IsCombinedParameterField,
     ["segments"] = new JArray(f.Segments.Select(s => new JObject { ["text"] = s.ParamId.IntegerValue + "|" + s.Prefix + "|" + s.Separator + "|" + s.Suffix }))
    });
  return new JObject {
   ["success"] = result.Success,
   ["error"] = result.Error,
   ["data"] = result.Data == null ? null : JToken.FromObject(result.Data),
   ["transaction"] = Transaction.Outcome,
   ["fields"] = fields
  }.ToString();
 }
 private static TableCellCombinedParameterData Seg(ElementId id) { var s = TableCellCombinedParameterData.Create(); s.ParamId = id; return s; }
}
""";
}
