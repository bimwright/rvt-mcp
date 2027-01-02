using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// capture_view_image used to return a file it had not written: an existing file with the exact requested name
/// won over the file Revit wrote under its suffixed name, and an export that wrote nothing returned the newest
/// older file. Only a file this call wrote (new, or rewritten) is returned now.
/// </summary>
public class CaptureViewImageHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[]
        {
            "src/shared/Handlers/Views/CaptureViewImageHandler.cs",
            "src/shared/Infrastructure/CaptureOutputResolver.cs",
            "src/shared/Infrastructure/RevitCompat.cs"
        }));

    [Fact]
    public void An_export_that_wrote_nothing_does_not_return_an_older_file()
    {
        var result = Probe.Value("writes_nothing");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("wrote no output file", result.Value<string>("error"));
        Assert.Equal(JTokenType.Null, result["data"]!.Type);
    }

    [Fact]
    public void A_failed_export_reports_its_error_instead_of_an_older_file()
    {
        var result = Probe.Value("export_throws");
        Assert.False(result.Value<bool>("success"));
        Assert.Equal("ExportImage failed: The view cannot be exported.", result.Value<string>("error"));
    }

    [Fact]
    public void The_file_revit_wrote_wins_over_an_older_file_with_the_exact_name()
    {
        var result = Probe.Value("writes_beside_exact");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("shot - Floor Plan - Level 1.png", result.Value<string>("savedName"));
        Assert.Equal(result.Value<string>("writtenSha256"), result["data"]!.Value<string>("sha256"));
    }

    [Fact]
    public void A_file_rewritten_by_this_export_is_returned()
    {
        var result = Probe.Value("rewrites");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("shot - Floor Plan - Level 1.png", result.Value<string>("savedName"));
        Assert.Equal(result.Value<string>("writtenSha256"), result["data"]!.Value<string>("sha256"));
    }

    // Doubles the active view and ExportImage only; the output folder, the files and the resolver are real.
    private const string Seam = """
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} }
 // The marks API the handler compiles against; these views are not cropped, so nothing is hidden.
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class Transform { public Transform Inverse=>this; public XYZ OfPoint(XYZ p)=>p; }
 public class BoundingBoxXYZ { public XYZ Min,Max; public Transform Transform=new Transform(); }
 public enum BuiltInCategory { OST_Viewers }
 public class Element {
  public ElementId Id;
  public bool CanBeHidden(View view)=>false;
  public bool IsHidden(View view)=>false;
  public BoundingBoxXYZ get_BoundingBox(View view)=>null;
 }
 public class ElevationMarker:Element {}
 public class View:Element {
  public bool IsTemplate; public bool CropBoxActive; public BoundingBoxXYZ CropBox;
  public void HideElements(ICollection<ElementId> ids)=>throw new InvalidOperationException("Nothing is hidden on an uncropped view.");
 }
 public class ViewSheet:View {}
 public class TableView:View {}
 public class ViewSchedule:TableView {}
 public class View3D:View {}
 public enum CheckoutStatus { OwnedByCurrentUser, NotOwned }
 public static class WorksharingUtils { public static CheckoutStatus GetCheckoutStatus(Document doc,ElementId id)=>CheckoutStatus.NotOwned; }
 public enum TransactionStatus { Started,Committed,RolledBack }
 public class TransactionGroup:IDisposable {
  public TransactionGroup(Document doc,string name){}
  public TransactionStatus Start()=>TransactionStatus.Started;
  public TransactionStatus RollBack()=>TransactionStatus.RolledBack;
  public void Dispose(){}
 }
 public class Transaction:IDisposable {
  public Transaction(Document doc,string name){}
  public TransactionStatus Start()=>TransactionStatus.Started;
  public TransactionStatus Commit()=>TransactionStatus.Committed;
  public void Dispose(){}
 }
 public class FilteredElementCollector {
  public FilteredElementCollector(Document doc){}
  public FilteredElementCollector OfCategory(BuiltInCategory c)=>this;
  public FilteredElementCollector OfClass(Type t)=>this;
  public FilteredElementCollector WhereElementIsNotElementType()=>this;
  public IList<Element> ToElements()=>new List<Element>();
 }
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
 public class Document {
  public View View; public Action<ImageExportOptions> Export; public bool IsReadOnly, IsModifiable, IsWorkshared;
  public Element GetElement(ElementId id)=>View;
  public void ExportImage(ImageExportOptions options)=>Export(options);
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; public View ActiveView; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin.Failures {
 public static class FailureControl {
  public static bool IsStopped => false;
  public static bool IsInBatch => false;
  public static IDisposable BeginBatch(Document doc) => null;
  public static void NotifyBatchRolledBack() {}
  public static void NotifyBatchRollbackUnconfirmed() {}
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
 static string Sha(string path){using(var s=File.OpenRead(path))using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
 static void Old(string path,string text){File.WriteAllText(path,text);File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddMinutes(-5));}
 public static string Run(string scenario){
  var dir=Path.Combine(Path.GetTempPath(),"rvtmcp-capture-probe-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(dir);
  try {
   var requested=Path.Combine(dir,"shot.png");
   var suffixed=Path.Combine(dir,"shot - Floor Plan - Level 1.png");
   string written=null;
   var doc=new Document{View=new View{Id=new ElementId(7)}};
   switch(scenario){
    case "writes_nothing": Old(suffixed,"old image"); doc.Export=o=>{}; break;
    case "export_throws": Old(suffixed,"old image"); doc.Export=o=>throw new InvalidOperationException("The view cannot be exported."); break;
    case "writes_beside_exact": Old(requested,"old exact image"); doc.Export=o=>{File.WriteAllText(suffixed,"new image");written=suffixed;}; break;
    case "rewrites": Old(suffixed,"old image"); doc.Export=o=>{File.WriteAllText(suffixed,"new image");written=suffixed;}; break;
   }
   var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc,ActiveView=doc.View}};
   var request=new JObject{["output_path"]=requested};
   var result=new RvtMcp.Plugin.Handlers.CaptureViewImageHandler().Execute(app,request.ToString());
   var saved=result.Data==null?null:JObject.FromObject(result.Data).Value<string>("saved_path");
   return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data,
    savedName=saved==null?null:Path.GetFileName(saved),writtenSha256=written==null?null:Sha(written)});
  }
  finally { Directory.Delete(dir,true); }
 }
}
""";
}
