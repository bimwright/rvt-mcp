using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace RvtMcp.Plugin.Documents
{
    public sealed class SyncProjectApproval
    {
        [JsonProperty("project_key", Required = Required.Always)] public string ProjectKey { get; set; }
        [JsonProperty("model_scope_key")] public string ModelScopeKey { get; set; }
        [JsonProperty("central_physical_key")] public string CentralPhysicalKey { get; set; }
        [JsonProperty("model_title")] public string ModelTitle { get; set; }
        [JsonProperty("central_file_name")] public string CentralFileName { get; set; }
        [JsonProperty("granted_utc", Required = Required.Always)] public string GrantedUtc { get; set; }
        [JsonProperty("client")] public string Client { get; set; }
        [JsonProperty("windows_user")] public string WindowsUser { get; set; }
        [JsonProperty("revit_user")] public string RevitUser { get; set; }
    }

    public sealed class SyncApprovalState
    {
        [JsonProperty("schema_version", Required = Required.Always)] public int SchemaVersion { get; set; } = SyncApprovalStore.CurrentSchemaVersion;
        [JsonProperty("allow_all")] public bool AllowAll { get; set; }
        [JsonProperty("allow_all_granted_utc")] public string AllowAllGrantedUtc { get; set; }
        [JsonProperty("allow_all_client")] public string AllowAllClient { get; set; }
        [JsonProperty("allow_all_windows_user")] public string AllowAllWindowsUser { get; set; }
        [JsonProperty("allow_all_revit_user")] public string AllowAllRevitUser { get; set; }
        [JsonProperty("projects")] public Dictionary<string, SyncProjectApproval> Projects { get; set; } = new Dictionary<string, SyncProjectApproval>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Persistent, fail-closed user approval store for <c>revit_save_sync(action="sync")</c>.
    /// Holds "Always allow for this project" and "Always allow for all" permissions granted
    /// through MCP elicitation. Never grants <c>send_code_to_revit</c> or other commands,
    /// and never stores full file paths.
    /// </summary>
    public sealed class SyncApprovalStore
    {
        public const int CurrentSchemaVersion = 1;
        public const string ScopeAllowProject = "allow_project";
        public const string ScopeAllowAll = "allow_all";

        internal static string PathOverrideForTests { get; set; }

        private readonly string _path;
        private readonly string _mutexName;

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bimwright", "rvt-mcp", "documents", "sync-approvals.json");

        public SyncApprovalStore(string path = null)
        {
            _path = Path.GetFullPath(path ?? PathOverrideForTests ?? DefaultPath);
            using (var sha = SHA256.Create())
                _mutexName = "Local\\RvtMcp.SyncApprovals." + BitConverter.ToString(
                    sha.ComputeHash(Encoding.UTF8.GetBytes(_path.ToUpperInvariant()))).Replace("-", "");
        }

        public string FilePath => _path;

        public static string ProjectKey(string centralPhysicalKey, string modelScopeKey)
        {
            if (!string.IsNullOrWhiteSpace(centralPhysicalKey))
                return "central:" + centralPhysicalKey.Trim();
            if (!string.IsNullOrWhiteSpace(modelScopeKey))
                return "scope:" + modelScopeKey.Trim();
            return null;
        }

        public SyncApprovalState Load()
        {
            try
            {
                string json;
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    json = reader.ReadToEnd();
                var data = JsonConvert.DeserializeObject<SyncApprovalState>(json);
                if (data == null || data.SchemaVersion != CurrentSchemaVersion)
                    return new SyncApprovalState();
                if (data.AllowAll && !IsValidTimestamp(data.AllowAllGrantedUtc))
                    return new SyncApprovalState();

                var validatedProjects = new Dictionary<string, SyncProjectApproval>(StringComparer.Ordinal);
                if (data.Projects != null)
                {
                    foreach (var pair in data.Projects)
                    {
                        var item = pair.Value;
                        if (string.IsNullOrWhiteSpace(pair.Key)
                            || item == null
                            || !string.Equals(pair.Key, item.ProjectKey, StringComparison.Ordinal)
                            || !IsValidTimestamp(item.GrantedUtc))
                            return new SyncApprovalState();
                        validatedProjects[pair.Key] = item;
                    }
                }
                data.Projects = validatedProjects;
                return data;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                // Fail closed: missing, unreadable, or corrupt storage grants nothing.
                return new SyncApprovalState();
            }
        }

        /// <summary>
        /// Returns <see cref="ScopeAllowAll"/>, <see cref="ScopeAllowProject"/>, or <c>null</c>
        /// when the user must be asked.
        /// </summary>
        public string CheckAllowed(string centralPhysicalKey, string modelScopeKey)
        {
            var state = Load();
            if (state.AllowAll)
                return ScopeAllowAll;
            var key = ProjectKey(centralPhysicalKey, modelScopeKey);
            if (!string.IsNullOrEmpty(key) && state.Projects.ContainsKey(key))
                return ScopeAllowProject;
            return null;
        }

        public bool GrantProject(
            string centralPhysicalKey,
            string modelScopeKey,
            string modelTitle,
            string centralFileName,
            string client,
            string windowsUser,
            string revitUser,
            DateTimeOffset utcNow)
        {
            var key = ProjectKey(centralPhysicalKey, modelScopeKey);
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Either centralPhysicalKey or modelScopeKey is required.");

            return Update(state =>
            {
                state.Projects[key] = new SyncProjectApproval
                {
                    ProjectKey = key,
                    ModelScopeKey = TrimBounded(modelScopeKey, 128),
                    CentralPhysicalKey = TrimBounded(centralPhysicalKey, 256),
                    ModelTitle = TrimBounded(modelTitle, 200),
                    CentralFileName = SafeBasename(centralFileName),
                    GrantedUtc = utcNow.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                    Client = TrimBounded(client, 128),
                    WindowsUser = TrimBounded(windowsUser, 256),
                    RevitUser = TrimBounded(revitUser, 256)
                };
            });
        }

        public bool GrantAll(string client, string windowsUser, string revitUser, DateTimeOffset utcNow)
        {
            return Update(state =>
            {
                state.AllowAll = true;
                state.AllowAllGrantedUtc = utcNow.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                state.AllowAllClient = TrimBounded(client, 128);
                state.AllowAllWindowsUser = TrimBounded(windowsUser, 256);
                state.AllowAllRevitUser = TrimBounded(revitUser, 256);
            });
        }

        public bool RevokeProject(string centralPhysicalKey, string modelScopeKey)
        {
            var key = ProjectKey(centralPhysicalKey, modelScopeKey);
            if (string.IsNullOrEmpty(key)) return false;
            return Update(state => state.Projects.Remove(key));
        }

        public bool RevokeAll()
        {
            return Update(state =>
            {
                state.AllowAll = false;
                state.AllowAllGrantedUtc = null;
                state.AllowAllClient = null;
                state.AllowAllWindowsUser = null;
                state.AllowAllRevitUser = null;
            });
        }

        public bool ClearAll()
        {
            return Update(state =>
            {
                state.AllowAll = false;
                state.AllowAllGrantedUtc = null;
                state.AllowAllClient = null;
                state.AllowAllWindowsUser = null;
                state.AllowAllRevitUser = null;
                state.Projects.Clear();
            });
        }

        private bool Update(Action<SyncApprovalState> mutate)
        {
            using (var mutex = new Mutex(false, _mutexName))
            {
                var acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) return false;
                    var state = Load();
                    state.SchemaVersion = CurrentSchemaVersion;
                    if (state.Projects == null)
                        state.Projects = new Dictionary<string, SyncProjectApproval>(StringComparer.Ordinal);
                    mutate(state);
                    Write(state);
                    return true;
                }
                finally
                {
                    if (acquired) mutex.ReleaseMutex();
                }
            }
        }

        private void Write(SyncApprovalState state)
        {
            var directory = Path.GetDirectoryName(_path);
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, Path.GetFileName(_path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var bytes = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(state, Formatting.Indented));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(_path)) File.Replace(temporary, _path, null);
                        else File.Move(temporary, _path);
                        break;
                    }
                    catch (IOException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                    catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                }
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch { }
                }
            }
        }

        private static bool IsValidTimestamp(string value) =>
            !string.IsNullOrWhiteSpace(value)
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        private static string TrimBounded(string value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var cleaned = StripControl(value).Trim();
            if (cleaned.Length == 0) return null;
            return cleaned.Length <= maxLength ? cleaned : cleaned.Substring(0, maxLength);
        }

        internal static string SafeBasename(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var cleaned = StripControl(value).Trim();
            if (cleaned.Length == 0) return null;
            var lastSlash = Math.Max(cleaned.LastIndexOf('\\'), cleaned.LastIndexOf('/'));
            if (lastSlash == cleaned.Length - 1) return null;
            if (lastSlash >= 0)
                cleaned = cleaned.Substring(lastSlash + 1);
            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(cleaned.Length);
            for (var i = 0; i < cleaned.Length; i++)
            {
                var c = cleaned[i];
                if (Array.IndexOf(invalid, c) < 0)
                    builder.Append(c);
            }
            return TrimBounded(builder.ToString(), 200);
        }

        private static string StripControl(string value)
        {
            var chars = value.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
                if (char.IsControl(chars[i])) chars[i] = ' ';
            return new string(chars);
        }
    }

    public sealed class PendingSyncPreflight
    {
        public string ApprovalId { get; set; }
        public string ModelScopeKey { get; set; }
        public string CentralPhysicalKey { get; set; }
        public string ModelTitle { get; set; }
        public string CentralFileName { get; set; }
        public string ContentRevision { get; set; }
        public string NativeContextHash { get; set; }
        public string RequestHash { get; set; }
        public int RevitYear { get; set; }
        public DateTimeOffset ExpiresUtc { get; set; }
    }

    /// <summary>
    /// Short-lived in-memory store for preflighted <c>revit_save_sync(action="sync")</c>
    /// approval requests on elicitation-capable clients. Avoids creating <c>open</c> Issues
    /// incidents during normal interactive approval.
    /// </summary>
    public sealed class PendingSyncPreflightStore
    {
        public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);
        public const int MaxEntries = 64;

        private readonly object _gate = new object();
        private readonly Dictionary<string, PendingSyncPreflight> _entries = new Dictionary<string, PendingSyncPreflight>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset> _expiredIds = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private readonly Func<DateTimeOffset> _utcNow;

        public PendingSyncPreflightStore(Func<DateTimeOffset> utcNow = null)
        {
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        }

        public string Store(PendingSyncPreflight entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            var now = _utcNow();
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            var id = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            entry.ApprovalId = id;
            entry.ExpiresUtc = now + DefaultTtl;
            lock (_gate)
            {
                EvictExpiredLocked(now);
                while (_entries.Count >= MaxEntries)
                {
                    var oldest = _entries.OrderBy(kv => kv.Value.ExpiresUtc).First().Key;
                    _entries.Remove(oldest);
                }
                _entries[id] = entry;
            }
            return id;
        }

        public bool TryConsume(string approvalId, out PendingSyncPreflight entry) =>
            TryConsume(approvalId, out entry, out _);

        public bool TryConsume(string approvalId, out PendingSyncPreflight entry, out bool expired)
        {
            entry = null;
            expired = false;
            if (string.IsNullOrWhiteSpace(approvalId)) return false;
            var now = _utcNow();
            lock (_gate)
            {
                EvictExpiredLocked(now);
                if (!_entries.TryGetValue(approvalId, out var found))
                {
                    if (_expiredIds.Remove(approvalId))
                        expired = true;
                    return false;
                }
                _entries.Remove(approvalId);
                entry = found;
                return true;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
                _expiredIds.Clear();
            }
        }

        private void EvictExpiredLocked(DateTimeOffset now)
        {
            List<string> expired = null;
            foreach (var kv in _entries)
            {
                if (kv.Value.ExpiresUtc <= now)
                    (expired ?? (expired = new List<string>())).Add(kv.Key);
            }
            if (expired != null)
            {
                foreach (var key in expired)
                {
                    var expiresUtc = _entries[key].ExpiresUtc;
                    _entries.Remove(key);
                    _expiredIds[key] = expiresUtc;
                }
            }

            if (_expiredIds.Count > 0)
            {
                var cutoff = now - TimeSpan.FromHours(24);
                List<string> old = null;
                foreach (var kv in _expiredIds)
                {
                    if (kv.Value <= cutoff)
                        (old ?? (old = new List<string>())).Add(kv.Key);
                }
                if (old != null)
                {
                    foreach (var key in old) _expiredIds.Remove(key);
                }
                while (_expiredIds.Count > MaxEntries * 2)
                {
                    var oldest = _expiredIds.OrderBy(kv => kv.Value).First().Key;
                    _expiredIds.Remove(oldest);
                }
            }
        }
    }
}
