using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    // API-free statistics for workflow_model_audit, shared with unit tests. Every element is counted;
    // the limit only bounds how many categories are listed.
    public static class CategoryCountSummary
    {
        public static JObject Summarize(IEnumerable<string> categoryNames, int limit, out bool truncated)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var total = 0;
            foreach (var name in categoryNames)
            {
                total++;
                var category = string.IsNullOrEmpty(name) ? "Uncategorized" : name;
                counts[category] = counts.TryGetValue(category, out var count) ? count + 1 : 1;
            }

            truncated = counts.Count > limit;
            var listed = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Take(limit)
                .Select(kv => new JObject { ["category"] = kv.Key, ["count"] = kv.Value });
            return new JObject
            {
                ["elements_counted"] = total,
                ["category_count"] = counts.Count,
                ["truncated"] = truncated,
                ["categories"] = new JArray(listed)
            };
        }
    }
}
