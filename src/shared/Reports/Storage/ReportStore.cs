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
        private readonly Action<string> _log;
        private readonly object _gate = new object();
        private readonly Dictionary<string, SavedReport> _tasks = new Dictionary<string, SavedReport>(StringComparer.Ordinal);
        private readonly HashSet<string> _loggedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CachedReport> _cache = new Dictionary<string, CachedReport>(StringComparer.OrdinalIgnoreCase);
        private int _parsedFiles;

        public static string DefaultDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp", "reports");

        public ReportStore(string directory = null, Action<string> log = null)
        {
            _directory = Path.GetFullPath(directory ?? DefaultDirectory);
            _log = log;
        }

        public ReportSaveResult Save(AgentReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrEmpty(report.TaskId)) throw new ArgumentException("Task ID is required.", nameof(report));
            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                var now = DateTime.UtcNow;
                var key = ReportSource.TaskKey(report.TaskId, report.Source?.ClientSession);
                var replaced = _tasks.TryGetValue(key, out var saved);
                if (!replaced)
                {
                    var id = Guid.NewGuid().ToString("N");
                    saved = new SavedReport { Id = id, CreatedUtc = ReportJson.FormatUtc(now),
                        Path = Path.Combine(_directory, now.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + "-" + id + ".json") };
                }
                report.ReportId = saved.Id;
                report.CreatedUtc = saved.CreatedUtc;
                report.UpdatedUtc = ReportJson.FormatUtc(now);
                var temp = saved.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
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
                            if (File.Exists(saved.Path)) File.Replace(temp, saved.Path, null);
                            else File.Move(temp, saved.Path);
                            break;
                        }
                        catch (IOException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                        catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                    }
                    _tasks[key] = saved;
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                return new ReportSaveResult { ReportId = saved.Id, Replaced = replaced };
            }
        }

        public AgentReport LoadForTask(string taskId, string session = null)
        {
            lock (_gate)
            {
                // Only this store's process-lifetime map owns replacement; never match another process by task_id.
                if (!_tasks.TryGetValue(ReportSource.TaskKey(taskId, session), out var saved)) return null;
                string json;
                using (var stream = new FileStream(saved.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) json = reader.ReadToEnd();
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
                var directory = new DirectoryInfo(_directory);
                if (!directory.Exists) { lock (_gate) _cache.Clear(); return reports; }
                files = directory.GetFiles("*.json")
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
                var path = file.FullName;
                seen.Add(path);
                try
                {
                    file.Refresh();
                    if (!file.Exists) continue;
                    var stamp = new FileStamp(file.LastWriteTimeUtc, file.Length);
                    CachedReport cached;
                    lock (_gate) _cache.TryGetValue(path, out cached);
                    if (cached != null && cached.Stamp.Equals(stamp))
                    {
                        if (cached.Report != null) reports.Add(cached.Report);
                        continue;
                    }
                    AgentReport report = null;
                    if (stamp.Length > MaxReadBytes) LogOnce(path, "Cannot load report (larger than 8 MiB): " + path);
                    else
                    {
                        Interlocked.Increment(ref _parsedFiles);
                        string json;
                        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var reader = new StreamReader(stream, Encoding.UTF8)) json = reader.ReadToEnd();
                        if (!ReportJson.TryDeserialize(json, out report, out var status))
                        {
                            report = null;
                            LogOnce(path, "Cannot load report (" + status + "): " + path);
                        }
                    }
                    // A file that failed to parse is remembered too, so it is not read again until it changes.
                    lock (_gate) _cache[path] = new CachedReport { Stamp = stamp, Report = report };
                    if (report != null) reports.Add(report);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    lock (_gate) _cache.Remove(path);
                    LogOnce(path, "Cannot load report: " + path + ": " + ex.Message);
                }
            }
            lock (_gate)
            {
                foreach (var stale in _cache.Keys.Where(k => !seen.Contains(k)).ToList()) _cache.Remove(stale);
            }
            return reports;
        }

        /// <summary>True when a saved report file has this 32-character report ID.</summary>
        public bool Exists(string reportId)
        {
            if (reportId?.Length != 32 || !Guid.TryParseExact(reportId, "N", out _)) return false;
            lock (_gate)
            {
                return Directory.Exists(_directory) && Directory.GetFiles(_directory, "*-" + reportId + ".json").Length > 0;
            }
        }

        public void Delete(string reportId)
        {
            if (!Guid.TryParseExact(reportId, "N", out var ignored)) return;
            lock (_gate)
            {
                if (!Directory.Exists(_directory)) return;
                foreach (var path in Directory.GetFiles(_directory, "*-" + reportId + ".json")) File.Delete(path);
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
