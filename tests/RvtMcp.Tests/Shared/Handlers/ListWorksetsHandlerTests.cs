using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// list_worksets used to ask the central model who owns each workset. That blocks Revit while the
/// server answers, covers user worksets only, and gave no owner at all when central was out of reach.
/// It also ran one element collector per workset to count elements.
/// </summary>
public class ListWorksetsHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Organization/ListWorksetsHandler.cs" }));

    [Fact]
    public void Reads_owners_from_the_open_model_without_asking_central()
    {
        var result = Probe.Value("{}");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("centralReads"));
        Assert.Equal("userA", Row(result, "Shell").Value<string>("owner"));
        Assert.Equal("userB", Row(result, "View \"Level 1\"").Value<string>("owner"));
        Assert.Null(Row(result, "Interior")["owner"]);
    }

    [Fact]
    public void Counts_elements_of_all_worksets_in_one_pass()
    {
        var result = Probe.Value("{\"includeElementCounts\":true}");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("elementCollectors"));
        Assert.Equal(2, Row(result, "Shell").Value<int>("elementCount"));
        Assert.Equal(1, Row(result, "View \"Level 1\"").Value<int>("elementCount"));
        Assert.Equal(0, Row(result, "Interior").Value<int>("elementCount"));
        Assert.Equal(3, Row(result, "Workset1").Value<int>("elementCount")); // Revit gives the default workset id 0
    }

    [Fact]
    public void Leaves_counts_out_unless_asked()
    {
        var result = Probe.Value("{}");
        Assert.Equal(0, result.Value<int>("elementCollectors"));
        Assert.All(result["data"]!["worksets"]!, row => Assert.Null(row["elementCount"]));
    }

    // Revit answers -1 when no workset is active; that is not the default workset, which can have id 0.
    [Theory]
    [InlineData(0, "Workset1")]
    [InlineData(10, "Shell")]
    [InlineData(-1, null)]
    public void Tells_the_default_workset_from_no_active_workset(int active, string name)
    {
        var data = Probe.Value("{\"active\":" + active + "}")["data"]!;
        Assert.Equal(active < 0 ? null : active, data.Value<int?>("activeWorksetId"));
        Assert.Equal(name, data.Value<string>("activeWorksetName"));
    }

    private static JToken Row(JObject result, string name) =>
        result["data"]!["worksets"]!.Single(row => row.Value<string>("name") == name);

    // Central is out of reach here. The parameter filter is doubled only so that a collector per workset would show up
    // in elementCollectors instead of failing to compile.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
namespace Autodesk.Revit.DB {
 public class ElementId { public ElementId(BuiltInParameter p){} }
 public enum BuiltInParameter { ELEM_PARTITION_PARAM }
 public enum WorksetKind { OtherWorkset,FamilyWorkset,StandardWorkset,ViewWorkset,UserWorkset }
 public class WorksetId { public int IntegerValue; public WorksetId(int id){IntegerValue=id;} }
 public class WorksetPreview { public WorksetId Id; public string Name,Owner; }
 public class Workset:WorksetPreview { public WorksetKind Kind; public bool IsOpen,IsEditable; }
 public class WorksetTable {
  public List<Workset> All; public int Active; public WorksetId GetActiveWorksetId()=>new WorksetId(Active);
  public Workset GetWorkset(WorksetId id)=>All.First(w=>w.Id.IntegerValue==id.IntegerValue);
 }
 public class ModelPath {}
 public static class WorksharingUtils {
  public static int Reads;
  public static IList<WorksetPreview> GetUserWorksetInfo(ModelPath path){Reads++;throw new InvalidOperationException("central not reachable");}
 }
 public class Element { public WorksetId WorksetId; }
 public class Document {
  public bool IsWorkshared=true; public WorksetTable Table; public List<Element> Elements=new List<Element>();
  public WorksetTable GetWorksetTable()=>Table; public ModelPath GetWorksharingCentralModelPath()=>new ModelPath();
 }
 public class FilteredWorksetCollector { private Document Doc; public FilteredWorksetCollector(Document doc){Doc=doc;} public IList<Workset> ToWorksets()=>Doc.Table.All; }
 public class ParameterValueProvider { public ParameterValueProvider(ElementId id){} }
 public class FilterNumericEquals {}
 public class FilterIntegerRule { public int Value; public FilterIntegerRule(ParameterValueProvider p,FilterNumericEquals e,int value){Value=value;} }
 public class ElementParameterFilter { public int Value; public ElementParameterFilter(FilterIntegerRule rule){Value=rule.Value;} }
 public class FilteredElementCollector:IEnumerable<Element> {
  public static int Created; private IEnumerable<Element> Elements;
  public FilteredElementCollector(Document doc){Created++;Elements=doc.Elements;}
  public FilteredElementCollector WhereElementIsNotElementType()=>this;
  public FilteredElementCollector WherePasses(ElementParameterFilter f){Elements=Elements.Where(e=>e.WorksetId.IntegerValue==f.Value).ToList();return this;}
  public int GetElementCount()=>Elements.Count();
  public IEnumerator<Element> GetEnumerator()=>Elements.GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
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
 public static string Run(string request){
  WorksharingUtils.Reads=0;FilteredElementCollector.Created=0;
  Func<int,string,WorksetKind,string,Workset> workset=(id,name,kind,owner)=>new Workset{Id=new WorksetId(id),Name=name,Kind=kind,Owner=owner,IsOpen=true};
  var doc=new Document{Table=new WorksetTable{Active=Newtonsoft.Json.Linq.JObject.Parse(request).Value<int?>("active")??0,All=new List<Workset>{
   workset(0,"Workset1",WorksetKind.UserWorkset,""),workset(10,"Shell",WorksetKind.UserWorkset,"userA"),workset(11,"Interior",WorksetKind.UserWorkset,""),workset(12,"View \"Level 1\"",WorksetKind.ViewWorkset,"userB")}}};
  foreach(var id in new[]{10,12,0,10,-1,0,0})doc.Elements.Add(new Element{WorksetId=new WorksetId(id)});
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var result=new RvtMcp.Plugin.Handlers.ListWorksetsHandler().Execute(app,request);
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,centralReads=WorksharingUtils.Reads,elementCollectors=FilteredElementCollector.Created,data=result.Data});
 }
}
""";
}
