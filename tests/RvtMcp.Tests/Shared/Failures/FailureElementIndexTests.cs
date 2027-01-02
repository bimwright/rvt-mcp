using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests;

public class FailureElementIndexTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rvt-elem-index-" + Guid.NewGuid().ToString("N"));
    private static readonly Lazy<Type> ProbeType = new(() => CompileProbe());
    private string Db => Path.Combine(_folder, "ledger.db");

    [Fact]
    public void Zero_copy_delta_tracks_preexisting_new_deleted_and_undone_elements_exactly()
    {
        var index = new FailureElementIndex();
        Assert.True(index.EnsureIndexed(100, () => 3, () => new long[] { 10, 20, 30 }));
        var before = index.CreateBeforeView(100);
        Assert.True(before.IsComplete);

        // Sub-tx 1: creates 40, deletes pre-existing 20.
        Assert.True(index.ApplyDocumentChanges(new long[] { 40 }, new long[] { 20 }, before));
        Assert.True(before.ExistedBeforeOperation(10));
        Assert.True(before.ExistedBeforeOperation(20)); // existed before op even though deleted in sub-tx 1
        Assert.True(before.ExistedBeforeOperation(30));
        Assert.False(before.ExistedBeforeOperation(40)); // created during op
        Assert.False(before.ExistedBeforeOperation(50)); // not yet created / uncommitted creation

        // Sub-tx 2 (undo/redo): restores 20, removes 40.
        Assert.True(index.ApplyDocumentChanges(new long[] { 20 }, new long[] { 40 }, before));
        Assert.True(before.ExistedBeforeOperation(20));
        Assert.False(before.ExistedBeforeOperation(40));
        Assert.Equal(3, index.Count);
    }

    [Fact]
    public void Index_recovers_in_same_session_when_limit_is_raised_or_model_shrinks()
    {
        var index = new FailureElementIndex();
        var ids = Enumerable.Range(1, 15).Select(i => (long)i).ToList();

        Assert.False(index.EnsureIndexed(10, () => ids.Count, () => ids));
        var status = index.CaptureStatus(10);
        Assert.False(status.Complete);
        Assert.Equal(15, status.ElementCount);
        Assert.Equal(10, status.Limit);
        Assert.True(status.LimitExceeded);
        Assert.True(status.NeedsFreshBaseline);

        // Raise limit -> auto-recovers without reopening document.
        Assert.True(index.EnsureIndexed(20, () => ids.Count, () => ids));
        Assert.True(index.IsComplete);
        Assert.Equal(15, index.Count);

        // Lower limit below current count -> clears and reports limit exceeded.
        Assert.False(index.EnsureIndexed(10, () => ids.Count, () => ids));
        Assert.False(index.IsComplete);
        Assert.True(index.CaptureStatus(10).LimitExceeded);

        // Shrink model below limit -> auto-recovers in same session.
        ids = Enumerable.Range(1, 8).Select(i => (long)i).ToList();
        Assert.True(index.EnsureIndexed(10, () => ids.Count, () => ids));
        Assert.True(index.IsComplete);
        Assert.Equal(8, index.Count);
    }

    [Fact]
    public void Mid_operation_overflow_invalidates_before_view_and_reports_diagnostics()
    {
        var index = new FailureElementIndex();
        Assert.True(index.EnsureIndexed(5, () => 4, () => new long[] { 1, 2, 3, 4 }));
        var before = index.CreateBeforeView(5);

        Assert.False(index.ApplyDocumentChanges(new long[] { 5, 6 }, Array.Empty<long>(), before));
        Assert.False(index.IsComplete);
        Assert.False(before.IsComplete);
        var status = before.Status;
        Assert.False(status.Complete);
        Assert.Equal(6, status.ElementCount);
        Assert.Equal(5, status.Limit);
        Assert.True(status.LimitExceeded);
        Assert.True(status.NeedsFreshBaseline);
    }

    [Fact]
    public void RO_FIX_02_RollbackGroupDelta_reverts_group_mutations_and_preserves_pre_group_edits()
    {
        var index = new FailureElementIndex();
        Assert.True(index.EnsureIndexed(100, () => 2, () => new long[] { 10, 20 }));
        var before = index.CreateBeforeView(100);

        // Pre-group Tx0: adds 30, deletes pre-existing 20.
        Assert.True(index.ApplyDocumentChanges(new long[] { 30 }, new long[] { 20 }, before));
        Assert.Equal(2, index.Count);

        // Group Tx1: deletes 30 (pre-group add) and 10 (pre-op), adds 20 (pre-op deleted) and 40 (new).
        var delta = new ElementIndexGroupDelta();
        Assert.True(index.ApplyDocumentChanges(new long[] { 20, 40 }, new long[] { 30, 10 }, before, delta));
        Assert.Equal(new long[] { 20, 40 }, delta.Added.OrderBy(x => x).ToArray());
        Assert.Equal(new long[] { 10, 30 }, delta.Deleted.OrderBy(x => x).ToArray());

        // Group rolls back -> exact algebraic inverse restores {10, 30} and keeps before-view exact!
        Assert.True(index.RollbackGroupDelta(delta, before));
        Assert.True(index.IsComplete);
        Assert.Equal(2, index.Count);
        Assert.Equal(2, index.LastMeasuredCount);
        Assert.True(before.IsComplete);
        Assert.True(before.ExistedBeforeOperation(10));
        Assert.True(before.ExistedBeforeOperation(20));
        Assert.False(before.ExistedBeforeOperation(30));
        Assert.False(before.ExistedBeforeOperation(40));

        // Subsequent Tx2 after rollback still tracks live and before-view accurately.
        Assert.True(index.ApplyDocumentChanges(new long[] { 50 }, new long[] { 10 }, before));
        Assert.Equal(2, index.Count);
        Assert.True(before.ExistedBeforeOperation(10));
        Assert.False(before.ExistedBeforeOperation(30));
        Assert.False(before.ExistedBeforeOperation(50));
    }

    [Fact]
    public void RO_FIX_02_ElementIndexGroupDelta_MergeChild_handles_nested_groups_and_invalidation()
    {
        var index = new FailureElementIndex();
        Assert.True(index.EnsureIndexed(100, () => 2, () => new long[] { 1, 2 }));
        var before = index.CreateBeforeView(100);

        var outer = new ElementIndexGroupDelta();
        Assert.True(index.ApplyDocumentChanges(new long[] { 10 }, new long[] { 1 }, before, outer));

        var inner = new ElementIndexGroupDelta();
        Assert.True(index.ApplyDocumentChanges(new long[] { 1, 20 }, new long[] { 10, 2 }, before, inner));
        outer.MergeChild(inner);

        Assert.Equal(new long[] { 20 }, outer.Added.ToArray());
        Assert.Equal(new long[] { 2 }, outer.Deleted.ToArray());

        Assert.True(index.RollbackGroupDelta(outer, before));
        Assert.Equal(2, index.Count);
        Assert.True(before.ExistedBeforeOperation(1));
        Assert.True(before.ExistedBeforeOperation(2));
        Assert.False(before.ExistedBeforeOperation(10));
        Assert.False(before.ExistedBeforeOperation(20));

        // Invalidated child propagates invalidation to parent -> RollbackGroupDelta fails closed.
        var badChild = new ElementIndexGroupDelta();
        badChild.MarkInvalidated();
        outer.MergeChild(badChild);
        Assert.True(outer.Invalidated);
        Assert.False(index.RollbackGroupDelta(outer, before));
        Assert.False(index.IsComplete);
        Assert.Null(index.LastMeasuredCount);
        Assert.False(before.IsComplete);
    }

    [Fact]
    public void RO_FIX_02_Overflow_inside_group_invalidates_delta_and_rollback_fails_closed()
    {
        var index = new FailureElementIndex();
        Assert.True(index.EnsureIndexed(3, () => 2, () => new long[] { 1, 2 }));
        var before = index.CreateBeforeView(3);
        var delta = new ElementIndexGroupDelta();

        Assert.False(index.ApplyDocumentChanges(new long[] { 3, 4 }, Array.Empty<long>(), before, delta));
        Assert.True(delta.Invalidated);
        Assert.False(index.IsComplete);
        Assert.False(before.IsComplete);

        Assert.False(index.RollbackGroupDelta(delta, before));
        Assert.False(index.IsComplete);
        Assert.False(before.IsComplete);
        Assert.True(before.Status.LimitExceeded);
        Assert.Equal(4, before.Status.ElementCount);
    }

    [Fact]
    public void Actual_failure_control_reports_limit_diagnostics_and_recovers_without_reopen()
    {
        var store = new FailureLedgerStore(Db);
        var model = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "large-prod", ModelKey = "large-prod", Title = "Large Prod" });
        var result = (object[])ProbeType.Value.GetMethod("RunLimitAndRecovery")!.Invoke(null, new object[] { store, model })!;

        // 1. Over configured limit (15 > 10) rolls back with FAILURE_CAPTURE_INCOMPLETE and full receipt diagnostics.
        Assert.Equal("ProceedWithRollBack", result[0]);
        Assert.Equal("FAILURE_CAPTURE_INCOMPLETE", result[1]);
        var receipt1 = JObject.Parse((string)result[2]);
        var elemIdx = (JObject)receipt1["_failure"]!["elementIndex"]!;
        Assert.False(elemIdx.Value<bool>("complete"));
        Assert.Equal(15, elemIdx.Value<int>("elementCount"));
        Assert.Equal(10, elemIdx.Value<int>("limit"));
        Assert.True(elemIdx.Value<bool>("limitExceeded"));
        Assert.True(elemIdx.Value<bool>("needsFreshBaseline"));
        Assert.Equal(15, receipt1["_operation"]!["elementIndex"]!.Value<int>("elementCount"));
        Assert.Contains("15", receipt1["_failure"]!.Value<string>("nextStep"));
        Assert.Contains("10", receipt1["_failure"]!.Value<string>("nextStep"));
        Assert.Contains("failureElementIndexLimit", receipt1["_failure"]!.Value<string>("nextStep"));

        // SafetyResponseMetadata preserves elementIndex even in compact mode.
        var compacted = SafetyResponseMetadata.Bound((JObject)receipt1["_failure"]!, 4096, compact: true);
        Assert.NotNull(compacted["elementIndex"]);
        Assert.Equal(15, compacted["elementIndex"]!.Value<int>("elementCount"));

        // 2. Raising limit in the same open session recovers immediately without reopening, and does not duplicate baseline warnings.
        Assert.Equal("Continue", result[3]);
        Assert.Equal("accepted_by_policy", result[4]);
        Assert.Equal(2, result[5]); // both overlap warnings deleted/accepted
        var receipt2 = JObject.Parse((string)result[6]);
        Assert.Null(receipt2["_failure"]!["elementIndex"]);
        Assert.Equal(1, result[7]); // baseline warning recorded only once

        // 3. Shrinking model below limit in the same open session recovers without reopening (issue #25 step 4).
        Assert.Equal("Continue", result[8]);
        Assert.Equal("accepted_by_policy", result[9]);
    }

    [Fact]
    public void Actual_document_changed_enforces_same_limit_and_secondary_indexed_document_succeeds()
    {
        var store = new FailureLedgerStore(Db);
        var hostModel = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "host", ModelKey = "host", Title = "Host" });
        var secondaryModel = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "sec", ModelKey = "sec", Title = "Secondary" });
        var result = (object[])ProbeType.Value.GetMethod("RunDeltaAndSecondary")!.Invoke(null, new object[] { store, hostModel, secondaryModel })!;

        // Multi-transaction delta: existing id 1 stays in ExistingElementIds, newly added id 100 does not.
        Assert.Equal("Continue", result[0]);
        Assert.Equal(new long[] { 1 }, (long[])result[1]);

        // Growing past custom limit 12 via OnDocumentChanged overflows cleanly with diagnostics.
        Assert.Equal("ProceedWithRollBack", result[2]);
        Assert.Equal("FAILURE_CAPTURE_INCOMPLETE", result[3]);
        var overflowReceipt = JObject.Parse((string)result[4]);
        Assert.Equal(13, overflowReceipt["_failure"]!["elementIndex"]!.Value<int>("elementCount"));
        Assert.Equal(12, overflowReceipt["_failure"]!["elementIndex"]!.Value<int>("limit"));
        Assert.True(overflowReceipt["_failure"]!["elementIndex"]!.Value<bool>("limitExceeded"));

        // Already-indexed secondary document succeeds without false FAILURE_CAPTURE_INCOMPLETE.
        Assert.Equal("Continue", result[5]);
        Assert.Equal("accepted_by_policy", result[6]);
    }

    [Theory]
    [InlineData("Store dependencies", false, true)]
    [InlineData("Store dependencies", true, false)]
    [InlineData("Other metadata", false, false)]
    public void SyncApproval_document_changed_preserves_revision_and_only_allows_bookkeeping(
        string transaction, bool edit, bool expected)
    {
        var result = (object[])ProbeType.Value.GetMethod("RunSyncChange")!
            .Invoke(null, new object[] { transaction, edit })!;
        Assert.Equal("probe:2", result[0]);
        Assert.Equal(expected, result[1]);
    }

    [Fact]
    public void EnsurePrepared_lazily_prepares_background_and_post_saveas_docs_without_baseline_budget_starvation()
    {
        var store = new FailureLedgerStore(Db);
        var bgModelBefore = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "bg_before", ModelKey = "bg_before", Title = "Background" });
        var bgModelAfter = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "bg_after", ModelKey = "bg_after", Title = "Background SavedAs" });
        var homeSecModel = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "home_sec", ModelKey = "home_sec", Title = "PreIndexed Secondary" });
        var unpreppedModel = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "unprepped", ModelKey = "unprepped", Title = "Unprepared" });

        var result = (object[])ProbeType.Value.GetMethod("RunBackgroundPreparationAndBudgets")!
            .Invoke(null, new object[] { store, bgModelBefore, bgModelAfter, homeSecModel, unpreppedModel })!;

        // 1. Background doc with 5,000 baseline warnings is prepared lazily; baseline does NOT exhaust Scope's
        //    _capturedMessages/_capturedReferences/_capturedBytes, so a subsequent real warning still succeeds cleanly!
        Assert.Equal("Continue", result[0]);
        Assert.Equal("accepted_by_policy", result[1]);
        // Repeated EnsurePrepared is O(1) idempotent (collector called once for count+ids, never repeated).
        Assert.Equal(1, result[2]);
        // Pre-existing warning on bgDoc was snapshotted and recognized as pre-existing (even under rollback).
        Assert.Equal("pre_existing_warnings", result[3]);
        // Mid-call SaveAs changed ModelScopeKey while LiveId stayed invariant -> Process & delta still complete!
        Assert.Equal("Continue", result[4]);
        Assert.Equal(new long[] { 1 }, (long[])result[5]);

        // 2. EnsurePrepared skips IsModifiable=true and IsLinked=true documents without indexing them.
        Assert.Equal(0, result[6]);
        Assert.Equal(0, result[7]);

        // 3. Pre-indexed doc attached from Revit Home (AttachExistingOpenIndexes(null)) reuses zero-copy index (0 collector calls)
        //    and still snapshots its warning baseline on EnsurePrepared!
        Assert.Equal(0, result[8]);
        Assert.Equal("pre_existing_warnings", result[9]);

        // 4. Unprepared secondary doc (e.g. reflection bypass) fails closed with distinct NotIndexedBeforeEdit diagnostic!
        Assert.Equal("ProceedWithRollBack", result[10]);
        Assert.Equal("FAILURE_CAPTURE_INCOMPLETE", result[11]);
        var unpreppedReceipt = JObject.Parse((string)result[12]);
        var elemIdx = (JObject)unpreppedReceipt["_failure"]!["elementIndex"]!;
        Assert.False(elemIdx.Value<bool>("complete"));
        Assert.False(elemIdx.Value<bool>("limitExceeded"));
        Assert.True(elemIdx.Value<bool>("notIndexedBeforeEdit"));
        var nextStep = unpreppedReceipt["_failure"]!.Value<string>("nextStep")!;
        Assert.Contains("PrepareForMutation", nextStep);
        Assert.DoesNotContain("failureElementIndexLimit", nextStep);
    }

    [Fact]
    public void RO_FIX_02_Actual_FailureControl_reverts_on_clean_rollback_and_invalidates_on_leak_or_out_of_batch()
    {
        var store = new FailureLedgerStore(Db);
        var model = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "rb-probe", ModelKey = "rb-probe", Title = "Rollback Probe" });
        var result = (object[])ProbeType.Value.GetMethod("RunGroupRollbackIndexLifecycle")!
            .Invoke(null, new object[] { store, model })!;

        // 1. Clean batch rollback reverts ElementIndex in O(m) without losing completeness, including sequential Group 2.
        Assert.True((bool)result[0]);   // index.IsComplete after Group 1 clean rollback
        Assert.Equal(5, (int)result[1]); // exact count restored
        Assert.True((bool)result[2]);   // BatchRolledBack == true
        Assert.Equal(new long[] { 2 }, (long[])result[3]); // next op sees 2 restored and 100 absent
        Assert.True((bool)result[4]);   // index.IsComplete after Group 2 clean rollback inside same BeginBatch

        // 2. Partial rollback leak after an earlier clean group clears stale BatchRolledBack=true AND invalidates index!
        Assert.False((bool)result[5]);  // BatchRolledBack explicitly false (not stale true!)
        Assert.Equal("unknown", result[6]); // NativeOutcome == "unknown"
        Assert.False((bool)result[7]);  // Operation.Complete == false
        Assert.False((bool)result[8]);  // index.IsComplete == false (invalidated)
        Assert.False((bool)result[9]);  // before.IsComplete == false (invalidated)

        // 3. Out-of-batch TransactionGroupRolledBack (both scoped like send_code_to_revit and unscoped) invalidates index.
        Assert.False((bool)result[10]); // scoped out-of-batch -> index invalidated
        Assert.False((bool)result[11]); // scoped out-of-batch -> before invalidated
        Assert.False((bool)result[12]); // unscoped (non-MCP) -> index invalidated

        // 4. Fail-closed safety net: group saw TransactionGroupRolledBack without NotifyBatchRolledBack -> ExitGroupElementFrame invalidates.
        Assert.False((bool)result[13]); // index invalidated on ExitGroupElementFrame
    }

    [Fact]
    public void RO_FIX_02_MultiDocument_GroupElementFrame_isolates_secondary_doc_and_invalidates_empty_group_on_unconfirmed()
    {
        var store = new FailureLedgerStore(Db);
        var modelA = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "doc-a", ModelKey = "doc-a", Title = "Doc A" });
        var modelB = store.ResolveModel(new FailureModelIdentity { PhysicalKey = "doc-b", ModelKey = "doc-b", Title = "Doc B" });
        var result = (object[])ProbeType.Value.GetMethod("RunMultiDocumentGroupIsolation")!
            .Invoke(null, new object[] { store, modelA, modelB })!;

        // 1. docB committed 999 while inside BeginBatch(docA); when docA rolls back cleanly, docA reverts 100
        //    while docB RETAINS 999 and remains IsComplete=true!
        Assert.True((bool)result[0]);   // docA.ElementIndex.IsComplete
        Assert.Equal(5, (int)result[1]); // docA count reverted to 5
        Assert.True((bool)result[2]);   // docB.ElementIndex.IsComplete
        Assert.Equal(4, (int)result[3]); // docB count retained 4 (10,11,12,999)
        Assert.Equal(new long[] { 999 }, (long[])result[4]); // docB next-op sees 999 as pre-existing!

        // 2. docB firing TransactionGroupRolledBack while inside BeginBatch(docA) immediately invalidates docB
        //    without corrupting docA; docA's own clean rollback still reverts docA's 101 cleanly!
        Assert.False((bool)result[5]);  // docB.ElementIndex invalidated immediately
        Assert.False((bool)result[6]);  // docB before-view invalidated immediately
        Assert.True((bool)result[7]);   // docA.ElementIndex stays complete after docB rollback
        Assert.True((bool)result[8]);   // docA.ElementIndex stays complete after docA clean rollback
        Assert.Equal(5, (int)result[9]); // docA count reverted to 5

        // 3. NotifyBatchRollbackUnconfirmed on an empty-Touched frame for docA STILL invalidates docA via frame.GroupDocument!
        Assert.False((bool)result[10]); // docA.ElementIndex invalidated even with empty frame.Touched
        Assert.False((bool)result[11]); // docA before-view invalidated
        Assert.True((bool)result[12]);  // RollbackUnconfirmed == true
        Assert.False((bool)result[13]); // BatchRolledBack == false
    }

    private static Type CompileProbe([CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", ".."));
        var controlNames = new[]
        {
            "EnsurePrepared", "IndexAndBaseline", "SnapshotWarnings", "AttachExistingOpenIndexes",
            "TryGetBeforeIndex", "RecordElementIndexStatus",
            "PushGroupElementFrame", "IsTopGroupDocument", "GetOrCreateGroupElementDelta", "MarkTopGroupRollbackEvent",
            "RollbackTopGroupElementIndexes", "InvalidateTopGroupElementIndexes", "InvalidateGroupElementFrame",
            "InvalidateDocumentElementIndex", "ExitGroupElementFrame", "NotifyBatchRolledBack", "NotifyBatchRollbackUnconfirmed",
            "Process", "CaptureIds", "Rollback", "NewIncident", "Record", "SaveOperation", "StorageFailure",
            "Stop", "Enrich", "Bounded", "ContentRevision"
        };
        var controlRoot = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "src/shared/Failures/FailureControl.cs"))).GetRoot();
        var groupFrameClass = controlRoot.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText == "GroupElementFrame")
            .ToFullString();
        var controlMethods = controlRoot.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => controlNames.Contains(m.Identifier.ValueText))
            .Select(m => m.ToFullString());
        var eventMethod = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "src/shared/Failures/FailureNativeEvents.cs")))
            .GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "OnDocumentChanged")
            .ToFullString();

        var text = "using System; using System.Collections.Generic; using System.Linq; using System.Text; using Newtonsoft.Json.Linq; using RvtMcp.Failures; using RvtMcp.Plugin; using FailureMessage = RvtMcp.Failures.FailureMessage; public class Probe {"
            + groupFrameClass + "\n" + string.Join("\n", controlMethods) + "\n" + eventMethod + Body + "}";
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(FailureLedgerStore).Assembly.Location)
            .Append(typeof(JObject).Assembly.Location)
            .Distinct()
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("ElemIndexProbe_" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(text), CSharpSyntaxTree.ParseText(File.ReadAllText(
                Path.Combine(root, "src/shared/Documents/SyncExecutionPermit.cs"))) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var emit = compilation.Emit(output);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("Probe")!;
    }

    private const string Body = """
public enum FailureProcessingResult { Continue, ProceedWithRollBack }
public enum FailureSeverity { None, Warning, Error, DocumentCorruption }
public enum UndoOperation { TransactionCommitted, TransactionRolledBack, TransactionUndone, TransactionRedone, TransactionGroupRolledBack }
public sealed class ElementId { public long Value; public ElementId(long v = 1) { Value = v; } }
static class RevitCompat { public static long GetId(ElementId id) => id.Value; public static ElementId ToElementId(long id) => new ElementId(id); }
public class XYZ { public double X, Y, Z; }
public class LocationPoint { public XYZ Point; }
public class Named { public string Name; }
public class Element { public object Location; public Named Category; public ElementId LevelId; public ElementId GetTypeId() => null; public string Name; }
public class FailureDefinitionId { public Guid Guid; public FailureDefinitionId(Guid g) { Guid = g; } }
public class NativeFailure {
    public FailureSeverity Severity = FailureSeverity.Warning;
    public Guid DefinitionGuid = Guid.Parse("8695a52f-2a88-4ca2-bedc-3676d5857af6");
    public string Description = "Highlighted floors overlap.";
    public List<ElementId> FailingIds = new List<ElementId> { new ElementId(1) };
    public FailureSeverity GetSeverity() => Severity;
    public FailureDefinitionId GetFailureDefinitionId() => new FailureDefinitionId(DefinitionGuid);
    public string GetDescriptionText() => Description;
    public List<ElementId> GetFailingElementIds() => FailingIds;
    public List<ElementId> GetAdditionalElementIds() => new List<ElementId>();
    public List<ElementId> GetFailingElements() => FailingIds;
    public List<ElementId> GetAdditionalElements() => new List<ElementId>();
}
public class Document {
    public bool IsValidObject = true;
    public bool IsLinked;
    public bool IsModifiable;
    public int CollectorCountCalls;
    public List<long> ElementIds = new List<long>();
    public List<NativeFailure> BaselineWarnings = new List<NativeFailure>();
    public IList<NativeFailure> GetWarnings() => BaselineWarnings;
    public Element GetElement(ElementId id) => null;
}
public class ElementIsElementTypeFilter { public ElementIsElementTypeFilter(bool isType) {} }
public class LogicalOrFilter { public LogicalOrFilter(object a, object b) {} }
public class FilteredElementCollector : IDisposable {
    private readonly Document _doc;
    public FilteredElementCollector(Document doc) { _doc = doc; }
    public FilteredElementCollector WherePasses(object f) => this;
    public int GetElementCount() { _doc.CollectorCountCalls++; return _doc.ElementIds.Count; }
    public ICollection<ElementId> ToElementIds() => _doc.ElementIds.Select(id => new ElementId(id)).ToList();
    public void Dispose() {}
}
public class FailureHandlingOptions { public FailureHandlingOptions SetClearAfterRollback(bool clear) => this; }
public class FailuresAccessor {
    public Document Doc;
    public List<NativeFailure> Messages = new List<NativeFailure>();
    public int Deleted;
    public IList<NativeFailure> GetFailureMessages() => Messages;
    public Document GetDocument() => Doc;
    public string GetTransactionName() => "Set Element Parameter Values";
    public FailureSeverity GetSeverity() => Messages.Count == 0 ? FailureSeverity.None : Messages.Max(m => m.Severity);
    public void DeleteWarning(NativeFailure f) { Deleted++; }
    public FailureHandlingOptions GetFailureHandlingOptions() => new FailureHandlingOptions();
    public void SetFailureHandlingOptions(FailureHandlingOptions o) {}
}
public class DocumentChangedEventArgs {
    public Document Doc;
    public UndoOperation Operation = UndoOperation.TransactionCommitted;
    public List<ElementId> Added = new List<ElementId>();
    public List<ElementId> Deleted = new List<ElementId>();
    public List<ElementId> Modified = new List<ElementId>();
    public Document GetDocument() => Doc;
    public ICollection<ElementId> GetAddedElementIds() => Added;
    public ICollection<ElementId> GetDeletedElementIds() => Deleted;
    public ICollection<ElementId> GetModifiedElementIds() => Modified;
    public string TransactionName = "Tx";
    public IList<string> GetTransactionNames() => new List<string> { TransactionName };
}
public class DocumentState {
    public Document Document;
    public FailureModel Model;
    public long Revision = 1;
    public long ContentRevision;
    public string LiveId = "probe";
    public bool BaselineWarningsMeasured;
    public readonly FailureElementIndex ElementIndex = new FailureElementIndex();
}
class RequestInfo { public string CommandName = "set_element_parameter_values"; }
static class App { public static void DebugLog(string message) {} }
class DialogBuffer { public JObject Take(string key) => null; }
class CommittedLogStub { public int Count => 0; public void Committed(IList<string> n) {} public bool TryRevert(IList<string> n) => false; }

static Dictionary<Document, DocumentState> Documents = new Dictionary<Document, DocumentState>();
static Probe Active;
RvtMcp.Plugin.Documents.SyncExecutionPermit SyncPermit;
static object _lastOpened;
static FailureLedgerStore Store;
static readonly HashSet<string> UncertainModels = new HashSet<string>();
const int Year = 2025;
const string HostInstanceId = "fixture-host";

int ElementIndexLimit = FailureElementIndex.DefaultLimit;
FailureOperation Operation = new FailureOperation { Tool = "set_element_parameter_values", RequestHash = "req", DocumentRevision = "1", WarningPolicy = WarningPolicyModes.AcceptAndLog };
readonly List<FailureIncident> Incidents = new List<FailureIncident>();
readonly Dictionary<string, BeforeEditElementIndex> _beforeIndexes = new Dictionary<string, BeforeEditElementIndex>(StringComparer.Ordinal);
readonly Dictionary<string, FailureElementIndexStatus> _elementIndexStatuses = new Dictionary<string, FailureElementIndexStatus>(StringComparer.Ordinal);
readonly HashSet<string> _snapshotKeys = new HashSet<string>();
readonly Dictionary<string, WarningBaseline> _warningBaselines = new Dictionary<string, WarningBaseline>(StringComparer.Ordinal);
readonly HashSet<string> _preparedDocuments = new HashSet<string>(StringComparer.Ordinal);
readonly RequestInfo Request = new RequestInfo();
readonly DialogBuffer UserDialogs = new DialogBuffer();
readonly Stack<bool> GroupStates = new Stack<bool>();
readonly Stack<GroupElementFrame> GroupElementFrames = new Stack<GroupElementFrame>();
readonly List<long> DeletedDespiteRollback = new List<long>();
readonly List<string> CheckedOutDespiteRollback = new List<string>();
bool SimulateDeletionLeak;
bool SimulateWorksetLeak;
bool CheckRolledBackDeletions() { if (SimulateDeletionLeak && !DeletedDespiteRollback.Contains(999)) DeletedDespiteRollback.Add(999); return SimulateDeletionLeak; }
bool CheckRolledBackWorksets() { if (SimulateWorksetLeak && !CheckedOutDespiteRollback.Contains("View \"Plan\"")) CheckedOutDespiteRollback.Add("View \"Plan\""); return SimulateWorksetLeak; }
readonly CommittedLogStub CommittedLog = new CommittedLogStub();
void RecordGroupDeletions(object document, IEnumerable<long> added, IEnumerable<long> deleted) {}
int _capturedMessages, _capturedReferences, _capturedBytes, _cycle, OmittedWindows;
readonly List<JObject> WindowsWithoutModel = new List<JObject>();
bool Stopped, StorageFailed, Persisted, IsRead, AnyCommitted, BatchRolledBack, RollbackUnconfirmed;
string OpenPath, ErrorCode, FailureModelKey, _userDialogKey, NativeOutcome;
internal JObject NativeApprovalPrompt;

static DocumentState State(Document doc) => Documents.TryGetValue(doc, out var s) ? s : null;
static string Revision(DocumentState s) => s.Revision.ToString();
static bool Scoped() => Active != null;
static void Invalidate(DocumentState s) { s.Revision++; s.ContentRevision++; }
void Attach(DocumentState s) { if (s != null && !Operation.ModelScopeKeys.Contains(s.Model.ModelScopeKey)) Operation.ModelScopeKeys.Add(s.Model.ModelScopeKey); }
void DescribeDialog(JObject group) {}

static FailuresAccessor OverlapAccessor(Document doc, params long[] failingIds) => new FailuresAccessor {
    Doc = doc,
    Messages = new List<NativeFailure> {
        new NativeFailure { DefinitionGuid = Guid.Parse("8695a52f-2a88-4ca2-bedc-3676d5857af6"), Description = "Floors overlap.", FailingIds = failingIds.Select(id => new ElementId(id)).ToList() },
        new NativeFailure { DefinitionGuid = Guid.Parse("2e5915d8-c4a4-472d-8e2d-f161cfc8ce68"), Description = "Toposolid and floor overlap.", FailingIds = failingIds.Select(id => new ElementId(id)).ToList() }
    }
};

public static object[] RunLimitAndRecovery(FailureLedgerStore store, FailureModel model) {
    Documents.Clear(); Store = store;
    var doc = new Document {
        ElementIds = Enumerable.Range(1, 15).Select(i => (long)i).ToList(),
        BaselineWarnings = new List<NativeFailure> { new NativeFailure { Description = "Pre-existing warning." } }
    };
    var state = new DocumentState { Document = doc, Model = model };
    Documents[doc] = state;

    // Step 1: Exceed limit (15 > 10)
    var s1 = new Probe { ElementIndexLimit = 10 };
    s1.Operation.ActiveModelBefore = model.ModelScopeKey; s1.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = s1;
    s1.IndexAndBaseline(state);
    var acc1 = OverlapAccessor(doc, 1, 2);
    var res1 = s1.Process(acc1, "global");
    s1.Operation.Execution = "completed"; s1.Operation.Outcome = "rolled_back"; s1.Operation.MutationApplied = false;
    var env1 = new JObject { ["success"] = false }; s1.Enrich(env1);

    // Step 2: Raise limit to 20 in same open session (no reopen!)
    var s2 = new Probe { ElementIndexLimit = 20 };
    s2.Operation.ActiveModelBefore = model.ModelScopeKey; s2.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = s2;
    s2.IndexAndBaseline(state);
    var acc2 = OverlapAccessor(doc, 1, 2);
    var res2 = s2.Process(acc2, "global");
    s2.Operation.Execution = "completed"; s2.Operation.Outcome = "committed"; s2.Operation.MutationApplied = true;
    var env2 = new JObject { ["success"] = true }; s2.Enrich(env2);
    int baselineCount = store.Query(new FailureRecordQuery { ModelScopeKey = model.ModelScopeKey }).Records.Count(r => r.Source == "baseline");

    // Step 3: Lower limit back to 10 (overflows), then shrink doc to 8 elements in same session -> auto-recovers!
    var s3a = new Probe { ElementIndexLimit = 10 };
    s3a.Operation.ActiveModelBefore = model.ModelScopeKey; Active = s3a;
    s3a.IndexAndBaseline(state); // clears index because 15 > 10
    doc.ElementIds = Enumerable.Range(1, 8).Select(i => (long)i).ToList();
    var s3b = new Probe { ElementIndexLimit = 10 };
    s3b.Operation.ActiveModelBefore = model.ModelScopeKey; s3b.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = s3b;
    s3b.IndexAndBaseline(state);
    var acc3 = OverlapAccessor(doc, 1, 2);
    var res3 = s3b.Process(acc3, "global");
    Active = null;

    return new object[] {
        res1.ToString(), s1.ErrorCode, env1.ToString(),
        res2.ToString(), s2.Incidents.Last().State, acc2.Deleted, env2.ToString(), baselineCount,
        res3.ToString(), s3b.Incidents.Last().State
    };
}

public static object[] RunSyncChange(string transaction, bool edit) {
    var doc = new Document();
    var state = new DocumentState { Document = doc, Model = new FailureModel { ModelScopeKey = "model" }, ContentRevision = 1 };
    Documents[doc] = state;
    var permit = new RvtMcp.Plugin.Documents.SyncExecutionPermit {
        ModelScopeKey = "model", RequestHash = "request", ContentRevision = ContentRevision(state),
        NativeContextHash = "context:probe:1"
    };
    Active = new Probe { SyncPermit = permit };
    Active.Operation.Tool = "save_sync";
    try {
        permit.BeginSync();
        var change = new DocumentChangedEventArgs { Doc = doc, TransactionName = transaction };
        if (edit) change.Modified.Add(new ElementId(1));
        OnDocumentChanged(null, change);
        var current = ContentRevision(state);
        return new object[] { current, permit.TryAuthorize("model", "request", current, "context:" + current, rev => "context:" + rev) };
    }
    finally { Active = null; Documents.Remove(doc); }
}

public static object[] RunDeltaAndSecondary(FailureLedgerStore store, FailureModel hostModel, FailureModel secModel) {
    Documents.Clear(); Store = store;
    var hostDoc = new Document { ElementIds = Enumerable.Range(1, 9).Select(i => (long)i).ToList() };
    var hostState = new DocumentState { Document = hostDoc, Model = hostModel, LiveId = "host" };
    var secDoc = new Document { ElementIds = Enumerable.Range(1, 5).Select(i => (long)i).ToList() };
    var secState = new DocumentState { Document = secDoc, Model = secModel, LiveId = "sec" };
    Documents[hostDoc] = hostState;
    Documents[secDoc] = secState;

    // Pre-index secondary document as if it was active earlier.
    secState.ElementIndex.EnsureIndexed(12, () => secDoc.ElementIds.Count, () => secDoc.ElementIds);

    // Start op with limit 12 on hostDoc; secondary doc is attached zero-copy!
    var s1 = new Probe { ElementIndexLimit = 12 };
    s1.Operation.ActiveModelBefore = hostModel.ModelScopeKey; s1.Operation.ModelScopeKeys.Add(hostModel.ModelScopeKey);
    Active = s1;
    s1.IndexAndBaseline(hostState);
    s1.AttachExistingOpenIndexes(hostState.LiveId);

    // Sub-tx 1 adds IDs 100 and 101 (total 11 <= 12)
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = hostDoc, Added = new List<ElementId> { new ElementId(100), new ElementId(101) } });
    // Sub-tx 2 raises warning referencing existing 1 and newly-created 100
    var accDelta = OverlapAccessor(hostDoc, 1, 100);
    var resDelta = s1.Process(accDelta, "global");
    var existingIds = s1.Incidents.Last().Messages[0].ExistingElementIds.ToArray();

    // Secondary doc warning succeeds cleanly!
    var accSec = OverlapAccessor(secDoc, 1, 2);
    var resSec = s1.Process(accSec, "global");
    var secIncidentState = s1.Incidents.Last().State;

    // Sub-tx 3 pushes hostDoc over configured limit 12 (11 + 2 = 13 > 12) -> overflows cleanly!
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = hostDoc, Added = new List<ElementId> { new ElementId(102), new ElementId(103) } });
    var resOver = s1.Process(OverlapAccessor(hostDoc, 1), "global");
    s1.Operation.Execution = "completed"; s1.Operation.Outcome = "rolled_back"; s1.Operation.MutationApplied = false;
    var envOver = new JObject { ["success"] = false }; s1.Enrich(envOver);
    Active = null;

    return new object[] {
        resDelta.ToString(), existingIds,
        resOver.ToString(), s1.ErrorCode, envOver.ToString(),
        resSec.ToString(), secIncidentState
    };
}

public static object[] RunBackgroundPreparationAndBudgets(
    FailureLedgerStore store, FailureModel bgBefore, FailureModel bgAfter,
    FailureModel homeSecModel, FailureModel unpreppedModel)
{
    Documents.Clear(); Store = store;
    var preExistingGuid = Guid.Parse("cf531a66-c854-4e14-bb9b-fd5b6a48e5c9");
    var bgDoc = new Document
    {
        ElementIds = Enumerable.Range(1, 10).Select(i => (long)i).ToList(),
        // 5,000 existing baseline warnings: previously exhausted Scope._capturedMessages before the first transaction!
        BaselineWarnings = Enumerable.Range(0, 5000).Select(i => new NativeFailure
        {
            DefinitionGuid = i == 0 ? preExistingGuid : Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
            Description = "Existing baseline warning " + i,
            FailingIds = new List<ElementId> { new ElementId(i == 0 ? 5 : 2) }
        }).ToList()
    };
    var bgState = new DocumentState { Document = bgDoc, Model = bgBefore, LiveId = "bg_live" };
    Documents[bgDoc] = bgState;

    var modDoc = new Document { IsModifiable = true, ElementIds = new List<long> { 1, 2 } };
    Documents[modDoc] = new DocumentState { Document = modDoc, Model = bgBefore, LiveId = "mod_live" };
    var linkedDoc = new Document { IsLinked = true, ElementIds = new List<long> { 1, 2 } };
    Documents[linkedDoc] = new DocumentState { Document = linkedDoc, Model = bgBefore, LiveId = "link_live" };

    var homeSecDoc = new Document
    {
        ElementIds = new List<long> { 1, 2, 3 },
        BaselineWarnings = new List<NativeFailure>
        {
            new NativeFailure { DefinitionGuid = preExistingGuid, Description = "Home sec pre-existing", FailingIds = new List<ElementId> { new ElementId(3) } }
        }
    };
    var homeSecState = new DocumentState { Document = homeSecDoc, Model = homeSecModel, LiveId = "home_sec_live" };
    homeSecState.ElementIndex.EnsureIndexed(100, () => homeSecDoc.ElementIds.Count, () => homeSecDoc.ElementIds);
    homeSecDoc.CollectorCountCalls = 0; // reset after pre-index
    Documents[homeSecDoc] = homeSecState;

    var unpreppedDoc = new Document { ElementIds = new List<long> { 1, 2 } };
    Documents[unpreppedDoc] = new DocumentState { Document = unpreppedDoc, Model = unpreppedModel, LiveId = "unprepped_live" };

    // Simulate Revit Home scope (no active doc, AttachExistingOpenIndexes(null)).
    var scope = new Probe { ElementIndexLimit = 100 };
    Active = scope;
    scope.AttachExistingOpenIndexes(null);

    // 1. Lazily prepare background doc twice -> collector runs once, baseline doesn't starve real capture.
    scope.EnsurePrepared(bgDoc);
    scope.EnsurePrepared(bgDoc);
    int bgCollectorCalls = bgDoc.CollectorCountCalls;

    // Real new warning on bgDoc captures completely despite 5,000 baseline warnings!
    var resNew = scope.Process(OverlapAccessor(bgDoc, 1, 2), "global");
    var stateNew = scope.Incidents.Last().State;

    // Pre-existing warning on bgDoc is recognized as pre_existing_warnings even under rollback!
    scope.Operation.WarningPolicy = WarningPolicyModes.Rollback;
    var preAcc = new FailuresAccessor
    {
        Doc = bgDoc,
        Messages = new List<NativeFailure>
        {
            new NativeFailure { DefinitionGuid = preExistingGuid, Description = "Existing", FailingIds = new List<ElementId> { new ElementId(5) } }
        }
    };
    scope.Process(preAcc, "global");
    var bgPreAction = scope.Incidents.Last().Action;

    // Mid-call SaveAs changes bgState.Model.ModelScopeKey while LiveId stays "bg_live".
    scope.Operation.WarningPolicy = WarningPolicyModes.AcceptAndLog;
    bgState.Model = bgAfter;
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = bgDoc, Added = new List<ElementId> { new ElementId(500) } });
    var resPostSaveAs = scope.Process(OverlapAccessor(bgDoc, 1, 500), "global");
    var postSaveAsExisting = scope.Incidents.Last().Messages[0].ExistingElementIds.ToArray();

    // 2. IsModifiable and IsLinked are skipped cleanly.
    scope.EnsurePrepared(modDoc);
    scope.EnsurePrepared(linkedDoc);

    // 3. Pre-attached homeSecDoc reuses zero-copy index (0 collector calls) and still gets its warning baseline!
    scope.Operation.WarningPolicy = WarningPolicyModes.Rollback;
    scope.EnsurePrepared(homeSecDoc);
    int homeSecCollectorCalls = homeSecDoc.CollectorCountCalls;
    scope.Process(new FailuresAccessor
    {
        Doc = homeSecDoc,
        Messages = new List<NativeFailure>
        {
            new NativeFailure { DefinitionGuid = preExistingGuid, Description = "Home sec pre-existing", FailingIds = new List<ElementId> { new ElementId(3) } }
        }
    }, "global");
    var homeSecPreAction = scope.Incidents.Last().Action;

    // 4. Unprepared secondary doc (bypassed PrepareForMutation) reports NotIndexedBeforeEdit distinctly!
    var scope2 = new Probe { ElementIndexLimit = 100 };
    Active = scope2;
    var resUnprepped = scope2.Process(OverlapAccessor(unpreppedDoc, 1), "global");
    scope2.Operation.Execution = "completed"; scope2.Operation.Outcome = "rolled_back"; scope2.Operation.MutationApplied = false;
    var envUnprepped = new JObject { ["success"] = false }; scope2.Enrich(envUnprepped);
    Active = null;

    return new object[]
    {
        resNew.ToString(), stateNew, bgCollectorCalls, bgPreAction,
        resPostSaveAs.ToString(), postSaveAsExisting,
        modDoc.CollectorCountCalls, linkedDoc.CollectorCountCalls,
        homeSecCollectorCalls, homeSecPreAction,
        resUnprepped.ToString(), scope2.ErrorCode, envUnprepped.ToString()
    };
}

public static object[] RunGroupRollbackIndexLifecycle(FailureLedgerStore store, FailureModel model)
{
    Documents.Clear(); Store = store;
    var doc = new Document { ElementIds = new List<long> { 1, 2, 3, 4, 5 } };
    var state = new DocumentState { Document = doc, Model = model, LiveId = "rb_live" };
    Documents[doc] = state;

    // 1. Clean batch rollback (Group 1 + sequential Group 2) reverts ElementIndex in O(m).
    var s1 = new Probe { ElementIndexLimit = 100 };
    s1.Operation.ActiveModelBefore = model.ModelScopeKey; s1.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = s1;
    s1.IndexAndBaseline(state);
    s1.GroupStates.Push(s1.AnyCommitted);
    s1.PushGroupElementFrame(doc);

    // Group 1 commits: adds 100, deletes 2.
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Added = new List<ElementId> { new ElementId(100) }, Deleted = new List<ElementId> { new ElementId(2) } });
    // Group 1 rolls back cleanly.
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Operation = UndoOperation.TransactionGroupRolledBack });
    NotifyBatchRolledBack();
    var afterG1Complete = state.ElementIndex.IsComplete;
    var afterG1Count = state.ElementIndex.Count;
    var afterG1RolledBack = s1.BatchRolledBack;

    // Group 2 commits inside same BeginBatch (like PreviewChangesHandler Before export) and rolls back cleanly.
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Added = new List<ElementId> { new ElementId(200) } });
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Operation = UndoOperation.TransactionGroupRolledBack });
    NotifyBatchRolledBack();
    var afterG2Complete = state.ElementIndex.IsComplete;
    s1.ExitGroupElementFrame();
    s1.GroupStates.Pop();

    // Next operation confirms live index has exact {1..5}: warning on (2, 100) marks only 2 as pre-existing!
    var sCheck = new Probe { ElementIndexLimit = 100 };
    sCheck.Operation.ActiveModelBefore = model.ModelScopeKey; sCheck.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = sCheck;
    sCheck.IndexAndBaseline(state);
    sCheck.Process(OverlapAccessor(doc, 2, 100), "global");
    var existingAfterClean = sCheck.Incidents.Last().Messages[0].ExistingElementIds.ToArray();

    // 2. Partial rollback leak AFTER an earlier clean group clears BatchRolledBack=false AND invalidates ElementIndex + BeforeView!
    var s2 = new Probe { ElementIndexLimit = 100 };
    s2.Operation.ActiveModelBefore = model.ModelScopeKey; s2.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = s2;
    s2.IndexAndBaseline(state);
    s2.GroupStates.Push(s2.AnyCommitted);
    s2.PushGroupElementFrame(doc);
    // Group 1 clean -> sets BatchRolledBack = true.
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Added = new List<ElementId> { new ElementId(300) } });
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Operation = UndoOperation.TransactionGroupRolledBack });
    NotifyBatchRolledBack();
    // Group 2 leaks a workset on rollback!
    s2.SimulateWorksetLeak = true;
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Added = new List<ElementId> { new ElementId(301) } });
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Operation = UndoOperation.TransactionGroupRolledBack });
    NotifyBatchRolledBack();
    var leakRolledBack = s2.BatchRolledBack;
    var leakOutcome = s2.NativeOutcome;
    var leakOpComplete = s2.Operation.Complete;
    var leakIndexComplete = state.ElementIndex.IsComplete;
    var leakBeforeComplete = s2.TryGetBeforeIndex(state.LiveId).IsComplete;
    s2.ExitGroupElementFrame();
    s2.GroupStates.Pop();

    // 3a. Out-of-batch TransactionGroupRolledBack while Scoped (send_code_to_revit) invalidates both live index and before view.
    var s3 = new Probe { ElementIndexLimit = 100 };
    s3.Operation.ActiveModelBefore = model.ModelScopeKey; s3.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = s3;
    s3.IndexAndBaseline(state); // rebuilds index cleanly
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Operation = UndoOperation.TransactionGroupRolledBack });
    var outOfBatchScopedIndex = state.ElementIndex.IsComplete;
    var outOfBatchScopedBefore = s3.TryGetBeforeIndex(state.LiveId).IsComplete;

    // 3b. Out-of-batch TransactionGroupRolledBack while NOT Scoped (human UI rollback) invalidates live index.
    s3.IndexAndBaseline(state);
    Active = null;
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Operation = UndoOperation.TransactionGroupRolledBack });
    var outOfBatchUnscopedIndex = state.ElementIndex.IsComplete;

    // 4. Unhandled rollback inside BeginBatch without NotifyBatchRolledBack fails closed on ExitGroupElementFrame.
    var s4 = new Probe { ElementIndexLimit = 100 };
    s4.Operation.ActiveModelBefore = model.ModelScopeKey; s4.Operation.ModelScopeKeys.Add(model.ModelScopeKey);
    Active = s4;
    s4.IndexAndBaseline(state);
    s4.GroupStates.Push(s4.AnyCommitted);
    s4.PushGroupElementFrame(doc);
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Added = new List<ElementId> { new ElementId(400) } });
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = doc, Operation = UndoOperation.TransactionGroupRolledBack });
    // Note: NotifyBatchRolledBack is intentionally NOT called!
    s4.ExitGroupElementFrame();
    s4.GroupStates.Pop();
    var unhandledExitIndex = state.ElementIndex.IsComplete;
    Active = null;

    return new object[]
    {
        afterG1Complete, afterG1Count, afterG1RolledBack, existingAfterClean, afterG2Complete,
        leakRolledBack, leakOutcome, leakOpComplete, leakIndexComplete, leakBeforeComplete,
        outOfBatchScopedIndex, outOfBatchScopedBefore, outOfBatchUnscopedIndex,
        unhandledExitIndex
    };
}

public static object[] RunMultiDocumentGroupIsolation(FailureLedgerStore store, FailureModel modelA, FailureModel modelB)
{
    Documents.Clear(); Store = store;
    var docA = new Document { ElementIds = new List<long> { 1, 2, 3, 4, 5 } };
    var stateA = new DocumentState { Document = docA, Model = modelA, LiveId = "doc_a_live" };
    var docB = new Document { ElementIds = new List<long> { 10, 11, 12 } };
    var stateB = new DocumentState { Document = docB, Model = modelB, LiveId = "doc_b_live" };
    Documents[docA] = stateA;
    Documents[docB] = stateB;

    // 1. BeginBatch(docA): docA adds 100, docB commits 999 outside docA's group, then docA rolls back cleanly.
    var s1 = new Probe { ElementIndexLimit = 100 };
    s1.Operation.ActiveModelBefore = modelA.ModelScopeKey; s1.Operation.ModelScopeKeys.Add(modelA.ModelScopeKey);
    Active = s1;
    s1.IndexAndBaseline(stateA);
    s1.IndexAndBaseline(stateB);
    s1.GroupStates.Push(s1.AnyCommitted);
    s1.PushGroupElementFrame(docA);

    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = docA, Added = new List<ElementId> { new ElementId(100) } });
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = docB, Added = new List<ElementId> { new ElementId(999) } });
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = docA, Operation = UndoOperation.TransactionGroupRolledBack });
    NotifyBatchRolledBack();

    var docAComplete1 = stateA.ElementIndex.IsComplete;
    var docACount1 = stateA.ElementIndex.Count;
    var docBComplete1 = stateB.ElementIndex.IsComplete;
    var docBCount1 = stateB.ElementIndex.Count;
    s1.ExitGroupElementFrame();
    s1.GroupStates.Pop();

    // Next op on docB confirms 999 stayed in docB.ElementIndex!
    var sCheckB = new Probe { ElementIndexLimit = 100 };
    sCheckB.Operation.ActiveModelBefore = modelB.ModelScopeKey; sCheckB.Operation.ModelScopeKeys.Add(modelB.ModelScopeKey);
    Active = sCheckB;
    sCheckB.IndexAndBaseline(stateB);
    sCheckB.Process(OverlapAccessor(docB, 999, 888), "global");
    var docBExisting = sCheckB.Incidents.Last().Messages[0].ExistingElementIds.ToArray();

    // 2. While inside BeginBatch(docA), docB fires TransactionGroupRolledBack -> docB invalidates immediately, docA stays exact!
    var s2 = new Probe { ElementIndexLimit = 100 };
    s2.Operation.ActiveModelBefore = modelA.ModelScopeKey; s2.Operation.ModelScopeKeys.Add(modelA.ModelScopeKey);
    Active = s2;
    s2.IndexAndBaseline(stateA);
    s2.IndexAndBaseline(stateB);
    s2.GroupStates.Push(s2.AnyCommitted);
    s2.PushGroupElementFrame(docA);

    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = docA, Added = new List<ElementId> { new ElementId(101) } });
    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = docB, Operation = UndoOperation.TransactionGroupRolledBack });
    var docBInvalidatedImmediate = stateB.ElementIndex.IsComplete;
    var docBBeforeInvalidatedImmediate = s2.TryGetBeforeIndex(stateB.LiveId).IsComplete;
    var docAStillComplete = stateA.ElementIndex.IsComplete;

    OnDocumentChanged(null, new DocumentChangedEventArgs { Doc = docA, Operation = UndoOperation.TransactionGroupRolledBack });
    NotifyBatchRolledBack();
    var docAComplete2 = stateA.ElementIndex.IsComplete;
    var docACount2 = stateA.ElementIndex.Count;
    s2.ExitGroupElementFrame();
    s2.GroupStates.Pop();

    // 3. NotifyBatchRollbackUnconfirmed on an empty-Touched frame for docA still invalidates docA via frame.GroupDocument!
    var s3 = new Probe { ElementIndexLimit = 100 };
    s3.Operation.ActiveModelBefore = modelA.ModelScopeKey; s3.Operation.ModelScopeKeys.Add(modelA.ModelScopeKey);
    Active = s3;
    s3.IndexAndBaseline(stateA);
    s3.GroupStates.Push(s3.AnyCommitted);
    s3.PushGroupElementFrame(docA);
    // No DocumentChanged events fired on docA -> frame.Touched is empty!
    NotifyBatchRollbackUnconfirmed();
    var emptyUnconfirmedIndex = stateA.ElementIndex.IsComplete;
    var emptyUnconfirmedBefore = s3.TryGetBeforeIndex(stateA.LiveId).IsComplete;
    var emptyUnconfirmedFlag = s3.RollbackUnconfirmed;
    var emptyUnconfirmedRolledBack = s3.BatchRolledBack;
    s3.ExitGroupElementFrame();
    s3.GroupStates.Pop();
    Active = null;

    return new object[]
    {
        docAComplete1, docACount1, docBComplete1, docBCount1, docBExisting,
        docBInvalidatedImmediate, docBBeforeInvalidatedImmediate, docAStillComplete, docAComplete2, docACount2,
        emptyUnconfirmedIndex, emptyUnconfirmedBefore, emptyUnconfirmedFlag, emptyUnconfirmedRolledBack
    };
}
""";

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }
}
