using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Numbers a handler writes into text for the agent, or into the model from a JSON number, keep the dot
/// whatever the Windows regional format is.
/// </summary>
public class HandlerNumberTextTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Documents/GetModelOverviewHandler.cs",
        "src/shared/Handlers/Graphics/ColorElementsHandler.cs",
        "src/shared/Handlers/Materials/SetMaterialIdentityHandler.cs",
        "src/shared/Handlers/Mep/CreatePipeHandler.cs",
        "src/shared/Handlers/Mep/GetSystemInventoryHandler.cs",
        "src/shared/Handlers/Rooms/CreateAreaHandler.cs",
        "src/shared/Handlers/Schedules/FindScheduleElementsHandler.cs",
        "src/shared/Handlers/Sheets/AlignViewportsHandler.cs",
        "src/shared/Handlers/Sheets/DuplicateSheetHandler.cs",
        "src/shared/Handlers/Sheets/ViewportLayoutMath.cs",
        "src/shared/Handlers/Sheets/ViewportSheetSupport.cs",
        "src/shared/Handlers/Workflows/SheetSetInput.cs",
        "src/shared/Handlers/Workflows/WorkflowDataRoundtripHandler.cs",
        "src/shared/Handlers/Workflows/WorkflowSheetSetHandler.cs",
        "src/shared/Handlers/Workflows/WorkflowSupport.cs",
        "src/shared/Infrastructure/CategoryLookup.cs",
        "src/shared/Infrastructure/ParameterSpecResolver.cs",
        "src/shared/Infrastructure/ParameterUnitConverter.cs",
        "src/shared/Infrastructure/ParameterWriter.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    private static JObject Run(string culture, string handler, object request)
    {
        var run = Probe.Value;
        var text = new JObject { ["handler"] = handler, ["request"] = JObject.FromObject(request) }.ToString();
        return Cultures.Run(culture, () => run(text));
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Model_overview_counts_have_no_thousands_separator(string culture)
    {
        // The seam holds 1234 walls and nothing else with a category.
        var markdown = Run(culture, "GetModelOverviewHandler", new { })["data"]!.Value<string>("markdown");
        Assert.Contains("- Walls: 1234", markdown);
        Assert.Matches(@"Total: \d{4} elements in ", markdown);
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Color_elements_labels_number_groups_with_a_dot(string culture)
    {
        var result = Run(culture, "ColorElementsHandler", new { category = "Walls", parameterName = "Factor" });
        Assert.Equal("2.50", result["data"]!["groups"]![0]!.Value<string>("value"));
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Schedule_and_system_element_parameters_keep_the_dot(string culture)
    {
        var schedule = Run(culture, "FindScheduleElementsHandler", new { scheduleId = 500, includeParameters = true });
        Assert.Equal("2.5", schedule["data"]!["elements"]![0]!["parameters"]!.Value<string>("Factor"));
        var system = Run(culture, "GetSystemInventoryHandler", new { system_id = 600, include_parameters = true });
        Assert.Equal("2.5", system["data"]!["elements"]![0]!["parameters"]!.Value<string>("Factor"));
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Error_and_note_text_keeps_the_dot(string culture)
    {
        var pipe = Run(culture, "CreatePipeHandler", new { start_x = 0, start_y = 0, start_z = 0, end_x = 1000, end_y = 0, end_z = 0, diameter = 100 });
        Assert.Contains("start connector diameter (62.5 mm)", pipe.Value<string>("error"));
        var area = Run(culture, "CreateAreaHandler", new { x = 10.5, y = 2.5, area_plan_view_id = 700 });
        Assert.Contains("at coordinate (10.5, 2.5)", area.Value<string>("error"));
        var sheet = Run(culture, "DuplicateSheetHandler", new { source_sheet_id = 800, new_sheet_number = "A2" });
        Assert.Contains("at center (1.5, 0.5)", sheet.Value<string>("error"));
        var align = Run(culture, "AlignViewportsHandler", new { sheet_id = 800, mode = "left", reference_viewport_id = 801, dry_run = false });
        Assert.Contains("largest position error 152.4 mm", align.Value<string>("error"));
        var held = Run(culture, "AlignViewportsHandler", new { sheet_id = 900, mode = "left", reference_viewport_id = 901, dry_run = false });
        Assert.Contains("max_position_error_mm = 0.005 ", held["data"]!.Value<string>("note"));
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Sheet_set_writes_json_numbers_and_number_text_the_same(string culture)
    {
        foreach (var value in new JToken[] { 2.5, "2.5" })
        {
            var result = Run(culture, "WorkflowSheetSetHandler", new
            {
                dry_run = false,
                sheets = new[] { new { sheet_number = "S1", sheet_name = "One", parameters = new { Factor = value, Note = value } } }
            });
            var updates = result["data"]!["sheets"]![0]!["parameter_updates"]!;
            Assert.All(updates, u => Assert.Equal("succeeded", u.Value<string>("status")));
            Assert.All(updates, u => Assert.Equal("2.5", u.Value<string>("value")));
            Assert.Equal(2.5, result["written"]!.Value<double>("Factor"));
            Assert.Equal("2.5", result["written"]!.Value<string>("Note"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sheet_set_reports_stored_values_only_for_sheets_it_kept(bool continueOnError)
    {
        var data = Run("en-US", "WorkflowSheetSetHandler", new
        {
            dry_run = false,
            continue_on_error = continueOnError,
            sheets = new object[]
            {
                new { sheet_number = "S1", sheet_name = "One", parameters = new { Factor = 2.5 } },
                new { sheet_number = "S2", sheet_name = "Two", view_ids = new[] { 811 } },
            }
        })["data"]!;
        Assert.Contains("refused", data["sheets"]![1]!.Value<string>("error"));
        var stored = data.SelectTokens("$..stored").ToList();
        if (continueOnError)
            Assert.All(stored, value => Assert.Equal(2.5, value.Value<double>("value")));
        Assert.Equal(continueOnError, stored.Count > 0);
    }

    [Theory]
    [InlineData("Factor", true)]
    [InlineData("Locked", false)]
    public void Data_roundtrip_reports_stored_values_only_after_the_commit(string secondParameter, bool committed)
    {
        var path = Path.Combine(Path.GetTempPath(), "rvtmcp-roundtrip-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, new JArray(
                new JObject { ["element_id"] = 10000, ["Factor"] = 7 },
                new JObject { ["element_id"] = 10001, [secondParameter] = 8 }).ToString());
            var data = Run("en-US", "WorkflowDataRoundtripHandler",
                new { category = "Walls", export_path = path, import_path = path, mode = "import_only", dry_run = false })["data"]!;
            Assert.Equal(committed ? "succeeded" : "failed", data.Value<string>("status"));
            var changes = data["changed_elements"]!;
            Assert.Equal(2, changes.Count());
            if (committed)
                Assert.Equal(new[] { 7.0, 8.0 }, changes.Select(c => c["stored"]!.Value<double>("value")));
            else
                Assert.All(changes, c => Assert.Null(c["stored"]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Material_cost_reads_a_dot_and_accepts_a_json_number(string culture)
    {
        foreach (var cost in new JToken[] { "2.5", 2.5 })
        {
            var result = Run(culture, "SetMaterialIdentityHandler", new { material_id = 400, cost });
            Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
            Assert.Equal(2.5, result["written"]!.Value<double>("Cost"));
            Assert.Null(result["written"]!["Cost display"]);
        }
    }

    [Theory]
    [InlineData("2,5")]
    [InlineData("1,234.50")]
    public void Material_cost_with_a_comma_is_refused_and_never_reaches_revit(string cost)
    {
        foreach (var culture in new[] { "en-US", "vi-VN" })
        {
            var result = Run(culture, "SetMaterialIdentityHandler", new { material_id = 400, cost, mark = "M1" });
            Assert.False(result.Value<bool>("success"));
            Assert.Contains($"Cost '{cost}' is not a valid number", result.Value<string>("error"));
            Assert.Null(result["written"]!["Cost"]);
            Assert.Null(result["written"]!["Cost display"]);
        }
    }

    [Fact]
    public void Material_cost_with_a_currency_still_goes_through_the_project_units()
    {
        var result = Run("en-US", "SetMaterialIdentityHandler", new { material_id = 400, cost = "$2.50" });
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("$2.50", result["written"]!.Value<string>("Cost display"));
    }

    // One small Revit double for all these handlers. Probe.Written records what a handler set on a parameter.
    private static readonly string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID = -1, OST_Walls = -2000011, OST_PipingSystem = -2008043, OST_DuctSystem = -2008015, OST_TitleBlocks = -2000280, OST_Rooms = -2000160 }
 public enum BuiltInParameter { INVALID = -1, ALL_MODEL_MANUFACTURER = 1, ALL_MODEL_MODEL, ALL_MODEL_COST, KEYNOTE_PARAM, ALL_MODEL_MARK, ROOM_NAME, ROOM_NUMBER, ROOM_DEPARTMENT, ROOM_AREA, ROOM_VOLUME, LEVEL_ELEV, SHEET_NUMBER, SHEET_NAME, RBS_PIPE_DIAMETER_PARAM, RBS_PIPING_SYSTEM_TYPE_PARAM, CURVE_ELEM_LENGTH }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public enum ViewType { FloorPlan, AreaPlan, ThreeD, DrawingSheet }
 public enum ViewportRotation { None, Clockwise }
 public enum ViewDuplicateOption { Duplicate, WithDetailing, AsDependent }
 public enum ConnectorType { End }
 public enum Domain { DomainPiping }
 public class ElementId { public int IntegerValue; public ElementId(int id) { IntegerValue = id; } public static ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue; public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ElementId a, ElementId b) => Equals(a, b); public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b); }
""" + Shared.Handlers.SpecUnitHandlerTests.CommonRevitUnitTypes.Replace("public static class SpecTypeId {", "public static class SpecTypeId { public static ForgeTypeId BarDiameter = new ForgeTypeId(\"b:barDiameter\"), WireDiameter = new ForgeTypeId(\"b:wireDiameter\"), SectionDimension = new ForgeTypeId(\"b:sectionDimension\");") + """
 public class XYZ { public double X, Y, Z; public XYZ(double x, double y, double z) { X = x; Y = y; Z = z; } public double DistanceTo(XYZ o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y) + (Z - o.Z) * (Z - o.Z)); }
 public class UV { public double U, V; public UV(double u, double v) { U = u; V = v; } }
 public class BoundingBoxXYZ { public XYZ Min, Max; }
 public class BoundingBoxUV { public UV Min, Max; }
 public class Color { public byte Red, Green, Blue; public Color(byte r, byte g, byte b) { Red = r; Green = g; Blue = b; } }
 public class OverrideGraphicSettings { public void SetProjectionLineColor(Color c) {} public void SetSurfaceForegroundPatternColor(Color c) {} }
 public class Definition { public string Name; public ForgeTypeId Spec = SpecTypeId.Number; public ForgeTypeId GetDataType() => Spec; }
 public class InternalDefinition : Definition { public BuiltInParameter BuiltInParameter; }
 public class Parameter { public Element Element; public Definition Definition; public StorageType StorageType; public bool IsReadOnly, HasValue = true; public double D; public string S;
  public double AsDouble() => D; public string AsString() => S; public int AsInteger() => 0; public ElementId AsElementId() => ElementId.InvalidElementId;
  public bool Set(double v) { if (Definition.Name == "Locked") return false; global::Probe.Written[Definition.Name] = v; D = v; return true; } public bool Set(string v) { global::Probe.Written[Definition.Name] = v; S = v; return true; }
  public bool Set(int v) => true; public bool Set(ElementId v) => true;
  public bool SetValueString(string v) { global::Probe.Written[Definition.Name + " display"] = v; D = double.Parse(v.TrimStart('$'), System.Globalization.CultureInfo.InvariantCulture); return true; } }
 public class ParameterSet : IEnumerable { public List<Parameter> Items = new List<Parameter>(); public IEnumerator GetEnumerator() => Items.GetEnumerator(); }
 public class ElementSet : List<Element> {}
 public class Category { public string Name; public BuiltInCategory Bic; public ElementId Id => new ElementId((int)Bic); public static Category GetCategory(Document d, BuiltInCategory b) => d.Settings.Categories.FirstOrDefault(c => c.Bic == b); }
 public class Settings { public List<Category> Categories = new List<Category>(); }
 public class Location {} public class LocationPoint : Location { public XYZ Point; } public class Curve { public double Length; } public class LocationCurve : Location { public Curve Curve; }
 public class Element { public Document Document; public ElementId Id = new ElementId(1); public string UniqueId = "u", Name = "", Number = ""; public Category Category; public ElementId LevelId, TypeId = ElementId.InvalidElementId, OwnerViewId = ElementId.InvalidElementId; public Location Location;
  public ParameterSet Parameters = new ParameterSet(); public ElementId GetTypeId() => TypeId;
  public Parameter LookupParameter(string n) => Parameters.Items.FirstOrDefault(p => p.Definition.Name == n);
  public Parameter get_Parameter(BuiltInParameter b) => b == BuiltInParameter.ALL_MODEL_COST ? LookupParameter("Cost") : b == BuiltInParameter.ALL_MODEL_MARK ? LookupParameter("Mark") : null;
  public Parameter get_Parameter(Definition d) => LookupParameter(d.Name); public BoundingBoxXYZ get_BoundingBox(View v) => null; }
 public class ElementType : Element {} public class Level : Element { public double Elevation; } public class Material : Element { public string MaterialClass, MaterialCategory; }
 public class Family : Element {} public class FamilySymbol : ElementType { public bool IsActive = true; public void Activate() {} }
 public class MEPModel { public ConnectorManager ConnectorManager; } public class FamilyInstance : Element { public MEPModel MEPModel; }
 public class ConnectorManager { public List<Connector> Connectors = new List<Connector>(); } public class MEPCurve : Element { public ConnectorManager ConnectorManager = new ConnectorManager(); }
 public class Connector { public Element Owner; public int Id; public ConnectorType ConnectorType; public Domain Domain; public bool IsConnected; public XYZ Origin; public double Radius; }
 public class MEPSystem : Element { public ElementSet Elements = new ElementSet(); }
 public class AreaScheme : Element {} public class AreaBase : Element { public double Area = 1; } public class Area : AreaBase {}
 public class View : Element { public ViewType ViewType; public bool IsTemplate, CropBoxActive, CropBoxVisible; public int Scale = 100; public BoundingBoxUV Outline; public BoundingBoxXYZ CropBox; public Level GenLevel;
  public void SetElementOverrides(ElementId id, OverrideGraphicSettings o) {} public ElementId Duplicate(ViewDuplicateOption o) => Id; }
 public class View3D : View { public bool IsPerspective; }
 public class ViewPlan : View { public AreaScheme AreaScheme; public static ViewPlan CreateAreaPlan(Document d, ElementId s, ElementId l) => new ViewPlan(); }
 public class ViewSchedule : View {}
 public class ViewSheet : View { public string SheetNumber = ""; public bool IsPlaceholder; public List<ElementId> Viewports = new List<ElementId>(); public ICollection<ElementId> GetAllViewports() => Viewports;
  public ICollection<ElementId> GetAdditionalRevisionIds() => new List<ElementId>(); public void SetAdditionalRevisionIds(ICollection<ElementId> ids) {}
  public static ViewSheet Create(Document d, ElementId t) { var s = new ViewSheet { Id = new ElementId(5000) }; s.Parameters.Items.Add(global::Probe.Number("Factor", 0)); s.Parameters.Items.Add(global::Probe.Text("Note")); return s; } }
 public class Viewport : Element { public bool Pinned; public ViewportRotation Rotation; public ElementId ViewId; public XYZ Center; public Func<XYZ, XYZ> Move = c => c;
  public XYZ GetBoxCenter() => Center; public void SetBoxCenter(XYZ c) { Center = Move(c); }
  public static bool CanAddViewToSheet(Document d, ElementId s, ElementId v) => true;
  public static Viewport Create(Document d, ElementId s, ElementId v, XYZ c) => throw new InvalidOperationException("refused"); }
 public class ScheduleSheetInstance : Element { public bool IsTitleblockRevisionSchedule; public ElementId ScheduleId; public XYZ Point; public static ScheduleSheetInstance Create(Document d, ElementId s, ElementId v, XYZ p) => new ScheduleSheetInstance(); }
 public class FailureHandlingOptions { public FailureHandlingOptions SetClearAfterRollback(bool b) => this; public FailureHandlingOptions SetFailuresPreprocessor(object o) => this; }
 public class Transaction : IDisposable { public Transaction(Document d, string n) {} public TransactionStatus Start() => TransactionStatus.Started; public TransactionStatus Commit() => TransactionStatus.Committed; public TransactionStatus RollBack() => TransactionStatus.RolledBack; public bool HasStarted() => true; public void Dispose() {}
  public FailureHandlingOptions GetFailureHandlingOptions() => new FailureHandlingOptions(); public void SetFailureHandlingOptions(FailureHandlingOptions o) {} }
 public class TransactionGroup : Transaction { public TransactionGroup(Document d, string n) : base(d, n) {} public TransactionStatus Assimilate() => TransactionStatus.Committed; }
 public class Creation { public Area NewArea(ViewPlan v, UV p) => throw new InvalidOperationException("refused"); }
 public class Document { public string Title = "T", PathName = ""; public View ActiveView = new View { Name = "Plan" }; public Settings Settings = new Settings(); public Creation Create = new Creation(); public List<Element> Items = new List<Element>();
  public Element GetElement(string uniqueId) => Items.FirstOrDefault(e => e.UniqueId == uniqueId);
  public Element GetElement(ElementId id) => id == null ? null : Items.FirstOrDefault(e => e.Id == id); public void Regenerate() {} }
 public class FilteredElementCollector : IEnumerable<Element> { private IEnumerable<Element> Q;
  public FilteredElementCollector(Document d) { Q = d.Items; }
  public FilteredElementCollector(Document d, ElementId view) { Q = d.Items.Where(e => e.OwnerViewId == view); }
  private FilteredElementCollector Where_(Func<Element, bool> f) { Q = Q.Where(f).ToList(); return this; }
  public FilteredElementCollector OfClass(Type t) => Where_(t.IsInstanceOfType);
  public FilteredElementCollector OfCategory(BuiltInCategory b) => Where_(e => e.Category != null && e.Category.Bic == b);
  public FilteredElementCollector OfCategoryId(ElementId c) => Where_(e => e.Category != null && e.Category.Id == c);
  public FilteredElementCollector WhereElementIsNotElementType() => Where_(e => !(e is ElementType));
  public FilteredElementCollector WhereElementIsElementType() => Where_(e => e is ElementType);
  public IList<Element> ToElements() => Q.ToList();
  public IEnumerator<Element> GetEnumerator() => Q.GetEnumerator(); IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); }
}
namespace Autodesk.Revit.DB.Architecture { public class Room : Element { public double Area, Volume; } }
namespace Autodesk.Revit.DB.Mechanical { public class MechanicalSystem : MEPSystem {} }
namespace Autodesk.Revit.DB.Electrical { public class ElectricalSystem : MEPSystem {} }
namespace Autodesk.Revit.DB.Plumbing { public class PipingSystem : MEPSystem {} public class PipingSystemType : ElementType {} public class PipeType : ElementType {}
 public class Pipe : MEPCurve { public double Diameter; public static Pipe Create(Document d, ElementId s, ElementId t, ElementId l, XYZ a, XYZ b) => null; public static Pipe Create(Document d, ElementId t, ElementId l, Connector c, XYZ b) => null; } }
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin.Failures { public static class FailureControl { public static bool IsStopped => false; public static IDisposable BeginBatch(Autodesk.Revit.DB.Document doc) => null; public static void NotifyBatchRolledBack() {} } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand { CommandResult Execute(UIApplication app, string paramsJson); }
 public class CommandResult { public bool Success; public string Error; public object Data; public static CommandResult Fail(string e) => new CommandResult { Error = e }; public static CommandResult Ok(object d) => new CommandResult { Success = true, Data = d }; }
 public class SafeFailuresPreprocessor { public bool HadWarnings; public List<string> Messages = new List<string>(); }
}
namespace RvtMcp.Plugin.Handlers {
 internal static class MepConnectionSystemType { public static void Read(Connector c) {} }
 internal class MepSystemMembership { public Element[] AllElements; public static MepSystemMembership Read(MEPSystem s) => new MepSystemMembership { AllElements = s.Elements.ToArray() }; }
}
public static class Probe {
 public static JObject Written;
 public static Parameter Number(string name, double value) => new Parameter { Definition = new Definition { Name = name }, StorageType = StorageType.Double, D = value };
 public static Parameter Text(string name) => new Parameter { Definition = new Definition { Name = name }, StorageType = StorageType.String, S = "" };
 static void AddSheet(Document doc, int id, Func<XYZ, XYZ> move) {
  var sheet = new ViewSheet { Id = new ElementId(id), SheetNumber = "A" + id, ViewType = ViewType.DrawingSheet }; doc.Items.Add(sheet);
  for (var i = 1; i <= 2; i++) {
   var view = new View { Id = new ElementId(id + 10 + i), Name = "V" + i, Outline = new BoundingBoxUV { Min = new UV(0, 0), Max = new UV(1, 1) } };
   doc.Items.Add(view);
   doc.Items.Add(new Viewport { Id = new ElementId(id + i), ViewId = view.Id, Center = new XYZ(1 + i * 0.5, 0.5, 0), Move = move });
   sheet.Viewports.Add(new ElementId(id + i));
  }
 }
 public static string Run(string scenario) {
  Written = new JObject();
  var input = JObject.Parse(scenario);
  var doc = new Document();
  var walls = new Category { Name = "Walls", Bic = BuiltInCategory.OST_Walls };
  doc.Settings.Categories.Add(walls);
  for (var i = 0; i < 1234; i++) { var wall = new Element { Id = new ElementId(10000 + i), Category = walls, OwnerViewId = new ElementId(500) }; wall.Parameters.Items.Add(Number("Factor", 2.5)); wall.Parameters.Items.Add(Number("Locked", 1)); doc.Items.Add(wall); }
  var material = new Material { Id = new ElementId(400), Name = "Steel" }; material.Parameters.Items.Add(Number("Cost", 1)); material.Parameters.Items.Add(Text("Mark")); doc.Items.Add(material);
  doc.Items.Add(new ViewSchedule { Id = new ElementId(500), Name = "S" });
  var system = new PipingSystem { Id = new ElementId(600), Name = "Sys" }; system.Elements.Add(doc.Items[0]); doc.Items.Add(system);
  doc.Items.Add(new AreaScheme { Id = new ElementId(701), Name = "Gross" }); doc.Items.Add(new ViewPlan { Id = new ElementId(700), Name = "Area 1", ViewType = ViewType.AreaPlan });
  doc.Items.Add(new PipeType { Id = new ElementId(301) });
  var run = new MEPCurve { Id = new ElementId(300) }; run.ConnectorManager.Connectors.Add(new Connector { Owner = run, Origin = new XYZ(0, 0, 0), Radius = 31.25 / 304.8 }); doc.Items.Add(run);
  // Sheet 800 puts every viewport back where it was (0.5 ft = 152.4 mm off); sheet 900 lands 0.005 mm off.
  AddSheet(doc, 800, c => new XYZ(c.X + 0.5, c.Y, c.Z)); AddSheet(doc, 900, c => new XYZ(c.X + 0.005 / 304.8, c.Y, c.Z));
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  var handler = (RvtMcp.Plugin.IRevitCommand)Activator.CreateInstance(typeof(Probe).Assembly.GetType("RvtMcp.Plugin.Handlers." + (string)input["handler"], true));
  var result = handler.Execute(app, input["request"].ToString());
  return new JObject { ["success"] = result.Success, ["error"] = result.Error, ["data"] = JObject.FromObject(result.Data ?? new object()), ["written"] = Written }.ToString();
 }
}
""";
}
