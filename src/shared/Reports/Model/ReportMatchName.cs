using System;
using System.IO;

namespace RvtMcp.Plugin.Reports.Model
{
    /// <summary>
    /// The model name an imported report is matched by (BW-REPORT-001 RC-MAT-01). Host-free: the Revit side passes in
    /// the document's kind, title and central path.
    /// </summary>
    public static class ReportMatchName
    {
        private static readonly string[] Extensions =
            { ".rvt", ".rfa", ".rte", ".dwg", ".nwd", ".nwf", ".nwc", ".ipt", ".iam", ".idw" };

        /// <summary>
        /// The central file's name for a central model or its local copy (a local copy is named
        /// <c>Model_&lt;user&gt;</c>, different on every machine), otherwise the title. Null when there is neither.
        /// </summary>
        public static string ForDocument(string kind, string title, string centralPath)
        {
            if (string.Equals(kind, ReportDocumentKinds.Central, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(centralPath))
            {
                var name = FileName(centralPath);
                if (!string.IsNullOrEmpty(Normalize(name))) return Normalize(name);
            }
            var normalized = Normalize(title);
            return string.IsNullOrEmpty(normalized) ? null : normalized;
        }

        /// <summary>Trims the name and removes one known model-file extension (a title can carry it).</summary>
        public static string Normalize(string name)
        {
            if (name == null) return null;
            var trimmed = name.Trim();
            foreach (var extension in Extensions)
                if (trimmed.Length > extension.Length && trimmed.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    return trimmed.Substring(0, trimmed.Length - extension.Length).TrimEnd();
            return trimmed;
        }

        /// <summary>True when both names are present and equal after <see cref="Normalize"/>, ignoring case.</summary>
        public static bool Same(string a, string b)
        {
            var left = Normalize(a);
            var right = Normalize(b);
            return !string.IsNullOrEmpty(left) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        // Central paths can be local, UNC or Revit Server ("RSN://server/folder/Model.rvt") paths.
        // Reject degenerate root/drive/host-only paths ("C:\", "\\server\", "RSN://server/") so ForDocument falls back to title.
        private static string FileName(string path)
        {
            var trimmed = path.Trim().TrimEnd('/', '\\');
            if (trimmed.Length == 0) return "";
            if (trimmed.StartsWith("\\\\", StringComparison.Ordinal))
            {
                var rest = trimmed.Substring(2);
                if (rest.IndexOfAny(new[] { '/', '\\' }) < 0) return "";
            }
            var scheme = trimmed.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0)
            {
                var rest = trimmed.Substring(scheme + 3);
                if (rest.IndexOfAny(new[] { '/', '\\' }) < 0) return "";
            }
            var slash = trimmed.LastIndexOfAny(new[] { '/', '\\' });
            var name = slash < 0 ? trimmed : trimmed.Substring(slash + 1);
            return name.IndexOf(':') >= 0 ? "" : name;
        }
    }
}
