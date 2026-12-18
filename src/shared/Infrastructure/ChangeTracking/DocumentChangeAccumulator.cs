using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>Net element membership for committed events in one MCP call, not a parameter diff.</summary>
    public sealed class DocumentChangeAccumulator
    {
        public const int IdLimit = 200;
        public const int TrackingLimit = 50000;
        private readonly Dictionary<long, string> _kinds = new Dictionary<long, string>();
        private readonly Dictionary<long, string> _categories = new Dictionary<long, string>();
        private readonly Dictionary<long, string> _uniqueIds = new Dictionary<long, string>();
        private readonly List<string> _transactions = new List<string>();
        private string _incomplete;
        private bool _namesTruncated;

        public void MarkIncomplete(string reason) { _incomplete = reason; }

        public void AddTransaction(string name)
        {
            if (_transactions.Count >= 20) { _namesTruncated = true; return; }
            name = BakeRedactor.RedactForBake(name ?? "");
            if (name.Length > 160) { name = name.Substring(0, 160); _namesTruncated = true; }
            _transactions.Add(name);
        }

        public void Observe(long id, string kind, string category = null, string uniqueId = null)
        {
            if (!_kinds.ContainsKey(id) && _kinds.Count >= TrackingLimit)
            {
                MarkIncomplete("Tracking limit exceeded; the final change set is unknown.");
                return;
            }
            _kinds.TryGetValue(id, out var previous);
            if (previous == "added" && kind == "deleted")
            {
                _kinds.Remove(id);
                _categories.Remove(id);
                _uniqueIds.Remove(id);
                return;
            }
            _kinds[id] = previous == "added" && kind == "modified" ? "added" : kind;
            if (category != null) _categories[id] = category;
            if (uniqueId != null) _uniqueIds[id] = uniqueId;
        }

        /// <summary>
        /// Observes each item in order and stops once the set is incomplete, so <paramref name="resolve"/> (which
        /// reads the host model) is not called for items whose result would be discarded (RC-PRF-04).
        /// </summary>
        public void ObserveAll<T>(IEnumerable<T> items, string kind, Func<T, ObservedElement> resolve)
        {
            if (items == null || IsIncomplete) return;
            foreach (var item in items)
            {
                var element = resolve(item);
                Observe(element.Id, kind, element.Category, element.UniqueId);
                if (IsIncomplete) return;
            }
        }

        public struct ObservedElement
        {
            public ObservedElement(long id, string category, string uniqueId) { Id = id; Category = category; UniqueId = uniqueId; }
            public long Id { get; }
            public string Category { get; }
            public string UniqueId { get; }
        }

        public sealed class ChangedElement
        {
            public long Id { get; set; }
            public string UniqueId { get; set; }
            public string Category { get; set; }
        }

        public bool IsIncomplete => _incomplete != null;
        /// <summary>True when any committed event touched this document, even if add/delete cancelled to a net-zero diff.</summary>
        public bool HasObservedActivity => _transactions.Count > 0 || _kinds.Count > 0 || _incomplete != null;

        public IEnumerable<ChangedElement> ReportElements(string kind)
        {
            if (IsIncomplete) return Array.Empty<ChangedElement>();
            return _kinds.Where(p => p.Value == kind).OrderBy(p => p.Key).Select(p => new ChangedElement
            {
                Id = p.Key,
                UniqueId = _uniqueIds.TryGetValue(p.Key, out var uniqueId) ? uniqueId : null,
                Category = _categories.TryGetValue(p.Key, out var category) ? category : null
            }).ToArray();
        }

        public JArray HistoryElements()
        {
            // Unobservable rollback invalidates the alleged final set, not just the public summary.
            if (_incomplete != null) return new JArray();
            return new JArray(_kinds.OrderBy(p => p.Key).Select(p => new JObject
            {
                ["elementId"] = p.Key, ["kind"] = p.Value,
                ["uniqueId"] = _uniqueIds.TryGetValue(p.Key, out var uniqueId) ? uniqueId : null,
                ["category"] = _categories.TryGetValue(p.Key, out var category) ? category : null
            }));
        }

        public JObject Snapshot(string document, bool includeNetZero = false)
        {
            if (_kinds.Count == 0 && _incomplete == null && !includeNetZero) return null;
            var result = new JObject
            {
                ["document"] = BakeRedactor.RedactForBake(document ?? ""),
                ["status"] = _incomplete != null ? "incomplete" : _kinds.Count == 0 ? "net_zero" : "complete",
                ["transactions"] = new JArray(_transactions),
                ["truncated"] = _namesTruncated
            };
            if (_incomplete != null) result["note"] = _incomplete;
            foreach (var kind in new[] { "added", "modified", "deleted" })
            {
                // After an unobservable group rollback, observed IDs are not evidence of final changes.
                var ids = _incomplete == null
                    ? _kinds.Where(p => p.Value == kind).Select(p => p.Key).OrderBy(x => x).ToArray()
                    : Array.Empty<long>();
                result[kind] = new JObject
                {
                    ["count"] = _incomplete == null ? new JValue(ids.Length) : JValue.CreateNull(),
                    ["ids"] = new JArray(ids.Take(IdLimit))
                };
                if (ids.Length > IdLimit) result["truncated"] = true;
            }
            var categories = new JObject();
            if (_incomplete == null)
            {
                foreach (var group in _kinds.Keys.GroupBy(id => _categories.TryGetValue(id, out var c) ? c : "unknown"))
                    categories[group.Key] = group.Count();
            }
            result["by_category"] = categories;
            return result;
        }
    }
}
