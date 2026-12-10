using System;
using System.IO;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

// Live Revit 2027 (2026-12-10): linking a file that was already linked returned Revit's bare
// "already contains a linked model at path path. Parameter name: path".
public class LinkRevitModelHandlerTests : IDisposable
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Links/LinkRevitModelHandler.cs", "src/shared/Handlers/Links/LinkPaths.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    private readonly string _file = Path.Combine(Path.GetTempPath(), "rvtmcp-link-" + Guid.NewGuid().ToString("N") + ".rvt");

    public LinkRevitModelHandlerTests() => File.WriteAllText(_file, "synthetic");

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void Already_linked_file_is_refused_with_its_link_type_and_the_reuse_option()
    {
        var result = Probe.Value(new JObject { ["path"] = _file, ["reuse"] = false }.ToString());
        Assert.False(result.Value<bool>("success"));
        Assert.Equal("This file is already linked (link type 40). Pass reuseExistingType=true to place another instance of it, or use revit_reload_link to refresh it.", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("typesCreated"));
        Assert.Equal(0, result.Value<int>("instancesCreated"));
    }

    // Live Revit 2027 (2026-12-10): the Snowdon samples link each other relatively, so the stored path is only the
    // file name and the old comparison never matched; Revit's bare error came back again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Relative_link_of_the_file_is_found_through_its_absolute_path(bool reuse)
    {
        var result = Probe.Value(new JObject { ["path"] = _file, ["reuse"] = reuse, ["relative"] = true }.ToString());
        Assert.Equal(reuse, result.Value<bool>("success"));
        Assert.Equal(0, result.Value<int>("typesCreated"));
        if (reuse)
            Assert.Equal(40, result["data"]!.Value<long>("link_type_id"));
        else
            Assert.StartsWith("This file is already linked (link type 40).", result.Value<string>("error"));
    }

    [Fact]
    public void Reuse_places_another_instance_of_the_existing_type()
    {
        var result = Probe.Value(new JObject { ["path"] = _file, ["reuse"] = true }.ToString());
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("reused_existing_type"));
        Assert.Equal(40, result["data"]!.Value<long>("link_type_id"));
        Assert.Equal(1, result.Value<int>("instancesCreated"));
    }

    // The document holds one link type (40) whose external reference is the requested file, stored as the full
    // path or, with "relative", as the file name only (GetAbsolutePath still answers the full path).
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
 public enum ImportPlacement { Origin, Shared }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class Element { public ElementId Id; }
 public class ModelPath { public string Path; }
 public static class ModelPathUtils { public static ModelPath ConvertUserVisiblePathToModelPath(string p)=>new ModelPath{Path=p}; public static string ConvertModelPathToUserVisiblePath(ModelPath m)=>m.Path; }
 public class ExternalFileReference { public ModelPath P, A; public ModelPath GetPath()=>P; public ModelPath GetAbsolutePath()=>A; }
 public static class ExternalFileUtils { public static Dictionary<int,string> Paths=new Dictionary<int,string>();
  public static Dictionary<int,string> AbsolutePaths=new Dictionary<int,string>();
  public static ExternalFileReference GetExternalFileReference(Document d, ElementId id)=>Paths.TryGetValue(id.IntegerValue,out var p)?new ExternalFileReference{P=new ModelPath{Path=p},A=new ModelPath{Path=AbsolutePaths[id.IntegerValue]}}:null; }
 public class RevitLinkOptions { public RevitLinkOptions(bool relative){} }
 public class LinkLoadResult { public ElementId ElementId; }
 public class RevitLinkType : Element { public static int Created; public static LinkLoadResult Create(Document d, ModelPath p, RevitLinkOptions o){Created++;return new LinkLoadResult{ElementId=new ElementId(41)};} }
 public class RevitLinkInstance : Element { public static int Created; public static RevitLinkInstance Create(Document d, ElementId t, ImportPlacement p){Created++;return new RevitLinkInstance{Id=new ElementId(50)};} }
 public class Transaction : IDisposable { public Transaction(Document d,string n){} public TransactionStatus Start()=>TransactionStatus.Started;
  public TransactionStatus Commit()=>TransactionStatus.Committed; public TransactionStatus RollBack()=>TransactionStatus.RolledBack; public bool HasStarted()=>true; public void Dispose(){} }
 public class Document { public string PathName=""; public List<Element> Elements=new List<Element>(); }
 public class FilteredElementCollector : IEnumerable<Element> { Document D; public FilteredElementCollector(Document d){D=d;}
  public FilteredElementCollector OfClass(Type t)=>this; public IEnumerator<Element> GetEnumerator()=>D.Elements.GetEnumerator(); IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator(); }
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
  var input=JObject.Parse(scenario); var path=System.IO.Path.GetFullPath(input.Value<string>("path"));
  RevitLinkType.Created=0; RevitLinkInstance.Created=0;
  var doc=new Document(); doc.Elements.Add(new RevitLinkType{Id=new ElementId(40)});
  ExternalFileUtils.Paths[40]=input.Value<bool>("relative")?System.IO.Path.GetFileName(path):path; ExternalFileUtils.AbsolutePaths[40]=path;
  var request=new JObject{["path"]=path,["reuse_existing_type"]=input.Value<bool>("reuse")};
  var result=new RvtMcp.Plugin.Handlers.LinkRevitModelHandler().Execute(new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}},request.ToString());
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data,typesCreated=RevitLinkType.Created,instancesCreated=RevitLinkInstance.Created});
 }
}
""";
}
