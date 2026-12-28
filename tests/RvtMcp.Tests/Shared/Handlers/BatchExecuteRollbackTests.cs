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
/// Runs batch_execute with the real group bookkeeping of FailureControl against a document whose group rollback reports
/// success but leaves view 401 deleted when the model is workshared, as Revit does.
/// </summary>
public class BatchExecuteRollbackTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam + FailureControlSource(), new[]
    {
        "src/shared/Handlers/Runtime/BatchExecuteHandler.cs",
        "src/shared/Handlers/Runtime/BatchExecutor.cs",
        "src/shared/Failures/GroupDeletionLog.cs",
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
        // The operation envelope: partial or unknown, never rolled_back.
        Assert.Equal("unknown", result.Value<string>("nativeOutcome"));
        Assert.False(result.Value<bool>("complete"));
        Assert.True(result.Value<bool>("anyCommitted"));
        Assert.False(result.Value<bool>("batchRolledBack"));
    }

    [Fact]
    public void A_rollback_that_brought_everything_back_is_reported_as_before()
    {
        var result = Probe.Value("plain");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("rolledBack"));
        Assert.Null(result["data"]!["still_deleted_ids"]);
        Assert.Null(result.Value<string>("nativeOutcome"));
        Assert.False(result.Value<bool>("anyCommitted"));
        Assert.True(result.Value<bool>("batchRolledBack"));
    }

    // The members of FailureControl and its Scope that keep the group state, unchanged; the rest of the class needs Revit.
    private static string FailureControlSource([CallerFilePath] string file = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../../src/shared/Failures/FailureControl.cs"));
        var control = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "FailureControl");
        var scope = control.Members.OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "Scope");
        return "\nnamespace RvtMcp.Plugin.Failures { internal static class FailureControl { internal static Scope Active;"
            + Members(control, "IsStopped", "IsInBatch", "NotifyBatchRolledBack", "DeletedDespiteRollback", "BeginBatch", "BatchMarker")
            + "internal sealed class Scope { internal bool Stopped, AnyCommitted, BatchRolledBack; internal string NativeOutcome; internal readonly OperationStub Operation = new OperationStub();"
            + Members(scope, "GroupStates", "GroupMarks", "GroupDeletions", "DeletedDespiteRollback", "_groupDocument", "RecordGroupDeletions", "CheckRolledBackDeletions")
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

    private const string Seam = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Failures;
namespace Autodesk.Revit.DB {
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} }
 public class Element {}
 public class Document {
  public bool IsWorkshared,IsValidObject=true; public HashSet<int> Elements=new HashSet<int>{11,401};
  public Element GetElement(ElementId id)=>Elements.Contains(id.IntegerValue)?new Element():null;
 }
 public enum TransactionStatus { Committed, RolledBack }
 public class TransactionGroup:IDisposable {
  private readonly Document _doc; public TransactionGroup(Document doc,string name){_doc=doc;} public void Start(){}
  public TransactionStatus RollBack(){ _doc.Elements.Add(11); if(!_doc.IsWorkshared)_doc.Elements.Add(401); _doc.Elements.Remove(900); return TransactionStatus.RolledBack; }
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
namespace RvtMcp.Plugin.Failures { public class OperationStub { public bool Complete=true; } }
// A committed delete of wall 11 and view 401 that also adds 900, as OnDocumentChanged reports it.
public class DeleteStep:IRevitCommand { public string ParametersSchema=>"{}"; public CommandResult Execute(UIApplication app,string p){
 var doc=app.ActiveUIDocument.Document; doc.Elements.Remove(11); doc.Elements.Remove(401); doc.Elements.Add(900);
 FailureControl.Active.AnyCommitted=true; FailureControl.Active.BatchRolledBack=false; FailureControl.Active.RecordGroupDeletions(doc,new long[]{900},new long[]{11,401});
 return CommandResult.Ok(new{}); } }
public class FailStep:IRevitCommand { public bool Stop; public string ParametersSchema=>"{}"; public CommandResult Execute(UIApplication app,string p){ FailureControl.Active.Stopped=Stop; return CommandResult.Fail("failed"); } }
public static class Probe {
 public static string Run(string scenario){
  FailureControl.Active=new FailureControl.Scope();
  var dispatcher=new CommandDispatcher(); dispatcher.Commands["delete"]=new DeleteStep(); dispatcher.Commands["fail"]=new FailStep{Stop=scenario.Contains("stopped")};
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=new Document{IsWorkshared=scenario.Contains("workshared")}}};
  var result=new RvtMcp.Plugin.Handlers.BatchExecuteHandler(dispatcher).Execute(app,"{'commands':[{'command':'delete'},{'command':'fail'}]}");
  var scope=FailureControl.Active;
  return JsonConvert.SerializeObject(new{success=result.Success,error=result.Error,data=result.Data,nativeOutcome=scope.NativeOutcome,complete=scope.Operation.Complete,anyCommitted=scope.AnyCommitted,batchRolledBack=scope.BatchRolledBack});
 }
}
""";
}
