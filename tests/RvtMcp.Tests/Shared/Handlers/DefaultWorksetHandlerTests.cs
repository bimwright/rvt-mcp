using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Revit can give the default workset, "Workset1", id 0. The read tools took 0 for "no workset", so elements on it
/// showed none. A model without worksharing has no worksets to show, whatever id Element.WorksetId answers.
/// The same id in assign_elements_to_workset is covered by <see cref="ParameterWriteHandlerTests"/>.
/// </summary>
public class DefaultWorksetHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Elements/GetElementDetailsHandler.cs",
        "src/shared/Handlers/Organization/GetAssemblyMembersHandler.cs",
        "src/shared/Infrastructure/Responses/ResponsePaging.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    // The elements are on worksets 0 (Workset1), 10 (Shell) and -1 (none).
    [Theory]
    [InlineData(true, new object?[] { 0, 10, null }, new[] { "Workset1", "Shell", null })]
    [InlineData(false, new object?[] { null, null, null }, new string?[] { null, null, null })]
    public void Element_details_show_the_default_workset_only_in_a_workshared_model(bool workshared, object?[] ids, string?[] names)
    {
        var elements = Read("details", workshared)["elements"]!;
        Assert.Equal(ids, elements.Select(e => (object?)e.Value<int?>("worksetId")));
        Assert.Equal(names, elements.Select(e => e.Value<string>("worksetName")));
    }

    [Theory]
    [InlineData(true, new object?[] { 0, 10, null })]
    [InlineData(false, new object?[] { null, null, null })]
    public void Assembly_members_show_the_default_workset_only_in_a_workshared_model(bool workshared, object?[] ids)
        => Assert.Equal(ids, Read("members", workshared)["members"]!.Select(m => (object?)m.Value<int?>("worksetId")));

    private static JToken Read(string tool, bool workshared)
    {
        var result = Probe.Value(tool + (workshared ? "|workshared" : "|plain"));
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        return result["data"]!;
    }

    private const string Seam = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static readonly ElementId InvalidElementId=new ElementId(-1); }
 public class WorksetId { public int IntegerValue; public WorksetId(int id){IntegerValue=id;} }
 public class Workset { public WorksetId Id; public string Name; }
 public class WorksetTable {
  public Workset GetWorkset(WorksetId id)=>new[]{new Workset{Id=new WorksetId(0),Name="Workset1"},new Workset{Id=new WorksetId(10),Name="Shell"}}.First(w=>w.Id.IntegerValue==id.IntegerValue);
 }
 public class XYZ { public double X,Y,Z; }
 public class BoundingBoxXYZ { public XYZ Min,Max; }
 public class Curve { public bool IsBound; public double Length; public XYZ GetEndPoint(int end)=>null; }
 public class Location {} public class LocationPoint:Location { public XYZ Point; } public class LocationCurve:Location { public Curve Curve; }
 public class Category { public ElementId Id; public string Name; }
 public class View:Element {} public class DesignOption:Element {}
 public class Element {
  public ElementId Id,LevelId,GroupId,AssemblyInstanceId,OwnerViewId,CreatedPhaseId,DemolishedPhaseId; public string UniqueId,Name; public bool Pinned;
  public Category Category; public DesignOption DesignOption; public Location Location; public WorksetId WorksetId;
  public ElementId GetTypeId()=>null; public BoundingBoxXYZ get_BoundingBox(View view)=>null;
 }
 public class AssemblyInstance:Element { public ICollection<ElementId> Members; public ICollection<ElementId> GetMemberIds()=>Members; }
 public class Document {
  public bool IsWorkshared; public List<Element> Elements=new List<Element>();
  public Element GetElement(ElementId id)=>Elements.FirstOrDefault(e=>e.Id.IntegerValue==id.IntegerValue);
  public WorksetTable GetWorksetTable()=>IsWorkshared?new WorksetTable():throw new InvalidOperationException("not workshared");
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand { CommandResult Execute(UIApplication app,string paramsJson); }
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 public static string Run(string scenario){
  var part=scenario.Split('|');
  var doc=new Document{IsWorkshared=part[1]=="workshared"};
  var worksets=new[]{0,10,-1};
  for(var i=0;i<worksets.Length;i++)doc.Elements.Add(new Element{Id=new ElementId(100+i),Name="Wall "+i,WorksetId=new WorksetId(worksets[i])});
  doc.Elements.Add(new AssemblyInstance{Id=new ElementId(200),Name="Assembly",Members=doc.Elements.Select(e=>e.Id).ToList()});
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var result=part[0]=="details"
   ?new RvtMcp.Plugin.Handlers.GetElementDetailsHandler().Execute(app,"{'elementIds':[100,101,102]}")
   :new RvtMcp.Plugin.Handlers.GetAssemblyMembersHandler().Execute(app,"{'assemblyId':200}");
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data});
 }
}
""";
}
