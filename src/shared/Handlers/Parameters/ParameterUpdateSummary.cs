using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Plugin.Handlers
{
    // API-free failure text for the parameter writers, shared with unit tests.
    public static class ParameterUpdateSummary
    {
        public static string NoneUpdated(string noun, int requested, IReadOnlyCollection<string> errors)
        {
            var reasons = errors.Take(3).ToList();
            var more = errors.Count > reasons.Count ? $" (+{errors.Count - reasons.Count} more)" : string.Empty;
            var detail = reasons.Count == 0 ? "no reason was recorded." : string.Join("; ", reasons) + more;
            return $"No {noun} was updated ({requested} requested): {detail}";
        }
    }
}
