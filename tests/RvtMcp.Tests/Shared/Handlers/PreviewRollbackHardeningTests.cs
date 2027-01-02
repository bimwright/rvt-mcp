using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Track A hardening tests for BW-REPORT-002 v1.1:
/// - RO-FIX-01: PreviewChangesHandler workshared partial-rollback / unconfirmed-rollback detection & McpRollbackStatus
/// - RO-FIX-03: DeleteElementHandler + WorksharedBatchDelete blocking RevitLinkType/CADLinkType in preview
/// - RO-OWN: PreviewOwnership O(k + W + m) tracker and zero FilteredElementCollector guarantee
/// </summary>
public class PreviewRollbackHardeningTests
{
    // -------------------------------------------------------------------------
    // RO-FIX-01: McpRollbackStatus.WasCleanRollback unit tests
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("preview_changes")]
    [InlineData("capture_view_image")]
    public void RO_FIX_01_McpRollbackStatus_group_rolled_back_false_overrides_scope_flag(string commandName)
    {
        Assert.False(McpRollbackStatus.WasCleanRollback(
            commandName,
            new { group_rolled_back = false },
            scopeBatchRolledBack: true,
            hasPartialRollbackLeak: false));
    }

    [Theory]
    [InlineData("preview_changes")]
    [InlineData("capture_view_image")]
    [InlineData("batch_execute")]
    public void RO_FIX_01_McpRollbackStatus_partial_rollback_leak_always_returns_false(string commandName)
    {
        Assert.False(McpRollbackStatus.WasCleanRollback(
            commandName,
            new { group_rolled_back = true, rolledBack = true },
            scopeBatchRolledBack: true,
            hasPartialRollbackLeak: true));
    }

    [Theory]
    [InlineData("preview_changes", true, false, true)]
    [InlineData("preview_changes", null, true, true)]
    [InlineData("preview_changes", null, false, false)]
    [InlineData("capture_view_image", true, false, true)]
    [InlineData("capture_view_image", null, true, true)]
    [InlineData("capture_view_image", null, false, false)]
    public void RO_FIX_01_McpRollbackStatus_preview_and_capture_clean_cases(
        string commandName, bool? groupRolledBack, bool scopeBatchRolledBack, bool expected)
    {
        object data = groupRolledBack.HasValue ? new { group_rolled_back = groupRolledBack.Value } : null;
        Assert.Equal(expected, McpRollbackStatus.WasCleanRollback(
            commandName, data, scopeBatchRolledBack, hasPartialRollbackLeak: false));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(null, true, false)]
    public void RO_FIX_01_McpRollbackStatus_batch_execute_and_other_commands(
        bool? rolledBack, bool scopeBatchRolledBack, bool expected)
    {
        object data = rolledBack.HasValue ? new { rolledBack = rolledBack.Value } : null;
        Assert.Equal(expected, McpRollbackStatus.WasCleanRollback(
            "batch_execute", data, scopeBatchRolledBack, hasPartialRollbackLeak: false));
        Assert.False(McpRollbackStatus.WasCleanRollback(
            "move_elements", new { rolledBack = true, group_rolled_back = true }, true, false));
    }

    // -------------------------------------------------------------------------
    // RO-FIX-01: PreviewChangesHandler Roslyn probe
    // -------------------------------------------------------------------------

    private static readonly Lazy<Func<string, JObject>> PreviewHandlerProbe = new(() => HandlerProbe.Compile(
        PreviewSeam + FailureControlSourceForPreview(),
        new[]
        {
            "src/shared/Handlers/Views/PreviewChangesHandler.cs",
            "src/shared/Handlers/Views/PreviewRequest.cs",
            "src/shared/Handlers/Views/PreviewRules.cs",
            "src/shared/Handlers/Views/CaptureCropRules.cs",
            "src/shared/Handlers/Views/PreviewOwnership.cs",
            "src/shared/Handlers/Views/PreviewOwnershipTracker.cs",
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
    [InlineData("deleted_leak")]
    [InlineData("deleted_leak_stopped")]
    public void RO_FIX_01_PreviewChangesHandler_aborts_before_group_2_when_rollback_leaves_deleted_element(string scenario)
    {
        var result = PreviewHandlerProbe.Value(scenario);

        Assert.False(result.Value<bool>("success"));
        Assert.StartsWith("MODEL_MAY_HAVE_CHANGED", result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("group_rolled_back"));
        Assert.Equal(1, result["data"]!.Value<int>("still_deleted_count"));
        Assert.Equal(new[] { 401 }, result["data"]!["still_deleted_ids"]!.Values<int>());
        Assert.Equal(0, result["data"]!.Value<int>("checked_out_count"));
        Assert.Single(result["data"]!["results"]!);
        Assert.Equal(new[] { "MCP: Preview changes" }, result["started_groups"]!.Values<string>());
        Assert.False(result.Value<bool>("batch_rolled_back"));
        Assert.False(result.Value<bool>("is_in_preview_after"));
        Assert.False(result.Value<bool>("is_in_batch_after"));
        Assert.Equal("partial", result.Value<string>("outcome"));
        Assert.True(result.Value<bool>("requires_review"));
        Assert.True(result.Value<bool>("mutation_applied"));
        Assert.False(result.Value<bool>("complete"));
        Assert.False(result.Value<bool>("doc_index_complete"));
    }

    [Fact]
    public void RO_FIX_01_PreviewChangesHandler_aborts_before_group_2_when_rollback_leaves_view_workset_checked_out()
    {
        var result = PreviewHandlerProbe.Value("workset_leak");

        Assert.False(result.Value<bool>("success"));
        Assert.StartsWith("MODEL_MAY_HAVE_CHANGED", result.Value<string>("error"));
        Assert.Contains("View \"Plan\"", result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("group_rolled_back"));
        Assert.Equal(0, result["data"]!.Value<int>("still_deleted_count"));
        Assert.Equal(1, result["data"]!.Value<int>("checked_out_count"));
        Assert.Equal(new[] { "View \"Plan\"" }, result["data"]!["checked_out_worksets"]!.Values<string>());
        Assert.Equal(new[] { "MCP: Preview changes" }, result["started_groups"]!.Values<string>());
        Assert.False(result.Value<bool>("batch_rolled_back"));
        Assert.Equal("partial", result.Value<string>("outcome"));
        Assert.True(result.Value<bool>("requires_review"));
        Assert.False(result.Value<bool>("complete"));
        Assert.False(result.Value<bool>("doc_index_complete"));
    }

    [Theory]
    [InlineData("unconfirmed_rollback")]
    [InlineData("unconfirmed_rollback_stopped")]
    [InlineData("rollback_throws_invalid_op")]
    public void RO_FIX_01_PreviewChangesHandler_unconfirmed_or_throwing_rollback_fails_closed_even_when_stopped(string scenario)
    {
        var result = PreviewHandlerProbe.Value(scenario);

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not confirm", result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("group_rolled_back"));
        Assert.Equal(new[] { "MCP: Preview changes" }, result["started_groups"]!.Values<string>());
        Assert.False(result.Value<bool>("batch_rolled_back"));
        Assert.True(result.Value<bool>("rollback_unconfirmed"));
        Assert.NotEqual("rolled_back", result.Value<string>("outcome"));
        Assert.True(result.Value<bool>("requires_review"));
        Assert.False(result.Value<bool>("complete"));
        Assert.False(result.Value<bool>("doc_index_complete"));
    }

    [Fact]
    public void RO_FIX_01_PreviewChangesHandler_group2_unconfirmed_clears_group1_clean_flag_and_invalidates_index()
    {
        var result = PreviewHandlerProbe.Value("group2_unconfirmed");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not confirm", result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("group_rolled_back"));
        Assert.Equal(new[] { "MCP: Preview changes", "MCP: Preview current state" }, result["started_groups"]!.Values<string>());
        Assert.False(result.Value<bool>("batch_rolled_back"));
        Assert.True(result.Value<bool>("rollback_unconfirmed"));
        Assert.NotEqual("rolled_back", result.Value<string>("outcome"));
        Assert.True(result.Value<bool>("requires_review"));
        Assert.False(result.Value<bool>("complete"));
        Assert.False(result.Value<bool>("doc_index_complete"));
    }

    [Fact]
    public void RO_FIX_01_PreviewChangesHandler_marks_IsInPreview_and_returns_ownership_report_on_clean_preview()
    {
        var result = PreviewHandlerProbe.Value("clean_workshared");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("group_rolled_back"));
        Assert.True(result.Value<bool>("was_in_preview"));
        Assert.True(result.Value<bool>("was_in_batch"));
        Assert.False(result.Value<bool>("is_in_preview_after"));
        Assert.False(result.Value<bool>("is_in_batch_after"));
        Assert.Equal(new[] { "MCP: Preview changes", "MCP: Preview current state" }, result["started_groups"]!.Values<string>());
        Assert.Equal(new[] { 200 }, result["data"]!["borrowed_element_ids"]!.Values<int>());
        Assert.Equal(new[] { 200 }, result["data"]!["confirmed_borrowed_ids"]!.Values<int>());
        Assert.Equal(new[] { 301 }, result["data"]!["indirect_owned_touched_ids"]!.Values<int>());
        Assert.Equal("rolled_back", result.Value<string>("outcome"));
        Assert.False(result.Value<bool>("requires_review"));
        Assert.True(result.Value<bool>("complete"));
        Assert.True(result.Value<bool>("doc_index_complete"));
    }

    // -------------------------------------------------------------------------
    // RO-FIX-03: DeleteElementHandler + WorksharedBatchDelete preview link refusal
    // -------------------------------------------------------------------------

    private static readonly Lazy<Func<string, JObject>> DeleteLinkProbe = new(() => HandlerProbe.Compile(
        DeleteLinkSeam,
        new[]
        {
            "src/shared/Handlers/Elements/WorksharedBatchDelete.cs",
            "src/shared/Handlers/Elements/DeleteElementHandler.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

    [Theory]
    [InlineData("[5]", "preview")]
    [InlineData("[5]", "preview workshared")]
    [InlineData("[6]", "preview")]
    [InlineData("[6]", "preview workshared")]
    [InlineData("[4,5]", "preview")]
    [InlineData("[4,6]", "preview workshared")]
    public void RO_FIX_03_Preview_refuses_RevitLinkType_and_CADLinkType_delete_before_any_transaction_commits(
        string elementIdsJson, string state)
    {
        var result = DeleteLinkProbe.Value(elementIdsJson + "|" + state);

        Assert.False(result.Value<bool>("success"));
        Assert.StartsWith("PREVIEW_DELETE_LINK_REFUSED:", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("commits"));
        Assert.Empty(result["missing"]!);
    }

    [Fact]
    public void RO_FIX_03_Preview_allows_normal_wall_delete_and_non_preview_batch_allows_link_types_without_trial()
    {
        var previewWall = DeleteLinkProbe.Value("[4]|preview");
        Assert.True(previewWall.Value<bool>("success"), previewWall.Value<string>("error"));
        Assert.Equal(1, previewWall.Value<int>("commits"));
        Assert.Equal(new[] { 4 }, previewWall["missing"]!.Values<int>());

        var batchRevitLink = DeleteLinkProbe.Value("[5]|batch workshared");
        Assert.True(batchRevitLink.Value<bool>("success"), batchRevitLink.Value<string>("error"));
        Assert.Equal(new[] { 5 }, batchRevitLink["data"]!["deletedIds"]!.Values<int>());
        Assert.Empty(batchRevitLink["data"]!["failedIds"]!);

        var batchCadLink = DeleteLinkProbe.Value("[6]|batch workshared");
        Assert.True(batchCadLink.Value<bool>("success"), batchCadLink.Value<string>("error"));
        Assert.Equal(new[] { 6 }, batchCadLink["data"]!["deletedIds"]!.Values<int>());
        Assert.Empty(batchCadLink["data"]!["failedIds"]!);
    }

    // -------------------------------------------------------------------------
    // RO-OWN: PreviewOwnershipTracker unit tests + zero-collector Roslyn probe
    // -------------------------------------------------------------------------

    [Fact]
    public void RO_OWN_PreviewOwnershipTracker_separates_confirmed_indirect_editable_preowned_and_added()
    {
        var tracker = new PreviewOwnershipTracker();
        tracker.RecordEditableWorksets(new[] { 10 });
        tracker.RecordPreChecked(100, ownedByCurrentUser: true);
        tracker.RecordPreChecked(200, ownedByCurrentUser: false);
        tracker.RecordPreChecked(201, ownedByCurrentUser: false);
        tracker.RecordPreChecked(202, ownedByCurrentUser: false);
        // Explicitly pre-checked as unowned even though its workset is editable -> still ConfirmedBorrowed if owned after!
        tracker.RecordPreChecked(204, ownedByCurrentUser: false);

        // Tx 1 adds 400 and modifies 100, 200, 204, 300, 301, 202.
        tracker.RecordDocumentChanges(
            added: new long[] { 400 },
            modified: new long[] { 301, 200, 204, 100, 300, 400, 202 },
            deleted: new long[] { 201 });
        // Untouched element 203 is never recorded in touched IDs.

        var ownedAfter = new HashSet<long> { 100, 200, 201, 204, 300, 301, 400, 203 };
        var worksets = new Dictionary<long, int>
        {
            [100] = 20,
            [200] = 20,
            [201] = 20,
            [202] = 20,
            [204] = 10, // editable workset, but explicitly pre-checked unowned before
            [300] = 10, // already editable workset before preview, NOT pre-checked
            [301] = 20, // locked workset, NOT pre-checked
            [400] = 20, // added during preview
            [203] = 20  // never touched
        };

        var queried = new HashSet<long>();
        var report = tracker.EvaluatePostRollback(
            id => { queried.Add(id); return ownedAfter.Contains(id); },
            id => worksets.TryGetValue(id, out var ws) ? ws : (int?)null);

        Assert.Equal(new long[] { 200, 201, 204 }, report.ConfirmedBorrowed);
        Assert.Equal(new long[] { 301 }, report.IndirectOwnedTouched);
        Assert.DoesNotContain(400L, queried);
        Assert.DoesNotContain(203L, queried);
    }

    [Fact]
    public void F03_PreviewOwnershipTracker_skips_preowned_and_added_before_isOwnedAfter_and_sorts_only_outputs()
    {
        var tracker = new PreviewOwnershipTracker();
        tracker.RecordPreChecked(100, ownedByCurrentUser: true);
        tracker.RecordPreChecked(200, ownedByCurrentUser: false);

        tracker.RecordDocumentChanges(
            added: new long[] { 300 },
            modified: new long[] { 100, 200, 300, 400 },
            deleted: Array.Empty<long>());

        var queriedOwnedIds = new List<long>();
        var queriedWorksetIds = new List<long>();

        var report = tracker.EvaluatePostRollback(
            id =>
            {
                queriedOwnedIds.Add(id);
                return id == 200 || id == 400;
            },
            id =>
            {
                queriedWorksetIds.Add(id);
                return 20;
            });

        Assert.Equal(2, queriedOwnedIds.Count);
        Assert.Contains(200L, queriedOwnedIds);
        Assert.Contains(400L, queriedOwnedIds);
        Assert.DoesNotContain(100L, queriedOwnedIds);
        Assert.DoesNotContain(300L, queriedOwnedIds);

        Assert.Equal(new long[] { 400 }, queriedWorksetIds);
        Assert.Equal(new long[] { 200 }, report.ConfirmedBorrowed);
        Assert.Equal(new long[] { 400 }, report.IndirectOwnedTouched);

        // Verify output lists are still sorted ascending regardless of insertion order.
        var unsorted = new PreviewOwnershipTracker();
        unsorted.RecordPreChecked(250, ownedByCurrentUser: false);
        unsorted.RecordPreChecked(210, ownedByCurrentUser: false);
        unsorted.RecordDocumentChanges(
            added: Array.Empty<long>(),
            modified: new long[] { 450, 250, 410, 210 },
            deleted: Array.Empty<long>());

        var sortedReport = unsorted.EvaluatePostRollback(_ => true, _ => 20);
        Assert.Equal(new long[] { 210, 250 }, sortedReport.ConfirmedBorrowed);
        Assert.Equal(new long[] { 410, 450 }, sortedReport.IndirectOwnedTouched);

        // Two-call sequence where an ID is recorded modified before being recorded added:
        // EvaluatePostRollback's _addedIds.Contains(id) guard must still skip it before callbacks.
        var modifiedThenAdded = new PreviewOwnershipTracker();
        modifiedThenAdded.RecordDocumentChanges(
            added: Array.Empty<long>(),
            modified: new long[] { 300, 400 },
            deleted: Array.Empty<long>());
        modifiedThenAdded.RecordDocumentChanges(
            added: new long[] { 300 },
            modified: Array.Empty<long>(),
            deleted: Array.Empty<long>());

        var queriedLater = new List<long>();
        var laterReport = modifiedThenAdded.EvaluatePostRollback(
            id => { queriedLater.Add(id); return true; },
            _ => 20);
        Assert.Equal(new long[] { 400 }, queriedLater);
        Assert.Equal(new long[] { 400 }, laterReport.IndirectOwnedTouched);
    }

    private static readonly Lazy<Func<string, JObject>> OwnershipProbe = new(() => HandlerProbe.Compile(
        OwnershipSeam,
        new[]
        {
            "src/shared/Handlers/Views/PreviewOwnership.cs",
            "src/shared/Handlers/Views/PreviewOwnershipTracker.cs",
            "src/shared/Handlers/Views/PreviewRules.cs",
            "src/shared/Handlers/Views/CaptureCropRules.cs",
            "src/shared/Handlers/Runtime/BatchExecutor.cs",
            "src/shared/Handlers/Runtime/BatchStepBinding.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

    [Fact]
    public void RO_OWN_PreviewOwnership_never_constructs_FilteredElementCollector_and_tracks_1hop_and_touched_elements()
    {
        var result = OwnershipProbe.Value("workshared");

        Assert.True(result.Value<bool>("owns_view"));
        Assert.True(result.Value<bool>("owns_target"));
        Assert.Empty(result["not_owned"]!);
        // 200 (Host), 201 (Insert), 202 (Joined) are all pre-checked 1-hop elements that became owned!
        Assert.Equal(new[] { 200, 201, 202 }, result["confirmed_borrowed"]!.Values<int>());
        Assert.Equal(new[] { 301 }, result["indirect_owned_touched"]!.Values<int>());
        Assert.Equal(0, result.Value<int>("remaining_subscribers"));
        Assert.True(result.Value<bool>("workset_collector_disposed"));
        // Touched element 203 was deleted and stayed missing after rollback -> GetCheckoutStatus was NEVER called on it!
        Assert.False(result.Value<bool>("queried_missing_deleted_element"));
    }

    [Fact]
    public void RO_OWN_PreviewOwnership_non_workshared_is_noop_and_returns_null_report()
    {
        var result = OwnershipProbe.Value("non_workshared");

        Assert.True(result.Value<bool>("owns_view"));
        Assert.True(result.Value<bool>("owns_target"));
        Assert.Empty(result["not_owned"]!);
        Assert.True(result.Value<bool>("report_is_null"));
        Assert.True(result.Value<bool>("subscription_is_null"));
    }

    // -------------------------------------------------------------------------
    // Helpers & Roslyn probe seams
    // -------------------------------------------------------------------------

    private static string FailureControlSourceForPreview([CallerFilePath] string file = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../../src/shared/Failures/FailureControl.cs"));
        var control = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "FailureControl");
        var scope = control.Members.OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "Scope");
        return "\nnamespace RvtMcp.Plugin.Failures { internal static class FailureControl { internal static Scope Active;"
            + Members(control, "IsStopped", "IsInBatch", "IsInPreview", "ThrowIfStopped",
                "NotifyBatchRolledBack", "NotifyBatchRollbackUnconfirmed",
                "DeletedDespiteRollback", "CheckedOutDespiteRollback", "BeginBatch", "BeginPreview", "BatchMarker")
            + PreviewScopeStubs
            + Members(scope, "PreviewDepth", "GroupStates", "GroupMarks", "GroupElementFrames", "GroupElementFrame",
                "PushGroupElementFrame", "IsTopGroupDocument", "RollbackTopGroupElementIndexes",
                "InvalidateTopGroupElementIndexes", "InvalidateGroupElementFrame", "InvalidateDocumentElementIndex",
                "ExitGroupElementFrame",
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

    private const string PreviewScopeStubs = """
 internal sealed class DocumentState { internal Document Document; internal string LiveId="doc"; internal FailureModel Model=new FailureModel{ModelScopeKey="m"}; internal readonly FailureElementIndex ElementIndex=new FailureElementIndex(); }
 internal static readonly Dictionary<Document,DocumentState> Documents=new Dictionary<Document,DocumentState>();
 private static DocumentState State(Document doc)=>doc!=null&&Documents.TryGetValue(doc,out var s)?s:null;
 private static void RecordWindowIncidents(Scope scope){}
 private static string Bounded(string value)=>value;
 internal sealed class Scope {
  internal bool IsRead,Stopped,Cancelled,AnyCommitted,NativeCommitted,BatchRolledBack,RollbackUnconfirmed,StorageFailed,Persisted=true,ExecutionStarted=true,_activeDocumentBeforeObserved=true;
  internal int ElementIndexLimit=FailureElementIndex.DefaultLimit;
  internal string ErrorCode,NativeOutcome;
  internal UIApplication Application=new UIApplication();
  internal readonly FailureOperation Operation=new FailureOperation();
  internal readonly List<FailureIncident> Incidents=new List<FailureIncident>();
  internal FailureIncident NewIncident(DocumentState state,string source,string transaction,string status="open",string action="rolled_back")=>new FailureIncident();
  internal void Record(FailureIncident incident){}
  internal void StorageFailure(){}
  internal BeforeEditElementIndex TryGetBeforeIndex(string liveDocumentId)=>null;
  internal void RecordElementIndexStatus(string modelScopeKey,FailureElementIndexStatus status){}
""";

    private const string PreviewSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Failures;
using RvtMcp.Plugin.Failures;
using RvtMcp.Plugin.Handlers;

namespace Autodesk.Revit.Exceptions {
 public class ApplicationException : Exception { public ApplicationException(string m = "") : base(m) {} }
}
namespace Autodesk.Revit.DB {
 public enum CheckoutStatus { OwnedByCurrentUser, OwnedByOtherUser, NotOwned }
 public enum UndoOperation { TransactionCommitted, TransactionRolledBack, TransactionUndone, TransactionRedone, TransactionGroupRolledBack }
 public enum WorksetKind { FamilyWorkset, ViewWorkset, UserWorkset }
 public enum TransactionStatus { Started, Committed, RolledBack }
 public class WorksetId { public int IntegerValue; public WorksetId(int id = 0) { IntegerValue = id; } }
 public class Workset { public WorksetId Id; public string Name; public WorksetKind Kind; public bool IsEditable; }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static readonly ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
 }
 public class Element { public ElementId Id; public WorksetId WorksetId = new WorksetId(20); }
 public class View : Element {}
 public class FamilyInstance : Element { public Element Host; }
 public class HostObject : Element { public List<ElementId> Inserts = new List<ElementId>(); public IList<ElementId> FindInserts(bool a, bool b, bool c, bool d) => Inserts; }
 public static class JoinGeometryUtils { public static ICollection<ElementId> GetJoinedElements(Document d, Element e) => new List<ElementId>(); }
 public class WorksharingTooltipInfo { public string Owner = ""; }
 public static class WorksharingUtils {
  public static CheckoutStatus GetCheckoutStatus(Document doc, ElementId id) => doc.Owned.Contains(id.IntegerValue) ? CheckoutStatus.OwnedByCurrentUser : CheckoutStatus.NotOwned;
  public static WorksharingTooltipInfo GetWorksharingTooltipInfo(Document doc, ElementId id) => new WorksharingTooltipInfo();
 }
 public class FilteredWorksetCollector : IEnumerable<Workset>, IDisposable {
  private readonly Document _doc;
  public FilteredWorksetCollector(Document doc) { _doc = doc; }
  public IEnumerator<Workset> GetEnumerator() => _doc.Worksets.GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
  public void Dispose() {}
 }
 public class FilteredElementCollector {
  public FilteredElementCollector(Document doc) { throw new InvalidOperationException("FilteredElementCollector must never be used by PreviewOwnership."); }
 }
 public class Document {
  public bool IsWorkshared = true, IsReadOnly, IsModifiable, IsValidObject = true;
  public bool FailDeleteRestore, UnconfirmRollback, UnconfirmGroup2Rollback, ThrowInvalidOpOnRollback;
  public List<string> StartedGroups = new List<string>();
  public Dictionary<int, Element> Elements = new Dictionary<int, Element>();
  public HashSet<int> Owned = new HashSet<int>();
  public List<Workset> Worksets = new List<Workset>();
  public Element GetElement(ElementId id) => Elements.TryGetValue(id.IntegerValue, out var e) ? e : null;
 }
 public class TransactionGroup : IDisposable {
  private readonly Document _doc;
  private readonly string _name;
  public TransactionGroup(Document doc, string name) { _doc = doc; _name = name; }
  public TransactionStatus Start() { _doc.StartedGroups.Add(_name); return TransactionStatus.Started; }
  public TransactionStatus RollBack() {
   if (_doc.ThrowInvalidOpOnRollback) throw new InvalidOperationException("simulated non-Revit rollback error");
   if (_doc.UnconfirmRollback) return TransactionStatus.Committed;
   if (_doc.UnconfirmGroup2Rollback && _name == "MCP: Preview current state") return TransactionStatus.Committed;
   if (!_doc.FailDeleteRestore && !_doc.Elements.ContainsKey(401)) _doc.Elements[401] = new View { Id = new ElementId(401) };
   return TransactionStatus.RolledBack;
  }
  public TransactionStatus Assimilate() => TransactionStatus.Committed;
  public void Dispose() {}
 }
}
namespace Autodesk.Revit.DB.Events {
 public class DocumentChangedEventArgs : EventArgs {
  public Document Doc;
  public UndoOperation Operation = UndoOperation.TransactionCommitted;
  public List<ElementId> Added = new List<ElementId>();
  public List<ElementId> Modified = new List<ElementId>();
  public List<ElementId> Deleted = new List<ElementId>();
  public Document GetDocument() => Doc;
  public ICollection<ElementId> GetAddedElementIds() => Added;
  public ICollection<ElementId> GetModifiedElementIds() => Modified;
  public ICollection<ElementId> GetDeletedElementIds() => Deleted;
 }
}
namespace Autodesk.Revit.ApplicationServices {
 public class Application {
  public event EventHandler<DocumentChangedEventArgs> DocumentChanged;
  public void FireDocumentChanged(DocumentChangedEventArgs args) => DocumentChanged?.Invoke(this, args);
 }
}
namespace Autodesk.Revit.UI {
 public class UIDocument { public Document Document; public View ActiveView; }
 public class UIApplication { public UIDocument ActiveUIDocument; public Application Application = new Application(); }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand { string Name { get; } string Description { get; } string ParametersSchema { get; } CommandResult Execute(UIApplication app, string paramsJson); }
 public class CommandResult {
  public bool Success; public string Error; public object Data;
  public static CommandResult Fail(string error) => new CommandResult { Error = error };
  public static CommandResult Ok(object data) => new CommandResult { Success = true, Data = data };
 }
 public class CommandDispatcher {
  public Dictionary<string, IRevitCommand> Commands = new Dictionary<string, IRevitCommand>();
  public IRevitCommand GetCommand(string name) => Commands.TryGetValue(name, out var c) ? c : null;
  public bool IsBakedCommand(string name) => false;
 }
 public class RvtMcpConfig {
  public bool ReadOnlyOrDefault, EnableSendCodeOrDefault, EnableToolbakerOrDefault, EnableAdaptiveBakeOrDefault, IsConfigCorrupt;
  public static RvtMcpConfig LoadReadOnly() => new RvtMcpConfig();
 }
 public static class ToolReadPolicy {
  public static string Rejection(string n, bool a, bool b, bool c, bool d, bool e) => null;
  public static string DocumentRejection(string n, string a, string b) => null;
  public static bool IsReadOnly(string n) => false;
 }
 public static class DocumentTargetGuard { public static JObject Capture(UIApplication app) => new JObject { ["document_id"] = "doc-1" }; }
 public class Validation { public bool IsValid = true; public string Error; }
 public static class SchemaValidator { public static Validation Validate(string schema, string json, bool rejectUnknownKeys, bool rejectSafetyScopeKeys) => new Validation(); }
}
namespace RvtMcp.Plugin.Handlers {
 internal sealed class PreviewCamera {
  public bool FramesChanges => true;
  public PreviewCamera(Document doc, View view, int pixelSize, bool frameChanges, bool canEditView) {}
  public string ViewError() => null;
  public void Include(IEnumerable<long> elementIds) {}
  public string Export() => "mock.png";
 }
 internal static class PreviewImages {
  public static object Compare(string beforePath, string afterPath, out int? changedPixels) {
   changedPixels = 42;
   return new { before = new { saved_path = beforePath }, after = new { saved_path = afterPath }, diff = new { saved_path = "diff.png" } };
  }
 }
}
public class MoveStub : IRevitCommand {
 public string Scenario;
 public bool SawInPreview, SawInBatch;
 public string Name => "move_elements";
 public string Description => "";
 public string ParametersSchema => "{}";
 public CommandResult Execute(UIApplication app, string paramsJson) {
  SawInPreview = FailureControl.IsInPreview;
  SawInBatch = FailureControl.IsInBatch;
  var doc = app.ActiveUIDocument.Document;
  if (Scenario == "deleted_leak" || Scenario == "deleted_leak_stopped") {
   doc.Elements.Remove(401);
   FailureControl.Active.AnyCommitted = true;
   FailureControl.Active.BatchRolledBack = false;
   FailureControl.Active.RecordGroupDeletions(doc, new long[0], new long[] { 401 });
   if (Scenario == "deleted_leak_stopped") { FailureControl.Active.Stopped = true; FailureControl.Active.ErrorCode = "REVIT_FAILURE_ROLLED_BACK"; }
  } else if (Scenario == "workset_leak") {
   doc.Worksets.First(w => w.Name == "View \"Plan\"").IsEditable = true;
   FailureControl.Active.AnyCommitted = true;
   FailureControl.Active.BatchRolledBack = false;
   FailureControl.Active.RecordGroupDeletions(doc, new long[0], new long[0]);
  } else if (Scenario == "unconfirmed_rollback_stopped") {
   FailureControl.Active.AnyCommitted = true;
   FailureControl.Active.Stopped = true;
   FailureControl.Active.ErrorCode = "REVIT_FAILURE_ROLLED_BACK";
  } else if (Scenario == "group2_unconfirmed" || Scenario == "unconfirmed_rollback" || Scenario == "rollback_throws_invalid_op") {
   FailureControl.Active.AnyCommitted = true;
  } else if (Scenario == "clean_workshared") {
   // Touch 1-hop host 200 (pre-checked unowned) and indirect 301 (not pre-checked, locked workset) -> both borrowed.
   doc.Owned.Add(200);
   doc.Owned.Add(301);
   app.Application.FireDocumentChanged(new DocumentChangedEventArgs {
    Doc = doc,
    Operation = UndoOperation.TransactionCommitted,
    Modified = new List<ElementId> { new ElementId(100), new ElementId(200), new ElementId(301) }
   });
  }
  return CommandResult.Ok(new { moved = 1 });
 }
}
public static class Probe {
 public static string Run(string scenario) {
  FailureControl.Documents.Clear();
  var view = new View { Id = new ElementId(50) };
  var host = new Element { Id = new ElementId(200), WorksetId = new WorksetId(20) };
  var target = new FamilyInstance { Id = new ElementId(100), Host = host, WorksetId = new WorksetId(20) };
  var indirect = new Element { Id = new ElementId(301), WorksetId = new WorksetId(20) };
  var victimView = new View { Id = new ElementId(401), WorksetId = new WorksetId(20) };
  var doc = new Document {
   IsWorkshared = true,
   FailDeleteRestore = scenario == "deleted_leak" || scenario == "deleted_leak_stopped",
   UnconfirmRollback = scenario == "unconfirmed_rollback" || scenario == "unconfirmed_rollback_stopped",
   UnconfirmGroup2Rollback = scenario == "group2_unconfirmed",
   ThrowInvalidOpOnRollback = scenario == "rollback_throws_invalid_op"
  };
  doc.Elements[50] = view;
  doc.Elements[100] = target;
  doc.Elements[200] = host;
  doc.Elements[301] = indirect;
  doc.Elements[401] = victimView;
  doc.Owned.Add(50);
  doc.Owned.Add(100);
  doc.Worksets.Add(new Workset { Id = new WorksetId(1), Name = "View \"Plan\"", Kind = WorksetKind.ViewWorkset, IsEditable = false });
  doc.Worksets.Add(new Workset { Id = new WorksetId(20), Name = "Locked", Kind = WorksetKind.UserWorkset, IsEditable = false });

  var docState = new FailureControl.DocumentState { Document = doc };
  docState.ElementIndex.EnsureIndexed(100, () => doc.Elements.Count, () => doc.Elements.Keys.Select(k => (long)k));
  FailureControl.Documents[doc] = docState;

  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc, ActiveView = view } };
  FailureControl.Active = new FailureControl.Scope { Application = app };

  var move = new MoveStub { Scenario = scenario };
  var dispatcher = new CommandDispatcher();
  dispatcher.Commands["move_elements"] = move;
  var handler = new PreviewChangesHandler(dispatcher);
  var result = handler.Execute(app, "{\"commands\":[{\"command\":\"move_elements\",\"params\":{\"elementIds\":[100]}}]}");
  var scope = FailureControl.Active;
  scope.Complete(result);
  var op = scope.Operation;

  return JsonConvert.SerializeObject(new {
   success = result.Success,
   error = result.Error,
   data = result.Data,
   started_groups = doc.StartedGroups,
   was_in_preview = move.SawInPreview,
   was_in_batch = move.SawInBatch,
   is_in_preview_after = FailureControl.IsInPreview,
   is_in_batch_after = FailureControl.IsInBatch,
   batch_rolled_back = scope.BatchRolledBack,
   rollback_unconfirmed = scope.RollbackUnconfirmed,
   outcome = op.Outcome,
   requires_review = op.RequiresReview,
   mutation_applied = op.MutationApplied,
   complete = op.Complete,
   doc_index_complete = docState.ElementIndex.IsComplete
  });
 }
}
""";

    private const string DeleteLinkSeam = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autodesk.Revit.DB {
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static readonly ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
 }
 public class Element {
  public bool Alive = true;
  private ElementId _id;
  public string Name;
  public ElementId Id { get => Alive ? _id : throw new InvalidOperationException("invalid object"); set => _id = value; }
  public Element Fresh() { var copy = (Element)MemberwiseClone(); copy.Alive = true; return copy; }
 }
 public class View : Element {}
 public class Family : Element {}
 public class RevitLinkType : Element {}
 public class CADLinkType : Element {}
 public enum ModelUpdatesStatus { CurrentWithCentral, NotYetInCentral }
 public static class WorksharingUtils {
  public static ModelUpdatesStatus GetModelUpdatesStatus(Document d, ElementId id) => ModelUpdatesStatus.CurrentWithCentral;
 }
 public class Document {
  public bool IsWorkshared, IsDetached;
  public int Commits;
  public Dictionary<int, Element> Elements = new Dictionary<int, Element>();
  public Dictionary<int, Element> Before;
  public T Add<T>(int id, string name, T el) where T : Element { el.Id = new ElementId(id); el.Name = name; Elements[id] = el; return el; }
  public Element GetElement(ElementId id) => Elements.TryGetValue(id.IntegerValue, out var e) ? e : null;
  public ICollection<ElementId> Delete(ElementId id) {
   if (Before == null) throw new InvalidOperationException("no transaction");
   var el = GetElement(id) ?? throw new ArgumentException("not found");
   el.Alive = false;
   Elements.Remove(id.IntegerValue);
   // Simulate Revit removing RevitLinkType and CADLinkType outside the transaction!
   if (el is RevitLinkType || el is CADLinkType) Before.Remove(id.IntegerValue);
   return new List<ElementId> { id };
  }
 }
 public enum TransactionStatus { Committed, RolledBack }
 public class FailureHandlingOptions { public FailureHandlingOptions SetClearAfterRollback(bool clear) => this; }
 public class Transaction : IDisposable {
  private readonly Document _doc;
  public Transaction(Document doc, string name) { _doc = doc; }
  public void Start() { _doc.Before = new Dictionary<int, Element>(_doc.Elements); }
  public bool HasStarted() => _doc.Before != null;
  public FailureHandlingOptions GetFailureHandlingOptions() => new FailureHandlingOptions();
  public void SetFailureHandlingOptions(FailureHandlingOptions o) {}
  public TransactionStatus Commit() { _doc.Before = null; _doc.Commits++; return TransactionStatus.Committed; }
  public TransactionStatus RollBack() { _doc.Elements = _doc.Before.ToDictionary(p => p.Key, p => p.Value.Alive ? p.Value : p.Value.Fresh()); _doc.Before = null; return TransactionStatus.RolledBack; }
  public void Dispose() { if (HasStarted()) RollBack(); }
 }
}
namespace Autodesk.Revit.UI {
 public class UIDocument { public Document Document; }
 public class UIApplication { public UIDocument ActiveUIDocument; }
}
namespace RvtMcp.Plugin.Failures {
 public static class FailureControl { public static bool IsInBatch; public static bool IsInPreview; }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand { CommandResult Execute(UIApplication app, string paramsJson); }
 public class CommandResult {
  public bool Success; public string Error; public object Data;
  public static CommandResult Fail(string error) => new CommandResult { Error = error };
  public static CommandResult Ok(object data) => new CommandResult { Success = true, Data = data };
 }
}
public static class Probe {
 public static string Run(string scenario) {
  var parts = scenario.Split('|');
  var flags = parts[1].Split(' ');
  var doc = new Document { IsWorkshared = flags.Contains("workshared") };
  doc.Add(4, "Wall", new Element());
  doc.Add(5, "Arch.rvt", new RevitLinkType());
  doc.Add(6, "Site.dwg", new CADLinkType());
  var all = doc.Elements.Keys.ToList();
  RvtMcp.Plugin.Failures.FailureControl.IsInPreview = flags.Contains("preview");
  RvtMcp.Plugin.Failures.FailureControl.IsInBatch = flags.Contains("batch") || flags.Contains("preview");
  var handler = new RvtMcp.Plugin.Handlers.DeleteElementHandler();
  var result = handler.Execute(new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } }, "{\"elementIds\":" + parts[0] + "}");
  return JsonConvert.SerializeObject(new {
   success = result.Success,
   error = result.Error,
   data = result.Data,
   commits = doc.Commits,
   missing = all.Where(id => !doc.Elements.ContainsKey(id))
  });
 }
}
""";

    private const string OwnershipSeam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Newtonsoft.Json;
using RvtMcp.Plugin.Handlers;

namespace Autodesk.Revit.DB {
 public enum CheckoutStatus { OwnedByCurrentUser, OwnedByOtherUser, NotOwned }
 public enum UndoOperation { TransactionCommitted, TransactionRolledBack, TransactionUndone, TransactionRedone, TransactionGroupRolledBack }
 public class WorksetId { public int IntegerValue; public WorksetId(int id = 0) { IntegerValue = id; } }
 public class Workset { public WorksetId Id; public string Name; public bool IsEditable; }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id) { IntegerValue = id; }
  public static readonly ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue;
  public override int GetHashCode() => IntegerValue;
 }
 public class Element { public ElementId Id; public WorksetId WorksetId = new WorksetId(20); }
 public class FamilyInstance : Element { public Element Host; }
 public class HostObject : Element {
  public bool ThrowOnFindInserts;
  public List<ElementId> Inserts = new List<ElementId>();
  public IList<ElementId> FindInserts(bool a, bool b, bool c, bool d) => ThrowOnFindInserts ? throw new InvalidOperationException("inserts unavailable") : Inserts;
 }
 public static class JoinGeometryUtils {
  public static ICollection<ElementId> GetJoinedElements(Document d, Element e) {
   if (d.ThrowOnJoinIds.Contains(e.Id.IntegerValue)) throw new InvalidOperationException("non-joinable element");
   return d.Joins.TryGetValue(e.Id.IntegerValue, out var list) ? list : new List<ElementId>();
  }
 }
 public class WorksharingTooltipInfo { public string Owner = ""; }
 public static class WorksharingUtils {
  public static CheckoutStatus GetCheckoutStatus(Document doc, ElementId id) {
   if (!doc.Elements.ContainsKey(id.IntegerValue)) {
    doc.QueriedMissingDeletedElement = true;
    throw new InvalidOperationException("GetCheckoutStatus called on missing element " + id.IntegerValue);
   }
   return doc.Owned.Contains(id.IntegerValue) ? CheckoutStatus.OwnedByCurrentUser : CheckoutStatus.NotOwned;
  }
  public static WorksharingTooltipInfo GetWorksharingTooltipInfo(Document doc, ElementId id) => new WorksharingTooltipInfo();
 }
 public class FilteredWorksetCollector : IEnumerable<Workset>, IDisposable {
  private readonly Document _doc;
  public FilteredWorksetCollector(Document doc) {
   if (!doc.IsWorkshared) throw new InvalidOperationException("FilteredWorksetCollector called on non-workshared doc.");
   _doc = doc;
  }
  public IEnumerator<Workset> GetEnumerator() => _doc.Worksets.GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
  public void Dispose() { _doc.WorksetCollectorDisposed = true; }
 }
 // Any construction of FilteredElementCollector MUST fail the test!
 public class FilteredElementCollector {
  public FilteredElementCollector(Document doc) {
   throw new InvalidOperationException("FilteredElementCollector must never be called by PreviewOwnership (O(k+W+m) violated).");
  }
 }
 public class Document {
  public bool IsWorkshared, IsValidObject = true, WorksetCollectorDisposed, QueriedMissingDeletedElement;
  public Dictionary<int, Element> Elements = new Dictionary<int, Element>();
  public HashSet<int> Owned = new HashSet<int>();
  public List<Workset> Worksets = new List<Workset>();
  public Dictionary<int, List<ElementId>> Joins = new Dictionary<int, List<ElementId>>();
  public HashSet<int> ThrowOnJoinIds = new HashSet<int>();
  public Element GetElement(ElementId id) => Elements.TryGetValue(id.IntegerValue, out var e) ? e : null;
 }
}
namespace Autodesk.Revit.DB.Events {
 public class DocumentChangedEventArgs : EventArgs {
  public Document Doc;
  public UndoOperation Operation = UndoOperation.TransactionCommitted;
  public List<ElementId> Added = new List<ElementId>();
  public List<ElementId> Modified = new List<ElementId>();
  public List<ElementId> Deleted = new List<ElementId>();
  public Document GetDocument() => Doc;
  public ICollection<ElementId> GetAddedElementIds() => Added;
  public ICollection<ElementId> GetModifiedElementIds() => Modified;
  public ICollection<ElementId> GetDeletedElementIds() => Deleted;
 }
}
namespace Autodesk.Revit.ApplicationServices {
 public class Application {
  public event EventHandler<DocumentChangedEventArgs> DocumentChanged;
  public int SubscriberCount => DocumentChanged?.GetInvocationList().Length ?? 0;
  public void Fire(DocumentChangedEventArgs args) => DocumentChanged?.Invoke(this, args);
 }
}
namespace RvtMcp.Plugin {
 public class RvtMcpConfig {
  public bool ReadOnlyOrDefault, EnableSendCodeOrDefault, EnableToolbakerOrDefault, EnableAdaptiveBakeOrDefault, IsConfigCorrupt;
 }
 public static class ToolReadPolicy {
  public static string Rejection(string n, bool a, bool b, bool c, bool d, bool e) => null;
  public static bool IsReadOnly(string n) => false;
 }
}
public static class Probe {
 public static string Run(string scenario) {
  var isWorkshared = scenario == "workshared";
  var doc = new Document { IsWorkshared = isWorkshared };
  var otherDoc = new Document { IsWorkshared = isWorkshared };
  doc.Worksets.Add(new Workset { Id = new WorksetId(10), Name = "Editable", IsEditable = true });
  doc.Worksets.Add(new Workset { Id = new WorksetId(20), Name = "Locked", IsEditable = false });

  var view = new Element { Id = new ElementId(50), WorksetId = new WorksetId(20) };
  var host200 = new Element { Id = new ElementId(200), WorksetId = new WorksetId(20) };
  var insert201 = new Element { Id = new ElementId(201), WorksetId = new WorksetId(20) };
  var joined202 = new Element { Id = new ElementId(202), WorksetId = new WorksetId(20) };
  var deleted203 = new Element { Id = new ElementId(203), WorksetId = new WorksetId(20) };
  var target100 = new FamilyInstance { Id = new ElementId(100), Host = host200, WorksetId = new WorksetId(20) };
  var target101 = new HostObject { Id = new ElementId(101), Inserts = new List<ElementId> { new ElementId(201) }, WorksetId = new WorksetId(20) };
  var throwingTarget102 = new HostObject { Id = new ElementId(102), ThrowOnFindInserts = true, WorksetId = new WorksetId(20) };
  var editable300 = new Element { Id = new ElementId(300), WorksetId = new WorksetId(10) };
  var indirect301 = new Element { Id = new ElementId(301), WorksetId = new WorksetId(20) };
  var added400 = new Element { Id = new ElementId(400), WorksetId = new WorksetId(20) };
  var other500 = new Element { Id = new ElementId(500), WorksetId = new WorksetId(20) };
  var rolled501 = new Element { Id = new ElementId(501), WorksetId = new WorksetId(20) };

  foreach (var el in new Element[] { view, host200, insert201, joined202, deleted203, target100, target101, throwingTarget102, editable300, indirect301, added400, other500, rolled501 })
   doc.Elements[el.Id.IntegerValue] = el;
  doc.Joins[101] = new List<ElementId> { new ElementId(202) };
  doc.ThrowOnJoinIds.Add(102);
  doc.Owned.Add(50);
  doc.Owned.Add(100);
  doc.Owned.Add(101);
  doc.Owned.Add(102);

  var ownership = new PreviewOwnership(doc, new long[] { 100, 101, 102 }, view.Id);
  var ownsView = ownership.Owns(view.Id);
  var ownsTarget = ownership.Owns(target100.Id);
  var notOwned = ownership.NotOwned(new long[] { 100, 101, 102 });

  var app = new Application();
  var sub = ownership.TrackDocumentChanges(app);
  using (sub) {
   // Simulate preview borrowing 200 (host), 201 (insert), 202 (joined), 300 (editable workset), 301 (indirect), 400 (added), 500 (other doc), 501 (rollback op)
   doc.Owned.Add(200);
   doc.Owned.Add(201);
   doc.Owned.Add(202);
   doc.Owned.Add(300);
   doc.Owned.Add(301);
   doc.Owned.Add(400);
   doc.Owned.Add(500);
   doc.Owned.Add(501);
   // Simulate 203 deleted during preview and STILL missing after rollback (partial leak).
   doc.Elements.Remove(203);

   app.Fire(new DocumentChangedEventArgs {
    Doc = doc,
    Operation = UndoOperation.TransactionCommitted,
    Added = new List<ElementId> { new ElementId(400) },
    Modified = new List<ElementId> { new ElementId(100), new ElementId(200), new ElementId(201), new ElementId(202), new ElementId(300), new ElementId(301), new ElementId(400) },
    Deleted = new List<ElementId> { new ElementId(203) }
   });
   // Different document -> must be ignored.
   app.Fire(new DocumentChangedEventArgs {
    Doc = otherDoc,
    Operation = UndoOperation.TransactionCommitted,
    Modified = new List<ElementId> { new ElementId(500) }
   });
   // Non-committed operation -> must be ignored.
   app.Fire(new DocumentChangedEventArgs {
    Doc = doc,
    Operation = UndoOperation.TransactionGroupRolledBack,
    Modified = new List<ElementId> { new ElementId(501) }
   });
  }

  var report = ownership.Evaluate();
  return JsonConvert.SerializeObject(new {
   owns_view = ownsView,
   owns_target = ownsTarget,
   not_owned = notOwned,
   report_is_null = report == null,
   subscription_is_null = sub == null,
   confirmed_borrowed = report?.ConfirmedBorrowed,
   indirect_owned_touched = report?.IndirectOwnedTouched,
   remaining_subscribers = app.SubscriberCount,
   workset_collector_disposed = doc.WorksetCollectorDisposed,
   queried_missing_deleted_element = doc.QueriedMissingDeletedElement
  });
 }
}
""";
}
