using System;
using System.Collections.Generic;

namespace RvtMcp.Plugin.Documents
{
    internal sealed class SyncExecutionPermit
    {
        internal string ModelScopeKey;
        internal string NativeContextHash;
        internal string RequestHash;
        internal string ContentRevision;
        internal string ApprovalSource;
        internal string PersistenceWarning;

        private bool _insideSync;
        private string _dependencyRevision;

        internal void BeginSync() => _insideSync = true;

        internal void EndSync()
        {
            _insideSync = false;
            _dependencyRevision = null;
        }

        // Revit may commit this bookkeeping transaction inside SynchronizeWithCentral
        // before raising DocumentSynchronizingWithCentral. Never change the document's
        // revision or extend another permit, pending prompt or stored grant.
        internal void ObserveChange(string before, string after, bool committed, bool hasElements,
            Func<IList<string>> transactionNames)
        {
            if (!_insideSync) return;
            _dependencyRevision = null;
            if (!committed || hasElements || before != ContentRevision) return;
            var names = transactionNames();
            if (names?.Count == 1 && names[0] == "Store dependencies")
                _dependencyRevision = after;
        }

        internal bool TryAuthorize(string modelScopeKey, string requestHash, string currentRevision,
            string currentContext, Func<string, string> contextAtRevision)
        {
            var dependencyRevision = _dependencyRevision;
            var insideSync = _insideSync;
            EndSync();
            if (!insideSync || modelScopeKey != ModelScopeKey || requestHash != RequestHash) return false;
            if (currentRevision == ContentRevision) return currentContext == NativeContextHash;
            // Substitute only the revision. Re-read the current native context, including
            // the central file identity/version, options and comment, for the comparison.
            return dependencyRevision != null && currentRevision == dependencyRevision
                && contextAtRevision(ContentRevision) == NativeContextHash;
        }
    }
}
