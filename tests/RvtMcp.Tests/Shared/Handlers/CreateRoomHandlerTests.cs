using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// create_room used to refuse a level that had no floor plan view (NewRoom does not need one),
/// answered an unknown level with a bare "No level found.", and reported Room.Name, which Revit
/// reads back as "name number".
/// </summary>
public class CreateRoomHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[] { "src/shared/Handlers/Rooms/CreateRoomHandler.cs", "src/shared/Infrastructure/RevitCompat.cs" }));

    [Theory]
    [InlineData("unknown_level", "Level 'Level 9' was not found. Levels: Level 1, Level 2.")]
    [InlineData("no_levels", "No level found.")]
    public void Refuses_before_creating_anything(string scenario, string error)
    {
        var result = Probe.Value(scenario);
        Assert.False(result.Value<bool>("success"));
        Assert.Equal(error, result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal(0, result.Value<int>("created"));
    }

    [Theory]
    [InlineData("named_level", "Level 2")]
    [InlineData("level_case", "Level 2")]
    [InlineData("no_level", "Level 1")]
    public void Creates_on_the_level_without_needing_a_plan_view(string scenario, string level)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("created"));
        Assert.Equal(level, result.Value<string>("roomLevel"));
        Assert.Equal(level, result["data"]!.Value<string>("level"));
    }

    [Fact]
    public void Reports_the_room_name_without_the_number()
    {
        var result = Probe.Value("named_level");
        Assert.Equal("Office", result["data"]!.Value<string>("name"));
        Assert.Equal("101", result["data"]!.Value<string>("number"));
        Assert.Equal("Office 101", result.Value<string>("roomNameProperty"));
    }

    // Doubles levels, NewRoom, the room name parameter and the transaction count only. There are no plan views.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1); }
 public class Element { public ElementId Id; public virtual string Name {get;set;} }
 public class Level:Element {}
 public class UV { public double U,V; public UV(double u,double v){U=u;V=v;} }
 public enum BuiltInParameter { ROOM_NAME }
 public class Parameter { public string Value; public string AsString()=>Value; public bool Set(string v){Value=v;return true;} }
 public class Creator {
  private Document Doc; public Creator(Document doc){Doc=doc;}
  public Room NewRoom(Level level,UV point){var r=new Room{Id=new ElementId(900),Level=level};Doc.Rooms.Add(r);return r;}
 }
 public class Document {
  public List<Level> Levels=new List<Level>(); public List<Room> Rooms=new List<Room>(); public int Transactions;
  public Creator Create => new Creator(this);
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private Document Doc;private Type Type;public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector OfClass(Type type){Type=type;return this;}
  public IEnumerator<Element> GetEnumerator()=>Doc.Levels.Cast<Element>().Where(x=>Type.IsInstanceOfType(x)).GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
 }
 public interface IFailuresPreprocessor {}
 public class FailureHandlingOptions {
  public FailureHandlingOptions SetClearAfterRollback(bool v)=>this;
  public FailureHandlingOptions SetFailuresPreprocessor(IFailuresPreprocessor p)=>this;
 }
 public enum TransactionStatus { Uninitialized,Started,Committed,RolledBack }
 public class Transaction:IDisposable {
  private Document Doc;private TransactionStatus Status;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Doc.Transactions++;return Status=TransactionStatus.Started;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public FailureHandlingOptions GetFailureHandlingOptions()=>new FailureHandlingOptions();
  public void SetFailureHandlingOptions(FailureHandlingOptions o){}
  public TransactionStatus RollBack(){Doc.Rooms.Clear();return Status=TransactionStatus.RolledBack;}
  public TransactionStatus Commit()=>Status=TransactionStatus.Committed;
  public void Dispose(){if(HasStarted())RollBack();}
 }
}
namespace Autodesk.Revit.DB.Architecture {
 // Like Revit: the Name setter writes ROOM_NAME, the getter reads back "name number".
 public class Room:Element {
  private readonly Parameter RoomName=new Parameter();
  public Level Level; public string Number;
  public override string Name { get=>RoomName.Value+" "+Number; set=>RoomName.Set(value); }
  public Parameter get_Parameter(BuiltInParameter p)=>p==BuiltInParameter.ROOM_NAME?RoomName:null;
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
 public sealed class SafeFailuresPreprocessor:IFailuresPreprocessor { public List<string> Messages=new List<string>(); public bool HadWarnings; }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document();
  if(scenario!="no_levels"){
   doc.Levels.Add(new Level{Id=new ElementId(1),Name="Level 1"});
   doc.Levels.Add(new Level{Id=new ElementId(2),Name="Level 2"});
  }
  var request=new JObject{["x"]=3000,["y"]=2000,["level"]="Level 2",["name"]="Office",["number"]="101"};
  switch(scenario){
   case "unknown_level": request["level"]="Level 9"; break;
   case "level_case": request["level"]="level 2"; break;
   case "no_level": case "no_levels": request.Remove("level"); break;
  }
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var result=new RvtMcp.Plugin.Handlers.CreateRoomHandler().Execute(app,request.ToString());
  var room=doc.Rooms.FirstOrDefault();
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,transactions=doc.Transactions,created=doc.Rooms.Count,
   roomLevel=room?.Level?.Name,roomNameProperty=room?.Name,data=result.Data});
 }
}
""";
}
