using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

// Live Revit 2022 (2026-12-10): dependentElementIds of a wall listed the wall itself, because
// Element.GetDependentElements includes the element it is called on.
public class GetElementRelationshipsHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Elements/GetElementRelationshipsHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Fact]
    public void Element_is_not_listed_as_its_own_dependent()
    {
        var element = Probe.Value("wall")["data"]!["elements"]![0]!;
        Assert.Equal(new long[] { 11, 12 }, element["dependentElementIds"]!.Values<long>().ToArray());
    }

    private const string Seam = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class ElementFilter {}
 public class DesignOption : Element {}
 public class Element { public ElementId Id; public string Name=""; public Category Category;
  public ElementId GroupId=ElementId.InvalidElementId, AssemblyInstanceId=ElementId.InvalidElementId, OwnerViewId=ElementId.InvalidElementId;
  public DesignOption DesignOption; public List<ElementId> Dependents=new List<ElementId>();
  public ElementId GetTypeId()=>ElementId.InvalidElementId; public IList<ElementId> GetDependentElements(ElementFilter f)=>Dependents; }
 public class Category { public string Name; }
 public class GroupType : Element {}
 public class Group : Element { public GroupType GroupType; }
 public class FamilyInstance : Element { public Element Host; public FamilyInstance SuperComponent; public ICollection<ElementId> GetSubComponentIds()=>new List<ElementId>(); }
 public class Document { public Dictionary<int,Element> Elements=new Dictionary<int,Element>();
  public Element GetElement(ElementId id)=>Elements.TryGetValue(id.IntegerValue,out var e)?e:null; }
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
  var doc=new Document();
  var wall=new Element{Id=new ElementId(10),Name="Wall"};
  wall.Dependents.AddRange(new[]{new ElementId(10),new ElementId(11),new ElementId(12)});
  doc.Elements[10]=wall;
  var result=new RvtMcp.Plugin.Handlers.GetElementRelationshipsHandler().Execute(new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}},new JObject{["elementIds"]=new JArray(10)}.ToString());
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data});
 }
}
""";
}
