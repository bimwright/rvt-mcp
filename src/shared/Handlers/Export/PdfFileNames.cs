#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Revit-free rules for one-PDF-per-view file names. Revit's own default leaves out the sheet number, so sheets that
    /// share a name overwrite each other without a word. Here every view gets its own name: "A302 - Building Sections"
    /// for a sheet, "FloorPlan - Level 1" for a view, with the id added when two would still be the same.
    /// </summary>
    public static class PdfFileNames
    {
        /// <summary>Longest name without the extension; leaves room for the folder within Windows' 260 characters.</summary>
        public const int MaxLength = 120;

        public sealed class Item
        {
            public long Id;
            /// <summary>The sheet number, or the view type of a view that is not a sheet.</summary>
            public string? Prefix;
            public string? Name;
        }

        /// <summary>
        /// One name (no extension) per item, in the same order, never two alike (ignoring case). A single item takes
        /// <paramref name="baseName"/> as it is; with several it goes in front of each name.
        /// </summary>
        public static IReadOnlyList<string> Plan(IReadOnlyList<Item> items, string? baseName)
        {
            var given = string.IsNullOrWhiteSpace(baseName) ? null : StripPdf(baseName!.Trim());
            var names = items.Select(item =>
            {
                if (given != null && items.Count == 1) return Clean(given, item.Id);
                var parts = new[] { given, item.Prefix, item.Name }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim());
                return Clean(string.Join(" - ", parts), item.Id);
            }).ToList();

            var shared = new HashSet<string>(names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(names.Where(n => !shared.Contains(n)), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Count; i++)
            {
                if (!shared.Contains(names[i])) continue;
                var root = names[i] + " (" + items[i].Id + ")";
                var candidate = root;
                for (int n = 2; !used.Add(candidate); n++) candidate = root + " " + n;
                names[i] = candidate;
            }
            return names;
        }

        /// <summary>file_name with or without ".pdf" names the same file; Revit adds the extension itself.</summary>
        public static string StripPdf(string name)
            => name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name.Substring(0, name.Length - 4) : name;

        /// <summary>
        /// What to add to a failed export's error when the file that was there before is still there unchanged:
        /// that it is the older version, and why it could not be replaced when that can be told. Empty otherwise.
        /// </summary>
        public static string OlderFileNote(string path, DateTime? writtenBefore)
        {
            try
            {
                if (writtenBefore == null || !File.Exists(path) || File.GetLastWriteTimeUtc(path) != writtenBefore.Value) return "";
            }
            catch (Exception) { return ""; }

            const string older = " The PDF in the folder is the older version, not this export.";
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return older;
            }
            catch (UnauthorizedAccessException) { return older + " It is read-only or this user may not change it."; }
            catch (IOException) { return older + " It is open in another program; close it there and export again."; }
            catch (Exception) { return older; }
        }

        private static string Clean(string name, long id)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var text = new StringBuilder(name.Length);
            foreach (var c in name) text.Append(Array.IndexOf(invalid, c) >= 0 || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '-' : c);
            var clean = text.ToString();
            if (clean.Length > MaxLength) clean = clean.Substring(0, MaxLength);
            // Windows drops trailing dots and spaces, which would make two names one file.
            clean = clean.Trim().TrimEnd('.', ' ');
            return clean.Length == 0 ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : clean;
        }
    }
}
