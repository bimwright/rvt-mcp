using RvtMcp.Failures;
using Xunit;

namespace RvtMcp.Tests
{
    public class FailureCompletionTests
    {
        private static FailureOperation Complete(FailureCompletionFacts facts, bool dynamicCode = false, bool captureComplete = true)
        {
            var operation = new FailureOperation {
                ObservationCoverage = dynamicCode ? "dynamic_code_unverified" : "supported_handlers_only",
                Complete = captureComplete
            };
            FailureCompletion.Apply(operation, facts);
            return operation;
        }

        private static void AssertOutcome(FailureOperation operation, string outcome, bool? mutationApplied, bool requiresReview)
        {
            Assert.Equal(outcome, operation.Outcome);
            Assert.Equal(mutationApplied, operation.MutationApplied);
            Assert.Equal(requiresReview, operation.RequiresReview);
        }

        [Theory]
        [InlineData("REVIT_OPERATION_REQUIRES_USER", "unknown", false, true)]
        // Revit reports some post-grant sync rejections (e.g. read-only central) with Status=Cancelled.
        [InlineData("REVIT_OPERATION_REQUIRES_USER", "cancelled", false, true)]
        // Denied by the pre-event guard: the generic code is the right one.
        [InlineData("REVIT_OPERATION_REQUIRES_USER", "cancelled", true, false)]
        [InlineData("REVIT_OPERATION_REQUIRES_USER", "unknown", true, false)]
        [InlineData("REVIT_OPERATION_REQUIRES_USER", "committed", false, false)]
        [InlineData("REVIT_FAILURE_ROLLED_BACK", "unknown", false, false)]
        [InlineData("FAILURE_STORAGE_FAILED", "unknown", false, false)]
        [InlineData(null, "unknown", false, false)]
        public void Only_a_native_action_that_ran_and_failed_takes_the_reason_from_Revit(string code, string nativeOutcome, bool guardCancelled, bool expected)
        {
            Assert.Equal(expected, FailureCompletion.IsUnexplainedNativeFailure(code, nativeOutcome, guardCancelled));
        }

        [Fact]
        public void IsPendingIssuesApproval_only_matches_clean_guard_cancelled_native_blocks()
        {
            var openNativeBlock = new FailureIncident
            {
                Source = "native",
                State = "open",
                Action = "cancelled",
                Complete = true
            };
            Assert.True(FailureCompletion.IsPendingIssuesApproval(
                "REVIT_OPERATION_REQUIRES_USER: Allow once in History > Issues.",
                guardCancelled: true, storageFailed: false, new[] { openNativeBlock }));

            // OpenModelHandler cancellation / ObserveCancelledOrFailed have guardCancelled=false.
            Assert.False(FailureCompletion.IsPendingIssuesApproval(
                "REVIT_OPERATION_REQUIRES_USER: Revit cancelled opening the model.",
                guardCancelled: false, storageFailed: false, new[] { openNativeBlock }));

            // Storage failure or incomplete capture is not a clean Issues approval wait.
            Assert.False(FailureCompletion.IsPendingIssuesApproval(
                "REVIT_OPERATION_REQUIRES_USER",
                guardCancelled: true, storageFailed: true, new[] { openNativeBlock }));
            Assert.False(FailureCompletion.IsPendingIssuesApproval(
                "REVIT_OPERATION_REQUIRES_USER",
                guardCancelled: true, storageFailed: false,
                new[] { new FailureIncident { Source = "native", State = "open", Action = "cancelled", Complete = false } }));
            Assert.False(FailureCompletion.IsPendingIssuesApproval(
                "REVIT_OPERATION_REQUIRES_USER",
                guardCancelled: true, storageFailed: false,
                new[] { new FailureIncident { Source = "native", State = "open", Action = "unknown", Complete = true } }));
        }

        [Fact] public void RejectedBeforeExecutionDoesNotClaimRollbackOrMutation()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { PolicyStopped = true }), "not_started", false, false);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void OrdinaryReadDoesNotRequireReviewWhetherHandlerSucceedsOrFails(bool succeeds)
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, IsReadOnly = true,
                HandlerSucceeded = succeeds }), "not_started", false, false);
        }

        // Every write command is saved to the ledger before it runs, a dry run too.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SuccessfulDryRunIsNotStartedEvenAfterItWasSavedToTheLedger(bool persisted)
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, HandlerSucceeded = true, IsDryRun = true,
                HasPersistedRecord = persisted }), "not_started", false, false);
        }

        [Theory]
        [InlineData(true, false, "unknown")]
        [InlineData(false, true, "committed")]
        public void DryRunClaimsNoChangeOnlyWhenItWasObserved(bool dynamicCode, bool hasIncidents, string outcome)
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, HandlerSucceeded = true, IsDryRun = true,
                HasPersistedRecord = true, HasIncidents = hasIncidents }, dynamicCode: dynamicCode), outcome, null, false);
            Assert.True(Complete(new FailureCompletionFacts { ExecutionStarted = true, HandlerSucceeded = true, IsDryRun = true,
                HasPersistedRecord = true }, captureComplete: false).RequiresReview);
        }

        [Fact] public void DryRunThatChangedTheModelIsReportedAsCommitted()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, HandlerSucceeded = true, IsDryRun = true,
                HasPersistedRecord = true, AnyCommittedChanges = true }), "committed", true, false);
        }

        [Fact] public void SuccessfulDynamicCodeWithoutObservedEffectsDoesNotProveNoMutationOrCreateBlanketGate()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, HandlerSucceeded = true },
                dynamicCode: true), "unknown", null, false);
        }

        [Theory]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        [InlineData(false, false, false)]
        public void ActualUncertaintyInDynamicCodeRequiresReview(bool nativeUnknown, bool storageFailed, bool captureComplete)
        {
            var operation = Complete(new FailureCompletionFacts { ExecutionStarted = true, HandlerSucceeded = true,
                NativeOutcomeUnknown = nativeUnknown, StorageFailed = storageFailed }, dynamicCode: true, captureComplete: captureComplete);
            Assert.True(operation.RequiresReview);
            Assert.Null(operation.MutationApplied);
        }

        [Fact] public void FailedDynamicCodeWithoutObservedEffectsDoesNotCreateBlanketGate()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true }, dynamicCode: true), "unknown", null, false);
        }

        [Fact] public void FailedDynamicCodeKeepsObservedCommitsAndNativeUncertainty()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, AnyCommittedChanges = true }, dynamicCode: true), "partial", true, false);
            Assert.True(Complete(new FailureCompletionFacts { ExecutionStarted = true, NativeOutcomeUnknown = true }, dynamicCode: true).RequiresReview);
        }

        [Fact] public void DynamicCodeThatNeverStartedIsNotStarted()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = false }, dynamicCode: true), "not_started", false, false);
        }

        [Fact] public void NativeSaveBeforeBlockedSecondModelRemainsPartial()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, NativeCommitted = true,
                PolicyStopped = true }), "partial", true, false);
        }

        [Fact] public void NativeSaveBeforeUnknownNativeOutcomeRetainsConfirmedEffects()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, NativeCommitted = true,
                NativeOutcomeUnknown = true }, captureComplete: false), "partial", true, true);
        }

        [Fact] public void GroupRollbackCannotUndoEarlierNativeSave()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, NativeCommitted = true,
                GroupRolledBack = true, PolicyStopped = true }), "partial", true, false);
        }

        [Fact] public void ConfirmedGroupRollbackProvesNoRetainedModelChanges()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, GroupRolledBack = true,
                PolicyStopped = true }), "rolled_back", false, false);
        }

        [Fact] public void FailureAfterEarlierCommitRemainsPartial()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, AnyCommittedChanges = true }), "partial", true, false);
        }

        [Fact] public void ConfirmedNativeCancellationWithoutPriorEffectsIsNotMutation()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, NativeCancelled = true,
                PolicyStopped = true }), "cancelled", false, false);
        }

        [Fact] public void FailedTypedMutationWithoutObservedChangeIsRolledBackWithoutReview()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true }), "rolled_back", false, false);
        }

        [Fact] public void FailedTypedMutationWithUncertaintyStillRequiresReview()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true }, captureComplete: false), "unknown", null, true);
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, NativeOutcomeUnknown = true }), "unknown", null, true);
            Assert.True(Complete(new FailureCompletionFacts { ExecutionStarted = true, StorageFailed = true }).RequiresReview);
        }

        [Fact] public void ObservedUncertaintyInReadMustNotBeTreatedAsOrdinaryRead()
        {
            AssertOutcome(Complete(new FailureCompletionFacts { ExecutionStarted = true, IsReadOnly = true,
                HasIncidents = true, HasPersistedRecord = true, NativeOutcomeUnknown = true }, captureComplete: false), "unknown", null, true);
        }

        [Theory]
        [InlineData("running")]
        [InlineData("waiting_for_user")]
        [InlineData("timed_out_running")]
        public void CallerWaitStateCannotChangeConfirmedCompletionFacts(string execution)
        {
            var operation = new FailureOperation { Execution = execution };
            FailureCompletion.Apply(operation, new FailureCompletionFacts { ExecutionStarted = true,
                HandlerSucceeded = true, AnyCommittedChanges = true });
            AssertOutcome(operation, "committed", true, false);
            Assert.Equal(execution, operation.Execution);
        }
    }
}
