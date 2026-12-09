using System.Linq;
using RvtMcp.Failures;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Warnings Revit posts again at commit for elements that already carried them before the write.
/// The actual failure callback is covered in <see cref="WarningPolicyProcessingTests"/>.
/// </summary>
public class WarningBaselineTests
{
    // Fixture guid standing in for a duplicate-Mark warning ("Elements have duplicate 'Mark' values").
    private const string DuplicateMark = "b4176cef-6086-45a8-a066-c3fd424c9412";
    private const string OtherWarning = "cf531a66-c854-4e14-bb9b-fd5b6a48e5c9";
    private const long DoorA = 101, DoorB = 102, DoorC = 103;

    private static FailureMessage Warning(string definition, params long[] failing) => new()
    {
        DefinitionId = definition, Severity = "Warning", Description = "Elements have duplicate 'Mark' values.",
        FailingElementIds = failing.ToList()
    };

    private static WarningBaseline ThreeDoors()
    {
        var baseline = new WarningBaseline();
        baseline.Add(DuplicateMark, new[] { DoorA, DoorB, DoorC });
        return baseline;
    }

    [Fact]
    public void A_warning_posted_again_for_its_elements_or_a_subset_is_pre_existing()
    {
        var baseline = ThreeDoors();
        Assert.True(baseline.Contains(DuplicateMark, new[] { DoorA, DoorB, DoorC }));
        Assert.True(baseline.Contains(DuplicateMark, new[] { DoorB, DoorC }));
        Assert.True(baseline.Contains(DuplicateMark.ToUpperInvariant(), new[] { DoorC }));
        Assert.True(baseline.Contains("{" + DuplicateMark + "}", new[] { DoorB }));
    }

    [Fact]
    public void A_new_element_or_another_definition_is_not_pre_existing()
    {
        var baseline = ThreeDoors();
        Assert.False(baseline.Contains(DuplicateMark, new[] { DoorB, 999L }));
        Assert.False(baseline.Contains(OtherWarning, new[] { DoorB }));
        Assert.False(baseline.Contains(null, new[] { DoorB }));
        Assert.False(new WarningBaseline().Contains(DuplicateMark, new[] { DoorB }));
    }

    [Fact]
    public void A_warning_without_elements_matches_only_an_earlier_one_without_elements()
    {
        var baseline = ThreeDoors();
        Assert.False(baseline.Contains(DuplicateMark, new long[0]));
        baseline.Add(DuplicateMark, new long[0]);
        Assert.True(baseline.Contains(DuplicateMark, new long[0]));
    }

    [Fact]
    public void Additional_elements_count_as_part_of_the_warning()
    {
        var baseline = new WarningBaseline();
        baseline.Add(OtherWarning, new[] { 1L, 2L });
        var again = Warning(OtherWarning, 1); again.AdditionalElementIds.Add(2);
        var widened = Warning(OtherWarning, 1); widened.AdditionalElementIds.Add(3);
        baseline.MarkPreExisting(new[] { again, widened });
        Assert.True(again.PreExisting);
        Assert.Null(widened.PreExisting);
    }

    [Fact]
    public void The_baseline_keeps_at_most_its_cap()
    {
        var baseline = new WarningBaseline();
        for (var i = 0; i < WarningBaseline.MaxWarnings; i++) baseline.Add(OtherWarning, new[] { (long)i });
        baseline.Add(DuplicateMark, new[] { DoorA });
        Assert.Equal(WarningBaseline.MaxWarnings, baseline.Count);
        Assert.False(baseline.Contains(DuplicateMark, new[] { DoorA }));
    }

    [Fact]
    public void Errors_incomplete_and_truncated_messages_are_never_marked()
    {
        var error = Warning(DuplicateMark, DoorB); error.Severity = "Error";
        var incomplete = Warning(DuplicateMark, DoorB); incomplete.Complete = false;
        var truncated = Warning(DuplicateMark, DoorB); truncated.TextTruncated = true;
        ThreeDoors().MarkPreExisting(new[] { error, incomplete, truncated });
        Assert.All(new[] { error, incomplete, truncated }, m => Assert.Null(m.PreExisting));
        Assert.Equal("REVIT_FAILURE_ROLLED_BACK", FailurePolicy.Evaluate(new[] { error }, true, "model", 2027, "edit", "r", "v").Reason);
        Assert.Equal("FAILURE_CAPTURE_INCOMPLETE", FailurePolicy.Evaluate(new[] { incomplete }, true, "model", 2027, "edit", "r", "v").Reason);
    }

    [Fact]
    public void The_policy_continues_when_every_warning_is_pre_existing()
    {
        var again = Warning(DuplicateMark, DoorB, DoorC);
        ThreeDoors().MarkPreExisting(new[] { again });
        var policy = FailurePolicy.Evaluate(new[] { again }, true, "model", 2027, "edit", "request", "revision");
        Assert.Equal("continue", policy.Action);
        Assert.Equal("pre_existing_warnings", policy.Reason);
        Assert.Empty(policy.RuleIds);
        Assert.Empty(policy.GrantIds);
    }

    [Fact]
    public void A_new_warning_beside_a_pre_existing_one_still_follows_the_policy()
    {
        var again = Warning(DuplicateMark, DoorB, DoorC);
        var fresh = Warning(OtherWarning, 500);
        ThreeDoors().MarkPreExisting(new[] { again, fresh });
        Assert.Equal("rollback", FailurePolicy.Evaluate(new[] { again, fresh }, true, "model", 2027, "edit", "r", "v").Action);
        var logged = FailurePolicy.Evaluate(new[] { again, fresh }, true, "model", 2027, "edit", "r", "v", warningPolicy: "accept-and-log");
        Assert.Equal("continue", logged.Action);
        Assert.Equal("accepted_by_policy", logged.Reason);
    }

    [Fact]
    public void A_rule_only_has_to_cover_the_new_warnings()
    {
        var again = Warning(DuplicateMark, DoorB, DoorC);
        var fresh = Warning(OtherWarning, 500);
        fresh.ExistingElementIds.Add(500);
        ThreeDoors().MarkPreExisting(new[] { again, fresh });
        var rule = new FailureRule { RuleId = "rule1", ModelScopeKey = "model", DefinitionId = OtherWarning, RevitYear = 2027, MaxCount = 1, ExistingElementIds = { 500 } };
        var policy = FailurePolicy.Evaluate(new[] { again, fresh }, true, "model", 2027, "edit", "r", "v", new[] { rule });
        Assert.Equal("continue", policy.Action);
        Assert.Equal(new[] { "rule1" }, policy.RuleIds);
    }

    [Fact]
    public void The_recorded_copy_keeps_the_mark_so_the_ledger_rechecks_only_new_warnings()
    {
        var again = Warning(DuplicateMark, DoorB, DoorC);
        var fresh = Warning(OtherWarning, 500);
        ThreeDoors().MarkPreExisting(new[] { again, fresh });
        var bounded = FailureCapture.Bound(new FailureIncident { Messages = { again, fresh } });
        Assert.True(bounded.Messages[0].PreExisting);
        Assert.Null(bounded.Messages[1].PreExisting);
    }

    [Fact]
    public void An_incomplete_capture_still_rolls_back_even_when_every_captured_warning_is_pre_existing()
    {
        var again = Warning(DuplicateMark, DoorB, DoorC);
        ThreeDoors().MarkPreExisting(new[] { again });
        var policy = FailurePolicy.Evaluate(new[] { again }, false, "model", 2027, "edit", "r", "v");
        Assert.Equal("rollback", policy.Action);
        Assert.Equal("FAILURE_CAPTURE_INCOMPLETE", policy.Reason);
    }
}
