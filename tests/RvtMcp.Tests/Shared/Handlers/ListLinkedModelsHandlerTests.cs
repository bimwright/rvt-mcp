using System;
using System.IO;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

// Live Revit 2027 (2026-12-10): every link of the Snowdon HVAC sample is relative ("Snowdon Towers Sample Site.rvt"),
// and list_linked_models returned absolute_path "" for all of them.
public class ListLinkedModelsHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Links/ListLinkedModelsHandler.cs",
        "src/shared/Handlers/Links/LinkPaths.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void Relative_link_reports_its_stored_path_and_its_full_path()
    {
        var full = Path.Combine(Path.GetTempPath(), "rvtmcp-links", "Site.rvt");
        var result = Probe.Value(new JObject { ["stored"] = "Site.rvt", ["absolute"] = full, ["pathType"] = "Relative" }.ToString());

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var link = Assert.Single((JArray)result["data"]!["links"]!);
        Assert.Equal("Site.rvt", link!.Value<string>("path"));
        Assert.Equal(full, link.Value<string>("absolute_path"));
        Assert.Equal("relative", link.Value<string>("path_type"));
    }

    [Fact]
    public void Absolute_link_reports_the_same_full_path_twice()
    {
        var full = Path.Combine(Path.GetTempPath(), "rvtmcp-links", "Site.rvt");
        var result = Probe.Value(new JObject { ["stored"] = full, ["absolute"] = full, ["pathType"] = "Absolute" }.ToString());

        var link = Assert.Single((JArray)result["data"]!["links"]!);
        Assert.Equal(full, link!.Value<string>("path"));
        Assert.Equal(full, link.Value<string>("absolute_path"));
        Assert.Equal("absolute", link.Value<string>("path_type"));
    }

    // One loaded link type (40) with one instance (41); scenario sets its stored and absolute paths.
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
 public enum AttachmentType { Attachment, Overlay }
 public enum PathType { Relative, Absolute, Server }
 public enum LinkedFileStatus { Loaded, Unloaded }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class Element { public ElementId Id; public string Name; }
 public class XYZ { public double X, Y, Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class Transform { public XYZ Origin=new XYZ(0,0,0), BasisX=new XYZ(1,0,0), BasisY=new XYZ(0,1,0), BasisZ=new XYZ(0,0,1); }
 public class ModelPath { public string Path; public bool ServerPath; }
 public static class ModelPathUtils { public static string ConvertModelPathToUserVisiblePath(ModelPath m)=>m.Path; }
 public class ExternalFileReference { public ModelPath P, A; public PathType PathType;
  public ModelPath GetPath()=>P; public ModelPath GetAbsolutePath()=>A; public LinkedFileStatus GetLinkedFileStatus()=>LinkedFileStatus.Loaded; }
 public static class ExternalFileUtils { public static ExternalFileReference Reference;
  public static ExternalFileReference GetExternalFileReference(Document d, ElementId id)=>Reference; }
 public class RevitLinkType : Element { public AttachmentType AttachmentType=AttachmentType.Overlay; public bool IsNestedLink;
  public static bool IsLoaded(Document d, ElementId id)=>true; }
 public class RevitLinkInstance : Element { public ElementId TypeId; public ElementId GetTypeId()=>TypeId; public Transform GetTotalTransform()=>new Transform(); }
 public class Document { public List<Element> Elements=new List<Element>(); }
 public class FilteredElementCollector : IEnumerable<Element> { Document D; Type T; public FilteredElementCollector(Document d){D=d;}
  public FilteredElementCollector OfClass(Type t){T=t;return this;}
  public IEnumerator<Element> GetEnumerator()=>D.Elements.Where(e=>T==null||T.IsInstanceOfType(e)).GetEnumerator(); IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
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
  var input=JObject.Parse(scenario);
  var doc=new Document();
  doc.Elements.Add(new RevitLinkType{Id=new ElementId(40),Name="Site.rvt"});
  doc.Elements.Add(new RevitLinkInstance{Id=new ElementId(41),Name="Site.rvt : 1",TypeId=new ElementId(40)});
  ExternalFileUtils.Reference=new ExternalFileReference{P=new ModelPath{Path=input.Value<string>("stored")},A=new ModelPath{Path=input.Value<string>("absolute")},
   PathType=(PathType)Enum.Parse(typeof(PathType),input.Value<string>("pathType"))};
  var result=new RvtMcp.Plugin.Handlers.ListLinkedModelsHandler().Execute(new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}},"{}");
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data});
 }
}
""";
}
