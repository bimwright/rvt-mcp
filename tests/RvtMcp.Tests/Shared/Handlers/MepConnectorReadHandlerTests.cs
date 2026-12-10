using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Live Revit 2027 (2026-12-10): find_mep_disconnects gave the same open connector index 3, then 0, so the
/// value could not be passed on; get_mep_element_connectors listed the MEPSystem element id under
/// connected_to_element_ids of a connector with is_connected=false.
/// </summary>
public class MepConnectorReadHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Mep/FindMepDisconnectsHandler.cs",
        "src/shared/Handlers/Mep/GetMepElementConnectorsHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void Open_connector_carries_its_stable_connector_id()
    {
        var open = (JArray)Probe.Value("disconnects")["open"]!;
        var only = Assert.Single(open);
        Assert.Equal(7, only.Value<int>("connector_id"));
        Assert.Equal(1, only.Value<int>("index"));
    }

    [Fact]
    public void System_element_is_not_listed_as_a_connected_element()
    {
        var connectors = (JArray)Probe.Value("connectors")["data"]!["connectors"]!;
        var open = connectors.Single(c => c.Value<int>("connector_id") == 7);
        Assert.False(open.Value<bool>("is_connected"));
        Assert.Empty(open["connected_to_element_ids"]!);
        var joined = connectors.Single(c => c.Value<int>("connector_id") == 5);
        Assert.Equal(new[] { "2" }, joined["connected_to_element_ids"]!.Values<string>().ToArray());
    }

    // Duct 1 has connector 5 joined to fitting 2 and open connector 7; both list the MEPSystem element 900.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum Domain { DomainUndefined, DomainHvac, DomainElectrical, DomainPiping, DomainCableTrayConduit }
 public enum ConnectorType { Invalid, End, Curve, Physical, Logical }
 public enum ConnectorProfileType { Invalid, Round, Rectangular, Oval }
 public enum FlowDirectionType { Bidirectional, In, Out }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class Category { public string Name; }
 public class Element { public ElementId Id; public Category Category; public string Name=""; public ElementId GetTypeId()=>ElementId.InvalidElementId; }
 public class View : Element {}
 public class MEPSystem : Element {}
 public class Connector { public int Id; public Element Owner; public ConnectorType ConnectorType=ConnectorType.End; public bool IsConnected;
  public Domain Domain=Domain.DomainHvac; public ConnectorProfileType Shape=ConnectorProfileType.Round; public XYZ Origin=new XYZ(0,0,0);
  public double Radius=0.5, Width, Height, Flow; public FlowDirectionType Direction; public ConnectorSet AllRefs=new ConnectorSet(); }
 public class ConnectorSet : IEnumerable { public List<Connector> Items=new List<Connector>(); public IEnumerator GetEnumerator()=>Items.GetEnumerator(); }
 public class ConnectorManager { public ConnectorSet Connectors=new ConnectorSet(); }
 public class MEPCurve : Element { public ConnectorManager ConnectorManager=new ConnectorManager(); }
 public class MEPModel { public ConnectorManager ConnectorManager=new ConnectorManager(); }
 public class FamilyInstance : Element { public MEPModel MEPModel=new MEPModel(); }
 public class Document { public View ActiveView; public Dictionary<int,Element> Elements=new Dictionary<int,Element>();
  public Element GetElement(ElementId id)=>Elements.TryGetValue(id.IntegerValue,out var e)?e:null; }
 public class FilteredElementCollector : IEnumerable<Element> {
  public FilteredElementCollector(Document d){} public FilteredElementCollector(Document d,ElementId v){}
  public FilteredElementCollector OfClass(Type t)=>this; public FilteredElementCollector WhereElementIsNotElementType()=>this;
  public IEnumerator<Element> GetEnumerator()=>new List<Element>().GetEnumerator(); IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document();
  var system=new MEPSystem{Id=new ElementId(900)};
  var duct=new MEPCurve{Id=new ElementId(1),Category=new Category{Name="Ducts"}};
  var fitting=new FamilyInstance{Id=new ElementId(2)};
  foreach(var e in new Element[]{system,duct,fitting}) doc.Elements[e.Id.IntegerValue]=e;
  var logical=new Connector{Id=0,Owner=system,ConnectorType=ConnectorType.Logical};
  var joined=new Connector{Id=5,Owner=duct,IsConnected=true};
  var fittingEnd=new Connector{Id=1,Owner=fitting,IsConnected=true};
  joined.AllRefs.Items.Add(fittingEnd); joined.AllRefs.Items.Add(logical);
  var open=new Connector{Id=7,Owner=duct,IsConnected=false};
  open.AllRefs.Items.Add(logical);
  duct.ConnectorManager.Connectors.Items.Add(joined); duct.ConnectorManager.Connectors.Items.Add(open);
  if(scenario=="disconnects"){
   var find=typeof(RvtMcp.Plugin.Handlers.FindMepDisconnectsHandler).GetMethod("FindOpenConnectors",BindingFlags.NonPublic|BindingFlags.Static)!;
   var list=(List<object>)find.Invoke(null,new object[]{duct,"all"})!;
   return JsonConvert.SerializeObject(new{open=list});
  }
  var result=new RvtMcp.Plugin.Handlers.GetMepElementConnectorsHandler().Execute(new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}},new JObject{["element_id"]=1}.ToString());
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data});
 }
}
""";
}
