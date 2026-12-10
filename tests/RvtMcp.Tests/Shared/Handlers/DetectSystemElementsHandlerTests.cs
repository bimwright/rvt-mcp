using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Live Revit 2027 (2026-12-10): seeded on a supply-air duct, detect_system_elements reported 78 elements
/// but classified 1, because only pipe categories had buckets; the walk also crossed the air handler into
/// the return system and counted the MEPSystem element that AllRefs lists.
/// </summary>
public class DetectSystemElementsHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Mep/DetectSystemElementsHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Fact]
    public void Duct_system_elements_are_classified_and_add_up_to_the_element_count()
    {
        var data = Probe.Value("supply")["data"]!;
        Assert.Equal(4, data.Value<int>("elementCount"));
        Assert.Equal(4, data.Value<int>("classified_element_count"));
        Assert.Equal(new long[] { 1 }, data["byCategory"]!["ducts"]!.Values<long>().ToArray());
        Assert.Equal(new long[] { 2 }, data["byCategory"]!["fittings"]!.Values<long>().ToArray());
        Assert.Equal(new long[] { 3 }, data["byCategory"]!["terminals"]!.Values<long>().ToArray());
        Assert.Equal(new long[] { 4 }, data["byCategory"]!["equipment"]!.Values<long>().ToArray());
        Assert.Empty(data["byCategory"]!["other"]!);
        Assert.Equal("Supply 1", data.Value<string>("systemName"));
    }

    [Fact]
    public void Walk_stops_at_connectors_of_another_system()
    {
        var data = Probe.Value("supply")["data"]!;
        Assert.DoesNotContain(5L, data["byCategory"]!["ducts"]!.Values<long>());
    }

    [Fact]
    public void MepSystem_element_listed_by_AllRefs_is_not_counted()
    {
        var data = Probe.Value("supply")["data"]!;
        Assert.DoesNotContain(900L, data["byCategory"]!["other"]!.Values<long>());
        Assert.Equal(4, data.Value<int>("elementCount"));
    }

    [Fact]
    public void Element_of_an_unbucketed_category_goes_to_other()
    {
        var data = Probe.Value("with_tray")["data"]!;
        Assert.Equal(new long[] { 6 }, data["byCategory"]!["other"]!.Values<long>().ToArray());
        Assert.Equal(data.Value<int>("elementCount"), data["by_category_counts"]!.Values<JProperty>().Sum(p => p.Value.Value<int>()));
    }

    // Supply network: duct 1 - fitting 2 - terminal 3, duct 1 - air handler 4. The air handler's return
    // connector (system 801) reaches duct 5. Every supply connector also lists the MEPSystem element 900.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB.Mechanical { public class Placeholder {} }
namespace Autodesk.Revit.DB.Plumbing { public class Placeholder {} }
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID = -1, OST_PipeCurves = -2008044, OST_FlexPipeCurves = -2008050, OST_DuctCurves = -2008000,
  OST_FlexDuctCurves = -2008020, OST_PipeFitting = -2008049, OST_DuctFitting = -2008010, OST_PipeAccessory = -2008055,
  OST_DuctAccessory = -2008016, OST_DuctTerminal = -2008013, OST_PlumbingFixtures = -2001160, OST_Sprinklers = -2008099,
  OST_MechanicalEquipment = -2001140, OST_CableTray = -2008130 }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class BoundingBoxXYZ { public XYZ Min=new XYZ(0,0,0); public XYZ Max=new XYZ(1,1,1); }
 public class View {}
 public class Category { public ElementId Id; }
 public class Element { public ElementId Id; public Category Category; public BoundingBoxXYZ get_BoundingBox(View v)=>new BoundingBoxXYZ(); }
 public class MEPSystem : Element { public string Name; }
 public class Connector { public Element Owner; public MEPSystem MEPSystem; public ConnectorSet AllRefs=new ConnectorSet(); }
 public class ConnectorSet : IEnumerable { public List<Connector> Items=new List<Connector>(); public IEnumerator GetEnumerator()=>Items.GetEnumerator(); }
 public class ConnectorManager { public ConnectorSet Connectors=new ConnectorSet(); }
 public class MEPCurve : Element { public ConnectorManager ConnectorManager=new ConnectorManager(); }
 public class MEPModel { public ConnectorManager ConnectorManager=new ConnectorManager(); }
 public class FamilyInstance : Element { public MEPModel MEPModel=new MEPModel(); }
 public class Document { public Dictionary<int,Element> Elements=new Dictionary<int,Element>();
  public Element GetElement(ElementId id)=>Elements.TryGetValue(id.IntegerValue,out var e)?e:null; }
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
 static Category Cat(BuiltInCategory c)=>new Category{Id=new ElementId((int)c)};
 static ConnectorManager Cm(Element e)=>e is MEPCurve c?c.ConnectorManager:((FamilyInstance)e).MEPModel.ConnectorManager;
 static void Join(Element a,Element b,MEPSystem s,MEPSystem logical){
  var ca=new Connector{Owner=a,MEPSystem=s}; var cb=new Connector{Owner=b,MEPSystem=s};
  ca.AllRefs.Items.Add(cb); cb.AllRefs.Items.Add(ca);
  if(logical!=null){ var l=new Connector{Owner=logical}; ca.AllRefs.Items.Add(l); cb.AllRefs.Items.Add(l); }
  Cm(a).Connectors.Items.Add(ca); Cm(b).Connectors.Items.Add(cb);
 }
 public static string Run(string scenario){
  var doc=new Document();
  var supply=new MEPSystem{Id=new ElementId(900),Name="Supply 1"};
  var ret=new MEPSystem{Id=new ElementId(801),Name="Return 1"};
  var duct=new MEPCurve{Id=new ElementId(1),Category=Cat(BuiltInCategory.OST_DuctCurves)};
  var fitting=new FamilyInstance{Id=new ElementId(2),Category=Cat(BuiltInCategory.OST_DuctFitting)};
  var terminal=new FamilyInstance{Id=new ElementId(3),Category=Cat(BuiltInCategory.OST_DuctTerminal)};
  var ahu=new FamilyInstance{Id=new ElementId(4),Category=Cat(BuiltInCategory.OST_MechanicalEquipment)};
  var returnDuct=new MEPCurve{Id=new ElementId(5),Category=Cat(BuiltInCategory.OST_DuctCurves)};
  foreach(var e in new Element[]{supply,ret,duct,fitting,terminal,ahu,returnDuct}) doc.Elements[e.Id.IntegerValue]=e;
  Join(duct,fitting,supply,supply); Join(fitting,terminal,supply,supply); Join(duct,ahu,supply,supply);
  Join(ahu,returnDuct,ret,null);
  if(scenario=="with_tray"){
   var tray=new MEPCurve{Id=new ElementId(6),Category=Cat(BuiltInCategory.OST_CableTray)};
   doc.Elements[6]=tray; Join(terminal,tray,supply,null);
  }
  var result=new RvtMcp.Plugin.Handlers.DetectSystemElementsHandler().Execute(new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}},new JObject{["elementId"]=1}.ToString());
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data});
 }
}
""";
}
