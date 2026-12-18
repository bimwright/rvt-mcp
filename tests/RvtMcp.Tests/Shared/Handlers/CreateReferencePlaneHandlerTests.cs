using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

public class CreateReferencePlaneHandlerTests
{
    private static readonly Lazy<MethodInfo> Probe = new(Compile);

    [Fact]
    public void CreatesPlaneWithBothPlaneIdAndElementId()
    {
        var result = Run("ok");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("committed"));
        Assert.Equal(77L, (long)result["data"]!["plane_id"]!);
        Assert.Equal(77L, (long)result["data"]!["elementId"]!);
        Assert.Equal("Plane_A", (string)result["data"]!["name"]!);
        Assert.Equal("Level 1", (string)result["data"]!["view"]!);
        Assert.Equal(1.0, (double)result["data"]!["normal"]!["x"]!, 9);
    }

    [Theory]
    [InlineData("active_is_sheet")]
    [InlineData("active_is_schedule")]
    [InlineData("active_is_drafting")]
    [InlineData("active_is_legend")]
    [InlineData("active_is_template")]
    public void SkipsNonModelActiveViewAndUsesModelView(string scenario)
    {
        var result = Run(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("committed"));
        Assert.Equal("Level 1", (string)result["data"]!["view"]!);
    }

    [Fact]
    public void FailsBeforeTransactionWhenOnlyNonModelViewsExist()
    {
        var result = Run("only_sheet_view");
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("started"));
        Assert.Contains("model view", result.Value<string>("error")!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("not_perpendicular")]
    [InlineData("zero_normal")]
    [InlineData("missing_name")]
    [InlineData("bad_bubble_length")]
    public void RejectsInvalidVectorsOrInputsBeforeTransaction(string scenario)
    {
        var result = Run(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("started"));
    }

    [Theory]
    [InlineData("renamed_by_revit")]
    [InlineData("wrong_normal")]
    public void RollsBackWhenRevitAltersNameOrNormal(string scenario)
    {
        var result = Run(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("committed"));
        Assert.Equal(1, result.Value<int>("rolledBack"));
    }

    private static JObject Run(string scenario) => JObject.Parse((string)Probe.Value.Invoke(null, new object[] { scenario })!);

    private static MethodInfo Compile() => CompileAt();
    private static MethodInfo CompileAt([CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", ".."));
        var source = File.ReadAllText(Path.Combine(root, "src/shared/Handlers/Organization/CreateReferencePlaneHandler.cs"));
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(JObject).Assembly.Location).Distinct().Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("RefPlaneProbe_" + Guid.NewGuid().ToString("N"),
            new[] { source, Doubles }.Select(s => CSharpSyntaxTree.ParseText(s)), refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var result = compilation.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("RefPlaneProbe")!.GetMethod("Run")!;
    }

    private const string Doubles = """
using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Autodesk.Revit.DB;
namespace Autodesk.Revit.DB {
 public enum TransactionStatus {Started,Committed,RolledBack}
 public enum ViewType {FloorPlan,CeilingPlan,EngineeringPlan,AreaPlan,Elevation,Section,Detail,ThreeD,DrawingSheet,DraftingView,Legend,Schedule}
 public class ElementId {public long Value;public ElementId(long v){Value=v;}}
 public class Element {public ElementId Id;public string Name="";}
 public class View:Element {public bool IsTemplate;public ViewType ViewType;}
 public class ViewPlan:View {}
 public class XYZ {
  public double X,Y,Z;
  public XYZ(double x,double y,double z){X=x;Y=y;Z=z;}
  public static XYZ operator +(XYZ a,XYZ b)=>new XYZ(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
  public static XYZ operator -(XYZ a,XYZ b)=>new XYZ(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
  public static XYZ operator *(XYZ a,double s)=>new XYZ(a.X*s,a.Y*s,a.Z*s);
  public double DotProduct(XYZ o)=>X*o.X+Y*o.Y+Z*o.Z;
  public XYZ CrossProduct(XYZ o)=>new XYZ(Y*o.Z-Z*o.Y,Z*o.X-X*o.Z,X*o.Y-Y*o.X);
  public double GetLength()=>Math.Sqrt(X*X+Y*Y+Z*Z);
  public XYZ Normalize(){var l=GetLength();return new XYZ(X/l,Y/l,Z/l);}
 }
 public class Plane {public XYZ Origin,Normal,XVec,YVec;}
 public class ReferencePlane:Element {public Plane P;public Plane GetPlane()=>P;}
 public class Document {
  public string Scenario;public View ActiveView;public List<Element> Elements=new List<Element>();public ReferencePlane LastPlane;public int Started,Committed,RolledBack;
  public Factory Create=>new Factory(this);public void Regenerate(){if(Scenario=="renamed_by_revit"&&LastPlane!=null)LastPlane.Name=LastPlane.Name+" (1)";}
 }
 public class Factory {
  Document d;public Factory(Document doc){d=doc;}
  public ReferencePlane NewReferencePlane(XYZ bubble,XYZ free,XYZ cut,View view){
   var lineDir=(free-bubble).Normalize();
   var n=cut.CrossProduct(lineDir).Normalize();
   if(d.Scenario=="wrong_normal")n=new XYZ(-n.X,-n.Y,-n.Z);
   var rp=new ReferencePlane{Id=new ElementId(77),P=new Plane{Origin=bubble,XVec=lineDir,YVec=n.CrossProduct(lineDir),Normal=n}};
   d.LastPlane=rp;
   return rp;
  }
 }
 public class FilteredElementCollector:IEnumerable<Element>{Document d;Type type;public FilteredElementCollector(Document doc){d=doc;}public FilteredElementCollector OfClass(Type t){type=t;return this;}public IEnumerator<Element> GetEnumerator()=>d.Elements.Where(e=>type.IsInstanceOfType(e)).GetEnumerator();IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();}
 public class Transaction:IDisposable {Document d;bool active;public Transaction(Document doc,string name){d=doc;}public void Start(){d.Started++;active=true;}public bool HasStarted()=>active;public void RollBack(){d.RolledBack++;active=false;}public TransactionStatus Commit(){d.Committed++;active=false;return TransactionStatus.Committed;}public void Dispose(){if(active)RollBack();}}
}
namespace Autodesk.Revit.UI {public class UIDocument {public Document Document;} public class UIApplication {public UIDocument ActiveUIDocument;}}
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult {public bool Success;public object Data;public string Error;public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};public static CommandResult Fail(string error)=>new CommandResult{Error=error};}
 public static class RevitCompat {public static long GetId(ElementId id)=>id.Value;}
}
public class RefPlaneProbe {
 public static string Run(string scenario){
  var d=new Document{Scenario=scenario};
  var plan=new ViewPlan{Id=new ElementId(1),Name="Level 1",ViewType=ViewType.FloorPlan};
  var sheet=new View{Id=new ElementId(2),Name="A101",ViewType=ViewType.DrawingSheet};
  var sched=new View{Id=new ElementId(3),Name="Door Schedule",ViewType=ViewType.Schedule};
  var draft=new View{Id=new ElementId(4),Name="Detail",ViewType=ViewType.DraftingView};
  var legend=new View{Id=new ElementId(5),Name="Legend 1",ViewType=ViewType.Legend};
  var tpl=new ViewPlan{Id=new ElementId(6),Name="Template",ViewType=ViewType.FloorPlan,IsTemplate=true};
  d.Elements.AddRange(new Element[]{sheet,sched,draft,legend,tpl});
  if(scenario!="only_sheet_view")d.Elements.Add(plan);
  d.ActiveView=scenario=="active_is_sheet"||scenario=="only_sheet_view"?sheet:scenario=="active_is_schedule"?sched:scenario=="active_is_drafting"?draft:scenario=="active_is_legend"?legend:scenario=="active_is_template"?tpl:(View)plan;
  var args=new JObject{
   {"name","Plane_A"},
   {"origin",new JObject{{"x",0},{"y",0},{"z",0}}},
   {"x_direction",new JObject{{"x",0},{"y",1},{"z",0}}},
   {"normal",new JObject{{"x",1},{"y",0},{"z",0}}},
   {"bubble_length_mm",2000}
  };
  if(scenario=="not_perpendicular")args["x_direction"]=new JObject{{"x",1},{"y",1},{"z",0}};
  if(scenario=="zero_normal")args["normal"]=new JObject{{"x",0},{"y",0},{"z",0}};
  if(scenario=="missing_name")args["name"]=" ";
  if(scenario=="bad_bubble_length")args["bubble_length_mm"]=-10;
  var app=new Autodesk.Revit.UI.UIApplication{ActiveUIDocument=new Autodesk.Revit.UI.UIDocument{Document=d}};
  var r=new RvtMcp.Plugin.Handlers.CreateReferencePlaneHandler().Execute(app,args.ToString());
  if(scenario=="renamed_by_revit"&&r.Success)throw new Exception("Expected failure when renamed");
  return JsonConvert.SerializeObject(new{success=r.Success,error=r.Error,data=r.Data,started=d.Started,committed=d.Committed,rolledBack=d.RolledBack});
 }
}
""";
}
