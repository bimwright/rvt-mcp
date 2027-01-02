using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Failures
{
    public sealed class FailureElementIndexStatus
    {
        public bool Complete { get; set; }
        public int? ElementCount { get; set; }
        public int Limit { get; set; } = FailureElementIndex.DefaultLimit;
        public bool NotIndexedBeforeEdit { get; set; }
        public bool LimitExceeded => ElementCount.HasValue && ElementCount.Value > Limit;
        public bool NeedsFreshBaseline => !Complete;

        public JObject ToReceipt()
        {
            var receipt = new JObject
            {
                ["complete"] = Complete,
                ["limit"] = Limit,
                ["limitExceeded"] = LimitExceeded,
                ["needsFreshBaseline"] = NeedsFreshBaseline
            };
            if (NotIndexedBeforeEdit) receipt["notIndexedBeforeEdit"] = true;
            if (ElementCount.HasValue) receipt["elementCount"] = ElementCount.Value;
            return receipt;
        }
    }

    /// <summary>
    /// Per-document live index of existing element IDs used to distinguish pre-existing elements
    /// from elements created during an MCP write operation, without copying the full set per call.
    /// </summary>
    public sealed class FailureElementIndex
    {
        public const int DefaultLimit = 200000;
        public const int MinLimit = 1;
        public const int MaxLimit = 5000000;

        private HashSet<long> _elements = new HashSet<long>();

        public bool IsComplete { get; private set; }
        public int Limit { get; private set; } = DefaultLimit;
        public int? LastMeasuredCount { get; private set; }
        public int Count => _elements.Count;
        public bool NeedsFreshBaseline => !IsComplete;

        public static int NormalizeLimit(int limit)
        {
            return limit >= MinLimit && limit <= MaxLimit ? limit : DefaultLimit;
        }

        public bool EnsureIndexed(int configuredLimit, Func<int> countProvider, Func<IEnumerable<long>> idsProvider)
        {
            if (countProvider == null) throw new ArgumentNullException(nameof(countProvider));
            if (idsProvider == null) throw new ArgumentNullException(nameof(idsProvider));

            var effectiveLimit = NormalizeLimit(configuredLimit);
            Limit = effectiveLimit;

            if (IsComplete)
            {
                if (_elements.Count <= effectiveLimit)
                {
                    LastMeasuredCount = _elements.Count;
                    return true;
                }
                LastMeasuredCount = _elements.Count;
                _elements.Clear();
                IsComplete = false;
                return false;
            }

            var count = countProvider();
            LastMeasuredCount = count;
            if (count <= effectiveLimit)
            {
                _elements = new HashSet<long>(idsProvider());
                LastMeasuredCount = _elements.Count;
                if (_elements.Count <= effectiveLimit)
                {
                    IsComplete = true;
                    return true;
                }
                _elements.Clear();
            }

            IsComplete = false;
            return false;
        }

        public void Invalidate()
        {
            _elements.Clear();
            IsComplete = false;
            LastMeasuredCount = null;
        }

        public bool ApplyDocumentChanges(IEnumerable<long> added, IEnumerable<long> deleted, BeforeEditElementIndex activeBefore = null)
        {
            return ApplyDocumentChanges(added, deleted, activeBefore, null);
        }

        public bool ApplyDocumentChanges(IEnumerable<long> added, IEnumerable<long> deleted,
            BeforeEditElementIndex activeBefore, ElementIndexGroupDelta activeGroup)
        {
            if (!IsComplete)
            {
                activeGroup?.MarkInvalidated();
                return false;
            }

            if (deleted != null)
            {
                foreach (var id in deleted)
                {
                    var removed = _elements.Remove(id);
                    activeBefore?.RecordDeleted(id, removed);
                    activeGroup?.RecordDeleted(id, removed);
                }
            }

            if (added != null)
            {
                foreach (var id in added)
                {
                    var inserted = _elements.Add(id);
                    activeBefore?.RecordAdded(id, inserted);
                    activeGroup?.RecordAdded(id, inserted);
                }
            }

            var currentCount = _elements.Count;
            LastMeasuredCount = currentCount;
            if (currentCount > Limit)
            {
                _elements.Clear();
                IsComplete = false;
                activeBefore?.MarkOverflowed(currentCount, Limit);
                activeGroup?.MarkInvalidated();
                return false;
            }

            return true;
        }

        public bool RollbackGroupDelta(ElementIndexGroupDelta group, BeforeEditElementIndex activeBefore = null)
        {
            if (!IsComplete || group == null || group.Invalidated)
            {
                Invalidate();
                activeBefore?.MarkInvalidated();
                return false;
            }

            foreach (var id in group.Added)
            {
                var removed = _elements.Remove(id);
                activeBefore?.RecordDeleted(id, removed);
            }

            foreach (var id in group.Deleted)
            {
                var inserted = _elements.Add(id);
                activeBefore?.RecordAdded(id, inserted);
            }

            var currentCount = _elements.Count;
            LastMeasuredCount = currentCount;
            if (currentCount > Limit)
            {
                _elements.Clear();
                IsComplete = false;
                activeBefore?.MarkOverflowed(currentCount, Limit);
                return false;
            }

            return true;
        }

        public BeforeEditElementIndex CreateBeforeView(int configuredLimit)
        {
            var effectiveLimit = NormalizeLimit(configuredLimit);
            return new BeforeEditElementIndex(this, effectiveLimit);
        }

        public FailureElementIndexStatus CaptureStatus(int configuredLimit)
        {
            var effectiveLimit = NormalizeLimit(configuredLimit);
            var complete = IsComplete && _elements.Count <= effectiveLimit;
            return new FailureElementIndexStatus
            {
                Complete = complete,
                ElementCount = IsComplete ? _elements.Count : LastMeasuredCount,
                Limit = effectiveLimit
            };
        }

        internal bool ContainsLive(long id) => _elements.Contains(id);
    }

    /// <summary>
    /// Zero-copy before-edit membership view backed by the live <see cref="FailureElementIndex"/>
    /// plus a small per-operation delta of sub-transaction additions and deletions.
    /// </summary>
    public sealed class BeforeEditElementIndex
    {
        private readonly FailureElementIndex _index;
        private readonly int _limit;
        private HashSet<long> _addedSinceStart;
        private HashSet<long> _deletedSinceStart;
        private int? _overflowCount;

        internal BeforeEditElementIndex(FailureElementIndex index, int limit)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
            _limit = limit;
            IsComplete = index.IsComplete && index.Count <= limit;
        }

        public bool IsComplete { get; private set; }

        public FailureElementIndexStatus Status => _overflowCount.HasValue
            ? new FailureElementIndexStatus { Complete = false, ElementCount = _overflowCount.Value, Limit = _limit }
            : _index.CaptureStatus(_limit);

        internal void RecordDeleted(long id, bool existedInLiveIndex)
        {
            if (!IsComplete || !existedInLiveIndex) return;
            if (_addedSinceStart != null && _addedSinceStart.Remove(id)) return;
            if (_deletedSinceStart == null) _deletedSinceStart = new HashSet<long>();
            _deletedSinceStart.Add(id);
        }

        internal void RecordAdded(long id, bool addedToLiveIndex)
        {
            if (!IsComplete || !addedToLiveIndex) return;
            if (_deletedSinceStart != null && _deletedSinceStart.Remove(id)) return;
            if (_addedSinceStart == null) _addedSinceStart = new HashSet<long>();
            _addedSinceStart.Add(id);
        }

        internal void MarkOverflowed(int elementCount, int limit)
        {
            IsComplete = false;
            _overflowCount = elementCount;
            _addedSinceStart = null;
            _deletedSinceStart = null;
        }

        public void MarkInvalidated()
        {
            IsComplete = false;
            _addedSinceStart = null;
            _deletedSinceStart = null;
        }

        public bool ExistedBeforeOperation(long id)
        {
            if (!IsComplete) return false;
            if (_deletedSinceStart != null && _deletedSinceStart.Contains(id)) return true;
            return _index.ContainsLive(id) && (_addedSinceStart == null || !_addedSinceStart.Contains(id));
        }
    }

    /// <summary>
    /// Tracks net element additions and deletions committed inside one transaction group so a clean
    /// rollback can invert the live <see cref="FailureElementIndex"/> in O(m) without rescanning the model.
    /// </summary>
    public sealed class ElementIndexGroupDelta
    {
        public HashSet<long> Added { get; } = new HashSet<long>();
        public HashSet<long> Deleted { get; } = new HashSet<long>();
        public bool Invalidated { get; private set; }

        public void RecordDeleted(long id, bool existedInLive)
        {
            if (Invalidated || !existedInLive) return;
            if (Added.Remove(id)) return;
            Deleted.Add(id);
        }

        public void RecordAdded(long id, bool addedToLive)
        {
            if (Invalidated || !addedToLive) return;
            if (Deleted.Remove(id)) return;
            Added.Add(id);
        }

        public void MarkInvalidated()
        {
            Invalidated = true;
            Added.Clear();
            Deleted.Clear();
        }

        public void MergeChild(ElementIndexGroupDelta child)
        {
            if (child == null || Invalidated) return;
            if (child.Invalidated)
            {
                MarkInvalidated();
                return;
            }
            foreach (var id in child.Deleted) RecordDeleted(id, true);
            foreach (var id in child.Added) RecordAdded(id, true);
        }
    }
}
