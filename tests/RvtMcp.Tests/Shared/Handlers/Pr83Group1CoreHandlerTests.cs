using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests.Shared.Handlers
{
    public class Pr83Group1CoreHandlerTests
    {
        private static readonly Lazy<Func<string, JObject>> PanelProbe = new(() => HandlerProbe.Compile(PanelSeam, new[]
        {
            "src/shared/Handlers/Mep/GetPanelScheduleHandler.cs",
            "src/shared/Infrastructure/Responses/ResponsePaging.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        private static readonly Lazy<Func<string, JObject>> LoadsProbe = new(() => HandlerProbe.Compile(LoadsSeam, new[]
        {
            "src/shared/Handlers/Structural/GetStructuralLoadsHandler.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        private static readonly Lazy<Func<string, JObject>> MepProbe = new(() => HandlerProbe.Compile(MepSeam, new[]
        {
            "src/shared/Handlers/Mep/CreateMepFittingHandler.cs",
            "src/shared/Handlers/Mep/SetSystemClassificationHandler.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        private static readonly Lazy<Func<string, JObject>> PhaseProbe = new(() => HandlerProbe.Compile(PhaseSeam, new[]
        {
            "src/shared/Handlers/Organization/SetElementPhaseHandler.cs",
            "src/shared/Infrastructure/ParameterWriter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        [Fact]
        public void Get_panel_schedule_converts_rating_apparent_load_and_voltage_from_internal_units()
        {
            var result = PanelProbe.Value("{}");
            Assert.True(result.Value<bool>("success"), result.ToString());
            var circuit = Assert.Single((JArray)result["data"]!["circuits"]!);
            Assert.Equal(20.0, circuit.Value<double>("rating_amps"), 6);
            Assert.Equal(720.0, circuit.Value<double>("load_va"), 4);
            Assert.Equal(120.0, circuit.Value<double>("voltage"), 4);
        }

        [Fact]
        public void Get_structural_loads_falls_back_to_LoadBase_HostElementId_and_reads_line_and_area_forces()
        {
            var all = LoadsProbe.Value("{}");
            Assert.True(all.Value<bool>("success"), all.ToString());
            var items = (JArray)all["data"]!["items"]!;
            Assert.Equal(4, items.Count);

            var pt = items.First(i => i.Value<long>("id") == 101);
            Assert.Equal(500L, pt.Value<long>("host_id"));
            Assert.Equal(-10.0, pt.Value<double>("force_z"), 6);

            var line = items.First(i => i.Value<long>("id") == 102);
            Assert.Equal(600L, line.Value<long>("host_id"));
            Assert.Equal(-100.0, line.Value<double>("force_z"), 6);
            Assert.Equal(5.0, line.Value<double>("moment_x"), 6);

            var area = items.First(i => i.Value<long>("id") == 103);
            Assert.Equal(700L, area.Value<long>("host_id"));
            Assert.Equal(-25.0, area.Value<double>("force_z"), 6);

            var unhosted = items.First(i => i.Value<long>("id") == 104);
            Assert.Equal(JTokenType.Null, unhosted["host_id"]!.Type);

            var filtered = LoadsProbe.Value("{\"element_id\":600}");
            var filteredItems = (JArray)filtered["data"]!["items"]!;
            var single = Assert.Single(filteredItems);
            Assert.Equal(102L, single.Value<long>("id"));
        }

        [Fact]
        public void Create_mep_fitting_diagnoses_empty_routing_preferences_for_duct_and_flex_pipe_only()
        {
            // connectors[0] is a FamilyInstance, connectors[1] is an unwired Duct -> should find the Duct and diagnose!
            var ductRes = MepProbe.Value("{\"op\":\"fit\",\"kind\":\"elbow\",\"c0\":10,\"c1\":11}");
            Assert.False(ductRes.Value<bool>("success"));
            Assert.Contains("duct fittings", ductRes.Value<string>("error"));
            Assert.Contains("0 Elbows routing preference rules", ductRes.Value<string>("error"));

            // FlexPipe -> must say "pipe fittings", NOT "duct fittings"
            var flexPipeRes = MepProbe.Value("{\"op\":\"fit\",\"kind\":\"elbow\",\"c0\":12,\"c1\":12}");
            Assert.False(flexPipeRes.Value<bool>("success"));
            Assert.Contains("pipe fittings", flexPipeRes.Value<string>("error"));
            Assert.DoesNotContain("duct fittings", flexPipeRes.Value<string>("error"));

            // Wired Duct -> must NOT append misleading "Likely cause"
            var wiredRes = MepProbe.Value("{\"op\":\"fit\",\"kind\":\"elbow\",\"c0\":13,\"c1\":13}");
            Assert.False(wiredRes.Value<bool>("success"));
            Assert.DoesNotContain("Likely cause", wiredRes.Value<string>("error"));

            // CableTray -> must NOT misclassify as duct fittings
            var trayRes = MepProbe.Value("{\"op\":\"fit\",\"kind\":\"elbow\",\"c0\":14,\"c1\":14}");
            Assert.False(trayRes.Value<bool>("success"));
            Assert.DoesNotContain("Likely cause", trayRes.Value<string>("error"));
        }

        [Fact]
        public void Set_system_classification_uses_connector_truth_passes_only_free_connectors_and_verifies_readback()
        {
            // Element 201 already in target system 900 (even though MechanicalSystem.Elements is empty!)
            var already = MepProbe.Value("{\"op\":\"classify\",\"ids\":[201],\"sys\":900}");
            Assert.True(already.Value<bool>("success"), already.ToString());
            Assert.Equal(new[] { "201" }, already["data"]!["already_member"]!.Values<string>());
            Assert.Empty((JArray)already["data"]!["added"]!);

            // Element 202 belongs to different system 901 -> failed with connector system id
            var other = MepProbe.Value("{\"op\":\"classify\",\"ids\":[202],\"sys\":900}");
            Assert.True(other.Value<bool>("success"));
            var otherFail = Assert.Single((JArray)other["data"]!["failed"]!);
            Assert.Contains("901", otherFail!.Value<string>("error"));

            // Element 203 has 1 connected + 1 free connector -> passes ONLY the 1 free connector and verifies readback
            var added = MepProbe.Value("{\"op\":\"classify\",\"ids\":[203],\"sys\":900}");
            Assert.True(added.Value<bool>("success"), added.ToString());
            Assert.Equal(new[] { "203" }, added["data"]!["added"]!.Values<string>());
            Assert.Equal(1, added.Value<int>("lastAddedCount"));

            // Element 204 triggers silent no-op in Revit Add() -> reported as failed, NOT added
            var noop = MepProbe.Value("{\"op\":\"classify\",\"ids\":[204],\"sys\":900}");
            Assert.True(noop.Value<bool>("success"));
            Assert.Empty((JArray)noop["data"]!["added"]!);
            var noopFail = Assert.Single((JArray)noop["data"]!["failed"]!);
            Assert.Contains("did not take effect", noopFail!.Value<string>("error"));
        }

        [Fact]
        public void Set_element_phase_treats_blank_optional_phase_names_as_omitted()
        {
            var createdOnly = PhaseProbe.Value("{\"element_ids\":[1],\"phase_created_name\":\"Existing\",\"phase_demolished_name\":\"\"}");
            Assert.True(createdOnly.Value<bool>("success"), createdOnly.ToString());
            Assert.Equal("Existing", createdOnly["data"]!.Value<string>("phase_created"));
            Assert.Equal(JTokenType.Null, createdOnly["data"]!["phase_demolished"]!.Type);

            var clearDemolished = PhaseProbe.Value("{\"element_ids\":[1],\"phase_created_name\":\"   \",\"phase_demolished_name\":\"None\"}");
            Assert.True(clearDemolished.Value<bool>("success"), clearDemolished.ToString());
            Assert.Equal(JTokenType.Null, clearDemolished["data"]!["phase_created"]!.Type);
            Assert.Equal("None", clearDemolished["data"]!.Value<string>("phase_demolished"));

            var bothBlank = PhaseProbe.Value("{\"element_ids\":[1],\"phase_created_name\":\"\",\"phase_demolished_name\":\" \"}");
            Assert.False(bothBlank.Value<bool>("success"));
            Assert.Contains("At least one", bothBlank.Value<string>("error"));
        }

        [Fact]
        public void SharedParameterFilePath_resolves_custom_then_app_then_default_and_validates_policy()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "rvtmcp-sp-test-" + Guid.NewGuid().ToString("N"));
            var defaultPath = SharedParameterFilePath.DefaultPath(tempRoot);
            Assert.EndsWith(Path.Combine("Bimwright", "rvt-mcp", "shared-parameters.txt"), defaultPath);

            Assert.True(SharedParameterFilePath.TryResolveForRead(null, "", defaultPath, out var resolved, out var usedFallback, out var err));
            Assert.Null(err);
            Assert.True(usedFallback);
            Assert.Equal(defaultPath, resolved);

            var appPath = Path.Combine(tempRoot, "team.txt");
            Assert.True(SharedParameterFilePath.TryResolveForRead("", appPath, defaultPath, out resolved, out usedFallback, out err));
            Assert.False(usedFallback);
            Assert.Equal(appPath, resolved);

            // Policy rejects UNC path on customPath
            Assert.False(SharedParameterFilePath.TryResolveForRead(@"\\server\share\params.txt", "", defaultPath, out _, out _, out err));
            Assert.NotNull(err);

            // Policy rejects non-.txt extension
            Assert.False(SharedParameterFilePath.TryResolveForRead(Path.Combine(tempRoot, "bad.exe"), "", defaultPath, out _, out _, out err));
            Assert.NotNull(err);
        }

        private const string PanelSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { OST_ElectricalEquipment = -2001040 }
 public enum BuiltInParameter { RBS_ELEC_PANEL_NAME = 1 }
 public class ForgeTypeId { public string TypeId; public ForgeTypeId(string id) { TypeId = id; } }
 public static class UnitTypeId {
  public static readonly ForgeTypeId Amperes = new ForgeTypeId("autodesk.unit.unit:amperes-1.0.1");
  public static readonly ForgeTypeId VoltAmperes = new ForgeTypeId("autodesk.unit.unit:voltAmperes-1.0.1");
  public static readonly ForgeTypeId Volts = new ForgeTypeId("autodesk.unit.unit:volts-1.0.1");
 }
 public static class UnitUtils {
  private const double SqFtPerSqM = 10.763910416709722;
  public static double ConvertFromInternalUnits(double value, ForgeTypeId unit) {
   if (unit == UnitTypeId.Amperes) return value;
   if (unit == UnitTypeId.VoltAmperes || unit == UnitTypeId.Volts) return value / SqFtPerSqM;
   throw new ArgumentException(unit?.TypeId);
  }
 }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static ElementId InvalidElementId = new ElementId(-1);
 }
 public class Category { public ElementId Id = new ElementId((int)BuiltInCategory.OST_ElectricalEquipment); }
 public class Parameter { public string Val; public string AsString() => Val; }
 public class Element { public ElementId Id = new ElementId(1); public string Name = ""; public Category Category = new Category(); public Parameter get_Parameter(BuiltInParameter p) => null; }
 public class FamilySymbol : Element {}
 public class FamilyInstance : Element { public FamilySymbol Symbol = new FamilySymbol { Name = "208V Panel" }; }
 public class ElementSet { public int Size = 3; }
 public class Document {
  public FamilyInstance Panel;
  public List<Element> Systems = new List<Element>();
  public Element GetElement(ElementId id) => id.IntegerValue == Panel.Id.IntegerValue ? Panel : null;
 }
 public class FilteredElementCollector : IEnumerable<Element> {
  private readonly Document _doc;
  public FilteredElementCollector(Document d) { _doc = d; }
  public FilteredElementCollector OfClass(Type t) => this;
  public FilteredElementCollector OfCategory(BuiltInCategory c) => this;
  public FilteredElementCollector WhereElementIsNotElementType() => this;
  public IEnumerator<Element> GetEnumerator() => _doc.Systems.GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
 }
}
namespace Autodesk.Revit.DB.Electrical {
 public class ElectricalSystem : Autodesk.Revit.DB.Element {
  public FamilyInstance BaseEquipment;
  public string CircuitNumber = "1";
  public double Rating = 20.0;
  public double ApparentLoad = 720.0 * 10.763910416709722;
  public double Voltage = 120.0 * 10.763910416709722;
  public int PolesNumber = 1;
  public ElementSet Elements = new ElementSet();
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success; public string Error; public object Data; public static CommandResult Fail(string e) => new CommandResult { Error = e }; public static CommandResult Ok(object d) => new CommandResult { Success = true, Data = d }; }
}
public static class Probe {
 public static string Run(string scenario) {
  var panel = new FamilyInstance { Id = new ElementId(1416002), Name = "P204" };
  var sys = new ElectricalSystem { Id = new ElementId(1416009), Name = "Lighting", BaseEquipment = panel };
  var doc = new Document { Panel = panel, Systems = new List<Element> { sys } };
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  var res = new RvtMcp.Plugin.Handlers.GetPanelScheduleHandler().Execute(app, "{\"panel_id\":1416002}");
  return new JObject { ["success"] = res.Success, ["error"] = res.Error, ["data"] = res.Data == null ? null : JToken.FromObject(res.Data) }.ToString();
 }
}
""";

        private const string LoadsSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { OST_PointLoads = -2005201, OST_LineLoads = -2005202, OST_AreaLoads = -2005203 }
 public enum BuiltInParameter {
  HOST_ID_PARAM, LOAD_FORCE_FX, LOAD_FORCE_FY, LOAD_FORCE_FZ,
  LOAD_LINEAR_FORCE_FX1, LOAD_LINEAR_FORCE_FY1, LOAD_LINEAR_FORCE_FZ1,
  LOAD_AREA_FORCE_FX1, LOAD_AREA_FORCE_FY1, LOAD_AREA_FORCE_FZ1,
  LOAD_MOMENT_MX, LOAD_MOMENT_MY, LOAD_MOMENT_MZ,
  LOAD_MOMENT_MX1, LOAD_MOMENT_MY1, LOAD_MOMENT_MZ1,
  LOAD_CASE_ID, LOAD_CASE_NAME
 }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static ElementId InvalidElementId = new ElementId(-1);
 }
 public class XYZ { public double X, Y, Z; public XYZ(double x, double y, double z) { X = x; Y = y; Z = z; } }
 public class Parameter {
  public StorageType StorageType; public bool HasValue = true; public double D; public ElementId E = ElementId.InvalidElementId; public string S;
  public double AsDouble() => D; public int AsInteger() => 0; public ElementId AsElementId() => E; public string AsString() => S; public string AsValueString() => S;
 }
 public class Element {
  public ElementId Id; public BuiltInCategory Cat; public Dictionary<BuiltInParameter, Parameter> Params = new Dictionary<BuiltInParameter, Parameter>();
  public Parameter get_Parameter(BuiltInParameter p) => Params.TryGetValue(p, out var v) ? v : null;
 }
 public class Document { public List<Element> Loads = new List<Element>(); }
 public class FilteredElementCollector : IEnumerable<Element> {
  private readonly Document _doc; private BuiltInCategory _cat;
  public FilteredElementCollector(Document d) { _doc = d; }
  public FilteredElementCollector OfCategory(BuiltInCategory c) { _cat = c; return this; }
  public FilteredElementCollector WhereElementIsNotElementType() => this;
  public IEnumerator<Element> GetEnumerator() => _doc.Loads.Where(l => l.Cat == _cat).GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
 }
}
namespace Autodesk.Revit.DB.Structure {
 public class LoadBase : Autodesk.Revit.DB.Element { public ElementId HostElementId = ElementId.InvalidElementId; }
 public class PointLoad : LoadBase { public XYZ ForceVector; public XYZ MomentVector; }
 public class LineLoad : LoadBase { public XYZ ForceVector1; public XYZ MomentVector1; }
 public class AreaLoad : LoadBase { public XYZ ForceVector1; }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success; public string Error; public object Data; public static CommandResult Fail(string e) => new CommandResult { Error = e }; public static CommandResult Ok(object d) => new CommandResult { Success = true, Data = d }; }
}
public static class Probe {
 public static string Run(string scenario) {
  var pt = new PointLoad { Id = new ElementId(101), Cat = BuiltInCategory.OST_PointLoads, HostElementId = new ElementId(500) };
  pt.Params[BuiltInParameter.HOST_ID_PARAM] = new Parameter { StorageType = StorageType.ElementId, E = ElementId.InvalidElementId };
  pt.Params[BuiltInParameter.LOAD_FORCE_FZ] = new Parameter { StorageType = StorageType.Double, D = -10.0 };

  var line = new LineLoad { Id = new ElementId(102), Cat = BuiltInCategory.OST_LineLoads, HostElementId = new ElementId(600), ForceVector1 = new XYZ(0, 0, -100), MomentVector1 = new XYZ(5, 0, 0) };
  var area = new AreaLoad { Id = new ElementId(103), Cat = BuiltInCategory.OST_AreaLoads, HostElementId = new ElementId(700), ForceVector1 = new XYZ(0, 0, -25) };
  var unhosted = new PointLoad { Id = new ElementId(104), Cat = BuiltInCategory.OST_PointLoads, HostElementId = ElementId.InvalidElementId };

  var doc = new Document { Loads = new List<Element> { pt, line, area, unhosted } };
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  var res = new RvtMcp.Plugin.Handlers.GetStructuralLoadsHandler().Execute(app, scenario);
  return new JObject { ["success"] = res.Success, ["error"] = res.Error, ["data"] = res.Data == null ? null : JToken.FromObject(res.Data) }.ToString();
 }
}
""";

        private const string MepSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { OST_DuctFitting = -2008010, OST_PipeFitting = -2008049 }
 public enum Domain { DomainHvac, DomainPiping, DomainElectrical }
 public enum ConnectorType { End, Curve, Physical }
 public enum RoutingPreferenceRuleGroupType { Elbows, Junctions, Unions, Transitions }
 public enum TransactionStatus { Started, Committed, RolledBack }
 public class ElementId { public int IntegerValue; public ElementId(int id) { IntegerValue = id; } public static ElementId InvalidElementId = new ElementId(-1); }
 public class Category { public string Name = "Duct Fittings"; }
 public class Element { public ElementId Id; public string Name = ""; public Category Category = new Category(); public ElementId TypeId = ElementId.InvalidElementId; public ElementId GetTypeId() => TypeId; }
 public class FamilySymbol : Element {}
 public class RoutingPreferenceManager { public int Rules; public int GetNumberOfRules(RoutingPreferenceRuleGroupType g) => Rules; }
 public class MEPCurveType : Element { public RoutingPreferenceManager RoutingPreferenceManager; }
 public class Connector {
  public int Id; public Element Owner; public Domain Domain = Domain.DomainHvac; public ConnectorType ConnectorType = ConnectorType.End;
  public bool IsConnected; public MEPSystem MEPSystem;
 }
 public class ConnectorSet : IEnumerable {
  public List<Connector> Items = new List<Connector>();
  public int Size => Items.Count;
  public void Insert(object o) { Items.Add((Connector)o); }
  public IEnumerator GetEnumerator() => Items.GetEnumerator();
 }
 public class ConnectorManager { public ConnectorSet Connectors = new ConnectorSet(); }
 public class MEPModel { public ConnectorManager ConnectorManager = new ConnectorManager(); }
 public class FamilyInstance : Element { public MEPModel MEPModel = new MEPModel(); }
 public class MEPCurve : Element { public ConnectorManager ConnectorManager = new ConnectorManager(); }
 public class MEPSystem : Element {
  public ElementSet Elements = new ElementSet();
  public int LastAddedCount;
  public bool SilentNoOp;
  public void Add(ConnectorSet set) {
   LastAddedCount = set.Size;
   if (SilentNoOp) return;
   foreach (Connector c in set) c.MEPSystem = this;
  }
 }
 public class ElementSet : IEnumerable { public IEnumerator GetEnumerator() => new List<Element>().GetEnumerator(); }
 public class CreationFactory {
  public FamilyInstance NewElbowFitting(Connector a, Connector b) => throw new InvalidOperationException("failed to insert elbow.");
  public FamilyInstance NewTransitionFitting(Connector a, Connector b) => throw new InvalidOperationException("failed");
  public FamilyInstance NewUnionFitting(Connector a, Connector b) => throw new InvalidOperationException("failed");
  public FamilyInstance NewTeeFitting(Connector a, Connector b, Connector c) => throw new InvalidOperationException("failed");
  public FamilyInstance NewCrossFitting(Connector a, Connector b, Connector c, Connector d) => throw new InvalidOperationException("failed");
 }
 public class Document {
  public Dictionary<int, Element> Items = new Dictionary<int, Element>();
  public CreationFactory Create = new CreationFactory();
  public Element GetElement(ElementId id) => Items.TryGetValue(id.IntegerValue, out var e) ? e : null;
 }
 public class FilteredElementCollector : IEnumerable<Element> {
  public FilteredElementCollector(Document d) {}
  public FilteredElementCollector OfCategory(BuiltInCategory c) => this;
  public FilteredElementCollector OfClass(Type t) => this;
  public int GetElementCount() => 0;
  public IEnumerator<Element> GetEnumerator() => new List<Element>().GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
 }
 public class Transaction : IDisposable {
  private bool _started;
  public Transaction(Document d, string n) {}
  public void Start() { _started = true; }
  public bool HasStarted() => _started;
  public void RollBack() { _started = false; }
  public TransactionStatus Commit() { _started = false; return TransactionStatus.Committed; }
  public void Dispose() {}
 }
}
namespace Autodesk.Revit.DB.Mechanical {
 public class Duct : Autodesk.Revit.DB.MEPCurve {}
 public class FlexDuct : Autodesk.Revit.DB.MEPCurve {}
 public class MechanicalSystem : Autodesk.Revit.DB.MEPSystem {}
}
namespace Autodesk.Revit.DB.Plumbing {
 public class Pipe : Autodesk.Revit.DB.MEPCurve {}
 public class FlexPipe : Autodesk.Revit.DB.MEPCurve {}
 public class PipingSystem : Autodesk.Revit.DB.MEPSystem {}
}
namespace Autodesk.Revit.DB.Electrical {
 public class CableTray : Autodesk.Revit.DB.MEPCurve {}
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success; public string Error; public object Data; public static CommandResult Fail(string e) => new CommandResult { Error = e }; public static CommandResult Ok(object d) => new CommandResult { Success = true, Data = d }; }
}
public static class Probe {
 public static string Run(string scenario) {
  var req = JObject.Parse(scenario);
  var doc = new Document();
  var unwiredDuctType = new MEPCurveType { Id = new ElementId(1000), Name = "Default Duct", RoutingPreferenceManager = new RoutingPreferenceManager { Rules = 0 } };
  var unwiredPipeType = new MEPCurveType { Id = new ElementId(1001), Name = "Flex Pipe Type", RoutingPreferenceManager = new RoutingPreferenceManager { Rules = 0 } };
  var wiredDuctType = new MEPCurveType { Id = new ElementId(1002), Name = "Wired Duct", RoutingPreferenceManager = new RoutingPreferenceManager { Rules = 1 } };
  var trayType = new MEPCurveType { Id = new ElementId(1003), Name = "Tray Type", RoutingPreferenceManager = new RoutingPreferenceManager { Rules = 0 } };
  doc.Items[1000] = unwiredDuctType; doc.Items[1001] = unwiredPipeType; doc.Items[1002] = wiredDuctType; doc.Items[1003] = trayType;

  var fi = new FamilyInstance { Id = new ElementId(10) }; fi.MEPModel.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = fi });
  var duct = new Duct { Id = new ElementId(11), TypeId = unwiredDuctType.Id }; duct.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = duct });
  var flexPipe = new FlexPipe { Id = new ElementId(12), TypeId = unwiredPipeType.Id }; flexPipe.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = flexPipe });
  var wiredDuct = new Duct { Id = new ElementId(13), TypeId = wiredDuctType.Id }; wiredDuct.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = wiredDuct });
  var tray = new CableTray { Id = new ElementId(14), TypeId = trayType.Id }; tray.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = tray });
  doc.Items[10] = fi; doc.Items[11] = duct; doc.Items[12] = flexPipe; doc.Items[13] = wiredDuct; doc.Items[14] = tray;

  var sys900 = new MechanicalSystem { Id = new ElementId(900), Name = "Supply 1" };
  var sys901 = new MechanicalSystem { Id = new ElementId(901), Name = "Return 1" };
  doc.Items[900] = sys900; doc.Items[901] = sys901;

  var d201 = new Duct { Id = new ElementId(201) }; d201.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = d201, MEPSystem = sys900 });
  var d202 = new Duct { Id = new ElementId(202) }; d202.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = d202, MEPSystem = sys901 });
  var d203 = new Duct { Id = new ElementId(203) };
  d203.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = d203, IsConnected = true });
  d203.ConnectorManager.Connectors.Insert(new Connector { Id = 1, Owner = d203, IsConnected = false });
  var d204 = new Duct { Id = new ElementId(204) }; d204.ConnectorManager.Connectors.Insert(new Connector { Id = 0, Owner = d204, IsConnected = false });
  doc.Items[201] = d201; doc.Items[202] = d202; doc.Items[203] = d203; doc.Items[204] = d204;

  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  CommandResult res;
  if ((string)req["op"] == "fit") {
   var payload = new JObject {
    ["fitting_kind"] = req["kind"],
    ["connectors"] = new JArray {
     new JObject { ["element_id"] = req["c0"], ["connector_index"] = 0 },
     new JObject { ["element_id"] = req["c1"], ["connector_index"] = 0 }
    }
   };
   res = new RvtMcp.Plugin.Handlers.CreateMepFittingHandler().Execute(app, payload.ToString());
  } else {
   if (((JArray)req["ids"]).Any(x => x.Value<int>() == 204)) sys900.SilentNoOp = true;
   var payload = new JObject { ["element_ids"] = req["ids"], ["system_id"] = req["sys"] };
   res = new RvtMcp.Plugin.Handlers.SetSystemClassificationHandler().Execute(app, payload.ToString());
  }
  return new JObject { ["success"] = res.Success, ["error"] = res.Error, ["data"] = res.Data == null ? null : JToken.FromObject(res.Data), ["lastAddedCount"] = sys900.LastAddedCount }.ToString();
 }
}
""";

        private const string PhaseSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
namespace Autodesk.Revit.DB {
 public enum BuiltInParameter { PHASE_CREATED, PHASE_DEMOLISHED }
 public enum TransactionStatus { Started, Committed, RolledBack }
 public class ElementId { public int IntegerValue; public ElementId(int id) { IntegerValue = id; } public static ElementId InvalidElementId = new ElementId(-1); }
 public enum StorageType { None, Integer, Double, String, ElementId } public class ForgeTypeId {} public class Definition { public ForgeTypeId GetDataType() => null; }
 public class Parameter { public Element Element; public Definition Definition; public StorageType StorageType = StorageType.ElementId; public bool IsReadOnly; public ElementId Val; public ElementId AsElementId() => Val; public bool Set(ElementId id) { Val = id; return true; } }
 public class Element {
  public Document Document; public ElementId Id; public string Name = "";
  public Dictionary<BuiltInParameter, Parameter> Params = new Dictionary<BuiltInParameter, Parameter>();
  public Parameter get_Parameter(BuiltInParameter p) => Params.TryGetValue(p, out var v) ? v : null;
 }
 public class Phase : Element {}
 public class PhaseArray : IEnumerable {
  public List<Phase> Items = new List<Phase>();
  public IEnumerator GetEnumerator() => Items.GetEnumerator();
 }
 public class Document {
  public PhaseArray Phases = new PhaseArray();
  public Element Item;
  public Element GetElement(ElementId id) => id.IntegerValue == 1 ? Item : null;
 }
 public class Transaction : IDisposable {
  private bool _s; public Transaction(Document d, string n) {}
  public void Start() { _s = true; } public bool HasStarted() => _s; public void RollBack() { _s = false; }
  public TransactionStatus Commit() { _s = false; return TransactionStatus.Committed; } public void Dispose() {}
 }
 public class SubTransaction : IDisposable {
  public SubTransaction(Document d) {}
  public void Start() {} public void RollBack() {} public TransactionStatus Commit() => TransactionStatus.Committed; public void Dispose() {}
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success; public string Error; public object Data; public static CommandResult Fail(string e) => new CommandResult { Error = e }; public static CommandResult Ok(object d) => new CommandResult { Success = true, Data = d }; }
}
public static class Probe {
 public static string Run(string scenario) {
  var doc = new Document();
  doc.Phases.Items.Add(new Phase { Id = new ElementId(10), Name = "Existing" });
  doc.Phases.Items.Add(new Phase { Id = new ElementId(11), Name = "New Construction" });
  var el = new Element { Id = new ElementId(1) };
  el.Params[BuiltInParameter.PHASE_CREATED] = new Parameter();
  el.Params[BuiltInParameter.PHASE_DEMOLISHED] = new Parameter();
  doc.Item = el;
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  var res = new RvtMcp.Plugin.Handlers.SetElementPhaseHandler().Execute(app, scenario);
  return new JObject { ["success"] = res.Success, ["error"] = res.Error, ["data"] = res.Data == null ? null : JToken.FromObject(res.Data) }.ToString();
 }
}
""";
    }
}
