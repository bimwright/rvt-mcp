using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;
using Xunit;

namespace RvtMcp.Tests;

// The actual failure callback, recording and receipt methods run against a real disposable
// ledger. Only Revit's native failure/document APIs are doubled; this is not live Revit acceptance.
public class WarningPolicyProcessingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rvt-warning-processing-" + Guid.NewGuid().ToString("N"));
    private static readonly Lazy<MethodInfo> Run = new(() => Compile());
    private string Db => Path.Combine(_folder, "ledger.db");

    [Theory]
    [InlineData("accept-and-log", "Warning", false, "Continue", "accepted_by_policy")]
    [InlineData("rollback", "Warning", false, "ProceedWithRollBack", "open")]
    [InlineData("accept-and-log", "Error", false, "ProceedWithRollBack", "open")]
    [InlineData("accept-and-log", "DocumentCorruption", false, "ProceedWithRollBack", "open")]
    [InlineData("accept-and-log", "Warning", true, "ProceedWithRollBack", "open")]
    public void Actual_callback_records_the_selected_mode_and_only_allows_complete_warnings(
        string policy, string severity, bool incomplete, string expectedResult, string expectedState)
    {
        var store = new FailureLedgerStore(Db);
        var model = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "fixture", ModelKey = "fixture", Title = "Fixture model" });
        var values = (object[])Run.Value.Invoke(null, new object[] { store, model, policy, severity, incomplete })!;
        Assert.Equal(expectedResult, values[0]);
        Assert.Equal(expectedResult == "Continue", values[1]);
        var incident = Assert.Single(store.Query(new FailureRecordQuery { OperationId = (string)values[2], IncludeDetails = true }).Records);
        Assert.Equal(expectedState, incident.State);
        Assert.Equal(policy, incident.WarningPolicy);
        Assert.Equal(model.ModelScopeKey, incident.ModelScopeKey);
        Assert.Equal(2027, incident.RevitYear);
        Assert.Equal("revision", incident.DocumentRevision);
        Assert.Equal("Fixture warning", Assert.Single(incident.Messages).Description);
        Assert.Equal(new long[] { 11 }, incident.Messages[0].FailingElementIds);
        var receipt = JObject.Parse((string)values[3]);
        Assert.Equal(policy, receipt["_failure"]!.Value<string>("warningPolicy"));
        Assert.Equal(policy, receipt["_operation"]!.Value<string>("warningPolicy"));
        Assert.Equal("open", receipt["_failure"]!.Value<string>("gate"));
        Assert.Single((JArray)receipt["_failure"]!["incidentIds"]!);
        if (expectedResult == "Continue") Assert.Contains("accept-and-log", receipt["_failure"]!.Value<string>("nextStep"));
    }

    [Fact]
    public void A_current_incident_write_failure_still_rolls_back_before_acknowledging_any_warning()
    {
        var store = new FailureLedgerStore(Db);
        var model = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "fixture", ModelKey = "fixture", Title = "Fixture model" });
        using (var c = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
        {
            c.Open(); using var command = c.CreateCommand();
            command.CommandText = "CREATE TRIGGER deny_incident BEFORE INSERT ON incidents BEGIN SELECT RAISE(ABORT,'fixture write failure'); END;";
            command.ExecuteNonQuery();
        }
        var values = (object[])Run.Value.Invoke(null, new object[] { store, model, "accept-and-log", "Warning", false })!;
        Assert.Equal("ProceedWithRollBack", values[0]);
        Assert.False((bool)values[1]);
        Assert.Equal("failed", JObject.Parse((string)values[3])["_failure"]!.Value<string>("persistence"));
    }

    [Fact]
    public void A_rule_accepted_dialog_is_not_misattributed_to_the_warning_opt_in()
    {
        var method = Run.Value.DeclaringType!.GetMethod("ReceiptForAcceptedDialog")!;
        var receipt = JObject.Parse((string)method.Invoke(null, null)!);
        Assert.Equal("accept-and-log", receipt["_failure"]!.Value<string>("warningPolicy"));
        var nextStep = receipt["_failure"]!.Value<string>("nextStep");
        Assert.DoesNotContain("accept-and-log", nextStep);
        Assert.Contains("rule", nextStep);
    }

    // A warning that existed before the write (a duplicate Mark, say) is posted again when the write touches one of
    // its elements. The default rollback policy used to undo the valid write for it.
    [Theory]
    [InlineData("rollback")]
    [InlineData("accept-and-log")]
    public void A_warning_that_existed_before_the_write_does_not_roll_it_back(string policy)
    {
        var values = RunPreExisting(policy, "same_or_superset", completeIndex: true, out var store);
        Assert.Equal("Continue", values[0]);
        Assert.True((bool)values[1]);
        var incident = Assert.Single(store.Query(new FailureRecordQuery { OperationId = (string)values[2], IncludeDetails = true }).Records);
        Assert.Equal("observed", incident.State);
        Assert.Equal("pre_existing_warnings", incident.Action);
        Assert.True(Assert.Single(incident.Messages).PreExisting);
        var receipt = JObject.Parse((string)values[3]);
        Assert.Null(receipt["_failure"]);
        var reported = Assert.Single((JArray)receipt["_operation"]!["preExistingWarnings"]!);
        Assert.Equal("cf531a66-c854-4e14-bb9b-fd5b6a48e5c9", reported.Value<string>("failureDefinitionId"));
        Assert.Equal(new long[] { 11 }, reported["sampleElementIds"]!.Values<long>());
    }

    [Theory]
    [InlineData("other_elements")]
    [InlineData("other_definition")]
    [InlineData("none")]
    public void A_warning_the_write_caused_still_rolls_back(string baseline)
    {
        var values = RunPreExisting("rollback", baseline, completeIndex: true, out var store);
        Assert.Equal("ProceedWithRollBack", values[0]);
        Assert.False((bool)values[1]);
        var incident = Assert.Single(store.Query(new FailureRecordQuery { OperationId = (string)values[2], IncludeDetails = true }).Records);
        Assert.Equal("open", incident.State);
        Assert.Equal("rolled_back", incident.Action);
        Assert.Null(Assert.Single(incident.Messages).PreExisting);
        var receipt = JObject.Parse((string)values[3]);
        Assert.NotNull(receipt["_failure"]);
        Assert.Null(receipt["_operation"]!["preExistingWarnings"]);
    }

    [Fact]
    public void An_incomplete_element_index_still_rolls_back_a_pre_existing_warning()
    {
        var values = RunPreExisting("rollback", "same_or_superset", completeIndex: false, out var store);
        Assert.Equal("ProceedWithRollBack", values[0]);
        Assert.False((bool)values[1]);
        var incident = Assert.Single(store.Query(new FailureRecordQuery { OperationId = (string)values[2], IncludeDetails = true }).Records);
        Assert.Equal("open", incident.State);
        Assert.Null(Assert.Single(incident.Messages).PreExisting);
    }

    [Fact]
    public void SnapshotWarnings_skips_unreadable_warnings_without_triggering_storage_failure()
    {
        var method = Run.Value.DeclaringType!.GetMethod("RunSnapshotResilience")!;
        var result = (object[])method.Invoke(null, new object[] { false })!;
        Assert.False((bool)result[0]);
        Assert.Equal(1, (int)result[1]);
        Assert.True((bool)result[2]);
    }

    [Fact]
    public void SnapshotWarnings_falls_back_to_empty_baseline_when_GetWarnings_throws()
    {
        var method = Run.Value.DeclaringType!.GetMethod("RunSnapshotResilience")!;
        var result = (object[])method.Invoke(null, new object[] { true })!;
        Assert.False((bool)result[0]);
        Assert.Equal(0, (int)result[1]);
        Assert.False((bool)result[2]);
    }

    [Fact]
    public void Failure_receipt_excludes_pre_existing_warnings_from_message_count_and_incident_ids()
    {
        var method = Run.Value.DeclaringType!.GetMethod("ReceiptForMixedPreExistingAndNew")!;
        var receipt = JObject.Parse((string)method.Invoke(null, null)!);
        var failure = (JObject)receipt["_failure"]!;
        Assert.Equal(1, failure.Value<int>("messageCount"));
        Assert.Equal(new[] { "inc-mixed" }, failure["incidentIds"]!.Values<string>());
        var group = Assert.Single((JArray)failure["groups"]!);
        Assert.Equal("b4176cef-6086-45a8-a066-c3fd424c9412", group.Value<string>("failureDefinitionId"));
        var preExisting = Assert.Single((JArray)receipt["_operation"]!["preExistingWarnings"]!);
        Assert.Equal(2, preExisting.Value<int>("count"));
    }

    [Fact]
    public void Truncated_element_capture_is_never_marked_pre_existing()
    {
        var store = new FailureLedgerStore(Db);
        var model = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "fixture", ModelKey = "fixture", Title = "Fixture model" });
        var method = Run.Value.DeclaringType!.GetMethod("RunTruncatedElementCapture")!;
        var values = (object[])method.Invoke(null, new object[] { store, model })!;
        Assert.Equal("ProceedWithRollBack", values[0]);
        var incident = Assert.Single(store.Query(new FailureRecordQuery { OperationId = (string)values[1], IncludeDetails = true }).Records);
        Assert.False(incident.Complete);
        var message = Assert.Single(incident.Messages);
        Assert.False(message.Complete);
        Assert.Null(message.PreExisting);
        var receipt = JObject.Parse((string)values[2]);
        Assert.Equal(1, receipt["_failure"]!.Value<int>("messageCount"));
        Assert.Single((JArray)receipt["_failure"]!["groups"]!);
        Assert.Null(receipt["_operation"]!["preExistingWarnings"]);
    }

    [Fact]
    public void Failed_storage_on_pre_existing_warning_keeps_incident_in_failure_receipt()
    {
        var method = Run.Value.DeclaringType!.GetMethod("ReceiptForStorageFailedPreExisting")!;
        var receipt = JObject.Parse((string)method.Invoke(null, null)!);
        var failure = (JObject)receipt["_failure"]!;
        Assert.Equal(new[] { "inc-pre-failed" }, failure["incidentIds"]!.Values<string>());
        Assert.Equal("failed", failure.Value<string>("persistence"));
        Assert.True(failure.Value<bool>("requiresReview"));
    }

    private object[] RunPreExisting(string policy, string baseline, bool completeIndex, out FailureLedgerStore store)
    {
        store = new FailureLedgerStore(Db);
        var model = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "fixture", ModelKey = "fixture", Title = "Fixture model" });
        var method = Run.Value.DeclaringType!.GetMethod("RunPreExisting")!;
        return (object[])method.Invoke(null, new object[] { store, model, policy, baseline, completeIndex })!;
    }

    private static MethodInfo Compile([CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", ".."));
        var names = new[] { "SnapshotWarnings", "Process", "CaptureIds", "Rollback", "NewIncident", "Record", "SaveOperation", "StorageFailure", "Stop", "Enrich", "Bounded" };
        var methods = string.Join("\n", CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "src/shared/Failures/FailureControl.cs")))
            .GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => names.Contains(m.Identifier.ValueText)).Select(m => m.ToFullString()));
        var text = "using System; using System.Collections.Generic; using System.Linq; using System.Text; using Newtonsoft.Json.Linq; using RvtMcp.Failures; using RvtMcp.Plugin; public class Probe {" + methods + Body + "}";
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(FailureLedgerStore).Assembly.Location).Append(typeof(JObject).Assembly.Location).Distinct().Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("WarningProcessing_" + Guid.NewGuid().ToString("N"), new[] { CSharpSyntaxTree.ParseText(text) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream(); var emit = compilation.Emit(output);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("Probe")!.GetMethod("Run")!;
    }

    private const string Body = """
public enum FailureProcessingResult {Continue,ProceedWithRollBack}
public enum FailureSeverity {Warning,Error,DocumentCorruption}
public sealed class ElementId {public long Value=11;}
static class RevitCompat {public static long GetId(ElementId id)=>id.Value; public static ElementId ToElementId(long id)=>new ElementId {Value=id};}
public class XYZ {public double X,Y,Z;}
public class LocationPoint {public XYZ Point;}
public class Named {public string Name;}
public class Element {public object Location; public Named Category; public ElementId LevelId; public ElementId GetTypeId()=>null; public string Name;}
public class Document {
 public bool ThrowOnGetWarnings;
 public List<NativeFailure> Warnings=new List<NativeFailure>();
 public Element GetElement(ElementId id)=>null;
 public IList<NativeFailure> GetWarnings()=>ThrowOnGetWarnings ? throw new InvalidOperationException("GetWarnings unavailable") : Warnings;
}
public class DocumentState {public FailureModel Model;public string LiveId="live";public Document Document=new Document();public FailureElementIndex ElementIndex=new FailureElementIndex();}
public class FailureDefinitionId {public Guid Guid=Guid.Parse("cf531a66-c854-4e14-bb9b-fd5b6a48e5c9");}
public class NativeFailure {
 public FailureSeverity Severity;
 public bool ThrowOnRead;
 public FailureSeverity GetSeverity()=>Severity;
 public FailureDefinitionId GetFailureDefinitionId()=>ThrowOnRead ? throw new InvalidOperationException("corrupt warning") : new FailureDefinitionId();
 public string GetDescriptionText()=>"Fixture warning";
 public List<ElementId> GetFailingElementIds()=>new List<ElementId> {new ElementId()};
 public List<ElementId> GetAdditionalElementIds()=>new List<ElementId>();
 public List<ElementId> GetFailingElements()=>GetFailingElementIds();
 public List<ElementId> GetAdditionalElements()=>GetAdditionalElementIds();
}
public class FailureHandlingOptions {public FailureHandlingOptions SetClearAfterRollback(bool clear)=>this;}
public class FailuresAccessor {
 public NativeFailure Failure;public bool Deleted;
 public List<NativeFailure> GetFailureMessages()=>new List<NativeFailure> {Failure};
 public Document GetDocument()=>new Document();
 public string GetTransactionName()=>"Fixture transaction";
 public FailureSeverity GetSeverity()=>Failure.Severity;
 public void DeleteWarning(NativeFailure failure){Deleted=true;}
 public FailureHandlingOptions GetFailureHandlingOptions()=>new FailureHandlingOptions();
 public void SetFailureHandlingOptions(FailureHandlingOptions options){}
}
class RequestInfo {public string CommandName="create_wall";}
static class App {public static void DebugLog(string message){}}
class DialogBuffer {public JObject Take(string key)=>null;}
FailureLedgerStore Store;
FailureOperation Operation=new FailureOperation {Tool="create_wall",RequestHash="request",DocumentRevision="revision"};
DocumentState _state;
readonly List<FailureIncident> Incidents=new List<FailureIncident>();
readonly int ElementIndexLimit=FailureElementIndex.DefaultLimit;
readonly Dictionary<string,BeforeEditElementIndex> _beforeIndexes=new Dictionary<string,BeforeEditElementIndex>(StringComparer.Ordinal);
readonly Dictionary<string,FailureElementIndexStatus> _elementIndexStatuses=new Dictionary<string,FailureElementIndexStatus>(StringComparer.Ordinal);
readonly HashSet<string> _snapshotKeys=new HashSet<string>(),UncertainModels=new HashSet<string>();
readonly Dictionary<string,WarningBaseline> _warningBaselines=new Dictionary<string,WarningBaseline>(StringComparer.Ordinal);
readonly RequestInfo Request=new RequestInfo();
readonly DialogBuffer UserDialogs=new DialogBuffer();
int _capturedMessages,_capturedReferences,_capturedBytes,_cycle;
const int Year=2027; const string HostInstanceId="fixture-host";
bool Stopped,StorageFailed,Persisted,IsRead;
int OmittedWindows; readonly List<JObject> WindowsWithoutModel=new List<JObject>();
string OpenPath,ErrorCode,FailureModelKey,_userDialogKey;
internal JObject NativeApprovalPrompt;
DocumentState State(Document doc)=>_state;
void Attach(DocumentState state){}
static string Revision(DocumentState state)=>"revision";
void DescribeDialog(JObject group){}
public static object[] RunSnapshotResilience(bool throwAll) {
 var state=new DocumentState {Model=new FailureModel {ModelScopeKey="m1"}};
 state.Document.ThrowOnGetWarnings=throwAll;
 if(!throwAll) {
  state.Document.Warnings.Add(new NativeFailure {Severity=FailureSeverity.Warning,ThrowOnRead=true});
  state.Document.Warnings.Add(new NativeFailure {Severity=FailureSeverity.Warning});
 }
 var probe=new Probe {_state=state};
 probe.SnapshotWarnings(state);
 var baseline=probe._warningBaselines[state.LiveId];
 return new object[]{probe.StorageFailed,baseline.Count,baseline.Contains("cf531a66-c854-4e14-bb9b-fd5b6a48e5c9",new long[]{11})};
}
public static string ReceiptForMixedPreExistingAndNew() {
 var probe=new Probe();
 probe.Operation.Outcome="rolled_back";
 var purePre=new FailureIncident {IncidentId="inc-pre",Source="preprocessor",State="observed",Action="pre_existing_warnings",MessageCount=1,
  Messages={new FailureMessage {DefinitionId="cf531a66-c854-4e14-bb9b-fd5b6a48e5c9",Severity="Warning",Description="Old",PreExisting=true,FailingElementIds={11}}}};
 var mixed=new FailureIncident {IncidentId="inc-mixed",Source="preprocessor",State="open",Action="rolled_back",MessageCount=2,
  Messages={
   new FailureMessage {DefinitionId="cf531a66-c854-4e14-bb9b-fd5b6a48e5c9",Severity="Warning",Description="Old",PreExisting=true,FailingElementIds={11}},
   new FailureMessage {DefinitionId="b4176cef-6086-45a8-a066-c3fd424c9412",Severity="Warning",Description="New",FailingElementIds={22}}
  }};
 probe.Incidents.Add(purePre); probe.Operation.IncidentIds.Add(purePre.IncidentId);
 probe.Incidents.Add(mixed); probe.Operation.IncidentIds.Add(mixed.IncidentId);
 var receipt=new JObject(); probe.Enrich(receipt); return receipt.ToString();
}
public static string ReceiptForStorageFailedPreExisting() {
 var probe=new Probe();
 probe.Stopped=true; probe.StorageFailed=true; probe.ErrorCode="FAILURE_STORAGE_FAILED";
 probe.Operation.Outcome="rolled_back"; probe.Operation.RequiresReview=true;
 var failed=new FailureIncident {IncidentId="inc-pre-failed",Source="preprocessor",State="observed",Action="pre_existing_warnings",Persistence="failed",MessageCount=1,
  Messages={new FailureMessage {DefinitionId="cf531a66-c854-4e14-bb9b-fd5b6a48e5c9",Severity="Warning",Description="Old",PreExisting=true,FailingElementIds={11}}}};
 probe.Incidents.Add(failed); probe.Operation.IncidentIds.Add(failed.IncidentId);
 var receipt=new JObject(); probe.Enrich(receipt); return receipt.ToString();
}
public static object[] RunTruncatedElementCapture(FailureLedgerStore store,FailureModel model) {
 var probe=new Probe {Store=store,_state=new DocumentState {Model=model},_capturedReferences=50000};
 probe.Operation.WarningPolicy="rollback";
 probe.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
 probe._state.ElementIndex.EnsureIndexed(probe.ElementIndexLimit,()=>2,()=>new long[]{11,12});
 probe._beforeIndexes[probe._state.LiveId]=probe._state.ElementIndex.CreateBeforeView(probe.ElementIndexLimit);
 var before=new WarningBaseline();
 before.Add("cf531a66-c854-4e14-bb9b-fd5b6a48e5c9",new long[0]);
 probe._warningBaselines[probe._state.LiveId]=before;
 var accessor=new FailuresAccessor {Failure=new NativeFailure {Severity=FailureSeverity.Warning}};
 var result=probe.Process(accessor,"preprocessor");
 probe.Operation.Execution="completed";probe.Operation.Outcome="rolled_back";
 var receipt=new JObject { ["success"]=false };
 probe.Enrich(receipt);
 return new object[]{result.ToString(),probe.Operation.OperationId,receipt.ToString()};
}
public static string ReceiptForAcceptedDialog() {
 var probe=new Probe();
 probe.Operation.WarningPolicy="accept-and-log";
 probe.Operation.Outcome="committed";
 probe.Incidents.Add(new FailureIncident {Source="dialog",State="accepted_by_rule"});
 var receipt=new JObject();probe.Enrich(receipt);return receipt.ToString();
}
// baseline: the model's warnings before the write. The fixture warning is posted for element 11.
public static object[] RunPreExisting(FailureLedgerStore store,FailureModel model,string policy,string baseline,bool completeIndex) {
 var probe=new Probe {Store=store,_state=new DocumentState {Model=model}};
 probe.Operation.WarningPolicy=policy;
 probe.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
 if(completeIndex) {
  probe._state.ElementIndex.EnsureIndexed(probe.ElementIndexLimit,()=>2,()=>new long[]{11,12});
  probe._beforeIndexes[probe._state.LiveId]=probe._state.ElementIndex.CreateBeforeView(probe.ElementIndexLimit);
 }
 var before=new WarningBaseline();
 if(baseline=="same_or_superset") before.Add("CF531A66-C854-4E14-BB9B-FD5B6A48E5C9",new long[]{11,12});
 if(baseline=="other_elements") before.Add("cf531a66-c854-4e14-bb9b-fd5b6a48e5c9",new long[]{12});
 if(baseline=="other_definition") before.Add("b4176cef-6086-45a8-a066-c3fd424c9412",new long[]{11,12});
 probe._warningBaselines[probe._state.LiveId]=before;
 var accessor=new FailuresAccessor {Failure=new NativeFailure {Severity=FailureSeverity.Warning}};
 var result=probe.Process(accessor,"preprocessor");
 probe.Operation.Execution="completed";probe.Operation.Outcome=result==FailureProcessingResult.Continue?"committed":"rolled_back";
 probe.Operation.MutationApplied=result==FailureProcessingResult.Continue;
 var receipt=new JObject { ["success"]=result==FailureProcessingResult.Continue };
 probe.Enrich(receipt);
 return new object[]{result.ToString(),accessor.Deleted,probe.Operation.OperationId,receipt.ToString()};
}
public static object[] Run(FailureLedgerStore store,FailureModel model,string policy,string severity,bool incomplete) {
 var probe=new Probe {Store=store,_state=new DocumentState {Model=model}};
 probe.Operation.WarningPolicy=policy;
 probe.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
 if(!incomplete) {
  probe._state.ElementIndex.EnsureIndexed(probe.ElementIndexLimit,()=>1,()=>new long[]{11});
  probe._beforeIndexes[probe._state.LiveId]=probe._state.ElementIndex.CreateBeforeView(probe.ElementIndexLimit);
 }
 var accessor=new FailuresAccessor {Failure=new NativeFailure {Severity=(FailureSeverity)Enum.Parse(typeof(FailureSeverity),severity)}};
 var result=probe.Process(accessor,"preprocessor");
 probe.Operation.Execution="completed";probe.Operation.Outcome=result==FailureProcessingResult.Continue?"committed":"rolled_back";
 probe.Operation.MutationApplied=result==FailureProcessingResult.Continue;
 var receipt=new JObject { ["success"]=result==FailureProcessingResult.Continue };
 probe.Enrich(receipt);
 return new object[]{result.ToString(),accessor.Deleted,probe.Operation.OperationId,receipt.ToString()};
}
""";
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }
}
