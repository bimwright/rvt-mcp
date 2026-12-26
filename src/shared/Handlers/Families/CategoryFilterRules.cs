using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// How a category filter picks categories: a category whose name equals the filter (ignoring case) wins; only
    /// when none does is the filter a substring. So "Columns" is the Columns category and not also Structural
    /// Columns, while "Column" still finds both.
    /// </summary>
    public static class CategoryFilterRules
    {
        public const string Exact = "exact";
        public const string Contains = "contains";
        public const string None = "none";

        public static List<string> Select(string filter, IEnumerable<string> categoryNames, out string matchedBy)
        {
            var f = (filter ?? "").Trim();
            var names = (categoryNames ?? Enumerable.Empty<string>())
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            var exact = names.Where(n => string.Equals(n, f, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0) { matchedBy = Exact; return exact; }
            var contains = names.Where(n => n.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            matchedBy = contains.Count > 0 ? Contains : None;
            return contains;
        }
    }
}
