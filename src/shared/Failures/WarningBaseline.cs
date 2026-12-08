using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Failures
{
    // The model's warnings before an MCP write: definition id with failing and additional element ids.
    // At commit Revit posts an existing warning again when the write touches one of its elements (a duplicate
    // Mark shared with other elements, for example). That warning was not caused by the write. Pure: the scope
    // fills it from Document.GetWarnings(). A partial baseline matches fewer warnings, never more.
    public sealed class WarningBaseline
    {
        public const int MaxWarnings = 20000;

        private readonly Dictionary<string, List<HashSet<long>>> _byDefinition =
            new Dictionary<string, List<HashSet<long>>>(StringComparer.OrdinalIgnoreCase);

        public int Count { get; private set; }

        public void Add(string definitionId, IEnumerable<long> elementIds)
        {
            var key = Normalize(definitionId);
            if (key == null || Count >= MaxWarnings) return;
            if (!_byDefinition.TryGetValue(key, out var sets)) _byDefinition[key] = sets = new List<HashSet<long>>();
            sets.Add(new HashSet<long>(elementIds ?? Enumerable.Empty<long>()));
            Count++;
        }

        // Same definition, with the same elements or a subset of them: a duplicate Mark on A, B and C is posted
        // again for B and C once A changes. A warning without elements matches only one that had none either.
        public bool Contains(string definitionId, IEnumerable<long> elementIds)
        {
            var key = Normalize(definitionId);
            if (key == null || !_byDefinition.TryGetValue(key, out var sets)) return false;
            var ids = new HashSet<long>(elementIds ?? Enumerable.Empty<long>());
            return ids.Count == 0 ? sets.Any(s => s.Count == 0) : sets.Any(s => s.Count > 0 && ids.IsSubsetOf(s));
        }

        // Marks complete warnings found in the baseline. Errors and incomplete or truncated messages are never
        // marked, so they still follow the warning policy.
        public void MarkPreExisting(IEnumerable<FailureMessage> messages)
        {
            foreach (var message in messages ?? Enumerable.Empty<FailureMessage>())
            {
                if (message == null || message.Severity != "Warning" || !message.Complete || message.TextTruncated) continue;
                if (Contains(message.DefinitionId, message.FailingElementIds.Concat(message.AdditionalElementIds)))
                    message.PreExisting = true;
            }
        }

        private static string Normalize(string definitionId)
        {
            if (string.IsNullOrWhiteSpace(definitionId)) return null;
            var trimmed = definitionId.Trim();
            return Guid.TryParse(trimmed, out var guid) ? guid.ToString() : trimmed;
        }
    }
}
