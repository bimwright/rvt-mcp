using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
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
                global::System.IO.Directory.CreateDirectory(_directory);
                var now = DateTime.UtcNow;
                var key = ReportSource.TaskKey(report.TaskId, report.Source?.ClientSession);
                var replaced = _tasks.TryGetValue(key, out var saved);
                if (!replaced)
                {
                    var id = Guid.NewGuid().ToString("N");
                    saved = new SavedReport { Id = id, CreatedUtc = ReportJson.FormatUtc(now),
                        Path = Path.Combine(_directory, now.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + "-" + id + ".json") };
                }
                var changes = report.Changes;
                if (changes != null)
                {
                    var refs = changes.Calls;
                    if (refs != null)
                    {
                        if (refs.Count > 1024 || refs.Any(r => r == null || r.CallId?.Length != 32 || r.Session?.Length != 32
                            || !Guid.TryParseExact(r.CallId, "N", out _) || !Guid.TryParseExact(r.Session, "N", out _)
                            || string.IsNullOrEmpty(r.Tool) || r.Tool.Length > 160 || r.At == null || r.At.Length > 64
                            // New writes use "o" (7 fractional digits); older saved reports may use a shorter
                            // ISO-8601 form, so accept any round-trip parseable UTC timestamp on restore/resend.
                            || !DateTime.TryParse(r.At, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _)
                            || r.ModelKey != null && (r.ModelKey.Length != 64 || !r.ModelKey.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                            || r.DocumentTitle?.Length > 512 || r.DocumentId?.Length > 512))
                            throw new ArgumentException("Invalid report call references.", nameof(report));
                        if (refs.GroupBy(r => r.CallId, StringComparer.Ordinal).Any(g => g.Count() > 100 || g.Select(r => r.Session).Distinct(StringComparer.Ordinal).Count() != 1
                            || g.Select(r => r.Tool).Distinct(StringComparer.Ordinal).Count() != 1 || g.Select(r => r.At).Distinct(StringComparer.Ordinal).Count() != 1
                            || g.Select(r => r.Success).Distinct().Count() != 1 || g.Select(r => r.HistoryRequested).Distinct().Count() != 1
                            || g.Select(r => r.ReadOnly).Distinct().Count() != 1 || g.Select(r => r.DocumentId).Distinct(StringComparer.Ordinal).Count() != 1
                            || g.Select(r => r.DocumentTitle).Distinct(StringComparer.Ordinal).Count() != 1 || g.Select(r => r.IsFamilyDocument).Distinct().Count() != 1))
                            throw new ArgumentException("Invalid report call references.", nameof(report));
                        // (callId, modelKey) tuple identity: a null and an empty key stay distinct.
                        var keys = new HashSet<(string, string)>(refs.Select(r => (r.CallId, r.ModelKey)));
                        if (keys.Count != refs.Count) throw new ArgumentException("Duplicate report call references.", nameof(report));
                    }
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
                    if (File.Exists(saved.Path)) File.Replace(temp, saved.Path, null);
                    else File.Move(temp, saved.Path);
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

        public List<AgentReport> LoadNewest(int max = 500)
        {
            var reports = new List<AgentReport>();
            string[] paths;
            lock (_gate)
            {
                if (!global::System.IO.Directory.Exists(_directory) || max <= 0) return reports;
                paths = global::System.IO.Directory.GetFiles(_directory, "*.json")
                    .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                    .Take(Math.Min(max, 500)).ToArray();
            }

            foreach (var path in paths)
            {
                try
                {
                    string json;
                    lock (_gate)
                    {
                        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var reader = new StreamReader(stream, Encoding.UTF8)) json = reader.ReadToEnd();
                    }
                    if (ReportJson.TryDeserialize(json, out var report, out var status)) reports.Add(report);
                    else LogOnce(path, "Cannot load report (" + status + "): " + path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    LogOnce(path, "Cannot load report: " + path + ": " + ex.Message);
                }
            }
            return reports;
        }

        /// <summary>True when a saved report file has this 32-character report ID.</summary>
        public bool Exists(string reportId)
        {
            if (reportId?.Length != 32 || !Guid.TryParseExact(reportId, "N", out _)) return false;
            lock (_gate)
            {
                return global::System.IO.Directory.Exists(_directory) && global::System.IO.Directory.GetFiles(_directory, "*-" + reportId + ".json").Length > 0;
            }
        }

        public void Delete(string reportId)
        {
            if (!Guid.TryParseExact(reportId, "N", out var ignored)) return;
            lock (_gate)
            {
                if (!global::System.IO.Directory.Exists(_directory)) return;
                foreach (var path in global::System.IO.Directory.GetFiles(_directory, "*-" + reportId + ".json")) File.Delete(path);
            }
        }

        private void LogOnce(string path, string message)
        {
            lock (_gate)
            {
                if (_loggedFiles.Add(path)) _log?.Invoke(message);
            }
        }

        private sealed class SavedReport
        {
            public string Id;
            public string CreatedUtc;
            public string Path;
        }
    }
}
