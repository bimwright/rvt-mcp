using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Runs batch_execute with the real group bookkeeping and completion of FailureControl against a document whose group rollback
/// reports success but, when the model is workshared, leaves view 401 deleted and a renamed view checked out, as Revit does.
/// </summary>
public class BatchExecuteRollbackTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam + FailureControlSource(), new[]
    {
        "src/shared/Handlers/Runtime/BatchExecuteHandler.cs",
        "src/shared/Handlers/Runtime/BatchExecutor.cs",
        "src/shared/Handlers/Runtime/BatchStepBinding.cs",
        "src/shared/Failures/GroupDeletionLog.cs",
        "src/shared/Failures/LockedWorksets.cs",
        "src/shared/Failures/FailureElementIndex.cs",
        "src/shared/Failures/FailureContracts.cs",
        "src/shared/Failures/FailureCompletion.cs",
        "src/shared/Infrastructure/DryRunRequest.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Theory]
    [InlineData("workshared")]
    [InlineData("workshared stopped")] // the failure policy stopped the batch
    public void A_rollback_that_left_a_view_deleted_is_not_reported_as_rolled_back(string state)
    {
        var result = Probe.Value(state);
        Assert.False(result.Value<bool>("success"));
        Assert.StartsWith("MODEL_MAY_HAVE_CHANGED", result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("rolledBack"));
        Assert.Equal(1, result["data"]!.Value<int>("still_deleted_count"));
        Assert.Equal(new[] { 401 }, result["data"]!["still_deleted_ids"]!.Values<int>());
        Assert.Equal(2, result["data"]!["results"]!.Count());
        Assert.Empty(result["data"]!["checked_out_worksets"]!);
        AssertPartial(result);
    }

    // Nothing was deleted, but a rename checked out the view's workset, and Revit keeps the changes of such a group.
    [Theory]
    [InlineData("workshared rename")]
    [InlineData("workshared rename stopped")]
    public void A_rollback_that_left_a_view_checked_out_is_not_reported_as_rolled_back(string state)
    {
        var result = Probe.Value(state);
        Assert.False(result.Value<bool>("success"));
        Assert.StartsWith("MODEL_MAY_HAVE_CHANGED", result.Value<string>("error"));
        Assert.Contains("View \"Plan\"", result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("rolledBack"));
        Assert.Equal(0, result["data"]!.Value<int>("still_deleted_count"));
        Assert.Equal(1, result["data"]!.Value<int>("checked_out_count"));
        Assert.Equal(new[] { "View \"Plan\"" }, result["data"]!["checked_out_worksets"]!.Values<string>());
        AssertPartial(result);
    }

    [Theory]
    [InlineData("workshared rename owned")] // the view was checked out before the batch, so Revit undoes the rename
    [InlineData("workshared user")] // user worksets do come back
    [InlineData("rename")]
    public void A_rollback_after_a_rename_that_checked_nothing_out_is_reported_as_before(string state) => AssertRolledBack(Probe.Value(state));

    // When the failure policy stopped the call, completion puts the stop code in place of the handler's error, unless that
    // error says what the rollback left in the model.
    [Fact]
    public void A_stopped_batch_that_did_roll_back_gets_the_stop_code()
    {
        var result = Probe.Value("stopped");
        Assert.False(result.Value<bool>("success"));
        Assert.Equal("REVIT_FAILURE_ROLLED_BACK", result.Value<string>("error"));
        Assert.Equal("rolled_back", result.Value<string>("outcome"));
        Assert.False(result.Value<bool>("requiresReview"));
    }

    [Fact]
    public void A_rollback_that_brought_everything_back_is_reported_as_before()
    {
        AssertRolledBack(Probe.Value("plain"));
    }

    [Theory]
    [InlineData("rollback_throws")]
    [InlineData("rollback_throws stopped")]
    [InlineData("rollback_unconfirmed")]
    [InlineData("rollback_unconfirmed stopped")]
    public void A_batch_rollback_exception_or_unconfirmed_status_marks_unconfirmed_and_preserves_error(string state)
    {
        var result = Probe.Value(state);
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("was not confirmed", result.Value<string>("error"));
        Assert.DoesNotContain("REVIT_FAILURE_ROLLED_BACK", result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("rolledBack"));
        Assert.Equal(2, result["data"]!["results"]!.Count());
        AssertPartial(result);
    }

    private static void AssertPartial(JObject result)
    {
        Assert.Equal("partial", result.Value<string>("outcome"));
        Assert.True(result.Value<bool>("requiresReview"));
        Assert.True(result.Value<bool>("mutationApplied"));
        Assert.False(result.Value<bool>("complete"));
    }

    private static void AssertRolledBack(JObject result)
    {
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("rolledBack"));
        Assert.Null(result["data"]!["still_deleted_ids"]);
        Assert.Null(result["data"]!["checked_out_worksets"]);
        Assert.Equal("rolled_back", result.Value<string>("outcome"));
        Assert.False(result.Value<bool>("requiresReview"));
        Assert.False(result.Value<bool>("mutationApplied"));
        Assert.True(result.Value<bool>("complete"));
    }

    // The members of FailureControl and its Scope that keep the group state, unchanged; the rest of the class needs Revit.
    private static string FailureControlSource([CallerFilePath] string file = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../../src/shared/Failures/FailureControl.cs"));
        var control = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "FailureControl");
        var scope = control.Members.OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "Scope");
        return "\nnamespace RvtMcp.Plugin.Failures { internal static class FailureControl { internal static Scope Active;"
            + Members(control, "IsStopped", "IsInBatch", "IsInPreview", "NotifyBatchRolledBack", "NotifyBatchRollbackUnconfirmed", "DeletedDespiteRollback", "CheckedOutDespiteRollback", "BeginBatch", "BeginPreview", "BatchMarker")
            + ScopeStubs
            + Members(scope, "PreviewDepth", "GroupStates", "GroupMarks", "GroupElementFrames", "GroupElementFrame",
                "PushGroupElementFrame", "IsTopGroupDocument", "RollbackTopGroupElementIndexes", "InvalidateTopGroupElementIndexes", "InvalidateGroupElementFrame", "InvalidateDocumentElementIndex", "ExitGroupElementFrame",
                "GroupDeletions", "DeletedDespiteRollback", "_groupDocument", "RecordGroupDeletions", "CheckRolledBackDeletions",
                "GroupWorksets", "CheckedOutDespiteRollback", "CheckRolledBackWorksets", "_finished", "Complete", "IsDryRunData")
            + "} } }";
    }

    private static string Members(ClassDeclarationSyntax type, params string[] names) => string.Concat(names.Select(name =>
        type.Members.Single(m => (m switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            ClassDeclarationSyntax nested => nested.Identifier.ValueText,
            FieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.ValueText,
            _ => null
        }) == name).ToFullString()));

    // What Complete needs from the rest of the class: no document identity, no incidents, no ledger.
    private const string ScopeStubs = """
 internal sealed class DocumentState { internal Document Document; internal string LiveId="doc"; internal FailureModel Model; internal readonly FailureElementIndex ElementIndex=new FailureElementIndex(); }
 private static readonly Dictionary<Document,DocumentState> Documents=new Dictionary<Document,DocumentState>();
 private static DocumentState State(Document doc)=>null;
 private static void RecordWindowIncidents(Scope scope){}
 private static string Bounded(string value)=>value;
 internal sealed class Scope {
  internal bool IsRead,Stopped,Cancelled,AnyCommitted,NativeCommitted,BatchRolledBack,RollbackUnconfirmed,StorageFailed,Persisted=true,ExecutionStarted=true,_activeDocumentBeforeObserved;
  internal int ElementIndexLimit=FailureElementIndex.DefaultLimit;
  internal string ErrorCode,NativeOutcome; internal UIApplication Application=new UIApplication();
  internal readonly FailureOperation Operation=new FailureOperation(); internal readonly List<FailureIncident> Incidents=new List<FailureIncident>();
  internal FailureIncident NewIncident(DocumentState state,string source,string transaction,string status="open",string action="rolled_back")=>new FailureIncident();
  internal void Record(FailureIncident incident){} internal void StorageFailure(){}
  internal BeforeEditElementIndex TryGetBeforeIndex(string liveDocumentId)=>null;
  internal void RecordElementIndexStatus(string modelScopeKey,FailureElementIndexStatus status){}
""";

    private const string Seam = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Failures;
using RvtMcp.Plugin.Failures;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} }
 public class Element {}
 public class Document {
  public bool IsWorkshared,IsValidObject=true,RollbackThrows,RollbackUnconfirmedStatus; public HashSet<int> Elements=new HashSet<int>{11,401}; public List<Workset> Worksets=new List<Workset>();
  public Element GetElement(ElementId id)=>Elements.Contains(id.IntegerValue)?new Element():null;
 }
 public enum WorksetKind { FamilyWorkset,ViewWorkset,UserWorkset } public class WorksetId { public int IntegerValue; }
 public class Workset { public WorksetId Id; public string Name; public WorksetKind Kind; public bool IsEditable; }
 public class FilteredWorksetCollector:IEnumerable<Workset> {
  private readonly Document _doc; public FilteredWorksetCollector(Document doc){_doc=doc.IsWorkshared?doc:throw new InvalidOperationException("not workshared");}
  public IEnumerator<Workset> GetEnumerator()=>_doc.Worksets.GetEnumerator(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
 }
 public enum TransactionStatus { Committed, RolledBack, Error }
 public class TransactionGroup:IDisposable {
  private readonly Document _doc; public TransactionGroup(Document doc,string name){_doc=doc;} public void Start(){}
  public TransactionStatus RollBack(){
   if(_doc.RollbackThrows)throw new InvalidOperationException("simulated rollback throw");
   if(_doc.RollbackUnconfirmedStatus)return TransactionStatus.Error;
   _doc.Elements.Add(11); if(!_doc.IsWorkshared)_doc.Elements.Add(401); _doc.Elements.Remove(900); return TransactionStatus.RolledBack;
  }
  public TransactionStatus Assimilate()=>TransactionStatus.Committed; public void Dispose(){}
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand { string ParametersSchema { get; } CommandResult Execute(UIApplication app,string paramsJson); }
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
 public class CommandDispatcher { public Dictionary<string,IRevitCommand> Commands=new Dictionary<string,IRevitCommand>(); public IRevitCommand GetCommand(string name)=>Commands[name]; public bool IsBakedCommand(string name)=>false; }
 public class RvtMcpConfig { public bool ReadOnlyOrDefault,EnableSendCodeOrDefault,EnableToolbakerOrDefault,EnableAdaptiveBakeOrDefault,IsConfigCorrupt; public static RvtMcpConfig LoadReadOnly()=>new RvtMcpConfig(); }
 public static class ToolReadPolicy { public static string Rejection(string n,bool a,bool b,bool c,bool d,bool e)=>null; public static string DocumentRejection(string n,string a,string b)=>null; public static bool IsReadOnly(string n)=>false; }
 public static class DocumentTargetGuard { public static JObject Capture(UIApplication app)=>new JObject(); }
 public class Validation { public bool IsValid=true; public string Error; }
 public static class SchemaValidator { public static Validation Validate(string schema,string json,bool rejectUnknownKeys,bool rejectSafetyScopeKeys)=>new Validation(); }
}
// A committed delete of wall 11 and view 401 that also adds 900, as OnDocumentChanged reports it.
public class DeleteStep:IRevitCommand { public string ParametersSchema=>"{}"; public CommandResult Execute(UIApplication app,string p){
 var doc=app.ActiveUIDocument.Document; doc.Elements.Remove(11); doc.Elements.Remove(401); doc.Elements.Add(900);
 FailureControl.Active.AnyCommitted=true; FailureControl.Active.BatchRolledBack=false; FailureControl.Active.RecordGroupDeletions(doc,new long[]{900},new long[]{11,401});
 return CommandResult.Ok(new{}); } }
// A committed edit that borrows the worksets of a view and of an element from the central model.
public class RenameStep:IRevitCommand { public WorksetKind Kind; public string ParametersSchema=>"{}"; public CommandResult Execute(UIApplication app,string p){
 var doc=app.ActiveUIDocument.Document; foreach(var w in doc.Worksets.Where(w=>w.Kind==Kind))w.IsEditable=true;
 FailureControl.Active.AnyCommitted=true; FailureControl.Active.BatchRolledBack=false; FailureControl.Active.RecordGroupDeletions(doc,new long[0],new long[0]);
 return CommandResult.Ok(new{}); } }
public class FailStep:IRevitCommand { public bool Stop; public string ParametersSchema=>"{}"; public CommandResult Execute(UIApplication app,string p){ FailureControl.Active.Stopped=Stop; return CommandResult.Fail("failed"); } }
public static class Probe {
 public static string Run(string scenario){
  FailureControl.Active=new FailureControl.Scope();
  var dispatcher=new CommandDispatcher(); dispatcher.Commands["delete"]=new DeleteStep(); dispatcher.Commands["rename"]=new RenameStep{Kind=scenario.Contains("user")?WorksetKind.UserWorkset:WorksetKind.ViewWorkset}; dispatcher.Commands["fail"]=new FailStep{Stop=scenario.Contains("stopped")};
  var doc=new Document{IsWorkshared=scenario.Contains("workshared"),RollbackThrows=scenario.Contains("rollback_throws"),RollbackUnconfirmedStatus=scenario.Contains("rollback_unconfirmed")};
  doc.Worksets.Add(new Workset{Id=new WorksetId{IntegerValue=1},Name="View \"Plan\"",Kind=WorksetKind.ViewWorkset,IsEditable=scenario.Contains("owned")});
  doc.Worksets.Add(new Workset{Id=new WorksetId{IntegerValue=2},Name="View \"Mine\"",Kind=WorksetKind.ViewWorkset,IsEditable=true});
  doc.Worksets.Add(new Workset{Id=new WorksetId{IntegerValue=0},Name="Workset1",Kind=WorksetKind.UserWorkset});
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var first=scenario.Contains("rename")||scenario.Contains("user")?"rename":"delete";
  var result=new RvtMcp.Plugin.Handlers.BatchExecuteHandler(dispatcher).Execute(app,"{'commands':[{'command':'"+first+"'},{'command':'fail'}]}");
  var scope=FailureControl.Active; scope.Complete(result); var op=scope.Operation;
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data,outcome=op.Outcome,requiresReview=op.RequiresReview,mutationApplied=op.MutationApplied,complete=op.Complete});
 }
}
""";
}
