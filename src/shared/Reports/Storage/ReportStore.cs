using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Storage
{
    public sealed class ReportSaveResult
    {
        public string ReportId { get; set; }
        public bool Replaced { get; set; }
    }

    public sealed class ReportStore
    {
        private readonly string _directory;
        private readonly ReportMediaStore _mediaStore;
        private readonly Action<string> _log;
        private readonly object _gate = new object();
        private readonly object _importGate = new object();
        private readonly Dictionary<string, SavedReport> _tasks = new Dictionary<string, SavedReport>(StringComparer.Ordinal);
        private readonly HashSet<string> _loggedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CachedReport> _cache = new Dictionary<string, CachedReport>(StringComparer.OrdinalIgnoreCase);
        private int _parsedFiles;

        public static string DefaultDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp", "reports");

        public ReportStore(string directory = null, Action<string> log = null)
        {
            _directory = Path.GetFullPath(directory ?? DefaultDirectory);
            _mediaStore = new ReportMediaStore(ReportMediaStore.DataRootFromReportsDirectory(_directory));
            _log = log;
        }

        public string DataRoot => _mediaStore.DataRoot;
        public ReportMediaStore MediaStore => _mediaStore;

        public ReportSaveResult Save(AgentReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrEmpty(report.TaskId)) throw new ArgumentException("Task ID is required.", nameof(report));
            ValidateCallReferences(report.Changes?.Calls);
            using (ReportStoreLock.Acquire(DataRoot))
            {
                lock (_gate)
                {
                    if (!ReportMediaStore.IsSafeDirectoryChain(_directory, DataRoot))
                        throw new IOException("Refusing to write report through an unsafe directory chain: " + _directory);
                    Directory.CreateDirectory(_directory);
                    var now = DateTime.UtcNow;
                    var key = ReportSource.TaskKey(report.TaskId, report.Source?.ClientSession);
                    var replaced = _tasks.TryGetValue(key, out var saved);
                    if (replaced)
                    {
                        if (!string.IsNullOrWhiteSpace(report.ReportId)
                            && !string.Equals(saved.Id, report.ReportId, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException("Report task_id conflict with existing report_id; retry save.");
                        }
                    }
                    else
                    {
                        var id = ReportMediaStore.IsValidReportId(report.ReportId)
                            ? report.ReportId.ToLowerInvariant()
                            : Guid.NewGuid().ToString("N");
                        saved = new SavedReport { Id = id, CreatedUtc = ReportJson.FormatUtc(now),
                            Path = Path.Combine(_directory, now.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + "-" + id + ".json") };
                    }
                    report.ReportId = saved.Id;
                    report.CreatedUtc = saved.CreatedUtc;
                    report.UpdatedUtc = ReportJson.FormatUtc(now);
                    Write(saved.Path, report);
                    _cache.Remove(saved.Path);
                    _tasks[key] = saved;
                    return new ReportSaveResult { ReportId = saved.Id, Replaced = replaced };
                }
            }
        }

        /// <summary>
        /// Atomically synchronizes media commit, report JSON write, rollback on write failure, and
        /// post-save old-media cleanup under both the cross-process <see cref="ReportStoreLock"/> and
        /// in-process gate so concurrent <see cref="Delete"/> or retention cannot interleave or be
        /// resurrected (BW-REPORT-002 P1-01).
        /// </summary>
        public ReportSaveResult SaveWithMedia(
            AgentReport report,
            string expectedExistingReportId,
            Action<string> commitMedia = null,
            Action<string> rollbackMedia = null,
            Action<string> cleanupOldMedia = null)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrEmpty(report.TaskId)) throw new ArgumentException("Task ID is required.", nameof(report));
            ValidateCallReferences(report.Changes?.Calls);

            using (ReportStoreLock.Acquire(DataRoot))
            {
                lock (_gate)
                {
                    if (!ReportMediaStore.IsSafeDirectoryChain(_directory, DataRoot))
                        throw new IOException("Refusing to write report through an unsafe directory chain: " + _directory);

                    var key = ReportSource.TaskKey(report.TaskId, report.Source?.ClientSession);
                    var replaced = _tasks.TryGetValue(key, out var saved);
                    if (!string.IsNullOrWhiteSpace(expectedExistingReportId))
                    {
                        if (!replaced || !string.Equals(saved.Id, expectedExistingReportId, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(
                                "REPORT_DELETED_OR_CONFLICT: prior report was deleted or replaced during update; nothing was saved.");
                        }

                        if (!File.Exists(saved.Path))
                        {
                            _tasks.Remove(key);
                            _cache.Remove(saved.Path);
                            throw new InvalidOperationException(
                                "REPORT_DELETED_OR_CONFLICT: prior report file was deleted on disk during update; nothing was saved.");
                        }
                    }
                    else if (replaced)
                    {
                        if (!File.Exists(saved.Path))
                        {
                            _tasks.Remove(key);
                            _cache.Remove(saved.Path);
                            throw new InvalidOperationException(
                                "REPORT_DELETED_OR_CONFLICT: prior report file was deleted on disk during update; nothing was saved.");
                        }

                        if (!string.IsNullOrWhiteSpace(report.ReportId)
                            && !string.Equals(saved.Id, report.ReportId, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(
                                "REPORT_DELETED_OR_CONFLICT: prior report was deleted or replaced during update; nothing was saved.");
                        }
                    }

                    Directory.CreateDirectory(_directory);
                    var now = DateTime.UtcNow;
                    if (!replaced)
                    {
                        var id = ReportMediaStore.IsValidReportId(report.ReportId)
                            ? report.ReportId.ToLowerInvariant()
                            : Guid.NewGuid().ToString("N");
                        saved = new SavedReport
                        {
                            Id = id,
                            CreatedUtc = ReportJson.FormatUtc(now),
                            Path = Path.Combine(_directory, now.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + "-" + id + ".json")
                        };
                    }

                    var finalReportId = saved.Id;
                    report.ReportId = finalReportId;
                    report.CreatedUtc = saved.CreatedUtc;
                    report.UpdatedUtc = ReportJson.FormatUtc(now);

                    var mediaCommitted = false;
                    if (commitMedia != null)
                    {
                        commitMedia(finalReportId);
                        mediaCommitted = true;
                    }

                    try
                    {
                        Write(saved.Path, report);
                    }
                    catch
                    {
                        if (mediaCommitted && rollbackMedia != null)
                        {
                            try { rollbackMedia(finalReportId); }
                            catch (Exception ex) { _log?.Invoke("Cannot roll back report media after failed save: " + ex.Message); }
                        }
                        throw;
                    }

                    _cache.Remove(saved.Path);
                    _tasks[key] = saved;

                    if (cleanupOldMedia != null)
                    {
                        try { cleanupOldMedia(finalReportId); }
                        catch (Exception ex) { _log?.Invoke("Cannot clean replaced report media: " + ex.Message); }
                    }

                    return new ReportSaveResult { ReportId = finalReportId, Replaced = replaced };
                }
            }
        }

        private static void ValidateCallReferences(List<ReportCallReference> refs)
        {
            if (refs == null) return;
            if (refs.Count > 1024 || refs.Any(r => r == null || r.CallId?.Length != 32 || r.Session?.Length != 32
                || !Guid.TryParseExact(r.CallId, "N", out _) || !Guid.TryParseExact(r.Session, "N", out _)
                || string.IsNullOrEmpty(r.Tool) || r.Tool.Length > 160 || r.At == null || r.At.Length > 64
                // New writes use "o" (7 fractional digits); older saved reports may use a shorter
                // ISO-8601 form, so accept any round-trip parseable UTC timestamp on restore/resend.
                || !DateTime.TryParse(r.At, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _)
                || r.ModelKey != null && (r.ModelKey.Length != 64 || !r.ModelKey.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))))
                throw new ArgumentException("Invalid report call references.", "report");
            if (refs.GroupBy(r => r.CallId, StringComparer.Ordinal).Any(g => g.Count() > 100
                || g.Select(r => r.Session).Distinct(StringComparer.Ordinal).Count() != 1
                || g.Select(r => r.Tool).Distinct(StringComparer.Ordinal).Count() != 1
                || g.Select(r => r.At).Distinct(StringComparer.Ordinal).Count() != 1
                || g.Select(r => r.HistoryRequested).Distinct().Count() != 1))
                throw new ArgumentException("Invalid report call references.", "report");
            // (callId, modelKey) tuple identity: a null and an empty key stay distinct.
            var keys = new HashSet<(string, string)>(refs.Select(r => (r.CallId, r.ModelKey)));
            if (keys.Count != refs.Count) throw new ArgumentException("Duplicate report call references.", "report");
        }

        /// <summary>Imported reports keep at most this many files; an import past it deletes the oldest (RC-SHR-04).</summary>
        public const int MaxImported = 200;

        /// <summary>Where imported reports are kept. The agent's report tools never read it (RC-SEC-05).</summary>
        public string ImportedDirectory => Path.Combine(_directory, "imported");

        /// <summary>
        /// Stores a report read from a .bwreport file (BW-REPORT-001 RC-SHR-04). The file is named by the import time;
        /// the report keeps its own creation time. A report imported again (same source report) replaces the earlier
        /// copy and keeps its ID.
        /// </summary>
        public ReportSaveResult SaveImported(AgentReport report)
        {
            if (report?.Share?.SourceReportId == null) throw new ArgumentException("An imported report needs its source.", nameof(report));
            var directory = ImportedDirectory;
            Directory.CreateDirectory(directory);
            // Separate from _gate so importing/pruning off the UI thread never blocks local Save() on Revit's UI thread (RC-PRF-03).
            lock (_importGate)
            {
                var existing = Files(directory).Select(f => (File: f, Report: ReadCached(f)))
                    .FirstOrDefault(r => r.Report?.Share != null
                        && string.Equals(r.Report.Share.SourceReportId, report.Share.SourceReportId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.Report.Share.SourceProduct, report.Share.SourceProduct, StringComparison.Ordinal));
                var replaced = existing.Report != null;
                var reuseId = replaced && existing.Report.ReportId?.Length == 32 && Guid.TryParseExact(existing.Report.ReportId, "N", out _);
                report.ReportId = reuseId ? existing.Report.ReportId : Guid.NewGuid().ToString("N");
                // Always name by the current import time so a re-imported report stays in the newest 500 and newest 200 (RC-SHR-04).
                var path = Path.Combine(directory, DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)
                    + "-" + report.ReportId + ".json");
                Write(path, report);
                lock (_gate) _cache.Remove(path);
                if (replaced && !string.Equals(existing.File.FullName, path, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(existing.File.FullName); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        _log?.Invoke("Cannot remove previous imported report " + existing.File.FullName + ": " + ex.Message);
                    }
                    lock (_gate) _cache.Remove(existing.File.FullName);
                }
                PruneImported(directory, path);
                return new ReportSaveResult { ReportId = report.ReportId, Replaced = replaced };
            }
        }

        /// <summary>The file of an imported report, for the agent prompt; null for a local or unknown report.</summary>
        public string ImportedPath(string reportId)
        {
            if (reportId?.Length != 32 || !Guid.TryParseExact(reportId, "N", out _)) return null;
            var directory = ImportedDirectory;
            try
            {
                if (!Directory.Exists(directory)) return null;
                var paths = Directory.GetFiles(directory, "*-" + reportId + ".json");
                if (paths.Length == 0) return null;
                return paths.OrderByDescending(Path.GetFileName, StringComparer.Ordinal).First();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return null;
            }
        }

        private void PruneImported(string directory, string keep)
        {
            if (LogRetentionPolicy.KeepAll) return; // BIMWRIGHT_KEEP_ALL_LOGS keeps every report
            foreach (var old in Files(directory).Skip(MaxImported))
            {
                if (string.Equals(old.FullName, keep, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(old.FullName); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    _log?.Invoke("Cannot remove old imported report " + old.FullName + ": " + ex.Message);
                }
            }
        }

        private static void Write(string path, AgentReport report)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = new UTF8Encoding(false).GetBytes(ReportJson.Serialize(report));
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                        break;
                    }
                    catch (IOException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                    catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                }
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        // Newest first: file names start with the UTC time they were written.
        private static IEnumerable<FileInfo> Files(string directory)
        {
            var info = new DirectoryInfo(directory);
            return info.Exists ? info.GetFiles("*.json").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToArray() : new FileInfo[0];
        }

        public AgentReport LoadForTask(string taskId, string session = null)
        {
            lock (_gate)
            {
                // Only this store's process-lifetime map owns replacement; never match another process by task_id.
                if (!_tasks.TryGetValue(ReportSource.TaskKey(taskId, session), out var saved)) return null;
                string json;
                using (var stream = new FileStream(saved.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (!TryReadBoundedUtf8(stream, MaxReadBytes, out json))
                        throw new IOException("Prior report exceeds 8 MiB read cap: " + saved.Path);
                }
                if (!ReportJson.TryDeserialize(json, out var report, out var status)
                    || report.ReportId != saved.Id || report.TaskId != taskId || report.Source?.ClientSession != session)
                    throw new IOException("Cannot update prior report (" + status + "): " + saved.Path);
                return report;
            }
        }

        /// <summary>Report files larger than this are skipped without being read (same cap as the history lookup).</summary>
        internal const long MaxReadBytes = 8L * 1024 * 1024;

        /// <summary>Files opened and parsed by <see cref="LoadNewest"/> since this store was created (RC-PRF-01 test counter).</summary>
        internal int ParsedFileCount => Volatile.Read(ref _parsedFiles);

        /// <summary>
        /// The newest reports, newest file first. A file whose write time and length are unchanged since the last
        /// call is not read again: its parsed report is reused (RC-PRF-01). File reads hold no lock (RC-PRF-03).
        /// </summary>
        public List<AgentReport> LoadNewest(int max = 500)
        {
            var reports = new List<AgentReport>();
            if (max <= 0) return reports;
            FileInfo[] files;
            try
            {
                if (!Directory.Exists(_directory)) { lock (_gate) _cache.Clear(); return reports; }
                // Local and imported reports form one list; both kinds of file name start with a UTC time (RC-SHR-04).
                files = Files(_directory).Concat(Files(ImportedDirectory))
                    .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                    .Take(Math.Min(max, 500)).ToArray();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                _log?.Invoke("Cannot list reports: " + _directory + ": " + ex.Message);
                return reports;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                seen.Add(file.FullName);
                var report = ReadCached(file);
                if (report != null) reports.Add(report);
            }
            lock (_gate)
            {
                foreach (var stale in _cache.Keys.Where(k => !seen.Contains(k)).ToList()) _cache.Remove(stale);
            }
            return reports;
        }

        // A file whose write time and length are unchanged is not read again (RC-PRF-01); no lock is held while reading.
        private AgentReport ReadCached(FileInfo file)
        {
            var path = file.FullName;
            try
            {
                file.Refresh();
                if (!file.Exists) return null;
                var stamp = new FileStamp(file.LastWriteTimeUtc, file.Length);
                CachedReport cached;
                lock (_gate) _cache.TryGetValue(path, out cached);
                if (cached != null && cached.Stamp.Equals(stamp)) return cached.Report;
                AgentReport report = null;
                if (stamp.Length > MaxReadBytes) LogOnce(path, "Cannot load report (larger than 8 MiB): " + path);
                else
                {
                    string json = null;
                    var tooLarge = false;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.CanSeek && stream.Length > MaxReadBytes) tooLarge = true;
                        else
                        {
                            Interlocked.Increment(ref _parsedFiles);
                            if (!TryReadBoundedUtf8(stream, MaxReadBytes, out json)) tooLarge = true;
                        }
                    }
                    if (tooLarge) LogOnce(path, "Cannot load report (larger than 8 MiB): " + path);
                    else if (!ReportJson.TryDeserialize(json, out report, out var status))
                    {
                        report = null;
                        LogOnce(path, "Cannot load report (" + status + "): " + path);
                    }
                }
                // A file that failed to parse is remembered too, so it is not read again until it changes.
                lock (_gate) _cache[path] = new CachedReport { Stamp = stamp, Report = report };
                return report;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                lock (_gate) _cache.Remove(path);
                LogOnce(path, "Cannot load report: " + path + ": " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Loads one local report directly by its 32-character hexadecimal report ID from top-level
        /// <c>reports\*-&lt;reportId&gt;.json</c>. Never reads <c>reports\imported\</c> (RC-SEC-05).
        /// Respects <see cref="MaxReadBytes"/> (8 MiB) and <see cref="ReportJson.MaxDepth"/> (32).
        /// </summary>
        public AgentReport LoadById(string reportId)
        {
            if (reportId?.Length != 32 || !Guid.TryParseExact(reportId, "N", out var parsed)) return null;
            var normalized = parsed.ToString("N");
            string path;
            try
            {
                if (!Directory.Exists(_directory)) return null;
                var paths = Directory.GetFiles(_directory, "*-" + normalized + ".json");
                if (paths.Length == 0) return null;
                path = paths.OrderByDescending(Path.GetFileName, StringComparer.Ordinal).First();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                _log?.Invoke("Cannot locate report " + normalized + ": " + ex.Message);
                return null;
            }

            try
            {
                string json;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (!TryReadBoundedUtf8(stream, MaxReadBytes, out json))
                    {
                        LogOnce(path, "Cannot load report (larger than 8 MiB): " + path);
                        return null;
                    }
                }
                if (!ReportJson.TryDeserialize(json, out var report, out var status) || report == null)
                {
                    LogOnce(path, "Cannot load report (" + status + "): " + path);
                    return null;
                }
                if (!string.Equals(report.ReportId, normalized, StringComparison.OrdinalIgnoreCase) || report.Share != null)
                    return null;
                return report;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                LogOnce(path, "Cannot load report: " + path + ": " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// True when a local report file has this 32-character report ID. Imported reports do not count: the agent's
        /// <c>revit_show_report</c> uses this, and the agent's report tools never see imported reports (RC-SEC-05).
        /// </summary>
        public bool Exists(string reportId)
        {
            if (reportId?.Length != 32 || !Guid.TryParseExact(reportId, "N", out _)) return false;
            lock (_gate)
            {
                return Directory.Exists(_directory) && Directory.GetFiles(_directory, "*-" + reportId + ".json").Length > 0;
            }
        }

        /// <summary>
        /// Validates that a local report (and, when requested, its attachment or Lightbox target)
        /// exists for <c>revit_show_report</c> (BW-REPORT-002 P2-02). Returns null when valid,
        /// or a structured error code message (<c>REPORT_NOT_FOUND</c> / <c>ATTACHMENT_NOT_FOUND</c>).
        /// </summary>
        public string ValidateShowReportTarget(string reportId, string attachmentId, bool openLightbox)
        {
            if (!Exists(reportId))
                return "REPORT_NOT_FOUND: no saved report has this report_id. It may have been deleted by the user or by retention.";

            if (attachmentId != null || openLightbox)
            {
                var report = LoadById(reportId);
                if (report == null)
                    return "REPORT_NOT_FOUND: no saved report has this report_id. It may have been deleted by the user or by retention.";

                if (attachmentId != null)
                {
                    var found = report.Attachments != null && report.Attachments.Any(
                        a => a != null && string.Equals(a.Id, attachmentId, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                        return $"ATTACHMENT_NOT_FOUND: report '{reportId}' has no attachment '{attachmentId}'.";
                }
                else if (openLightbox && (report.Attachments == null || report.Attachments.Count == 0))
                {
                    return $"ATTACHMENT_NOT_FOUND: report '{reportId}' has no attachments to open in Lightbox.";
                }
            }

            return null;
        }

        public void Delete(string reportId)
        {
            if (reportId?.Length != 32 || !Guid.TryParseExact(reportId, "N", out var parsed)) return;
            var normalized = parsed.ToString("N");
            using (ReportStoreLock.Acquire(DataRoot))
            {
                lock (_gate)
                {
                    if (Directory.Exists(_directory))
                        foreach (var path in Directory.GetFiles(_directory, "*-" + normalized + ".json"))
                        {
                            File.Delete(path);
                            _cache.Remove(path);
                        }
                    foreach (var key in _tasks.Where(kv => string.Equals(kv.Value.Id, normalized, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
                        _tasks.Remove(key);
                    _mediaStore.DeleteReportArtifacts(normalized);
                }
                lock (_importGate)
                {
                    if (Directory.Exists(ImportedDirectory))
                        foreach (var path in Directory.GetFiles(ImportedDirectory, "*-" + normalized + ".json"))
                        {
                            File.Delete(path);
                            lock (_gate) _cache.Remove(path);
                        }
                }
            }
        }

        private static bool TryReadBoundedUtf8(FileStream stream, long maxBytes, out string text)
        {
            if (stream.CanSeek && stream.Length > maxBytes) { text = null; return false; }
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[16384];
                long total = 0;
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes) { text = null; return false; }
                    buffer.Write(chunk, 0, read);
                }
                buffer.Position = 0;
                using (var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    text = reader.ReadToEnd();
                return true;
            }
        }

        private void LogOnce(string path, string message)
        {
            lock (_gate)
            {
                if (_loggedFiles.Add(path)) _log?.Invoke(message);
            }
        }

        private struct FileStamp : IEquatable<FileStamp>
        {
            public FileStamp(DateTime writeUtc, long length) { WriteUtc = writeUtc; Length = length; }
            public readonly DateTime WriteUtc;
            public readonly long Length;
            public bool Equals(FileStamp other) => WriteUtc == other.WriteUtc && Length == other.Length;
        }

        private sealed class CachedReport
        {
            public FileStamp Stamp;
            public AgentReport Report;
        }

        private sealed class SavedReport
        {
            public string Id;
            public string CreatedUtc;
            public string Path;
        }
    }
}
