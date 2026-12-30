using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;
using Xunit;

namespace RvtMcp.Tests
{
    public class FailureLedgerTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-failure-tests-" + Guid.NewGuid().ToString("N"));
        private string Db { get { return Path.Combine(_root, "failures", "ledger.db"); } }
        private FailureLedgerStore Store() { return new FailureLedgerStore(Db); }
        private FailureModel Model(FailureLedgerStore store, string physical = "physical_a", string key = "path_a")
        { return store.ResolveModel(new FailureModelIdentity { PhysicalKey = physical, ModelKey = key, Title = "Sample", HostInstanceId = "host", LiveDocumentId = "doc" }); }
        private FailureOperation Operation(FailureLedgerStore store, string scope, string outcome = "rolled_back")
        {
            var op = new FailureOperation { ModelScopeKeys = new List<string> { scope }, HostInstanceId = "host", Execution = "completed", Outcome = outcome,
                RevitYear = 2024, RequestHash = "request_a", DocumentRevision = "revision_a", OperationContext = "edit" };
            Assert.True(store.SaveOperation(op).Recorded); return op;
        }
        // Gate tests use an uncertain outcome: a clean Revit rollback stays open but does not gate the model.
        private FailureIncident Incident(FailureLedgerStore store, string scope, FailureOperation op, string code = "warning_a", string action = "outcome_unknown")
        {
            var incident = new FailureIncident { ModelScopeKey = scope, OperationId = op.OperationId, RevitYear = op.RevitYear, Action = action,
                RequestHash = op.RequestHash, DocumentRevision = op.DocumentRevision, OperationContext = op.OperationContext,
                Messages = new List<FailureMessage> { FailureCoreTests.Warning(code, 10) } };
            Assert.True(store.RecordIncident(incident).Recorded); return incident;
        }
        private FailureDecision Decision(FailureIncident i, string action = "rework")
        { return new FailureDecision { ModelScopeKey = i.ModelScopeKey, IncidentId = i.IncidentId, Action = action, Reason = "Reviewed in Revit", WindowsUser = "tester", VerifiedModel = true }; }

        [Theory]
        [InlineData("unknown", false)]
        [InlineData("partial", false)]
        [InlineData("rolled_back", true)]
        public void OldIssuesRemainRecordedButDoNotRejectTheNextRequest(string outcome, bool complete)
        {
            var store = Store(); var model = Model(store);
            var old = Operation(store, model.ModelScopeKey, outcome); old.Complete = complete; old.RequiresReview = !complete;
            Assert.True(store.SaveOperation(old).Recorded);
            var incident = Incident(store, model.ModelScopeKey, old, action: outcome == "rolled_back" ? "rolled_back" : "outcome_unknown");
            var next = new FailureOperation { ModelScopeKeys = new List<string> { model.ModelScopeKey }, RequestHash = old.RequestHash };
            Assert.True(store.ReserveOperation(next).Recorded);
            var retained = Assert.Single(store.Query(new FailureRecordQuery { OperationId = old.OperationId }).Records);
            Assert.Equal(incident.IncidentId, retained.IncidentId);
            Assert.Equal("open", retained.State);
            Assert.NotNull(store.GetOperation(next.OperationId));
        }

        [Fact] public void OnlyAnActiveLeaseCanRejectDispatchNotAStaleRunningRecord()
        {
            var store = Store(); var model = Model(store);
            var first = new FailureOperation { ModelScopeKeys = new List<string> { model.ModelScopeKey } };
            var stale = new FailureOperation { ModelScopeKeys = new List<string> { model.ModelScopeKey } };
            Assert.True(store.ReserveOperation(first).Recorded);
            Assert.True(store.ReserveOperation(stale).Recorded);
            var next = new FailureOperation { ModelScopeKeys = new List<string> { model.ModelScopeKey } };
            using (store.BeginActivity(first.OperationId))
                Assert.Equal("REVIT_BUSY", Store().ReserveOperation(next).ErrorCode);
            Assert.True(Store().ReserveOperation(next).Recorded);
            Assert.False(store.HasPendingRecords());
        }

        [Fact] public void PendingCapturesDoNotRejectANewOperationAndAreNotDeleted()
        {
            var store = Store(); var model = Model(store);
            var pending = Path.Combine(_root, "failures", "pending"); Directory.CreateDirectory(pending);
            File.WriteAllText(Path.Combine(pending, "old.json"), "unreadable old capture");
            Assert.True(store.ReserveOperation(new FailureOperation { ModelScopeKeys = new List<string> { model.ModelScopeKey } }).Recorded);
            Assert.Equal("unreadable old capture", File.ReadAllText(Path.Combine(pending, "old.json")));
        }
        private FailureRule Rule(FailureIncident i)
        { return new FailureRule { ModelScopeKey = i.ModelScopeKey, DefinitionId = i.Messages[0].DefinitionId, RevitYear = i.RevitYear, OperationContext = i.OperationContext, MaxCount = 1, ExistingElementIds = new List<long> { 10 } }; }

        [Theory]
        [InlineData(null, "No reason provided")]
        [InlineData("", "No reason provided")]
        [InlineData(" \t\r\n", "No reason provided")]
        [InlineData("  Reviewed in Revit  ", "Reviewed in Revit")]
        public void Optional_reason_is_persisted_without_rewriting_operation_outcome(string reason, string expected)
        {
            var store = Store(); var model = Model(store); var operation = Operation(store, model.ModelScopeKey);
            var incident = Incident(store, model.ModelScopeKey, operation);
            var decision = Decision(incident, "abandon"); decision.Reason = reason;
            Assert.True(store.GetGate(model.ModelScopeKey).Blocked);
            Assert.True(store.ApplyDecision(decision).Recorded);
            Assert.False(store.GetGate(model.ModelScopeKey).Blocked);
            Assert.Equal("rolled_back", store.GetOperation(operation.OperationId).Outcome);
            Assert.Equal("resolved_abandoned", store.Query(new FailureRecordQuery { ModelScopeKey = model.ModelScopeKey }).Records.Single().State);
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Mode=ReadOnly;Pooling=False"))
            {
                connection.Open();
                using var query = connection.CreateCommand();
                query.CommandText = "SELECT payload FROM decisions WHERE id=$id";
                query.Parameters.AddWithValue("$id", decision.DecisionId);
                Assert.Equal(expected, JObject.Parse((string)query.ExecuteScalar()).Value<string>("reason"));
            }
        }

        [Fact]
        public void Blank_reason_still_requires_a_Revit_UI_actor()
        {
            var store = Store(); var model = Model(store); var operation = Operation(store, model.ModelScopeKey);
            var incident = Incident(store, model.ModelScopeKey, operation);
            var decision = Decision(incident); decision.Reason = null; decision.Channel = "mcp";
            Assert.Throws<ArgumentException>(() => store.ApplyDecision(decision));
            decision.Channel = "revit_ui"; decision.WindowsUser = " ";
            Assert.Throws<ArgumentException>(() => store.ApplyDecision(decision));
            Assert.True(store.GetGate(model.ModelScopeKey).Blocked);
        }

        [Fact] public void AgentAnswerIsQueryableButNeverBlocksOrAcceptsHumanDecisions()
        {
            var store = Store(); var model = Model(store); var op = Operation(store, model.ModelScopeKey, "committed");
            var incident = new FailureIncident { ModelScopeKey = model.ModelScopeKey, OperationId = op.OperationId,
                State = "answered_by_agent", Action = "dialog_answer_authorized", RequestHash = op.RequestHash,
                Severity = "TaskDialog", RevitYear = 2024 };
            Assert.True(store.RecordIncident(incident).Recorded);
            Assert.Single(store.Query(new FailureRecordQuery { ModelScopeKey = model.ModelScopeKey, State = "answered_by_agent" }).Records);
            Assert.False(store.GetGate(model.ModelScopeKey).Blocked);
            Assert.Empty(store.GetRepeatedRequestIncidents(model.ModelScopeKey, op.RequestHash));
            Assert.Throws<ArgumentException>(() => store.ApplyDecision(Decision(incident)));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AgentAuthorizationRequiresCompleteCaptureAndRoomInOperationLedger(bool full)
        {
            var store = Store(); var model = Model(store); var op = Operation(store, model.ModelScopeKey, "committed");
            if (full)
            {
                var prior = Incident(store, model.ModelScopeKey, op);
                using var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"); connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE incidents SET payload=zeroblob($bytes) WHERE id=$id";
                command.Parameters.AddWithValue("$bytes", FailureCapture.MaxOperationBytes);
                command.Parameters.AddWithValue("$id", prior.IncidentId); command.ExecuteNonQuery();
            }
            var authorization = new FailureIncident { ModelScopeKey = model.ModelScopeKey, OperationId = op.OperationId,
                State = "answered_by_agent", Action = "dialog_answer_authorized", Complete = full };
            var called = false;
            Assert.False(DialogAnswerPolicy.ApplyRecorded(() => store.RecordIncident(authorization).Recorded,
                () => { called = true; return true; }, _ => { }));
            Assert.False(called);
        }

        [Fact] public void MissingLedgerBecomesAnEmptyDatabaseAndDoesNotBlock()
        {
            var store = new FailureLedgerStore(Db, readOnly: true);
            var page = store.Query(new FailureRecordQuery());
            Assert.True(page.Available); Assert.Empty(page.Records); Assert.Null(store.GetOperation("missing"));
            Assert.Empty(store.GetModels()); Assert.Empty(store.GetIssueModels()); Assert.Empty(store.GetRules("model"));
            Assert.False(store.GetGate("model").Blocked);
            Assert.True(File.Exists(Db)); Assert.Throws<InvalidOperationException>(() => store.Initialize());
            File.WriteAllText(Db, "corrupt database");
            Assert.Throws<SqliteException>(() => store.GetGate("model"));
            Assert.Equal("corrupt database", File.ReadAllText(Db));
        }

        [Fact] public void ResetBacksUpByLocalTimeThenEmptiesEveryTableAndUnblocks()
        {
            var store = Store(); var model = Model(store); var operation = Operation(store, model.ModelScopeKey);
            var incident = Incident(store, model.ModelScopeKey, operation);
            Assert.True(store.GetGate(model.ModelScopeKey).Blocked);
            var summary = store.GetSummary(new[] { model.ModelScopeKey, "memory_only" });
            Assert.Equal(1, summary.IssueCount); Assert.Equal(1, summary.ModelCount); Assert.Equal(2, summary.BlockedModelCount);
            Assert.Throws<InvalidOperationException>(() => new FailureLedgerStore(Db, readOnly: true).Reset(DateTime.Now));

            var time = new DateTime(2026, 10, 20, 15, 30, 12);
            var backup = store.Reset(time);
            Assert.Equal(Path.Combine(_root, "failures", "backups", "ledger-20261020-153012.db"), backup);
            Assert.Equal(1L, Count(backup, "incidents"));
            Assert.Equal(incident.IncidentId, Scalar(backup, "SELECT id FROM incidents"));
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Mode=ReadOnly;Pooling=False"))
            {
                connection.Open();
                using var tables = connection.CreateCommand();
                tables.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name!='reset_state'";
                var names = new List<string>();
                using (var reader = tables.ExecuteReader()) while (reader.Read()) names.Add(reader.GetString(0));
                Assert.Contains("incidents", names);
                foreach (var name in names) Assert.Equal(0L, Count(Db, name));
            }
            Assert.False(store.GetGate(model.ModelScopeKey).Blocked);
            Assert.Equal(0, store.GetSummary().IssueCount);
            var generation = store.RefreshResetState();
            Assert.False(string.IsNullOrEmpty(generation));
            Assert.Equal(generation, new FailureLedgerStore(Db, readOnly: true).RefreshResetState());

            // The same model is written again, and a second reset in the same second keeps both backups.
            var again = Model(store); Assert.Equal(model.ModelScopeKey, again.ModelScopeKey);
            Incident(store, again.ModelScopeKey, Operation(store, again.ModelScopeKey));
            Assert.Equal(Path.Combine(_root, "failures", "backups", "ledger-20261020-153012-2.db"), store.Reset(time));
            Assert.NotEqual(generation, store.RefreshResetState());
            Assert.Equal(1L, Count(backup, "incidents"));
        }

        [Fact] public void PruneBackupsKeepsTheNewestResetBackupsWithTheirPendingArchivesAndNothingElse()
        {
            var folder = Path.Combine(_root, "failures", "backups");
            Directory.CreateDirectory(folder);
            var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            string Backup(string name, int day)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllText(path, name);
                File.SetLastWriteTimeUtc(path, start.AddDays(day));
                return path;
            }
            var backups = Enumerable.Range(1, 7).Select(day => Backup($"ledger-202611{day:D2}-120000.db", day)).ToList();
            Directory.CreateDirectory(backups[0] + ".pending");
            File.WriteAllText(Path.Combine(backups[0] + ".pending", "record.json"), "{}");
            Directory.CreateDirectory(backups[6] + ".pending");
            var sameSecond = Backup("ledger-20261107-120000-2.db", 7);
            var named = Backup("ledger-before-migration.db", 0);
            var other = Backup("notes.db", 0);

            // The current backup is kept first, then the newest by write time; eight reset backups exist, five stay.
            Assert.Equal(3, FailureLedgerStore.PruneBackups(folder, backups[0], 5));
            Assert.True(File.Exists(backups[0]) && Directory.Exists(backups[0] + ".pending"));
            Assert.False(File.Exists(backups[1])); Assert.False(File.Exists(backups[2])); Assert.False(File.Exists(backups[3]));
            foreach (var kept in new[] { backups[4], backups[5], backups[6], sameSecond, named, other }) Assert.True(File.Exists(kept), kept);
            Assert.True(Directory.Exists(backups[6] + ".pending"));

            // Once another backup is current, the oldest one goes together with its pending archive.
            Assert.Equal(1, FailureLedgerStore.PruneBackups(folder, sameSecond, 4));
            Assert.False(File.Exists(backups[0])); Assert.False(Directory.Exists(backups[0] + ".pending"));
            Assert.Equal(0, FailureLedgerStore.PruneBackups(Path.Combine(_root, "missing"), null, 5));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SummaryMatchesIndividualReviewGatesIncludingPendingAndMemoryOnlyScopes(bool unreadablePending)
        {
            var store = Store();
            var first = Model(store);
            var second = Model(store, "physical_b", "path_b");
            Model(store, "physical_c", "path_c");
            Incident(store, first.ModelScopeKey, Operation(store, first.ModelScopeKey));
            Incident(store, second.ModelScopeKey, Operation(store, second.ModelScopeKey), action: "rolled_back");
            if (unreadablePending)
            {
                Directory.CreateDirectory(Path.Combine(_root, "failures", "pending"));
                File.WriteAllText(Path.Combine(_root, "failures", "pending", "broken.json"), "not-json");
            }
            var extra = new[] { first.ModelScopeKey, "memory_only" };
            var expected = store.GetModels().Where(m => store.GetGate(m.ModelScopeKey).Blocked)
                .Select(m => m.ModelScopeKey).Union(extra).Count();
            var summary = store.GetSummary(extra);
            Assert.Equal(expected, summary.BlockedModelCount);
            Assert.Equal(2, summary.IssueCount);
            Assert.Equal(2, summary.OpenIssueCount);
            Assert.Equal(2, summary.ModelCount);
        }

        [Fact] public void ResetArchivesEveryPendingByteWithoutRecoveryAndContinuesWithoutRestart()
        {
            var store = Store(); var model = Model(store);
            Incident(store, model.ModelScopeKey, Operation(store, model.ModelScopeKey));
            var pending = Path.Combine(_root, "failures", "pending");
            Directory.CreateDirectory(pending);
            // Even an unreadable recovery record and an unfinished capture are preserved without parsing.
            var invalid = new byte[] { 0xff, 0x00, 0x7b };
            File.WriteAllBytes(Path.Combine(pending, "waiting.json"), invalid);
            Directory.CreateDirectory(Path.Combine(pending, "nested"));
            File.WriteAllText(Path.Combine(pending, "nested", "capture.tmp"), "unfinished capture");
            Assert.True(store.HasPendingRecords());
            Assert.True(store.GetGate(model.ModelScopeKey).Blocked);
            var backup = store.Reset(DateTime.Now);
            Assert.Equal(1L, Count(backup, "incidents"));
            Assert.Equal(invalid, File.ReadAllBytes(Path.Combine(backup + ".pending", "waiting.json")));
            Assert.Equal("unfinished capture", File.ReadAllText(Path.Combine(backup + ".pending", "nested", "capture.tmp")));
            Assert.False(Directory.Exists(pending));
            Assert.False(store.HasPendingRecords());
            Assert.Equal(0, store.RecoverPending());
            Assert.False(store.GetGate(model.ModelScopeKey).Blocked);
            var reopened = Model(store);
            Assert.True(store.SaveOperation(new FailureOperation { ModelScopeKeys = new List<string> { reopened.ModelScopeKey }, Execution = "completed" }).Recorded);
        }

        [Fact] public void ResetIsRefusedWhileAnyStoreHasAnActiveOperation()
        {
            var store = Store(); var otherHost = Store();
            var model = Model(store); Incident(store, model.ModelScopeKey, Operation(store, model.ModelScopeKey));
            using (store.BeginActivity())
            using (otherHost.BeginActivity())
            {
                Assert.Equal("FAILURE_RESET_BUSY", Assert.Throws<InvalidOperationException>(() => Store().Reset(DateTime.Now)).Message);
                Assert.Equal(1L, Count(Db, "incidents"));
                Assert.False(Directory.Exists(store.BackupFolder));
            }
            store.Reset(DateTime.Now);
            Assert.Equal(0L, Count(Db, "incidents"));
        }

        [Fact] public void AnotherOpenStoreDiscardsItsStorageFailureGateAfterReset()
        {
            var store = Store(); var model = Model(store);
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                connection.Open();
                using (var tx = connection.BeginTransaction())
                    Assert.Equal("fallback", store.SaveOperation(new FailureOperation { ModelScopeKeys = new List<string> { model.ModelScopeKey } }).Persistence);
            }
            Assert.True(store.GetGate(model.ModelScopeKey).Blocked);
            var backup = Store().Reset(DateTime.Now);
            Assert.True(Directory.Exists(backup + ".pending"));
            Assert.False(store.GetGate(model.ModelScopeKey).Blocked);
            Assert.Equal(0, store.RecoverPending());
            Assert.Equal(Store().RefreshResetState(), store.RefreshResetState());
        }

        [Fact] public void NewActivitiesCannotStartWhileResetOwnsTheExclusiveLock()
        {
            var store = Store(); Model(store);
            using (var resetLock = new FileStream(Db + ".activity", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Equal("FAILURE_RESET_BUSY", Assert.Throws<InvalidOperationException>(() => Store().BeginActivity()).Message);
                Assert.Equal("FAILURE_RESET_BUSY", Assert.Throws<InvalidOperationException>(() => store.SaveOperation(new FailureOperation())).Message);
                Assert.Equal("FAILURE_RESET_BUSY", Assert.Throws<InvalidOperationException>(() => store.RecoverPending()).Message);
                Assert.False(store.HasPendingRecords());
            }
            using (store.BeginActivity()) { }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NewStorageFailuresAfterResetRemainBlockedEvenWithoutAPendingFile(bool newStore)
        {
            var store = Store(); Model(store); store.Reset(DateTime.Now);
            if (newStore) store = Store();
            var model = Model(store);
            using (var c = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                c.Open(); using var cmd = c.CreateCommand();
                cmd.CommandText = "CREATE TRIGGER prevent_write BEFORE INSERT ON operations BEGIN SELECT RAISE(ABORT,'simulated write failure'); END;";
                cmd.ExecuteNonQuery();
            }
            File.WriteAllText(Path.Combine(_root, "failures", "pending"), "cannot create pending files here");
            Assert.False(store.SaveOperation(new FailureOperation { ModelScopeKeys = new List<string> { model.ModelScopeKey } }).Durable);
            Assert.False(store.HasPendingRecords());
            Assert.True(store.GetGate(model.ModelScopeKey).Blocked);
            Assert.True(store.GetGate(model.ModelScopeKey).Blocked);
        }

        [Fact] public void FailedResetRestoresPendingAndLeavesTheDatabaseAndGenerationUnchanged()
        {
            var store = Store(); var model = Model(store); Incident(store, model.ModelScopeKey, Operation(store, model.ModelScopeKey));
            var pending = Path.Combine(_root, "failures", "pending"); Directory.CreateDirectory(pending);
            File.WriteAllText(Path.Combine(pending, "waiting.json"), "unreadable pending capture");
            using (var c = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                c.Open(); using var cmd = c.CreateCommand();
                cmd.CommandText = "CREATE TRIGGER prevent_reset BEFORE DELETE ON incidents BEGIN SELECT RAISE(ABORT,'simulated clear failure'); END;";
                cmd.ExecuteNonQuery();
            }
            Assert.Throws<SqliteException>(() => store.Reset(DateTime.Now));
            Assert.Equal(1L, Count(Db, "incidents"));
            Assert.Null(store.RefreshResetState());
            Assert.Equal("unreadable pending capture", File.ReadAllText(Path.Combine(pending, "waiting.json")));
            var backup = Assert.Single(Directory.GetFiles(store.BackupFolder, "*.db"));
            Assert.Equal(1L, Count(backup, "incidents"));
            Assert.False(Directory.Exists(backup + ".pending"));
        }

        [Fact] public void ResetBackupFailureLeavesPendingAndLedgerUntouched()
        {
            var store = Store(); var model = Model(store); Incident(store, model.ModelScopeKey, Operation(store, model.ModelScopeKey));
            var pending = Path.Combine(_root, "failures", "pending"); Directory.CreateDirectory(pending);
            File.WriteAllText(Path.Combine(pending, "waiting.json"), "pending");
            File.WriteAllText(store.BackupFolder, "cannot create a backup directory here");
            Assert.Throws<IOException>(() => store.Reset(DateTime.Now));
            Assert.Equal(1L, Count(Db, "incidents"));
            Assert.Equal("pending", File.ReadAllText(Path.Combine(pending, "waiting.json")));
            Assert.Null(store.RefreshResetState());
        }

        private static long Count(string db, string table) => Convert.ToInt64(Scalar(db, "SELECT COUNT(*) FROM \"" + table + "\""));
        private static object Scalar(string db, string sql)
        {
            using var connection = new SqliteConnection("Data Source=" + db + ";Mode=ReadOnly;Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
        [Fact] public void SamePhysicalFileAliasRetainsGateWhileCopyGetsSeparateScope()
        {
            var store = Store(); var first = Model(store); var op = Operation(store, first.ModelScopeKey); Incident(store, first.ModelScopeKey, op);
            var renamed = Model(store, key: "path_renamed"); Assert.Equal(first.ModelScopeKey, renamed.ModelScopeKey);
            var copy = Model(store, "physical_copy", "path_a"); Assert.NotEqual(first.ModelScopeKey, copy.ModelScopeKey);
            Assert.True(new FailureLedgerStore(Db, true).GetGate(renamed.ModelScopeKey).Blocked); Assert.False(store.GetGate(copy.ModelScopeKey).Blocked);
            var lost = store.ResolveModel(new FailureModelIdentity { KnownScopeKey = first.ModelScopeKey, HostInstanceId = "host", LiveDocumentId = "doc" });
            Assert.Equal(first.ModelScopeKey, lost.ModelScopeKey);
        }
        [Fact] public void TransientScopesDoNotFollowTitleOrCentralPhysicalEvidence()
        {
            var store = Store(); var normal = Model(store);
            var a = store.ResolveModel(new FailureModelIdentity { IsTransient = true, PhysicalKey = "physical_a", HostInstanceId = "host_a", LiveDocumentId = "a", Title = "Sample" });
            var b = store.ResolveModel(new FailureModelIdentity { IsTransient = true, PhysicalKey = "physical_a", HostInstanceId = "host_b", LiveDocumentId = "a", Title = "Sample" });
            Assert.NotEqual(normal.ModelScopeKey, a.ModelScopeKey); Assert.NotEqual(a.ModelScopeKey, b.ModelScopeKey); Assert.True(a.IsTransient);
        }
        [Fact] public void GateSurvivesNewStoreAndOnlyReviewedIncidentCloses()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            var a = Incident(store, m.ModelScopeKey, op); var b = Incident(store, m.ModelScopeKey, op);
            Assert.True(new FailureLedgerStore(Db, true).GetGate(m.ModelScopeKey).Blocked);
            Assert.True(store.ApplyDecision(Decision(a)).Recorded); Assert.True(store.GetGate(m.ModelScopeKey).Blocked);
            Assert.True(store.ApplyDecision(Decision(b, "abandon")).Recorded); Assert.False(store.GetGate(m.ModelScopeKey).Blocked);
        }
        [Fact] public void OneUseGrantMustBeDurablyConsumedAndCannotAcceptNewExistingElements()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey); var incident = Incident(store, m.ModelScopeKey, op);
            var grant = new FailureGrant { ModelScopeKey = m.ModelScopeKey, DefinitionId = "warning_a", RevitYear = 2024, MaxCount = 1,
                ExistingElementIds = new List<long> { 10 }, RequestHash = op.RequestHash, DocumentRevision = op.DocumentRevision };
            var decision = Decision(incident, "accept_once"); decision.Grants.Add(grant); Assert.True(store.ApplyDecision(decision).Recorded);
            var retry = Operation(store, m.ModelScopeKey); var accepted = new FailureIncident { OperationId = retry.OperationId, ModelScopeKey = m.ModelScopeKey,
                State = "accepted_once", Action = "accepted_warning", RevitYear = 2024, OperationContext = "edit", RequestHash = op.RequestHash,
                DocumentRevision = op.DocumentRevision, Messages = new List<FailureMessage> { FailureCoreTests.Warning("warning_a", 10) }, GrantIds = new List<string> { grant.GrantId } };
            Assert.True(store.RecordIncident(accepted).Recorded); Assert.Equal(retry.OperationId, store.GetGrants(m.ModelScopeKey).Single().ConsumedOperationId);
            Assert.True(store.RecordIncident(accepted).Recorded); // duplicate callback is idempotent
            accepted.IncidentId = Guid.NewGuid().ToString("N"); Assert.False(store.RecordIncident(accepted).Recorded);
            Assert.True(store.GetGate(m.ModelScopeKey).Blocked);
        }
        [Fact] public void CleanRollbackStaysOpenAndRefusesOnlyTheSameRequest()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            var rolledBack = Incident(store, m.ModelScopeKey, op, action: "rolled_back");
            Assert.False(store.GetGate(m.ModelScopeKey).Blocked);
            Assert.False(store.ReserveOperation(new FailureOperation { ModelScopeKeys = new List<string> { m.ModelScopeKey }, RequestHash = "request_b" }).ErrorCode == "REVIT_MODEL_BLOCKED");
            Assert.Equal(new[] { rolledBack.IncidentId }, store.GetRepeatedRequestIncidents(m.ModelScopeKey, "request_a"));
            Assert.Empty(store.GetRepeatedRequestIncidents(m.ModelScopeKey, "request_b"));
            Assert.Empty(store.GetRepeatedRequestIncidents(Model(store, "physical_b").ModelScopeKey, "request_a"));
            Assert.Equal("open", store.Query(new FailureRecordQuery { ModelScopeKey = m.ModelScopeKey }).Records.Single(r => r.IncidentId == rolledBack.IncidentId).State);
            Assert.True(store.ApplyDecision(Decision(rolledBack, "abandon")).Recorded);
            Assert.Empty(store.GetRepeatedRequestIncidents(m.ModelScopeKey, "request_a"));
            // An incomplete rollback is uncertainty: it gates the model and is not a refusable repeat.
            var uncertain = new FailureIncident { ModelScopeKey = m.ModelScopeKey, OperationId = op.OperationId, RevitYear = 2024, RequestHash = "request_a",
                Complete = false, Messages = new List<FailureMessage> { FailureCoreTests.Warning() } };
            Assert.True(store.RecordIncident(uncertain).Recorded); Assert.True(store.GetGate(m.ModelScopeKey).Blocked);
            Assert.Empty(store.GetRepeatedRequestIncidents(m.ModelScopeKey, "request_a"));
        }
        [Fact] public void GroupedAcceptanceIsAtomicAndRulesNeverCrossModels()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            var incident = new FailureIncident { ModelScopeKey = m.ModelScopeKey, OperationId = op.OperationId, RevitYear = 2024, OperationContext = "edit",
                Messages = new List<FailureMessage> { FailureCoreTests.Warning("warning_a", 10), FailureCoreTests.Warning("warning_b", 10) } };
            Assert.True(store.RecordIncident(incident).Recorded); var decision = Decision(incident, "create_rule"); decision.Rules.Add(Rule(incident));
            Assert.Throws<ArgumentException>(() => store.ApplyDecision(decision)); Assert.Empty(store.GetRules(m.ModelScopeKey)); Assert.False(store.GetGate(m.ModelScopeKey).Blocked);
            var second = Rule(incident); second.DefinitionId = "warning_b"; decision.Rules.Add(second);
            Assert.True(store.ApplyDecision(decision).Recorded); Assert.Equal(2, store.GetRules(m.ModelScopeKey).Count); Assert.False(store.GetGate(m.ModelScopeKey).Blocked);
            var other = Model(store, "physical_b"); Assert.Empty(store.GetRules(other.ModelScopeKey));
            var revoke = new FailureDecision { ModelScopeKey = m.ModelScopeKey, Action = "revoke_rule", Rule = decision.Rules[0], Reason = "No longer allowed", WindowsUser = "tester" };
            Assert.True(store.ApplyDecision(revoke).Recorded); Assert.False(store.GetRules(m.ModelScopeKey).Single(r => r.RuleId == revoke.Rule.RuleId).Enabled);
        }
        [Fact] public void PendingAnotherHostBlocksAndCrashReviewIsPerModel()
        {
            var store = Store(); var a = Model(store); var b = Model(store, "physical_b");
            var op = new FailureOperation { HostInstanceId = "dead_host", ModelScopeKeys = new List<string> { a.ModelScopeKey, b.ModelScopeKey } };
            Assert.True(store.SaveOperation(op).Recorded); Assert.True(store.GetGate(a.ModelScopeKey).Blocked);
            Assert.False(store.GetGate(a.ModelScopeKey, op.OperationId).Blocked); Assert.Equal(1, store.MarkInterruptedHosts(new HashSet<string> { "live_host" }));
            Assert.Equal("interrupted_unknown", store.GetOperation(op.OperationId).Execution);
            var incident = store.Query(new FailureRecordQuery { ModelScopeKey = a.ModelScopeKey, IncludeDetails = true }).Records.Single();
            var decision = Decision(incident); decision.VerifiedModel = false; Assert.Throws<ArgumentException>(() => store.ApplyDecision(decision));
            decision.VerifiedModel = true; Assert.True(store.ApplyDecision(decision).Recorded); Assert.False(store.GetGate(a.ModelScopeKey).Blocked);
            Assert.True(store.GetGate(b.ModelScopeKey).Blocked); Assert.Equal("unknown", store.GetOperation(op.OperationId).Outcome);
        }
        [Fact] public void PaginationKeepsHighWatermarkAndRejectsFilterChange()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            for (var i = 0; i < 4; i++) Incident(store, m.ModelScopeKey, op);
            var query = new FailureRecordQuery { ModelScopeKey = m.ModelScopeKey, Limit = 2, IncludeDetails = true };
            var first = store.Query(query); Assert.Equal(2, first.Records.Count); Assert.NotNull(first.NextCursor);
            Incident(store, m.ModelScopeKey, op); query.Cursor = first.NextCursor;
            var second = store.Query(query); Assert.Equal(2, second.Records.Count); Assert.Null(second.NextCursor);
            Assert.Empty(first.Records.Select(r => r.IncidentId).Intersect(second.Records.Select(r => r.IncidentId)));
            query.State = "open"; Assert.Throws<ArgumentException>(() => store.Query(query));
        }
        [Fact] public void NewestFirstPagesFromLatestKeepsHighWatermarkAndRejectsDirectionChange()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            var made = Enumerable.Range(0, 5).Select(_ => Incident(store, m.ModelScopeKey, op).IncidentId).ToList();
            var query = new FailureRecordQuery { ModelScopeKey = m.ModelScopeKey, Limit = 2, NewestFirst = true };
            var first = store.Query(query); Assert.Equal(new[] { made[4], made[3] }, first.Records.Select(r => r.IncidentId));
            Incident(store, m.ModelScopeKey, op); query.Cursor = first.NextCursor;
            var second = store.Query(query); Assert.Equal(new[] { made[2], made[1] }, second.Records.Select(r => r.IncidentId));
            query.Cursor = second.NextCursor;
            var third = store.Query(query); Assert.Equal(new[] { made[0] }, third.Records.Select(r => r.IncidentId)); Assert.Null(third.NextCursor);
            query.Cursor = first.NextCursor; query.NewestFirst = false; Assert.Throws<ArgumentException>(() => store.Query(query));
        }
        [Fact] public void SqliteLockProducesDurableFallbackAndRecoveryNeverReplaysOrAccepts()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            var blocked = new FailureIncident { OperationId = op.OperationId, ModelScopeKey = m.ModelScopeKey, Messages = new List<FailureMessage> { FailureCoreTests.Warning() } };
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                connection.Open(); using (var tx = connection.BeginTransaction())
                {
                    var watch = Stopwatch.StartNew(); var result = store.RecordIncident(blocked); watch.Stop();
                    Assert.Equal("fallback", result.Persistence); Assert.True(result.Durable); Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
                    Assert.True(new FailureLedgerStore(Db, true).GetGate(m.ModelScopeKey).Blocked);
                }
            }
            Assert.Equal(1, store.RecoverPending()); Assert.Equal(0, store.RecoverPending());
            var recovered = store.Query(new FailureRecordQuery { IncidentId = blocked.IncidentId }).Records.Single();
            Assert.Equal("open", recovered.State); Assert.Equal("storage_uncertainty", recovered.Action); Assert.False(recovered.Complete);
            Assert.True(store.GetGate(m.ModelScopeKey).Blocked);
        }
        [Fact] public void FailedUiDecisionLeavesRulesAndGateUnchanged()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey); var incident = Incident(store, m.ModelScopeKey, op);
            var decision = Decision(incident, "create_rule"); decision.Rule = Rule(incident);
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            { connection.Open(); using (var tx = connection.BeginTransaction()) Assert.Equal("failed", store.ApplyDecision(decision).Persistence); }
            Assert.Empty(store.GetRules(m.ModelScopeKey)); Assert.True(store.GetGate(m.ModelScopeKey).Blocked);
            Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(Db), "pending")));
        }
        [Fact] public void CorruptDatabaseDoesNotPretendClearOrDurableWhenFallbackAlsoUnwritable()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Db)); File.WriteAllText(Db, "corrupt database");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Db), "pending"), "blocks directory creation");
            var store = Store(); var op = new FailureOperation { ModelScopeKeys = new List<string> { "model" } };
            var result = store.SaveOperation(op); Assert.Equal("failed", result.Persistence); Assert.False(result.Durable);
            Assert.Throws<SqliteException>(() => new FailureLedgerStore(Db, true).GetGate("model"));
        }
        [Fact] public void OperationResultPersistsOnlyBoundedSafeReceipts()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            op.FinalResult = new JObject { ["result"] = "raw code argument token", ["success"] = false,
                ["_failure"] = new JObject { ["path"] = @"C:\private\sample.rvt", ["description"] = @"C:\private\sample.rvt bearer secretabcd12345" } };
            op.UpdatedUtc = DateTimeOffset.UtcNow; Assert.True(store.SaveOperation(op).Recorded);
            var json = FailureJson.Serialize(store.GetOperation(op.OperationId));
            Assert.DoesNotContain("raw code argument", json); Assert.DoesNotContain("private", json); Assert.DoesNotContain("secretabcd12345", json);
        }
        [Fact] public void CompletedUnverifiedCapabilityDoesNotAloneLockButActualUncertaintyDoes()
        {
            var store = Store(); var m = Model(store);
            var op = new FailureOperation { ModelScopeKeys = new List<string> { m.ModelScopeKey }, Execution = "completed", Outcome = "unknown",
                MutationApplied = null, Complete = true, ObservationCoverage = "dynamic_code_unverified", RequiresReview = false };
            Assert.True(store.SaveOperation(op).Recorded); Assert.False(store.GetGate(m.ModelScopeKey).Blocked);
            op.RequiresReview = true; op.UpdatedUtc = DateTimeOffset.UtcNow; Assert.True(store.SaveOperation(op).Recorded);
            Assert.True(store.GetGate(m.ModelScopeKey).Blocked);
        }
        [Fact] public void CurrentVerifiedUiRevisionCanAuthorizeRetryAfterRollbackChangedRevision()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey); var incident = Incident(store, m.ModelScopeKey, op);
            var decision = Decision(incident, "accept_once"); decision.DocumentRevision = "revision_after_rollback";
            decision.Grant = new FailureGrant { ModelScopeKey = m.ModelScopeKey, DefinitionId = "warning_a", RevitYear = 2024, MaxCount = 1,
                ExistingElementIds = new List<long> { 10 }, RequestHash = op.RequestHash, DocumentRevision = decision.DocumentRevision };
            Assert.True(store.ApplyDecision(decision).Recorded);
            Assert.Equal("revision_after_rollback", store.GetGrants(m.ModelScopeKey).Single().DocumentRevision);
            Assert.Equal("revision_a", store.Query(new FailureRecordQuery { IncidentId = incident.IncidentId }).Records.Single().DocumentRevision);
        }
        [Fact] public void ObservedExactDialogMayCreateRuleButOtherYearsStayManual()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey, "committed");
            var incident = new FailureIncident { ModelScopeKey = m.ModelScopeKey, OperationId = op.OperationId, State = "observed", RevitYear = 2027,
                OperationContext = "open:ignore_unresolved_references", Messages = new List<FailureMessage> {
                    new FailureMessage { Severity = "TaskDialog", DefinitionId = "TaskDialog_Unresolved_References" } } };
            Assert.True(store.RecordIncident(incident).Recorded); var decision = Decision(incident, "create_rule");
            decision.Rule = new FailureRule { ModelScopeKey = m.ModelScopeKey, DefinitionId = incident.Messages[0].DefinitionId, Severity = "TaskDialog",
                RevitYear = 2027, OperationContext = incident.OperationContext, MaxCount = 1 };
            Assert.True(store.ApplyDecision(decision).Recorded);
            var accepted = new FailureIncident { ModelScopeKey = m.ModelScopeKey, OperationId = op.OperationId, State = "accepted_by_rule", RevitYear = 2027,
                OperationContext = incident.OperationContext, Messages = incident.Messages, RuleIds = new List<string> { decision.Rule.RuleId } };
            Assert.True(store.RecordIncident(accepted).Recorded);
            accepted.IncidentId = Guid.NewGuid().ToString("N"); accepted.RevitYear = 2024;
            Assert.False(store.RecordIncident(accepted).Recorded);
        }
        [Fact] public void NativeGrantMatchesActionContextHashRevisionAndConsumesOnce()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey, "cancelled");
            var incident = new FailureIncident { OperationId = op.OperationId, ModelScopeKey = m.ModelScopeKey, RevitYear = 2024,
                NativeAction = "sync", NativeContextHash = "context", RequestHash = op.RequestHash, DocumentRevision = op.DocumentRevision };
            Assert.True(store.RecordIncident(incident).Recorded);
            var decision = Decision(incident, "native_grant"); decision.Grant = new FailureGrant { ModelScopeKey = m.ModelScopeKey, RevitYear = 2024,
                NativeAction = "sync", NativeContextHash = "context", RequestHash = op.RequestHash, DocumentRevision = op.DocumentRevision };
            Assert.True(store.ApplyDecision(decision).Recorded); var grants = store.GetGrants(m.ModelScopeKey);
            Assert.NotNull(FailurePolicy.MatchNativeGrant(grants, m.ModelScopeKey, 2024, "sync", "context", op.RequestHash, op.DocumentRevision));
            Assert.Null(FailurePolicy.MatchNativeGrant(grants, m.ModelScopeKey, 2024, "save", "context", op.RequestHash, op.DocumentRevision));
            Assert.True(store.InvalidateGrants(m.ModelScopeKey).Recorded);
            Assert.Null(FailurePolicy.MatchNativeGrant(store.GetGrants(m.ModelScopeKey), m.ModelScopeKey, 2024, "sync", "context", op.RequestHash, op.DocumentRevision));
        }
        [Fact] public void FinalCompactionPreservesFailureIdentityActionGateAndPersistence()
        {
            var store = Store(); var m = Model(store); var op = Operation(store, m.ModelScopeKey);
            op.FinalResult = new JObject { ["success"] = false, ["_failure"] = new JObject {
                ["operationId"] = op.OperationId, ["incidentIds"] = new JArray("incident_id"), ["modelScopeKey"] = m.ModelScopeKey,
                ["action"] = "rolled_back", ["gate"] = "open", ["requiresReview"] = true, ["persistence"] = "recorded", ["complete"] = true,
                ["groups"] = new JArray(Enumerable.Range(0, 294).Select(i => new JObject { ["description"] = new string('界', 4096) })) } };
            op.UpdatedUtc = DateTimeOffset.UtcNow; Assert.True(store.SaveOperation(op).Recorded);
            var final = store.GetOperation(op.OperationId).FinalResult;
            Assert.Equal("incident_id", final["_failure"]["incidentIds"][0].Value<string>());
            Assert.Equal("open", final["_failure"].Value<string>("gate")); Assert.True(final["_failure"].Value<bool>("requiresReview")); Assert.Equal("recorded", final["_failure"].Value<string>("persistence"));
            Assert.Equal("rolled_back", final["_failure"].Value<string>("action")); Assert.True(System.Text.Encoding.UTF8.GetByteCount(final.ToString()) <= 4096);
        }
        [Fact] public void OperationFallbackRecoveryCreatesReviewableIncidentAndDoesNotClaimFinalOutcome()
        {
            var store = Store(); var m = Model(store); var op = new FailureOperation { ModelScopeKeys = new List<string> { m.ModelScopeKey }, HostInstanceId = "host" };
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            { connection.Open(); using (var tx = connection.BeginTransaction()) Assert.Equal("fallback", store.SaveOperation(op).Persistence); }
            Assert.Equal(1, store.RecoverPending()); Assert.Equal("interrupted_unknown", store.GetOperation(op.OperationId).Execution);
            var incident = store.Query(new FailureRecordQuery { OperationId = op.OperationId }).Records.Single();
            Assert.Equal("open", incident.State); Assert.True(store.ApplyDecision(Decision(incident)).Recorded); Assert.False(store.GetGate(m.ModelScopeKey).Blocked);
        }
        [Fact] public void ProvenNormalSaveReplacementAliasPreservesGateButIndependentCopyDoesNot()
        {
            var store = Store(); var model = Model(store); var op = Operation(store, model.ModelScopeKey); Incident(store, model.ModelScopeKey, op);
            Assert.True(store.RecordPhysicalAlias(model.ModelScopeKey, "replaced_physical_file").Recorded);
            var replacement = Model(new FailureLedgerStore(Db), "replaced_physical_file", "path_a");
            Assert.Equal(model.ModelScopeKey, replacement.ModelScopeKey); Assert.True(store.GetGate(replacement.ModelScopeKey).Blocked);
            var independentCopy = Model(store, "copied_physical_file", "path_copy");
            Assert.NotEqual(model.ModelScopeKey, independentCopy.ModelScopeKey); Assert.False(store.GetGate(independentCopy.ModelScopeKey).Blocked);
        }
        [Fact] public void LiveReservationPreventsTwoHostsStartingSameModelAndAllowsOtherModel()
        {
            var store = Store(); var a = Model(store); var b = Model(store, "physical_b");
            var first = new FailureOperation { HostInstanceId = "host_one", ModelScopeKeys = new List<string> { a.ModelScopeKey } };
            var second = new FailureOperation { HostInstanceId = "host_two", ModelScopeKeys = new List<string> { a.ModelScopeKey } };
            using var firstActivity = store.BeginActivity(first.OperationId);
            using var secondActivity = store.BeginActivity(second.OperationId);
            Assert.True(store.ReserveOperation(first).Recorded);
            Assert.Equal("REVIT_BUSY", new FailureLedgerStore(Db).ReserveOperation(second).ErrorCode);
            Assert.Null(store.GetOperation(second.OperationId));
            second.ModelScopeKeys = new List<string> { b.ModelScopeKey }; Assert.True(store.ReserveOperation(second).Recorded);
            Assert.True(store.ReserveOperation(first).Recorded);
            first.ModelScopeKeys.Add(b.ModelScopeKey); Assert.Equal("REVIT_BUSY", store.ReserveOperation(first).ErrorCode);
        }
        [Fact] public async System.Threading.Tasks.Task SimultaneousHostReservationsPermitExactlyOneWriter()
        {
            var store = Store(); var model = Model(store);
            using (var barrier = new System.Threading.Barrier(2))
            {
                var tasks = Enumerable.Range(1, 2).Select(n => System.Threading.Tasks.Task.Run(() => {
                    var contender = new FailureLedgerStore(Db);
                    var op = new FailureOperation { HostInstanceId = "host_" + n, ModelScopeKeys = new List<string> { model.ModelScopeKey } };
                    using var activity = contender.BeginActivity(op.OperationId);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
                    var result = contender.ReserveOperation(op);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
                    return result;
                })).ToArray();
                var results = await System.Threading.Tasks.Task.WhenAll(tasks);
                Assert.Single(results.Where(r => r.Recorded)); Assert.Single(results.Where(r => r.ErrorCode == "REVIT_BUSY"));
            }
        }
        [Fact] public void FailedGrantInvalidationIsDurableAndRecoveredBeforeGateReopens()
        {
            var store = Store(); var model = Model(store); var op = Operation(store, model.ModelScopeKey); var incident = Incident(store, model.ModelScopeKey, op);
            var decision = Decision(incident, "accept_once"); decision.Grant = new FailureGrant { ModelScopeKey = model.ModelScopeKey,
                DefinitionId = "warning_a", RevitYear = 2024, MaxCount = 1, ExistingElementIds = new List<long> { 10 },
                RequestHash = op.RequestHash, DocumentRevision = op.DocumentRevision };
            Assert.True(store.ApplyDecision(decision).Recorded);
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            { connection.Open(); using (var tx = connection.BeginTransaction()) Assert.Equal("fallback", store.InvalidateGrants(model.ModelScopeKey).Persistence); }
            Assert.True(new FailureLedgerStore(Db, true).GetGate(model.ModelScopeKey).Blocked);
            Assert.Equal(1, store.RecoverPending()); Assert.False(store.GetGrants(model.ModelScopeKey).Single().Enabled);
            Assert.False(store.GetGate(model.ModelScopeKey).Blocked);
        }
        [Fact] public void MissingPhysicalIdentityCannotBypassKnownUnresolvedAliasOrInheritRules()
        {
            var store = Store(); var original = Model(store, "known_physical", "known_model_key");
            var op = Operation(store, original.ModelScopeKey); var accepted = Incident(store, original.ModelScopeKey, op);
            var createRule = Decision(accepted, "create_rule"); createRule.Rule = Rule(accepted); Assert.True(store.ApplyDecision(createRule).Recorded);
            var unresolved = Incident(store, original.ModelScopeKey, op);
            var unknown = store.ResolveModel(new FailureModelIdentity { ModelKey = "known_model_key", PhysicalKey = null,
                HostInstanceId = "new_host", LiveDocumentId = "new_doc", Title = "Sample" });
            Assert.NotEqual(original.ModelScopeKey, unknown.ModelScopeKey); Assert.True(unknown.IsTransient);
            Assert.Empty(store.GetRules(unknown.ModelScopeKey));
            var gate = new FailureLedgerStore(Db, true).GetGate(unknown.ModelScopeKey);
            Assert.True(gate.Blocked); Assert.Equal("FAILURE_IDENTITY_UNCERTAIN", gate.Reason); Assert.Contains(unresolved.IncidentId, gate.IncidentIds);
            var synthetic = store.Query(new FailureRecordQuery { ModelScopeKey = unknown.ModelScopeKey, IncludeDetails = true }).Records.Single();
            Assert.Equal("identity_uncertain", synthetic.Action); Assert.Contains(original.ModelScopeKey, synthetic.RelatedModelScopeKeys);
            Assert.True(store.ApplyDecision(Decision(synthetic)).Recorded);
            Assert.True(store.GetGate(unknown.ModelScopeKey).Blocked); // reviewing ambiguity alone cannot clear the original model issue
            Assert.True(store.ReserveOperation(new FailureOperation { Execution = "completed", Outcome = "committed", ModelScopeKeys = new List<string> { unknown.ModelScopeKey } }).Recorded);
            var provenCopy = Model(store, "independent_physical", "known_model_key");
            Assert.False(store.GetGate(provenCopy.ModelScopeKey).Blocked); Assert.Empty(store.GetRules(provenCopy.ModelScopeKey));
            Assert.True(store.ApplyDecision(Decision(unresolved)).Recorded);
            Assert.False(store.GetGate(unknown.ModelScopeKey).Blocked);
        }
        [Fact] public void UnknownAliasTracksFutureBlockersWhileNativeDetachedScopeStaysSeparate()
        {
            var store = Store(); var original = Model(store, "known_physical", "known_model_key");
            var unknown = store.ResolveModel(new FailureModelIdentity { ModelKey = "known_model_key", HostInstanceId = "host_new", LiveDocumentId = "doc_new" });
            Assert.False(store.GetGate(unknown.ModelScopeKey).Blocked);
            var op = Operation(store, original.ModelScopeKey); Incident(store, original.ModelScopeKey, op);
            Assert.True(store.GetGate(unknown.ModelScopeKey).Blocked);
            var detached = store.ResolveModel(new FailureModelIdentity { ModelKey = "known_model_key", IsTransient = true,
                HostInstanceId = "host_detached", LiveDocumentId = "doc_detached" });
            Assert.False(store.GetGate(detached.ModelScopeKey).Blocked);
        }
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AmbiguousAndProvenFileReservationsExcludeEachOtherInBothOrders(bool ambiguousFirst)
        {
            var store = Store(); var proven = Model(store, "known_physical", "known_model_key");
            var ambiguous = store.ResolveModel(new FailureModelIdentity { ModelKey = "known_model_key", HostInstanceId = "ambiguous_host", LiveDocumentId = "ambiguous_doc" });
            var firstScope = ambiguousFirst ? ambiguous.ModelScopeKey : proven.ModelScopeKey;
            var secondScope = ambiguousFirst ? proven.ModelScopeKey : ambiguous.ModelScopeKey;
            var first = new FailureOperation { HostInstanceId = "first_host", ModelScopeKeys = new List<string> { firstScope } };
            var second = new FailureOperation { HostInstanceId = "second_host", ModelScopeKeys = new List<string> { secondScope } };
            using var activity = store.BeginActivity(first.OperationId);
            Assert.True(store.ReserveOperation(first).Recorded);
            Assert.True(new FailureLedgerStore(Db, true).GetGate(secondScope).Blocked);
            Assert.Equal("REVIT_BUSY", new FailureLedgerStore(Db).ReserveOperation(second).ErrorCode);
            Assert.Null(store.GetOperation(second.OperationId));
        }
        [Fact] public void ProvenScopeSeesActualAmbiguousFailureButNotDerivedIdentityExplanation()
        {
            var store = Store(); var proven = Model(store, "known_physical", "known_model_key");
            var originalOp = Operation(store, proven.ModelScopeKey); var originalIssue = Incident(store, proven.ModelScopeKey, originalOp);
            var ambiguous = store.ResolveModel(new FailureModelIdentity { ModelKey = "known_model_key", HostInstanceId = "new_host", LiveDocumentId = "new_doc" });
            Assert.True(store.ApplyDecision(Decision(originalIssue)).Recorded);
            Assert.False(store.GetGate(proven.ModelScopeKey).Blocked); // derived ambiguity does not feed back into its own candidate
            var realOp = Operation(store, ambiguous.ModelScopeKey); var realIssue = Incident(store, ambiguous.ModelScopeKey, realOp);
            Assert.True(store.GetGate(proven.ModelScopeKey).Blocked); Assert.Contains(realIssue.IncidentId, store.GetGate(proven.ModelScopeKey).IncidentIds);
            Assert.True(store.ApplyDecision(Decision(realIssue)).Recorded);
            Assert.False(store.GetGate(proven.ModelScopeKey).Blocked);
        }
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AmbiguousSiblingReservationsConflictInEitherOrder(bool firstSiblingFirst)
        {
            var store = Store(); Model(store, "known_physical", "known_model_key");
            var q1 = store.ResolveModel(new FailureModelIdentity { ModelKey = "known_model_key", HostInstanceId = "host_q1", LiveDocumentId = "doc_q1" });
            var q2 = store.ResolveModel(new FailureModelIdentity { ModelKey = "known_model_key", HostInstanceId = "host_q2", LiveDocumentId = "doc_q2" });
            var first = new FailureOperation { ModelScopeKeys = new List<string> { firstSiblingFirst ? q1.ModelScopeKey : q2.ModelScopeKey } };
            var second = new FailureOperation { ModelScopeKeys = new List<string> { firstSiblingFirst ? q2.ModelScopeKey : q1.ModelScopeKey } };
            using var activity = store.BeginActivity(first.OperationId);
            Assert.True(store.ReserveOperation(first).Recorded);
            Assert.True(new FailureLedgerStore(Db, true).GetGate(second.ModelScopeKeys[0]).Blocked);
            Assert.Equal("REVIT_BUSY", new FailureLedgerStore(Db).ReserveOperation(second).ErrorCode);
        }
        [Fact] public void SharedAmbiguousCandidateDoesNotMergeProvenDistinctPhysicalFiles()
        {
            var store = Store(); var k1 = Model(store, "physical_one", "shared_alias"); var k2 = Model(store, "physical_two", "shared_alias");
            var unknown = store.ResolveModel(new FailureModelIdentity { ModelKey = "shared_alias", HostInstanceId = "unknown_host", LiveDocumentId = "unknown_doc" });
            var first = new FailureOperation { ModelScopeKeys = new List<string> { k1.ModelScopeKey } };
            using var firstActivity = store.BeginActivity(first.OperationId);
            Assert.True(store.ReserveOperation(first).Recorded);
            Assert.False(store.GetGate(k2.ModelScopeKey).Blocked);
            var second = new FailureOperation { ModelScopeKeys = new List<string> { k2.ModelScopeKey } };
            using var secondActivity = store.BeginActivity(second.OperationId);
            Assert.True(new FailureLedgerStore(Db).ReserveOperation(second).Recorded);
            Assert.True(store.GetGate(unknown.ModelScopeKey).Blocked);
            Assert.Equal("REVIT_BUSY", store.ReserveOperation(new FailureOperation { ModelScopeKeys = new List<string> { unknown.ModelScopeKey } }).ErrorCode);
        }

        [Fact]
        public void Elicitation_channel_allows_only_synchronize_native_grant_and_abandon()
        {
            var store = Store();
            var model = Model(store, "sync_elicit_model", "path_sync_elicit");

            FailureIncident RecordNative(string nativeAction)
            {
                var op = new FailureOperation { Tool = "save_sync", ModelScopeKeys = new List<string> { model.ModelScopeKey }, RequestHash = "req_" + nativeAction, Execution = "completed", Outcome = "rolled_back" };
                var inc = new FailureIncident
                {
                    OperationId = op.OperationId,
                    ModelScopeKey = model.ModelScopeKey,
                    RevitYear = 2024,
                    Source = "native",
                    NativeAction = nativeAction,
                    NativeContextHash = "ctx_" + nativeAction,
                    OperationContext = nativeAction,
                    RequestHash = op.RequestHash,
                    DocumentRevision = "rev_1",
                    State = "open",
                    Complete = true
                };
                Assert.True(store.SaveOperation(op).Recorded);
                Assert.True(store.RecordIncident(inc).Recorded);
                return inc;
            }

            // 1. GetIncident returns persisted record and null for unknown ID.
            var syncAllow = RecordNative("synchronize");
            var fetched = store.GetIncident(syncAllow.IncidentId);
            Assert.NotNull(fetched);
            Assert.Equal(syncAllow.IncidentId, fetched.IncidentId);
            Assert.Null(store.GetIncident("inc_does_not_exist"));

            // 2. mcp_elicitation accepts native_grant on synchronize and records channel = mcp_elicitation.
            var grantDecision = new FailureDecision
            {
                IncidentId = syncAllow.IncidentId,
                ModelScopeKey = model.ModelScopeKey,
                Action = "native_grant",
                Channel = FailureLedgerStore.ElicitationChannel,
                Reason = "Allowed once by user via MCP elicitation (claude-code)",
                WindowsUser = "alice",
                VerifiedModel = true,
                DocumentRevision = "rev_1",
                Grant = new FailureGrant
                {
                    ModelScopeKey = model.ModelScopeKey,
                    RevitYear = 2024,
                    OperationContext = "synchronize",
                    NativeAction = "synchronize",
                    NativeContextHash = syncAllow.NativeContextHash,
                    RequestHash = syncAllow.RequestHash,
                    DocumentRevision = "rev_1",
                    ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5),
                    Enabled = true
                }
            };
            Assert.True(store.ApplyDecision(grantDecision).Recorded);
            Assert.Equal("accepted_once", store.GetIncident(syncAllow.IncidentId).State);
            var matchedGrant = FailurePolicy.MatchNativeGrant(store.GetGrants(model.ModelScopeKey), model.ModelScopeKey, 2024,
                "synchronize", syncAllow.NativeContextHash, syncAllow.RequestHash, "rev_1");
            Assert.NotNull(matchedGrant);

            // 3. mcp_elicitation accepts abandon on synchronize and marks incident resolved_abandoned.
            var syncDecline = RecordNative("synchronize");
            var abandonDecision = new FailureDecision
            {
                IncidentId = syncDecline.IncidentId,
                ModelScopeKey = model.ModelScopeKey,
                Action = "abandon",
                Channel = FailureLedgerStore.ElicitationChannel,
                Reason = "Declined by user via MCP elicitation (codex-mcp-client)",
                WindowsUser = "alice",
                VerifiedModel = false
            };
            Assert.True(store.ApplyDecision(abandonDecision).Recorded);
            Assert.Equal("resolved_abandoned", store.GetIncident(syncDecline.IncidentId).State);

            // 4. mcp_elicitation rejects non-allowed actions (create_rule, accept_once, rework, revoke_rule).
            var syncOther = RecordNative("synchronize");
            foreach (var forbiddenAction in new[] { "create_rule", "accept_once", "rework", "revoke_rule" })
            {
                Assert.Throws<ArgumentException>(() => store.ApplyDecision(new FailureDecision
                {
                    IncidentId = syncOther.IncidentId,
                    ModelScopeKey = model.ModelScopeKey,
                    Action = forbiddenAction,
                    Channel = FailureLedgerStore.ElicitationChannel,
                    Reason = "Attempt",
                    WindowsUser = "alice"
                }));
            }

            // 5. mcp_elicitation rejects non-synchronize native incidents (e.g., open) and warning incidents.
            var openIncident = RecordNative("open");
            Assert.Throws<ArgumentException>(() => store.ApplyDecision(new FailureDecision
            {
                IncidentId = openIncident.IncidentId,
                ModelScopeKey = model.ModelScopeKey,
                Action = "abandon",
                Channel = FailureLedgerStore.ElicitationChannel,
                Reason = "Attempt on open",
                WindowsUser = "alice"
            }));

            var warnOp = new FailureOperation { Tool = "create_wall", ModelScopeKeys = new List<string> { model.ModelScopeKey }, RequestHash = "req_warn", Execution = "completed", Outcome = "rolled_back" };
            var warnInc = new FailureIncident
            {
                OperationId = warnOp.OperationId,
                ModelScopeKey = model.ModelScopeKey,
                RevitYear = 2024,
                Source = "warning",
                State = "open",
                Complete = true
            };
            Assert.True(store.SaveOperation(warnOp).Recorded);
            Assert.True(store.RecordIncident(warnInc).Recorded);
            Assert.Throws<ArgumentException>(() => store.ApplyDecision(new FailureDecision
            {
                IncidentId = warnInc.IncidentId,
                ModelScopeKey = model.ModelScopeKey,
                Action = "abandon",
                Channel = FailureLedgerStore.ElicitationChannel,
                Reason = "Attempt on warning",
                WindowsUser = "alice"
            }));

            // 6. Plain "mcp" channel is STILL rejected even on synchronize.
            Assert.Throws<ArgumentException>(() => store.ApplyDecision(new FailureDecision
            {
                IncidentId = syncOther.IncidentId,
                ModelScopeKey = model.ModelScopeKey,
                Action = "abandon",
                Channel = "mcp",
                Reason = "Attempt via mcp",
                WindowsUser = "alice"
            }));
        }

        [Fact]
        public void InvalidateGrants_can_preserve_synchronize_grants_during_view_switches()
        {
            var store = Store();
            var m = Model(store, "view_switch_model", "path_view_switch");
            var opSync = Operation(store, m.ModelScopeKey, "cancelled");
            var syncInc = new FailureIncident
            {
                OperationId = opSync.OperationId, ModelScopeKey = m.ModelScopeKey, RevitYear = 2027,
                Source = "native", NativeAction = "synchronize", NativeContextHash = "ctx_sync",
                OperationContext = "synchronize", RequestHash = opSync.RequestHash, DocumentRevision = "live:1",
                State = "open", Action = "cancelled", Complete = true
            };
            Assert.True(store.RecordIncident(syncInc).Recorded);
            Assert.True(store.ApplyDecision(new FailureDecision
            {
                IncidentId = syncInc.IncidentId, ModelScopeKey = m.ModelScopeKey, Action = "native_grant",
                Channel = "revit_ui", WindowsUser = "alice", VerifiedModel = true, DocumentRevision = "live:1",
                Grant = new FailureGrant
                {
                    ModelScopeKey = m.ModelScopeKey, RevitYear = 2027, OperationContext = "synchronize",
                    NativeAction = "synchronize", NativeContextHash = "ctx_sync", RequestHash = opSync.RequestHash,
                    DocumentRevision = "live:1", ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5), Enabled = true
                }
            }).Recorded);

            var opWarn = Operation(store, m.ModelScopeKey, "rolled_back");
            var warnInc = Incident(store, m.ModelScopeKey, opWarn, action: "rolled_back");
            Assert.True(store.ApplyDecision(new FailureDecision
            {
                IncidentId = warnInc.IncidentId, ModelScopeKey = m.ModelScopeKey, Action = "accept_once",
                Channel = "revit_ui", WindowsUser = "alice", VerifiedModel = true, DocumentRevision = opWarn.DocumentRevision,
                Grant = new FailureGrant
                {
                    ModelScopeKey = m.ModelScopeKey, DefinitionId = "warning_a", RevitYear = 2024, MaxCount = 1,
                    ExistingElementIds = new List<long> { 10 }, RequestHash = opWarn.RequestHash,
                    DocumentRevision = opWarn.DocumentRevision, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5), Enabled = true
                }
            }).Recorded);

            // View switch invalidates warning grants but keeps synchronize grants alive.
            Assert.True(store.InvalidateGrants(m.ModelScopeKey, keepSynchronizeGrants: true).Recorded);
            Assert.NotNull(FailurePolicy.MatchNativeGrant(store.GetGrants(m.ModelScopeKey), m.ModelScopeKey, 2027,
                "synchronize", "ctx_sync", opSync.RequestHash, "live:1"));
            Assert.False(store.GetGrants(m.ModelScopeKey).Single(g => string.IsNullOrEmpty(g.NativeAction)).Enabled);

            // Real document change invalidates synchronize grants too.
            Assert.True(store.InvalidateGrants(m.ModelScopeKey, keepSynchronizeGrants: false).Recorded);
            Assert.Null(FailurePolicy.MatchNativeGrant(store.GetGrants(m.ModelScopeKey), m.ModelScopeKey, 2027,
                "synchronize", "ctx_sync", opSync.RequestHash, "live:1"));
        }

        [Fact]
        public void Stale_and_superseded_sync_approvals_close_without_touching_genuine_failures()
        {
            var store = Store();
            var m = Model(store, "non_sticky_sync", "path_non_sticky");

            FailureIncident MakeSync(string host, string action = "cancelled", bool complete = true)
            {
                var op = new FailureOperation
                {
                    HostInstanceId = host, Tool = "save_sync", ModelScopeKeys = new List<string> { m.ModelScopeKey },
                    RequestHash = Guid.NewGuid().ToString("N"), Execution = "completed",
                    Outcome = complete ? "cancelled" : "unknown", Complete = complete, RequiresReview = !complete
                };
                Assert.True(store.SaveOperation(op).Recorded);
                var inc = new FailureIncident
                {
                    OperationId = op.OperationId, ModelScopeKey = m.ModelScopeKey, RevitYear = 2027,
                    Source = "native", NativeAction = "synchronize", NativeContextHash = "ctx",
                    OperationContext = "synchronize", RequestHash = op.RequestHash, DocumentRevision = "live:1",
                    State = "open", Action = action, Complete = complete
                };
                Assert.True(store.RecordIncident(inc).Recorded);
                return inc;
            }

            var deadHostSync = MakeSync("dead-host");
            var deadHostCrash = MakeSync("dead-host", action: "outcome_unknown", complete: false);
            var liveHostSync1 = MakeSync("live-host");
            var liveHostSync2 = MakeSync("live-host");
            var warningInc = Incident(store, m.ModelScopeKey, Operation(store, m.ModelScopeKey, "rolled_back"), action: "rolled_back");

            // Startup cleanup expires only dead-host clean sync blocks.
            Assert.Equal(1, store.ExpireStaleSyncApprovalIncidents(new HashSet<string> { "live-host" }));
            Assert.Equal("resolved_abandoned", store.GetIncident(deadHostSync.IncidentId).State);
            Assert.Equal("open", store.GetIncident(deadHostCrash.IncidentId).State);
            Assert.Equal("open", store.GetIncident(liveHostSync1.IncidentId).State);
            Assert.Equal("open", store.GetIncident(liveHostSync2.IncidentId).State);
            Assert.Equal("open", store.GetIncident(warningInc.IncidentId).State);

            // Supersede keeps only the newest clean sync block.
            Assert.Equal(1, store.SupersedeOpenSyncApprovals(m.ModelScopeKey, liveHostSync2.IncidentId));
            Assert.Equal("resolved_abandoned", store.GetIncident(liveHostSync1.IncidentId).State);
            Assert.Equal("open", store.GetIncident(liveHostSync2.IncidentId).State);
            Assert.Equal("open", store.GetIncident(deadHostCrash.IncidentId).State);
            Assert.Equal("open", store.GetIncident(warningInc.IncidentId).State);

            // Expiring one stale sync incident closes it without affecting warnings or incomplete crashes.
            Assert.True(store.ExpireOpenSyncIncident(liveHostSync2.IncidentId));
            Assert.Equal("resolved_abandoned", store.GetIncident(liveHostSync2.IncidentId).State);
            Assert.False(store.ExpireOpenSyncIncident(deadHostCrash.IncidentId));
            Assert.False(store.ExpireOpenSyncIncident(warningInc.IncidentId));
            Assert.Equal("open", store.GetIncident(deadHostCrash.IncidentId).State);
            Assert.Equal("open", store.GetIncident(warningInc.IncidentId).State);

            // Clean authorized native completion does not emit the generic warning-review prompt.
            Assert.Equal("Authorized native action completed.", FailureCapture.NextStep(null, false, false, acceptedNative: true));
        }

        [Fact]
        public void Permanent_physical_alias_rejections_fail_closed_without_writing_pending_poison_file()
        {
            var store = Store();
            var transient = store.ResolveModel(new FailureModelIdentity
            {
                IsTransient = true, Title = "Unsaved", HostInstanceId = "host", LiveDocumentId = "doc_transient"
            });
            Assert.True(transient.IsTransient);

            // 1. Transient scope cannot receive a physical alias, fails closed in-session, and writes NO pending file.
            var transientResult = store.RecordPhysicalAlias(transient.ModelScopeKey, "phys_new_1");
            Assert.False(transientResult.Recorded);
            Assert.Equal("failed", transientResult.Persistence);
            Assert.False(transientResult.Durable);
            Assert.Equal("FAILURE_STORAGE_FAILED", transientResult.ErrorCode);
            Assert.False(store.HasPendingRecords());
            Assert.True(store.GetGate(transient.ModelScopeKey).Blocked);
            Assert.True(store.GetGate(FailureCapture.Fingerprint("physical:phys_new_1")).Blocked);

            // 2. Missing scope fails closed without writing a pending poison file.
            var missingResult = store.RecordPhysicalAlias("missing_scope_key", "phys_new_2");
            Assert.False(missingResult.Recorded);
            Assert.Equal("failed", missingResult.Persistence);
            Assert.False(store.HasPendingRecords());
            Assert.True(store.GetGate("missing_scope_key").Blocked);

            // 3. Collision with another persistent scope fails closed without writing a pending poison file.
            var modelA = Model(store, "phys_a", "path_a");
            var modelB = Model(store, "phys_b", "path_b");
            var collisionResult = store.RecordPhysicalAlias(modelA.ModelScopeKey, "phys_b");
            Assert.False(collisionResult.Recorded);
            Assert.Equal("failed", collisionResult.Persistence);
            Assert.False(store.HasPendingRecords());
            Assert.True(store.GetGate(modelA.ModelScopeKey).Blocked);
            Assert.True(store.GetGate(modelB.ModelScopeKey).Blocked);

            // 4. Genuine SQLite lock on a valid persistent physical alias STILL falls back to pending and recovers cleanly.
            var store2 = Store();
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                connection.Open();
                using (var tx = connection.BeginTransaction())
                {
                    var locked = store2.RecordPhysicalAlias(modelA.ModelScopeKey, "phys_a_replaced");
                    Assert.Equal("fallback", locked.Persistence);
                    Assert.True(locked.Durable);
                }
            }
            Assert.True(store2.HasPendingRecords());
            Assert.Equal(1, store2.RecoverPending());
            Assert.False(store2.HasPendingRecords());
            Assert.Equal(modelA.ModelScopeKey, Model(store2, "phys_a_replaced", "path_a").ModelScopeKey);
        }

        [Fact]
        public void RecoverPending_quarantines_transient_and_missing_physical_alias_while_recovering_healthy_pending_files()
        {
            var store = Store();
            var persistent = Model(store, "phys_healthy", "path_healthy");
            var transient = store.ResolveModel(new FailureModelIdentity
            {
                IsTransient = true, Title = "Transient", HostInstanceId = "host", LiveDocumentId = "doc_t"
            });

            var pending = Path.Combine(_root, "failures", "pending");
            var quarantine = Path.Combine(_root, "failures", "quarantine");
            Directory.CreateDirectory(pending);

            // Seed two unreplayable poison physical_alias files (transient scope + missing/post-reset scope).
            var transientPoisonBytes = new JObject
            {
                ["id"] = Guid.NewGuid().ToString("N"),
                ["kind"] = "physical_alias",
                ["scopes"] = new JArray(transient.ModelScopeKey, FailureCapture.Fingerprint("physical:phys_poison_1")),
                ["payload"] = new JObject { ["modelScopeKey"] = transient.ModelScopeKey, ["physicalKey"] = "phys_poison_1" }
            }.ToString(Newtonsoft.Json.Formatting.None);
            File.WriteAllText(Path.Combine(pending, "0001-transient-poison.json"), transientPoisonBytes);

            var missingPoisonBytes = new JObject
            {
                ["id"] = Guid.NewGuid().ToString("N"),
                ["kind"] = "physical_alias",
                ["scopes"] = new JArray("stale_missing_scope", FailureCapture.Fingerprint("physical:phys_poison_2")),
                ["payload"] = new JObject { ["modelScopeKey"] = "stale_missing_scope", ["physicalKey"] = "phys_poison_2" }
            }.ToString(Newtonsoft.Json.Formatting.None);
            File.WriteAllText(Path.Combine(pending, "0002-missing-poison.json"), missingPoisonBytes);

            // Seed healthy pending operation + incident files via a simulated lock.
            var healthyOp = new FailureOperation { ModelScopeKeys = new List<string> { persistent.ModelScopeKey }, HostInstanceId = "host" };
            var healthyInc = new FailureIncident
            {
                OperationId = healthyOp.OperationId, ModelScopeKey = persistent.ModelScopeKey,
                Messages = new List<FailureMessage> { FailureCoreTests.Warning("warn_healthy", 42) }
            };
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                connection.Open();
                using (var tx = connection.BeginTransaction())
                {
                    Assert.Equal("fallback", store.SaveOperation(healthyOp).Persistence);
                    Assert.Equal("fallback", store.RecordIncident(healthyInc).Persistence);
                }
            }

            var diagnostics = new List<string>();
            var prevDiag = FailureLedgerStore.Diagnostic;
            FailureLedgerStore.Diagnostic = diagnostics.Add;
            try
            {
                Assert.Equal(2, store.RecoverPending());
            }
            finally { FailureLedgerStore.Diagnostic = prevDiag; }

            Assert.False(store.HasPendingRecords());
            Assert.NotNull(store.GetOperation(healthyOp.OperationId));
            Assert.Contains(store.Query(new FailureRecordQuery { OperationId = healthyOp.OperationId }).Records,
                r => r.IncidentId == healthyInc.IncidentId);
            Assert.True(Directory.Exists(quarantine));
            Assert.Equal(transientPoisonBytes, File.ReadAllText(Path.Combine(quarantine, "0001-transient-poison.json")));
            Assert.Equal(missingPoisonBytes, File.ReadAllText(Path.Combine(quarantine, "0002-missing-poison.json")));
            Assert.Contains(diagnostics, d => d.Contains("Quarantined", StringComparison.Ordinal));
        }

        [Fact]
        public void RecoverPending_isolates_corrupt_and_collision_pending_files_while_recovering_healthy_files()
        {
            var store = Store();
            var modelA = Model(store, "phys_iso_a", "path_iso_a");
            var modelB = Model(store, "phys_iso_b", "path_iso_b");
            var op = Operation(store, modelA.ModelScopeKey);
            var inc = Incident(store, modelA.ModelScopeKey, op);
            var decision = Decision(inc, "accept_once");
            decision.Grant = new FailureGrant
            {
                ModelScopeKey = modelA.ModelScopeKey, DefinitionId = "warning_a", RevitYear = 2024, MaxCount = 1,
                ExistingElementIds = new List<long> { 10 }, RequestHash = op.RequestHash, DocumentRevision = op.DocumentRevision
            };
            Assert.True(store.ApplyDecision(decision).Recorded);

            // Queue a healthy invalidate_grants pending file under a SQLite write lock.
            using (var connection = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                connection.Open();
                using (var tx = connection.BeginTransaction())
                    Assert.Equal("fallback", store.InvalidateGrants(modelA.ModelScopeKey).Persistence);
            }

            var pending = Path.Combine(_root, "failures", "pending");
            var quarantine = Path.Combine(_root, "failures", "quarantine");
            // 1. Corrupt unreadable JSON file.
            File.WriteAllText(Path.Combine(pending, "corrupt.json"), "{not valid json");
            // 2. Physical-alias collision between two distinct persistent models (must stay fail-closed, NOT quarantined).
            File.WriteAllText(Path.Combine(pending, "collision.json"), new JObject
            {
                ["id"] = Guid.NewGuid().ToString("N"),
                ["kind"] = "physical_alias",
                ["scopes"] = new JArray(modelA.ModelScopeKey, modelB.ModelScopeKey),
                ["payload"] = new JObject { ["modelScopeKey"] = modelA.ModelScopeKey, ["physicalKey"] = "phys_iso_b" }
            }.ToString(Newtonsoft.Json.Formatting.None));
            // 3. Malformed physical_alias missing required keys (must stay fail-closed, NOT quarantined).
            File.WriteAllText(Path.Combine(pending, "malformed-alias.json"), new JObject
            {
                ["id"] = Guid.NewGuid().ToString("N"),
                ["kind"] = "physical_alias",
                ["scopes"] = new JArray(modelA.ModelScopeKey),
                ["payload"] = new JObject { ["modelScopeKey"] = "", ["physicalKey"] = "phys_x" }
            }.ToString(Newtonsoft.Json.Formatting.None));

            // RecoverPending still throws because corrupt/collision/malformed files failed,
            // yet the healthy invalidate_grants file WAS recovered and deleted.
            Assert.ThrowsAny<Exception>(() => store.RecoverPending());
            Assert.False(store.GetGrants(modelA.ModelScopeKey).Single().Enabled);
            Assert.Equal(3, Directory.GetFiles(pending, "*.json").Length);
            Assert.True(File.Exists(Path.Combine(pending, "corrupt.json")));
            Assert.True(File.Exists(Path.Combine(pending, "collision.json")));
            Assert.True(File.Exists(Path.Combine(pending, "malformed-alias.json")));
            Assert.False(Directory.Exists(quarantine));
        }

        [Fact]
        public void Reset_archives_and_restores_quarantine_folder_and_PruneBackups_cleans_quarantine_archives()
        {
            var store = Store();
            var model = Model(store, "phys_q_reset", "path_q_reset");
            Incident(store, model.ModelScopeKey, Operation(store, model.ModelScopeKey));
            var quarantine = Path.Combine(_root, "failures", "quarantine");
            Directory.CreateDirectory(quarantine);
            File.WriteAllText(Path.Combine(quarantine, "poison.json"), "preserved-poison");

            // Failed reset restores quarantine alongside pending.
            using (var c = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "CREATE TRIGGER prevent_reset_q BEFORE DELETE ON incidents BEGIN SELECT RAISE(ABORT,'simulated'); END;";
                cmd.ExecuteNonQuery();
            }
            Assert.Throws<SqliteException>(() => store.Reset(new DateTime(2026, 12, 30, 10, 0, 0)));
            Assert.Equal("preserved-poison", File.ReadAllText(Path.Combine(quarantine, "poison.json")));
            using (var c = new SqliteConnection("Data Source=" + Db + ";Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DROP TRIGGER prevent_reset_q;";
                cmd.ExecuteNonQuery();
            }

            // Successful reset moves quarantine beside the backup and clears live quarantine.
            var backup = store.Reset(new DateTime(2026, 12, 30, 10, 0, 1));
            Assert.False(Directory.Exists(quarantine));
            Assert.Equal("preserved-poison", File.ReadAllText(Path.Combine(backup + ".quarantine", "poison.json")));

            // PruneBackups removes both older backups (from the failed reset and the succeeded reset) plus .quarantine.
            var newer = Path.Combine(store.BackupFolder, "ledger-20261230-100002.db");
            File.WriteAllText(newer, "newer");
            File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddMinutes(1));
            Assert.Equal(2, FailureLedgerStore.PruneBackups(store.BackupFolder, newer, keep: 1));
            Assert.False(File.Exists(backup));
            Assert.False(Directory.Exists(backup + ".quarantine"));
        }

        public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    }
}
