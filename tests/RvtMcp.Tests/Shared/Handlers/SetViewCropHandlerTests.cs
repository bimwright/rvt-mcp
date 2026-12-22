using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// set_view_crop used to read a missing or misspelled bounds key as 0, so it set a zero-size crop and
/// still reported bounds_updated. Bounds it cannot read are now refused before the transaction starts,
/// and the crop keeps its own frame and depth.
/// </summary>
public class SetViewCropHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Views/SetViewCropHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Theory]
    [InlineData("nested_shape", "unknown keys (min, max)")]
    [InlineData("misspelled_key", "unknown keys (max_y)")]
    [InlineData("missing_key", "needs numeric min_x_mm, min_y_mm, max_x_mm and max_y_mm")]
    [InlineData("string_value", "needs numeric min_x_mm, min_y_mm, max_x_mm and max_y_mm")]
    [InlineData("empty_box", "bounds is empty")]
    [InlineData("one_z", "only one of min_z_mm and max_z_mm")]
    [InlineData("bounds_and_fit", "not both")]
    [InlineData("negative_padding", "padding_mm must be a non-negative finite number")]
    [InlineData("scope_box_bounds", "Scope Box")]
    [InlineData("scope_box_fit", "Scope Box")]
    [InlineData("custom_shape_bounds", "non-rectangular edited crop boundary")]
    [InlineData("custom_shape_fit", "non-rectangular edited crop boundary")]
    public void Refuses_bounds_it_cannot_read_before_changing_anything(string scenario, string error)
    {
        var result = Probe.Value(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Contains(error, result.Value<string>("error"));
        Assert.Contains("Nothing was changed.", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.False(result.Value<bool>("cropChanged"));
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Empty_bounds_error_writes_numbers_with_a_dot_in_every_culture(string culture)
    {
        var run = Probe.Value;
        var result = Cultures.Run(culture, () => run("empty_decimal_box"));
        Assert.Contains("(x 0.5..1, y 0..2.5, z 1.5..3.5)", result.Value<string>("error"));
    }

    [Fact]
    public void Fit_with_no_bounding_box_rolls_back_instead_of_reporting_success()
    {
        var result = Probe.Value("fit_none");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("None of fit_element_ids has a bounding box", result.Value<string>("error"));
        Assert.True(result.Value<bool>("rolledBack"));
        Assert.False(result.Value<bool>("cropChanged"));
    }

    [Fact]
    public void Plan_bounds_keep_the_crop_depth()
    {
        var result = Probe.Value("plan");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("bounds_updated"));
        AssertBox(result["crop"]!, 0, 0, -1000, 10000, 5000, 3000);
        AssertModel(result["data"]!["crop_box_model_mm"]!, 0, 0, 10000, 5000);
    }

    [Fact]
    public void Rotated_plan_bounds_are_model_xy()
    {
        var result = Probe.Value("rotated_plan");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("transformKept"));
        AssertModel(result["data"]!["crop_box_model_mm"]!, 2000, 1000, 12000, 6000);
        Assert.Equal(-1000, result["crop"]!["min"]!.Value<double>("z"), 1);
        Assert.Equal(3000, result["crop"]!["max"]!.Value<double>("z"), 1);
    }

    [Fact]
    public void Section_bounds_take_z_when_given()
    {
        var result = Probe.Value("section_z");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        AssertBox(result["crop"]!, 0, 0, 500, 4000, 3000, 2500);
    }

    [Fact]
    public void Fit_maps_element_boxes_into_a_rotated_plan_frame()
    {
        var result = Probe.Value("fit_rotated");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        AssertModel(result["data"]!["crop_box_model_mm"]!, 1000, 2000, 4000, 4000);
        Assert.Equal(-1000, result["crop"]!["min"]!.Value<double>("z"), 1);
        Assert.Equal(3000, result["crop"]!["max"]!.Value<double>("z"), 1);
    }

    [Fact]
    public void Fit_on_section_keeps_section_depth_and_returns_model_z()
    {
        var result = Probe.Value("fit_section");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(-5000, result["crop"]!["min"]!.Value<double>("z"), 1);
        Assert.Equal(0, result["crop"]!["max"]!.Value<double>("z"), 1);
        var model = result["data"]!["crop_box_model_mm"]!;
        Assert.Equal(1000, model["min"]!.Value<double>("x"), 1);
        Assert.Equal(4000, model["max"]!.Value<double>("x"), 1);
        Assert.Equal(0, model["min"]!.Value<double>("z"), 1);
        Assert.Equal(3000, model["max"]!.Value<double>("z"), 1);
    }

    [Theory]
    [InlineData("scope_box_toggle_only")]
    [InlineData("custom_shape_toggle_only")]
    public void Toggle_only_still_works_when_bounds_are_locked(string scenario)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("bounds_updated"));
        Assert.False(result.Value<bool>("cropChanged"));
    }

    private static void AssertBox(JToken box, double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        Assert.Equal(minX, box["min"]!.Value<double>("x"), 1);
        Assert.Equal(minY, box["min"]!.Value<double>("y"), 1);
        Assert.Equal(minZ, box["min"]!.Value<double>("z"), 1);
        Assert.Equal(maxX, box["max"]!.Value<double>("x"), 1);
        Assert.Equal(maxY, box["max"]!.Value<double>("y"), 1);
        Assert.Equal(maxZ, box["max"]!.Value<double>("z"), 1);
    }

    private static void AssertModel(JToken box, double minX, double minY, double maxX, double maxY)
    {
        Assert.Equal(minX, box["min"]!.Value<double>("x"), 1);
        Assert.Equal(minY, box["min"]!.Value<double>("y"), 1);
        Assert.Equal(maxX, box["max"]!.Value<double>("x"), 1);
        Assert.Equal(maxY, box["max"]!.Value<double>("y"), 1);
    }

    // Doubles views with a crop box in its own frame (a rotation about Z plus an origin), element boxes and the transaction.
    private const string Seam = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public enum BuiltInParameter { VIEWER_VOLUME_OF_INTEREST_CROP }
 public class Parameter { public ElementId IdValue=ElementId.InvalidElementId; public ElementId AsElementId()=>IdValue; }
 public class ViewCropRegionShapeManager { public bool ShapeSet; }
 public class Transform {
  public double Angle; public bool IsVerticalSection; public XYZ Origin=new XYZ(0,0,0);
  public static Transform Identity=>new Transform();
  public virtual XYZ OfPoint(XYZ p){
   if(IsVerticalSection) return new XYZ(p.X+Origin.X, -p.Z+Origin.Y, p.Y+Origin.Z);
   var c=Math.Cos(Angle);var s=Math.Sin(Angle);return new XYZ(c*p.X-s*p.Y+Origin.X,s*p.X+c*p.Y+Origin.Y,p.Z+Origin.Z);
  }
  public Transform Inverse{get{
   if(IsVerticalSection) return new InverseSectionTransform{Origin=Origin};
   var c=Math.Cos(-Angle);var s=Math.Sin(-Angle);
   return new Transform{Angle=-Angle,Origin=new XYZ(-(c*Origin.X-s*Origin.Y),-(s*Origin.X+c*Origin.Y),-Origin.Z)};
  }}
 }
 public class InverseSectionTransform : Transform {
  public override XYZ OfPoint(XYZ p)=>new XYZ(p.X-Origin.X, p.Z-Origin.Z, -(p.Y-Origin.Y));
 }
 public class BoundingBoxXYZ { public XYZ Min,Max; public Transform Transform=Transform.Identity; }
 public class Element { public ElementId Id; public BoundingBoxXYZ Box; public BoundingBoxXYZ get_BoundingBox(View view)=>Box; }
 public class View:Element {
  public bool IsTemplate; public bool CropBoxActive; public bool CropBoxVisible; public int CropSets;
  public ElementId ScopeBoxId=ElementId.InvalidElementId;
  public bool HasCustomCropShape;
  private BoundingBoxXYZ crop; public BoundingBoxXYZ CropBox{get=>crop;set{crop=value;CropSets++;}}
  public void InitCrop(BoundingBoxXYZ box){crop=box;}
  public Parameter get_Parameter(BuiltInParameter p)=>p==BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP?new Parameter{IdValue=ScopeBoxId}:null;
  public ViewCropRegionShapeManager GetCropRegionShapeManager()=>new ViewCropRegionShapeManager{ShapeSet=HasCustomCropShape};
 }
 public class ViewPlan:View {}
 public class ViewSection:View {}
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>(); public int Transactions; public bool RolledBack;
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null;
 }
 public enum TransactionStatus { Uninitialized,Started,Committed,RolledBack }
 public class Transaction:IDisposable {
  private Document Doc;private TransactionStatus Status;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Doc.Transactions++;return Status=TransactionStatus.Started;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack(){Doc.RolledBack=true;return Status=TransactionStatus.RolledBack;}
  public TransactionStatus Commit()=>Status=TransactionStatus.Committed;
  public void Dispose(){if(HasStarted())RollBack();}
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; public View ActiveView; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 static XYZ Mm(double x,double y,double z)=>new XYZ(x/304.8,y/304.8,z/304.8);
 public static string Run(string scenario){
  var doc=new Document();
  View view=(scenario=="section_z"||scenario=="fit_section")?new ViewSection():new ViewPlan();
  view.Id=new ElementId(1);
  var frame=new Transform();
  if(scenario=="rotated_plan"||scenario=="fit_rotated"){frame.Angle=Math.PI/2;frame.Origin=Mm(500,500,0);}
  if(scenario=="fit_section"){frame.IsVerticalSection=true;frame.Origin=Mm(0,5000,0);}
  var original=scenario=="fit_section"
   ? new BoundingBoxXYZ{Transform=frame,Min=Mm(-50000,-50000,-5000),Max=Mm(50000,50000,0)}
   : new BoundingBoxXYZ{Transform=frame,Min=Mm(-50000,-50000,-1000),Max=Mm(50000,50000,3000)};
  view.InitCrop(original);
  if(scenario.StartsWith("scope_box_")) view.ScopeBoxId=new ElementId(99);
  if(scenario.StartsWith("custom_shape_")) view.HasCustomCropShape=true;
  doc.Items[1]=view;
  doc.Items[7]=new Element{Id=new ElementId(7),Box=new BoundingBoxXYZ{Min=Mm(1000,2000,0),Max=Mm(4000,4000,3000)}};
  doc.Items[8]=new Element{Id=new ElementId(8)};
  JObject flat(double a,double b,double c,double d)=>new JObject{["min_x_mm"]=a,["min_y_mm"]=b,["max_x_mm"]=c,["max_y_mm"]=d};
  var request=new JObject{["view_id"]=1};
  switch(scenario){
   case "nested_shape": request["bounds"]=new JObject{["min"]=new JArray(0,0,0),["max"]=new JArray(1,1,1)}; break;
   case "misspelled_key": { var b=flat(0,0,1000,1000); b.Remove("max_y_mm"); b["max_y"]=1000; request["bounds"]=b; break; }
   case "missing_key": { var b=flat(0,0,1000,1000); b.Remove("max_y_mm"); request["bounds"]=b; break; }
   case "string_value": { var b=flat(0,0,1000,1000); b["max_y_mm"]="1000"; request["bounds"]=b; break; }
   case "empty_box": request["bounds"]=flat(0,0,1000,0); break;
   case "empty_decimal_box": { var b=flat(0.5,0,1,2.5); b["min_z_mm"]=1.5; b["max_z_mm"]=3.5; request["bounds"]=b; break; }
   case "one_z": { var b=flat(0,0,1000,1000); b["min_z_mm"]=0; request["bounds"]=b; break; }
   case "bounds_and_fit": request["bounds"]=flat(0,0,1000,1000); request["fit_element_ids"]=new JArray(7); break;
   case "fit_none": request["fit_element_ids"]=new JArray(8); break;
   case "plan": request["bounds"]=flat(0,0,10000,5000); break;
   case "rotated_plan": request["bounds"]=flat(2000,1000,12000,6000); break;
   case "section_z": { var b=flat(0,0,4000,3000); b["min_z_mm"]=500; b["max_z_mm"]=2500; request["bounds"]=b; break; }
   case "fit_rotated": request["fit_element_ids"]=new JArray(7); request["padding_mm"]=0; break;
   case "fit_section": request["fit_element_ids"]=new JArray(7); request["padding_mm"]=0; break;
   case "negative_padding": request["fit_element_ids"]=new JArray(7); request["padding_mm"]=-10; break;
   case "scope_box_bounds": request["bounds"]=flat(0,0,1000,1000); break;
   case "scope_box_fit": request["fit_element_ids"]=new JArray(7); break;
   case "custom_shape_bounds": request["bounds"]=flat(0,0,1000,1000); break;
   case "custom_shape_fit": request["fit_element_ids"]=new JArray(7); break;
   case "scope_box_toggle_only": request["visible"]=false; break;
   case "custom_shape_toggle_only": request["visible"]=false; break;
  }
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc,ActiveView=view}};
  var result=new RvtMcp.Plugin.Handlers.SetViewCropHandler().Execute(app,request.ToString());
  var crop=view.CropBox;
  return JsonConvert.SerializeObject(new{
   success=result.Success,error=result.Error,data=result.Data,transactions=doc.Transactions,rolledBack=doc.RolledBack,
   cropChanged=view.CropSets>0,transformKept=ReferenceEquals(crop.Transform,frame)?1:0,
   crop=new{min=new{x=crop.Min.X*304.8,y=crop.Min.Y*304.8,z=crop.Min.Z*304.8},max=new{x=crop.Max.X*304.8,y=crop.Max.Y*304.8,z=crop.Max.Z*304.8}}});
 }
}
""";
}
