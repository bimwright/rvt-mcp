using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Failures
{
    // The plugin writes incidents and decisions. A missing ledger file is created empty
    // so a reader is not treated as a storage lock. An existing file is never replaced.
    public sealed class FailureLedgerStore
    {
        private readonly bool _readOnly;
        private readonly HashSet<string> _uncertainScopes = new HashSet<string>(StringComparer.Ordinal);
        private readonly object _sync = new object();
        private string _resetGeneration;
        /// <summary>Receives the type and message of a swallowed write failure. The plugin points it at its local debug log.</summary>
        public static Action<string> Diagnostic;
        public string DatabasePath { get; }
        public static string DefaultPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp", "failures", "ledger.db"); } }
        private string PendingPath { get { return Path.Combine(Path.GetDirectoryName(DatabasePath), "pending"); } }
        private string QuarantinePath { get { return Path.Combine(Path.GetDirectoryName(DatabasePath), "quarantine"); } }
        public FailureLedgerStore(string dbPath = null, bool readOnly = false)
        { DatabasePath = Path.GetFullPath(dbPath ?? DefaultPath); _readOnly = readOnly; }

        private void Writer() { if (_readOnly) throw new InvalidOperationException("Failure ledger is read-only."); }
        private SqliteConnection Open(bool write)
        {
            SQLitePCL.Batteries_V2.Init();
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
                DataSource = DatabasePath, Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly,
                Pooling = false, DefaultTimeout = 1 }.ToString());
            connection.Open();
            Execute(connection, null, "PRAGMA busy_timeout=500; PRAGMA foreign_keys=ON;");
            return connection;
        }
        public void Initialize()
        {
            Writer(); CreateOrMigrate();
        }
        // Readers may create the file when it is absent. They still cannot migrate or replace one that exists.
        private void EnsureDatabaseFile()
        {
            if (File.Exists(DatabasePath)) return;
            lock (_sync)
            {
                if (File.Exists(DatabasePath)) return;
                CreateOrMigrate();
            }
        }
        private void CreateOrMigrate()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath));
            using (var c = Open(true))
            {
                if (Convert.ToInt32(Scalar(c, null, "PRAGMA user_version;")) > 1) throw new InvalidOperationException("Unsupported failure ledger version.");
                Execute(c, null, "PRAGMA journal_mode=WAL;");
                Execute(c, null, @"
CREATE TABLE IF NOT EXISTS models(scope TEXT PRIMARY KEY,physical_key TEXT UNIQUE,model_key TEXT,title TEXT,transient INTEGER NOT NULL,revision INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS model_aliases(scope TEXT NOT NULL REFERENCES models(scope),model_key TEXT NOT NULL,PRIMARY KEY(scope,model_key));
CREATE TABLE IF NOT EXISTS physical_aliases(physical_key TEXT PRIMARY KEY,scope TEXT NOT NULL REFERENCES models(scope));
CREATE TABLE IF NOT EXISTS identity_candidates(scope TEXT NOT NULL REFERENCES models(scope),candidate_scope TEXT NOT NULL REFERENCES models(scope),PRIMARY KEY(scope,candidate_scope));
CREATE TABLE IF NOT EXISTS operations(id TEXT PRIMARY KEY,host TEXT,execution TEXT NOT NULL,outcome TEXT NOT NULL,review_required INTEGER NOT NULL DEFAULT 1,updated TEXT NOT NULL,payload TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS operation_scopes(operation_id TEXT NOT NULL REFERENCES operations(id),scope TEXT NOT NULL REFERENCES models(scope),PRIMARY KEY(operation_id,scope));
CREATE TABLE IF NOT EXISTS incidents(seq INTEGER PRIMARY KEY AUTOINCREMENT,id TEXT NOT NULL UNIQUE,operation_id TEXT NOT NULL REFERENCES operations(id),scope TEXT NOT NULL REFERENCES models(scope),state TEXT NOT NULL,created TEXT NOT NULL,payload TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_incidents_scope ON incidents(scope,seq);
CREATE TABLE IF NOT EXISTS failure_messages(incident_id TEXT NOT NULL REFERENCES incidents(id),sequence INTEGER NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(incident_id,sequence));
CREATE TABLE IF NOT EXISTS failure_elements(incident_id TEXT NOT NULL REFERENCES incidents(id),element_id INTEGER NOT NULL,PRIMARY KEY(incident_id,element_id));
CREATE INDEX IF NOT EXISTS ix_failure_elements ON failure_elements(element_id,incident_id);
CREATE TABLE IF NOT EXISTS decisions(id TEXT PRIMARY KEY,scope TEXT NOT NULL REFERENCES models(scope),incident_id TEXT,created TEXT NOT NULL,payload TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS operation_reviews(operation_id TEXT NOT NULL REFERENCES operations(id),scope TEXT NOT NULL REFERENCES models(scope),decision_id TEXT NOT NULL,PRIMARY KEY(operation_id,scope));
CREATE TABLE IF NOT EXISTS rules(id TEXT PRIMARY KEY,scope TEXT NOT NULL REFERENCES models(scope),enabled INTEGER NOT NULL,payload TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS grants(id TEXT PRIMARY KEY,scope TEXT NOT NULL REFERENCES models(scope),enabled INTEGER NOT NULL,consumed_operation TEXT,payload TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS recovered(id TEXT PRIMARY KEY);
PRAGMA user_version=1;");
                bool hasReview = false;
                using (var columns = Command(c, null, "PRAGMA table_info(operations);"))
                using (var reader = columns.ExecuteReader()) while (reader.Read()) if (reader.GetString(1) == "review_required") hasReview = true;
                if (!hasReview) Execute(c, null, "ALTER TABLE operations ADD COLUMN review_required INTEGER NOT NULL DEFAULT 1;");
                using (var tx = c.BeginTransaction())
                {
                    if (!HasModelKindColumn(c, tx)) Execute(c, tx, "ALTER TABLE models ADD COLUMN is_family_document INTEGER;");
                    tx.Commit();
                }
            }
        }
        private void EnsureInitialized() { Writer(); EnsureDatabaseFile(); }

        public FailureModel ResolveModel(FailureModelIdentity identity)
        {
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            EnsureInitialized();
            var physical = identity.IsTransient ? null : identity.PhysicalKey;
            if (physical != null) FailureCapture.RequireKey(physical, "physical key");
            string scope;
            using (var c = Open(true))
            using (var tx = c.BeginTransaction())
            {
                if (physical == null && !string.IsNullOrEmpty(identity.KnownScopeKey))
                {
                    // Lost identity evidence must not turn a known unresolved model into a fresh scope.
                    FailureCapture.RequireKey(identity.KnownScopeKey, "known scope key");
                    var known = ReadModel(c, tx, identity.KnownScopeKey);
                    if (known != null)
                    {
                        UpdateModelKind(c, tx, known.ModelScopeKey, identity.IsFamilyDocument);
                        if (known.IsTransient && !identity.IsTransient) LinkUncertainIdentity(c, tx, known.ModelScopeKey, identity);
                        tx.Commit(); return known;
                    }
                }
                if (physical != null)
                    scope = Scalar(c, tx, "SELECT scope FROM physical_aliases WHERE physical_key=$p;", "$p", physical) as string
                        ?? FailureCapture.Fingerprint("physical:" + physical);
                else
                {
                    FailureCapture.RequireKey(identity.HostInstanceId, "host instance");
                    FailureCapture.RequireKey(identity.LiveDocumentId, "live document");
                    scope = FailureCapture.Fingerprint("session:" + identity.HostInstanceId + ":" + identity.LiveDocumentId);
                }
                Execute(c, tx, "INSERT OR IGNORE INTO models(scope,physical_key,model_key,title,transient) VALUES($s,$p,$m,$t,$x);",
                    "$s", scope, "$p", physical, "$m", SafeKey(identity.ModelKey), "$t", FailureCapture.SafeText(identity.Title, 256), "$x", physical == null ? 1 : 0);
                Execute(c, tx, "UPDATE models SET title=$t,model_key=COALESCE($m,model_key) WHERE scope=$s;",
                    "$s", scope, "$m", SafeKey(identity.ModelKey), "$t", FailureCapture.SafeText(identity.Title, 256));
                UpdateModelKind(c, tx, scope, identity.IsFamilyDocument);
                if (!string.IsNullOrEmpty(identity.ModelKey))
                    Execute(c, tx, "INSERT OR IGNORE INTO model_aliases(scope,model_key) VALUES($s,$m);", "$s", scope, "$m", SafeKey(identity.ModelKey));
                if (physical == null && !identity.IsTransient) LinkUncertainIdentity(c, tx, scope, identity);
                var model = ReadModel(c, tx, scope); tx.Commit(); return model;
            }
        }
        private void LinkUncertainIdentity(SqliteConnection c, SqliteTransaction tx, string scope, FailureModelIdentity identity)
        {
            if (string.IsNullOrEmpty(identity.ModelKey)) return;
            var candidates = new List<string>();
            using (var cmd = Command(c, tx, @"SELECT DISTINCT a.scope FROM model_aliases a JOIN models m ON m.scope=a.scope
WHERE a.model_key=$k AND m.transient=0 AND a.scope!=$s;", "$k", identity.ModelKey, "$s", scope))
            using (var reader = cmd.ExecuteReader()) while (reader.Read()) candidates.Add(reader.GetString(0));
            foreach (var candidate in candidates)
                Execute(c, tx, "INSERT OR IGNORE INTO identity_candidates(scope,candidate_scope) VALUES($s,$c);", "$s", scope, "$c", candidate);
            var unresolved = candidates.Where(candidate => HasDatabaseBlocker(c, tx, candidate, null) || PendingFor(candidate) || IsUncertain(candidate)).ToList();
            if (unresolved.Count == 0) return;
            var operationId = FailureCapture.Fingerprint("identity-uncertain:" + scope);
            if (Scalar(c, tx, "SELECT 1 FROM operations WHERE id=$i;", "$i", operationId) != null) return;
            var operation = new FailureOperation { OperationId = operationId, HostInstanceId = identity.HostInstanceId, Tool = "identity_resolution",
                ModelScopeKeys = new List<string> { scope }, Execution = "completed", Outcome = "unknown", Complete = false, RequiresReview = true };
            WriteOperation(c, tx, operation);
            WriteIncident(c, tx, new FailureIncident { IncidentId = FailureCapture.Fingerprint("identity-incident:" + scope), OperationId = operationId,
                ModelScopeKey = scope, ModelTitle = FailureCapture.SafeText(identity.Title, 256), Source = "identity_resolution", Action = "identity_uncertain",
                State = "open", Complete = false, RelatedModelScopeKeys = unresolved,
                NativeContextDescription = "Physical file identity is unavailable. This document may match a model with unresolved work. Restore file identity or review the related model issues before continuing; no rules were inherited." });
        }
        private bool IsUncertain(string scope) { lock (_sync) return _uncertainScopes.Contains(scope); }
        private static List<string> CandidateScopes(SqliteConnection c, SqliteTransaction tx, string scope)
        {
            var scopes = new List<string> { scope };
            using (var cmd = Command(c, tx, "SELECT candidate_scope FROM identity_candidates WHERE scope=$s;", "$s", scope))
            using (var reader = cmd.ExecuteReader()) while (reader.Read()) scopes.Add(reader.GetString(0));
            return scopes;
        }
        private static List<string> InverseCandidateScopes(SqliteConnection c, SqliteTransaction tx, string scope)
        {
            var scopes = new List<string>();
            using (var cmd = Command(c, tx, "SELECT scope FROM identity_candidates WHERE candidate_scope=$s;", "$s", scope))
            using (var reader = cmd.ExecuteReader()) while (reader.Read()) scopes.Add(reader.GetString(0));
            return scopes;
        }
        private static List<string> ConflictingScopes(SqliteConnection c, SqliteTransaction tx, string scope)
        {
            // Ambiguity is not transitive identity. Two operations conflict when their possible-file sets overlap.
            // Q={K1,K2} conflicts with either file, but proven K1 and K2 remain independent of each other.
            // Candidate edges are always transient -> persistent, so inverse lookup finds every overlapping sibling.
            var possibleFiles = CandidateScopes(c, tx, scope);
            var conflicts = new HashSet<string>(possibleFiles, StringComparer.Ordinal);
            foreach (var file in possibleFiles)
                foreach (var possibleDocument in InverseCandidateScopes(c, tx, file)) conflicts.Add(possibleDocument);
            return conflicts.OrderBy(s => s, StringComparer.Ordinal).ToList();
        }
        // Legacy review classification: uncertainty needs review, while a complete rollback is informational.
        // These queries retain identity/review evidence; they do not decide admission of new commands.
        private const string CleanRollback = "(json_extract(payload,'$.action') IN ('rolled_back','cancelled') AND json_extract(payload,'$.complete')=1)";
        private const string BlockingIncident = "state='open' AND NOT " + CleanRollback;
        private static bool HasDatabaseBlocker(SqliteConnection c, SqliteTransaction tx, string scope, string excludedOperation, bool excludeDerivedIdentity = false)
        {
            return Scalar(c, tx, @"SELECT 1 FROM incidents WHERE scope=$s AND " + BlockingIncident + @" AND ($d IS NULL OR operation_id!=$d)
UNION SELECT 1 FROM operations o JOIN operation_scopes s ON s.operation_id=o.id
WHERE s.scope=$s AND ($x IS NULL OR o.id!=$x) AND (o.execution!='completed' OR o.review_required=1)
AND ($d IS NULL OR o.id!=$d)
AND NOT ((o.execution='completed' OR o.execution='interrupted_unknown') AND EXISTS
(SELECT 1 FROM operation_reviews r WHERE r.operation_id=o.id AND r.scope=s.scope)) LIMIT 1;", "$s", scope, "$x", excludedOperation,
                "$d", excludeDerivedIdentity ? FailureCapture.Fingerprint("identity-uncertain:" + scope) : null) != null;
        }
        private static string SafeKey(string value) { if (value != null) FailureCapture.RequireKey(value, "identifier"); return value; }
        // Only the native successful ordinary-save callback can supply same-live-document/same-path proof.
        // A SaveAs/copy must never call this method; a path or lineage match alone is not proof.
        public FailurePersistenceResult RecordPhysicalAlias(string existingScope, string newPhysicalKey)
        {
            FailureCapture.RequireKey(existingScope, "existing model scope"); FailureCapture.RequireKey(newPhysicalKey, "physical key");
            return Persist("physical_alias", new { ModelScopeKey = existingScope, PhysicalKey = newPhysicalKey },
                new[] { existingScope, FailureCapture.Fingerprint("physical:" + newPhysicalKey) },
                (c, tx) => WritePhysicalAlias(c, tx, existingScope, newPhysicalKey));
        }
        private sealed class PermanentPhysicalAliasException : InvalidOperationException
        {
            internal readonly bool PermanentInvalidScope;
            internal PermanentPhysicalAliasException(string message, bool permanentInvalidScope) : base(message)
            {
                PermanentInvalidScope = permanentInvalidScope;
            }
        }
        private static void WritePhysicalAlias(SqliteConnection c, SqliteTransaction tx, string scope, string physical)
        {
            var model = ReadModel(c, tx, scope);
            if (model == null || model.IsTransient)
                throw new PermanentPhysicalAliasException("A persistent existing model is required for a physical alias.", permanentInvalidScope: true);
            var existing = Scalar(c, tx, "SELECT scope FROM models WHERE physical_key=$p UNION SELECT scope FROM physical_aliases WHERE physical_key=$p;", "$p", physical) as string;
            if (existing != null && existing != scope)
                throw new PermanentPhysicalAliasException("Physical file already belongs to another model scope.", permanentInvalidScope: false);
            Execute(c, tx, "INSERT OR IGNORE INTO physical_aliases(physical_key,scope) VALUES($p,$s);", "$p", physical, "$s", scope);
            Execute(c, tx, "UPDATE models SET revision=revision+1 WHERE scope=$s;", "$s", scope);
        }
        private static FailureModel ReadModel(SqliteConnection c, SqliteTransaction tx, string scope)
        {
            using (var command = Command(c, tx, "SELECT scope,model_key,title,transient,revision FROM models WHERE scope=$s;", "$s", scope))
            using (var reader = command.ExecuteReader()) return reader.Read() ? Model(reader) : null;
        }
        private static FailureModel Model(SqliteDataReader r)
        { return new FailureModel { ModelScopeKey = r.GetString(0), ModelKey = r.IsDBNull(1) ? null : r.GetString(1), Title = r.IsDBNull(2) ? null : r.GetString(2), IsTransient = r.GetInt32(3) != 0, Revision = r.GetInt64(4) }; }
        public List<FailureModel> GetModels()
        {
            var results = new List<FailureModel>(); EnsureDatabaseFile();
            using (var c = Open(false)) using (var cmd = Command(c, null, "SELECT scope,model_key,title,transient,revision FROM models ORDER BY title,scope;"))
            using (var r = cmd.ExecuteReader()) while (r.Read()) results.Add(Model(r));
            return results;
        }

        private static bool HasModelKindColumn(SqliteConnection c, SqliteTransaction tx)
        {
            using (var cmd = Command(c, tx, "PRAGMA table_info(models);"))
            using (var reader = cmd.ExecuteReader())
                while (reader.Read()) if (reader.GetString(1) == "is_family_document") return true;
            return false;
        }

        private static void UpdateModelKind(SqliteConnection c, SqliteTransaction tx, string scope, bool? isFamily)
        {
            if (isFamily.HasValue && HasModelKindColumn(c, tx))
                Execute(c, tx, "UPDATE models SET is_family_document=$f WHERE scope=$s;", "$s", scope, "$f", isFamily.Value ? 1 : 0);
        }

        // Use the incident's host year, falling back to its operation for older receipts.
        private const string IncidentRevitYear = "COALESCE(NULLIF(json_extract(i.payload,'$.revitYear'),0),NULLIF(json_extract(o.payload,'$.revitYear'),0),0)";

        public List<FailureIssueModel> GetIssueModels(string state = null)
        {
            ValidateState(state);
            var result = new List<FailureIssueModel>();
            EnsureDatabaseFile();
            using (var c = Open(false))
            {
                var kind = HasModelKindColumn(c, null) ? "m.is_family_document" : "NULL";
                using (var cmd = Command(c, null, @"SELECT m.scope,
COALESCE(NULLIF(trim(m.title),''),MAX(NULLIF(trim(json_extract(i.payload,'$.modelTitle')),''))),"
                    + IncidentRevitYear + "," + kind + @",COUNT(*)
FROM models m JOIN incidents i ON i.scope=m.scope JOIN operations o ON o.id=i.operation_id
WHERE ($st IS NULL OR i.state=$st)
GROUP BY m.scope," + IncidentRevitYear + " ORDER BY 2 COLLATE NOCASE,3 DESC,m.scope;", "$st", state))
                using (var r = cmd.ExecuteReader()) while (r.Read()) result.Add(new FailureIssueModel {
                    ModelScopeKey = r.GetString(0), Title = r.IsDBNull(1) ? null : r.GetString(1),
                    RevitYear = r.GetInt32(2), IsFamilyDocument = r.IsDBNull(3) ? (bool?)null : r.GetInt32(3) != 0,
                    IssueCount = r.GetInt64(4)
                });
            }
            return result;
        }

        public string BackupFolder { get { return Path.Combine(Path.GetDirectoryName(DatabasePath), "backups"); } }
        public bool HasPendingRecords() { return Directory.Exists(PendingPath) && Directory.EnumerateFiles(PendingPath, "*.json").Any(); }

        // Shared for the lifetime of an MCP operation; Reset takes the same file exclusively across Revit hosts.
        public IDisposable BeginActivity(string operationId = null)
        {
            Writer(); var ledger = OpenActivity(false);
            if (operationId == null) return ledger;
            try
            {
                FailureCapture.RequireKey(operationId, "operation ID");
                var folder = Path.Combine(Path.GetDirectoryName(DatabasePath), "active");
                Directory.CreateDirectory(folder);
                var operation = new FileStream(Path.Combine(folder, operationId + ".lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                return new OperationActivity(ledger, operation);
            }
            catch { ledger.Dispose(); throw; }
        }

        private sealed class OperationActivity : IDisposable
        {
            private readonly IDisposable _ledger, _operation;
            internal OperationActivity(IDisposable ledger, IDisposable operation) { _ledger = ledger; _operation = operation; }
            public void Dispose() { try { _operation.Dispose(); } finally { _ledger.Dispose(); } }
        }

        private bool IsOperationActive(string operationId)
        {
            var path = Path.Combine(Path.GetDirectoryName(DatabasePath), "active", operationId + ".lock");
            if (!File.Exists(path)) return false;
            try { using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33) { return true; }
            catch (FileNotFoundException) { return false; }
        }
        private FileStream OpenActivity(bool exclusive)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath));
            try { return new FileStream(DatabasePath + ".activity", FileMode.OpenOrCreate, FileAccess.ReadWrite, exclusive ? FileShare.None : FileShare.ReadWrite); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33)
            { throw new InvalidOperationException("FAILURE_RESET_BUSY", ex); }
        }

        // The generation is committed with the reset so other open hosts can discard stale identities and gates.
        public string RefreshResetState()
        {
            lock (_sync)
            {
                EnsureDatabaseFile();
                string generation;
                using (var c = Open(false))
                    generation = Scalar(c, null, "SELECT 1 FROM sqlite_master WHERE type='table' AND name='reset_state';") == null
                        ? null : Scalar(c, null, "SELECT generation FROM reset_state WHERE id=1;") as string;
                if (generation != _resetGeneration) { _uncertainScopes.Clear(); _resetGeneration = generation; }
                return generation;
            }
        }

        /// <summary>Counts what a reset would clear. <paramref name="alsoBlocked"/> adds unresolved in-memory review scopes.</summary>
        public FailureLedgerSummary GetSummary(IEnumerable<string> alsoBlocked = null)
        {
            var summary = new FailureLedgerSummary();
            RefreshResetState();
            var blocked = new HashSet<string>(alsoBlocked ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            using (var c = Open(false))
            {
                summary.IssueCount = Convert.ToInt64(Scalar(c, null, "SELECT COUNT(*) FROM incidents;"));
                summary.OpenIssueCount = Convert.ToInt64(Scalar(c, null, "SELECT COUNT(*) FROM incidents WHERE state='open';"));
                summary.ModelCount = Convert.ToInt32(Scalar(c, null, "SELECT COUNT(DISTINCT scope) FROM incidents;"));
                var scopes = new List<string>();
                using (var cmd = Command(c, null, "SELECT scope FROM models;"))
                using (var reader = cmd.ExecuteReader()) while (reader.Read()) scopes.Add(reader.GetString(0));
                // Reuse the read connection and reset-generation check across all models.
                foreach (var scope in scopes) if (GetGate(c, scope, null).Blocked) blocked.Add(scope);
            }
            summary.BlockedModelCount = blocked.Count;
            return summary;
        }

        // Copies the ledger and archives the entire pending folder before clearing records under the same write lock.
        // The file and schema stay in place, so the gateway's readers never see a missing or swapped file.
        public string Reset(DateTime localTime)
        {
            Writer();
            lock (_sync)
            using (OpenActivity(true))
            {
                EnsureInitialized();
                Directory.CreateDirectory(BackupFolder);
                var stamp = "ledger-" + localTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                var backup = Path.Combine(BackupFolder, stamp + ".db");
                for (var n = 2; File.Exists(backup) || Directory.Exists(backup + ".pending") || Directory.Exists(backup + ".quarantine"); n++)
                    backup = Path.Combine(BackupFolder, stamp + "-" + n + ".db");
                bool movedPending = false, movedQuarantine = false;
                var generation = Guid.NewGuid().ToString("N");
                try
                {
                    using (var c = Open(true))
                    using (var tx = c.BeginTransaction())
                    {
                        // No other database writer can commit while the snapshot and clear are in progress.
                        using (var source = Open(true)) Execute(source, null, "VACUUM INTO $p;", "$p", backup);
                        if (Directory.Exists(PendingPath)) { Directory.Move(PendingPath, backup + ".pending"); movedPending = true; }
                        if (Directory.Exists(QuarantinePath)) { Directory.Move(QuarantinePath, backup + ".quarantine"); movedQuarantine = true; }
                        var tables = new List<string>();
                        // Our schema creates parents before dependents. Clearing dependents first
                        // avoids repeated foreign-key scans over populated child tables.
                        using (var cmd = Command(c, tx, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name!='reset_state' ORDER BY rowid DESC;"))
                        using (var r = cmd.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
                        Execute(c, tx, "PRAGMA defer_foreign_keys=ON;");
                        foreach (var table in tables) Execute(c, tx, "DELETE FROM \"" + table + "\";");
                        Execute(c, tx, "DELETE FROM sqlite_sequence;");
                        Execute(c, tx, "CREATE TABLE IF NOT EXISTS reset_state(id INTEGER PRIMARY KEY CHECK(id=1),generation TEXT NOT NULL);");
                        Execute(c, tx, "INSERT OR REPLACE INTO reset_state(id,generation) VALUES(1,$g);", "$g", generation);
                        tx.Commit();
                    }
                }
                catch (Exception resetError)
                {
                    // Restore pending and quarantine folders on a failed clear; the SQLite transaction has already rolled back.
                    var restoreErrors = new List<Exception>();
                    if (movedPending)
                    {
                        try { Directory.Move(backup + ".pending", PendingPath); }
                        catch (Exception restoreError) { restoreErrors.Add(restoreError); }
                    }
                    if (movedQuarantine)
                    {
                        try { Directory.Move(backup + ".quarantine", QuarantinePath); }
                        catch (Exception restoreError) { restoreErrors.Add(restoreError); }
                    }
                    if (restoreErrors.Count > 0)
                    {
                        restoreErrors.Insert(0, resetError);
                        throw new IOException("Reset failed; archived pending/quarantine records remain beside " + backup, new AggregateException(restoreErrors));
                    }
                    throw;
                }
                _uncertainScopes.Clear();
                _resetGeneration = generation;
                if (!RvtMcp.Plugin.LogRetentionPolicy.KeepAll) PruneBackups(BackupFolder, backup, KeptResetBackups);
                return backup;
            }
        }

        /// <summary>Reset backups kept in <see cref="BackupFolder"/>; <c>BIMWRIGHT_KEEP_ALL_LOGS</c> keeps every one.</summary>
        public const int KeptResetBackups = 5;

        private static readonly System.Text.RegularExpressions.Regex ResetBackupName = new System.Text.RegularExpressions.Regex(
            @"^ledger-\d{8}-\d{6}(-\d+)?\.db$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Keeps the newest <paramref name="keep"/> reset backups (including <paramref name="current"/>) and deletes older
        /// ones with their archived <c>.pending</c> folder. Only names Reset creates are touched. Never throws: the reset
        /// already succeeded, and a locked old backup must not fail it.
        /// </summary>
        internal static int PruneBackups(string folder, string current, int keep)
        {
            var deleted = 0;
            try
            {
                if (!Directory.Exists(folder)) return 0;
                var backups = new DirectoryInfo(folder).GetFiles("ledger-*.db")
                    .Where(f => ResetBackupName.IsMatch(f.Name) && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderByDescending(f => string.Equals(f.FullName, current, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal).ToList();
                foreach (var old in backups.Skip(Math.Max(1, keep)))
                {
                    try
                    {
                        var pending = old.FullName + ".pending";
                        if (Directory.Exists(pending)) Directory.Delete(pending, true);
                        var quarantine = old.FullName + ".quarantine";
                        if (Directory.Exists(quarantine)) Directory.Delete(quarantine, true);
                        old.Delete();
                        deleted++;
                    }
                    catch { }
                }
            }
            catch { }
            return deleted;
        }

        public FailurePersistenceResult SaveOperation(FailureOperation operation)
        {
            var safe = PrepareOperation(operation);
            return Persist("operation", safe, safe.ModelScopeKeys, (c, tx) => WriteOperation(c, tx, safe));
        }
        // Only a live operation can hold a reservation. Historical incidents, pending captures and stale running rows are advisory.
        public FailurePersistenceResult ReserveOperation(FailureOperation operation)
        {
            var safe = PrepareOperation(operation);
            return Persist("operation", safe, safe.ModelScopeKeys, (c, tx) =>
            {
                foreach (var scope in safe.ModelScopeKeys)
                {
                    foreach (var candidate in ConflictingScopes(c, tx, scope))
                    {
                        var operations = new List<string>();
                        using (var cmd = Command(c, tx, @"SELECT o.id FROM operations o JOIN operation_scopes s ON s.operation_id=o.id
WHERE s.scope=$s AND o.id!=$i AND o.execution!='completed' AND o.execution!='interrupted_unknown';", "$s", candidate, "$i", safe.OperationId))
                        using (var reader = cmd.ExecuteReader()) while (reader.Read()) operations.Add(reader.GetString(0));
                        if (operations.Any(IsOperationActive)) throw new OperationBusyException();
                    }
                }
                WriteOperation(c, tx, safe);
            });
        }
        private sealed class OperationBusyException : Exception { }
        private static FailureOperation PrepareOperation(FailureOperation operation)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            FailureCapture.RequireKey(operation.OperationId, "operation ID");
            operation.ModelScopeKeys.ForEach(s => FailureCapture.RequireKey(s, "model scope key"));
            var safe = FailureJson.Deserialize<FailureOperation>(FailureJson.Serialize(operation));
            safe.Tool = FailureCapture.SafeText(safe.Tool, 128); safe.RequestHash = SafeKey(safe.RequestHash);
            // Never store an arbitrary command result. Only the explicit receipts/status fields are retained.
            if (safe.FinalResult != null)
            {
                var result = new JObject();
                foreach (var name in new[] { "success", "error", "_failure", "_operation", "_changes", "_history" })
                    if (safe.FinalResult[name] != null) result[name] = safe.FinalResult[name].DeepClone();
                if (safe.FinalResult["_report_capture"] is JObject reportCapture)
                    RvtMcp.Plugin.SafetyResponseMetadata.Attach(result, new JObject { ["_report_capture"] = reportCapture });
                RedactResult(result);
                if (safe.FinalResult["_task"] is JObject task) result["_task"] = RvtMcp.Scripting.ScriptTelemetry.BoundTask(task);
                if (safe.FinalResult["_script"] is JObject script) result["_script"] = RvtMcp.Scripting.ScriptTelemetry.BoundScript(script);
                var json = result.ToString(Newtonsoft.Json.Formatting.None);
                safe.FinalResult = Encoding.UTF8.GetByteCount(json) <= 4096 ? result : CompactFinalResult(result, safe);
            }
            return safe;
        }
        private static void RedactResult(JToken token)
        {
            if (token is JObject obj)
                foreach (var property in obj.Properties().ToList())
                {
                    if (new[] { "code", "arguments", "args", "token", "path", "physicalKey", "identity" }.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) property.Remove();
                    else RedactResult(property.Value);
                }
            else if (token is JArray array) foreach (var child in array) RedactResult(child);
            else if (token is JValue value && value.Type == JTokenType.String) value.Value = FailureCapture.SafeText((string)value.Value);
        }
        private static JObject CompactFinalResult(JObject result, FailureOperation op)
        {
            var compact = new JObject { ["complete"] = false, ["operationId"] = op.OperationId, ["outcome"] = op.Outcome };
            if (result["success"] is JValue success) compact["success"] = success.DeepClone();
            if (result["error"] != null) compact["error"] = FailureCapture.SafeText(result["error"].ToString(), 256);
            if (result["_task"] is JObject task) compact["_task"] = RvtMcp.Scripting.ScriptTelemetry.BoundTask(task, compact: true);
            if (result["_script"] is JObject script) compact["_script"] = RvtMcp.Scripting.ScriptTelemetry.BoundScript(script);
            foreach (var receiptName in new[] { "_failure", "_operation", "_changes", "_history" })
            {
                if (!(result[receiptName] is JObject receipt)) continue;
                var retained = new JObject();
                foreach (var field in new[] { "schemaVersion", "operationId", "incidentIds", "modelScopeKey", "action", "outcome", "execution", "gate", "requiresReview", "warningPolicy", "persistence", "complete", "mutationApplied", "activeDocumentChanged", "activeModelBefore", "activeModelAfter", "messageCount", "countKind", "id", "callId", "recorded", "modelKey" })
                {
                    if (receipt[field] is JArray ids) retained[field] = new JArray(ids.Take(20));
                    else if (receipt[field] is JValue value) retained[field] = value.Type == JTokenType.String ? (JToken)FailureCapture.SafeText(value.Value<string>(), 64) : value.DeepClone();
                }
                retained["compacted"] = true; compact[receiptName] = retained;
            }
            if (result["_report_capture"] is JObject reportCapture)
                RvtMcp.Plugin.SafetyResponseMetadata.Attach(compact, new JObject { ["_report_capture"] = reportCapture });
            // Compact receipts. Preserve failure/operation first if unusually long IDs remain.
            if (Encoding.UTF8.GetByteCount(compact.ToString(Newtonsoft.Json.Formatting.None)) > 4096) { compact.Remove("_history"); compact.Remove("_changes"); compact.Remove("_report_capture"); }
            foreach (var name in new[] { "_failure", "_operation" })
                if (compact[name] is JObject receipt && receipt["incidentIds"] is JArray ids
                    && Encoding.UTF8.GetByteCount(compact.ToString(Newtonsoft.Json.Formatting.None)) > 4096)
                { receipt["incidentIds"] = new JArray(ids.Take(5)); receipt["incidentIdsComplete"] = false; }
            return compact;
        }
        private static void WriteOperation(SqliteConnection c, SqliteTransaction tx, FailureOperation op)
        {
            var requiresReview = op.RequiresReview || !op.Complete || op.Outcome == "unknown" && op.ObservationCoverage != "dynamic_code_unverified";
            Execute(c, tx, @"INSERT INTO operations(id,host,execution,outcome,review_required,updated,payload) VALUES($id,$h,$e,$o,$r,$u,$p)
ON CONFLICT(id) DO UPDATE SET execution=$e,outcome=$o,review_required=$r,updated=$u,payload=$p WHERE operations.updated <= $u;",
                "$id", op.OperationId, "$h", op.HostInstanceId, "$e", op.Execution, "$o", op.Outcome, "$r", requiresReview ? 1 : 0, "$u", Stamp(op.UpdatedUtc), "$p", FailureJson.Serialize(op));
            foreach (var scope in op.ModelScopeKeys.Distinct())
                Execute(c, tx, "INSERT OR IGNORE INTO operation_scopes(operation_id,scope) VALUES($i,$s);", "$i", op.OperationId, "$s", scope);
        }
        public FailurePersistenceResult RecordIncident(FailureIncident incident, IEnumerable<string> matchedGrantIds = null)
        {
            FailureCapture.RequireKey(incident?.IncidentId, "incident ID");
            FailureCapture.RequireKey(incident.OperationId, "operation ID");
            FailureCapture.RequireKey(incident.ModelScopeKey, "model scope key");
            var bounded = FailureCapture.Bound(incident);
            var agentAuthorization = bounded.State == "answered_by_agent" && bounded.Action == "dialog_answer_authorized";
            bounded.NativeContextDescription = FailureCapture.SafeText(bounded.NativeContextDescription, 512);
            var grants = (matchedGrantIds ?? bounded.GrantIds).Distinct().ToList();
            var acceptedByPolicy = bounded.State == "accepted_by_policy";
            return Persist("incident", bounded, new[] { bounded.ModelScopeKey }, (c, tx) =>
            {
                // A callback may repeat. The initial event and grant consumption are one durable transaction.
                if (Scalar(c, tx, "SELECT 1 FROM incidents WHERE id=$i;", "$i", bounded.IncidentId) != null) return;
                if (agentAuthorization && !bounded.Complete) throw new InvalidOperationException("Agent authorization capture is incomplete.");
                var priorBytes = Convert.ToInt64(Scalar(c, tx, "SELECT COALESCE(SUM(length(CAST(payload AS BLOB))),0) FROM incidents WHERE operation_id=$o;", "$o", bounded.OperationId));
                if (priorBytes + Encoding.UTF8.GetByteCount(FailureJson.Serialize(bounded)) > FailureCapture.MaxOperationBytes)
                {
                    bounded.OmittedMessageCount += bounded.Messages.Count; bounded.Messages.Clear(); bounded.Complete = false;
                    bounded.CountKind = "at_least"; bounded.State = "open"; bounded.Action = "capture_incomplete";
                    if (acceptedByPolicy || grants.Count > 0 || bounded.RuleIds.Count > 0 || agentAuthorization) throw new InvalidOperationException("Acceptance capture limit exceeded.");
                }
                if (acceptedByPolicy)
                {
                    var operation = ReadPayload<FailureOperation>(c, tx, "operations", bounded.OperationId);
                    if (operation?.WarningPolicy != WarningPolicyModes.AcceptAndLog || bounded.WarningPolicy != WarningPolicyModes.AcceptAndLog
                        || !bounded.Complete || bounded.CountKind != "exact" || bounded.OmittedMessageCount != 0 || bounded.OmittedElementCount != 0
                        || bounded.MessageCount == 0 || bounded.MessageCount != bounded.Messages.Count || grants.Count != 0 || bounded.RuleIds.Count != 0
                        || FailurePolicy.Evaluate(bounded.Messages, true, bounded.ModelScopeKey, bounded.RevitYear, bounded.OperationContext,
                            bounded.RequestHash, bounded.DocumentRevision, warningPolicy: bounded.WarningPolicy).Reason != "accepted_by_policy")
                        throw new InvalidOperationException("Policy acceptance requires complete captured warnings and an opted-in operation.");
                }
                if (bounded.RuleIds.Count > 0 || grants.Count > 0 && string.IsNullOrEmpty(bounded.NativeAction))
                {
                    var rules = bounded.RuleIds.Select(id => ReadPayload<FailureRule>(c, tx, "rules", id)).ToList();
                    bounded.RuleRevisions = rules.Where(r => r != null).ToDictionary(r => r.RuleId, r => r.Revision);
                    var availableGrants = grants.Select(id => ReadPayload<FailureGrant>(c, tx, "grants", id)).ToList();
                    var policy = EvaluateAcceptance(bounded, rules, availableGrants);
                    if (policy.Action != "continue") throw new InvalidOperationException("Acceptance no longer covers the captured failures.");
                }
                foreach (var grantId in grants)
                {
                    var grant = ReadPayload<FailureGrant>(c, tx, "grants", grantId);
                    if (grant == null || !grant.Enabled || grant.ConsumedOperationId != null || grant.ExpiresUtc <= DateTimeOffset.UtcNow
                        || grant.ModelScopeKey != bounded.ModelScopeKey) throw new InvalidOperationException("Grant is no longer valid.");
                    if (!string.IsNullOrEmpty(bounded.NativeAction) && FailurePolicy.MatchNativeGrant(new[] { grant }, bounded.ModelScopeKey,
                        bounded.RevitYear, bounded.NativeAction, bounded.NativeContextHash, bounded.RequestHash, bounded.DocumentRevision) == null)
                        throw new InvalidOperationException("Native grant no longer matches this attempt.");
                    grant.ConsumedOperationId = bounded.OperationId;
                    Execute(c, tx, "UPDATE grants SET consumed_operation=$o,payload=$p WHERE id=$i AND consumed_operation IS NULL;",
                        "$o", bounded.OperationId, "$p", FailureJson.Serialize(grant), "$i", grantId);
                }
                WriteIncident(c, tx, bounded);
            });
        }
        private static void WriteIncident(SqliteConnection c, SqliteTransaction tx, FailureIncident incident)
        {
            Execute(c, tx, "INSERT OR IGNORE INTO incidents(id,operation_id,scope,state,created,payload) VALUES($i,$o,$s,$st,$t,$p);",
                "$i", incident.IncidentId, "$o", incident.OperationId, "$s", incident.ModelScopeKey,
                "$st", incident.State, "$t", Stamp(incident.CreatedUtc), "$p", FailureJson.Serialize(incident));
            for (var i = 0; i < incident.Messages.Count; i++)
                Execute(c, tx, "INSERT OR IGNORE INTO failure_messages(incident_id,sequence,payload) VALUES($i,$n,$p);",
                    "$i", incident.IncidentId, "$n", i, "$p", FailureJson.Serialize(incident.Messages[i]));
            foreach (var id in incident.Messages.SelectMany(m => m.FailingElementIds.Concat(m.AdditionalElementIds)).Distinct())
                Execute(c, tx, "INSERT OR IGNORE INTO failure_elements(incident_id,element_id) VALUES($i,$e);", "$i", incident.IncidentId, "$e", id);
            Execute(c, tx, "UPDATE models SET revision=revision+1 WHERE scope=$s;", "$s", incident.ModelScopeKey);
        }

        // Issue-16 phase C. Written from the window probe thread, never from the operation's own UI-thread object:
        // a conditional update of one live row. Best effort: a failure only means the status shows no window.
        public bool MarkWindowWait(string operationId, JObject dialog)
        {
            var appearanceId = dialog?.Value<string>("appearanceId");
            if (string.IsNullOrEmpty(appearanceId)) return false;
            return UpdateWindowWait(operationId, op =>
            {
                if (op.Execution != "running" && op.Execution != "waiting_for_user") return false;
                op.Execution = "waiting_for_user";
                op.WindowDialog = (JObject)dialog.DeepClone();
                return true;
            });
        }

        // Only the appearance that set the wait can clear it; an event dialog or a newer window keeps its own state.
        public bool ClearWindowWait(string operationId, string appearanceId)
        {
            if (string.IsNullOrEmpty(appearanceId)) return false;
            return UpdateWindowWait(operationId, op =>
            {
                if (op.Execution != "waiting_for_user" || op.WindowDialog?.Value<string>("appearanceId") != appearanceId) return false;
                op.Execution = "running";
                op.WindowDialog = null;
                return true;
            });
        }

        private bool UpdateWindowWait(string operationId, Func<FailureOperation, bool> change)
        {
            try
            {
                FailureCapture.RequireKey(operationId, "operation ID");
                using (BeginActivity())
                {
                    Writer();
                    if (!File.Exists(DatabasePath)) return false;
                    using (var c = Open(true))
                    using (var tx = c.BeginTransaction())
                    {
                        var stamp = Scalar(c, tx, "SELECT updated FROM operations WHERE id=$i;", "$i", operationId) as string;
                        var op = stamp == null ? null : ReadPayload<FailureOperation>(c, tx, "operations", operationId);
                        if (op == null || !change(op)) return false;
                        // The observation keeps the row's timestamp and applies only to the row it read: any save by the
                        // operation itself, even one prepared earlier (its final result), still wins over the probe.
                        int changed;
                        using (var command = Command(c, tx, "UPDATE operations SET execution=$e,payload=$p WHERE id=$i AND updated=$u;",
                            "$e", op.Execution, "$p", FailureJson.Serialize(op), "$i", operationId, "$u", stamp))
                            changed = command.ExecuteNonQuery();
                        if (changed != 1) return false;
                        tx.Commit();
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Diagnostic?.Invoke("Failure ledger window update failed: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        public FailureOperation GetOperation(string operationId)
        {
            FailureCapture.RequireKey(operationId, "operation ID"); EnsureDatabaseFile();
            using (var c = Open(false)) return ReadPayload<FailureOperation>(c, null, "operations", operationId);
        }
        public List<FailureRule> GetRules(string scope) { return Policies<FailureRule>("rules", scope); }
        public List<FailureGrant> GetGrants(string scope) { return Policies<FailureGrant>("grants", scope); }
        private List<T> Policies<T>(string table, string scope)
        {
            FailureCapture.RequireKey(scope, "model scope key"); EnsureDatabaseFile(); var result = new List<T>();
            using (var c = Open(false)) using (var cmd = Command(c, null, "SELECT payload FROM " + table + " WHERE scope=$s ORDER BY id;", "$s", scope))
            using (var r = cmd.ExecuteReader()) while (r.Read()) result.Add(FailureJson.Deserialize<T>(r.GetString(0)));
            return result;
        }
        // Legacy API name: Blocked describes unresolved review findings, not an enforced dispatch gate.
        public FailureGate GetGate(string scope, string excludingOperationId = null)
        {
            FailureCapture.RequireKey(scope, "model scope key");
            RefreshResetState();
            using (var c = Open(false)) return GetGate(c, scope, excludingOperationId);
        }

        private FailureGate GetGate(SqliteConnection c, string scope, string excludingOperationId)
        {
            FailureCapture.RequireKey(scope, "model scope key");
            var gate = new FailureGate();
            lock (_sync) if (_uncertainScopes.Contains(scope)) { gate.Blocked = true; gate.Reason = "FAILURE_STORAGE_FAILED"; }
            if (PendingFor(scope)) { gate.Blocked = true; gate.Reason = "FAILURE_STORAGE_FAILED"; }
            {
                var model = ReadModel(c, null, scope); gate.Revision = model?.Revision ?? 0;
                foreach (var candidate in ConflictingScopes(c, null, scope))
                {
                    if (candidate != scope && (HasDatabaseBlocker(c, null, candidate, excludingOperationId, true) || PendingFor(candidate) || IsUncertain(candidate)))
                    { gate.Blocked = true; gate.Reason = "FAILURE_IDENTITY_UNCERTAIN"; }
                    var derivedOperation = candidate == scope ? null : FailureCapture.Fingerprint("identity-uncertain:" + candidate);
                    using (var cmd = Command(c, null, "SELECT id FROM incidents WHERE scope=$s AND " + BlockingIncident + " AND ($d IS NULL OR operation_id!=$d) ORDER BY seq;", "$s", candidate, "$d", derivedOperation))
                    using (var r = cmd.ExecuteReader()) while (r.Read()) gate.IncidentIds.Add(r.GetString(0));
                    using (var cmd = Command(c, null, @"SELECT o.id FROM operations o JOIN operation_scopes s ON s.operation_id=o.id
WHERE s.scope=$s AND ($d IS NULL OR o.id!=$d) AND ($x IS NULL OR o.id!=$x) AND (o.execution!='completed' OR o.review_required=1)
AND NOT ((o.execution='completed' OR o.execution='interrupted_unknown') AND EXISTS
(SELECT 1 FROM operation_reviews r WHERE r.operation_id=o.id AND r.scope=s.scope));", "$s", candidate, "$d", derivedOperation, "$x", excludingOperationId))
                    using (var r = cmd.ExecuteReader()) while (r.Read()) gate.OperationIds.Add(r.GetString(0));
                }
            }
            gate.Blocked |= gate.IncidentIds.Count > 0 || gate.OperationIds.Count > 0;
            if (gate.Blocked && gate.Reason == null) gate.Reason = "REVIT_MODEL_BLOCKED";
            return gate;
        }
        // The same request was already rolled back by Revit and the user has not decided yet.
        public List<string> GetRepeatedRequestIncidents(string scope, string requestHash)
        {
            FailureCapture.RequireKey(scope, "model scope key"); var result = new List<string>();
            if (string.IsNullOrEmpty(requestHash)) return result;
            EnsureDatabaseFile();
            using (var c = Open(false))
            using (var cmd = Command(c, null, "SELECT id FROM incidents WHERE scope=$s AND state='open' AND " + CleanRollback
                + " AND json_extract(payload,'$.requestHash')=$h ORDER BY seq;", "$s", scope, "$h", requestHash))
            using (var r = cmd.ExecuteReader()) while (r.Read()) result.Add(r.GetString(0));
            return result;
        }
        public FailureRecordPage Query(FailureRecordQuery query)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            foreach (var key in new[] { query.ModelScopeKey, query.IncidentId, query.OperationId }) if (key != null) FailureCapture.RequireKey(key, "query identifier");
            if (query.Limit < 1 || query.Limit > 100) throw new ArgumentOutOfRangeException(nameof(query.Limit));
            ValidateState(query.State);
            long after = 0, ceiling = long.MaxValue;
            var filter = FailureCapture.Fingerprint(FailureJson.Serialize(new { query.ModelScopeKey, query.RevitYear, query.IncidentId, query.OperationId, query.State, query.ElementId, query.From, query.Until, query.NewestFirst }));
            if (query.Cursor != null)
            {
                var parts = query.Cursor.Split('.');
                if (parts.Length != 3 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out after)
                    || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ceiling) || parts[2] != filter)
                    throw new ArgumentException("Invalid cursor or changed query filters.");
            }
            var page = new FailureRecordPage(); EnsureDatabaseFile();
            using (var c = Open(false))
            using (var tx = c.BeginTransaction(deferred: true))
            {
                if (query.Cursor == null) ceiling = Convert.ToInt64(Scalar(c, tx, "SELECT COALESCE(MAX(seq),0) FROM incidents;"));
                using (var cmd = Command(c, tx, @"SELECT i.seq,i.payload FROM incidents i JOIN operations o ON o.id=i.operation_id WHERE i.seq>$a AND i.seq<=$z
AND ($s IS NULL OR i.scope=$s) AND ($i IS NULL OR i.id=$i) AND ($o IS NULL OR i.operation_id=$o)
AND ($y IS NULL OR " + IncidentRevitYear + @"=$y)
AND ($st IS NULL OR i.state=$st) AND ($f IS NULL OR i.created >= $f) AND ($u IS NULL OR i.created <= $u)
AND ($e IS NULL OR EXISTS(SELECT 1 FROM failure_elements f WHERE f.incident_id=i.id AND f.element_id=$e)) ORDER BY i.seq" + (query.NewestFirst ? " DESC" : "") + " LIMIT $n;",
                    "$a", after, "$z", ceiling, "$s", query.ModelScopeKey, "$i", query.IncidentId, "$o", query.OperationId,
                    "$y", query.RevitYear,
                    "$st", query.State, "$f", query.From.HasValue ? Stamp(query.From.Value) : null,
                    "$u", query.Until.HasValue ? Stamp(query.Until.Value) : null, "$e", query.ElementId, "$n", query.Limit + 1))
                using (var r = cmd.ExecuteReader()) while (r.Read())
                {
                    // Newest-first pages keep the lower bound and lower the ceiling below the last seq read.
                    if (page.Records.Count == query.Limit) { page.NextCursor = (query.NewestFirst ? "0." + (after - 1) : after + "." + ceiling) + "." + filter; break; }
                    after = r.GetInt64(0); var record = FailureJson.Deserialize<FailureIncident>(r.GetString(1));
                    page.Complete &= record.Complete;
                    if (!query.IncludeDetails) record.Messages.Clear();
                    page.Records.Add(record);
                }
                page.Available = true; tx.Commit();
            }
            return page;
        }

        public const string ElicitationChannel = "mcp_elicitation";

        public FailureIncident GetIncident(string incidentId)
        {
            if (string.IsNullOrWhiteSpace(incidentId)) return null;
            try
            {
                EnsureInitialized();
                using (var c = Open(false))
                    return ReadPayload<FailureIncident>(c, null, "incidents", incidentId);
            }
            catch { return null; }
        }

        private static void ValidateState(string state)
        {
            if (state != null && !new[] { "observed", "open", "resolved_rework", "resolved_abandoned", "accepted_once", "accepted_by_rule", "accepted_by_policy", "answered_by_agent" }.Contains(state))
                throw new ArgumentException("Invalid incident state.");
        }

        public FailurePersistenceResult ApplyDecision(FailureDecision decision)
        {
            Writer(); ValidateDecision(decision);
            // Decisions are never placed in fallback: a failed save must leave the old policy/gate intact.
            try
            {
                EnsureInitialized();
                using (var c = Open(true)) using (var tx = c.BeginTransaction())
                {
                    if (Scalar(c, tx, "SELECT 1 FROM decisions WHERE id=$i;", "$i", decision.DecisionId) != null) return Recorded();
                    var incident = decision.Action == "revoke_rule" ? new FailureIncident { ModelScopeKey = decision.ModelScopeKey }
                        : ReadPayload<FailureIncident>(c, tx, "incidents", decision.IncidentId);
                    if (incident == null || incident.ModelScopeKey != decision.ModelScopeKey) throw new ArgumentException("Incident does not belong to this model.");
                    if (decision.Channel == ElicitationChannel && (incident.Source != "native" || incident.NativeAction != "synchronize"))
                        throw new ArgumentException("MCP elicitation only applies to synchronize incidents.");
                    if (decision.Action != "revoke_rule" && incident.State != "open"
                        && !(decision.Action == "create_rule" && incident.State == "observed" && IsSupportedDialog(incident)))
                        throw new ArgumentException("This incident is no longer open.");
                    var operation = incident.OperationId == null ? null : ReadPayload<FailureOperation>(c, tx, "operations", incident.OperationId);
                    if ((operation?.Outcome == "partial" || operation?.Outcome == "unknown" || operation?.RequiresReview == true || operation?.Complete == false) && !decision.VerifiedModel)
                        throw new ArgumentException("The model must be checked before closing a partial or unknown outcome.");
                    if (operation != null && operation.Execution != "completed" && operation.Execution != "interrupted_unknown")
                        throw new ArgumentException("The operation is still executing.");
                    if (decision.VerifiedModel) decision.Verification = "human_asserted";
                    var rules = decision.Rules.Concat(decision.Rule == null ? Enumerable.Empty<FailureRule>() : new[] { decision.Rule }).ToList();
                    var grants = decision.Grants.Concat(decision.Grant == null ? Enumerable.Empty<FailureGrant>() : new[] { decision.Grant }).ToList();
                    var model = ReadModel(c, tx, decision.ModelScopeKey);
                    if (model == null) throw new ArgumentException("Model scope was not found.");
                    if (decision.Action == "create_rule" || decision.Action == "accept_once")
                    {
                        if (!incident.Complete || incident.Messages.Count == 0 || incident.Messages.Any(m => !m.Complete)
                            || incident.Messages.Any(m => m.Severity != "Warning") && !IsSupportedDialog(incident))
                            throw new ArgumentException("Only completely captured warnings or supported exact dialogs may be accepted.");
                        foreach (var rule in rules.Cast<FailureRule>().Concat(grants)) ValidateWarning(rule, incident, model.Revision + 1);
                        if (decision.Action == "create_rule" && (rules.Count == 0 || grants.Count != 0)
                            || decision.Action == "accept_once" && (grants.Count == 0 || rules.Count != 0)) throw new ArgumentException("Missing acceptance constraints.");
                        foreach (var grant in grants) ValidateGrant(grant, incident, false, decision.DocumentRevision, decision.VerifiedModel);
                        var evaluation = EvaluateAcceptance(incident, rules, grants, decision.DocumentRevision);
                        if (evaluation.Action != "continue") throw new ArgumentException("Acceptance must cover every warning.");
                    }
                    if (decision.Action == "native_grant")
                    {
                        if (grants.Count != 1 || rules.Count != 0) throw new ArgumentException("One exact native grant is required.");
                        ValidateGrant(grants[0], incident, true, decision.DocumentRevision, decision.VerifiedModel);
                    }
                    if (decision.Action == "revoke_rule")
                    {
                        if (rules.Count != 1) throw new ArgumentException("One rule is required.");
                        var old = ReadPayload<FailureRule>(c, tx, "rules", rules[0].RuleId);
                        if (old == null || old.ModelScopeKey != incident.ModelScopeKey) throw new ArgumentException("Rule does not belong to this model.");
                        old.Enabled = false; old.Revision = model.Revision + 1; rules = new List<FailureRule> { old };
                    }
                    foreach (var rule in rules)
                    {
                        var old = ReadPayload<FailureRule>(c, tx, "rules", rule.RuleId);
                        if (old != null && old.ModelScopeKey != decision.ModelScopeKey) throw new ArgumentException("Rule ID belongs to another model.");
                        Execute(c, tx, "INSERT INTO rules(id,scope,enabled,payload) VALUES($i,$s,$e,$p) ON CONFLICT(id) DO UPDATE SET enabled=$e,payload=$p;",
                            "$i", rule.RuleId, "$s", rule.ModelScopeKey, "$e", rule.Enabled ? 1 : 0, "$p", FailureJson.Serialize(rule));
                    }
                    foreach (var grant in grants)
                        Execute(c, tx, "INSERT INTO grants(id,scope,enabled,payload) VALUES($i,$s,1,$p);", "$i", grant.GrantId, "$s", grant.ModelScopeKey, "$p", FailureJson.Serialize(grant));
                    if (decision.Action != "revoke_rule")
                    {
                        incident.State = decision.Action == "rework" ? "resolved_rework" : decision.Action == "abandon" ? "resolved_abandoned"
                            : decision.Action == "create_rule" ? "accepted_by_rule" : "accepted_once";
                        Execute(c, tx, "UPDATE incidents SET state=$s,payload=$p WHERE id=$i;", "$s", incident.State, "$p", FailureJson.Serialize(incident), "$i", incident.IncidentId);
                    }
                    // Review is per model. It does not rewrite execution/outcome facts or clear another touched model.
                    if (operation != null && decision.VerifiedModel && (operation.Outcome == "unknown" || operation.Execution == "interrupted_unknown" || operation.RequiresReview || !operation.Complete))
                    {
                        Execute(c, tx, "INSERT OR REPLACE INTO operation_reviews(operation_id,scope,decision_id) VALUES($o,$s,$d);",
                            "$o", operation.OperationId, "$s", decision.ModelScopeKey, "$d", decision.DecisionId);
                    }
                    Execute(c, tx, "INSERT INTO decisions(id,scope,incident_id,created,payload) VALUES($i,$s,$n,$t,$p);", "$i", decision.DecisionId,
                        "$s", decision.ModelScopeKey, "$n", decision.IncidentId, "$t", Stamp(decision.CreatedUtc), "$p", FailureJson.Serialize(decision));
                    Execute(c, tx, "UPDATE models SET revision=revision+1 WHERE scope=$s;", "$s", decision.ModelScopeKey);
                    tx.Commit();
                    if (decision.VerifiedModel && !PendingFor(decision.ModelScopeKey))
                        lock (_sync) _uncertainScopes.Remove(decision.ModelScopeKey);
                    return Recorded();
                }
            }
            catch (ArgumentException) { throw; }
            catch (Exception) { return new FailurePersistenceResult { Persistence = "failed", ErrorCode = "FAILURE_STORAGE_FAILED" }; }
        }
        private static void ValidateDecision(FailureDecision d)
        {
            if (d == null) throw new ArgumentNullException(nameof(d));
            FailureCapture.RequireKey(d.DecisionId, "decision ID"); FailureCapture.RequireKey(d.ModelScopeKey, "model scope key");
            if (d.Action != "revoke_rule") FailureCapture.RequireKey(d.IncidentId, "incident ID");
            var isUi = d.Channel == "revit_ui";
            var isElicitation = d.Channel == ElicitationChannel;
            var validAction = isUi
                ? new[] { "rework", "abandon", "accept_once", "create_rule", "revoke_rule", "native_grant" }.Contains(d.Action)
                : isElicitation && (d.Action == "native_grant" || d.Action == "abandon");
            if ((!isUi && !isElicitation) || string.IsNullOrWhiteSpace(d.WindowsUser) || !validAction)
                throw new ArgumentException("A valid action and Revit UI actor are required.");
            d.Reason = FailureCapture.SafeText(FailureDecision.NormalizeReason(d.Reason)); d.WindowsUser = FailureCapture.SafeText(d.WindowsUser, 256); d.RevitUser = FailureCapture.SafeText(d.RevitUser, 256);
            if ((d.Action == "rework" || d.Action == "abandon") && (d.Rule != null || d.Grant != null || d.Rules.Count != 0 || d.Grants.Count != 0))
                throw new ArgumentException("Resolution cannot also create a rule or grant.");
        }
        private static void ValidateWarning(FailureRule r, FailureIncident i, long revision)
        {
            FailureCapture.RequireKey(r.RuleId, "rule ID");
            var dialog = IsSupportedDialog(i);
            if (r.ModelScopeKey != i.ModelScopeKey || r.Severity != (dialog ? "TaskDialog" : "Warning") || r.RevitYear != i.RevitYear
                || r.OperationContext != i.OperationContext || r.MaxCount < 1 || r.MaxCount > FailureCapture.MaxMessages
                || !i.Messages.Any(m => m.DefinitionId == r.DefinitionId) || !r.Enabled
                || dialog && (r.MaxCount != 1 || r.ExistingElementIds.Count != 0))
                throw new ArgumentException("Warning constraints do not match the observed model and context.");
            r.Revision = revision;
        }
        private static bool IsSupportedDialog(FailureIncident i)
        {
            return i.Complete && i.Messages.Count == 1 && i.Messages[0].Complete && i.Messages[0].Severity == "TaskDialog"
                && i.Messages[0].FailingElementIds.Count == 0 && i.Messages[0].AdditionalElementIds.Count == 0 && i.Messages[0].ExistingElementIds.Count == 0
                && FailureDialogAdapters.Get(i.Messages[0].DefinitionId, i.RevitYear, i.OperationContext) != null;
        }
        private static FailurePolicyResult EvaluateAcceptance(FailureIncident i, IEnumerable<FailureRule> rules, IEnumerable<FailureGrant> grants, string currentRevision = null)
        {
            return IsSupportedDialog(i)
                ? FailurePolicy.EvaluateDialog(i.Messages[0].DefinitionId, i.RevitYear, i.OperationContext, i.ModelScopeKey, i.RequestHash, currentRevision ?? i.DocumentRevision, rules, grants)
                : FailurePolicy.Evaluate(i.Messages, i.Complete, i.ModelScopeKey, i.RevitYear, i.OperationContext, i.RequestHash, currentRevision ?? i.DocumentRevision, rules, grants);
        }
        private static void ValidateGrant(FailureGrant g, FailureIncident i, bool native, string currentRevision, bool verified)
        {
            FailureCapture.RequireKey(g.GrantId, "grant ID");
            var expectedRevision = verified && !string.IsNullOrEmpty(currentRevision) ? currentRevision : i.DocumentRevision;
            if (g.ModelScopeKey != i.ModelScopeKey || g.RevitYear != i.RevitYear || g.RequestHash != i.RequestHash
                || g.DocumentRevision != expectedRevision || string.IsNullOrEmpty(g.RequestHash) || string.IsNullOrEmpty(g.DocumentRevision)
                || g.ConsumedOperationId != null || g.ExpiresUtc <= DateTimeOffset.UtcNow || g.ExpiresUtc > DateTimeOffset.UtcNow.AddMinutes(5).AddSeconds(1)
                || !g.Enabled || (native && (string.IsNullOrEmpty(i.NativeAction) || g.NativeAction != i.NativeAction || g.NativeContextHash != i.NativeContextHash || string.IsNullOrEmpty(i.NativeContextHash)))
                || (!native && !string.IsNullOrEmpty(g.NativeAction))) throw new ArgumentException("Grant does not match this exact attempt.");
        }
        public FailurePersistenceResult InvalidateGrants(string scope, bool keepSynchronizeGrants = false)
        {
            FailureCapture.RequireKey(scope, "model scope key"); Writer();
            if (!File.Exists(DatabasePath)) return Recorded();
            return Persist("invalidate_grants", new { ModelScopeKey = scope, KeepSynchronizeGrants = keepSynchronizeGrants },
                new[] { scope }, (c, tx) => WriteInvalidateGrants(c, tx, scope, keepSynchronizeGrants));
        }
        private static void WriteInvalidateGrants(SqliteConnection c, SqliteTransaction tx, string scope, bool keepSynchronizeGrants = false)
        {
            var grants = new List<FailureGrant>();
            using (var cmd = Command(c, tx, "SELECT payload FROM grants WHERE scope=$s AND enabled=1;", "$s", scope))
            using (var r = cmd.ExecuteReader()) while (r.Read()) grants.Add(FailureJson.Deserialize<FailureGrant>(r.GetString(0)));
            var changed = false;
            foreach (var g in grants)
            {
                if (keepSynchronizeGrants && string.Equals(g.NativeAction, "synchronize", StringComparison.Ordinal))
                    continue;
                g.Enabled = false;
                Execute(c, tx, "UPDATE grants SET enabled=0,payload=$p WHERE id=$i;", "$p", FailureJson.Serialize(g), "$i", g.GrantId);
                changed = true;
            }
            if (changed || !keepSynchronizeGrants)
                Execute(c, tx, "UPDATE models SET revision=revision+1 WHERE scope=$s;", "$s", scope);
        }

        private static string CleanSyncApprovalPredicate(string alias = null)
        {
            var p = string.IsNullOrEmpty(alias) ? "" : alias + ".";
            return p + "state='open'"
                + " AND json_extract(" + p + "payload,'$.source')='native'"
                + " AND json_extract(" + p + "payload,'$.nativeAction')='synchronize'"
                + " AND json_extract(" + p + "payload,'$.action')='cancelled'"
                + " AND json_extract(" + p + "payload,'$.complete')=1";
        }

        /// <summary>
        /// Closes clean pre-event synchronize approval blocks from Revit sessions that are no longer running.
        /// Genuine failures, partial/unknown outcomes, and incomplete captures are never touched.
        /// </summary>
        public int ExpireStaleSyncApprovalIncidents(ISet<string> liveHostIds)
        {
            Writer(); if (liveHostIds == null) throw new ArgumentNullException(nameof(liveHostIds));
            if (!File.Exists(DatabasePath)) return 0;
            var count = 0;
            using (var c = Open(true)) using (var tx = c.BeginTransaction())
            {
                var stale = new List<KeyValuePair<FailureIncident, string>>();
                using (var cmd = Command(c, tx, "SELECT i.payload, i.scope, o.host FROM incidents i JOIN operations o ON o.id=i.operation_id WHERE "
                    + CleanSyncApprovalPredicate("i") + ";"))
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        var host = r.IsDBNull(2) ? "" : r.GetString(2);
                        if (!liveHostIds.Contains(host))
                            stale.Add(new KeyValuePair<FailureIncident, string>(FailureJson.Deserialize<FailureIncident>(r.GetString(0)), r.GetString(1)));
                    }
                }
                var touchedScopes = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in stale)
                {
                    entry.Key.State = "resolved_abandoned";
                    Execute(c, tx, "UPDATE incidents SET state='resolved_abandoned',payload=$p WHERE id=$i;",
                        "$p", FailureJson.Serialize(entry.Key), "$i", entry.Key.IncidentId);
                    touchedScopes.Add(entry.Value);
                    count++;
                }
                foreach (var scope in touchedScopes)
                    Execute(c, tx, "UPDATE models SET revision=revision+1 WHERE scope=$s;", "$s", scope);
                tx.Commit();
            }
            return count;
        }

        /// <summary>
        /// Closes older clean pre-event synchronize approval blocks on <paramref name="scope"/>
        /// when superseded by a newer sync attempt or after a sync succeeds.
        /// </summary>
        public int SupersedeOpenSyncApprovals(string scope, string keepIncidentId = null)
        {
            FailureCapture.RequireKey(scope, "model scope key"); Writer();
            if (!File.Exists(DatabasePath)) return 0;
            var count = 0;
            using (var c = Open(true)) using (var tx = c.BeginTransaction())
            {
                var older = new List<FailureIncident>();
                using (var cmd = Command(c, tx, "SELECT payload FROM incidents WHERE scope=$s AND " + CleanSyncApprovalPredicate()
                    + " AND ($k IS NULL OR id!=$k);", "$s", scope, "$k", keepIncidentId))
                using (var r = cmd.ExecuteReader())
                    while (r.Read()) older.Add(FailureJson.Deserialize<FailureIncident>(r.GetString(0)));
                foreach (var incident in older)
                {
                    incident.State = "resolved_abandoned";
                    Execute(c, tx, "UPDATE incidents SET state='resolved_abandoned',payload=$p WHERE id=$i;",
                        "$p", FailureJson.Serialize(incident), "$i", incident.IncidentId);
                    count++;
                }
                if (count > 0)
                    Execute(c, tx, "UPDATE models SET revision=revision+1 WHERE scope=$s;", "$s", scope);
                tx.Commit();
            }
            return count;
        }

        /// <summary>Closes one clean pre-event synchronize approval block that became stale.</summary>
        public bool ExpireOpenSyncIncident(string incidentId)
        {
            if (string.IsNullOrWhiteSpace(incidentId)) return false;
            Writer();
            if (!File.Exists(DatabasePath)) return false;
            using (var c = Open(true)) using (var tx = c.BeginTransaction())
            {
                string payload = null;
                string scope = null;
                using (var cmd = Command(c, tx, "SELECT payload, scope FROM incidents WHERE id=$i AND " + CleanSyncApprovalPredicate() + ";", "$i", incidentId))
                using (var r = cmd.ExecuteReader())
                    if (r.Read()) { payload = r.GetString(0); scope = r.GetString(1); }
                if (payload == null) return false;
                var incident = FailureJson.Deserialize<FailureIncident>(payload);
                incident.State = "resolved_abandoned";
                Execute(c, tx, "UPDATE incidents SET state='resolved_abandoned',payload=$p WHERE id=$i;",
                    "$p", FailureJson.Serialize(incident), "$i", incident.IncidentId);
                Execute(c, tx, "UPDATE models SET revision=revision+1 WHERE scope=$s;", "$s", scope);
                tx.Commit();
                return true;
            }
        }
        public int MarkInterruptedHosts(ISet<string> liveHostIds)
        {
            Writer(); if (liveHostIds == null) throw new ArgumentNullException(nameof(liveHostIds));
            if (!File.Exists(DatabasePath)) return 0; var count = 0;
            using (var c = Open(true)) using (var tx = c.BeginTransaction())
            {
                var pending = new List<FailureOperation>();
                using (var cmd = Command(c, tx, "SELECT payload FROM operations WHERE execution!='completed' AND execution!='interrupted_unknown';"))
                using (var r = cmd.ExecuteReader()) while (r.Read()) pending.Add(FailureJson.Deserialize<FailureOperation>(r.GetString(0)));
                foreach (var op in pending.Where(o => !liveHostIds.Contains(o.HostInstanceId ?? "")))
                {
                    op.Execution = "interrupted_unknown"; op.Outcome = "unknown"; op.MutationApplied = null; op.Complete = false; op.RequiresReview = true; op.UpdatedUtc = DateTimeOffset.UtcNow;
                    WriteOperation(c, tx, op);
                    foreach (var scope in op.ModelScopeKeys)
                        WriteIncident(c, tx, new FailureIncident { IncidentId = FailureCapture.Fingerprint("interrupted:" + op.OperationId + ":" + scope),
                            OperationId = op.OperationId, ModelScopeKey = scope, Source = "host_recovery", Action = "outcome_unknown", Complete = false,
                            RequestHash = op.RequestHash, RevitYear = op.RevitYear, OperationContext = op.OperationContext, DocumentRevision = op.DocumentRevision });
                    count++;
                }
                tx.Commit();
            }
            return count;
        }

        private FailurePersistenceResult Persist(string kind, object payload, IEnumerable<string> scopes, Action<SqliteConnection, SqliteTransaction> write)
        {
            using var activity = BeginActivity();
            Writer(); var membership = scopes.Distinct().ToList();
            try { EnsureInitialized(); RefreshResetState(); using (var c = Open(true)) using (var tx = c.BeginTransaction()) { write(c, tx); tx.Commit(); } return Recorded(); }
            catch (OperationBusyException)
            { return new FailurePersistenceResult { Persistence = "failed", ErrorCode = "REVIT_BUSY" }; }
            catch (PermanentPhysicalAliasException ex)
            {
                // Permanent physical-alias invariant rejections can never succeed on replay;
                // keep the in-session uncertainty fail-closed without writing a pending poison file.
                Diagnostic?.Invoke("Failure ledger " + kind + " rejected: " + ex.GetType().Name + ": " + ex.Message);
                lock (_sync) foreach (var scope in membership) _uncertainScopes.Add(scope);
                return new FailurePersistenceResult { Persistence = "failed", Durable = false, ErrorCode = "FAILURE_STORAGE_FAILED" };
            }
            catch (Exception ex)
            {
                Diagnostic?.Invoke("Failure ledger " + kind + " write failed: " + ex.GetType().Name + ": " + ex.Message);
                lock (_sync) foreach (var scope in membership) _uncertainScopes.Add(scope);
                var id = Guid.NewGuid().ToString("N"); string temporary = null;
                try
                {
                    Directory.CreateDirectory(PendingPath);
                    var envelope = new JObject { ["id"] = id, ["kind"] = kind, ["scopes"] = new JArray(membership), ["payload"] = JObject.Parse(FailureJson.Serialize(payload)) };
                    var data = Encoding.UTF8.GetBytes(envelope.ToString(Newtonsoft.Json.Formatting.None));
                    if (data.Length > FailureCapture.MaxOperationBytes) throw new IOException("Capture exceeds pending limit.");
                    temporary = Path.Combine(PendingPath, id + ".tmp");
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(data, 0, data.Length); stream.Flush(true); }
                    File.Move(temporary, Path.Combine(PendingPath, id + ".json"));
                    return new FailurePersistenceResult { Persistence = "fallback", Durable = true, ErrorCode = "FAILURE_STORAGE_FAILED" };
                }
                catch (Exception fallback)
                {
                    Diagnostic?.Invoke("Failure ledger " + kind + " fallback failed: " + fallback.GetType().Name + ": " + fallback.Message);
                    return new FailurePersistenceResult { Persistence = "failed", Durable = false, ErrorCode = "FAILURE_STORAGE_FAILED" };
                }
                finally { if (temporary != null && File.Exists(temporary)) { try { File.Delete(temporary); } catch (IOException) { } } }
            }
        }
        private bool PendingFor(string scope)
        {
            if (!Directory.Exists(PendingPath)) return false;
            foreach (var file in Directory.EnumerateFiles(PendingPath, "*.json"))
            {
                try { var envelope = ReadPending(file); if (((JArray)envelope["scopes"]).Values<string>().Contains(scope)) return true; }
                catch (Exception) { return true; } // An unreadable pending record cannot safely clear any model gate.
            }
            return false;
        }
        private sealed class PendingEntry
        {
            internal string File;
            internal JObject Envelope;
        }
        private static JObject ReadPending(string file)
        {
            if (new FileInfo(file).Length > FailureCapture.MaxOperationBytes) throw new IOException("Pending capture is too large.");
            var envelope = FailureJson.Deserialize<JObject>(File.ReadAllText(file));
            if (envelope == null) throw new IOException("Pending capture is empty.");
            return envelope;
        }
        private static void AddPendingScopes(JObject envelope, HashSet<string> target)
        {
            if (envelope?["scopes"] is JArray scopes)
                foreach (var scope in scopes.Values<string>())
                    if (!string.IsNullOrEmpty(scope)) target.Add(scope);
        }
        private bool TryQuarantinePending(string sourcePath, out Exception error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(QuarantinePath);
                var name = Path.GetFileNameWithoutExtension(sourcePath);
                var ext = Path.GetExtension(sourcePath);
                var destination = Path.Combine(QuarantinePath, name + ext);
                for (var n = 2; File.Exists(destination); n++)
                    destination = Path.Combine(QuarantinePath, name + "-" + n + ext);
                File.Move(sourcePath, destination);
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                return false;
            }
        }
        public int RecoverPending()
        {
            using var activity = BeginActivity();
            Writer(); if (!Directory.Exists(PendingPath)) return 0; EnsureInitialized(); int count = 0;
            var readable = new List<PendingEntry>();
            var recoveredScopes = new HashSet<string>(StringComparer.Ordinal);
            var failedScopes = new HashSet<string>(StringComparer.Ordinal);
            bool unreadablePending = false;
            Exception firstError = null;
            foreach (var file in Directory.EnumerateFiles(PendingPath, "*.json"))
            {
                try { readable.Add(new PendingEntry { File = file, Envelope = ReadPending(file) }); }
                catch (Exception ex)
                {
                    unreadablePending = true;
                    firstError ??= ex;
                    Diagnostic?.Invoke("Failure ledger pending read failed for " + Path.GetFileName(file) + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            // Operations precede incidents for FK consistency; updates are ordered by durable timestamp.
            var files = readable
                .OrderBy(e => e.Envelope.Value<string>("kind") == "operation" ? 1 : e.Envelope.Value<string>("kind") == "incident" ? 2 : 0)
                .ThenBy(e => e.Envelope["payload"]?.Value<DateTimeOffset?>("updatedUtc") ?? DateTimeOffset.MinValue).ToList();
            foreach (var entry in files)
            {
                try
                {
                    using (var c = Open(true)) using (var tx = c.BeginTransaction())
                    {
                        var id = entry.Envelope.Value<string>("id"); FailureCapture.RequireKey(id, "pending ID");
                        if (Scalar(c, tx, "SELECT 1 FROM recovered WHERE id=$i;", "$i", id) == null)
                        {
                            var kind = entry.Envelope.Value<string>("kind");
                            if (kind == "physical_alias")
                            {
                                var aliasScope = entry.Envelope["payload"]?.Value<string>("modelScopeKey");
                                var aliasPhysical = entry.Envelope["payload"]?.Value<string>("physicalKey");
                                FailureCapture.RequireKey(aliasScope, "existing model scope");
                                FailureCapture.RequireKey(aliasPhysical, "physical key");
                                WritePhysicalAlias(c, tx, aliasScope, aliasPhysical);
                            }
                            else if (kind == "invalidate_grants")
                                WriteInvalidateGrants(c, tx, entry.Envelope["payload"].Value<string>("modelScopeKey"),
                                    entry.Envelope["payload"].Value<bool?>("keepSynchronizeGrants") == true);
                            else if (kind == "operation")
                            {
                                var op = entry.Envelope["payload"].ToObject<FailureOperation>();
                                // Recovery reports uncertainty. It never replays an operation or retroactively accepts warnings.
                                op.Complete = false; op.RequiresReview = true; op.Execution = "interrupted_unknown"; op.Outcome = "unknown"; op.MutationApplied = null;
                                WriteOperation(c, tx, op);
                                foreach (var scope in op.ModelScopeKeys)
                                    WriteIncident(c, tx, new FailureIncident { IncidentId = FailureCapture.Fingerprint("recovered:" + id + ":" + scope),
                                        OperationId = op.OperationId, ModelScopeKey = scope, Source = "storage_recovery", Action = "storage_uncertainty", Complete = false, State = "open" });
                            }
                            else if (kind == "incident")
                            {
                                var incident = entry.Envelope["payload"].ToObject<FailureIncident>();
                                incident.State = "open"; incident.Complete = false; incident.Persistence = "recorded";
                                incident.Action = "storage_uncertainty"; WriteIncident(c, tx, incident);
                            }
                            else throw new IOException("Unknown pending capture kind.");
                            Execute(c, tx, "INSERT INTO recovered(id) VALUES($i);", "$i", id);
                        }
                        tx.Commit();
                    }
                    File.Delete(entry.File);
                    AddPendingScopes(entry.Envelope, recoveredScopes);
                    count++;
                }
                catch (PermanentPhysicalAliasException ex) when (ex.PermanentInvalidScope)
                {
                    // Quarantine proven-unreplayable transient/missing-model physical_alias poison records
                    // while keeping forensic bytes intact and letting healthy pending files recover.
                    if (TryQuarantinePending(entry.File, out var quarantineError))
                    {
                        AddPendingScopes(entry.Envelope, recoveredScopes);
                        Diagnostic?.Invoke("Quarantined unreplayable transient physical_alias pending file " + Path.GetFileName(entry.File) + ": " + ex.Message);
                    }
                    else
                    {
                        firstError ??= quarantineError ?? ex;
                        AddPendingScopes(entry.Envelope, failedScopes);
                        Diagnostic?.Invoke("Failed to quarantine pending file " + Path.GetFileName(entry.File) + ": " + (quarantineError ?? ex).Message);
                    }
                }
                catch (Exception ex)
                {
                    firstError ??= ex;
                    AddPendingScopes(entry.Envelope, failedScopes);
                    Diagnostic?.Invoke("Failure ledger pending recovery failed for " + Path.GetFileName(entry.File) + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            lock (_sync)
            {
                if (!unreadablePending && failedScopes.Count == 0)
                    _uncertainScopes.Clear();
                else
                {
                    if (!unreadablePending)
                        foreach (var scope in recoveredScopes)
                            if (!failedScopes.Contains(scope)) _uncertainScopes.Remove(scope);
                    foreach (var scope in failedScopes) _uncertainScopes.Add(scope);
                }
            }
            if (firstError != null) throw firstError;
            return count;
        }
        private static FailurePersistenceResult Recorded() { return new FailurePersistenceResult { Persistence = "recorded", Durable = true }; }
        private static string Stamp(DateTimeOffset value) { return value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture); }
        private static T ReadPayload<T>(SqliteConnection c, SqliteTransaction tx, string table, string id)
        { var value = Scalar(c, tx, "SELECT payload FROM " + table + " WHERE id=$i;", "$i", id); return value == null ? default(T) : FailureJson.Deserialize<T>((string)value); }
        private static SqliteCommand Command(SqliteConnection c, SqliteTransaction tx, string sql, params object[] args)
        {
            var command = c.CreateCommand(); command.CommandText = sql; command.Transaction = tx; command.CommandTimeout = 1;
            for (var i = 0; i < args.Length; i += 2) command.Parameters.AddWithValue((string)args[i], args[i + 1] ?? DBNull.Value);
            return command;
        }
        private static void Execute(SqliteConnection c, SqliteTransaction tx, string sql, params object[] args)
        { using (var command = Command(c, tx, sql, args)) command.ExecuteNonQuery(); }
        private static object Scalar(SqliteConnection c, SqliteTransaction tx, string sql, params object[] args)
        { using (var command = Command(c, tx, sql, args)) { var value = command.ExecuteScalar(); return value == DBNull.Value ? null : value; } }
    }
}
