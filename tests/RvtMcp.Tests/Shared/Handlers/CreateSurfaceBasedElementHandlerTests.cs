using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// create_surface_based_element used to put the floor or ceiling on the first level when the named
/// level did not exist, and to use the first floor or ceiling type when typeId was of the wrong kind.
/// Both are now refused before anything is created.
/// </summary>
public class CreateSurfaceBasedElementHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Elements/CreateSurfaceBasedElementHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Theory]
    [InlineData("unknown_level", "Level 'Level 9' was not found. Levels: Level 1, Level 2.")]
    [InlineData("floor_with_ceiling_type", "is a CeilingType ('Acoustic ceiling'), not a floor type")]
    [InlineData("ceiling_with_floor_type", "is a FloorType ('Thick floor'), not a ceiling type")]
    [InlineData("floor_with_level_id", "is a Level ('Level 1'), not a floor type")]
    [InlineData("missing_type", "typeId 77 does not exist in the document.")]
    [InlineData("unsupported_kind", "not supported. Supported: floor, ceiling")]
    public void Refuses_before_creating_anything(string scenario, string error)
    {
        var result = Probe.Value(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Contains(error, result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal(0, result.Value<int>("created"));
    }

    [Theory]
    [InlineData("floor_type", "floor", "Thick floor", "Level 2")]
    [InlineData("ceiling_type", "ceiling", "Acoustic ceiling", "Level 2")]
    [InlineData("floor_default", "floor", "Generic floor", "Level 2")]
    [InlineData("level_case", "floor", "Generic floor", "Level 2")]
    [InlineData("no_level", "floor", "Generic floor", "Level 1")]
    public void Creates_with_the_requested_type_and_level(string scenario, string kind, string type, string level)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("created"));
        Assert.Equal(kind, result.Value<string>("kind"));
        Assert.Equal(type, result.Value<string>("type"));
        Assert.Equal(level, result.Value<string>("level"));
    }

    // Doubles levels, floor/ceiling types and creation, and the transaction count only.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public enum BuiltInCategory { OST_Floors = -2000032, OST_StructuralFoundation = -2001300 }
 public class Category { public string Name; public BuiltInCategory BuiltIn; }
 public class Element { public ElementId Id; public virtual string Name {get;set;} public Category Category; }
 public class Level:Element {}
 public class ElementType:Element {}
 public class FloorType:ElementType {}
 public class CeilingType:ElementType {}
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class Curve {}
 public class Line:Curve { public static Line CreateBound(XYZ a,XYZ b)=>new Line(); }
 public class CurveLoop { public List<Curve> Curves=new List<Curve>(); public void Append(Curve c)=>Curves.Add(c); }
 public class Created:Element { public string Kind; public ElementId TypeId; public ElementId LevelId; }
 public class Floor:Created {
  public static Floor Create(Document doc,IList<CurveLoop> loops,ElementId type,ElementId level){var f=new Floor{Id=new ElementId(900),Kind="floor",TypeId=type,LevelId=level,Name="Floor"};doc.Created.Add(f);return f;}
 }
 public class Ceiling:Created {
  public static Ceiling Create(Document doc,IList<CurveLoop> loops,ElementId type,ElementId level){var c=new Ceiling{Id=new ElementId(901),Kind="ceiling",TypeId=type,LevelId=level,Name="Ceiling"};doc.Created.Add(c);return c;}
 }
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>(); public List<Created> Created=new List<Created>(); public int Transactions;
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null;
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private Document Doc;private Type Type;private BuiltInCategory? Cat;public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector OfClass(Type type){Type=type;return this;}
  public FilteredElementCollector OfCategory(BuiltInCategory cat){Cat=cat;return this;}
  public Element FirstElement()=>this.FirstOrDefault();
  public IEnumerator<Element> GetEnumerator()=>Doc.Items.Values.Where(x=>Type.IsInstanceOfType(x)&&(Cat==null||x.Category?.BuiltIn==Cat.Value)).GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
 }
 public enum TransactionStatus { Uninitialized,Started,Committed,RolledBack }
 public class Transaction:IDisposable {
  private Document Doc;private TransactionStatus Status;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Doc.Transactions++;return Status=TransactionStatus.Started;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack(){Doc.Created.Clear();return Status=TransactionStatus.RolledBack;}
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
  doc.Items[1]=new Level{Id=new ElementId(1),Name="Level 1"};
  doc.Items[2]=new Level{Id=new ElementId(2),Name="Level 2"};
  doc.Items[9]=new FloorType{Id=new ElementId(9),Name="150mm Foundation Slab",Category=new Category{Name="Structural Foundations",BuiltIn=BuiltInCategory.OST_StructuralFoundation}};
  doc.Items[10]=new FloorType{Id=new ElementId(10),Name="Generic floor",Category=new Category{Name="Floors",BuiltIn=BuiltInCategory.OST_Floors}};
  doc.Items[11]=new FloorType{Id=new ElementId(11),Name="Thick floor",Category=new Category{Name="Floors",BuiltIn=BuiltInCategory.OST_Floors}};
  doc.Items[20]=new CeilingType{Id=new ElementId(20),Name="Acoustic ceiling"};
  var points=new JArray(new JObject{["x"]=0,["y"]=0},new JObject{["x"]=6000,["y"]=0},new JObject{["x"]=6000,["y"]=4000});
  var request=new JObject{["elementType"]="floor",["points"]=points,["level"]="Level 2"};
  switch(scenario){
   case "unknown_level": request["level"]="Level 9"; break;
   case "floor_with_ceiling_type": request["typeId"]=20; break;
   case "ceiling_with_floor_type": request["elementType"]="ceiling"; request["typeId"]=11; break;
   case "floor_with_level_id": request["typeId"]=1; break;
   case "missing_type": request["typeId"]=77; break;
   case "floor_type": request["typeId"]=11; break;
   case "ceiling_type": request["elementType"]="ceiling"; request["typeId"]=20; break;
   case "level_case": request["level"]="level 2"; break;
   case "no_level": request.Remove("level"); break;
   case "unsupported_kind": request["elementType"]="roof"; break;
  }
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var result=new RvtMcp.Plugin.Handlers.CreateSurfaceBasedElementHandler().Execute(app,request.ToString());
  var made=doc.Created.FirstOrDefault();
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,transactions=doc.Transactions,created=doc.Created.Count,
   kind=made?.Kind,type=made==null?null:doc.GetElement(made.TypeId)?.Name,level=made==null?null:doc.GetElement(made.LevelId)?.Name});
 }
}
""";
}
