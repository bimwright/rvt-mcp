using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Reports.Activity
{
    /// <summary>
    /// Structured, bounded JSONL log of user interactions in the Reports window (link clicks, Quick Preview,
    /// selection, filter/mode switches, history paging, share/import/delete) so an AI agent can inspect recent
    /// user actions and navigation diagnostics without touching the model. Writes run on a background worker and
    /// never block the Revit or WPF UI thread.
    /// </summary>
    public static class ReportActivityLog
    {
        public const string LogGroup = "report-activity";
        public const string FileName = "report-activity.jsonl";
        public const int MaxLineBytes = 8192;
        public const int MaxFieldChars = 240;
        public const int MaxErrorChars = 320;
        public const int MaxTargetIds = 20;
        public const int MaxDiagnosticElements = 10;

        public static readonly string[] KnownActions =
        {
            "window_opened",
            "window_closed",
            "report_selected",
            "link_navigate",
            "quick_preview",
            "filter_changed",
            "mode_changed",
            "zoom_changed",
            "history_loaded",
            "report_deleted",
            "report_exported",
            "report_imported",
            "rebind_prompt_copied",
            "lightbox_opened",
            "lightbox_closed"
        };

        private static readonly HashSet<string> KnownActionSet = new HashSet<string>(KnownActions, StringComparer.Ordinal);
        private static readonly HashSet<string> ImportedRedactedKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "label", "summary", "shared_by", "shared_note", "body"
        };

        private sealed class WorkItem
        {
            public string Root;
            public string Line;
            public DateTimeOffset Timestamp;
            public TaskCompletionSource<bool> Flush;
        }

        private static readonly BlockingCollection<WorkItem> Queue = new BlockingCollection<WorkItem>(256);
        private static readonly Thread Worker;
        private static readonly int Pid = CapturePid();
        private static long _dropped;

        internal static string LocalAppDataOverride { get; set; }
        public static long Dropped => Interlocked.Read(ref _dropped);

        static ReportActivityLog()
        {
            Worker = new Thread(Run) { IsBackground = true, Name = "RvtMcp.ReportActivity" };
            Worker.Start();
        }

        private static int CapturePid()
        {
            using (var process = Process.GetCurrentProcess()) return process.Id;
        }

        public static string DefaultDataRoot() =>
            Path.Combine(LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp");

        public static bool IsKnownAction(string action) =>
            !string.IsNullOrEmpty(action) && KnownActionSet.Contains(action);

        public static void Record(JObject entry, string revitYear = null)
        {
            if (entry == null) return;
            var now = DateTimeOffset.UtcNow;
            var line = FormatLine(entry, revitYear, now);
            if (line == null) return;
            var root = DefaultDataRoot();
            if (!Queue.TryAdd(new WorkItem { Root = root, Line = line, Timestamp = now }))
                Interlocked.Increment(ref _dropped);
        }

        public static bool Flush(int milliseconds = 1000)
        {
            var signal = new TaskCompletionSource<bool>();
            if (!Queue.TryAdd(new WorkItem { Flush = signal })) return false;
            return signal.Task.Wait(milliseconds);
        }

        internal static void WriteDirect(string dataRoot, JObject entry, string revitYear = null, DateTimeOffset? now = null)
        {
            if (string.IsNullOrEmpty(dataRoot) || entry == null) return;
            var stamp = now ?? DateTimeOffset.UtcNow;
            var line = FormatLine(entry, revitYear, stamp);
            if (line == null) return;
            var path = Path.Combine(dataRoot, FileName);
            BoundedLogFile.Append(path, line, group: LogGroup, now: stamp);
        }

        internal static string FormatLine(JObject raw, string revitYear, DateTimeOffset now)
        {
            if (raw == null) return null;
            var action = raw.Value<string>("action");
            if (string.IsNullOrWhiteSpace(action)) return null;

            var isImported = raw.Value<bool?>("is_imported") == true;
            var clean = new JObject
            {
                ["ts"] = now.UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
                ["pid"] = Pid
            };
            if (!string.IsNullOrWhiteSpace(revitYear))
                clean["revit_year"] = BoundText(revitYear, 16);

            foreach (var prop in raw.Properties())
            {
                if (prop.Name == "ts" || prop.Name == "pid" || prop.Name == "revit_year") continue;
                // RC-SEC-05: untrusted free-text from an imported .bwreport never enters agent-readable activity logs.
                if (isImported && ImportedRedactedKeys.Contains(prop.Name)) continue;
                var sanitized = SanitizeToken(prop.Name, prop.Value, isImported, 0);
                if (sanitized != null && sanitized.Type != JTokenType.Null)
                    clean[prop.Name] = sanitized;
            }

            var text = clean.ToString(Formatting.None);
            if (Encoding.UTF8.GetByteCount(text) > MaxLineBytes && clean["elements"] != null)
            {
                clean.Remove("elements");
                clean["elements_truncated"] = true;
                text = clean.ToString(Formatting.None);
            }
            if (Encoding.UTF8.GetByteCount(text) > MaxLineBytes)
            {
                clean.Remove("label");
                clean.Remove("summary");
                text = clean.ToString(Formatting.None);
            }
            return Encoding.UTF8.GetByteCount(text) <= MaxLineBytes ? text : null;
        }

        private static JToken SanitizeToken(string key, JToken token, bool isImported, int depth)
        {
            if (token == null || token.Type == JTokenType.Null || depth > 4) return null;
            switch (token.Type)
            {
                case JTokenType.String:
                {
                    var max = key == "error" ? MaxErrorChars : MaxFieldChars;
                    var s = BoundText(token.Value<string>(), max);
                    return string.IsNullOrEmpty(s) ? null : new JValue(s);
                }
                case JTokenType.Integer:
                case JTokenType.Float:
                case JTokenType.Boolean:
                    return token.DeepClone();
                case JTokenType.Array:
                {
                    var cap = key == "elements" ? MaxDiagnosticElements : MaxTargetIds;
                    var arr = new JArray();
                    foreach (var item in (JArray)token)
                    {
                        if (arr.Count >= cap) break;
                        var child = SanitizeToken(key, item, isImported, depth + 1);
                        if (child != null && child.Type != JTokenType.Null) arr.Add(child);
                    }
                    return arr;
                }
                case JTokenType.Object:
                {
                    var obj = new JObject();
                    foreach (var prop in ((JObject)token).Properties())
                    {
                        if (isImported && ImportedRedactedKeys.Contains(prop.Name)) continue;
                        var child = SanitizeToken(prop.Name, prop.Value, isImported, depth + 1);
                        if (child != null && child.Type != JTokenType.Null) obj[prop.Name] = child;
                    }
                    return obj.Count > 0 ? obj : null;
                }
                default:
                    return null;
            }
        }

        private static string BoundText(string value, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var masked = SecretMasker.Mask(value).Replace("\r", " ").Replace("\n", " ").Trim();
            if (masked.Length == 0) return null;
            return masked.Length <= maxChars ? masked : masked.Substring(0, maxChars) + "...";
        }

        private static void Run()
        {
            foreach (var item in Queue.GetConsumingEnumerable())
            {
                if (item.Flush != null)
                {
                    item.Flush.TrySetResult(true);
                    continue;
                }
                try
                {
                    var path = Path.Combine(item.Root, FileName);
                    BoundedLogFile.Append(path, item.Line, group: LogGroup, now: item.Timestamp);
                }
                catch
                {
                    Interlocked.Increment(ref _dropped);
                }
            }
        }
    }

    /// <summary>Read-only reader over local report-activity JSONL logs for the agent's revit_get_report_activity tool.</summary>
    public sealed class ReportActivityLookup
    {
        public const int DefaultLimit = 20;
        public const int MaxLimit = 100;
        public const int MaxSinceMinutes = 10080; // 7 days
        private const long MaxScanBytes = 4L * 1024 * 1024;
        private const int MaxJsonDepth = 16;

        private readonly string _root;

        public ReportActivityLookup(string dataRoot = null)
        {
            _root = dataRoot ?? ReportActivityLog.DefaultDataRoot();
        }

        public JObject Read(int limit = DefaultLimit, string reportId = null, string action = null,
            bool onlyErrors = false, int? sinceMinutes = null, string revitYear = null, DateTimeOffset? now = null)
        {
            if (limit < 1 || limit > MaxLimit)
                throw new ArgumentException("limit must be between 1 and " + MaxLimit + ".");

            string normalizedReportId = null;
            if (!string.IsNullOrWhiteSpace(reportId))
            {
                var trimmed = reportId.Trim();
                if (trimmed.Length != 32 || !Guid.TryParseExact(trimmed, "N", out _))
                    throw new ArgumentException("report_id must be a 32-character hexadecimal ID.");
                normalizedReportId = trimmed.ToLowerInvariant();
            }

            string normalizedAction = null;
            if (!string.IsNullOrWhiteSpace(action))
            {
                normalizedAction = action.Trim().ToLowerInvariant();
                if (!ReportActivityLog.IsKnownAction(normalizedAction))
                    throw new ArgumentException("action must be one of: " + string.Join(", ", ReportActivityLog.KnownActions) + ".");
            }

            DateTimeOffset? cutoff = null;
            if (sinceMinutes.HasValue)
            {
                if (sinceMinutes.Value < 1 || sinceMinutes.Value > MaxSinceMinutes)
                    throw new ArgumentException("since_minutes must be between 1 and " + MaxSinceMinutes + ".");
                cutoff = (now ?? DateTimeOffset.UtcNow).AddMinutes(-sinceMinutes.Value);
            }

            string normalizedYear = null;
            if (!string.IsNullOrWhiteSpace(revitYear))
            {
                var trimmed = revitYear.Trim();
                if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var yr) || yr < 2022 || yr > 2027)
                    throw new ArgumentException("revit_year must be a 4-digit year from 2022 to 2027.");
                normalizedYear = yr.ToString(CultureInfo.InvariantCulture);
            }

            var events = new JArray();
            var hasMore = false;
            var scanTruncated = false;
            long scannedBytes = 0;

            var files = CandidateFilesNewestFirst(_root);
            foreach (var file in files)
            {
                if (hasMore || scanTruncated) break;
                if (!TryReadLines(file, ref scannedBytes, ref scanTruncated, out var lines)) continue;
                for (var i = lines.Count - 1; i >= 0; i--)
                {
                    var obj = TryParseLine(lines[i]);
                    if (obj == null) continue;
                    if (!Matches(obj, normalizedReportId, normalizedAction, onlyErrors, cutoff, normalizedYear)) continue;
                    if (events.Count >= limit)
                    {
                        hasMore = true;
                        break;
                    }
                    events.Add(obj);
                }
            }

            return new JObject
            {
                ["count"] = events.Count,
                ["has_more"] = hasMore,
                ["scan_truncated"] = scanTruncated,
                ["log_file"] = ReportActivityLog.FileName,
                ["events"] = events
            };
        }

        public static bool IsErrorEvent(JObject ev)
        {
            if (ev == null) return false;
            if (!string.IsNullOrWhiteSpace(ev.Value<string>("error"))) return true;
            var action = ev.Value<string>("action");
            var outcome = ev.Value<string>("outcome");
            switch (action)
            {
                case "link_navigate":
                    return (!string.Equals(outcome, "Selected", StringComparison.Ordinal)
                            && !string.Equals(outcome, "ViewActivated", StringComparison.Ordinal))
                        || (ev.Value<int?>("missing_count") ?? 0) > 0;
                case "quick_preview":
                    return !string.Equals(outcome, "Isolated", StringComparison.Ordinal)
                        && !string.Equals(outcome, "Restored", StringComparison.Ordinal);
                case "report_deleted":
                case "rebind_prompt_copied":
                    return ev.Value<bool?>("success") == false;
                case "report_exported":
                    return !string.IsNullOrEmpty(outcome) && !string.Equals(outcome, "None", StringComparison.Ordinal);
                case "report_imported":
                    return (ev.Value<int?>("failed_count") ?? 0) > 0 || (ev.Value<int?>("imported_count") ?? 0) == 0;
                default:
                    return false;
            }
        }

        private static bool Matches(JObject obj, string reportId, string action, bool onlyErrors, DateTimeOffset? cutoff, string revitYear)
        {
            if (reportId != null && !string.Equals(obj.Value<string>("report_id"), reportId, StringComparison.OrdinalIgnoreCase))
                return false;
            if (action != null && !string.Equals(obj.Value<string>("action"), action, StringComparison.Ordinal))
                return false;
            if (revitYear != null && !string.Equals(obj.Value<string>("revit_year"), revitYear, StringComparison.Ordinal))
                return false;
            if (cutoff.HasValue)
            {
                var tsText = obj.Value<string>("ts");
                if (string.IsNullOrEmpty(tsText)
                    || !DateTimeOffset.TryParse(tsText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var ts)
                    || ts < cutoff.Value)
                    return false;
            }
            if (onlyErrors && !IsErrorEvent(obj)) return false;
            return true;
        }

        private static List<string> CandidateFilesNewestFirst(string root)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return result;
            var active = Path.Combine(root, ReportActivityLog.FileName);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(active))
            {
                result.Add(active);
                seen.Add(active);
            }
            try
            {
                var all = BoundedLogFile.Files(root, ReportActivityLog.LogGroup);
                for (var i = all.Length - 1; i >= 0; i--)
                    if (seen.Add(all[i])) result.Add(all[i]);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }

        private static bool TryReadLines(string path, ref long scannedBytes, ref bool scanTruncated, out List<string> lines)
        {
            lines = new List<string>();
            try
            {
                BoundedLogFile.RefuseLink(path);
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var remaining = MaxScanBytes - scannedBytes;
                    if (remaining <= 0) { scanTruncated = true; return false; }
                    if (stream.Length > remaining)
                    {
                        stream.Seek(stream.Length - remaining, SeekOrigin.Begin);
                        scanTruncated = true;
                        scannedBytes = MaxScanBytes;
                    }
                    else
                    {
                        scannedBytes += stream.Length;
                    }
                    using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    {
                        if (stream.Position > 0) reader.ReadLine(); // drop partial first line after seek
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (!string.IsNullOrWhiteSpace(line)) lines.Add(line);
                        }
                    }
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static JObject TryParseLine(string line)
        {
            try
            {
                using (var reader = new JsonTextReader(new StringReader(line)) { MaxDepth = MaxJsonDepth, DateParseHandling = DateParseHandling.None })
                    return JToken.ReadFrom(reader) as JObject;
            }
            catch (JsonException) { return null; }
        }
    }
}
