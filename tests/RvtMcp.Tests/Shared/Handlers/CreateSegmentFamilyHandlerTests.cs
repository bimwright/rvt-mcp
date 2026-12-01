using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Isolated handler seam for CreateSegmentFamilyHandler: verifies control flow, origin-plane
/// selection/pinning/fallback, alignment locking and segment checks, half-angle reference pairing,
/// current ModelCurve reference acquisition, cylindrical-face/arc symmetry read-back, and rollback/cleanup without a Revit process.
/// This seam does not run Revit's native sketch solver and does not replace hosted Revit 2027 flex acceptance.
/// </summary>
public sealed class CreateSegmentFamilyHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Families/CreateSegmentFamilyHandler.cs", "src/shared/Handlers/Families/SegmentFamilyInput.cs",
            "src/shared/Handlers/Families/ParametricFamilyInput.cs", "src/shared/Infrastructure/RevitCompat.cs",
            "src/shared/Infrastructure/McpDocument.cs", "src/shared/Handlers/Documents/OpenModelLocalPolicy.cs" },
        symbols: new[] { "REVIT2027", "REVIT2024_OR_GREATER", "REVIT2027_OR_GREATER" }));

    [Fact]
    public void Work_plane_based_family_is_marked_and_read_back()
    {
        var r = Probe.Value("work_plane_based");
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        var d = r["data"]!;
        Assert.Equal("WorkPlaneBased", d.Value<string>("placement_type"));
        Assert.True(d.Value<bool>("work_plane_based"));
        Assert.Equal(0, d.Value<int>("always_vertical"));
    }

    [Fact]
    public void Creates_arc_extrusion_with_four_driving_parameters_and_real_native_counts()
    {
        var r = Probe.Value("success");
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        var d = r["data"]!;
        Assert.Equal("arc_extrusion", d.Value<string>("geometry_kind"));
        Assert.True(d.Value<bool>("native_editable"));
        Assert.Equal(4, d["parameters"]!.Count());
        Assert.All(d["parameters"]!, p => Assert.True(p!.Value<bool>("associated")));
        Assert.Equal("deg", d["parameters"]![3]!.Value<string>("unit"));
        Assert.Equal(14000, d["parameters"]![0]!.Value<double>("value_mm"));
        Assert.Null(d["parameters"]![0]!.Value<double?>("value_deg"));
        Assert.Equal(36, d["parameters"]![3]!.Value<double>("value_deg"));
        Assert.Null(d["parameters"]![3]!.Value<double?>("value_mm"));
        Assert.Contains("OuterRadius formula", d["parameters"]![0]!.Value<string>("driving_path"));
        Assert.Contains("InnerRadius formula", d["parameters"]![1]!.Value<string>("driving_path"));
        Assert.Equal(14000, d["parameters"]![0]!.Value<double>("value"));
        Assert.Equal(600, d["parameters"]![1]!.Value<double>("value"));
        Assert.Equal(2000, d["parameters"]![2]!.Value<double>("value"));
        Assert.Equal(36, d["parameters"]![3]!.Value<double>("value"));
        Assert.Equal(1, d["geometry"]!.Value<int>("solid_count"));
        Assert.Equal(2, d["geometry"]!.Value<int>("reference_arc_count"));
        Assert.Equal(2, d["geometry"]!.Value<int>("radial_reference_count"));
        Assert.Equal("opposed_directed_horizontal_half_angle_labels", d["geometry"]!.Value<string>("orientation_constraint"));
        Assert.Equal(4, d["geometry"]!.Value<int>("labelled_dimension_count"));
        Assert.Equal(2, r["data"]!["geometry"]!.Value<int>("profile_alignment_count"));
        Assert.Equal(2, d["geometry"]!.Value<int>("cylindrical_face_count"));
        Assert.True(d["geometry"]!.Value<bool>("dimensions_match"));
        Assert.True(d["geometry"]!.Value<bool>("volume_matches"));
        Assert.Equal(4, r.Value<int>("transaction_commits"));
        Assert.Equal(4, r.Value<int>("origin_alignments"));
        Assert.Equal(4, r.Value<int>("locked_origin_alignments"));
        Assert.Equal(2, r.Value<int>("locked_profile_alignments"));
        var flex = d["geometry"]!["native_flex"]!;
        Assert.Equal(72, flex.Value<double>("angle_probe_deg"), 6);
        Assert.Equal(14700, flex.Value<double>("diameter_probe_mm"), 6);
        Assert.True(flex.Value<bool>("restored"));
        Assert.InRange(flex.Value<double>("angle_probe_volume_mm3"), flex.Value<double>("angle_probe_expected_volume_mm3") * 0.995, flex.Value<double>("angle_probe_expected_volume_mm3") * 1.005);
        Assert.InRange(flex.Value<double>("diameter_probe_volume_mm3"), flex.Value<double>("diameter_probe_expected_volume_mm3") * 0.995, flex.Value<double>("diameter_probe_expected_volume_mm3") * 1.005);
        Assert.Equal(4, r.Value<int>("profile_curves"));
        Assert.Equal(2, r.Value<int>("profile_arcs"));
        Assert.Equal(2, r.Value<int>("profile_lines"));
        Assert.Equal(7000, r.Value<double>("outer_radius_mm"), 5);
        Assert.Equal(6400, r.Value<double>("inner_radius_mm"), 6);
        Assert.Equal(1, r.Value<int>("document_closes"));
        Assert.Empty(r["temporary_files"]!);
    }

    [Theory]
    [InlineData("flex_outer_diameter", "OuterDiameter")]
    [InlineData("flex_thickness", "Thickness")]
    [InlineData("flex_segment_angle", "SegmentAngle")]
    [InlineData("flex_ring_width", "RingWidth")]
    public void Parameter_flex_changes_native_stub_geometry_via_labels_or_extrusion_association(string scenario, string changed)
    {
        var r = Probe.Value(scenario);
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        Assert.True(r.Value<bool>("flex_applied"), scenario);
        Assert.Contains(changed, r.Value<string>("flex_changed_parameter"));
        Assert.True(r.Value<bool>("flex_geometry_changed"), "Changing " + changed + " must change analytic stub geometry.");
        Assert.Equal(4, r["data"]!["geometry"]!.Value<int>("labelled_dimension_count"));
        Assert.Equal(2, r["data"]!["geometry"]!.Value<int>("profile_alignment_count"));
        Assert.True(r["data"]!["geometry"]!.Value<bool>("dimensions_match"));
        Assert.Empty(r["temporary_files"]!);
    }

    [Theory]
    [InlineData("invalid_thickness", "thickness_mm")]
    [InlineData("invalid_angle", "segment_angle_deg")]
    [InlineData("template_failure", "bad template")]
    [InlineData("save_failure", "native save refused")]
    [InlineData("existing_formula", "incompatible or already-used")]
    public void Failure_path_does_not_leave_requested_output_or_temporary_file(string scenario, string error)
    {
        var r = Probe.Value(scenario);
        Assert.False(r.Value<bool>("success"));
        Assert.Contains(error, r.Value<string>("error"));
        Assert.False(r.Value<bool>("output_exists"));
        Assert.Empty(r["temporary_files"]!);
        Assert.Equal(scenario == "invalid_thickness" || scenario == "invalid_angle" ? 0 : 1, r.Value<int>("document_opens"));
        if (scenario != "invalid_thickness" && scenario != "invalid_angle" && scenario != "template_failure")
            Assert.Contains("closed without saving", r.Value<string>("error"));
    }

    [Fact]
    public void Profile_constraints_use_fresh_model_curve_references_and_lock_radial_edges()
    {
        var r = Probe.Value("success");
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        Assert.True(r.Value<int>("sketch_reference_queries") >= 6);
        Assert.Equal(4, r.Value<int>("locked_origin_alignments"));
        Assert.Equal(2, r.Value<int>("profile_alignments"));
        Assert.Equal(2, r.Value<int>("locked_profile_alignments"));
        Assert.True(r.Value<bool>("all_profile_references_current"));
        Assert.True(r.Value<bool>("all_radial_references_current"));
    }

    [Fact]
    public void Existing_output_is_rejected_before_opening_a_family()
    {
        var r = Probe.Value("existing_output");
        Assert.False(r.Value<bool>("success"));
        Assert.Contains("already exists", r.Value<string>("error"));
        Assert.Equal(0, r.Value<int>("document_opens"));
    }

    [Fact]
    public void Curve_endpoint_reference_rejects_arc_center_index_like_native_revit()
    {
        var r = Probe.Value("endpoint_reference_contract");
        Assert.True(r.Value<bool>("start_and_end_accepted"));
        Assert.Equal("index", r.Value<string>("invalid_index_parameter"));
        Assert.Contains("0 or 1", r.Value<string>("invalid_index_error"));
    }

    [Fact]
    public void Angle_round_trip_preserves_origin_and_orientation_with_native_skeleton_locks()
    {
        var r = Probe.Value("flex_segment_angle_round_trip");
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        Assert.Equal(36, r.Value<double>("original_angle_deg"), 10);
        Assert.Equal(45, r.Value<double>("expanded_angle_deg"), 10);
        Assert.Equal(36, r.Value<double>("restored_angle_deg"), 10);
        Assert.True(r.Value<bool>("origin_stable"), "Origin endpoint locks must hold the sector centre at (0,0).");
        Assert.True(r.Value<bool>("orientation_stable"), "The native horizontal-reference angle constraint must prevent rigid rotation.");
        Assert.False(r.Value<bool>("orientation_changed_at_45"), "45° must resize the sector without rotating its bisector.");
        Assert.Equal(0, r.Value<double>("bbox_restore_delta_mm"), 3);
        Assert.Equal(0, r.Value<double>("centre_restore_delta_mm"), 6);
        Assert.Equal(0, r.Value<double>("apex_restore_delta_mm"), 6);
        Assert.Equal(4, r.Value<int>("origin_locks"));
        Assert.Equal(4, r.Value<int>("locked_origin_dimensions"));
        Assert.Equal(2, r.Value<int>("locked_profile_alignments"));
        Assert.Equal(4, r.Value<int>("bisector_references"));
        Assert.Equal(2, r.Value<int>("angular_dimension_count"));
        Assert.Equal(0, r.Value<int>("segment_angle_label_count"));
        Assert.Equal(2, r.Value<int>("half_angle_label_count"));
    }

    [Theory]
    [InlineData("unconstrained_origin")]
    [InlineData("unconstrained_bisector")]
    public void Round_trip_regression_detects_rotation_when_native_constraint_is_missing(string scenario)
    {
        var r = Probe.Value(scenario);
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        Assert.True(r.Value<bool>("rotation_detected"));
        Assert.True(r.Value<double>("bbox_restore_delta_mm") > 0);
        Assert.True(r.Value<double>("apex_restore_delta_mm") > 0);
    }

    [Fact]
    public void Closed_document_releases_native_save_lock_before_non_overwriting_move()
    {
        var r = Probe.Value("success");
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        Assert.True(r.Value<bool>("save_lock_released_on_close"));
        Assert.False(r.Value<bool>("temporary_path_exists_after_move"));
    }

    [Fact]
    public void Fallback_origin_planes_are_created_and_pinned_when_template_has_none()
    {
        var r = Probe.Value("no_template_origin_planes");
        Assert.True(r.Value<bool>("success"), r.Value<string>("error"));
        Assert.Equal(2, r.Value<int>("created_origin_planes"));
        Assert.True(r.Value<bool>("all_origin_planes_pinned"));
        Assert.Equal(4, r.Value<int>("locked_origin_alignments"));
    }

    [Theory]
    [InlineData("alignment_refuses_lock", "Alignment was not locked for reference-line origin horizontal")]
    [InlineData("alignment_multi_segment", "unexpected multi-segment dimension for reference-line origin horizontal")]
    [InlineData("null_endpoint_reference", "did not expose an origin endpoint reference")]
    [InlineData("duplicate_radial_half_angle", "two distinct radial reference lines")]
    [InlineData("missing_horizontal_half_angle", "shared horizontal origin plane")]
    [InlineData("drifted_cylindrical_origin", "cylindrical face origin or axis drifted")]
    public void Constraint_and_readback_guards_reject_invalid_states_without_leaving_files(string scenario, string expectedError)
    {
        var r = Probe.Value(scenario);
        Assert.False(r.Value<bool>("success"));
        Assert.Contains(expectedError, r.Value<string>("error"));
        Assert.False(r.Value<bool>("output_exists"));
        Assert.Empty(r["temporary_files"]!);
        Assert.Equal(1, r.Value<int>("document_closes"));
    }

    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.Creation { public class FamilyItemFactory { public Autodesk.Revit.DB.Document Document;
 public Autodesk.Revit.DB.ModelCurve NewModelCurve(Autodesk.Revit.DB.Curve c,Autodesk.Revit.DB.SketchPlane p){var m=new Autodesk.Revit.DB.ModelCurve(Document,c);Document.Items.Add(m);Document.References.Add(m);return m;}
 public Autodesk.Revit.DB.Dimension NewRadialDimension(Autodesk.Revit.DB.View v,Autodesk.Revit.DB.Reference r,Autodesk.Revit.DB.XYZ p){if(Document.Extrusion.Sketch.TrackReferences&&!Document.Extrusion.Sketch.RadialReferences().Any(x=>x.Curve==r.Curve&&x.ElementId.Value==r.ElementId.Value))throw new ArgumentException("Stale radial sketch reference.");var d=new Autodesk.Revit.DB.Dimension(Document,"radial",r);Document.Items.Add(d);return d;}
 public Autodesk.Revit.DB.Dimension NewAngularDimension(Autodesk.Revit.DB.View v,Autodesk.Revit.DB.Arc a,Autodesk.Revit.DB.Reference r1,Autodesk.Revit.DB.Reference r2){if(Autodesk.Revit.DB.Document.Scenario=="duplicate_radial_half_angle"&&Document.Items.OfType<Autodesk.Revit.DB.Dimension>().Any(x=>x.Kind=="angular")){r2=Document.References[0].GeometryCurve.Reference;}if(Autodesk.Revit.DB.Document.Scenario=="missing_horizontal_half_angle"&&Document.Items.OfType<Autodesk.Revit.DB.Dimension>().Any(x=>x.Kind=="angular")){r1=Document.References[0].GeometryCurve.Reference;}var d=new Autodesk.Revit.DB.Dimension(Document,"angular",r1){Second=r2,ReferenceCount=2};Document.Items.Add(d);return d;}
 public Autodesk.Revit.DB.Dimension NewDimension(Autodesk.Revit.DB.View v,Autodesk.Revit.DB.Line l,Autodesk.Revit.DB.ReferenceArray r){if(r.Size!=2||r.Items[0].Plane==null||r.Items[1].Curve==null)throw new ArgumentException("Expected one plane and one endpoint reference.");var d=new Autodesk.Revit.DB.Dimension(Document,"origin_dimension",r.Items[0]){Second=r.Items[1],ReferenceCount=2,Value=0};Document.Items.Add(d);return d;}
 public Autodesk.Revit.DB.Dimension NewAlignment(Autodesk.Revit.DB.View v,Autodesk.Revit.DB.Reference a,Autodesk.Revit.DB.Reference b){var kind=a.Plane!=null&&b.Curve!=null&&Document.Extrusion!=null&&Document.Extrusion.Sketch.Owns(b)?"centre_alignment":a.Plane!=null?"origin_alignment":"profile_alignment";var segs=Autodesk.Revit.DB.Document.Scenario=="alignment_multi_segment"?2:0;var refuse=Autodesk.Revit.DB.Document.Scenario=="alignment_refuses_lock";var d=new Autodesk.Revit.DB.Dimension(Document,kind,a){Second=b,ReferenceCount=2,NumberOfSegments=segs,RefuseLock=refuse};Document.Items.Add(d);return d;}
 public Autodesk.Revit.DB.ReferencePlane NewReferencePlane(Autodesk.Revit.DB.XYZ a,Autodesk.Revit.DB.XYZ b,Autodesk.Revit.DB.XYZ c,Autodesk.Revit.DB.View v){var n=Math.Abs(b.Y-a.Y)<1e-6?Autodesk.Revit.DB.XYZ.BasisY:Autodesk.Revit.DB.XYZ.BasisX;var p=new Autodesk.Revit.DB.ReferencePlane(Document,"",n,a,b);Document.CreatedOriginPlanes++;Document.Items.Add(p);return p;}
 public Autodesk.Revit.DB.Extrusion NewExtrusion(bool solid,Autodesk.Revit.DB.CurveArrArray loops,Autodesk.Revit.DB.SketchPlane p,double h){var e=new Autodesk.Revit.DB.Extrusion(Document,loops,h);Document.Items.Add(e);Document.Extrusion=e;return e;} } }
namespace Autodesk.Revit.DB {
 public enum TransactionStatus { Started,Committed,RolledBack } public enum ViewType { FloorPlan } public enum BuiltInParameter { EXTRUSION_END_PARAM,FAMILY_WORK_PLANE_BASED,FAMILY_ALWAYS_VERTICAL } public enum StorageType { Double,String }
 public enum FamilyPlacementType { Invalid,OneLevelBased,OneLevelBasedHosted,TwoLevelsBased,ViewBased,WorkPlaneBased,CurveBased,CurveBasedDetail,CurveDrivenStructural,Adaptive }
 public class ElementId { public long Value; public ElementId(long id){Value=id;} }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} public static XYZ BasisX=new XYZ(1,0,0);public static XYZ BasisY=new XYZ(0,1,0);public static XYZ BasisZ=new XYZ(0,0,1);
  public double DistanceTo(XYZ p)=>Math.Sqrt((X-p.X)*(X-p.X)+(Y-p.Y)*(Y-p.Y)+(Z-p.Z)*(Z-p.Z)); public static XYZ operator -(XYZ a,XYZ b)=>new XYZ(a.X-b.X,a.Y-b.Y,a.Z-b.Z); public static XYZ operator +(XYZ a,XYZ b)=>new XYZ(a.X+b.X,a.Y+b.Y,a.Z+b.Z); }
 public class IntersectionResult { public XYZ XYZPoint; }
 public class Reference { public Curve Curve; public string Plane; public ElementId ElementId; public Reference(Curve c,ElementId id=null){Curve=c;ElementId=id??c?.OwnerId;}public Reference(string plane,ElementId id=null){Plane=plane;ElementId=id;} } public class ReferenceArray:IEnumerable<Reference> { public List<Reference> Items=new List<Reference>();public int Size=>Items.Count;public void Append(Reference r){Items.Add(r);}public Reference get_Item(int i)=>Items[i];public IEnumerator<Reference> GetEnumerator()=>Items.GetEnumerator();IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
 public abstract class Curve { public Document Document; public ElementId OwnerId; public XYZ Start,End; public string Kind; public double Radius; public XYZ Center; public double HalfAngle; public Reference Reference=>new Reference(this,OwnerId);
  public XYZ GetEndPoint(int i)=>i==0?Start:End; public Reference GetEndPointReference(int i){if(i!=0&&i!=1)throw new ArgumentOutOfRangeException("index","Value must be either 0 or 1.");if(Document.Scenario=="null_endpoint_reference")return null;return new Reference(this,OwnerId);} public double Length=>Kind=="line"?Start.DistanceTo(End):Radius*2*HalfAngle;
  public IntersectionResult Project(XYZ p){var d=End-Start;var l=Math.Sqrt(d.X*d.X+d.Y*d.Y+d.Z*d.Z);var n=new XYZ(d.X/l,d.Y/l,d.Z/l);var q=new XYZ(Start.X+n.X*((p.X-Start.X)*n.X+(p.Y-Start.Y)*n.Y+(p.Z-Start.Z)*n.Z),Start.Y+n.Y*((p.X-Start.X)*n.X+(p.Y-Start.Y)*n.Y+(p.Z-Start.Z)*n.Z),Start.Z+n.Z*((p.X-Start.X)*n.X+(p.Y-Start.Y)*n.Y+(p.Z-Start.Z)*n.Z));return new IntersectionResult{XYZPoint=q};}
  public XYZ Evaluate(double t,bool normalized){if(Kind=="line")return new XYZ(Start.X+(End.X-Start.X)*t,Start.Y+(End.Y-Start.Y)*t,Start.Z);var a0=Math.Atan2(Start.Y-Center.Y,Start.X-Center.X);var a1=Math.Atan2(End.Y-Center.Y,End.X-Center.X);var a=a0+(a1-a0)*t;return new XYZ(Center.X+Radius*Math.Cos(a),Center.Y+Radius*Math.Sin(a),Start.Z);} }
 public class Arc:Curve { public static Arc Create(XYZ center,double radius,double start,double end,XYZ x,XYZ y){var h=(end-start)/2;return new Arc{Center=center,Radius=radius,HalfAngle=h,Kind="arc",Start=P(radius,-h,center.Z),End=P(radius,h,center.Z)};}
  public static Arc Create(XYZ p1,XYZ p2,XYZ mid){var r=mid.X;return new Arc{Center=new XYZ(0,0,p1.Z),Radius=r,HalfAngle=Math.Atan2(p2.Y,p2.X),Kind="arc",Start=p1,End=p2};} public static XYZ P(double r,double a,double z)=>new XYZ(r*Math.Cos(a),r*Math.Sin(a),z); }
 public class Line:Curve { public static Line CreateBound(XYZ a,XYZ b)=>new Line{Start=a,End=b,Kind="line"}; }
 public class CurveArray:IEnumerable<Curve> { public List<Curve> Items=new List<Curve>();public void Append(Curve c){Items.Add(c);}public IEnumerator<Curve> GetEnumerator()=>Items.GetEnumerator();IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
 public class CurveArrArray { public List<CurveArray> Items=new List<CurveArray>();public void Append(CurveArray a){Items.Add(a);} }
 public class SketchPlane { public static SketchPlane Create(Document d,ElementId id)=>new SketchPlane(); }
 public class Element { public ElementId Id;public Document Document;public string Name;public Element(Document d){Document=d;Id=new ElementId(d.NextId++);} }
 public class ModelCurve:Element { public Curve GeometryCurve;public bool IsReferenceLine;public Reference CenterPointReference{get{if(GeometryCurve.Kind!="arc")return null;if(Document.Scenario=="null_centre_reference")return null;return new Reference(GeometryCurve,Id);}}public ModelCurve(Document d,Curve c):base(d){GeometryCurve=c;c.Document=d;c.OwnerId=Id;}public void ChangeToReferenceLine(){IsReferenceLine=true;} }
 public class ReferencePlane:Element { public bool Pinned;public XYZ Normal,BubbleEnd,FreeEnd;public ReferencePlane(Document d,string n,XYZ normal=null,XYZ bubbleEnd=null,XYZ freeEnd=null):base(d){Name=n;Normal=normal;BubbleEnd=bubbleEnd??new XYZ(0,0,0);FreeEnd=freeEnd??new XYZ(0,0,0);}public Reference GetReference()=>new Reference(Name,Id); }
 public class View:Element { public View(Document d):base(d){} } public class ViewPlan:View { public bool IsTemplate;public ViewType ViewType=ViewType.FloorPlan;public Level GenLevel;public ViewPlan(Document d):base(d){} }
 public class Level:Element { public double Elevation;public Level(Document d):base(d){} }
 public class ForgeTypeId { public string TypeId;public ForgeTypeId(string id){TypeId=id;}public bool NameEquals(ForgeTypeId o)=>TypeId==o?.TypeId; }
 public static class SpecTypeId { public static ForgeTypeId Length=new ForgeTypeId("length"),Angle=new ForgeTypeId("angle"); } public static class GroupTypeId { public static object Geometry=new object(); }
 public class Definition { public string Name;public ForgeTypeId Spec;public ForgeTypeId GetDataType()=>Spec; } public class ParameterSet { public int Size; }
 public class FamilyParameter:Element { public Definition Definition;public double Value;public bool IsInstance,IsReporting;public StorageType StorageType=StorageType.Double;public string Formula;public ParameterSet AssociatedParameters=new ParameterSet();public FamilyParameter(Document d,string n,ForgeTypeId s):base(d){Definition=new Definition{Name=n,Spec=s};} }
 public class Parameter { public bool IsReadOnly;public Definition Definition;public int Value;public Action<int> OnSet;public int AsInteger()=>Value;public void Set(int v){if(IsReadOnly)throw new InvalidOperationException("read-only parameter");Value=v;OnSet?.Invoke(v);} }
 public class Family { public Document Document;public FamilyPlacementType Placement=FamilyPlacementType.OneLevelBased;public Parameter WorkPlane=new Parameter(),AlwaysVertical=new Parameter{Value=1};
  public Family(Document d){Document=d;WorkPlane.OnSet=v=>{if(v==1)Placement=FamilyPlacementType.WorkPlaneBased;};}
  public FamilyPlacementType FamilyPlacementType=>Placement;
  public Parameter get_Parameter(BuiltInParameter p){switch(p){case BuiltInParameter.FAMILY_WORK_PLANE_BASED:return WorkPlane;case BuiltInParameter.FAMILY_ALWAYS_VERTICAL:return AlwaysVertical;default:return null;}} }
 public class FamilyType { public string Name;public FamilyType(string n){Name=n;}public double? AsDouble(FamilyParameter p)=>p.Value; }
 public class FamilyTypeSet:IEnumerable<FamilyType> { public List<FamilyType> Items=new List<FamilyType>();public IEnumerator<FamilyType> GetEnumerator()=>Items.GetEnumerator();IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
 public class FamilyManager { public Document Document;public FamilyType CurrentType;public FamilyTypeSet Types=new FamilyTypeSet();public List<FamilyParameter> Parameters=new List<FamilyParameter>();public FamilyManager(Document d){Document=d;}
  public FamilyParameter[] GetParameters()=>Parameters.ToArray();public FamilyParameter AddParameter(string n,object g,ForgeTypeId s,bool i){var p=new FamilyParameter(Document,n,s);Parameters.Add(p);return p;}
  public FamilyType NewType(string n){CurrentType=new FamilyType(n);Types.Items.Add(CurrentType);return CurrentType;}public void Set(FamilyParameter p,double v){p.Value=v;}
  public void SetFormula(FamilyParameter p,string f){p.Formula=f;}
  public void AssociateElementParameterToFamilyParameter(Parameter p,FamilyParameter f){p.Definition=f.Definition;f.AssociatedParameters.Size++;}
  public FamilyParameter GetAssociatedFamilyParameter(Parameter p)=>p.Definition==null?null:Parameters.SingleOrDefault(x=>x.Definition.Name==p.Definition.Name); }
 public class Dimension:Element { public string Kind;public Reference Ref,Second;public FamilyParameter FamilyLabel;private bool _locked;public bool RefuseLock;public bool IsLocked{get=>_locked;set{if(!RefuseLock)_locked=value;}}public int NumberOfSegments;public int ReferenceCount=1;public double? Value;public ReferenceArray References=>new ReferenceArray{Items=Second==null?new List<Reference>{Ref}:new List<Reference>{Ref,Second}};public Dimension(Document d,string k,Reference r):base(d){Kind=k;Ref=r;} }
 public class Face { }
 public class CylindricalFace:Face { public XYZ Origin,Axis; }
 public class FaceArray:IEnumerable { public List<Face> Items=new List<Face>();public IEnumerator GetEnumerator()=>Items.GetEnumerator(); }
 public class Solid:GeometryObject { public bool IsElementGeometry=true;public double Volume=1;public FaceArray Faces=new FaceArray(); } public class GeometryObject { }
 public class GeometryElement:IEnumerable<GeometryObject> { private Solid _solid; public GeometryElement(Solid s){_solid=s;}public GeometryElement():this(new Solid()){}public IEnumerator<GeometryObject> GetEnumerator(){yield return _solid;}IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
 public class Options { } public class BoundingBoxXYZ { public XYZ Min,Max; }
 public class Sketch { public List<ElementId> Ids=new List<ElementId>();public Document Document;public int ReferenceQueries;public bool TrackReferences;private List<Reference> _radialReferences;public IEnumerable<ElementId> GetAllElements(){if(TrackReferences){ReferenceQueries++;_radialReferences=Ids.Select(id=>(Reference)((ModelCurve)Document.GetElement(id)).GeometryCurve.Reference).Where(r=>r.Curve.Kind=="arc").ToList();}return Ids.ToArray();}public IEnumerable<Reference> RadialReferences()=>_radialReferences??Enumerable.Empty<Reference>();public bool Owns(Reference r)=>r.ElementId!=null&&Ids.Any(id=>id.Value==r.ElementId.Value); }
 public class Extrusion:Element { public CurveArrArray Loops;public double Height;public Sketch Sketch;private Parameter End=new Parameter();public Extrusion(Document d,CurveArrArray loops,double h):base(d){Loops=loops;Height=h;Sketch=new Sketch{Document=d,TrackReferences=true};foreach(var c in loops.Items[0].Items){c.Document=d;var m=new ModelCurve(d,c);d.Items.Add(m);Sketch.Ids.Add(m.Id);}}
  public Parameter get_Parameter(BuiltInParameter p)=>End;public GeometryElement get_Geometry(Options o){var curves=Sketch.GetAllElements().Select(id=>((ModelCurve)Document.GetElement(id)).GeometryCurve).ToList();var arcs=curves.OfType<Arc>().ToList();if(arcs.Count==0)return new GeometryElement();var outer=arcs.OrderByDescending(a=>a.Radius).First();var inner=arcs.OrderBy(a=>a.Radius).First();var sweep=2*outer.HalfAngle;var areaFt2=sweep*0.5*(outer.Radius*outer.Radius-inner.Radius*inner.Radius);var origin=Document.Scenario=="drifted_cylindrical_origin"?new XYZ(0.5,0,0):outer.Center;var solid=new Solid{Volume=areaFt2*Height};solid.Faces.Items.Add(new CylindricalFace{Origin=origin,Axis=XYZ.BasisZ});solid.Faces.Items.Add(new CylindricalFace{Origin=inner.Center,Axis=XYZ.BasisZ});return new GeometryElement(solid);}
  public BoundingBoxXYZ get_BoundingBox(object o){var curves=Sketch.GetAllElements().Select(id=>((ModelCurve)Document.GetElement(id)).GeometryCurve).ToList();var outer=curves.OfType<Arc>().OrderByDescending(a=>a.Radius).First();var inner=curves.OfType<Arc>().OrderBy(a=>a.Radius).First();var half=outer.HalfAngle;var minX=half>Math.PI/2?-outer.Radius:inner.Radius*Math.Cos(half);var halfY=half>Math.PI/2?outer.Radius:outer.Radius*Math.Sin(half);return new BoundingBoxXYZ{Min=new XYZ(minX,-halfY,0),Max=new XYZ(outer.Radius,halfY,Height)};} }
 public class FilteredElementCollector { private Document D;public FilteredElementCollector(Document d){D=d;}public FilteredElementCollector OfClass(Type t){return this;}public IEnumerable<T> Cast<T>()=>D.Items.OfType<T>(); }
 public class Transaction:IDisposable { private Document D;private TransactionStatus Status;public Transaction(Document d,string n){D=d;}public TransactionStatus Start(){return Status=TransactionStatus.Started;}public TransactionStatus Commit(){D.Commits++;return Status=TransactionStatus.Committed;}public TransactionStatus RollBack(){D.Rollbacks++;return Status=TransactionStatus.RolledBack;}public TransactionStatus GetStatus()=>Status;public void Dispose(){} }
 public class SaveAsOptions { public bool OverwriteExistingFile; }
 public class Document { public static string Scenario;public List<Element> Items=new List<Element>();public List<ModelCurve> References=new List<ModelCurve>();public FamilyManager FamilyManager;public Family OwnerFamily;public Autodesk.Revit.Creation.FamilyItemFactory FamilyCreate;public int NextId=1,Commits,Rollbacks,Saves,Closes,CreatedOriginPlanes;public string Title="Segment";public Extrusion Extrusion;public bool IsFamilyDocument=true,IsValidObject=true;public Autodesk.Revit.UI.UIApplication OwnerApp;private FileStream Lock;public bool SaveLockReleasedOnClose;
  public Document(){FamilyManager=new FamilyManager(this);OwnerFamily=new Family(this);FamilyCreate=new Autodesk.Revit.Creation.FamilyItemFactory{Document=this};var l=new Level(this);Items.Add(l);Items.Add(new ViewPlan(this){GenLevel=l});if(Scenario!="no_template_origin_planes"){Items.Add(new ReferencePlane(this,"Center (Left/Right)",XYZ.BasisX,new XYZ(0,-10,0),new XYZ(0,10,0)));Items.Add(new ReferencePlane(this,"Center (Front/Back)",XYZ.BasisY,new XYZ(-10,0,0),new XYZ(10,0,0)));}if(Scenario=="existing_formula"){FamilyManager.CurrentType=new FamilyType("Standard");FamilyManager.Types.Items.Add(FamilyManager.CurrentType);FamilyManager.AddParameter("OuterDiameter",null,SpecTypeId.Length,false).Formula="1 ft";}}
  public void Regenerate(){var outer=FamilyManager.Parameters.Single(x=>x.Definition.Name=="OuterDiameter").Value/2;var thickness=FamilyManager.Parameters.Single(x=>x.Definition.Name=="Thickness").Value;var width=FamilyManager.Parameters.Single(x=>x.Definition.Name=="RingWidth").Value;var half=FamilyManager.Parameters.Single(x=>x.Definition.Name=="SegmentAngle").Value/2;FamilyManager.Parameters.Single(x=>x.Definition.Name=="OuterRadius").Value=outer;FamilyManager.Parameters.Single(x=>x.Definition.Name=="InnerRadius").Value=outer-thickness;FamilyManager.Parameters.Single(x=>x.Definition.Name=="HalfSegmentAngle").Value=half;if(Extrusion==null)return;
   // Native solver behaviour: family parameter values drive the sketch geometry on every regenerate.
   Extrusion.Height=width;var arcs=Extrusion.Sketch.GetAllElements().Select(id=>((ModelCurve)GetElement(id)).GeometryCurve).OfType<Arc>().OrderByDescending(a=>a.Radius).ToArray();if(arcs.Length==2){SetArc(arcs[0],outer,half,0);SetArc(arcs[1],outer-thickness,half,0);}
   var radial=References.Where(m=>m.IsReferenceLine).Select(x=>x.GeometryCurve).OfType<Line>().ToArray();for(var i=0;i<radial.Length;i++){radial[i].Start=new XYZ(0,0,radial[i].Start.Z);radial[i].End=Arc.P(outer*1.1,i==0?-half:half,radial[i].End.Z);}
   var lines=Extrusion.Sketch.GetAllElements().Select(id=>((ModelCurve)GetElement(id)).GeometryCurve).OfType<Line>().ToArray();if(lines.Length==2){lines[0].Start=Arc.P(outer,half,0);lines[0].End=Arc.P(outer-thickness,half,0);lines[1].Start=Arc.P(outer-thickness,-half,0);lines[1].End=Arc.P(outer,-half,0);}} public Element GetElement(ElementId id)=>Items.Single(e=>e.Id.Value==id.Value);
  private bool HasOriginAndOrientationLocks(){var origin=Scenario!="unconstrained_origin"&&Items.OfType<Dimension>().Count(d=>d.Kind=="origin_alignment"&&d.IsLocked)==4;var orientation=Scenario!="unconstrained_bisector"&&Items.OfType<Dimension>().Count(d=>d.Kind=="angular"&&d.ReferenceCount==2&&(d.Ref.Plane=="Center (Front/Back)"||d.Second.Plane=="Center (Front/Back)")&&d.FamilyLabel?.Definition.Name=="HalfSegmentAngle")==2;return origin&&orientation;}
  private void Rotate(Curve c,double a){c.Start=R(c.Start,a);c.End=R(c.End,a);c.Center=R(c.Center,a);}
  private static XYZ R(XYZ p,double a)=>new XYZ(p.X*Math.Cos(a)-p.Y*Math.Sin(a),p.X*Math.Sin(a)+p.Y*Math.Cos(a),p.Z);
  public void FlexTo(double degrees){var p=FamilyManager.Parameters.Single(x=>x.Definition.Name=="SegmentAngle");p.Value=degrees*Math.PI/180;var outer=FamilyManager.Parameters.Single(x=>x.Definition.Name=="OuterDiameter").Value/2;var thick=FamilyManager.Parameters.Single(x=>x.Definition.Name=="Thickness").Value;var half=p.Value/2;Regenerate();var stable=HasOriginAndOrientationLocks();var rotation=stable?0:5*Math.PI/180;var arcs=Extrusion.Sketch.GetAllElements().Select(id=>((ModelCurve)GetElement(id)).GeometryCurve).OfType<Arc>().ToArray();SetArc(arcs[0],outer,half,rotation);SetArc(arcs[1],outer-thick,half,rotation);var radial=References.Where(m=>m.IsReferenceLine).Select(x=>x.GeometryCurve).OfType<Line>().ToArray();for(var i=0;i<radial.Length;i++){radial[i].Start=new XYZ(0,0,0);radial[i].End=R(Arc.P(outer*1.1,i==0?-half:half,0),rotation);}var lines=Extrusion.Sketch.GetAllElements().Select(id=>((ModelCurve)GetElement(id)).GeometryCurve).OfType<Line>().ToArray();var os=R(Arc.P(outer,-half,0),rotation);var oe=R(Arc.P(outer,half,0),rotation);var ie=R(Arc.P(outer-thick,half,0),rotation);var i0=R(Arc.P(outer-thick,-half,0),rotation);lines[0].Start=oe;lines[0].End=ie;lines[1].Start=i0;lines[1].End=os;}
  public double[] AbsoluteBounds(){var points=Extrusion.Sketch.GetAllElements().Select(id=>((ModelCurve)GetElement(id)).GeometryCurve).SelectMany(c=>c.Kind=="line"?new[]{c.Start,c.End}:new[]{c.Start,c.Evaluate(.5,true),c.End}).ToArray();return new[]{points.Min(p=>p.X),points.Max(p=>p.X),points.Min(p=>p.Y),points.Max(p=>p.Y)};}
  public static double BoundsDistance(double[] a,double[] b)=>a.Zip(b,(x,y)=>Math.Abs(x-y)*304.8).Max();
  public bool HasStableSkeleton=>Items.OfType<Dimension>().Count(d=>d.Kind=="origin_alignment"&&d.IsLocked)==4&&Items.OfType<Dimension>().Count(d=>d.Kind=="angular"&&d.ReferenceCount==2&&(d.Ref.Plane=="Center (Front/Back)"||d.Second.Plane=="Center (Front/Back)")&&d.FamilyLabel?.Definition.Name=="HalfSegmentAngle")==2;
  public void Flex(){if(Scenario==null||!Scenario.StartsWith("flex_")||FlexApplied)return;FlexApplied=true;var p=Scenario=="flex_outer_diameter"?FamilyManager.Parameters.Single(x=>x.Definition.Name=="OuterDiameter"):Scenario=="flex_thickness"?FamilyManager.Parameters.Single(x=>x.Definition.Name=="Thickness"):Scenario=="flex_ring_width"?FamilyManager.Parameters.Single(x=>x.Definition.Name=="RingWidth"):FamilyManager.Parameters.Single(x=>x.Definition.Name=="SegmentAngle");
   FlexChanged=p.Definition.Name;if(p.Definition.Name=="OuterDiameter")p.Value=16000/304.8;else if(p.Definition.Name=="Thickness")p.Value=700/304.8;else if(p.Definition.Name=="RingWidth"){p.Value=2500/304.8;Extrusion.Height=p.Value;}else p.Value=45*Math.PI/180;
   var outer=FamilyManager.Parameters.Single(x=>x.Definition.Name=="OuterDiameter").Value/2;var thick=FamilyManager.Parameters.Single(x=>x.Definition.Name=="Thickness").Value;var half=FamilyManager.Parameters.Single(x=>x.Definition.Name=="SegmentAngle").Value/2;Regenerate();
   var arcs=Extrusion.Sketch.GetAllElements().Select(id=>((ModelCurve)GetElement(id)).GeometryCurve).OfType<Arc>().ToArray();SetArc(arcs[0],outer,half,0);SetArc(arcs[1],outer-thick,half,0);
   var radial=References.Where(m=>m.IsReferenceLine).Select(x=>x.GeometryCurve).OfType<Line>().ToArray();for(var i=0;i<radial.Length;i++){radial[i].Start=new XYZ(0,0,0);radial[i].End=Arc.P(outer*1.1,i==0?-half:half,0);}
   var lines=Extrusion.Sketch.GetAllElements().Select(id=>((ModelCurve)GetElement(id)).GeometryCurve).OfType<Line>().ToArray();var os=Arc.P(outer,-half,0);var oe=Arc.P(outer,half,0);var ie=Arc.P(outer-thick,half,0);var i0=Arc.P(outer-thick,-half,0);lines[0].Start=oe;lines[0].End=ie;lines[1].Start=i0;lines[1].End=os;}
  public bool FlexApplied;public string FlexChanged;private static void SetArc(Curve c,double r,double h,double rotation){c.Radius=r;c.HalfAngle=h;c.Start=R(Arc.P(r,-h,0),rotation);c.End=R(Arc.P(r,h,0),rotation);c.Center=R(new XYZ(0,0,0),rotation);}
  public void SaveAs(string path,SaveAsOptions o){if(Scenario=="save_failure")throw new Exception("native save refused");Saves++;File.WriteAllText(path,"seam");Lock=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);}
  public bool Close(bool save){Closes++;SaveLockReleasedOnClose=Lock!=null;Lock?.Dispose();Lock=null;return true;} }
}
namespace Autodesk.Revit.ApplicationServices { public class Application { public static int Opens;public Autodesk.Revit.DB.Document Last;public Autodesk.Revit.UI.UIApplication Owner;public List<Autodesk.Revit.DB.Document> Documents=new List<Autodesk.Revit.DB.Document>();public Autodesk.Revit.DB.Document NewFamilyDocument(string path){Opens++;if(Autodesk.Revit.DB.Document.Scenario=="template_failure")throw new Exception("bad template");Last=new Autodesk.Revit.DB.Document();Last.OwnerApp=Owner;Documents.Add(Last);return Last;} } }
namespace Autodesk.Revit.UI { public class UIDocument { public Autodesk.Revit.DB.Document Document; }public class UIApplication { public Autodesk.Revit.ApplicationServices.Application Application=new Autodesk.Revit.ApplicationServices.Application();public UIDocument ActiveUIDocument; public UIApplication(){Application.Owner=this;} } }
namespace RvtMcp.Plugin { public interface IRevitCommand {} public class CommandResult { public bool Success;public string Error;public object Data;public static CommandResult Ok(object d)=>new CommandResult{Success=true,Data=d};public static CommandResult Fail(string e)=>new CommandResult{Error=e}; } }
namespace RvtMcp.Plugin.Failures { public static class FailureControl { public class Scope { public void MarkPrivateFamilyDiscarded(){} }public static Scope Active=new Scope();public static IDisposable AuthorizeFamilySave(Autodesk.Revit.DB.Document d,string p){return null;}public static void ThrowIfStopped(){} } }
public static class Probe { public static string Run(string scenario){Autodesk.Revit.DB.Document.Scenario=scenario;Autodesk.Revit.ApplicationServices.Application.Opens=0;var dir=Path.Combine(Path.GetTempPath(),"rvtmcp-segment-probe-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);Autodesk.Revit.DB.Document doc=null;var temp=Path.Combine(dir,"result.rfa");try{
 var template=Path.Combine(dir,"template.rft");File.WriteAllText(template,"seam");if(scenario=="existing_output")File.WriteAllText(temp,"existing");var request=new JObject{["family_name"]="Jintang segment",["template_path"]=template,["output_path"]=temp,["outer_diameter_mm"]=14000,["thickness_mm"]=scenario=="invalid_thickness"?7000:600,["ring_width_mm"]=2000,["segment_angle_deg"]=scenario=="invalid_angle"?360:36,["work_plane_based"]=scenario=="work_plane_based"};
 var app=new Autodesk.Revit.UI.UIApplication();if(scenario=="endpoint_reference_contract"){var arc=Autodesk.Revit.DB.Arc.Create(new Autodesk.Revit.DB.XYZ(0,0,0),10,-0.1,0.1,Autodesk.Revit.DB.XYZ.BasisX,Autodesk.Revit.DB.XYZ.BasisY);var accepted=arc.GetEndPointReference(0)!=null&&arc.GetEndPointReference(1)!=null;string parameter=null,error=null;try{arc.GetEndPointReference(2);}catch(ArgumentOutOfRangeException ex){parameter=ex.ParamName;error=ex.Message;}return new JObject{["start_and_end_accepted"]=accepted,["invalid_index_parameter"]=parameter,["invalid_index_error"]=error}.ToString();}if(app.Application.Last?.Extrusion?.Sketch!=null)app.Application.Last.Extrusion.Sketch.TrackReferences=true;var r=new RvtMcp.Plugin.Handlers.CreateSegmentFamilyHandler().Execute(app,request.ToString());doc=app.Application.Last;var arcs=doc?.Extrusion?.Sketch?.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Arc>().ToArray();var bbox=doc?.Extrusion?.get_BoundingBox(null);if(scenario.StartsWith("unconstrained_")){var originalBounds=doc.AbsoluteBounds();doc.FlexTo(45);doc.FlexTo(36);var restoredBounds=doc.AbsoluteBounds();var originalApex=Autodesk.Revit.DB.Arc.P(doc.Extrusion.Sketch.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Arc>().Max(a=>a.Radius),0,0);return new JObject{["success"]=r.Success,["error"]=r.Error,["rotation_detected"]=Autodesk.Revit.DB.Document.BoundsDistance(originalBounds,restoredBounds)>1,["bbox_restore_delta_mm"]=Autodesk.Revit.DB.Document.BoundsDistance(originalBounds,restoredBounds),["apex_restore_delta_mm"]=doc.Extrusion.Sketch.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Arc>().OrderByDescending(a=>a.Radius).First().Evaluate(.5,true).DistanceTo(originalApex)*304.8}.ToString();}if(scenario=="flex_segment_angle_round_trip"){var originalBounds=doc.AbsoluteBounds();var originalApex=doc.Extrusion.Sketch.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Arc>().OrderByDescending(a=>a.Radius).First().Evaluate(.5,true);doc.FlexTo(45);var expandedBounds=doc.AbsoluteBounds();var rotatedApex=doc.Extrusion.Sketch.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Arc>().OrderByDescending(a=>a.Radius).First().Evaluate(.5,true);doc.FlexTo(36);var restoredBounds=doc.AbsoluteBounds();var restoredApex=doc.Extrusion.Sketch.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Arc>().OrderByDescending(a=>a.Radius).First().Evaluate(.5,true);var originLocks=doc.Items.OfType<Autodesk.Revit.DB.Dimension>().Where(d=>d.Kind=="origin_alignment").ToArray();var halfDimension=doc.Items.OfType<Autodesk.Revit.DB.Dimension>().First(d=>d.FamilyLabel?.Definition.Name=="HalfSegmentAngle");return new JObject{["success"]=r.Success,["error"]=r.Error,["original_angle_deg"]=36,["expanded_angle_deg"]=45,["restored_angle_deg"]=36,["origin_stable"]=doc.HasStableSkeleton&&doc.References.Select(c=>c.GeometryCurve).OfType<Autodesk.Revit.DB.Line>().All(c=>c.Start.DistanceTo(new Autodesk.Revit.DB.XYZ(0,0,0))<1e-9),["orientation_stable"]=restoredApex.DistanceTo(originalApex)<1e-9,["orientation_changed_at_45"]=rotatedApex.DistanceTo(originalApex)>1e-6,["bbox_restore_delta_mm"]=Autodesk.Revit.DB.Document.BoundsDistance(originalBounds,restoredBounds),["centre_restore_delta_mm"]=doc.References.Select(c=>c.GeometryCurve).OfType<Autodesk.Revit.DB.Line>().Max(c=>c.Start.DistanceTo(new Autodesk.Revit.DB.XYZ(0,0,0)))*304.8,["apex_restore_delta_mm"]=restoredApex.DistanceTo(originalApex)*304.8,["bbox_rotation_delta_mm"]=Autodesk.Revit.DB.Document.BoundsDistance(originalBounds,expandedBounds),["angular_dimension_count"]=doc.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.Kind=="angular"),["segment_angle_label_count"]=doc.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.FamilyLabel?.Definition.Name=="SegmentAngle"),["half_angle_label_count"]=doc.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.FamilyLabel?.Definition.Name=="HalfSegmentAngle"),["origin_locks"]=originLocks.Length,["locked_origin_dimensions"]=originLocks.Count(d=>d.IsLocked),["locked_profile_alignments"]=doc.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.Kind=="profile_alignment"&&d.IsLocked),["bisector_references"]=doc.Items.OfType<Autodesk.Revit.DB.Dimension>().Where(d=>d.FamilyLabel?.Definition.Name=="HalfSegmentAngle").Sum(d=>d.References.Size),["orientation_references"]=halfDimension.Second.Plane+","+(halfDimension.Ref.Curve==doc.References[0].GeometryCurve?"negative_radial":"other")}.ToString();}doc?.Flex();
 return new JObject{["success"]=r.Success,["error"]=r.Error,["sketch_reference_queries"]=doc?.Extrusion?.Sketch?.ReferenceQueries??0,["origin_alignments"]=doc?.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.Kind=="origin_alignment")??0,["locked_origin_alignments"]=doc?.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.Kind=="origin_alignment"&&d.IsLocked)??0,["profile_alignments"]=doc?.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.Kind=="profile_alignment")??0,["locked_profile_alignments"]=doc?.Items.OfType<Autodesk.Revit.DB.Dimension>().Count(d=>d.Kind=="profile_alignment"&&d.IsLocked)??0,["all_profile_references_current"]=doc?.Items.OfType<Autodesk.Revit.DB.Dimension>().Where(d=>d.Kind=="profile_alignment").All(d=>doc.Extrusion.Sketch.Owns(d.Second))??false,["all_radial_references_current"]=doc?.Items.OfType<Autodesk.Revit.DB.Dimension>().Where(d=>d.Kind=="radial").All(d=>doc.Extrusion.Sketch.Owns(d.Ref))??false,["data"]=r.Data==null?null:JObject.FromObject(r.Data),["document_opens"]=Autodesk.Revit.ApplicationServices.Application.Opens,["document_closes"]=doc?.Closes??0,["transaction_commits"]=doc?.Commits??0,["created_origin_planes"]=doc?.CreatedOriginPlanes??0,["all_origin_planes_pinned"]=doc!=null&&doc.Items.OfType<Autodesk.Revit.DB.ReferencePlane>().All(p=>p.Pinned),["output_exists"]=File.Exists(temp),["temporary_files"]=new JArray(Directory.GetFiles(dir,".rvtmcp-*.rfa")),["temporary_path_exists_after_move"]=Directory.GetFiles(dir,".rvtmcp-*.rfa").Any(),["save_lock_released_on_close"]=doc?.SaveLockReleasedOnClose??false,["profile_curves"]=doc?.Extrusion?.Sketch?.GetAllElements().Count()??0,["profile_arcs"]=arcs?.Length??0,["profile_lines"]=doc?.Extrusion?.Sketch?.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Line>().Count()??0,["outer_radius_mm"]=arcs?.OrderByDescending(a=>a.Radius).First().Radius*304.8??0,["inner_radius_mm"]=arcs?.OrderBy(a=>a.Radius).First().Radius*304.8??0,["flex_applied"]=doc?.FlexApplied??false,["flex_changed_parameter"]=doc?.FlexChanged,["flex_geometry_changed"]=doc?.Extrusion==null?false:scenario=="flex_outer_diameter"?(doc.Extrusion.get_BoundingBox(null).Max.X-doc.Extrusion.get_BoundingBox(null).Min.X)>(bbox.Max.X-bbox.Min.X):scenario=="flex_thickness"?Math.Abs(doc.Extrusion.Sketch.GetAllElements().Select(id=>((Autodesk.Revit.DB.ModelCurve)doc.GetElement(id)).GeometryCurve).OfType<Autodesk.Revit.DB.Arc>().Min(a=>a.Radius)*304.8-6300)<0.01:scenario=="flex_ring_width"?doc.Extrusion.Height*304.8>2400:(doc.Extrusion.get_BoundingBox(null).Max.Y-doc.Extrusion.get_BoundingBox(null).Min.Y)>(bbox.Max.Y-bbox.Min.Y)}.ToString();}finally{try{Directory.Delete(dir,true);}catch{}} } }
""";
}
