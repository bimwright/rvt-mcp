using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// SpatialElement.Name reads back as "name number" in Revit (for example "Office 101").
/// Room, space and area handlers must report BuiltInParameter.ROOM_NAME instead of appending
/// the number onto the name field.
/// </summary>
public class SpatialElementNameTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[]
        {
            "src/shared/Handlers/Rooms/ListRoomsHandler.cs",
            "src/shared/Handlers/Rooms/CreateSpaceHandler.cs",
            "src/shared/Handlers/Rooms/GetRoomBoundariesHandler.cs",
            "src/shared/Handlers/Rooms/GetRoomOpeningsHandler.cs",
            "src/shared/Infrastructure/RevitCompat.cs"
        }));

    [Fact]
    public void ListRooms_reports_room_name_without_number()
    {
        var result = Probe.Value("list_rooms");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var room = Assert.Single(result["data"]!["rooms"]!);
        Assert.Equal("Office", room.Value<string>("name"));
        Assert.Equal("101", room.Value<string>("number"));
    }

    [Fact]
    public void CreateSpace_reports_space_name_without_number()
    {
        var result = Probe.Value("create_space");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var space = result["data"]!["space"]!;
        Assert.Equal("Mech", space.Value<string>("name"));
        Assert.Equal("202", space.Value<string>("number"));
    }

    [Fact]
    public void GetRoomBoundaries_reports_room_name_without_number()
    {
        var result = Probe.Value("get_room_boundaries");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var room = result["data"]!["room"]!;
        Assert.Equal("Office", room.Value<string>("name"));
        Assert.Equal("101", room.Value<string>("number"));
    }

    [Fact]
    public void GetRoomOpenings_reports_room_name_without_number()
    {
        var result = Probe.Value("get_room_openings");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var room = result["data"]!["room"]!;
        Assert.Equal("Office", room.Value<string>("name"));
        Assert.Equal("101", room.Value<string>("number"));
    }

    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID=-1, OST_Rooms=-2000160, OST_Doors=-2000023, OST_Windows=-2000014 }
 public enum BuiltInParameter { ROOM_NAME, ROOM_NUMBER, ROOM_DEPARTMENT, ROOM_OCCUPANCY, ROOM_PHASE, VIEW_PHASE, GENERIC_WIDTH, WINDOW_WIDTH, GENERIC_HEIGHT, WINDOW_HEIGHT, ALL_MODEL_MARK, DOOR_NUMBER }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum SpatialElementBoundaryLocation { Finish, Center, CoreCenter, CoreBoundary }
 public enum TransactionStatus { Uninitialized, Started, Committed, RolledBack }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue; public override int GetHashCode()=>IntegerValue;
  public static bool operator==(ElementId a,ElementId b)=>Equals(a,b); public static bool operator!=(ElementId a,ElementId b)=>!Equals(a,b); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class UV { public double U,V; public UV(double u,double v){U=u;V=v;} }
 public class BoundingBoxXYZ { public XYZ Min,Max; }
 public class Location {}
 public class LocationPoint:Location { public XYZ Point; }
 public class Category { public ElementId Id; public string Name=""; }
 public class Definition { public string Name=""; }
 public class Parameter {
  public Definition Definition=new Definition();
  public StorageType StorageType=StorageType.String;
  public bool IsReadOnly;
  public bool HasValue => Value!=null || IdValue!=null;
  public string Value;
  public ElementId IdValue;
  public string AsString()=>Value;
  public double AsDouble()=>0;
  public int AsInteger()=>0;
  public ElementId AsElementId()=>IdValue ?? ElementId.InvalidElementId;
  public bool Set(string v){Value=v;return true;}
 }
 public class Element {
  public ElementId Id; public string UniqueId=""; public virtual string Name {get;set;}="";
  public Category Category;
  public List<Parameter> Parameters=new List<Parameter>();
  public virtual Parameter get_Parameter(BuiltInParameter p)=>null;
  public Parameter LookupParameter(string name)=>null;
  public BoundingBoxXYZ get_BoundingBox(View v)=>null;
 }
 public class Level:Element {}
 public class Phase:Element {}
 public class View:Element {}
 public class ViewPlan:View { public Level GenLevel; }
 public class SpatialElementBoundaryOptions { public SpatialElementBoundaryLocation SpatialElementBoundaryLocation; }
 public class Curve { public double Length; public XYZ GetEndPoint(int i)=>new XYZ(0,0,0); public IList<XYZ> Tessellate()=>new List<XYZ>(); }
 public class BoundarySegment { public ElementId ElementId=ElementId.InvalidElementId; public ElementId LinkElementId=ElementId.InvalidElementId; public Curve GetCurve()=>null; }
 public class SpatialElement:Element {
  private readonly Parameter _name=new Parameter();
  private readonly Parameter _number=new Parameter();
  public string Number { get=>_number.Value; set=>_number.Value=value; }
  public double Area; public double Perimeter; public double Volume;
  public Location Location; public Level Level;
  public ElementId CreatedPhaseId=ElementId.InvalidElementId;
  public override string Name { get=>_name.Value+" "+Number; set=>_name.Value=value; }
  public override Parameter get_Parameter(BuiltInParameter p)=>p==BuiltInParameter.ROOM_NAME?_name:p==BuiltInParameter.ROOM_NUMBER?_number:null;
  public IList<IList<BoundarySegment>> GetBoundarySegments(SpatialElementBoundaryOptions o)=>new List<IList<BoundarySegment>>();
 }
 public class Family:Element {}
 public class FamilySymbol:Element { public Family Family; }
 public class FamilyInstance:Element {
  public FamilySymbol Symbol; public Element Host; public Location Location;
  public Room Room; public Room FromRoom; public Room ToRoom;
  public Room get_Room(Phase p)=>Room;
  public Room get_FromRoom(Phase p)=>FromRoom;
  public Room get_ToRoom(Phase p)=>ToRoom;
 }
 public class ElementMulticategoryFilter { public ElementMulticategoryFilter(ICollection<BuiltInCategory> cats){} }
 public class Creator {
  private Document Doc; public Creator(Document doc){Doc=doc;}
  public Space NewSpace(Level l, Phase p, UV pt)=>NewSpace(l, pt);
  public Space NewSpace(Level l, UV pt){var s=new Space{Id=new ElementId(501),Level=l};Doc.Items.Add(s);return s;}
 }
 public class Document {
  public List<Element> Items=new List<Element>();
  public Creator Create=>new Creator(this);
  public Element GetElement(ElementId id)=>Items.FirstOrDefault(e=>e.Id==id);
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private Document Doc; private Type Type; private BuiltInCategory? Bic;
  public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector OfClass(Type t){Type=t;return this;}
  public FilteredElementCollector OfCategory(BuiltInCategory b){Bic=b;return this;}
  public FilteredElementCollector WherePasses(ElementMulticategoryFilter f)=>this;
  public FilteredElementCollector WhereElementIsNotElementType()=>this;
  public IEnumerator<Element> GetEnumerator(){
   foreach(var e in Doc.Items){
    if(Type!=null && Type.IsInstanceOfType(e)) yield return e;
    else if(Bic==BuiltInCategory.OST_Rooms && e is Room) yield return e;
   }
  }
  IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
 }
 public class Transaction:IDisposable {
  private TransactionStatus Status;
  public Transaction(Document d,string n){}
  public TransactionStatus Start()=>Status=TransactionStatus.Started;
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack()=>Status=TransactionStatus.RolledBack;
  public TransactionStatus Commit()=>Status=TransactionStatus.Committed;
  public void Dispose(){if(HasStarted())RollBack();}
 }
}
namespace Autodesk.Revit.DB.Architecture { public class Room:SpatialElement {} }
namespace Autodesk.Revit.DB.Mechanical { public class Space:SpatialElement {} }
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; public View ActiveView; } public class UIApplication { public UIDocument ActiveUIDocument; } }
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
  var level=new Level{Id=new ElementId(1),Name="Level 1"};
  var phase=new Phase{Id=new ElementId(2),Name="New Construction"};
  var room=new Room{Id=new ElementId(100),UniqueId="r1",Level=level,Name="Office",Number="101"};
  doc.Items.Add(level);
  doc.Items.Add(phase);
  doc.Items.Add(room);
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  RvtMcp.Plugin.CommandResult result;
  switch(scenario){
   case "list_rooms":
    result=new RvtMcp.Plugin.Handlers.ListRoomsHandler().Execute(app,"{}");
    break;
   case "create_space":
    result=new RvtMcp.Plugin.Handlers.CreateSpaceHandler().Execute(app,new JObject{["x"]=1000,["y"]=2000,["level_name"]="Level 1",["name"]="Mech",["number"]="202"}.ToString());
    break;
   case "get_room_boundaries":
    result=new RvtMcp.Plugin.Handlers.GetRoomBoundariesHandler().Execute(app,new JObject{["room_id"]=100}.ToString());
    break;
   case "get_room_openings":
    result=new RvtMcp.Plugin.Handlers.GetRoomOpeningsHandler().Execute(app,new JObject{["room_id"]=100}.ToString());
    break;
   default:
    throw new ArgumentException(scenario);
  }
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data});
 }
}
""";
}
