using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// On a workshared model Revit does not bring back a deleted view, view template or family when the group around the delete
/// is rolled back, so inside a batch these tools refuse the delete before it commits.
/// </summary>
public class WorksharedBatchDeleteHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Elements/WorksharedBatchDelete.cs",
        "src/shared/Handlers/Elements/DeleteElementHandler.cs",
        "src/shared/Handlers/Views/DeleteViewTemplateHandler.cs",
        "src/shared/Handlers/Families/UnloadFamilyHandler.cs",
        "src/shared/Handlers/Workflows/WorkflowViewCleanupHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    // The model: level 1 with plan view 2, view template 3, wall 4, link type 5, family 21 with type 20.
    public static TheoryData<string, string, string> Deletes => new()
    {
        { "delete_element", "{'elementIds':[1]}", "'Plan' 2" },
        { "delete_element", "{'elementIds':[4,2]}", "'Plan' 2" },
        { "delete_view_template", "{'templateId':3,'dryRun':false}", "'Template' 3" },
        { "unload_family", "{'family_id':'21'}", "'Chair' 21" },
        { "workflow_view_cleanup", "{'delete_empty_views':true,'dry_run':false}", "'Plan' 2" },
    };

    [Theory]
    [MemberData(nameof(Deletes))]
    public void A_batch_on_a_workshared_model_refuses_the_delete_before_it_commits(string tool, string request, string named)
    {
        var result = Run(tool, request, "batch workshared");
        Assert.False(result.Value<bool>("success"));
        Assert.StartsWith("WORKSHARED_DELETE_IN_BATCH: this would delete 1 views or families (" + named + ")", result.Value<string>("error"));
        Assert.Empty(result["missing"]!);
        Assert.Equal(0, result.Value<int>("commits"));
    }

    [Theory]
    [MemberData(nameof(Deletes))]
    public void It_is_refused_too_when_the_central_model_cannot_be_reached(string tool, string request, string named)
    {
        var result = Run(tool, request, "batch workshared offline");
        Assert.StartsWith("WORKSHARED_DELETE_IN_BATCH: this would delete 1 views or families (" + named + ")", result.Value<string>("error"));
        Assert.Empty(result["missing"]!);
        Assert.Equal(0, result.Value<int>("commits"));
    }

    [Theory]
    [InlineData("workshared")] // not in a batch: Revit Undo restores it
    [InlineData("batch")] // no worksharing
    [InlineData("batch workshared detached")]
    [InlineData("batch workshared new")] // the views and families are not in the central model yet
    public void Elsewhere_the_same_deletes_still_run(string state)
    {
        foreach (var row in Deletes)
        {
            var result = Run((string)row[0], (string)row[1], state);
            Assert.True(result.Value<bool>("success"), row[0] + ": " + result.Value<string>("error"));
            Assert.NotEmpty(result["missing"]!);
            Assert.Equal(1, result.Value<int>("commits"));
        }
    }

    [Fact]
    public void Elements_that_do_come_back_are_deleted_in_the_batch_after_the_trial()
    {
        var wall = Run("delete_element", "{'elementIds':[4,99]}", "batch workshared");
        Assert.Equal(new[] { 4 }, wall["missing"]!.Values<int>());
        Assert.Equal(new[] { 4 }, wall["data"]!["deletedIds"]!.Values<int>());
        Assert.Equal(new[] { 99 }, wall["data"]!["failedIds"]!.Values<int>());
    }

    // Revit removes a link outside the transaction: a trial would remove it for real, and the delete would then not find it.
    [Fact]
    public void A_link_type_gets_no_trial_delete()
    {
        var result = Run("delete_element", "{'elementIds':[5]}", "batch workshared");
        Assert.Equal(new[] { 5 }, result["data"]!["deletedIds"]!.Values<int>());
        Assert.Empty(result["data"]!["failedIds"]!);
    }

    private static JObject Run(string tool, string request, string state) => Probe.Value(tool + "|" + request + "|" + state);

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
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static readonly ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue; public override int GetHashCode()=>IntegerValue; }
 public class Category { public string Name; }
 public class Element {
  public bool Alive=true; private ElementId _id; public string Name; public Category Category; public ElementId TypeId;
  // A wrapper of a deleted element stays invalid, also after the delete is rolled back.
  public ElementId Id { get=>Alive?_id:throw new InvalidOperationException("invalid object"); set=>_id=value; }
  public ElementId GetTypeId()=>TypeId;
  public Element Fresh(){ var copy=(Element)MemberwiseClone(); copy.Alive=true; return copy; }
 }
 public class Level:Element {} public class RevitLinkType:Element {} public class CADLinkType:Element {} public class FamilyInstance:Element {}
 public class Viewport:Element { public ElementId ViewId; } public class ScheduleSheetInstance:Element { public ElementId ScheduleId; }
 public class Family:Element { public bool IsInPlace=>false; public bool IsEditable=>true; public List<int> Types=new List<int>(); public ISet<ElementId> GetFamilySymbolIds()=>new HashSet<ElementId>(Types.Select(t=>new ElementId(t))); }
 public class FamilySymbol:Element {}
 public enum ViewType { FloorPlan, DrawingSheet, Schedule, ColumnSchedule }
 public class View:Element { public bool IsTemplate; public ElementId ViewTemplateId=ElementId.InvalidElementId; public ViewType ViewType; public bool CanBePrinted=>!IsTemplate; public ICollection<ElementId> GetDependentViewIds()=>new List<ElementId>(); }
 public enum SectionType { Body } public class SectionData { public int NumberOfRows; } public class TableData { public SectionData GetSectionData(SectionType t)=>null; }
 public class ViewSchedule:View { public TableData GetTableData()=>null; }
 public enum ModelUpdatesStatus { CurrentWithCentral, NotYetInCentral }
 public static class WorksharingUtils { public static ModelUpdatesStatus GetModelUpdatesStatus(Document d,ElementId id)=>d.Offline?throw new InvalidOperationException("central not reachable"):d.New?ModelUpdatesStatus.NotYetInCentral:ModelUpdatesStatus.CurrentWithCentral; }
 public class Document {
  public bool IsWorkshared,IsDetached,New,Offline; public View ActiveView=>null; public int Commits; public Dictionary<int,Element> Elements=new Dictionary<int,Element>(); public Dictionary<int,Element> Before;
  public T Add<T>(int id,string name,T element) where T:Element { element.Id=new ElementId(id); element.Name=name; Elements[id]=element; return element; }
  public Element GetElement(ElementId id)=>Elements.TryGetValue(id.IntegerValue,out var e)?e:null;
  public ICollection<ElementId> Delete(ICollection<ElementId> ids)=>ids.SelectMany(Delete).ToList();
  public ICollection<ElementId> Delete(ElementId id){
   if(Before==null)throw new InvalidOperationException("no transaction");
   var element=GetElement(id)??throw new ArgumentException("not found"); var gone=new List<int>{id.IntegerValue};
   if(element is Level)gone.Add(2);
   if(element is Family family)gone.AddRange(family.Types);
   foreach(var g in gone){ if(Elements.TryGetValue(g,out var e)){e.Alive=false;Elements.Remove(g);} if(element is RevitLinkType)Before.Remove(g); }
   return gone.Select(g=>new ElementId(g)).ToList();
  }
 }
 public enum TransactionStatus { Committed, RolledBack }
 public class FailureHandlingOptions { public bool Clear; public FailureHandlingOptions SetClearAfterRollback(bool clear){Clear=clear;return this;} }
 public class Transaction:IDisposable {
  private readonly Document _doc; private FailureHandlingOptions _options=new FailureHandlingOptions();
  public Transaction(Document doc,string name){_doc=doc;}
  public void Start(){ if(_doc.Before!=null)throw new InvalidOperationException("nested transaction"); _doc.Before=new Dictionary<int,Element>(_doc.Elements); }
  public bool HasStarted()=>_doc.Before!=null;
  public FailureHandlingOptions GetFailureHandlingOptions()=>_options; public void SetFailureHandlingOptions(FailureHandlingOptions o){_options=o;}
  public TransactionStatus Commit(){ _doc.Before=null; _doc.Commits++; return TransactionStatus.Committed; }
  public TransactionStatus RollBack(){ _doc.Elements=_doc.Before.ToDictionary(p=>p.Key,p=>p.Value.Alive?p.Value:p.Value.Fresh()); _doc.Before=null; return TransactionStatus.RolledBack; }
  public void Dispose(){ if(HasStarted())RollBack(); }
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private IEnumerable<Element> _items; public FilteredElementCollector(Document doc){_items=doc.Elements.Values.ToList();}
  public FilteredElementCollector OfClass(Type type){_items=_items.Where(type.IsInstanceOfType);return this;}
  public FilteredElementCollector WhereElementIsNotElementType()=>this;
  public IEnumerator<Element> GetEnumerator()=>_items.GetEnumerator(); IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin.Failures { public static class FailureControl { public static bool IsInBatch; public static bool IsInPreview; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand { CommandResult Execute(UIApplication app,string paramsJson); }
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
namespace RvtMcp.Plugin.Handlers {
 public static class WorkflowSupport {
  public static JObject ParseParams(string json)=>JObject.Parse(json);
  public static JObject Step(string name,string tool,string status,string summary,object result,string error=null)=>new JObject{["status"]=status,["error"]=error};
  public static JObject Rollback(string strategy,bool rolledBack,string reason)=>new JObject{["rolled_back"]=rolledBack};
  public static JObject Envelope(string workflow,bool dryRun,string status,JArray steps,IEnumerable<long> created,IEnumerable<long> modified,IEnumerable<string> warnings,JObject rollback)=>new JObject{["status"]=status,["steps"]=steps};
  public static JArray ToJArray(IEnumerable<long> ids)=>new JArray(ids);
  public static string NormalizeName(string name)=>name;
 }
}
public static class Probe {
 public static string Run(string scenario){
  var part=scenario.Split('|'); var state=part[2].Split(' ');
  var doc=new Document{IsWorkshared=state.Contains("workshared"),IsDetached=state.Contains("detached"),New=state.Contains("new"),Offline=state.Contains("offline")};
  doc.Add(1,"Level",new Level()); doc.Add(2,"Plan",new View()); doc.Add(3,"Template",new View{IsTemplate=true}); doc.Add(4,"Wall",new Element()); doc.Add(5,"Link",new RevitLinkType());
  doc.Add(21,"Chair",new Family{Types={20}}); doc.Add(20,"Chair type",new FamilySymbol());
  var all=doc.Elements.Keys.ToList();
  RvtMcp.Plugin.Failures.FailureControl.IsInBatch=state.Contains("batch");
  var handler=new RvtMcp.Plugin.IRevitCommand[]{new RvtMcp.Plugin.Handlers.DeleteElementHandler(),new RvtMcp.Plugin.Handlers.DeleteViewTemplateHandler(),new RvtMcp.Plugin.Handlers.UnloadFamilyHandler(),
   new RvtMcp.Plugin.Handlers.WorkflowViewCleanupHandler()}.Single(h=>(string)h.GetType().GetProperty("Name").GetValue(h)==part[0]);
  var result=handler.Execute(new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}},part[1]);
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data,commits=doc.Commits,missing=all.Where(id=>!doc.Elements.ContainsKey(id))});
 }
}
""";
}
