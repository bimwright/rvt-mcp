using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RvtMcp.Plugin
{
    /// <summary>Diagnostics are best effort and never perform disk IO on the Revit/UI caller.</summary>
    public static class DiagnosticLog
    {
        private sealed class Entry { public string Component, Message, Year, Root; public TaskCompletionSource<bool> Flush; public bool Cleanup; }
        private sealed class Repeat { public Entry Entry; public int Count; public long Started; }
        private sealed class CleanupItem { public string Path, Name, Group; }
        private sealed class CleanupState
        {
            public string Root, Year;
            public List<CleanupItem> Items;
            public int Attempt, Completed, Changed, Skipped, Exhausted;
            public long RetryAfter;
        }
        private sealed class MaintenanceStamp
        {
            public DateTime? MaintenanceUtc;
            public bool KeepAll;
            public readonly Dictionary<string, DateTime> RoleNoticesUtc = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        }
        private static readonly BlockingCollection<Entry> Queue = new BlockingCollection<Entry>(256);
        private static readonly ConcurrentDictionary<string, byte> CleanupRoots = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private static readonly Thread Worker;
        private static readonly int Pid = Process.GetCurrentProcess().Id;
        private static long _dropped;
        internal static string LocalAppDataOverride { get; set; }
        internal static Func<long> LegacyCleanupTimestamp { get; set; } = Stopwatch.GetTimestamp;
        internal static TimeSpan MaintenanceCooldown { get; set; } = TimeSpan.FromHours(6);
        internal static Func<DateTime> MaintenanceUtcNow { get; set; } = () => DateTime.UtcNow;
        internal static void ResetMaintenanceDeduplicationForTests() => CleanupRoots.Clear();
        private const int CleanupAttempts = 3;
        private const string MaintenanceStampFileName = ".log-maintenance.stamp";
        private const string MaintenanceLockFileName = ".log-maintenance.lock";
        private const int MaxStoredRoleNotices = 16;
        public static long Dropped => Interlocked.Read(ref _dropped);
        public const long FileBytes = 10L * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        static DiagnosticLog()
        {
            Worker = new Thread(Run) { IsBackground = true, Name = "RvtMcp.Diagnostics" };
            Worker.Start();
        }

        public static void Write(string component, string message, string year = null)
        {
            var safe = SanitizeMessage(message);
            if (safe.Length > 2048) safe = safe.Substring(0, 2048) + " [truncated]";
            var root = Path.Combine(LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp");
            if (!Queue.TryAdd(new Entry { Component = component, Message = safe, Year = year ?? "unknown", Root = root })) Interlocked.Increment(ref _dropped);
        }

        private static string SanitizeMessage(string message)
        {
            try
            {
                return ErrorSanitizer.Sanitize(SecretMasker.Mask(message ?? "")).Replace("\r", "\\r").Replace("\n", "\\n");
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                return "[REDACTED: diagnostic message timed out during redaction]";
            }
        }

        public static bool Flush(int milliseconds = 1000)
        {
            var signal = new TaskCompletionSource<bool>();
            if (!Queue.TryAdd(new Entry { Flush = signal })) return false;
            return signal.Task.Wait(milliseconds);
        }

        public static void MaintainLegacyLogs(string year = null)
        {
            var root = Path.Combine(LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp");
            // One bounded campaign per profile/process, including after retries are exhausted.
            if (!CleanupRoots.TryAdd(root, 0)) return;
            if (!Queue.TryAdd(new Entry { Cleanup = true, Root = root, Year = NormalizeRole(year) }))
            {
                byte ignored;
                CleanupRoots.TryRemove(root, out ignored);
                Interlocked.Increment(ref _dropped);
            }
        }

        private static string NormalizeRole(string year)
        {
            if (string.IsNullOrWhiteSpace(year)) return "unknown";
            var trimmed = year.Trim();
            if (trimmed.Length > 32) trimmed = trimmed.Substring(0, 32);
            foreach (var c in trimmed)
                if (!(char.IsLetterOrDigit(c) && c <= 127) && c != '-' && c != '_')
                    return "unknown";
            return trimmed;
        }

        private static void Run()
        {
            var repeats = new Dictionary<string, Repeat>();
            var cleanups = new List<CleanupState>();
            while (true)
            {
                Entry entry;
                Queue.TryTake(out entry, 1000);
                // Retry on this worker rather than queuing timers that can multiply or be dropped.
                foreach (var cleanup in new List<CleanupState>(cleanups))
                    if (LegacyCleanupTimestamp() >= cleanup.RetryAfter && !Cleanup(cleanup)) cleanups.Remove(cleanup);
                if (entry?.Cleanup == true)
                {
                    var cleanup = CreateCleanup(entry.Root, entry.Year);
                    if (Cleanup(cleanup)) cleanups.Add(cleanup);
                    continue;
                }
                if (entry?.Flush != null)
                {
                    foreach (var repeat in repeats.Values) Summary(repeat);
                    repeats.Clear();
                    entry.Flush.TrySetResult(true);
                    continue;
                }
                var now = Stopwatch.GetTimestamp();
                foreach (var key in new List<string>(repeats.Keys))
                    if ((now - repeats[key].Started) / (double)Stopwatch.Frequency >= 30)
                    { Summary(repeats[key]); repeats.Remove(key); }
                if (entry == null) continue;
                var keyName = entry.Root + "|" + entry.Component + "|" + entry.Year + "|" + entry.Message;
                Repeat existing;
                if (repeats.TryGetValue(keyName, out existing)) { existing.Count++; continue; }
                if (repeats.Count >= 64) { var first = new List<string>(repeats.Keys)[0]; Summary(repeats[first]); repeats.Remove(first); }
                repeats[keyName] = new Repeat { Entry = entry, Started = now };
                Append(entry, entry.Message);
            }
        }

        private static void Summary(Repeat repeat)
        {
            if (repeat.Count > 0) Append(repeat.Entry, repeat.Entry.Message + " [repeated=" + repeat.Count + "]");
        }

        private static void Append(Entry entry, string message)
        {
            try
            {
                // Legacy tails and repeat summaries use this path too.
                message = SanitizeMessage(message);
                if (message.Length > 2300) message = message.Substring(0, 2300) + " [truncated]";
                var root = entry.Root;
                Directory.CreateDirectory(root);
                var path = Path.Combine(root, "rvt-mcp.log");
                var text = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + " pid=" + Pid + " revit=" + entry.Year + " [" + entry.Component + "] " + message + "\n";
                var bytes = Utf8.GetBytes(text);
                BoundedLogFile.WithLock(path, () =>
                {
                    BoundedLogFile.RefuseLink(path);
                    var backup = path + ".1";
                    BoundedLogFile.RefuseLink(backup);
                    BoundedLogFile.CompactDiagnostics(path, FileBytes);
                    BoundedLogFile.CompactDiagnostics(backup, FileBytes);
                    if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > FileBytes)
                    {
                        if (LogRetentionPolicy.KeepAll) BoundedLogFile.Rotate(path, DateTime.UtcNow); // timestamped archive, never overwritten
                        else
                        {
                            if (File.Exists(backup)) File.Delete(backup);
                            File.Move(path, backup);
                        }
                    }
                    using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read)) stream.Write(bytes, 0, bytes.Length);
                    return true;
                }, 250);
            }
            catch { Interlocked.Increment(ref _dropped); } // No recursive log/fallback file.
        }

        private static CleanupState CreateCleanup(string current, string year)
        {
            var state = new CleanupState { Root = current, Year = string.IsNullOrEmpty(year) ? "unknown" : year, Items = new List<CleanupItem>() };
            var local = Path.GetDirectoryName(Path.GetDirectoryName(current));
            foreach (var root in new[] { current, Path.Combine(local, "RvtMcp"), Path.Combine(local, "Bimwright") })
                foreach (var name in new[] { "revit-mcp.log", "debug.log", Path.Combine("baked", "compile-refs.log") })
                    state.Items.Add(new CleanupItem { Path = Path.Combine(root, name), Name = (root == current ? "current" : Path.GetFileName(root)) + "/" + name.Replace('\\', '/') });
            foreach (var group in new[] { "mcp-calls", "send-code-journal", "usage", "bake-audit", "journal", "report-activity" })
                state.Items.Add(new CleanupItem { Path = group == "journal" ? Path.Combine(current, "journal") : current, Name = "current/" + group, Group = group });
            return state;
        }

        private static bool Cleanup(CleanupState state)
        {
            // Single-flight cross-process gate: short-lived server spawns never pile up on log mutexes.
            // Attempt 1 is non-blocking (another process is already maintaining); retries wait briefly.
            var lockPath = Path.Combine(state.Root, MaintenanceLockFileName);
            using (var gate = new Mutex(false, BoundedLogFile.MutexName(lockPath)))
            {
                bool acquired = false;
                try
                {
                    try { acquired = gate.WaitOne(state.Attempt == 0 ? 0 : 250); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired && state.Attempt == 0) return false;
                    return CleanupLocked(state);
                }
                finally { if (acquired) gate.ReleaseMutex(); }
            }
        }

        private static bool CleanupLocked(CleanupState state)
        {
            var nowUtc = MaintenanceUtcNow();
            var keepAll = LogRetentionPolicy.KeepAll;
            var stampPath = Path.Combine(state.Root, MaintenanceStampFileName);
            var logPath = Path.Combine(state.Root, "rvt-mcp.log");
            MaintenanceStamp stamp = null;
            bool stampDirty = false;

            if (state.Attempt == 0)
            {
                stamp = ReadMaintenanceStamp(stampPath);
                if (keepAll)
                {
                    bool noticeDue = !File.Exists(logPath)
                        || !stamp.RoleNoticesUtc.TryGetValue(state.Year, out var lastNotice)
                        || nowUtc < lastNotice
                        || (nowUtc - lastNotice) >= MaintenanceCooldown;
                    if (noticeDue)
                    {
                        Append(new Entry { Component = "LogRetention", Year = state.Year, Root = state.Root },
                            LogRetentionPolicy.EnvKeepAllLogs + " is on: automatic deletion of logs, journals and reports is skipped.");
                        stamp.RoleNoticesUtc[state.Year] = nowUtc;
                        stampDirty = true;
                    }
                }
                // Time-bounded cross-process cooldown; turning KeepAll off invalidates it immediately.
                bool cooldownActive = stamp.MaintenanceUtc.HasValue
                    && nowUtc >= stamp.MaintenanceUtc.Value
                    && (nowUtc - stamp.MaintenanceUtc.Value) < MaintenanceCooldown
                    && !(stamp.KeepAll && !keepAll);
                if (cooldownActive)
                {
                    if (stampDirty) TryWriteMaintenanceStamp(stampPath, stamp);
                    return false;
                }
            }

            state.Attempt++;
            var pending = new List<CleanupItem>();
            foreach (var item in state.Items)
            {
                try
                {
                    if (item.Group != null)
                    {
                        if (BoundedLogFile.MaintainGroupChanged(item.Path, item.Group)) state.Changed++;
                    }
                    else if (!keepAll) // keep-all leaves legacy logs whole, untrimmed
                    {
                        BoundedLogFile.RefuseLink(item.Path);
                        if (File.Exists(item.Path))
                        {
                            var compacted = BoundedLogFile.WithLock(item.Path, () =>
                            {
                                if (!BoundedLogFile.CompactDiagnosticsIfOversized(item.Path, 64 * 1024))
                                    return false;
                                var tail = string.Join(" | ", BoundedLogFile.ReadTail(item.Path, 8));
                                Append(CleanupEntry(state), "Retained tail from " + item.Name + ": " + SecretMasker.Mask(tail));
                                // Preserve the bounded original tail; an old process may still own the file.
                                return true;
                            }, 250);
                            if (compacted) state.Changed++;
                        }
                    }
                    state.Completed++;
                }
                catch (BoundedLogFile.UnsafeLogPathException) { CleanupFailure(state, item, "unsafe_link", false, pending); }
                catch (UnauthorizedAccessException) { CleanupFailure(state, item, "access_denied", false, pending); }
                catch (System.Security.SecurityException) { CleanupFailure(state, item, "access_denied", false, pending); }
                catch (TimeoutException) { CleanupFailure(state, item, "lock_timeout", true, pending); }
                catch (IOException) { CleanupFailure(state, item, "io_busy_or_unavailable", true, pending); }
                catch { CleanupFailure(state, item, "maintenance_failed", false, pending); }
            }
            state.Items = pending;
            var status = pending.Count > 0 ? "pending" : state.Exhausted > 0 ? "exhausted" : state.Skipped > 0 ? "completed_with_skips" : "complete";
            // Stay silent on clean first-attempt no-op scans; log whenever maintenance acted, retried, or hit an error.
            if (state.Changed > 0 || pending.Count > 0 || state.Skipped > 0 || state.Exhausted > 0 || state.Attempt > 1)
            {
                Append(CleanupEntry(state), "Legacy cleanup status=" + status + " attempt=" + state.Attempt + "/" + CleanupAttempts +
                    " completed=" + state.Completed + " pending=" + pending.Count + " skipped=" + state.Skipped + " exhausted=" + state.Exhausted);
            }
            if (pending.Count == 0 && state.Exhausted == 0 && state.Skipped == 0)
            {
                stamp = stamp ?? ReadMaintenanceStamp(stampPath);
                stamp.MaintenanceUtc = nowUtc;
                stamp.KeepAll = keepAll;
                stampDirty = true;
            }
            if (stampDirty) TryWriteMaintenanceStamp(stampPath, stamp);
            if (pending.Count == 0) return false;
            state.RetryAfter = LegacyCleanupTimestamp() + (state.Attempt == 1 ? 5L : 30L) * Stopwatch.Frequency;
            return true;
        }

        private static MaintenanceStamp ReadMaintenanceStamp(string path)
        {
            var stamp = new MaintenanceStamp();
            try
            {
                BoundedLogFile.RefuseLink(path);
                if (!File.Exists(path)) return stamp;
                foreach (var rawLine in File.ReadAllLines(path, Utf8))
                {
                    var eq = rawLine.IndexOf('=');
                    if (eq <= 0) continue;
                    var key = rawLine.Substring(0, eq).Trim();
                    var val = rawLine.Substring(eq + 1).Trim();
                    if (key == "maintenance_utc" && DateTime.TryParse(val, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var maintUtc))
                        stamp.MaintenanceUtc = maintUtc.ToUniversalTime();
                    else if (key == "keep_all")
                        stamp.KeepAll = val == "1";
                    else if (key.StartsWith("notice.", StringComparison.Ordinal) && stamp.RoleNoticesUtc.Count < MaxStoredRoleNotices
                        && DateTime.TryParse(val, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var noticeUtc))
                    {
                        var role = NormalizeRole(key.Substring(7));
                        stamp.RoleNoticesUtc[role] = noticeUtc.ToUniversalTime();
                    }
                }
            }
            catch { /* A corrupt or unreadable stamp simply triggers a normal maintenance pass. */ }
            return stamp;
        }

        private static void TryWriteMaintenanceStamp(string path, MaintenanceStamp stamp)
        {
            string temporary = null;
            try
            {
                BoundedLogFile.RefuseLink(path);
                var directory = Path.GetDirectoryName(path);
                Directory.CreateDirectory(directory);
                var sb = new StringBuilder();
                if (stamp.MaintenanceUtc.HasValue)
                    sb.Append("maintenance_utc=").Append(stamp.MaintenanceUtc.Value.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
                sb.Append("keep_all=").Append(stamp.KeepAll ? "1" : "0").Append('\n');
                int count = 0;
                foreach (var pair in stamp.RoleNoticesUtc)
                {
                    if (count++ >= MaxStoredRoleNotices) break;
                    sb.Append("notice.").Append(NormalizeRole(pair.Key)).Append('=')
                        .Append(pair.Value.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
                }
                temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temporary, sb.ToString(), Utf8);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            catch { /* Best-effort cooldown metadata must never fail startup or drop logs. */ }
            finally { if (temporary != null && File.Exists(temporary)) { try { File.Delete(temporary); } catch { } } }
        }

        private static Entry CleanupEntry(CleanupState state) => new Entry { Component = "LegacyDiagnostics", Year = state.Year, Root = state.Root };

        private static void CleanupFailure(CleanupState state, CleanupItem item, string reason, bool retry, List<CleanupItem> pending)
        {
            Interlocked.Increment(ref _dropped);
            string status;
            if (retry && state.Attempt < CleanupAttempts) { pending.Add(item); status = "pending"; }
            else if (retry) { state.Exhausted++; status = "exhausted"; }
            else { state.Skipped++; status = "skipped"; }
            Append(CleanupEntry(state), "Legacy cleanup item=" + item.Name + " status=" + status + " attempt=" + state.Attempt + "/" + CleanupAttempts + " reason=" + reason +
                (status == "pending" ? " retry_in_seconds=" + (state.Attempt == 1 ? 5 : 30) : ""));
        }
    }
}
