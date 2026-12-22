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
        "src/shared/Infrastructure/ParameterWriter.cs",
        "src/shared/Handlers/Schedules/UpdateScheduleFieldHandler.cs",
        "src/shared/Handlers/Schedules/GetScheduleDefinitionHandler.cs",
        "src/shared/Handlers/Schedules/GetScheduleFormulasHandler.cs",
        "src/shared/Handlers/Schedules/ScheduleCombinedField.cs",
        "src/shared/Handlers/Schedules/ScheduleColumnWidth.cs",
        "src/shared/Handlers/Schedules/ScheduleColumnWidthContract.cs",
        "src/shared/Handlers/Schedules/ScheduleParameterDisplayName.cs",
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

    [Fact]
    public void Add_schedule_field_applies_columnWidth_in_mm_and_allows_null_columnWidth()
    {
        var withWidth = Run("add", "{\"scheduleId\":500,\"field\":{\"type\":\"parameter\",\"parameterName\":\"Comments\"},\"columnWidth\":76.2}");
        Assert.True(withWidth.Value<bool>("success"), withWidth.Value<string>("error"));
        Assert.Equal(76.2, withWidth["data"]!.Value<double>("columnWidth"), 6);

        var withoutWidth = Run("add", "{\"scheduleId\":500,\"field\":{\"type\":\"parameter\",\"parameterName\":\"Comments\"},\"columnWidth\":null}");
        Assert.True(withoutWidth.Value<bool>("success"), withoutWidth.Value<string>("error"));
        Assert.Equal(30.48, withoutWidth["data"]!.Value<double>("columnWidth"), 6);
    }

    [Fact]
    public void Combined_field_rejects_truncation_keys_on_add_and_update()
    {
        var addRes = Run("add", "{\"scheduleId\":500,\"field\":{\"type\":\"combined\",\"name\":\"Tag2\",\"segments\":[{\"parameterName\":\"Mark\",\"truncated\":true},{\"parameterName\":\"Comments\"}]}}");
        Assert.False(addRes.Value<bool>("success"));
        Assert.Contains("truncated/numberOfCharacters are not supported", addRes.Value<string>("error"));

        var updRes = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Existing Tag\"},\"changes\":{\"combinedParameters\":[{\"parameterName\":\"Mark\",\"numberOfCharacters\":3},{\"parameterName\":\"Comments\"}]}}");
        Assert.False(updRes.Value<bool>("success"));
        Assert.Contains("truncated/numberOfCharacters are not supported", updRes.Value<string>("error"));
    }

    [Fact]
    public void Update_schedule_field_applies_columnWidth_and_isTotal_via_CanTotal_and_skips_isPercentage()
    {
        var widthRes = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Type\"},\"changes\":{\"columnWidth\":50.8}}");
        Assert.True(widthRes.Value<bool>("success"), widthRes.Value<string>("error"));
        Assert.Equal(50.8, widthRes["data"]!.Value<double>("columnWidth"), 6);

        var countTotal = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Count\"},\"changes\":{\"isTotal\":true}}");
        Assert.True(countTotal.Value<bool>("success"), countTotal.Value<string>("error"));
        Assert.Equal(new[] { "isTotal" }, countTotal["data"]!["applied"]!.Values<string>());

        var textTotal = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Type\"},\"changes\":{\"isTotal\":true}}");
        Assert.False(textTotal.Value<bool>("success"));
        Assert.Contains("CanTotal() is false", textTotal.Value<string>("error"));

        var pctRes = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Type\"},\"changes\":{\"isPercentage\":true}}");
        Assert.False(pctRes.Value<bool>("success"));
        Assert.Contains("isPercentage is read-only", pctRes.Value<string>("error"));
    }

    [Fact]
    public void Update_schedule_field_fails_when_host_does_not_retain_columnWidth()
    {
        var res = Run("update", "{\"scheduleId\":500,\"fieldRef\":{\"fieldName\":\"Locked Width\"},\"changes\":{\"columnWidth\":50}}");
        Assert.False(res.Value<bool>("success"));
        Assert.Equal("rolled_back", res.Value<string>("transaction"));
        Assert.Contains("did not retain", res.Value<string>("error"));
    }

    [Fact]
    public void Get_schedule_definition_reports_sheet_width_calculated_types_totals_and_display_names()
    {
        var res = Run("def", "{\"scheduleId\":500}");
        Assert.True(res.Value<bool>("success"), res.Value<string>("error"));
        var fields = (JArray)res["data"]!["fields"]!;

        var typeField = fields.First(f => f.Value<string>("name") == "Type");
        Assert.Equal(30.48, typeField.Value<double>("columnWidth"), 6);
        Assert.Equal("Type", typeField.Value<string>("parameterName"));

        var bipField = fields.First(f => f.Value<string>("name") == "Room Area");
        Assert.Equal("Localized ROOM_AREA", bipField.Value<string>("parameterName"));

        var formulaField = fields.First(f => f.Value<string>("name") == "AreaCalc");
        Assert.Equal("formula", formulaField.Value<string>("type"));
        Assert.True(formulaField.Value<bool>("isTotal"));
        Assert.False(formulaField.Value<bool>("isPercentage"));
        Assert.Equal(76.2, formulaField.Value<double>("columnWidth"), 6);

        var pctField = fields.First(f => f.Value<string>("name") == "PctArea");
        Assert.Equal("percentage", pctField.Value<string>("type"));
        Assert.True(pctField.Value<bool>("isPercentage"));

        var combinedField = fields.First(f => f.Value<string>("name") == "Existing Tag");
        Assert.Equal("combined", combinedField.Value<string>("type"));
        var seg0 = (JObject)combinedField["combinedSegments"]![0]!;
        Assert.Equal("Type", seg0.Value<string>("parameterName"));
        Assert.Equal(-1002L, seg0.Value<long>("parameterId"));
        Assert.Null(seg0["truncated"]);
        Assert.Null(seg0["numberOfCharacters"]);
    }

    [Fact]
    public void Get_schedule_formulas_returns_formula_and_percentage_fields_with_operands()
    {
        var res = Run("formulas", "{\"scheduleId\":500}");
        Assert.True(res.Value<bool>("success"), res.Value<string>("error"));
        var data = (JObject)res["data"]!;
        Assert.Equal(2, data.Value<int>("totalFormulaFields"));
        Assert.Equal(1, data.Value<int>("totalCombinedFields"));

        var items = (JArray)data["formulas"]!;
        var calc = items.First(f => f.Value<string>("name") == "AreaCalc");
        Assert.Equal("formula", calc.Value<string>("kind"));
        Assert.False(calc.Value<bool>("formulaTextAvailable"));
        Assert.False(calc.Value<bool>("isPercentage"));

        var pct = items.First(f => f.Value<string>("name") == "PctArea");
        Assert.Equal("percentage", pct.Value<string>("kind"));
        Assert.False(pct.Value<bool>("formulaTextAvailable"));
        Assert.True(pct.Value<bool>("isPercentage"));
        Assert.Equal("Room Area", pct.Value<string>("percentageOfFieldName"));
        Assert.Equal("Type", pct.Value<string>("percentageByFieldName"));

        var comb = items.First(f => f.Value<string>("name") == "Existing Tag");
        var seg0 = (JObject)comb["combinedSegments"]![0]!;
        Assert.Equal("Type", seg0.Value<string>("parameterName"));
        Assert.Null(seg0["truncated"]);
        Assert.Null(seg0["numberOfCharacters"]);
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
 public enum BuiltInParameter { INVALID = -1, VIEW_PHASE = 1, ROOM_AREA = -1006901 }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public enum ScheduleFieldType { Instance, ElementType, Count, Formula, Percentage, CombinedParameter }
 public enum ScheduleFieldDisplayType { Standard, Totals, Min, Max, MinMax }
 public enum ScheduleHeadingOrientation { Horizontal, Vertical }
 public enum ScheduleHorizontalAlignment { Left, Center, Right }
 public enum ScheduleFilterType { Equal, NotEqual, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, Contains, NotContains, BeginsWith, NotBeginsWith, EndsWith, NotEndsWith, HasParameter, HasNoParameter, HasValue, HasNoValue }
 public enum ScheduleSortOrder { Ascending, Descending }
 public class Definition { public string Name; public ForgeTypeId Spec; public ForgeTypeId GetDataType() => Spec; }
 public class Parameter { public Element Element; public Definition Definition; public StorageType StorageType; public bool IsReadOnly; public ElementId AsElementId() => ElementId.InvalidElementId; public bool Set(ElementId id) => true; }
 public static class LabelUtils { public static string GetLabelFor(BuiltInParameter p) => "Localized " + p; }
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
 public class Element { public Document Document; public ElementId Id = new ElementId(500); public string Name = "Sched"; public Parameter get_Parameter(BuiltInParameter p) => null; }
 public class Phase : Element {}
 public class Category { public ElementId Id = new ElementId(-2000011); public string Name = "Walls"; public static Category GetCategory(Document d, ElementId id) => new Category(); }
 public class ScheduleFieldId {
  public int IntegerValue;
  public ScheduleFieldId(int id) { IntegerValue = id; }
  public static ScheduleFieldId InvalidScheduleFieldId = new ScheduleFieldId(-1);
  public override bool Equals(object o) => o is ScheduleFieldId s && s.IntegerValue == IntegerValue; public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ScheduleFieldId a, ScheduleFieldId b) => Equals(a, b);
  public static bool operator !=(ScheduleFieldId a, ScheduleFieldId b) => !Equals(a, b);
 }
 public class ScheduleFilter {
  public ScheduleFieldId FieldId;
  public ScheduleFilterType FilterType;
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t) { FieldId = f; FilterType = t; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, double v) { FieldId = f; FilterType = t; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, int v) { FieldId = f; FilterType = t; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, string v) { FieldId = f; FilterType = t; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, ElementId v) { FieldId = f; FilterType = t; }
  public string GetStringValue() => null;
  public double GetDoubleValue() => throw new InvalidOperationException();
  public int GetIntegerValue() => throw new InvalidOperationException();
  public ElementId GetElementIdValue() => ElementId.InvalidElementId;
 }
 public class ScheduleSortGroupField {
  public ScheduleFieldId FieldId;
  public ScheduleSortOrder SortOrder;
  public bool ShowHeader, ShowFooter, ShowBlankLine;
  public ScheduleSortGroupField(ScheduleFieldId f, ScheduleSortOrder o) { FieldId = f; SortOrder = o; }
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
  public string SampleValue { get; set; } = "";
 }
 public class SchedulableField {
  public string Name; public ElementId ParameterId; public ScheduleFieldType FieldType = ScheduleFieldType.Instance;
  public string GetName(Document d) => Name;
 }
 public class ScheduleField {
  public ScheduleFieldId FieldId; public string Name; public string ColumnHeading = ""; public bool IsHidden;
  public ElementId ParameterId = ElementId.InvalidElementId;
  public ScheduleFieldType FieldType = ScheduleFieldType.Instance;
  public bool IsCalculatedField;
  public ScheduleFieldId PercentageOf = ScheduleFieldId.InvalidScheduleFieldId;
  public ScheduleFieldId PercentageBy = ScheduleFieldId.InvalidScheduleFieldId;
  public bool CanTotalValue;
  public bool IgnoreWidthWrite;
  private double _sheetWidth = 0.1;
  private double _gridWidth = 0.1;
  public double SheetColumnWidth { get => _sheetWidth; set { if (!IgnoreWidthWrite) _sheetWidth = value; } }
  public double GridColumnWidth { get => _gridWidth; set { if (!IgnoreWidthWrite) _gridWidth = value; } }
  public ScheduleHorizontalAlignment HorizontalAlignment; public ScheduleFieldDisplayType DisplayType; public ScheduleHeadingOrientation HeadingOrientation;
  public bool IsCombinedParameterField { get; set; }
  public IList<TableCellCombinedParameterData> Segments = new List<TableCellCombinedParameterData>();
  public string GetName() => Name;
  public bool CanTotal() => CanTotalValue;
  public ForgeTypeId GetSpecTypeId() => new ForgeTypeId("autodesk.spec:spec.string-2.0.0");
  public IList<TableCellCombinedParameterData> GetCombinedParameters() => Segments;
  public void SetCombinedParameters(IList<TableCellCombinedParameterData> data) {
   if (!IsCombinedParameterField) throw new InvalidOperationException("not combined");
   if (data.Count < 2) throw new ArgumentException("\r\nParameter name: data");
   Segments = data.ToList();
  }
 }
 public class ScheduleDefinition {
  public ElementId CategoryId = new ElementId(-2000011);
  public bool IsItemized = true;
  public bool ShowGrandTotal, ShowHeaders, ShowTitle, IsKeySchedule;
  public List<ScheduleField> Fields = new List<ScheduleField>();
  public IList<SchedulableField> Schedulable = new List<SchedulableField> {
   new SchedulableField { Name = "Type", ParameterId = new ElementId(-1002) },
   new SchedulableField { Name = "Mark", ParameterId = new ElementId(-1001203) },
   new SchedulableField { Name = "Comments", ParameterId = new ElementId(-1010106) } };
  private int _nextId = 1;
  public ScheduleField InsertDirect(ScheduleField f) => Insert(f, Fields.Count);
  private ScheduleField Insert(ScheduleField f, int index) { f.FieldId = new ScheduleFieldId(_nextId++); Fields.Insert(index, f); return f; }
  public int GetFieldCount() => Fields.Count;
  public int GetFilterCount() => 0;
  public ScheduleFilter GetFilter(int i) => throw new IndexOutOfRangeException();
  public int GetSortGroupFieldCount() => 0;
  public ScheduleSortGroupField GetSortGroupField(int i) => throw new IndexOutOfRangeException();
  public IList<ScheduleFieldId> GetFieldOrder() => Fields.Select(f => f.FieldId).ToList();
  public void SetFieldOrder(IList<ScheduleFieldId> order) { Fields = order.Select(id => Fields.First(f => f.FieldId.Equals(id))).ToList(); }
  public ScheduleField GetField(ScheduleFieldId id) => Fields.FirstOrDefault(f => f.FieldId.Equals(id));
  public ScheduleField GetField(int index) => Fields[index];
  public IList<SchedulableField> GetSchedulableFields() => Schedulable;
  public ScheduleField AddField(SchedulableField s) => Insert(new ScheduleField { Name = s.Name, ParameterId = s.ParameterId }, Fields.Count);
  public bool IsValidCombinedParameters(IList<TableCellCombinedParameterData> data) => data.Count > 1 && data.All(d => d.ParamId != ElementId.InvalidElementId);
  public ScheduleField InsertCombinedParameterField(IList<TableCellCombinedParameterData> data, string name, int index) {
   if (!IsValidCombinedParameters(data)) throw new ArgumentException("invalid combined parameters");
   return Insert(new ScheduleField { Name = name, ColumnHeading = name, IsCombinedParameterField = true, FieldType = ScheduleFieldType.CombinedParameter, Segments = data.ToList() }, index);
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
  schedule.Definition.InsertDirect(new ScheduleField { Name = "Count", FieldType = ScheduleFieldType.Count, CanTotalValue = true });
  schedule.Definition.InsertDirect(new ScheduleField { Name = "Locked Width", IgnoreWidthWrite = true });
  var areaField = schedule.Definition.InsertDirect(new ScheduleField { Name = "Room Area", ParameterId = new ElementId((int)BuiltInParameter.ROOM_AREA), CanTotalValue = true });
  schedule.Definition.InsertDirect(new ScheduleField { Name = "AreaCalc", IsCalculatedField = true, FieldType = ScheduleFieldType.Formula, DisplayType = ScheduleFieldDisplayType.Totals, CanTotalValue = true, SheetColumnWidth = 0.25, GridColumnWidth = 0.25 });
  schedule.Definition.InsertDirect(new ScheduleField { Name = "PctArea", IsCalculatedField = true, FieldType = ScheduleFieldType.Percentage, PercentageOf = areaField.FieldId, PercentageBy = type.FieldId });
  var doc = new Document { Schedule = schedule };
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  Transaction.Outcome = "none";
  ViewSchedule.Created = null;
  CommandResult result;
  switch ((string)input["handler"]) {
   case "add": result = new RvtMcp.Plugin.Handlers.AddScheduleFieldHandler().Execute(app, request); break;
   case "create": result = new RvtMcp.Plugin.Handlers.CreateScheduleHandler().Execute(app, request); break;
   case "def": result = new RvtMcp.Plugin.Handlers.GetScheduleDefinitionHandler().Execute(app, request); break;
   case "formulas": result = new RvtMcp.Plugin.Handlers.GetScheduleFormulasHandler().Execute(app, request); break;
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
