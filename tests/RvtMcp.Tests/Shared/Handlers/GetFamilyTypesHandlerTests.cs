using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// get_available_family_types lists loadable FamilySymbols only: excludes In-Place families
/// (which cannot be placed via create_point_based_element) and adds a guidance note when
/// the requested category matches system family types in the model.
/// </summary>
public class GetFamilyTypesHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Families/GetFamilyTypesHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void Unfiltered_query_excludes_inplace_families_and_omits_note()
    {
        var result = Probe.Value("{}");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));

        var data = (JObject)result["data"]!;
        Assert.Equal(2, data.Value<int>("totalCategories"));
        Assert.Equal(2, data.Value<int>("totalTypes"));
        Assert.Null(data["note"]);

        var categoryNames = data["categories"]!.Select(c => c.Value<string>("category")).ToArray();
        Assert.Equal(new[] { "Doors", "Pipe Accessories" }, categoryNames);
    }

    [Fact]
    public void Filtering_system_category_excludes_inplace_wall_and_returns_system_family_note()
    {
        var result = Probe.Value(new JObject { ["category"] = "Walls" }.ToString());
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));

        var data = (JObject)result["data"]!;
        Assert.Equal(0, data.Value<int>("totalCategories"));
        Assert.Equal(0, data.Value<int>("totalTypes"));
        Assert.Empty((JArray)data["categories"]!);

        var note = data.Value<string>("note");
        Assert.NotNull(note);
        Assert.Contains("Walls", note);
        Assert.Contains("revit_list_loaded_families", note);
        Assert.Contains("revit_list_family_types_in_family", note);
    }

    [Fact]
    public void Partial_filter_matching_both_loadable_and_system_categories_keeps_loadable_results_and_adds_note()
    {
        var result = Probe.Value(new JObject { ["category"] = "Pipe" }.ToString());
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));

        var data = (JObject)result["data"]!;
        Assert.Equal(1, data.Value<int>("totalCategories"));
        Assert.Equal(1, data.Value<int>("totalTypes"));
        Assert.Equal("Pipe Accessories", data["categories"]![0]!.Value<string>("category"));

        var note = data.Value<string>("note");
        Assert.NotNull(note);
        Assert.Contains("Pipes", note);
    }

    [Fact]
    public void Filtering_loadable_only_category_omits_system_note()
    {
        var result = Probe.Value(new JObject { ["category"] = "Doors" }.ToString());
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));

        var data = (JObject)result["data"]!;
        Assert.Equal(1, data.Value<int>("totalCategories"));
        Assert.Equal(1, data.Value<int>("totalTypes"));
        Assert.Null(data["note"]);
    }

    [Fact]
    public void Empty_params_succeed_and_invalid_json_fails_cleanly()
    {
        var empty = Probe.Value("");
        Assert.True(empty.Value<bool>("success"), empty.Value<string>("error"));

        var bad = Probe.Value("{not-json");
        Assert.False(bad.Value<bool>("success"));
        Assert.Contains("JSON object", bad.Value<string>("error"));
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
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id){IntegerValue=id;}
  public static ElementId InvalidElementId=new ElementId(-1);
 }
 public class Category { public ElementId Id; public string Name; }
 public class Element { public ElementId Id; public string Name=""; public Category Category; }
 public class ElementType:Element { public string FamilyName=""; }
 public class Family:Element { public bool IsInPlace; }
 public class FamilySymbol:ElementType { public Family Family; }
 public class WallType:ElementType {}
 public class FloorType:ElementType {}
 public class CeilingType:ElementType {}
 public class RoofType:ElementType {}
 namespace Plumbing { public class PipeType:ElementType {} }
 namespace Mechanical { public class DuctType:ElementType {} }
 namespace Electrical { public class ConduitType:ElementType {} public class CableTrayType:ElementType {} }
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>();
  public T Add<T>(T e) where T:Element { Items[e.Id.IntegerValue]=e; return e; }
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private readonly Document Doc;
  private readonly List<Func<Element,bool>> Rules=new List<Func<Element,bool>>();
  public FilteredElementCollector(Document doc){ Doc=doc; }
  public FilteredElementCollector OfClass(Type t){ Rules.Add(e=>t.IsInstanceOfType(e)); return this; }
  public FilteredElementCollector WhereElementIsElementType(){ Rules.Add(e=>e is ElementType); return this; }
  public IEnumerator<Element> GetEnumerator()=>Doc.Items.Values.Where(e=>Rules.All(r=>r(e))).ToList().GetEnumerator();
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
 public static string Run(string paramsJson){
  var doc=new Document();
  var walls=new Category{Id=new ElementId(-2000011),Name="Walls"};
  var doors=new Category{Id=new ElementId(-2000023),Name="Doors"};
  var pipes=new Category{Id=new ElementId(-2008044),Name="Pipes"};
  var pipeAcc=new Category{Id=new ElementId(-2008055),Name="Pipe Accessories"};

  var inPlaceWallFamily=new Family{Id=new ElementId(10),Name="Dầm BT",IsInPlace=true};
  var loadableDoorFamily=new Family{Id=new ElementId(11),Name="Single Door",IsInPlace=false};
  var loadableValveFamily=new Family{Id=new ElementId(12),Name="Gate Valve",IsInPlace=false};

  doc.Add(new FamilySymbol{Id=new ElementId(20),Name="Dầm BT",FamilyName="Dầm BT",Category=walls,Family=inPlaceWallFamily});
  doc.Add(new FamilySymbol{Id=new ElementId(21),Name="900 x 2100",FamilyName="Single Door",Category=doors,Family=loadableDoorFamily});
  doc.Add(new FamilySymbol{Id=new ElementId(22),Name="DN100",FamilyName="Gate Valve",Category=pipeAcc,Family=loadableValveFamily});
  doc.Add(new WallType{Id=new ElementId(30),Name="Generic 200",FamilyName="Basic Wall",Category=walls});
  doc.Add(new Autodesk.Revit.DB.Plumbing.PipeType{Id=new ElementId(31),Name="Standard",FamilyName="Pipe Types",Category=pipes});

  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var r=new RvtMcp.Plugin.Handlers.GetFamilyTypesHandler().Execute(app,paramsJson);
  return JObject.FromObject(new{success=r.Success,error=r.Error,data=r.Data}).ToString();
 }
}
""";
}
