using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// ExportImage (FitToPage) frames a cropped view to its crop plus every section, elevation and callout mark it
/// draws, so a mark far outside the crop widened the image and left the view small in one corner.
/// capture_view_image now hides those marks for the export only and rolls the hiding back.
/// </summary>
public class CaptureViewImageMarksHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[]
        {
            "src/shared/Handlers/Views/CaptureViewImageHandler.cs",
            "src/shared/Handlers/Views/CaptureCropRules.cs",
            "src/shared/Infrastructure/CaptureOutputResolver.cs",
            "src/shared/Infrastructure/RevitCompat.cs"
        }));

    [Fact]
    public void A_mark_wholly_outside_the_crop_is_hidden_for_the_export_only()
    {
        var result = Probe.Value("far_mark");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(new long[] { 21 }, result["hiddenAtExport"]!.Values<long>());
        Assert.Empty(result["hiddenAfter"]!);
        Assert.Equal(1, result.Value<int>("transactions"));
        Assert.Equal("RolledBack", result.Value<string>("groupStatus"));
        Assert.Equal(1, result.Value<int>("beginBatchCount"));
        Assert.Equal(0, result.Value<int>("openBatchDepth"));
        Assert.Equal(1, result.Value<int>("notifyRollbackCount"));
        var data = result["data"]!;
        Assert.Equal(1, data.Value<int>("markers_hidden"));
        Assert.Equal(new long[] { 21 }, data["markers_hidden_ids"]!.Values<long>());
        Assert.True(data.Value<bool>("group_rolled_back"));
        Assert.Equal(JTokenType.Null, data["markers_skipped"]!.Type);
    }

    [Fact]
    public void The_marks_are_shown_again_when_the_export_fails()
    {
        var result = Probe.Value("export_throws");
        Assert.False(result.Value<bool>("success"));
        Assert.Equal("ExportImage failed: The view cannot be exported.", result.Value<string>("error"));
        Assert.Equal(new long[] { 21 }, result["hiddenAtExport"]!.Values<long>());
        Assert.Empty(result["hiddenAfter"]!);
        Assert.Equal("RolledBack", result.Value<string>("groupStatus"));
        Assert.Equal(1, result.Value<int>("beginBatchCount"));
        Assert.Equal(0, result.Value<int>("openBatchDepth"));
        Assert.Equal(1, result.Value<int>("notifyRollbackCount"));
    }

    [Theory]
    [InlineData("in_batch", "in_batch", 0)]
    [InlineData("sheet_view", null, 1)]
    [InlineData("schedule_view", null, 1)]
    [InlineData("panel_schedule_view", null, 1)]
    [InlineData("view_3d", null, 1)]
    public void Batch_and_non_croppable_views_skip_mark_hiding(string scenario, string skipped, int expectedBeginBatch)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Empty(result["hiddenAtExport"]!);
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal(expectedBeginBatch, result.Value<int>("beginBatchCount"));
        Assert.Equal(0, result.Value<int>("openBatchDepth"));
        Assert.Equal(0, result.Value<int>("notifyRollbackCount"));
        Assert.Equal(skipped, result["data"]!.Value<string>("markers_skipped"));
    }

    [Fact]
    public void Hiding_failure_rolls_back_notifies_failure_control_and_falls_back_to_export()
    {
        var result = Probe.Value("hide_throws");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Empty(result["hiddenAfter"]!);
        Assert.Equal("RolledBack", result.Value<string>("groupStatus"));
        Assert.True(result.Value<bool>("groupDisposed"));
        Assert.Equal(1, result.Value<int>("notifyRollbackCount"));
        Assert.Equal(0, result.Value<int>("openBatchDepth"));
        Assert.Equal(0, result["data"]!.Value<int>("markers_hidden"));
        Assert.Equal("hide_failed", result["data"]!.Value<string>("markers_skipped"));
    }

    [Theory]
    [InlineData("rollback_fails")]
    [InlineData("rollback_throws")]
    [InlineData("hide_throws_and_rollback_fails")]
    [InlineData("hide_and_rollback_throw")]
    public void Failed_or_throwing_group_rollback_disposes_and_fails_without_reporting_clean_rollback(string scenario)
    {
        var result = Probe.Value(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("21", result.Value<string>("error"));
        Assert.True(result.Value<bool>("groupDisposed"));
        Assert.Equal(0, result.Value<int>("notifyRollbackCount"));
        Assert.Equal(0, result.Value<int>("openBatchDepth"));
    }

    [Fact]
    public void Stopped_failure_control_during_hiding_fails_instead_of_falling_back()
    {
        var result = Probe.Value("hide_stopped_by_failure_control");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Could not hide marks outside the crop", result.Value<string>("error"));
        Assert.True(result.Value<bool>("groupDisposed"));
        Assert.Equal(1, result.Value<int>("notifyRollbackCount"));
        Assert.Equal(0, result.Value<int>("openBatchDepth"));
    }

    [Theory]
    [InlineData("flag_off", null)]
    [InlineData("crop_off", null)]
    [InlineData("nothing_outside", null)]
    [InlineData("workshared_not_owned", "workshared_view_not_owned")]
    [InlineData("in_transaction", "document_not_editable")]
    public void Nothing_is_hidden_when_it_is_not_needed_or_not_undone_by_a_rollback(string scenario, string? skipped)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Empty(result["hiddenAtExport"]!);
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal(JTokenType.Null, result["groupStatus"]!.Type);
        var data = result["data"]!;
        Assert.Equal(0, data.Value<int>("markers_hidden"));
        Assert.Equal(JTokenType.Null, data["group_rolled_back"]!.Type);
        Assert.Equal(skipped, data.Value<string>("markers_skipped"));
    }

    [Fact]
    public void A_workshared_view_the_user_owns_is_handled_like_a_local_one()
    {
        var result = Probe.Value("workshared_owned");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(new long[] { 21 }, result["hiddenAtExport"]!.Values<long>());
        Assert.Empty(result["hiddenAfter"]!);
    }

    // Doubles the view, its crop, the marks, the transactions and ExportImage. The crop's frame is offset
    // from the model by 1000 ft in X, so a mark is compared in the crop's own coordinates.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class Transform {
  public XYZ Origin=new XYZ(0,0,0);
  public Transform Inverse=>new Transform{Origin=new XYZ(-Origin.X,-Origin.Y,-Origin.Z)};
  public XYZ OfPoint(XYZ p)=>new XYZ(p.X+Origin.X,p.Y+Origin.Y,p.Z+Origin.Z);
 }
 public class BoundingBoxXYZ { public XYZ Min,Max; public Transform Transform=new Transform(); }
 public enum BuiltInCategory { OST_Viewers }
 public class Element {
  public ElementId Id; public BoundingBoxXYZ Box; public Document Doc;
  public bool CanBeHidden(View view)=>true;
  public bool IsHidden(View view)=>Doc.Hidden.Contains(Id.IntegerValue);
  public BoundingBoxXYZ get_BoundingBox(View view)=>Box;
 }
 public class ElevationMarker:Element {}
 public class View:Element {
  public bool IsTemplate; public bool CropBoxActive=true; public BoundingBoxXYZ CropBox; public bool ThrowOnHide;
  public void HideElements(ICollection<ElementId> ids){ if(Doc.OpenTransactions==0) throw new InvalidOperationException("No transaction."); if(ThrowOnHide) throw new InvalidOperationException("Hide denied."); foreach(var id in ids) Doc.Hidden.Add(id.IntegerValue); }
 }
 public class ViewSheet:View {}
 public class TableView:View {}
 public class ViewSchedule:TableView {}
 public class PanelScheduleView:TableView {}
 public class View3D:View {}
 public enum ZoomFitType { FitToPage }
 public enum FitDirectionType { Horizontal }
 public enum ImageResolution { DPI_150 }
 public enum ImageFileType { PNG, JPEGMedium }
 public enum ExportRange { SetOfViews }
 public class ImageExportOptions {
  public string FilePath; public ZoomFitType ZoomType; public int PixelSize; public FitDirectionType FitDirection;
  public ImageResolution ImageResolution; public ImageFileType HLRandWFViewsFileType, ShadowViewsFileType; public ExportRange ExportRange;
  public void SetViewsAndSheets(IList<ElementId> ids){}
 }
 public enum CheckoutStatus { OwnedByCurrentUser, OwnedByOtherUser, NotOwned }
 public static class WorksharingUtils { public static CheckoutStatus GetCheckoutStatus(Document doc,ElementId id)=>doc.ViewCheckout; }
 public enum TransactionStatus { Uninitialized,Started,Committed,RolledBack }
 public class TransactionGroup:IDisposable {
  private Document Doc; private List<int> Saved;
  public TransactionGroup(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Saved=Doc.Hidden.ToList();Doc.Group=this;Doc.GroupStatus=TransactionStatus.Started;return TransactionStatus.Started;}
  public TransactionStatus RollBack(){if(Doc.ThrowOnRollback) throw new InvalidOperationException("RollBack threw."); if(Doc.FailRollback){Doc.GroupStatus=TransactionStatus.Started;return TransactionStatus.Started;}Doc.Hidden=Saved;Doc.GroupStatus=TransactionStatus.RolledBack;return TransactionStatus.RolledBack;}
  public void Dispose(){Doc.GroupDisposed=true;if(Doc.GroupStatus==TransactionStatus.Started && !Doc.FailRollback && !Doc.ThrowOnRollback)RollBack();}
 }
 public class Transaction:IDisposable {
  private Document Doc; private bool Open;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Doc.Transactions++;Doc.OpenTransactions++;Open=true;return TransactionStatus.Started;}
  public TransactionStatus Commit(){Doc.OpenTransactions--;Open=false;return TransactionStatus.Committed;}
  public void Dispose(){if(Open)Doc.OpenTransactions--;}
 }
 public class Document {
  public View View; public List<Element> Marks=new List<Element>(); public List<int> Hidden=new List<int>();
  public bool IsReadOnly, IsModifiable, IsWorkshared, FailRollback, ThrowOnRollback, GroupDisposed; public CheckoutStatus ViewCheckout=CheckoutStatus.NotOwned;
  public int Transactions, OpenTransactions; public TransactionGroup Group; public TransactionStatus? GroupStatus;
  public List<int> HiddenAtExport; public Action<ImageExportOptions> Export;
  public Element GetElement(ElementId id)=>View;
  public void ExportImage(ImageExportOptions options){HiddenAtExport=Hidden.ToList();Export(options);}
 }
 public class FilteredElementCollector {
  private Document Doc; private Func<Element,bool> Keep=e=>true;
  public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector OfCategory(BuiltInCategory c){Keep=e=>!(e is ElevationMarker);return this;}
  public FilteredElementCollector OfClass(Type t){Keep=e=>t.IsInstanceOfType(e);return this;}
  public FilteredElementCollector WhereElementIsNotElementType()=>this;
  public IList<Element> ToElements()=>Doc.Marks.Where(Keep).ToList();
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; public View ActiveView; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin.Failures {
 public static class FailureControl {
  public static bool Stopped;
  public static bool SimulatedInBatch;
  public static int BeginBatchCount;
  public static int OpenBatchDepth;
  public static int NotifyRollbackCount;
  public static int NotifyUnconfirmedCount;
  public static void Reset(){Stopped=false;SimulatedInBatch=false;BeginBatchCount=0;OpenBatchDepth=0;NotifyRollbackCount=0;NotifyUnconfirmedCount=0;}
  public static bool IsStopped => Stopped;
  public static bool IsInBatch => SimulatedInBatch || OpenBatchDepth > 0;
  public static IDisposable BeginBatch(Document doc){BeginBatchCount++;OpenBatchDepth++;return new Token();}
  public static void NotifyBatchRolledBack(){NotifyRollbackCount++;}
  public static void NotifyBatchRollbackUnconfirmed(){NotifyUnconfirmedCount++;}
  private sealed class Token:IDisposable { public void Dispose(){OpenBatchDepth--;} }
 }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
 public static class CaptureOutputPath {
  public static string NormalizeOrDefault(string path,string format)=>path;
  public static string Validate(string path)=>null;
  public static string[] AllowedRoots()=>new string[0];
  public static int PruneGenerated(string directory,string keep,DateTime utcNow)=>0;
 }
 public static class PathAllowlist {
  public static string CapturesDirectory=>"Z:\\captures";
  public static bool IsUnderRoot(string path,string root)=>false;
 }
}
public static class Probe {
 static BoundingBoxXYZ Box(double minX,double minY,double maxX,double maxY)=>new BoundingBoxXYZ{Min=new XYZ(minX,minY,0),Max=new XYZ(maxX,maxY,0)};
 public static string Run(string scenario){
  var dir=Path.Combine(Path.GetTempPath(),"rvtmcp-capture-marks-probe-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(dir);
  try {
   RvtMcp.Plugin.Failures.FailureControl.Reset();
   var doc=new Document();
   // The crop is 0..100 ft in its own frame, which sits at model X = 1000.
   var crop=Box(0,0,100,100); crop.Transform=new Transform{Origin=new XYZ(1000,0,0)};
   doc.View=scenario=="sheet_view" ? (View)new ViewSheet{Id=new ElementId(7),Doc=doc,CropBox=crop}
    : scenario=="schedule_view" ? (View)new ViewSchedule{Id=new ElementId(7),Doc=doc,CropBox=crop}
    : scenario=="panel_schedule_view" ? (View)new PanelScheduleView{Id=new ElementId(7),Doc=doc,CropBox=crop}
    : scenario=="view_3d" ? (View)new View3D{Id=new ElementId(7),Doc=doc,CropBox=crop}
    : new View{Id=new ElementId(7),Doc=doc,CropBox=crop};
   doc.Marks.Add(new Element{Id=new ElementId(20),Doc=doc,Box=Box(1010,10,1020,20)});            // inside the crop
   doc.Marks.Add(new Element{Id=new ElementId(21),Doc=doc,Box=Box(10,10,20,20)});                // model X 10: far left of the crop
   doc.Marks.Add(new ElevationMarker{Id=new ElementId(22),Doc=doc,Box=Box(1090,90,1110,110)});   // crosses the crop's corner
   var path=Path.Combine(dir,"shot.png");
   doc.Export=o=>File.WriteAllText(Path.Combine(dir,"shot - Floor Plan - Level 1.png"),"image");
   var request=new JObject{["output_path"]=path};
   switch(scenario){
    case "export_throws": doc.Export=o=>throw new InvalidOperationException("The view cannot be exported."); break;
    case "flag_off": request["hide_markers_outside_crop"]=false; break;
    case "crop_off": doc.View.CropBoxActive=false; break;
    case "nothing_outside": doc.Marks.RemoveAt(1); break;
    case "workshared_not_owned": doc.IsWorkshared=true; break;
    case "workshared_owned": doc.IsWorkshared=true; doc.ViewCheckout=CheckoutStatus.OwnedByCurrentUser; break;
    case "in_transaction": doc.IsModifiable=true; break;
    case "in_batch": RvtMcp.Plugin.Failures.FailureControl.SimulatedInBatch=true; break;
    case "hide_throws": doc.View.ThrowOnHide=true; break;
    case "rollback_fails": doc.FailRollback=true; break;
    case "rollback_throws": doc.ThrowOnRollback=true; break;
    case "hide_throws_and_rollback_fails": doc.View.ThrowOnHide=true; doc.FailRollback=true; break;
    case "hide_and_rollback_throw": doc.View.ThrowOnHide=true; doc.ThrowOnRollback=true; break;
    case "hide_stopped_by_failure_control": doc.View.ThrowOnHide=true; RvtMcp.Plugin.Failures.FailureControl.Stopped=true; break;
   }
   var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc,ActiveView=doc.View}};
   var result=new RvtMcp.Plugin.Handlers.CaptureViewImageHandler().Execute(app,request.ToString());
   return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data,
    hiddenAtExport=doc.HiddenAtExport??new List<int>(),hiddenAfter=doc.Hidden,transactions=doc.Transactions,
    groupStatus=doc.GroupStatus?.ToString(),groupDisposed=doc.GroupDisposed,
    beginBatchCount=RvtMcp.Plugin.Failures.FailureControl.BeginBatchCount,
    openBatchDepth=RvtMcp.Plugin.Failures.FailureControl.OpenBatchDepth,
    notifyRollbackCount=RvtMcp.Plugin.Failures.FailureControl.NotifyRollbackCount});
  }
  finally { Directory.Delete(dir,true); }
 }
}
""";
}
