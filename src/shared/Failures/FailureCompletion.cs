using System;
using System.Collections.Generic;

namespace RvtMcp.Failures
{
    public sealed class FailureCompletionFacts
    {
        public bool ExecutionStarted { get; set; }
        public bool HandlerSucceeded { get; set; }
        public bool IsReadOnly { get; set; }
        public bool IsDryRun { get; set; }
        public bool HasPersistedRecord { get; set; }
        public bool HasIncidents { get; set; }
        public bool PolicyStopped { get; set; }
        public bool NativeCancelled { get; set; }
        public bool GroupRolledBack { get; set; }
        public bool AnyCommittedChanges { get; set; }
        public bool NativeCommitted { get; set; }
        public bool StorageFailed { get; set; }
        public bool NativeOutcomeUnknown { get; set; }
        public bool ActiveDocumentObserved { get; set; }
    }

    // Execution completion is judged from native facts, never from a caller timeout.
    public static class FailureCompletion
    {
        /// <summary>
        /// True when a native action ran (was not cancelled by our pre-event guard) and stopped with the generic
        /// post-event code. Revit reports Failed as "unknown" and some sync rejections (such as a read-only central)
        /// as "cancelled" even after the guard allowed the call; a guard denial, policy stop or storage failure keeps
        /// its own code.
        /// </summary>
        public static bool IsUnexplainedNativeFailure(string errorCode, string nativeOutcome, bool guardCancelled) =>
            errorCode == "REVIT_OPERATION_REQUIRES_USER"
            && (nativeOutcome == "unknown" || nativeOutcome == "cancelled")
            && !guardCancelled;

        /// <summary>
        /// True when the operation was cleanly blocked by the pre-event native-action guard and recorded
        /// an open native approval incident for the user in Revit History -> Issues (as opposed to an
        /// unexplained open/activate cancellation or post-event failure).
        /// </summary>
        public static bool IsPendingIssuesApproval(string errorCode, bool guardCancelled, bool storageFailed,
            IEnumerable<FailureIncident> incidents)
        {
            if (!guardCancelled || storageFailed || string.IsNullOrEmpty(errorCode)
                || !errorCode.StartsWith("REVIT_OPERATION_REQUIRES_USER", StringComparison.Ordinal)
                || incidents == null)
                return false;
            foreach (var incident in incidents)
            {
                if (incident != null
                    && string.Equals(incident.Source, "native", StringComparison.Ordinal)
                    && string.Equals(incident.State, "open", StringComparison.Ordinal)
                    && string.Equals(incident.Action, "cancelled", StringComparison.Ordinal)
                    && incident.Complete)
                    return true;
            }
            return false;
        }

        public static void Apply(FailureOperation operation, FailureCompletionFacts facts)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (facts == null) throw new ArgumentNullException(nameof(facts));

            operation.ActiveDocumentChanged = facts.ActiveDocumentObserved
                ? (bool?)!string.Equals(operation.ActiveModelBefore, operation.ActiveModelAfter, StringComparison.Ordinal)
                : null;

            bool applied = facts.AnyCommittedChanges || facts.NativeCommitted;
            operation.Outcome = !facts.ExecutionStarted ? "not_started"
                : facts.GroupRolledBack ? (facts.NativeCommitted ? "partial" : "rolled_back")
                : facts.PolicyStopped ? (applied ? "partial" : facts.NativeCancelled ? "cancelled" : "rolled_back")
                : facts.HandlerSucceeded ? (facts.IsReadOnly ? "not_started" : "committed")
                : applied ? "partial" : "unknown";
            if (facts.NativeOutcomeUnknown) operation.Outcome = applied ? "partial" : "unknown";

            // No observed effect with complete observation: a calling error, not an uncertain model.
            // Dynamic code stays unknown (it may act outside observation); a failed typed handler left the model unchanged.
            // Either way it does not gate the model (an uncommitted transaction rolls back on dispose).
            bool noObservedChange = facts.ExecutionStarted
                && !facts.PolicyStopped && !applied && !facts.NativeOutcomeUnknown && !facts.StorageFailed && operation.Complete;
            bool unverifiedNoChange = noObservedChange && operation.ObservationCoverage == "dynamic_code_unverified";
            bool typedFailedNoChange = noObservedChange && !unverifiedNoChange && !facts.HandlerSucceeded;
            if (unverifiedNoChange) operation.Outcome = "unknown";
            if (typedFailedNoChange) operation.Outcome = "rolled_back";
            operation.RequiresReview = !unverifiedNoChange
                && (operation.Outcome == "unknown" || facts.StorageFailed || !operation.Complete);

            bool ordinaryRead = facts.IsReadOnly && !facts.HasPersistedRecord && !facts.HasIncidents
                && !facts.PolicyStopped && !facts.NativeOutcomeUnknown && !facts.StorageFailed && !applied;
            // Every write command is saved to the ledger before it runs, so a persisted record says nothing about a change.
            bool dryRunNoChange = facts.IsDryRun && facts.HandlerSucceeded && !facts.HasIncidents
                && noObservedChange && !unverifiedNoChange;
            if (ordinaryRead || dryRunNoChange)
            {
                operation.Outcome = "not_started";
                operation.RequiresReview = false;
            }
            operation.MutationApplied = facts.NativeCommitted ? true : facts.GroupRolledBack ? false
                : facts.AnyCommittedChanges ? true
                : operation.Outcome == "not_started" || operation.Outcome == "rolled_back" || operation.Outcome == "cancelled"
                    ? (bool?)false : null;
        }
    }
}
