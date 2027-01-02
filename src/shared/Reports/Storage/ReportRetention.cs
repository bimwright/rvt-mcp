using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace RvtMcp.Plugin.Reports.Storage
{
    public static class ReportRetention
    {
        public const long DefaultMediaQuotaBytes = RvtMcpConfig.DefaultReportMediaMaxMb * 1024L * 1024L;
        public const long DefaultTempQuotaBytes = 50L * 1024 * 1024;
        public static readonly TimeSpan DefaultTempTtl = TimeSpan.FromDays(7);
        public static readonly TimeSpan OrphanGraceWindow = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan DefaultBackgroundCleanupInterval = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Lock-free throttle gate for background media quota sweeps during long-running Revit sessions
        /// (BW-REPORT-002 P2-03). Atomically stamps <paramref name="utcNow"/> when eligible.
        /// </summary>
        public static bool ShouldRunThrottledCleanup(ref long lastRunUtcTicks, DateTime utcNow, TimeSpan? interval = null)
        {
            var minIntervalTicks = (interval ?? DefaultBackgroundCleanupInterval).Ticks;
            if (minIntervalTicks < 0) minIntervalTicks = 0;
            var nowTicks = utcNow.ToUniversalTime().Ticks;

            while (true)
            {
                var previous = Volatile.Read(ref lastRunUtcTicks);
                if (previous > 0 && nowTicks - previous < minIntervalTicks)
                    return false;
                if (Interlocked.CompareExchange(ref lastRunUtcTicks, nowTicks, previous) == previous)
                    return true;
            }
        }

        public static int Cleanup(
            string directory,
            TimeSpan retention,
            DateTime utcNow,
            Action<string> log,
            long mediaQuotaBytes = DefaultMediaQuotaBytes,
            TimeSpan? tempTtl = null,
            long tempQuotaBytes = DefaultTempQuotaBytes)
        {
            if (LogRetentionPolicy.KeepAll) return 0; // BIMWRIGHT_KEEP_ALL_LOGS keeps every report and media artifact
            if (string.IsNullOrWhiteSpace(directory)) return 0;

            var dataRoot = ReportMediaStore.DataRootFromReportsDirectory(directory);
            var mediaRoot = Path.Combine(dataRoot, "report-media");
            var tempRoot = Path.Combine(mediaRoot, "temp");
            var stagingRoot = Path.Combine(mediaRoot, "staging");
            var plansRoot = Path.Combine(dataRoot, "report-plans");

            // P1-04: fail closed if dataRoot itself or any ancestor is a reparse point / junction.
            if (ReportMediaStore.IsReparsePoint(dataRoot)
                || ExportPathPolicy.ValidateNoAdsOrReparsePoint(dataRoot, "dataRoot") != null)
            {
                log?.Invoke("Cannot clean report directories under " + dataRoot + ": path or ancestor is a reparse point.");
                return 0;
            }

            var deleted = 0;
            var nowUtc = utcNow.ToUniversalTime();
            var cutoff = nowUtc.Subtract(retention);
            var graceCutoff = nowUtc.Subtract(OrphanGraceWindow);
            var liveLocalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reportsEnumerated = false;

            // 1. Clean expired top-level reports\*.json and *.tmp, and collect live local report IDs.
            if (File.Exists(directory))
            {
                log?.Invoke("Cannot clean report directory " + directory + ": path is a file.");
            }
            else if (ReportMediaStore.IsReparsePoint(directory))
            {
                log?.Invoke("Cannot clean report directory " + directory + ": path is a reparse point.");
            }
            else
            {
                try
                {
                    var files = Directory.GetFiles(directory);
                    reportsEnumerated = true;
                    foreach (var path in files)
                    {
                        var extension = Path.GetExtension(path);
                        var isJson = string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase);
                        var isTmp = string.Equals(extension, ".tmp", StringComparison.OrdinalIgnoreCase);
                        if (!isJson && !isTmp) continue;

                        try
                        {
                            if (File.GetLastWriteTimeUtc(path) < cutoff)
                            {
                                if (isJson)
                                {
                                    if (ReportStoreLock.TryAcquire(dataRoot, ReportStoreLock.DefaultTimeout, out var storeLock))
                                    {
                                        using (storeLock)
                                        {
                                            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) < cutoff)
                                            {
                                                File.Delete(path);
                                                deleted++;
                                                continue;
                                            }
                                        }
                                    }
                                    else
                                    {
                                        log?.Invoke("Cannot clean report file " + path + ": report store lock busy.");
                                    }
                                }
                                else
                                {
                                    File.Delete(path);
                                    deleted++;
                                    continue;
                                }
                            }
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                        {
                            log?.Invoke("Cannot clean report file " + path + ": " + ex.Message);
                        }

                        if (isJson && TryExtractReportIdFromFileName(Path.GetFileName(path), out var reportId))
                        {
                            liveLocalIds.Add(reportId);
                        }
                    }
                }
                catch (DirectoryNotFoundException)
                {
                    // Directory genuinely does not exist (File.Exists and reparse point were already ruled out).
                    reportsEnumerated = true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    log?.Invoke("Cannot clean report directory " + directory + ": " + ex.Message);
                }
            }

            // P1-04: check mediaRoot ONCE up front; if it is a reparse point, skip ALL sweeps under mediaRoot
            // (active media, staging, AND temp media) so a junction at report-media\ can never be traversed.
            var mediaRootIsReparse = ReportMediaStore.IsReparsePoint(mediaRoot);
            if (mediaRootIsReparse)
                log?.Invoke("Cannot clean report-media directory " + mediaRoot + ": path is a reparse point.");

            if (!reportsEnumerated)
            {
                // Fail closed: never sweep active media, plans, or temp media against an incomplete liveLocalIds set.
                if (!mediaRootIsReparse)
                    deleted += SweepStagingOrphans(stagingRoot, graceCutoff, log);
                return deleted;
            }

            // 2. Sweep orphan active media directories, stale staging directories, and orphan sidecar plans (> 5-min grace).
            if (!mediaRootIsReparse)
            {
                deleted += SweepActiveMediaOrphansAndQuota(dataRoot, directory, mediaRoot, liveLocalIds, graceCutoff, mediaQuotaBytes, log);
                deleted += SweepStagingOrphans(stagingRoot, graceCutoff, log);
                // 3. Sweep temp media (7-day TTL, orphan cleanup, 50 MiB FIFO cap, empty subdirs).
                deleted += SweepTempMedia(dataRoot, directory, tempRoot, liveLocalIds, graceCutoff, nowUtc.Subtract(tempTtl ?? DefaultTempTtl), tempQuotaBytes, log);
            }

            if (!ReportMediaStore.IsReparsePoint(plansRoot))
                deleted += SweepPlanOrphans(dataRoot, directory, plansRoot, liveLocalIds, graceCutoff, log);
            else
                log?.Invoke("Cannot clean report-plans directory " + plansRoot + ": path is a reparse point.");

            return deleted;
        }

        private static int SweepActiveMediaOrphansAndQuota(
            string dataRoot,
            string reportsDir,
            string mediaRoot,
            HashSet<string> liveLocalIds,
            DateTime graceCutoff,
            long mediaQuotaBytes,
            Action<string> log)
        {
            var deleted = 0;
            if (!Directory.Exists(mediaRoot) || ReportMediaStore.IsReparsePoint(mediaRoot)) return 0;

            var activeDirs = new List<ReportMediaStore.MediaDirectoryInspection>();
            long totalActiveBytes = 0;

            try
            {
                foreach (var dir in Directory.GetDirectories(mediaRoot))
                {
                    var name = Path.GetFileName(dir);
                    if (string.Equals(name, "temp", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "staging", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var info = ReportMediaStore.InspectDirectorySafe(dir);
                    var isValidId = ReportMediaStore.IsValidReportId(name);
                    var isOrphan = !isValidId || !liveLocalIds.Contains(name);
                    if (isOrphan)
                    {
                        if (info.EffectiveWriteUtc < graceCutoff)
                        {
                            if (TryDeleteDirectoryLocked(dataRoot, reportsDir, dir, isValidId ? name : null, log))
                                deleted++;
                        }
                        continue;
                    }

                    if (info.IsReparsePoint)
                        continue;

                    activeDirs.Add(info);
                    totalActiveBytes += info.TotalBytes;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                log?.Invoke("Cannot scan report-media directory " + mediaRoot + ": " + ex.Message);
                return deleted;
            }

            if (mediaQuotaBytes >= 0 && totalActiveBytes > mediaQuotaBytes)
            {
                // FIFO: delete oldest <report_id> media directories (skipping dirs younger than 5 min)
                // while preserving the report JSON files (RV-PRF-03).
                var candidates = activeDirs
                    .Where(d => d.EffectiveWriteUtc < graceCutoff)
                    .OrderBy(d => d.EffectiveWriteUtc)
                    .ThenBy(d => d.Name, StringComparer.Ordinal)
                    .ToList();

                for (var i = 0; i < candidates.Count && totalActiveBytes > mediaQuotaBytes; i++)
                {
                    var candidate = candidates[i];
                    if (TryDeleteDirectoryLocked(dataRoot, reportsDir, candidate.Path, orphanCheckReportId: null, log))
                    {
                        totalActiveBytes -= candidate.TotalBytes;
                        deleted++;
                    }
                }
            }

            return deleted;
        }

        private static int SweepStagingOrphans(string stagingRoot, DateTime graceCutoff, Action<string> log)
        {
            var deleted = 0;
            if (!Directory.Exists(stagingRoot) || ReportMediaStore.IsReparsePoint(stagingRoot)) return 0;

            try
            {
                foreach (var dir in Directory.GetDirectories(stagingRoot))
                {
                    var info = ReportMediaStore.InspectDirectorySafe(dir);
                    if (info.EffectiveWriteUtc < graceCutoff && ReportMediaStore.TryDeleteDirectorySafe(dir, log))
                        deleted++;
                }

                foreach (var file in Directory.GetFiles(stagingRoot))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < graceCutoff)
                        {
                            File.Delete(file);
                            deleted++;
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        log?.Invoke("Cannot clean staged media file " + file + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                log?.Invoke("Cannot clean report-media staging directory " + stagingRoot + ": " + ex.Message);
            }

            return deleted;
        }

        private static int SweepPlanOrphans(string dataRoot, string reportsDir, string plansRoot, HashSet<string> liveLocalIds, DateTime graceCutoff, Action<string> log)
        {
            var deleted = 0;
            if (!Directory.Exists(plansRoot) || ReportMediaStore.IsReparsePoint(plansRoot)) return 0;

            try
            {
                foreach (var file in Directory.GetFiles(plansRoot))
                {
                    var ext = Path.GetExtension(file);
                    if (!string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".tmp", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var stem = Path.GetFileNameWithoutExtension(file);
                    var isValidId = string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase)
                        && ReportMediaStore.IsValidReportId(stem);
                    var isLive = isValidId && liveLocalIds.Contains(stem);
                    if (isLive) continue;

                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < graceCutoff)
                        {
                            if (ReportStoreLock.TryAcquire(dataRoot, ReportStoreLock.DefaultTimeout, out var storeLock))
                            {
                                using (storeLock)
                                {
                                    if (isValidId && HasLiveReportFile(reportsDir, stem))
                                        continue;
                                    if (File.Exists(file))
                                    {
                                        File.Delete(file);
                                        deleted++;
                                    }
                                }
                            }
                            else
                            {
                                log?.Invoke("Cannot clean orphan report plan " + file + ": report store lock busy.");
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        log?.Invoke("Cannot clean orphan report plan " + file + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                log?.Invoke("Cannot clean report-plans directory " + plansRoot + ": " + ex.Message);
            }

            return deleted;
        }

        private static int SweepTempMedia(
            string dataRoot,
            string reportsDir,
            string tempRoot,
            HashSet<string> liveLocalIds,
            DateTime graceCutoff,
            DateTime tempCutoff,
            long tempQuotaBytes,
            Action<string> log)
        {
            var deleted = 0;
            if (!Directory.Exists(tempRoot) || ReportMediaStore.IsReparsePoint(tempRoot)) return 0;

            var remainingFiles = new List<FileEntry>();
            var protectedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalTempBytes = 0;

            try
            {
                foreach (var dir in Directory.GetDirectories(tempRoot))
                {
                    var name = Path.GetFileName(dir);
                    var isReparse = ReportMediaStore.IsReparsePoint(dir);
                    var isValidId = ReportMediaStore.IsValidReportId(name);
                    var isOrphan = !isValidId || !liveLocalIds.Contains(name);
                    if (isOrphan)
                    {
                        var info = ReportMediaStore.InspectDirectorySafe(dir);
                        if (info.EffectiveWriteUtc < graceCutoff)
                        {
                            if (TryDeleteDirectoryLocked(dataRoot, reportsDir, dir, isValidId ? name : null, log))
                                deleted++;
                        }
                        else
                        {
                            protectedDirs.Add(dir);
                        }
                        continue;
                    }

                    if (isReparse)
                        continue;

                    try
                    {
                        foreach (var file in Directory.GetFiles(dir))
                        {
                            try
                            {
                                if (ReportMediaStore.IsReparsePoint(file))
                                    continue;
                                var fi = new FileInfo(file);
                                if (!fi.Exists) continue;
                                if (fi.LastWriteTimeUtc < tempCutoff)
                                {
                                    fi.Delete();
                                    deleted++;
                                }
                                else
                                {
                                    totalTempBytes += fi.Length;
                                    if (fi.LastWriteTimeUtc < graceCutoff)
                                        remainingFiles.Add(new FileEntry(fi.FullName, fi.LastWriteTimeUtc, fi.Length));
                                }
                            }
                            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                            {
                                log?.Invoke("Cannot clean temp media file " + file + ": " + ex.Message);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        log?.Invoke("Cannot scan temp media subdirectory " + dir + ": " + ex.Message);
                    }
                }

                foreach (var file in Directory.GetFiles(tempRoot))
                {
                    try
                    {
                        if (ReportMediaStore.IsReparsePoint(file))
                            continue;
                        var fi = new FileInfo(file);
                        if (!fi.Exists) continue;
                        if (fi.LastWriteTimeUtc < tempCutoff)
                        {
                            fi.Delete();
                            deleted++;
                        }
                        else
                        {
                            totalTempBytes += fi.Length;
                            if (fi.LastWriteTimeUtc < graceCutoff)
                                remainingFiles.Add(new FileEntry(fi.FullName, fi.LastWriteTimeUtc, fi.Length));
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        log?.Invoke("Cannot clean temp media file " + file + ": " + ex.Message);
                    }
                }

                if (tempQuotaBytes >= 0 && totalTempBytes > tempQuotaBytes)
                {
                    remainingFiles.Sort((a, b) =>
                    {
                        var cmp = a.LastWriteUtc.CompareTo(b.LastWriteUtc);
                        return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
                    });

                    for (var i = 0; i < remainingFiles.Count && totalTempBytes > tempQuotaBytes; i++)
                    {
                        var entry = remainingFiles[i];
                        try
                        {
                            if (File.Exists(entry.Path))
                            {
                                File.Delete(entry.Path);
                                totalTempBytes -= entry.Length;
                                deleted++;
                            }
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                        {
                            log?.Invoke("Cannot prune temp media file " + entry.Path + ": " + ex.Message);
                        }
                    }
                }

                // Clean up empty subdirectories under report-media\temp\ (skipping reparse points and fresh grace-protected dirs).
                foreach (var dir in Directory.GetDirectories(tempRoot))
                {
                    if (protectedDirs.Contains(dir) || ReportMediaStore.IsReparsePoint(dir))
                        continue;
                    try
                    {
                        if (Directory.GetFileSystemEntries(dir).Length == 0)
                            Directory.Delete(dir, recursive: false);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                log?.Invoke("Cannot clean report-media temp directory " + tempRoot + ": " + ex.Message);
            }

            return deleted;
        }

        private static bool TryDeleteDirectoryLocked(
            string dataRoot,
            string reportsDir,
            string dir,
            string orphanCheckReportId,
            Action<string> log)
        {
            if (!ReportStoreLock.TryAcquire(dataRoot, ReportStoreLock.DefaultTimeout, out var storeLock))
            {
                log?.Invoke("Cannot clean report media directory " + dir + ": report store lock busy.");
                return false;
            }

            using (storeLock)
            {
                if (!string.IsNullOrEmpty(orphanCheckReportId) && HasLiveReportFile(reportsDir, orphanCheckReportId))
                    return false;
                return ReportMediaStore.TryDeleteDirectorySafe(dir, log);
            }
        }

        private static bool HasLiveReportFile(string reportsDir, string reportId)
        {
            if (string.IsNullOrWhiteSpace(reportsDir) || !ReportMediaStore.IsValidReportId(reportId))
                return false;
            try
            {
                return Directory.Exists(reportsDir)
                    && Directory.GetFiles(reportsDir, "*-" + reportId.ToLowerInvariant() + ".json").Length > 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                // Fail closed: if we cannot verify the report is gone, do not delete its sidecar directory.
                return true;
            }
        }

        private static bool TryExtractReportIdFromFileName(string fileName, out string reportId)
        {
            reportId = null;
            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return false;
            var stem = fileName.Substring(0, fileName.Length - 5);
            var dash = stem.LastIndexOf('-');
            if (dash < 0 || stem.Length - dash - 1 != 32)
                return false;
            var candidate = stem.Substring(dash + 1);
            if (!ReportMediaStore.IsValidReportId(candidate))
                return false;
            reportId = candidate.ToLowerInvariant();
            return true;
        }

        private sealed class FileEntry
        {
            public FileEntry(string path, DateTime lastWriteUtc, long length)
            {
                Path = path;
                LastWriteUtc = lastWriteUtc;
                Length = length;
            }

            public string Path { get; }
            public DateTime LastWriteUtc { get; }
            public long Length { get; }
        }
    }
}
