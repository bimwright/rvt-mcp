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

public class PointBasedPlacementTests
{
    private static readonly Lazy<MethodInfo> Probe = new(Compile);

    [Theory]
    [InlineData("missing_host")]
    [InlineData("missing_host_element")]
    [InlineData("wrong_host_kind")]
    [InlineData("metadata_error")]
    [InlineData("missing_x")]
    [InlineData("nonfinite")]
    [InlineData("rotation_nan")]
    [InlineData("rotation_inf")]
    [InlineData("rotation_string")]
    [InlineData("rotation_bool")]
    [InlineData("unknown_level")]
    [InlineData("WorkPlaneBased")]
    [InlineData("TwoLevelsBased")]
    [InlineData("ViewBased")]
    [InlineData("CurveBased")]
    [InlineData("CurveBasedDetail")]
    [InlineData("CurveDrivenStructural")]
    [InlineData("Adaptive")]
    [InlineData("Invalid")]
    public void InvalidPlacementDoesNotStartTransaction(string scenario)
    {
        var result = Run(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("started"));
        Assert.Equal(0, result.Value<int>("calls"));
        Assert.False(string.IsNullOrWhiteSpace(result.Value<string>("error")));
    }

    [Theory]
    [InlineData("hosted")]
    [InlineData("unhosted")]
    [InlineData("ignored_host")]
    public void UsesCorrectOverloadAndReturnsActualPlacement(string scenario)
    {
        var result = Run(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(scenario == "hosted", result.Value<bool>("hostOverload"));
        Assert.Equal(1, result.Value<int>("committed"));
        Assert.Equal(2500, (double)result["data"]!["location_mm"]!["x"]!, 6);
        Assert.Equal(2000, (double)result["data"]!["location_mm"]!["y"]!, 6);
        Assert.Equal(900, (double)result["data"]!["location_mm"]!["z"]!, 6);
        Assert.Equal(scenario == "hosted" ? 20L : (long?)null, (long?)result["data"]!["host_id"]);
        Assert.Equal(JTokenType.Null, result["data"]!["rotation_degrees"]!.Type);
        Assert.Equal(0, (double)result["data"]!["actual_rotation_degrees"]!, 6);
        Assert.Equal(0, result.Value<int>("rotateCalls"));
        Assert.Equal(scenario == "ignored_host", result["data"]!["warning"]!.Type != JTokenType.Null);
    }

    [Theory]
    [InlineData("unhosted_rotate_null", null, 0, 0)]
    [InlineData("unhosted_rotate_36", 36.0, 36.0, 1)]
    [InlineData("unhosted_rotate_neg90", -90.0, -90.0, 1)]
    [InlineData("unhosted_rotate_0", 0.0, 0.0, 0)]
    [InlineData("unhosted_rotate_360", 360.0, 0.0, 0)]
    [InlineData("unhosted_initial15_rotate_36", 36.0, 51.0, 1)]
    [InlineData("unhosted_initial15_no_rotate", null, 15.0, 0)]
    public void OptionalRotationAppliesInSameTransactionAndReportsRequestedAndActualAngles(
        string scenario, double? expectedRequestedDegrees, double expectedActualDegrees, int expectedRotateCalls)
    {
        var result = Run(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("started"));
        Assert.Equal(1, result.Value<int>("committed"));
        Assert.Equal(0, result.Value<int>("rolledBack"));
        Assert.Equal(expectedRotateCalls, result.Value<int>("rotateCalls"));
        Assert.Equal(2500, (double)result["data"]!["location_mm"]!["x"]!, 6);
        Assert.Equal(2000, (double)result["data"]!["location_mm"]!["y"]!, 6);
        Assert.Equal(900, (double)result["data"]!["location_mm"]!["z"]!, 6);
        if (expectedRequestedDegrees.HasValue)
            Assert.Equal(expectedRequestedDegrees.Value, (double)result["data"]!["rotation_degrees"]!, 6);
        else
            Assert.Equal(JTokenType.Null, result["data"]!["rotation_degrees"]!.Type);
        Assert.Equal(expectedActualDegrees, (double)result["data"]!["actual_rotation_degrees"]!, 6);
    }

    [Theory]
    [InlineData("unhosted_rotate_rejected")]
    [InlineData("unhosted_rotate_ignored")]
    [InlineData("unhosted_rotate_moved_point")]
    [InlineData("unhosted_rotate_acquired_host")]
    public void FailedOrIgnoredRotationRollsBackPlacement(string scenario)
    {
        var result = Run(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("committed"));
        Assert.Equal(0, result.Value<int>("instances"));
        Assert.Equal(1, result.Value<int>("rolledBack"));
    }

    [Theory]
    [InlineData("null_host")]
    [InlineData("other_host")]
    [InlineData("wrong_location")]
    [InlineData("missing_location")]
    [InlineData("null_instance")]
    [InlineData("api_throw")]
    [InlineData("commit_rejected")]
    [InlineData("unhosted_level_snaps_z")]
    public void ApiFailureOrIncorrectPlacementCannotReportSuccess(string scenario)
    {
        var result = Run(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("committed"));
        Assert.Equal(0, result.Value<int>("instances"));
        Assert.Equal(1, result.Value<int>("rolledBack"));
    }

    [Fact]
    public void PlacementMissReportsActualPositionAndLevel()
    {
        var error = Run("unhosted_level_snaps_z").Value<string>("error");
        Assert.Contains("requested_mm=(2500, 2000, 900)", error);
        Assert.Contains("actual_mm=(2500, 2000, 30480)", error);
        Assert.Contains("level 'L1' elevation_mm=30480, project_elevation_mm=0", error);
    }

    [Theory]
    [InlineData("unhosted_level_relative")]
    [InlineData("unhosted_shared_level_relative")]
    [InlineData("unhosted_negative_level_relative")]
    public void LevelRelativeFamilyIsPlacedAtRequestedModelCoordinates(string scenario)
    {
        var result = Run(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("calls"));
        Assert.Equal(1, result.Value<int>("instances"));
        Assert.Equal(1, result.Value<int>("committed"));
        Assert.Equal(1L, result.Value<long>("levelId"));
        Assert.Equal(2500, (double)result["data"]!["location_mm"]!["x"]!, 6);
        Assert.Equal(2000, (double)result["data"]!["location_mm"]!["y"]!, 6);
        Assert.Equal(900, (double)result["data"]!["location_mm"]!["z"]!, 6);
    }

    [Theory]
    [InlineData("unhosted_level_relative_wrong_xy")]
    [InlineData("unhosted_level_relative_move_rejected")]
    [InlineData("unhosted_level_relative_move_ignored")]
    [InlineData("unhosted_level_relative_changed_level")]
    [InlineData("hosted_level_relative")]
    [InlineData("unhosted_wrong_level")]
    public void ConstrainedOrHostedPlacementStillRollsBack(string scenario)
    {
        var result = Run(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("committed"));
        Assert.Equal(0, result.Value<int>("instances"));
        Assert.Equal(1, result.Value<int>("rolledBack"));
    }

    private static JObject Run(string scenario) => JObject.Parse((string)Probe.Value.Invoke(null, new object[] { scenario })!);

    private static MethodInfo Compile() => CompileAt();
    private static MethodInfo CompileAt([CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", ".."));
        var source = File.ReadAllText(Path.Combine(root, "src/shared/Handlers/Elements/CreatePointBasedElementHandler.cs"));
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(JObject).Assembly.Location).Distinct().Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("PlacementProbe_" + Guid.NewGuid().ToString("N"),
            new[] { source, Doubles }.Select(s => CSharpSyntaxTree.ParseText(s)), refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var result = compilation.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("PlacementProbe")!.GetMethod("Run")!;
    }

    // API doubles inject failures at the production handler's actual creation/commit seam.
    // Live Revit fixtures separately verify real overload semantics and host/coordinate behavior.
    private const string Doubles = """
using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Autodesk.Revit.DB;
namespace Autodesk.Revit.DB {
 public enum FamilyPlacementType {OneLevelBased,OneLevelBasedHosted,TwoLevelsBased,ViewBased,WorkPlaneBased,CurveBased,CurveBasedDetail,CurveDrivenStructural,Adaptive,Invalid}
 public enum BuiltInCategory {OST_Doors=1,OST_Windows=2}
 public enum TransactionStatus {Started,Committed,RolledBack}
 public class ElementId {public long Value;public ElementId(long v){Value=v;} public static bool operator ==(ElementId a,ElementId b)=>ReferenceEquals(a,b)||(!(a is null)&&!(b is null)&&a.Value==b.Value);public static bool operator !=(ElementId a,ElementId b)=>!(a==b);public override bool Equals(object o)=>o is ElementId id&&this==id;public override int GetHashCode()=>Value.GetHashCode();}
 public class Element {public ElementId Id;public string Name="test";public Category Category;}
 public class Category {public ElementId Id=new ElementId(1);public string Name="Doors";}
 public class Wall:Element {}
 public class Level:Element {public double Elevation,ProjectElevation;}
 public class Family {public FamilyPlacementType Placement;public bool Throw;public FamilyPlacementType FamilyPlacementType {get{if(Throw)throw new Exception("metadata unavailable");return Placement;}}}
 public class FamilySymbol:Element {public Family Family;public string FamilyName="fixture";public bool IsActive;public void Activate(){IsActive=true;}}
 public class XYZ {public double X,Y,Z;public XYZ(double x,double y,double z){X=x;Y=y;Z=z;}public static XYZ BasisZ=new XYZ(0,0,1);public static XYZ operator +(XYZ a,XYZ b)=>new XYZ(a.X+b.X,a.Y+b.Y,a.Z+b.Z);public double DistanceTo(XYZ p)=>Math.Sqrt(Math.Pow(X-p.X,2)+Math.Pow(Y-p.Y,2)+Math.Pow(Z-p.Z,2));}
 public class Line {public XYZ Start,End;public static Line CreateBound(XYZ a,XYZ b)=>new Line{Start=a,End=b};}
 public class LocationPoint {public XYZ Point;public double Rotation;}
 public class FamilyInstance:Element {public Element Host;public object Location;public ElementId LevelId;}
 public class Document {
  public string Scenario;public Dictionary<long,Element> Elements=new Dictionary<long,Element>();public int Started,Committed,RolledBack,Calls,Instances,RotateCalls;public bool HostOverload;
  public Factory Create=>new Factory(this);public Element GetElement(ElementId id)=>Elements.TryGetValue(id.Value,out var e)?e:null;public void Regenerate(){}
 }
 public class Factory {
  Document d;public Factory(Document doc){d=doc;}
  public FamilyInstance NewFamilyInstance(XYZ p,FamilySymbol s,Level l,Autodesk.Revit.DB.Structure.StructuralType st)=>Make(p,s,null,l);
  public FamilyInstance NewFamilyInstance(XYZ p,FamilySymbol s,Element h,Level l,Autodesk.Revit.DB.Structure.StructuralType st){d.HostOverload=true;return Make(p,s,h,l);}
  FamilyInstance Make(XYZ p,FamilySymbol s,Element h,Level l){d.Calls++;d.Instances++;if(d.Scenario=="api_throw")throw new Exception("API threw after mutation");if(d.Scenario=="null_instance")return null;
   var placed=d.Scenario.Contains("level_relative")?new XYZ(p.X+(d.Scenario.EndsWith("wrong_xy")?1:0),p.Y,p.Z+l.ProjectElevation):p;
   var result=new FamilyInstance{Id=new ElementId(30),Category=s.Category,LevelId=d.Scenario=="unhosted_wrong_level"?new ElementId(2):l.Id,Host=d.Scenario=="null_host"?null:d.Scenario=="other_host"?new Wall{Id=new ElementId(21)}:h,Location=d.Scenario=="missing_location"?null:new LocationPoint{Point=d.Scenario=="wrong_location"?new XYZ(0,6.35/304.8,0):d.Scenario=="unhosted_level_snaps_z"?new XYZ(p.X,p.Y,100):placed,Rotation=d.Scenario.Contains("initial15")?15.0*Math.PI/180.0:0.0}};d.Elements[30]=result;return result;
  }
 }
 public static class ElementTransformUtils {
  public static void MoveElement(Document doc,ElementId id,XYZ delta){
   if(doc.Scenario.EndsWith("move_rejected"))throw new Exception("Family constraint rejected movement");
   var instance=(FamilyInstance)doc.GetElement(id);var location=(LocationPoint)instance.Location;
   if(!doc.Scenario.EndsWith("move_ignored"))location.Point=new XYZ(location.Point.X+delta.X,location.Point.Y+delta.Y,location.Point.Z+delta.Z);
   if(doc.Scenario.EndsWith("changed_level"))instance.LevelId=new ElementId(2);
  }
  public static void RotateElement(Document doc,ElementId id,Line axis,double angle){
   doc.RotateCalls++;
   if(doc.Scenario.EndsWith("rotate_rejected"))throw new Exception("Family constraint rejected rotation");
   var instance=(FamilyInstance)doc.GetElement(id);var location=(LocationPoint)instance.Location;
   if(!doc.Scenario.EndsWith("rotate_ignored"))location.Rotation+=angle;
   if(doc.Scenario.EndsWith("rotate_moved_point"))location.Point=new XYZ(location.Point.X+1,location.Point.Y,location.Point.Z);
   if(doc.Scenario.EndsWith("rotate_acquired_host"))instance.Host=new Wall{Id=new ElementId(20)};
  }
 }
 public class FilteredElementCollector:IEnumerable<Element>{Document d;Type type;public FilteredElementCollector(Document doc){d=doc;}public FilteredElementCollector OfClass(Type t){type=t;return this;}public IEnumerator<Element> GetEnumerator()=>d.Elements.Values.Where(e=>type.IsInstanceOfType(e)).GetEnumerator();IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();}
 public class Transaction:IDisposable {Document d;bool active;public Transaction(Document doc,string name){d=doc;}public void Start(){d.Started++;active=true;}public bool HasStarted()=>active;public void RollBack(){d.RolledBack++;d.Instances=0;d.Elements.Remove(30);active=false;}public TransactionStatus Commit(){if(d.Scenario=="commit_rejected"){RollBack();return TransactionStatus.RolledBack;}d.Committed++;active=false;return TransactionStatus.Committed;}public void Dispose(){if(active)RollBack();}}
}
namespace Autodesk.Revit.DB.Structure {public enum StructuralType {NonStructural}}
namespace Autodesk.Revit.UI {public class UIDocument {public Document Document;} public class UIApplication {public UIDocument ActiveUIDocument;}}
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult {public bool Success;public object Data;public string Error;public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};public static CommandResult Fail(string error)=>new CommandResult{Error=error};}
 public static class RevitCompat {public static ElementId ToElementId(long id)=>new ElementId(id);public static long GetId(ElementId id)=>id.Value;}
}
public class PlacementProbe {
 public static string Run(string scenario){
  var d=new Document{Scenario=scenario};var f=new Family{Placement=FamilyPlacementType.OneLevelBasedHosted};var s=new FamilySymbol{Id=new ElementId(10),Family=f,Category=new Category()};
  d.Elements[10]=s;d.Elements[20]=new Wall{Id=new ElementId(20)};d.Elements[1]=new Level{Id=new ElementId(1),Name="L1",Elevation=100};
  var args=new JObject{{"typeId",10},{"x",2500},{"y",2000},{"z",900},{"level","L1"},{"host_id",20}};
  if(scenario=="missing_host")args.Remove("host_id");
  if(scenario=="missing_host_element")args["host_id"]=999;
  if(scenario=="wrong_host_kind")args["host_id"]=1;
  if(scenario=="metadata_error")f.Throw=true;
  if(scenario=="unknown_level")args["level"]="unknown";
  if(scenario=="missing_x")args.Remove("x");
  if(scenario=="nonfinite")args["x"]=double.NaN;
  if(scenario=="rotation_nan")args["rotation_degrees"]=double.NaN;
  if(scenario=="rotation_inf")args["rotation_degrees"]=double.PositiveInfinity;
  if(scenario=="rotation_string")args["rotation_degrees"]="36";
  if(scenario=="rotation_bool")args["rotation_degrees"]=true;
  if(scenario=="unhosted_rotate_null")args["rotation_degrees"]=JValue.CreateNull();
  if(scenario=="unhosted_rotate_36"||scenario=="unhosted_rotate_rejected"||scenario=="unhosted_rotate_ignored"||scenario=="unhosted_rotate_moved_point"||scenario=="unhosted_rotate_acquired_host"||scenario=="unhosted_initial15_rotate_36")args["rotation_degrees"]=36;
  if(scenario=="unhosted_rotate_neg90")args["rotation_degrees"]=-90;
  if(scenario=="unhosted_rotate_0")args["rotation_degrees"]=0;
  if(scenario=="unhosted_rotate_360")args["rotation_degrees"]=360;
  if(scenario=="unhosted"||scenario=="ignored_host"||scenario.StartsWith("unhosted_")){f.Placement=FamilyPlacementType.OneLevelBased;if(scenario!="ignored_host")args.Remove("host_id");else args["host_id"]=999;}
  if(scenario.Contains("level_relative"))((Level)d.Elements[1]).ProjectElevation=100;
  if(scenario=="unhosted_shared_level_relative")((Level)d.Elements[1]).Elevation=150;
  if(scenario=="unhosted_negative_level_relative"){((Level)d.Elements[1]).Elevation=-100;((Level)d.Elements[1]).ProjectElevation=-100;}
  if(Enum.TryParse<FamilyPlacementType>(scenario,out var placement))f.Placement=placement;
  var app=new Autodesk.Revit.UI.UIApplication{ActiveUIDocument=new Autodesk.Revit.UI.UIDocument{Document=d}};
  var r=new RvtMcp.Plugin.Handlers.CreatePointBasedElementHandler().Execute(app,args.ToString());
  return JsonConvert.SerializeObject(new{success=r.Success,error=r.Error,data=r.Data,started=d.Started,committed=d.Committed,rolledBack=d.RolledBack,calls=d.Calls,rotateCalls=d.RotateCalls,instances=d.Instances,hostOverload=d.HostOverload,levelId=(d.GetElement(new ElementId(30)) as FamilyInstance)?.LevelId.Value});
 }
}
""";
}
