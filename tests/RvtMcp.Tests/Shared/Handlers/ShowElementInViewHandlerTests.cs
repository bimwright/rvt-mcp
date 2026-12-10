using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// show_element_in_view passed every id to UIDocument.ShowElements. For an element the active view
/// does not show, Revit searches other views or opens a modal "There is no open view that shows any
/// of the highlighted elements" question, and every later call waits behind it (live Revit 2022,
/// 2026-12-10). The handler now zooms only to what the active view shows and names the rest.
/// </summary>
public class ShowElementInViewHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Elements/ShowElementInViewHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Fact]
    public void Element_not_shown_by_the_view_is_never_passed_to_ShowElements()
    {
        var result = Probe.Value("hidden_only");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("showElementsCalls"));
        Assert.False(result["data"]!.Value<bool>("zoomed"));
        Assert.Equal(new long[] { 20 }, result["data"]!["not_visible_in_view_ids"]!.Values<long>().ToArray());
        Assert.Contains("view_id", result["data"]!.Value<string>("note"));
        Assert.Equal(new long[] { 20 }, result["selected"]!.Values<long>().ToArray());
    }

    [Fact]
    public void Mixed_request_zooms_to_the_visible_element_and_lists_the_other()
    {
        var result = Probe.Value("mixed");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(new long[] { 10 }, result["shown"]!.Values<long>().ToArray());
        Assert.True(result["data"]!.Value<bool>("zoomed"));
        Assert.Equal(new long[] { 20 }, result["data"]!["not_visible_in_view_ids"]!.Values<long>().ToArray());
    }

    [Fact]
    public void Visible_elements_zoom_without_a_note()
    {
        var result = Probe.Value("visible_only");
        Assert.Equal(new long[] { 10 }, result["shown"]!.Values<long>().ToArray());
        Assert.Empty(result["data"]!["not_visible_in_view_ids"]!);
        Assert.Null(result["data"]!.Value<string>("note"));
    }

    [Fact]
    public void View_id_that_is_not_a_view_is_refused_before_selecting()
    {
        var result = Probe.Value("bad_view");
        Assert.False(result.Value<bool>("success"));
        Assert.Equal("view_id 10 is not a view that can be opened.", result.Value<string>("error"));
        Assert.Empty(result["selected"]!);
        Assert.Equal(0, result.Value<int>("showElementsCalls"));
    }

    [Fact]
    public void Requested_view_is_activated_before_checking_visibility()
    {
        var result = Probe.Value("activate_other_view");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(200, result["data"]!.Value<long>("activated_view_id"));
        Assert.Equal(new long[] { 20 }, result["shown"]!.Values<long>().ToArray());
    }

    // Doubles the active view, its visible-element collector, selection and ShowElements only.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.Exceptions { public class ApplicationException:Exception {} }
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class Element { public ElementId Id; }
 public class View:Element { public bool IsTemplate; public HashSet<int> Shows=new HashSet<int>(); }
 public class Document {
  public List<Element> Elements=new List<Element>();
  public Element GetElement(ElementId id)=>Elements.FirstOrDefault(e=>e.Id.IntegerValue==id.IntegerValue);
 }
 public class ElementIdSetFilter { public ICollection<ElementId> Ids; public ElementIdSetFilter(ICollection<ElementId> ids){Ids=ids;} }
 public class FilteredElementCollector {
  private Document Doc; private View View; private ElementIdSetFilter Filter;
  public FilteredElementCollector(Document doc,ElementId viewId){Doc=doc;View=(View)doc.GetElement(viewId);}
  public FilteredElementCollector WherePasses(ElementIdSetFilter f){Filter=f;return this;}
  public ICollection<ElementId> ToElementIds()=>Filter.Ids.Where(id=>View.Shows.Contains(id.IntegerValue)).ToList();
 }
}
namespace Autodesk.Revit.UI {
 public class Selection { public List<int> Ids=new List<int>(); public void SetElementIds(ICollection<ElementId> ids){Ids=ids.Select(i=>i.IntegerValue).ToList();} }
 public class UIDocument {
  public Document Document; public View ActiveView; public Selection Selection=new Selection();
  public int ShowCalls; public List<int> Shown=new List<int>();
  public void ShowElements(ICollection<ElementId> ids){ShowCalls++;Shown.AddRange(ids.Select(i=>i.IntegerValue));}
 }
 public class UIApplication { public UIDocument ActiveUIDocument; }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document();
  var plan=new View{Id=new ElementId(100)}; plan.Shows.Add(10);
  var other=new View{Id=new ElementId(200)}; other.Shows.Add(20);
  doc.Elements.AddRange(new Element[]{plan,other,new Element{Id=new ElementId(10)},new Element{Id=new ElementId(20)}});
  var uidoc=new UIDocument{Document=doc,ActiveView=plan};
  var request=new JObject();
  switch(scenario){
   case "hidden_only": request["element_ids"]=new JArray(20); break;
   case "mixed": request["element_ids"]=new JArray(10,20); break;
   case "visible_only": request["element_ids"]=new JArray(10); break;
   case "bad_view": request["element_ids"]=new JArray(10); request["view_id"]=10; break;
   case "activate_other_view": request["element_ids"]=new JArray(20); request["view_id"]=200; break;
  }
  var result=new RvtMcp.Plugin.Handlers.ShowElementInViewHandler().Execute(new UIApplication{ActiveUIDocument=uidoc},request.ToString());
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data,
   showElementsCalls=uidoc.ShowCalls,shown=uidoc.Shown,selected=uidoc.Selection.Ids});
 }
}
""";
}
