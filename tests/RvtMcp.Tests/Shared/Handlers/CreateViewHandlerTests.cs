using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// create_view used to fall back to the lowest-elevation level when a named floor-plan level
/// did not exist. Unknown level names and unsupported view types are now refused before opening
/// a transaction.
/// </summary>
public class CreateViewHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Views/CreateViewHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Theory]
    [InlineData("unknown_level", "Level 'Level 9' was not found. Levels: Level 2, Level 1.")]
    [InlineData("unsupported_type", "not supported. Supported: floorplan, 3d")]
    public void Refuses_before_opening_a_transaction(string scenario, string error)
    {
        var result = Probe.Value(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Contains(error, result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal(0, result.Value<int>("created"));
    }

    [Theory]
    [InlineData("named_level", "Level 2")]
    [InlineData("named_level_case", "Level 2")]
    [InlineData("omitted_level", "Level 1")]
    public void Creates_floor_plan_on_requested_or_lowest_level(string scenario, string expectedLevel)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("created"));
        Assert.Equal(expectedLevel, result.Value<string>("level"));
    }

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
 public class Element { public ElementId Id; public virtual string Name {get;set;} }
 public class Level:Element { public double Elevation; }
 public enum ViewFamily { FloorPlan, ThreeDimensional }
 public enum ViewType { FloorPlan, ThreeD }
 public class ViewFamilyType:Element { public ViewFamily ViewFamily; }
 public class View:Element { public ViewType ViewType; public ElementId LevelId; }
 public class ViewPlan:View {
  public static ViewPlan Create(Document doc, ElementId typeId, ElementId levelId){
   var v=new ViewPlan{Id=new ElementId(500),Name="Floor Plan",ViewType=ViewType.FloorPlan,LevelId=levelId};doc.Created.Add(v);return v;
  }
 }
 public class View3D:View {
  public static View3D CreateIsometric(Document doc, ElementId typeId){
   var v=new View3D{Id=new ElementId(501),Name="{3D}",ViewType=ViewType.ThreeD};doc.Created.Add(v);return v;
  }
 }
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>(); public List<View> Created=new List<View>(); public int Transactions;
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
  doc.Items[2]=new Level{Id=new ElementId(2),Name="Level 2",Elevation=10.0};
  doc.Items[1]=new Level{Id=new ElementId(1),Name="Level 1",Elevation=0.0};
  doc.Items[10]=new ViewFamilyType{Id=new ElementId(10),Name="Floor Plan",ViewFamily=ViewFamily.FloorPlan};
  doc.Items[11]=new ViewFamilyType{Id=new ElementId(11),Name="3D",ViewFamily=ViewFamily.ThreeDimensional};
  var request=new JObject{["viewType"]="floorplan",["level"]="Level 2"};
  switch(scenario){
   case "unknown_level": request["level"]="Level 9"; break;
   case "unsupported_type": request["viewType"]="section"; break;
   case "named_level_case": request["level"]="level 2"; break;
   case "omitted_level": request.Remove("level"); break;
  }
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var result=new RvtMcp.Plugin.Handlers.CreateViewHandler().Execute(app,request.ToString());
  var made=doc.Created.FirstOrDefault();
  return JsonConvert.SerializeObject(new{
   success=result.Success,error=result.Error,transactions=doc.Transactions,created=doc.Created.Count,
   level=made?.LevelId==null?null:doc.GetElement(made.LevelId)?.Name});
 }
}
""";
}
