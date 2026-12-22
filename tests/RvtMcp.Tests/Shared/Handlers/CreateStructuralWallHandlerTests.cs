using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// create_structural_wall used to ignore a wall_type_id or wall_type_name that did not resolve
/// to a WallType, silently leaving the default wall type in place. Invalid wall types and levels
/// are now refused before opening a transaction.
/// </summary>
public class CreateStructuralWallHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Structural/CreateStructuralWallHandler.cs", "src/shared/Infrastructure/ParameterWriter.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Theory]
    [InlineData("wrong_type_id", "is a FloorType ('Generic floor'), not a wall type")]
    [InlineData("missing_type_id", "wall_type_id 77 does not exist in the document.")]
    [InlineData("unknown_type_name", "Wall type 'No Such Wall' was not found.")]
    [InlineData("unknown_level_name", "Level 'Level 9' was not found. Levels: Level 1, Level 2.")]
    [InlineData("missing_level_id", "level_id 88 does not exist in the document.")]
    public void Refuses_invalid_wall_type_or_level_before_creating_anything(string scenario, string error)
    {
        var result = Probe.Value(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Contains(error, result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal(0, result.Value<int>("walls"));
    }

    [Theory]
    [InlineData("by_type_id", "Concrete Wall 200", "Level 2")]
    [InlineData("by_type_name", "Concrete Wall 200", "Level 2")]
    [InlineData("default_type", "Default wall", "Level 1")]
    public void Creates_structural_wall_with_requested_type_and_level(string scenario, string expectedType, string expectedLevel)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("walls"));
        Assert.Equal(expectedType, result.Value<string>("wallType"));
        Assert.Equal(expectedLevel, result.Value<string>("level"));
    }

    [Fact]
    public void Returns_the_stored_height_and_creates_no_wall_when_the_height_is_refused()
    {
        Assert.Equal(2700, Probe.Value("height")["data"]!.Value<double>("height_mm"));

        var refused = Probe.Value("height_refused");
        Assert.False(refused.Value<bool>("success"));
        Assert.Contains("height_mm: Revit rejected", refused.Value<string>("error"));
        Assert.Equal(0, refused.Value<int>("walls"));
    }

    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB.Structure {}
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public enum BuiltInParameter { WALL_USER_HEIGHT_PARAM }
 public class Element { public ElementId Id; public virtual string Name {get;set;} }
 public class Level:Element { public double Elevation; }
 public class ElementType:Element {}
 public class WallType:ElementType {}
 public class FloorType:ElementType {}
 public enum StorageType { None, Integer, Double, String, ElementId } public class ForgeTypeId {} public class Definition { public ForgeTypeId GetDataType() => null; }
 public class Parameter { public Wall Element; public Definition Definition; public StorageType StorageType=StorageType.Double; public bool IsReadOnly; public double D=10; public double AsDouble()=>D; public bool Set(double value){ if(Element.Document.HeightRefused)return false; D=value;return true; } }
 public class Wall:Element {
  public WallType WallType; public ElementId LevelId;
  public Document Document; public Parameter Height=new Parameter(); public Parameter get_Parameter(BuiltInParameter p){Height.Element=this;return Height;}
  public static Wall Create(Document doc,Curve line,ElementId level,bool structural){
   var w=new Wall{Document=doc,Id=new ElementId(900+doc.Walls.Count),WallType=doc.DefaultWallType,LevelId=level};doc.Walls.Add(w);return w;
  }
 }
 public class XYZ {
  public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;}
  public double DistanceTo(XYZ o)=>Math.Sqrt((X-o.X)*(X-o.X)+(Y-o.Y)*(Y-o.Y)+(Z-o.Z)*(Z-o.Z));
 }
 public class Curve {}
 public class Line:Curve { public static Line CreateBound(XYZ a,XYZ b)=>new Line(); }
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>(); public List<Wall> Walls=new List<Wall>(); public bool HeightRefused;
  public WallType DefaultWallType; public int Transactions;
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null;
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private Document Doc;private Type Type;public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector OfClass(Type type){Type=type;return this;}
  public IEnumerator<Element> GetEnumerator()=>Doc.Items.Values.Where(x=>Type.IsInstanceOfType(x)).GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
 }
 public enum TransactionStatus { Uninitialized,Started,Committed,RolledBack }
 public class Transaction:IDisposable {
  private Document Doc;private TransactionStatus Status;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Doc.Transactions++;return Status=TransactionStatus.Started;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack(){Doc.Walls.Clear();return Status=TransactionStatus.RolledBack;}
  public TransactionStatus Commit()=>Status=TransactionStatus.Committed;
  public void Dispose(){if(HasStarted())RollBack();}
 }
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
  doc.DefaultWallType=new WallType{Id=new ElementId(10),Name="Default wall"};
  doc.Items[1]=new Level{Id=new ElementId(1),Name="Level 1",Elevation=0};
  doc.Items[2]=new Level{Id=new ElementId(2),Name="Level 2",Elevation=10};
  doc.Items[10]=doc.DefaultWallType;
  doc.Items[11]=new WallType{Id=new ElementId(11),Name="Concrete Wall 200"};
  doc.Items[20]=new FloorType{Id=new ElementId(20),Name="Generic floor"};
  var request=new JObject{["start_x_mm"]=0,["start_y_mm"]=0,["end_x_mm"]=5000,["end_y_mm"]=0};
  switch(scenario){
   case "wrong_type_id": request["wall_type_id"]=20; break;
   case "missing_type_id": request["wall_type_id"]=77; break;
   case "unknown_type_name": request["wall_type_name"]="No Such Wall"; break;
   case "unknown_level_name": request["level_name"]="Level 9"; break;
   case "missing_level_id": request["level_id"]=88; break;
   case "by_type_id": request["wall_type_id"]=11; request["level_name"]="Level 2"; break;
   case "by_type_name": request["wall_type_name"]="concrete wall 200"; request["level_name"]="Level 2"; break;
   case "default_type": break;
   case "height": request["height_mm"]=2700; break;
   case "height_refused": doc.HeightRefused=true; break;
  }
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var result=new RvtMcp.Plugin.Handlers.CreateStructuralWallHandler().Execute(app,request.ToString());
  var made=doc.Walls.FirstOrDefault();
  return JsonConvert.SerializeObject(new{
   success=result.Success,error=result.Error,data=result.Data,transactions=doc.Transactions,walls=doc.Walls.Count,
   wallType=made?.WallType?.Name,level=made==null?null:doc.GetElement(made.LevelId)?.Name});
 }
}
""";
}
