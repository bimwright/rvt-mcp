using System;
using System.Collections.Generic;
using System.IO;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Resolves Revit ImageExport output paths. Revit appends view metadata to the requested basename.
    /// </summary>
    public static class CaptureOutputResolver
    {
        /// <summary>
        /// The files an export to <paramref name="requestedPath"/> could be mistaken for (the exact name and the
        /// Revit-suffixed names), with their write times. Take it before ExportImage and pass it to
        /// <see cref="FindActualOutput"/>.
        /// </summary>
        public static Dictionary<string, DateTime> Snapshot(string requestedPath, string format)
        {
            var result = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in Candidates(requestedPath, format))
            {
                try
                {
                    result[candidate] = File.GetLastWriteTimeUtc(candidate);
                }
                catch
                {
                    // Ignore unreadable legacy files in captures/.
                }
            }
            return result;
        }

        /// <summary>
        /// The newest matching file this export wrote: one that is not in <paramref name="before"/>, or whose write
        /// time changed since. A file left by an earlier call is never returned, so an export that wrote nothing
        /// cannot pass off an old image as this call's result.
        /// </summary>
        public static string FindActualOutput(string requestedPath, string format, IReadOnlyDictionary<string, DateTime> before)
        {
            string best = null;
            var bestTime = DateTime.MinValue;
            foreach (var candidate in Candidates(requestedPath, format))
            {
                DateTime writeTime;
                try
                {
                    writeTime = File.GetLastWriteTimeUtc(candidate);
                }
                catch
                {
                    // Ignore unreadable legacy files in captures/.
                    continue;
                }
                if (before != null && before.TryGetValue(candidate, out var earlier) && earlier == writeTime)
                    continue;
                if (best == null || writeTime >= bestTime)
                {
                    bestTime = writeTime;
                    best = candidate;
                }
            }
            return best;
        }

        private static IEnumerable<string> Candidates(string requestedPath, string format)
        {
            if (string.IsNullOrWhiteSpace(requestedPath))
                yield break;

            string directory;
            string baseName;
            string extension;
            IEnumerable<string> files;
            try
            {
                directory = Path.GetDirectoryName(requestedPath);
                if (string.IsNullOrWhiteSpace(directory))
                    yield break;

                directory = Path.GetFullPath(directory);
                if (!Directory.Exists(directory))
                    yield break;

                baseName = Path.GetFileNameWithoutExtension(requestedPath);
                if (string.IsNullOrEmpty(baseName))
                    yield break;

                if (string.IsNullOrWhiteSpace(format))
                    yield break;

                var normalizedFormat = format.Trim().ToLowerInvariant();
                extension = normalizedFormat == "jpeg" ? "jpg" : normalizedFormat;
                files = Directory.GetFiles(directory, baseName + "*." + extension);
            }
            catch
            {
                yield break;
            }

            foreach (var candidate in files)
            {
                if (IsRevitExportMatch(Path.GetFileName(candidate), baseName, extension))
                    yield return candidate;
            }
        }

        public static bool IsRevitExportMatch(string fileName, string baseName, string extension)
        {
            if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(baseName) || string.IsNullOrEmpty(extension))
                return false;

            if (fileName.Equals(baseName + "." + extension, StringComparison.OrdinalIgnoreCase))
                return true;

            var prefix = baseName + " ";
            return fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && fileName.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase);
        }
    }
}
