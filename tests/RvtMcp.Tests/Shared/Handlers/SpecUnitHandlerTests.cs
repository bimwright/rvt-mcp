using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests.Shared.Handlers
{
    /// <summary>
    /// End-to-end HandlerProbe tests compiling the unchanged production handlers for
    /// Titleblock, WorkflowSupport (data roundtrip), Schedule (read + both filter writers),
    /// and CreateViewFilter against minimal Revit API seams to prove PipeSize/DuctSize/SheetLength
    /// unit conversion via ParameterSpecResolver.
    /// </summary>
    public class SpecUnitHandlerTests
    {
        private static readonly Lazy<Func<string, JObject>> TitleblockProbe = new(() => HandlerProbe.Compile(TitleblockSeam, new[]
        {
            "src/shared/Handlers/Sheets/GetTitleblockParametersHandler.cs",
            "src/shared/Handlers/Sheets/SetTitleblockParametersHandler.cs",
            "src/shared/Infrastructure/ParameterWriter.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        private static readonly Lazy<Func<string, JObject>> WorkflowProbe = new(() => HandlerProbe.Compile(WorkflowSeam, new[]
        {
            "src/shared/Handlers/Workflows/WorkflowSupport.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        private static readonly Lazy<Func<string, JObject>> ScheduleProbe = new(() => HandlerProbe.Compile(ScheduleSeam, new[]
        {
            "src/shared/Handlers/Schedules/GetScheduleDefinitionHandler.cs",
            "src/shared/Handlers/Schedules/ApplyScheduleFilterSortHandler.cs",
            "src/shared/Handlers/Schedules/CreateScheduleHandler.cs",
            "src/shared/Infrastructure/ParameterWriter.cs",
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

        private static readonly Lazy<Func<string, JObject>> ViewFilterProbe = new(() => HandlerProbe.Compile(ViewFilterSeam, new[]
        {
            "src/shared/Handlers/Graphics/CreateViewFilterHandler.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        [Fact]
        public void Titleblock_get_and_set_convert_sheet_length_in_millimeters()
        {
            var result = TitleblockProbe.Value("sheet_length");
            Assert.True(result.Value<bool>("getOk"), result.ToString());
            Assert.True(result.Value<bool>("setOk"), result.ToString());
            Assert.Equal(32.0, result.Value<double>("readMm"), precision: 4);
            Assert.Equal(50.0 / 304.8, result.Value<double>("writtenInternalFt"), precision: 6);
        }

        [Fact]
        public void Workflow_roundtrip_reads_and_writes_pipe_size_in_millimeters()
        {
            var result = WorkflowProbe.Value("pipe_size");
            Assert.True(result.Value<bool>("setOk"), result.ToString());
            Assert.Equal(32.0, result.Value<double>("readMm"), precision: 3);
            Assert.Equal(50.0 / 304.8, result.Value<double>("writtenInternalFt"), precision: 6);
        }

        [Fact]
        public void Schedule_read_and_both_filter_writers_agree_on_pipe_size_millimeters()
        {
            var result = ScheduleProbe.Value("pipe_size");

            // GetScheduleDefinitionHandler readback
            Assert.Equal(50.0, result.Value<double>("readMm"), precision: 4);
            Assert.Equal("mm", result.Value<string>("readUnit"));

            // ApplyScheduleFilterSortHandler: integer 50 and float 50.0 both become double filter in feet
            Assert.Equal("double", result["applyInt"]!.Value<string>("ctorKind"));
            Assert.Equal(50.0 / 304.8, result["applyInt"]!.Value<double>("doubleValue"), precision: 6);
            Assert.Equal("double", result["applyFloat"]!.Value<string>("ctorKind"));
            Assert.Equal(50.0 / 304.8, result["applyFloat"]!.Value<double>("doubleValue"), precision: 6);

            // CreateScheduleHandler: integer 50 and float 50.0 both become double filter in feet
            Assert.Equal("double", result["createInt"]!.Value<string>("ctorKind"));
            Assert.Equal(50.0 / 304.8, result["createInt"]!.Value<double>("doubleValue"), precision: 6);
            Assert.Equal("double", result["createFloat"]!.Value<string>("ctorKind"));
            Assert.Equal(50.0 / 304.8, result["createFloat"]!.Value<double>("doubleValue"), precision: 6);

            // Non-double spec keeps integer ScheduleFilter constructor
            Assert.Equal("int", result["applyNonDoubleInt"]!.Value<string>("ctorKind"));
            Assert.Equal(50, result["applyNonDoubleInt"]!.Value<int>("intValue"));
            Assert.Equal("int", result["createNonDoubleInt"]!.Value<string>("ctorKind"));
            Assert.Equal(50, result["createNonDoubleInt"]!.Value<int>("intValue"));
        }

        [Fact]
        public void CreateViewFilter_converts_pipe_size_and_duct_size_to_feet_and_leaves_slope_unconverted()
        {
            var result = ViewFilterProbe.Value("mep_specs");
            Assert.True(result["pipe"]!.Value<bool>("converted"));
            Assert.Equal(50.0 / 304.8, result["pipe"]!.Value<double>("internalValue"), precision: 6);

            Assert.True(result["duct"]!.Value<bool>("converted"));
            Assert.Equal(200.0 / 304.8, result["duct"]!.Value<double>("internalValue"), precision: 6);

            Assert.False(result["slope"]!.Value<bool>("converted"));
            Assert.Equal(2.0, result["slope"]!.Value<double>("internalValue"), precision: 6);
        }

        internal const string CommonRevitUnitTypes = """
 public class ForgeTypeId {
  public string TypeId;
  public ForgeTypeId(string id = "") { TypeId = id; }
  public override bool Equals(object o) => o is ForgeTypeId f && string.Equals(TypeId, f.TypeId, StringComparison.Ordinal);
  public override int GetHashCode() => (TypeId ?? "").GetHashCode();
  public static bool operator ==(ForgeTypeId a, ForgeTypeId b) => Equals(a, b);
  public static bool operator !=(ForgeTypeId a, ForgeTypeId b) => !Equals(a, b);
 }
 public static class SpecTypeId {
  public static ForgeTypeId Length = new ForgeTypeId("autodesk.spec.aec:length-2.0.1");
  public static ForgeTypeId SheetLength = new ForgeTypeId("autodesk.spec.aec:sheetLength-2.0.0");
  public static ForgeTypeId PipeSize = new ForgeTypeId("autodesk.spec.aec.piping:pipeSize-2.0.0");
  public static ForgeTypeId DuctSize = new ForgeTypeId("autodesk.spec.aec.hvac:ductSize-2.0.0");
  public static ForgeTypeId Area = new ForgeTypeId("autodesk.spec.aec:area-2.0.0");
  public static ForgeTypeId Volume = new ForgeTypeId("autodesk.spec.aec:volume-2.0.0");
  public static ForgeTypeId Angle = new ForgeTypeId("autodesk.spec.aec:angle-2.0.0");
  public static ForgeTypeId Number = new ForgeTypeId("autodesk.spec.aec:number-2.0.0");
  public static ForgeTypeId Currency = new ForgeTypeId("autodesk.spec.aec:currency-2.0.0");
  public static ForgeTypeId Slope = new ForgeTypeId("autodesk.spec.aec.piping:slope-2.0.0");
  public static ForgeTypeId IntegerSpec = new ForgeTypeId("autodesk.spec:spec.int64-2.0.0");
 }
 public static class UnitTypeId {
  public static ForgeTypeId Millimeters = new ForgeTypeId("autodesk.unit.unit:millimeters-1.0.1");
  public static ForgeTypeId SquareMeters = new ForgeTypeId("autodesk.unit.unit:squareMeters-1.0.1");
  public static ForgeTypeId CubicMeters = new ForgeTypeId("autodesk.unit.unit:cubicMeters-1.0.1");
  public static ForgeTypeId Degrees = new ForgeTypeId("autodesk.unit.unit:degrees-1.0.1");
 }
 public static class UnitUtils {
  public static IList<ForgeTypeId> GetValidUnits(ForgeTypeId spec) => new List<ForgeTypeId>();
  public static double ConvertFromInternalUnits(double value, ForgeTypeId unit) {
   if (unit == UnitTypeId.Millimeters) return value * 304.8;
   if (unit == UnitTypeId.SquareMeters) return value * 0.09290304;
   if (unit == UnitTypeId.CubicMeters) return value * 0.028316846592;
   if (unit == UnitTypeId.Degrees) return value * (180.0 / Math.PI);
   return value;
  }
  public static double ConvertToInternalUnits(double value, ForgeTypeId unit) {
   if (unit == UnitTypeId.Millimeters) return value / 304.8;
   if (unit == UnitTypeId.SquareMeters) return value / 0.09290304;
   if (unit == UnitTypeId.CubicMeters) return value / 0.028316846592;
   if (unit == UnitTypeId.Degrees) return value * (Math.PI / 180.0);
   return value;
  }
 }
""";

        internal const string TitleblockSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { OST_TitleBlocks = -2000280 }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ElementId a, ElementId b) => Equals(a, b);
  public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b);
 }
""" + CommonRevitUnitTypes + """
 public class Definition { public string Name; public ForgeTypeId Spec; public ForgeTypeId GetDataType() => Spec; }
 public class Parameter {
  public Element Element; public Definition Definition; public StorageType StorageType; public bool IsReadOnly; public bool HasValue = true; public double D;
  public double AsDouble() => D;
  public string AsString() => null;
  public int AsInteger() => 0;
  public ElementId AsElementId() => ElementId.InvalidElementId;
  public bool Set(double v) { D = v; return true; }
  public bool Set(string v) => true;
  public bool Set(int v) => true;
  public bool Set(ElementId v) => true;
 }
 public class ParameterSet : IEnumerable { public List<Parameter> Items = new List<Parameter>(); public IEnumerator GetEnumerator() => Items.GetEnumerator(); }
 public class Element {
  public Document Document; public ElementId Id; public string Name = ""; public ElementId TypeId = ElementId.InvalidElementId;
  public ParameterSet Parameters = new ParameterSet();
  public ElementId GetTypeId() => TypeId;
  public Parameter LookupParameter(string name) => Parameters.Items.FirstOrDefault(p => p.Definition.Name == name);
 }
 public class FamilyInstance : Element {}
 public class FamilySymbol : Element { public Family Family = new Family(); }
 public class Family { public string Name = "Titleblock Family"; }
 public class ViewSheet : Element { public string SheetNumber = "A101"; public bool IsPlaceholder; }
 public class Transaction : IDisposable {
  public Transaction(Document d, string n) {}
  public TransactionStatus Start() => TransactionStatus.Started;
  public TransactionStatus Commit() => TransactionStatus.Committed;
  public TransactionStatus RollBack() => TransactionStatus.RolledBack;
  public bool HasStarted() => true;
  public void Dispose() {}
 }
 public class Document {
  public Element ActiveView;
  public Dictionary<int, Element> Items = new Dictionary<int, Element>();
  public List<FamilyInstance> Titleblocks = new List<FamilyInstance>();
  public Element GetElement(ElementId id) => Items.TryGetValue(id.IntegerValue, out var e) ? e : null;
 }
 public class FilteredElementCollector : IEnumerable<Element> {
  private readonly Document Doc; private readonly ElementId ViewId; private Type Cls; private bool OnlyTitleblocks;
  public FilteredElementCollector(Document d) { Doc = d; }
  public FilteredElementCollector(Document d, ElementId viewId) { Doc = d; ViewId = viewId; }
  public FilteredElementCollector OfClass(Type t) { Cls = t; return this; }
  public FilteredElementCollector OfCategory(BuiltInCategory c) { OnlyTitleblocks = true; return this; }
  public FilteredElementCollector WhereElementIsNotElementType() => this;
  public IEnumerable<T> Cast<T>() => this.OfType<T>();
  public IEnumerator<Element> GetEnumerator() {
   if (OnlyTitleblocks) return Doc.Titleblocks.Cast<Element>().GetEnumerator();
   return Doc.Items.Values.Where(e => Cls == null || Cls.IsInstanceOfType(e)).ToList().GetEnumerator();
  }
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
public static class Probe {
 public static string Run(string scenario) {
  var doc = new Document();
  var sheet = new ViewSheet { Id = new ElementId(10), Name = "Plan", SheetNumber = "A101" };
  var sym = new FamilySymbol { Id = new ElementId(20), Name = "A1" };
  var tb = new FamilyInstance { Id = new ElementId(30), Name = "A1", TypeId = sym.Id };
  var p = new Parameter { Definition = new Definition { Name = "Border Offset", Spec = SpecTypeId.SheetLength }, StorageType = StorageType.Double, D = 32.0 / 304.8 };
  tb.Parameters.Items.Add(p);
  doc.Items[10] = sheet; doc.Items[20] = sym; doc.Items[30] = tb;
  doc.Titleblocks.Add(tb);
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  var getRes = new RvtMcp.Plugin.Handlers.GetTitleblockParametersHandler().Execute(app, "{\"sheet_id\":10,\"target\":\"instance\"}");
  var getJson = JObject.FromObject(getRes.Data);
  var readMm = getJson["instance_parameters"]![0]!.Value<double>("value");
  var setRes = new RvtMcp.Plugin.Handlers.SetTitleblockParametersHandler().Execute(app, "{\"sheet_id\":10,\"target\":\"instance\",\"parameters\":{\"Border Offset\":50}}");
  return new JObject {
   ["getOk"] = getRes.Success,
   ["setOk"] = setRes.Success,
   ["readMm"] = readMm,
   ["writtenInternalFt"] = p.D
  }.ToString();
 }
}
""";

        private const string WorkflowSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { OST_Rooms = -2000160 }
 public enum BuiltInParameter { ROOM_NUMBER = 1, ROOM_NAME = 2, ROOM_DEPARTMENT = 3, ROOM_AREA = 4, ROOM_VOLUME = 5, LEVEL_ELEV = 6 }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ElementId a, ElementId b) => Equals(a, b);
  public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b);
 }
""" + CommonRevitUnitTypes + """
 public class XYZ { public double X, Y, Z; public XYZ(double x, double y, double z) { X = x; Y = y; Z = z; } }
 public class BoundingBoxXYZ { public XYZ Min = new XYZ(0,0,0), Max = new XYZ(1,1,1); }
 public class Definition { public string Name; public ForgeTypeId Spec; public ForgeTypeId GetDataType() => Spec; }
 public class Parameter {
  public Definition Definition; public StorageType StorageType; public bool IsReadOnly; public double D;
  public double AsDouble() => D;
  public string AsString() => null;
  public int AsInteger() => 0;
  public ElementId AsElementId() => ElementId.InvalidElementId;
  public bool Set(double v) { D = v; return true; }
  public bool Set(string v) => true;
  public bool Set(int v) => true;
  public bool Set(ElementId v) => true;
 }
 public class Category { public ElementId Id = new ElementId(1); public string Name = "Pipes"; public static Category GetCategory(Document d, BuiltInCategory c) => new Category(); }
 public class Categories : IEnumerable { public IEnumerator GetEnumerator() => new List<Category>().GetEnumerator(); }
 public class Settings { public Categories Categories = new Categories(); }
 public enum ViewType { FloorPlan, ThreeD }
 public class Element {
  public ElementId Id = new ElementId(1); public string UniqueId = "uid-1"; public string Name = "Pipe"; public Category Category = new Category();
  public ElementId LevelId = ElementId.InvalidElementId;
  public List<Parameter> Params = new List<Parameter>();
  public ElementId GetTypeId() => ElementId.InvalidElementId;
  public Parameter LookupParameter(string name) => Params.FirstOrDefault(p => p.Definition.Name == name);
  public Parameter get_Parameter(BuiltInParameter bip) => null;
  public BoundingBoxXYZ get_BoundingBox(View v) => new BoundingBoxXYZ();
 }
 public class View : Element { public ViewType ViewType = ViewType.FloorPlan; }
 public class Level : Element { public double Elevation; }
 public class ViewSheet : View { public string SheetNumber = "A101"; }
 public class Document {
  public Settings Settings = new Settings();
  public Element GetElement(ElementId id) => null;
 }
 public class FilteredElementCollector : IEnumerable<Element> {
  public FilteredElementCollector(Document d) {}
  public FilteredElementCollector(Document d, ElementId viewId) {}
  public FilteredElementCollector OfClass(Type t) => this;
  public FilteredElementCollector OfCategory(BuiltInCategory c) => this;
  public FilteredElementCollector OfCategoryId(ElementId id) => this;
  public FilteredElementCollector WhereElementIsNotElementType() => this;
  public IEnumerator<Element> GetEnumerator() => new List<Element>().GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
 }
}
namespace Autodesk.Revit.DB.Architecture {
 public class Room : Autodesk.Revit.DB.Element { public string Number = "101"; public double Area, Volume; }
}
public static class Probe {
 public static string Run(string scenario) {
  var doc = new Document();
  var pipe = new Element();
  var dia = new Parameter { Definition = new Definition { Name = "Diameter", Spec = SpecTypeId.PipeSize }, StorageType = StorageType.Double, D = 32.0 / 304.8 };
  pipe.Params.Add(dia);
  var readObj = RvtMcp.Plugin.Handlers.WorkflowSupport.ReadParameterValue(doc, pipe, "Diameter");
  var setOk = RvtMcp.Plugin.Handlers.WorkflowSupport.TrySetParameterFromString(dia, "50", out var err);
  return new JObject {
   ["readMm"] = Convert.ToDouble(readObj),
   ["setOk"] = setOk,
   ["error"] = err,
   ["writtenInternalFt"] = dia.D
  }.ToString();
 }
}
""";

        internal const string ScheduleSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID = -1, OST_Pipes = -2008044 }
 public enum BuiltInParameter { INVALID = -1, VIEW_PHASE = 1 }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public enum ScheduleFieldType { Instance, ElementType, Count, Formula, Percentage, CombinedParameter, ViewBased, Material, Room, FromRoom, ToRoom, ProjectInfo }
 public enum ScheduleFieldDisplayType { Standard, Totals, Min, Max, MinMax }
 public enum ScheduleHeadingOrientation { Horizontal, Vertical }
 public enum ScheduleHorizontalAlignment { Left, Center, Right }
 public enum ScheduleFilterType { Equal, NotEqual, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, Contains, NotContains, BeginsWith, NotBeginsWith, EndsWith, NotEndsWith, HasParameter, HasNoParameter, HasValue, HasNoValue }
 public enum ScheduleSortOrder { Ascending, Descending }
 public class Definition { public string Name; public ForgeTypeId Spec; public ForgeTypeId GetDataType() => Spec; }
 public class Parameter { public Element Element; public Definition Definition; public StorageType StorageType; public bool IsReadOnly; public ElementId AsElementId() => ElementId.InvalidElementId; public bool Set(ElementId id) => true; }
 public static class LabelUtils { public static string GetLabelFor(BuiltInParameter p) => p.ToString(); }
 public class Phase : Element {}
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ElementId a, ElementId b) => Equals(a, b);
  public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b);
 }
""" + CommonRevitUnitTypes + """
 public class ScheduleFieldId { public int IntegerValue; public ScheduleFieldId(int id) { IntegerValue = id; }
  public override bool Equals(object o) => o is ScheduleFieldId s && s.IntegerValue == IntegerValue; public override int GetHashCode() => IntegerValue; }
 public class ScheduleFilter {
  public ScheduleFieldId FieldId; public ScheduleFilterType FilterType;
  public string CtorKind; public double DoubleVal; public int IntVal; public string StringVal; public ElementId ElementIdVal;
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t) { FieldId = f; FilterType = t; CtorKind = "none"; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, double v) { FieldId = f; FilterType = t; CtorKind = "double"; DoubleVal = v; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, int v) { FieldId = f; FilterType = t; CtorKind = "int"; IntVal = v; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, string v) { FieldId = f; FilterType = t; CtorKind = "string"; StringVal = v; }
  public ScheduleFilter(ScheduleFieldId f, ScheduleFilterType t, ElementId v) { FieldId = f; FilterType = t; CtorKind = "elementId"; ElementIdVal = v; }
  public bool IsDoubleValue => CtorKind == "double";
  public bool IsIntegerValue => CtorKind == "int";
  public bool IsStringValue => CtorKind == "string";
  public bool IsElementIdValue => CtorKind == "elementId";
  public double GetDoubleValue() => DoubleVal;
  public int GetIntegerValue() => IntVal;
  public string GetStringValue() => StringVal;
  public ElementId GetElementIdValue() => ElementIdVal;
 }
 public class ScheduleSortGroupField {
  public ScheduleFieldId FieldId; public ScheduleSortOrder SortOrder; public bool ShowHeader, ShowFooter, ShowBlankLine;
  public ScheduleSortGroupField(ScheduleFieldId f, ScheduleSortOrder o) { FieldId = f; SortOrder = o; }
 }
 public class TableCellCombinedParameterData { public ElementId ParamId { get; set; } public string Prefix { get; set; } public string Separator { get; set; } public string Suffix { get; set; } public string SampleValue { get; set; } public static TableCellCombinedParameterData Create() => new TableCellCombinedParameterData(); }
 public class SchedulableField {
  public ElementId ParameterId = ElementId.InvalidElementId; public ScheduleFieldType FieldType = ScheduleFieldType.Instance;
  public string GetName(Document d) => "Field";
 }
 public class ScheduleField {
  public ScheduleFieldId FieldId = new ScheduleFieldId(1); public string ColumnHeading = ""; public bool IsHidden;
  public ScheduleFieldType FieldType = ScheduleFieldType.Instance; public ElementId ParameterId = ElementId.InvalidElementId;
  public ScheduleHorizontalAlignment HorizontalAlignment = ScheduleHorizontalAlignment.Left;
  public ScheduleFieldDisplayType DisplayType = ScheduleFieldDisplayType.Standard;
  public ScheduleHeadingOrientation HeadingOrientation = ScheduleHeadingOrientation.Horizontal;
  public bool IsCalculatedField, IsCombinedParameterField; public double SheetColumnWidth, GridColumnWidth;
  public string GetName() => "Diameter";
  public ForgeTypeId GetSpecTypeId() => SpecTypeId.PipeSize;
  public IList<TableCellCombinedParameterData> GetCombinedParameters() => new List<TableCellCombinedParameterData>();
  public void SetCombinedParameters(IList<TableCellCombinedParameterData> data) {}
 }
 public class ScheduleDefinition {
  public ElementId CategoryId = new ElementId(-2008044); public bool IsItemized = true, ShowHeaders = true, ShowTitle = true, ShowGrandTotal, ShowGrandTotalCount, IsKeySchedule;
  public string GrandTotalTitle = "";
  public int GetFieldCount() => 0;
  public IList<ScheduleFieldId> GetFieldOrder() => new List<ScheduleFieldId>();
  public ScheduleField GetField(ScheduleFieldId id) => new ScheduleField();
  public ScheduleField GetField(int idx) => new ScheduleField();
  public IList<SchedulableField> GetSchedulableFields() => new List<SchedulableField>();
  public ScheduleField AddField(SchedulableField f) => new ScheduleField();
  public ScheduleField AddField(ScheduleFieldType t) => new ScheduleField();
  public bool IsValidCombinedParameters(IList<TableCellCombinedParameterData> d) => true;
  public ScheduleField InsertCombinedParameterField(IList<TableCellCombinedParameterData> d, string name, int index) => new ScheduleField();
  public int GetFilterCount() => 0;
  public ScheduleFilter GetFilter(int idx) => null;
  public void RemoveFilter(int idx) {}
  public IList<ScheduleFilter> GetFilters() => new List<ScheduleFilter>();
  public void ClearFilters() {}
  public void AddFilter(ScheduleFilter f) {}
  public int GetSortGroupFieldCount() => 0;
  public ScheduleSortGroupField GetSortGroupField(int idx) => null;
  public void RemoveSortGroupField(int idx) {}
  public IList<ScheduleSortGroupField> GetSortGroupFields() => new List<ScheduleSortGroupField>();
  public void ClearSortGroupFields() {}
  public void AddSortGroupField(ScheduleSortGroupField f) {}
  public bool CanFilterByGlobalParameters(ScheduleFieldId id) => false;
 }
 public class Category { public ElementId Id = new ElementId(-2008044); public string Name = "Pipes"; public bool AllowsBoundParameters = true; public static Category GetCategory(Document d, BuiltInCategory c) => new Category(); public static Category GetCategory(Document d, ElementId id) => new Category(); }
 public class Categories : IEnumerable { public IEnumerator GetEnumerator() => new List<Category>().GetEnumerator(); }
 public class Settings { public Categories Categories = new Categories(); }
 public class Element { public Document Document; public ElementId Id = new ElementId(1); public string Name = "Sched"; public Category Category = new Category(); public Parameter get_Parameter(BuiltInParameter p) => null; }
 public class ViewSchedule : Element {
  public ScheduleDefinition Definition = new ScheduleDefinition();
  public bool IsTitleblockRevisionSchedule, IsInternalKeynoteSchedule;
  public static ViewSchedule CreateSchedule(Document d, ElementId catId) => new ViewSchedule();
  public static ViewSchedule CreateMaterialTakeoff(Document d, ElementId catId) => new ViewSchedule();
  public static ViewSchedule CreateKeySchedule(Document d, ElementId catId) => new ViewSchedule();
 }
 public class Transaction : IDisposable {
  public Transaction(Document d, string n) {}
  public TransactionStatus Start() => TransactionStatus.Started;
  public TransactionStatus Commit() => TransactionStatus.Committed;
  public TransactionStatus RollBack() => TransactionStatus.RolledBack;
  public bool HasStarted() => true;
  public void Dispose() {}
 }
 public class Document {
  public Element ActiveView;
  public Settings Settings = new Settings();
  public Element GetElement(ElementId id) => null;
 }
 public class FilteredElementCollector : IEnumerable<Element> {
  public FilteredElementCollector(Document d) {}
  public FilteredElementCollector OfClass(Type t) => this;
  public FilteredElementCollector WhereElementIsNotElementType() => this;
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
  public static bool TryResolveCategory(Document d, string name, out Category cat, out string err) { cat = new Category(); err = null; return true; }
 }
}
public static class Probe {
 public static string Run(string scenario) {
  var flags = BindingFlags.NonPublic | BindingFlags.Static;
  var getDefType = typeof(RvtMcp.Plugin.Handlers.GetScheduleDefinitionHandler);
  var readMm = (double)getDefType.GetMethod("ConvertFromInternalUnits", flags)!.Invoke(null, new object[] { 50.0 / 304.8, SpecTypeId.PipeSize })!;
  var readUnit = (string)getDefType.GetMethod("UnitLabel", flags)!.Invoke(null, new object[] { SpecTypeId.PipeSize })!;

  var doc = new Document();
  var sched = new ViewSchedule();
  var fid = new ScheduleFieldId(1);
  var applyBuild = typeof(RvtMcp.Plugin.Handlers.ApplyScheduleFilterSortHandler).GetMethod("BuildFilter", flags)!;
  var createBuild = typeof(RvtMcp.Plugin.Handlers.CreateScheduleHandler).GetMethod("BuildScheduleFilter", flags)!;

  JObject Describe(ScheduleFilter f) => new JObject { ["ctorKind"] = f.CtorKind, ["doubleValue"] = f.DoubleVal, ["intValue"] = f.IntVal };

  var applyInt = (ScheduleFilter)applyBuild.Invoke(null, new object[] { doc, sched, fid, ScheduleFilterType.GreaterThan, new JValue(50L), SpecTypeId.PipeSize })!;
  var applyFloat = (ScheduleFilter)applyBuild.Invoke(null, new object[] { doc, sched, fid, ScheduleFilterType.GreaterThan, new JValue(50.0), SpecTypeId.PipeSize })!;
  var applyNonDoubleInt = (ScheduleFilter)applyBuild.Invoke(null, new object[] { doc, sched, fid, ScheduleFilterType.Equal, new JValue(50L), SpecTypeId.IntegerSpec })!;

  var createInt = (ScheduleFilter)createBuild.Invoke(null, new object[] { doc, sched, fid, ScheduleFilterType.GreaterThan, new JValue(50L), SpecTypeId.PipeSize })!;
  var createFloat = (ScheduleFilter)createBuild.Invoke(null, new object[] { doc, sched, fid, ScheduleFilterType.GreaterThan, new JValue(50.0), SpecTypeId.PipeSize })!;
  var createNonDoubleInt = (ScheduleFilter)createBuild.Invoke(null, new object[] { doc, sched, fid, ScheduleFilterType.Equal, new JValue(50L), SpecTypeId.IntegerSpec })!;

  return new JObject {
   ["readMm"] = readMm,
   ["readUnit"] = readUnit,
   ["applyInt"] = Describe(applyInt),
   ["applyFloat"] = Describe(applyFloat),
   ["applyNonDoubleInt"] = Describe(applyNonDoubleInt),
   ["createInt"] = Describe(createInt),
   ["createFloat"] = Describe(createFloat),
   ["createNonDoubleInt"] = Describe(createNonDoubleInt)
  }.ToString();
 }
}
""";

        internal const string ViewFilterSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID = -1, OST_Pipes = -2008044 }
 public enum BuiltInParameter { INVALID = -1 }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ElementId a, ElementId b) => Equals(a, b);
  public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b);
 }
""" + CommonRevitUnitTypes + """
 public class Definition { public string Name; public ForgeTypeId Spec; public ForgeTypeId GetDataType() => Spec; }
 public class InternalDefinition : Definition { public ElementId Id = new ElementId(1); public BuiltInParameter BuiltInParameter = BuiltInParameter.INVALID; }
 public static class LabelUtils { public static string GetLabelFor(BuiltInParameter p) => p.ToString(); }
 public class BindingMap : IEnumerable { public DefinitionBindingMapIterator ForwardIterator() => new DefinitionBindingMapIterator(); public IEnumerator GetEnumerator() => new List<object>().GetEnumerator(); }
 public class DefinitionBindingMapIterator { public Definition Key; public void Reset() {} public bool MoveNext() => false; }
 public class Parameter {
  public ElementId Id = new ElementId(1); public Definition Definition; public StorageType StorageType;
  public double AsDouble() => 0;
 }
 public class ParameterSet : IEnumerable { public List<Parameter> Items = new List<Parameter>(); public IEnumerator GetEnumerator() => Items.GetEnumerator(); }
 public class Category { public ElementId Id = new ElementId(-2008044); public string Name = "Pipes"; public bool AllowsBoundParameters = true; public static Category GetCategory(Document d, ElementId id) => new Category(); public static Category GetCategory(Document d, BuiltInCategory c) => new Category(); }
 public class Categories : IEnumerable { public IEnumerator GetEnumerator() => new List<Category>().GetEnumerator(); }
 public class Settings { public Categories Categories = new Categories(); }
 public class Element { public ElementId Id = new ElementId(1); public string Name = ""; public Category Category = new Category(); public ParameterSet Parameters = new ParameterSet();
  public Parameter LookupParameter(string name) => null; public ElementId GetTypeId() => ElementId.InvalidElementId; }
 public class ParameterElement : Element { public Definition GetDefinition() => null; }
 public class FilterRule {}
 public class ElementFilter {}
 public class ElementParameterFilter : ElementFilter { public ElementParameterFilter(FilterRule r) {} public ElementParameterFilter(IList<FilterRule> r) {} }
 public class LogicalAndFilter : ElementFilter { public LogicalAndFilter(IList<ElementFilter> f) {} }
 public class LogicalOrFilter : ElementFilter { public LogicalOrFilter(IList<ElementFilter> f) {} }
 public class ParameterFilterElement : Element {
  public static ParameterFilterElement Create(Document d, string n, ICollection<ElementId> c) => new ParameterFilterElement();
  public static ParameterFilterElement Create(Document d, string n, ICollection<ElementId> c, ElementFilter f) => new ParameterFilterElement();
  public void SetElementFilter(ElementFilter f) {}
  public ICollection<ElementId> GetCategories() => new List<ElementId>();
 }
 public static class ParameterFilterUtilities {
  public static ICollection<ElementId> GetFilterableParametersInCommon(Document d, ICollection<ElementId> c) => new List<ElementId>();
  public static ICollection<ElementId> GetAllFilterableCategories() => new List<ElementId>();
 }
 public static class ParameterFilterRuleFactory {}
 public class Transaction : IDisposable {
  public Transaction(Document d, string n) {}
  public TransactionStatus Start() => TransactionStatus.Started;
  public TransactionStatus Commit() => TransactionStatus.Committed;
  public TransactionStatus RollBack() => TransactionStatus.RolledBack;
  public bool HasStarted() => true;
  public void Dispose() {}
 }
 public class Document { public Settings Settings = new Settings(); public BindingMap ParameterBindings = new BindingMap(); public Element GetElement(ElementId id) => null; }
 public class FilteredElementCollector : IEnumerable<Element> {
  public FilteredElementCollector(Document d) {}
  public FilteredElementCollector OfClass(Type t) => this;
  public FilteredElementCollector OfCategoryId(ElementId id) => this;
  public FilteredElementCollector WhereElementIsNotElementType() => this;
  public FilteredElementCollector WhereElementIsElementType() => this;
  public Element FirstElement() => null;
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
public static class Probe {
 public static string Run(string scenario) {
  var method = typeof(RvtMcp.Plugin.Handlers.CreateViewFilterHandler).GetMethod("TryConvertToInternalUnits", BindingFlags.NonPublic | BindingFlags.Static)!;
  JObject Call(ForgeTypeId spec, double v) {
   var args = new object[] { spec, v, 0.0 };
   var ok = (bool)method.Invoke(null, args)!;
   return new JObject { ["converted"] = ok, ["internalValue"] = (double)args[2] };
  }
  return new JObject {
   ["pipe"] = Call(SpecTypeId.PipeSize, 50.0),
   ["duct"] = Call(SpecTypeId.DuctSize, 200.0),
   ["slope"] = Call(SpecTypeId.Slope, 2.0)
  }.ToString();
 }
}
""";
    }
}
