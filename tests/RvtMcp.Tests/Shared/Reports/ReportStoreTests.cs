using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;
using Xunit;

namespace RvtMcp.Tests.Shared.Reports
{
    public class ReportStoreTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "report-store-tests-" + Guid.NewGuid().ToString("N"));

        private static AgentReport Report(string task, string summary = "synthetic")
        {
            return new AgentReport { TaskId = task, Summary = summary };
        }

        public void Dispose()
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        private string WriteReportFile(int index, string summary = "synthetic")
        {
            Directory.CreateDirectory(dir);
            var id = Guid.NewGuid().ToString("N");
            var report = new AgentReport { ReportId = id, TaskId = "task-" + index, Outcome = "completed", Summary = summary,
                CreatedUtc = "2026-12-15T00:00:00.0000000Z", UpdatedUtc = "2026-12-15T00:00:00.0000000Z" };
            var path = Path.Combine(dir, new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc).AddSeconds(index)
                .ToString("yyyyMMdd'T'HHmmssfff'Z'") + "-" + id + ".json");
            File.WriteAllText(path, ReportJson.Serialize(report));
            return path;
        }

        // RC-PRF-01: with 500 cached files, adding one file opens and parses exactly that one file.
        [Fact]
        public void Reload_parses_only_new_or_changed_files()
        {
            var store = new ReportStore(dir);
            var paths = Enumerable.Range(0, 500).Select(i => WriteReportFile(i)).ToList();
            Assert.Equal(500, store.LoadNewest().Count);
            Assert.Equal(500, store.ParsedFileCount);

            Assert.Equal(500, store.LoadNewest().Count);
            Assert.Equal(500, store.ParsedFileCount);

            WriteReportFile(500);
            Assert.Equal(500, store.LoadNewest().Count);
            Assert.Equal(501, store.ParsedFileCount);
        }

        // RC-PRF-01: a changed file (new length and write time) is read again; a deleted file leaves the list.
        [Fact]
        public void Reload_rereads_a_changed_file_and_drops_a_deleted_one()
        {
            var store = new ReportStore(dir);
            var paths = Enumerable.Range(0, 3).Select(i => WriteReportFile(i)).ToList();
            Assert.Equal(3, store.LoadNewest().Count);

            File.WriteAllText(paths[2], ReportJson.Serialize(new AgentReport { ReportId = Guid.NewGuid().ToString("N"), TaskId = "t", Outcome = "completed",
                Summary = "changed and longer", CreatedUtc = "2026-12-15T00:00:00.0000000Z", UpdatedUtc = "2026-12-15T00:01:00.0000000Z" }));
            File.SetLastWriteTimeUtc(paths[2], DateTime.UtcNow.AddMinutes(1));
            File.Delete(paths[1]);
            var reports = store.LoadNewest();

            Assert.Equal(4, store.ParsedFileCount);
            Assert.Equal(2, reports.Count);
            Assert.Contains(reports, r => r.Summary == "changed and longer");
        }

        // RC-PRF-01: a file over the 8 MiB read cap is skipped without being read.
        [Fact]
        public void Files_over_the_read_cap_are_skipped_unread()
        {
            var logs = new List<string>();
            var store = new ReportStore(dir, logs.Add);
            WriteReportFile(0);
            var large = Path.Combine(dir, "29991231T000000000Z-" + Guid.NewGuid().ToString("N") + ".json");
            using (var stream = new FileStream(large, FileMode.CreateNew)) stream.SetLength(ReportStore.MaxReadBytes + 1);

            var reports = store.LoadNewest();
            store.LoadNewest();

            Assert.Single(reports);
            Assert.Equal(1, store.ParsedFileCount);
            Assert.Single(logs, l => l.Contains("larger than 8 MiB"));
        }

        [Fact]
        public void Saves_new_reports_with_identity_timestamp_filename_and_no_temp_files()
        {
            var store = new ReportStore(dir);
            var first = Report("a");
            var second = Report("b");

            var before = DateTime.UtcNow;
            var saved = store.Save(first);
            store.Save(second);
            var after = DateTime.UtcNow;

            Assert.False(saved.Replaced);
            Assert.Equal(first.ReportId, saved.ReportId);
            Assert.Matches("^[0-9a-f]{32}$", first.ReportId);
            Assert.Equal(first.CreatedUtc, first.UpdatedUtc);
            var created = DateTime.Parse(first.CreatedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind);
            Assert.InRange(created, before, after);
            var files = Directory.GetFiles(dir, "*.json");
            Assert.Equal(2, files.Length);
            Assert.Contains(files, p => Path.GetFileName(p) == created.ToString("yyyyMMdd'T'HHmmssfff'Z'") + "-" + first.ReportId + ".json");
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }

        [Fact]
        public void Resending_replaces_same_file_and_missing_destination_is_recreated()
        {
            var store = new ReportStore(dir);
            var first = Report("a");
            store.Save(first);
            var path = Directory.GetFiles(dir, "*.json").Single();
            System.Threading.Thread.Sleep(20);
            var second = Report("a", "second");

            var result = store.Save(second);

            Assert.True(result.Replaced);
            Assert.Equal(first.ReportId, second.ReportId);
            Assert.Equal(first.CreatedUtc, second.CreatedUtc);
            Assert.NotEqual(first.UpdatedUtc, second.UpdatedUtc);
            Assert.Equal(path, Directory.GetFiles(dir, "*.json").Single());
            Assert.Equal("second", store.LoadNewest().Single().Summary);

            File.Delete(path);
            var third = Report("a");
            Assert.True(store.Save(third).Replaced);
            Assert.True(File.Exists(path));
            Assert.Equal(first.ReportId, third.ReportId);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }

        [Fact]
        public void New_store_does_not_replace_prior_process_report()
        {
            new ReportStore(dir).Save(Report("a"));
            var other = Report("a");

            Assert.False(new ReportStore(dir).Save(other).Replaced);
            Assert.Equal(2, Directory.GetFiles(dir, "*.json").Length);
        }

        [Fact]
        public void Loads_newest_by_filename_with_limit_skips_bad_and_future_and_logs_once()
        {
            Directory.CreateDirectory(dir);
            var logs = new List<string>();
            for (int i = 0; i < 503; i++)
                File.WriteAllText(Path.Combine(dir, i.ToString("D4") + ".json"), ReportJson.Serialize(Report(i.ToString())));
            File.WriteAllText(Path.Combine(dir, "9999.json"), "bad");
            File.WriteAllText(Path.Combine(dir, "9998.json"), "{\"schema_version\":2}");
            File.WriteAllText(Path.Combine(dir, "9999.tmp"), "ignored");
            var store = new ReportStore(dir, logs.Add);

            var loaded = store.LoadNewest();

            Assert.Equal(498, loaded.Count);
            Assert.Equal("502", loaded[0].TaskId);
            Assert.Equal("5", loaded.Last().TaskId);
            Assert.Equal(498, store.LoadNewest(1000).Count);
            Assert.Equal(2, logs.Count);
            Assert.Equal(new[] { "502", "501", "500" }, store.LoadNewest(5).Select(x => x.TaskId).ToArray());
        }

        [Fact]
        public void Exists_finds_only_saved_report_ids()
        {
            var store = new ReportStore(dir);
            Assert.False(store.Exists(Guid.NewGuid().ToString("N")));
            var report = Report("a");
            store.Save(report);

            Assert.True(store.Exists(report.ReportId));
            Assert.False(store.Exists(Guid.NewGuid().ToString("N")));
            Assert.False(store.Exists(null));
            Assert.False(store.Exists("*"));
            Assert.False(store.Exists(report.ReportId.ToUpperInvariant() + "0"));
            store.Delete(report.ReportId);
            Assert.False(store.Exists(report.ReportId));
        }

        [Fact]
        public void Delete_by_id_is_idempotent_even_after_external_delete()
        {
            var store = new ReportStore(dir);
            var report = Report("a");
            store.Save(report);

            store.Delete(report.ReportId);

            Assert.Empty(Directory.GetFiles(dir));
            store.Delete(report.ReportId);
            var next = Report("b");
            store.Save(next);
            File.Delete(Directory.GetFiles(dir).Single());
            store.Delete(next.ReportId);
        }

        [Fact]
        public void Store_preserves_content_without_masking()
        {
            const string input = "Bearer synthetic-token-123";
            Assert.NotEqual(input, SecretMasker.Mask(input));
            var store = new ReportStore(dir);
            var report = Report("a", input);
            report.Body = input + " [label](revit:123)";

            store.Save(report);
            var loaded = Assert.Single(store.LoadNewest());

            Assert.Equal(report.Summary, loaded.Summary);
            Assert.Equal(report.Body, loaded.Body);
        }

        [Fact]
        public async Task Concurrent_saves_and_loads_see_complete_reports()
        {
            var store = new ReportStore(dir);
            store.Save(Report("a"));

            var writer = Task.Run(() =>
            {
                for (int i = 0; i < 50; i++)
                    store.Save(Report("a", i.ToString()));
            });
            var reader = Task.Run(() =>
            {
                for (int i = 0; i < 50; i++)
                    Assert.Single(store.LoadNewest());
            });
            await Task.WhenAll(writer, reader);
        }

        [Fact]
        public void Save_retries_when_destination_is_briefly_held_open_for_read()
        {
            var store = new ReportStore(dir);
            store.Save(Report("a", "first"));
            var path = Directory.GetFiles(dir, "*.json").Single();

            using (var opened = new ManualResetEventSlim())
            {
                var holder = new Thread(() =>
                {
                    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        opened.Set();
                        Thread.Sleep(30);
                    }
                }) { IsBackground = true };
                holder.Start();
                try
                {
                    Assert.True(opened.Wait(TimeSpan.FromSeconds(5)));
                    var result = store.Save(Report("a", "second"));
                    Assert.True(result.Replaced);
                }
                finally { holder.Join(TimeSpan.FromSeconds(5)); }
            }

            Assert.Equal("second", Assert.Single(store.LoadNewest()).Summary);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }

        [Fact]
        public void Save_throws_and_cleans_temp_file_when_destination_stays_locked()
        {
            var store = new ReportStore(dir);
            store.Save(Report("a", "first"));
            var path = Directory.GetFiles(dir, "*.json").Single();
            var original = File.ReadAllText(path);

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<IOException>(() => store.Save(Report("a", "second")));

            Assert.Equal(original, File.ReadAllText(path));
            Assert.Equal("first", Assert.Single(store.LoadNewest()).Summary);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }

        [Fact]
        public void Delete_evicts_cache_and_task_map_so_resaving_same_task_creates_fresh_report()
        {
            var store = new ReportStore(dir);
            var first = Report("repeat-task", "first");
            var saved1 = store.Save(first);
            Assert.Single(store.LoadNewest());

            store.Delete(saved1.ReportId);
            Assert.Empty(store.LoadNewest());
            Assert.False(store.Exists(saved1.ReportId));

            // Malformed IDs (wrong length or non-hex) are ignored safely.
            store.Delete(saved1.ReportId + "0");
            store.Delete("not-a-guid");

            var second = Report("repeat-task", "second");
            var saved2 = store.Save(second);
            Assert.False(saved2.Replaced);
            Assert.NotEqual(saved1.ReportId, saved2.ReportId);
            Assert.Equal("second", Assert.Single(store.LoadNewest()).Summary);
        }

        [Fact]
        public void Save_validates_call_references_and_rejects_malformed_inconsistent_or_duplicate_entries()
        {
            var store = new ReportStore(dir);
            var callId = Guid.NewGuid().ToString("N");
            var session = Guid.NewGuid().ToString("N");
            var keyA = new string('a', 64);
            var keyB = new string('b', 64);
            const string at = "2026-12-15T00:00:00.0000000Z";

            ReportCallReference Valid(string key) => new ReportCallReference
            {
                CallId = callId, Session = session, Tool = "create_wall", At = at, ModelKey = key, HistoryRequested = true
            };

            // Valid multi-model call with consistent metadata and distinct ModelKeys (including null) saves cleanly.
            var valid = Report("valid-calls");
            valid.Changes = new ReportChanges { Calls = new List<ReportCallReference> { Valid(keyA), Valid(keyB), Valid(null) } };
            Assert.False(store.Save(valid).Replaced);

            // Null entry.
            var withNull = Report("null-call");
            withNull.Changes = new ReportChanges { Calls = new List<ReportCallReference> { null } };
            Assert.Throws<ArgumentException>(() => store.Save(withNull));

            // Invalid call_id.
            var badId = Report("bad-id");
            var badIdRef = Valid(keyA); badIdRef.CallId = "short";
            badId.Changes = new ReportChanges { Calls = new List<ReportCallReference> { badIdRef } };
            Assert.Throws<ArgumentException>(() => store.Save(badId));

            // Invalid model_key (uppercase / non-hex / wrong length).
            var badKey = Report("bad-key");
            var badKeyRef = Valid(new string('A', 64));
            badKey.Changes = new ReportChanges { Calls = new List<ReportCallReference> { badKeyRef } };
            Assert.Throws<ArgumentException>(() => store.Save(badKey));

            // Inconsistent timestamp across entries sharing the same call_id.
            var mismatchedAt = Report("mismatched-at");
            var secondRef = Valid(keyB); secondRef.At = "2026-12-15T00:00:01.0000000Z";
            mismatchedAt.Changes = new ReportChanges { Calls = new List<ReportCallReference> { Valid(keyA), secondRef } };
            Assert.Throws<ArgumentException>(() => store.Save(mismatchedAt));

            // Duplicate (call_id, model_key).
            var duplicate = Report("duplicate");
            duplicate.Changes = new ReportChanges { Calls = new List<ReportCallReference> { Valid(keyA), Valid(keyA) } };
            Assert.Throws<ArgumentException>(() => store.Save(duplicate));

            // Over 1024 references.
            var tooMany = Report("too-many");
            tooMany.Changes = new ReportChanges
            {
                Calls = Enumerable.Range(0, 1025).Select(_ => new ReportCallReference
                {
                    CallId = Guid.NewGuid().ToString("N"), Session = session, Tool = "create_wall", At = at, ModelKey = keyA, HistoryRequested = true
                }).ToList()
            };
            Assert.Throws<ArgumentException>(() => store.Save(tooMany));
        }

        [Fact]
        public void LoadById_loads_local_report_even_outside_top_500_and_refuses_imported()
        {
            var store = new ReportStore(dir);
            var oldestPath = WriteReportFile(0, "oldest-report");
            var oldestId = Path.GetFileNameWithoutExtension(oldestPath).Split('-').Last();
            for (var i = 1; i <= 505; i++)
                WriteReportFile(i, "newer-" + i);

            Assert.DoesNotContain(store.LoadNewest(500), r => r.ReportId == oldestId);

            // LoadById finds the older local report (case-insensitive hex).
            var loaded = store.LoadById(oldestId.ToUpperInvariant());
            Assert.NotNull(loaded);
            Assert.Equal(oldestId, loaded.ReportId);
            Assert.Equal("oldest-report", loaded.Summary);

            // Refuses imported reports under reports\imported\ and malformed IDs.
            var imported = new AgentReport
            {
                TaskId = "imp",
                Outcome = "completed",
                Summary = "Shared",
                CreatedUtc = "2026-12-15T00:00:00.0000000Z",
                Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = Guid.NewGuid().ToString("N") }
            };
            var savedImported = store.SaveImported(imported);
            Assert.Null(store.LoadById(savedImported.ReportId));
            Assert.Null(store.LoadById("not-a-valid-id"));
            Assert.Null(store.LoadById(Guid.NewGuid().ToString("N")));

            // Refuses a report with Share != null even if placed in top-level reports\.
            var plantedId = Guid.NewGuid().ToString("N");
            var planted = new AgentReport
            {
                ReportId = plantedId,
                TaskId = "planted",
                Outcome = "completed",
                Summary = "Planted",
                CreatedUtc = "2026-12-15T00:00:00.0000000Z",
                Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = plantedId }
            };
            File.WriteAllText(Path.Combine(dir, "20261215T010000000Z-" + plantedId + ".json"), ReportJson.Serialize(planted));
            Assert.Null(store.LoadById(plantedId));
        }

        // RV-PRF-03: ReportStore.Delete removes report-media\<id>\, report-media\temp\<id>\, and report-plans\<id>.json.
        [Fact]
        public void Delete_removes_active_media_temp_media_and_plan_sidecars()
        {
            var dataRoot = Path.Combine(dir, "root");
            var reportsDir = Path.Combine(dataRoot, "reports");
            var store = new ReportStore(reportsDir);
            var media = new ReportMediaStore(dataRoot);
            var saved = store.Save(Report("with-artifacts", "Has media"));

            var activeDir = media.ReportMediaDirectory(saved.ReportId);
            var tempDir = media.ReportTempMediaDirectory(saved.ReportId);
            var planPath = media.PlanFilePath(saved.ReportId);
            Directory.CreateDirectory(activeDir);
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(media.PlansRoot);
            File.WriteAllBytes(Path.Combine(activeDir, "a-12345678.png"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(tempDir, "a-12345678.thumb.jpg"), new byte[] { 4, 5, 6 });
            File.WriteAllText(planPath, "{\"steps\":[]}");

            store.Delete(saved.ReportId);

            Assert.False(store.Exists(saved.ReportId));
            Assert.False(Directory.Exists(activeDir));
            Assert.False(Directory.Exists(tempDir));
            Assert.False(File.Exists(planPath));
        }

        // P1-01: Cross-process named mutex serializes store access and recovers safely from AbandonedMutexException.
        [Fact]
        public async Task P1_01_ReportStoreLock_serializes_concurrent_delete_and_recovers_from_abandoned_mutex()
        {
            var dataRoot = Path.Combine(dir, "lock-root");
            var reportsDir = Path.Combine(dataRoot, "reports");
            var store = new ReportStore(reportsDir);
            var saved = store.Save(Report("lock-task", "Locked"));

            var deleteStarted = new ManualResetEventSlim(false);
            var deleteFinished = new ManualResetEventSlim(false);
            Task deleteTask;
            using (ReportStoreLock.Acquire(dataRoot))
            {
                deleteTask = Task.Run(() =>
                {
                    deleteStarted.Set();
                    store.Delete(saved.ReportId);
                    deleteFinished.Set();
                });

                Assert.True(deleteStarted.Wait(TimeSpan.FromSeconds(5)));
                // While ReportStoreLock is held on this thread, Delete on another thread MUST wait.
                Assert.False(deleteFinished.Wait(TimeSpan.FromMilliseconds(120)));
                Assert.True(store.Exists(saved.ReportId));
            }

            Assert.True(deleteFinished.Wait(TimeSpan.FromSeconds(5)));
            await deleteTask;
            Assert.False(store.Exists(saved.ReportId));

            // Abandon the named mutex on a background thread and verify ReportStoreLock.Acquire recovers cleanly.
            var mutexName = ReportStoreLock.MutexNameForDataRoot(dataRoot);
            var abandoner = new Thread(() =>
            {
                var m = new Mutex(initiallyOwned: false, name: mutexName);
                m.WaitOne(TimeSpan.FromSeconds(5));
                // Intentionally exit thread without releasing m -> triggers AbandonedMutexException for next waiter.
            }) { IsBackground = true };
            abandoner.Start();
            Assert.True(abandoner.Join(TimeSpan.FromSeconds(5)));

            using (var recovered = ReportStoreLock.Acquire(dataRoot, TimeSpan.FromSeconds(5)))
            {
                Assert.NotNull(recovered);
            }
        }

        // P2-02: ValidateShowReportTarget rejects missing report, imported report, missing attachment_id, and open_lightbox on attachment-free report.
        [Fact]
        public void P2_02_ValidateShowReportTarget_validates_attachment_id_and_open_lightbox()
        {
            var store = new ReportStore(dir);
            var withAtt = new AgentReport
            {
                TaskId = "with-att",
                Outcome = "completed",
                Summary = "With attachment",
                Attachments = new List<ReportAttachment>
                {
                    new ReportAttachment { Id = "plan_1", File = "plan_1-12345678.png", ThumbFile = "plan_1-12345678.thumb.jpg" }
                }
            };
            var savedWithAtt = store.Save(withAtt);
            var savedNoAtt = store.Save(Report("no-att", "Plain"));
            var savedImported = store.SaveImported(new AgentReport
            {
                TaskId = "imp",
                Outcome = "completed",
                Summary = "Shared",
                CreatedUtc = "2027-01-02T00:00:00.0000000Z",
                Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = Guid.NewGuid().ToString("N") }
            });

            Assert.StartsWith("REPORT_NOT_FOUND:", store.ValidateShowReportTarget(Guid.NewGuid().ToString("N"), null, false));
            Assert.StartsWith("REPORT_NOT_FOUND:", store.ValidateShowReportTarget(savedImported.ReportId, "plan_1", true));

            Assert.Null(store.ValidateShowReportTarget(savedWithAtt.ReportId, null, false));
            Assert.Null(store.ValidateShowReportTarget(savedWithAtt.ReportId, "plan_1", false));
            Assert.Null(store.ValidateShowReportTarget(savedWithAtt.ReportId, "PLAN_1", true));
            Assert.Null(store.ValidateShowReportTarget(savedWithAtt.ReportId, null, true));

            Assert.StartsWith("ATTACHMENT_NOT_FOUND:", store.ValidateShowReportTarget(savedWithAtt.ReportId, "missing_shot", false));
            Assert.StartsWith("ATTACHMENT_NOT_FOUND:", store.ValidateShowReportTarget(savedWithAtt.ReportId, "missing_shot", true));

            Assert.Null(store.ValidateShowReportTarget(savedNoAtt.ReportId, null, false));
            Assert.StartsWith("ATTACHMENT_NOT_FOUND:", store.ValidateShowReportTarget(savedNoAtt.ReportId, null, true));
            Assert.StartsWith("ATTACHMENT_NOT_FOUND:", store.ValidateShowReportTarget(savedNoAtt.ReportId, "plan_1", false));
        }
    }
}
