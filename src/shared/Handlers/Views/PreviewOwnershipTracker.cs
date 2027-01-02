using System;
using System.Collections.Generic;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Post-rollback ownership classification for a workshared preview.
    /// </summary>
    public sealed class PreviewOwnershipReport
    {
        public PreviewOwnershipReport(List<long> confirmedBorrowed, List<long> indirectOwnedTouched)
        {
            ConfirmedBorrowed = confirmedBorrowed ?? new List<long>();
            IndirectOwnedTouched = indirectOwnedTouched ?? new List<long>();
        }

        /// <summary>Elements pre-checked as unowned before the preview that are owned by the current user afterward.</summary>
        public List<long> ConfirmedBorrowed { get; }

        /// <summary>
        /// Touched elements that were neither pre-checked nor on an already-editable workset and are owned after rollback
        /// (may have been borrowed by the preview or individually borrowed earlier).
        /// </summary>
        public List<long> IndirectOwnedTouched { get; }
    }

    /// <summary>
    /// Host-free O(k + W + m) ownership tracker for workshared previews: replaces full-model
    /// element scans with pre-checked targets/related elements, editable worksets, and touched IDs
    /// observed from DocumentChanged during preview.
    /// </summary>
    public sealed class PreviewOwnershipTracker
    {
        private readonly HashSet<long> _ownedBeforeIds = new HashSet<long>();
        private readonly HashSet<long> _unownedBeforeIds = new HashSet<long>();
        private readonly HashSet<int> _editableWorksetsBefore = new HashSet<int>();
        private readonly HashSet<long> _addedIds = new HashSet<long>();
        private readonly HashSet<long> _touchedIds = new HashSet<long>();

        public void RecordPreChecked(long id, bool ownedByCurrentUser)
        {
            if (ownedByCurrentUser)
            {
                _ownedBeforeIds.Add(id);
                _unownedBeforeIds.Remove(id);
            }
            else
            {
                _unownedBeforeIds.Add(id);
                _ownedBeforeIds.Remove(id);
            }
        }

        public bool? WasOwnedBefore(long id)
        {
            if (_ownedBeforeIds.Contains(id)) return true;
            if (_unownedBeforeIds.Contains(id)) return false;
            return null;
        }

        public void RecordEditableWorksets(IEnumerable<int> worksetIds)
        {
            if (worksetIds == null) return;
            foreach (var worksetId in worksetIds)
                _editableWorksetsBefore.Add(worksetId);
        }

        public void RecordDocumentChanges(IEnumerable<long> added, IEnumerable<long> modified, IEnumerable<long> deleted)
        {
            if (added != null)
            {
                foreach (var id in added)
                    _addedIds.Add(id);
            }

            if (modified != null)
            {
                foreach (var id in modified)
                {
                    if (!_addedIds.Contains(id))
                        _touchedIds.Add(id);
                }
            }

            if (deleted != null)
            {
                foreach (var id in deleted)
                {
                    if (!_addedIds.Contains(id))
                        _touchedIds.Add(id);
                }
            }
        }

        public PreviewOwnershipReport EvaluatePostRollback(Func<long, bool> isOwnedAfter, Func<long, int?> worksetIdOf)
        {
            if (isOwnedAfter == null) throw new ArgumentNullException(nameof(isOwnedAfter));
            if (worksetIdOf == null) throw new ArgumentNullException(nameof(worksetIdOf));

            var confirmedBorrowed = new List<long>();
            var indirectOwnedTouched = new List<long>();

            foreach (var id in _touchedIds)
            {
                if (_addedIds.Contains(id) || _ownedBeforeIds.Contains(id))
                    continue;
                if (!isOwnedAfter(id))
                    continue;
                if (_unownedBeforeIds.Contains(id))
                {
                    confirmedBorrowed.Add(id);
                    continue;
                }

                var wsId = worksetIdOf(id);
                if (wsId.HasValue && _editableWorksetsBefore.Contains(wsId.Value))
                    continue;

                indirectOwnedTouched.Add(id);
            }

            if (confirmedBorrowed.Count > 1)
                confirmedBorrowed.Sort();
            if (indirectOwnedTouched.Count > 1)
                indirectOwnedTouched.Sort();

            return new PreviewOwnershipReport(confirmedBorrowed, indirectOwnedTouched);
        }
    }
}
