using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// list_sheets pre-indexes schedules and title blocks with two document-wide collectors instead of
/// O(N) per-sheet FilteredElementCollector(doc, sheet.Id) calls (which trigger per-sheet view
/// evaluation and time out on large models with 100+ sheets).
/// </summary>
public class ListSheetsHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Sheets/ListSheetsHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void Lists_sheets_using_document_wide_collectors_and_zero_view_collectors()
    {
        var result = Probe.Value("mixed");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));

        // Key regression guard: zero per-sheet FilteredElementCollector(doc, sheet.Id) calls,
        // and only 3 document-wide collectors (ViewSheet, ScheduleSheetInstance, OST_TitleBlocks).
        Assert.Equal(0, result.Value<int>("viewCollectors"));
        Assert.Equal(3, result.Value<int>("docCollectors"));

        var data = result["data"]!;
        Assert.Equal(3, data.Value<int>("total"));
        Assert.Equal(3, data.Value<int>("returned"));
        Assert.False(data.Value<bool>("limit_hit"));
        Assert.Equal(0, data.Value<int>("skipped"));

        var sheets = (JArray)data["sheets"]!;
        var s1 = sheets.Single(s => s.Value<string>("sheet_number") == "A101");
        Assert.Equal(2, s1.Value<int>("viewport_count"));
        Assert.Equal(2, s1.Value<int>("schedule_count")); // excludes titleblock revision schedule
        Assert.Equal(501, s1["title_block"]!.Value<long>("instance_id")); // first title block on S1
        Assert.Equal(600, s1["title_block"]!.Value<long>("type_id"));
        Assert.Equal("A1 Metric", s1["title_block"]!.Value<string>("family_name"));
        Assert.Equal("Standard", s1["title_block"]!.Value<string>("type_name"));
        Assert.Equal(new[] { 700L }, s1["revision_ids"]!.Select(x => (long)x).ToArray());
        Assert.Equal("Rev A", s1["revisions"]![0]!.Value<string>("description"));

        var s2 = sheets.Single(s => s.Value<string>("sheet_number") == "A102");
        Assert.Equal(0, s2.Value<int>("viewport_count"));
        Assert.Equal(0, s2.Value<int>("schedule_count"));
        Assert.Equal(503, s2["title_block"]!.Value<long>("instance_id"));
        Assert.Equal("A1 Metric", s2["title_block"]!.Value<string>("family_name"));
        Assert.Equal(new[] { 700L }, s2["revision_ids"]!.Select(x => (long)x).ToArray());

        var placeholder = sheets.Single(s => s.Value<string>("sheet_number") == "P001");
        Assert.True(placeholder.Value<bool>("is_placeholder"));
        Assert.Equal(0, placeholder.Value<int>("viewport_count"));
        Assert.Equal(0, placeholder.Value<int>("schedule_count"));
        Assert.Equal(JTokenType.Null, placeholder["title_block"]!.Type);
        Assert.Empty((JArray)placeholder["revisions"]!);

        // Shared titleblock FamilySymbol (600) and shared Revision (700) are each fetched once across both sheets.
        Assert.Equal(2, result.Value<int>("getElementCalls"));
    }

    [Fact]
    public void Many_sheets_keep_collector_count_constant_O_of_1()
    {
        var result = Probe.Value("bulk_50");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("viewCollectors"));
        Assert.Equal(3, result.Value<int>("docCollectors"));
        Assert.Equal(50, result["data"]!.Value<int>("returned"));
    }

    [Fact]
    public void All_placeholders_skip_schedule_and_titleblock_collectors()
    {
        var result = Probe.Value("placeholders_only");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("viewCollectors"));
        Assert.Equal(1, result.Value<int>("docCollectors"));
        Assert.Equal(1, result["data"]!.Value<int>("returned"));
    }

    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID=-1, OST_TitleBlocks=-2000280 }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id){IntegerValue=id;}
  public static ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue;
  public override int GetHashCode()=>IntegerValue;
  public static bool operator==(ElementId a,ElementId b)=>Equals(a,b);
  public static bool operator!=(ElementId a,ElementId b)=>!Equals(a,b);
 }
 public class Category { public ElementId Id; public string Name; }
 public class Element {
  public ElementId Id;
  public string Name="";
  public Category Category;
  public ElementId OwnerViewId=ElementId.InvalidElementId;
  public ElementId TypeId=ElementId.InvalidElementId;
  public ElementId GetTypeId()=>TypeId;
 }
 public class ElementType:Element { public string FamilyName=""; }
 public class FamilySymbol:ElementType {}
 public class FamilyInstance:Element {}
 public class ScheduleSheetInstance:Element { public bool IsTitleblockRevisionSchedule; }
 public class Revision:Element { public int SequenceNumber; public string RevisionNumber=""; public string Description=""; }
 public class View:Element {}
 public class ViewSheet:View {
  public string SheetNumber="";
  public bool IsPlaceholder;
  public List<ElementId> Viewports=new List<ElementId>();
  public List<ElementId> Revisions=new List<ElementId>();
  public ICollection<ElementId> GetAllViewports()=>Viewports;
  public ICollection<ElementId> GetAllRevisionIds()=>Revisions;
  public ICollection<ElementId> GetAdditionalRevisionIds()=>Revisions;
 }
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>();
  public int DocCollectors, ViewCollectors, GetElementCalls;
  public T Add<T>(T e) where T:Element { Items[e.Id.IntegerValue]=e; return e; }
  public Element GetElement(ElementId id) {
   GetElementCalls++;
   return id!=null&&Items.TryGetValue(id.IntegerValue,out var e)?e:null;
  }
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private readonly Document Doc;
  private readonly ElementId ViewId;
  private readonly List<Func<Element,bool>> Rules=new List<Func<Element,bool>>();
  public FilteredElementCollector(Document doc){ Doc=doc; doc.DocCollectors++; }
  public FilteredElementCollector(Document doc, ElementId viewId){ Doc=doc; ViewId=viewId; doc.ViewCollectors++; }
  public FilteredElementCollector OfClass(Type t){ Rules.Add(e=>t.IsInstanceOfType(e)); return this; }
  public FilteredElementCollector OfCategory(BuiltInCategory bic){ Rules.Add(e=>e.Category!=null&&e.Category.Id.IntegerValue==(int)bic); return this; }
  public FilteredElementCollector WhereElementIsNotElementType(){ Rules.Add(e=>!(e is ElementType)); return this; }
  public IEnumerator<Element> GetEnumerator()=>Doc.Items.Values
   .Where(e=>ViewId==null||Equals(e.OwnerViewId,ViewId))
   .Where(e=>Rules.All(r=>r(e)))
   .ToList().GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
 }
}
namespace Autodesk.Revit.UI {
 public class UIDocument { public Document Document; }
 public class UIApplication { public UIDocument ActiveUIDocument; }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult {
  public bool Success; public string Error; public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document();
  var tbCat=new Category{Id=new ElementId((int)BuiltInCategory.OST_TitleBlocks),Name="Title Blocks"};
  var tbType=doc.Add(new FamilySymbol{Id=new ElementId(600),FamilyName="A1 Metric",Name="Standard",Category=tbCat});
  var rev=doc.Add(new Revision{Id=new ElementId(700),SequenceNumber=1,RevisionNumber="1",Description="Rev A"});

  if(scenario=="mixed"){
   var s1=doc.Add(new ViewSheet{Id=new ElementId(101),SheetNumber="A101",Name="Plan",Viewports={new ElementId(1),new ElementId(2)},Revisions={rev.Id}});
   var s2=doc.Add(new ViewSheet{Id=new ElementId(102),SheetNumber="A102",Name="Section",Revisions={rev.Id}});
   doc.Add(new ViewSheet{Id=new ElementId(103),SheetNumber="P001",Name="Placeholder",IsPlaceholder=true});

   doc.Add(new ScheduleSheetInstance{Id=new ElementId(401),OwnerViewId=s1.Id,IsTitleblockRevisionSchedule=false});
   doc.Add(new ScheduleSheetInstance{Id=new ElementId(402),OwnerViewId=s1.Id,IsTitleblockRevisionSchedule=false});
   doc.Add(new ScheduleSheetInstance{Id=new ElementId(403),OwnerViewId=s1.Id,IsTitleblockRevisionSchedule=true});
   doc.Add(new ScheduleSheetInstance{Id=new ElementId(404),OwnerViewId=new ElementId(999),IsTitleblockRevisionSchedule=false});

   doc.Add(new FamilyInstance{Id=new ElementId(501),Category=tbCat,OwnerViewId=s1.Id,TypeId=tbType.Id});
   doc.Add(new FamilyInstance{Id=new ElementId(502),Category=tbCat,OwnerViewId=s1.Id,TypeId=tbType.Id});
   doc.Add(new FamilyInstance{Id=new ElementId(503),Category=tbCat,OwnerViewId=s2.Id,TypeId=tbType.Id});
  } else if(scenario=="bulk_50"){
   for(int i=0;i<50;i++){
    var sid=new ElementId(1000+i);
    doc.Add(new ViewSheet{Id=sid,SheetNumber=$"S{i:D3}",Name=$"Sheet {i}",Revisions={rev.Id}});
    doc.Add(new FamilyInstance{Id=new ElementId(2000+i),Category=tbCat,OwnerViewId=sid,TypeId=tbType.Id});
    doc.Add(new ScheduleSheetInstance{Id=new ElementId(3000+i),OwnerViewId=sid,IsTitleblockRevisionSchedule=false});
   }
  } else if(scenario=="placeholders_only"){
   doc.Add(new ViewSheet{Id=new ElementId(103),SheetNumber="P001",Name="Placeholder",IsPlaceholder=true});
  }

  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var r=new RvtMcp.Plugin.Handlers.ListSheetsHandler().Execute(app,"{}");
  return JObject.FromObject(new{
   success=r.Success,
   error=r.Error,
   data=r.Data,
   docCollectors=doc.DocCollectors,
   viewCollectors=doc.ViewCollectors,
   getElementCalls=doc.GetElementCalls
  }).ToString();
 }
}
""";
}
