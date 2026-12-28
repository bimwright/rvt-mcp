using RvtMcp.Plugin.Documents;
using Xunit;

namespace RvtMcp.Tests;

public class SyncApprovalPermitTests
{
    private static SyncExecutionPermit Approved() => new()
    {
        ModelScopeKey = "scope", RequestHash = "request",
        ContentRevision = "doc:1", NativeContextHash = "central:doc:1",
        ApprovalSource = "allow_once", PersistenceWarning = null
    };

    private static bool Check(SyncExecutionPermit permit, string current = "doc:2", string scope = "scope",
        string request = "request", string central = "central") =>
        permit.TryAuthorize(scope, request, current, central + ":" + current, rev => central + ":" + rev);

    private static void StoreDependencies(SyncExecutionPermit permit) =>
        permit.ObserveChange("doc:1", "doc:2", true, false, () => new[] { "Store dependencies" });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Approval_is_single_use_with_or_without_internal_transaction(bool housekeeping)
    {
        var permit = Approved();
        permit.BeginSync();
        if (housekeeping) StoreDependencies(permit);
        var current = housekeeping ? "doc:2" : "doc:1";
        Assert.True(Check(permit, current));
        Assert.False(Check(permit, current));
    }

    [Fact]
    public void Same_transaction_outside_native_sync_does_not_extend_approval()
    {
        var permit = Approved();
        StoreDependencies(permit);
        permit.BeginSync();
        Assert.False(Check(permit));
        permit.BeginSync();
        StoreDependencies(permit);
        permit.EndSync();
        Assert.False(Check(permit));
    }

    [Theory]
    [InlineData("doc:3", "scope", "request", "central")]
    [InlineData("other:2", "scope", "request", "central")]
    [InlineData("doc:2", "other", "request", "central")]
    [InlineData("doc:2", "scope", "other", "central")]
    [InlineData("doc:2", "scope", "request", "changed")]
    public void Later_edit_switched_document_changed_request_or_central_stays_blocked(
        string current, string scope, string request, string central)
    {
        var permit = Approved();
        permit.BeginSync();
        StoreDependencies(permit);
        Assert.False(Check(permit, current, scope, request, central));
    }

    [Fact]
    public void Undo_mixed_transactions_or_two_commits_cannot_qualify()
    {
        var permit = Approved();
        permit.BeginSync();
        permit.ObserveChange("doc:1", "doc:2", false, false, () => new[] { "Store dependencies" });
        Assert.False(Check(permit));
        permit.BeginSync();
        permit.ObserveChange("doc:1", "doc:2", true, false, () => new[] { "Store dependencies", "Edit" });
        Assert.False(Check(permit));
        permit.BeginSync();
        StoreDependencies(permit);
        permit.ObserveChange("doc:2", "doc:3", true, false, () => new[] { "Store dependencies" });
        Assert.False(Check(permit, "doc:3"));
    }
}
