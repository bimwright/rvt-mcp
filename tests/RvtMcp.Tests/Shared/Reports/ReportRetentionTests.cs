using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;
using Xunit;

namespace RvtMcp.Tests.Shared.Reports
{
    [Collection("ServerStateConfig")]
    public class ReportRetentionTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "report-retention-tests-" + Guid.NewGuid().ToString("N"));
        private string dir => Path.Combine(root, "reports");

        public void Dispose()
        {
            LogRetentionPolicy.KeepAllOverride = false;
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        [Fact]
        public void Deletes_only_old_json_and_tmp_by_last_write_time()
        {
            Directory.CreateDirectory(dir);
            var now = DateTime.UtcNow;
            var cutoff = now.AddDays(-30);
            foreach (var name in new[] { "old.json", "old.tmp", "equal.json", "new.json", "old.txt" })
                File.WriteAllText(Path.Combine(dir, name), "synthetic");
            foreach (var name in new[] { "old.json", "old.tmp", "old.txt" })
                File.SetLastWriteTimeUtc(Path.Combine(dir, name), cutoff.AddSeconds(-1));
            File.SetLastWriteTimeUtc(Path.Combine(dir, "equal.json"), cutoff);
            File.SetLastWriteTimeUtc(Path.Combine(dir, "new.json"), now);

            var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), now, null);

            Assert.Equal(2, deleted);
            Assert.Equal(new[] { "equal.json", "new.json", "old.txt" }, Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void Missing_directory_and_locked_file_do_not_abort_cleanup()
        {
            var logs = new List<string>();
            var now = DateTime.UtcNow;

            Assert.Equal(0, ReportRetention.Cleanup(dir, TimeSpan.FromDays(1), now, logs.Add));

            Directory.CreateDirectory(dir);
            var locked = Path.Combine(dir, "locked.json");
            var other = Path.Combine(dir, "other.json");
            File.WriteAllText(locked, "x");
            File.WriteAllText(other, "x");
            File.SetLastWriteTimeUtc(locked, now.AddDays(-2));
            File.SetLastWriteTimeUtc(other, now.AddDays(-2));

            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.Equal(1, ReportRetention.Cleanup(dir, TimeSpan.FromDays(1), now, logs.Add));
                Assert.True(File.Exists(locked));
                Assert.False(File.Exists(other));
                Assert.NotEmpty(logs);
            }
        }

        // RV-PRF-03: orphan media, staging, and plan artifacts older than 5 min are swept; younger than 5 min survive.
        [Fact]
        public void Sweeps_orphan_media_staging_and_plans_older_than_5_minutes_while_preserving_fresh_ones()
        {
            var now = new DateTime(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
            var oldTime = now.AddMinutes(-10);
            var freshTime = now.AddMinutes(-2);
            var mediaStore = new ReportMediaStore(root);

            var liveId = Guid.NewGuid().ToString("N");
            var orphanOldId = Guid.NewGuid().ToString("N");
            var orphanFreshId = Guid.NewGuid().ToString("N");

            Directory.CreateDirectory(dir);
            var liveJson = Path.Combine(dir, "20270102T110000000Z-" + liveId + ".json");
            File.WriteAllText(liveJson, ReportJson.Serialize(new AgentReport { ReportId = liveId, TaskId = "live", Summary = "Live" }));
            File.SetLastWriteTimeUtc(liveJson, oldTime);

            // Active media dirs
            var liveMediaDir = mediaStore.ReportMediaDirectory(liveId);
            var orphanOldMediaDir = mediaStore.ReportMediaDirectory(orphanOldId);
            var orphanFreshMediaDir = mediaStore.ReportMediaDirectory(orphanFreshId);
            CreateDirWithFile(liveMediaDir, "img-12345678.png", 128, oldTime);
            CreateDirWithFile(orphanOldMediaDir, "img-12345678.png", 128, oldTime);
            CreateDirWithFile(orphanFreshMediaDir, "img-12345678.png", 128, freshTime);

            // Staging dirs
            var oldStageDir = mediaStore.StagingDirectory("op-old");
            var freshStageDir = mediaStore.StagingDirectory("op-fresh");
            CreateDirWithFile(oldStageDir, "img.png", 64, oldTime);
            CreateDirWithFile(freshStageDir, "img.png", 64, freshTime);

            // Plan files
            Directory.CreateDirectory(mediaStore.PlansRoot);
            var livePlan = mediaStore.PlanFilePath(liveId);
            var oldOrphanPlan = mediaStore.PlanFilePath(orphanOldId);
            var freshOrphanPlan = mediaStore.PlanFilePath(orphanFreshId);
            File.WriteAllText(livePlan, "{}"); File.SetLastWriteTimeUtc(livePlan, oldTime);
            File.WriteAllText(oldOrphanPlan, "{}"); File.SetLastWriteTimeUtc(oldOrphanPlan, oldTime);
            File.WriteAllText(freshOrphanPlan, "{}"); File.SetLastWriteTimeUtc(freshOrphanPlan, freshTime);

            var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), now, null);

            Assert.True(deleted >= 3);
            Assert.True(Directory.Exists(liveMediaDir));
            Assert.False(Directory.Exists(orphanOldMediaDir));
            Assert.True(Directory.Exists(orphanFreshMediaDir));

            Assert.False(Directory.Exists(oldStageDir));
            Assert.True(Directory.Exists(freshStageDir));

            Assert.True(File.Exists(livePlan));
            Assert.False(File.Exists(oldOrphanPlan));
            Assert.True(File.Exists(freshOrphanPlan));
        }

        // RV-PRF-03: global FIFO quota on active report-media\ prunes oldest dirs while keeping JSON reports intact (ResolveAttachmentFile -> Pruned).
        [Fact]
        public void Enforces_active_media_fifo_quota_while_keeping_report_json_and_marking_pruned()
        {
            var now = new DateTime(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
            var mediaStore = new ReportMediaStore(root);
            Directory.CreateDirectory(dir);

            var oldestId = Guid.NewGuid().ToString("N");
            var middleId = Guid.NewGuid().ToString("N");
            var newestId = Guid.NewGuid().ToString("N");

            var oldestJson = WriteLocalJson(oldestId, now.AddHours(-3));
            var middleJson = WriteLocalJson(middleId, now.AddHours(-2));
            var newestJson = WriteLocalJson(newestId, now.AddMinutes(-1)); // inside 5-min grace window

            CreateDirWithFile(mediaStore.ReportMediaDirectory(oldestId), "a-11111111.png", 1000, now.AddHours(-3));
            CreateDirWithFile(mediaStore.ReportMediaDirectory(middleId), "b-22222222.png", 1000, now.AddHours(-2));
            CreateDirWithFile(mediaStore.ReportMediaDirectory(newestId), "c-33333333.png", 1000, now.AddMinutes(-1));

            // Quota 2200 bytes: total is 3000 -> oldest (1000) is pruned, middle (1000) + newest (1000) = 2000 <= 2200 survive.
            var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), now, null, mediaQuotaBytes: 2200);

            Assert.Equal(1, deleted);
            Assert.True(File.Exists(oldestJson));
            Assert.True(File.Exists(middleJson));
            Assert.True(File.Exists(newestJson));
            Assert.False(Directory.Exists(mediaStore.ReportMediaDirectory(oldestId)));
            Assert.True(Directory.Exists(mediaStore.ReportMediaDirectory(middleId)));
            Assert.True(Directory.Exists(mediaStore.ReportMediaDirectory(newestId)));

            var resolved = mediaStore.ResolveAttachmentFile(oldestId, new ReportAttachment
            {
                Id = "a",
                File = "a-11111111.png",
                ThumbFile = "a-11111111.thumb.jpg",
                Storage = ReportAttachmentStorage.Active
            }, thumbnail: false, utcNow: now);
            Assert.Equal(AttachmentFileState.Pruned, resolved.State);
            Assert.Null(resolved.Path);
        }

        // RV-PRF-03: report-media\temp\ enforces 7-day TTL, FIFO size cap, and removes empty subdirectories.
        [Fact]
        public void Enforces_temp_media_ttl_and_fifo_quota_and_removes_empty_subdirs()
        {
            var now = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            var mediaStore = new ReportMediaStore(root);
            Directory.CreateDirectory(dir);

            var idExpired = Guid.NewGuid().ToString("N");
            var idLive = Guid.NewGuid().ToString("N");
            WriteLocalJson(idExpired, now.AddDays(-8));
            WriteLocalJson(idLive, now.AddDays(-2));

            var expiredDir = mediaStore.ReportTempMediaDirectory(idExpired);
            var expiredFile = CreateDirWithFile(expiredDir, "old-11111111.thumb.jpg", 400, now.AddDays(-8));

            var liveTempDir = mediaStore.ReportTempMediaDirectory(idLive);
            Directory.CreateDirectory(liveTempDir);
            var olderTemp = Path.Combine(liveTempDir, "opt1-22222222.thumb.jpg");
            var newerTemp = Path.Combine(liveTempDir, "opt2-33333333.thumb.jpg");
            File.WriteAllBytes(olderTemp, new byte[600]);
            File.SetLastWriteTimeUtc(olderTemp, now.AddDays(-3));
            File.WriteAllBytes(newerTemp, new byte[600]);
            File.SetLastWriteTimeUtc(newerTemp, now.AddDays(-1));

            // 7-day TTL removes expiredFile + its empty dir; 800-byte temp cap prunes olderTemp (600) leaving newerTemp (600).
            var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), now, null,
                mediaQuotaBytes: 50L * 1024 * 1024, tempTtl: TimeSpan.FromDays(7), tempQuotaBytes: 800);

            Assert.Equal(2, deleted);
            Assert.False(File.Exists(expiredFile));
            Assert.False(Directory.Exists(expiredDir));
            Assert.False(File.Exists(olderTemp));
            Assert.True(File.Exists(newerTemp));
        }

        // RV-PRF-03: BIMWRIGHT_KEEP_ALL_LOGS=1 skips all report, media, staging, temp, and plan cleanup.
        [Fact]
        public void Keep_all_logs_skips_all_report_and_media_cleanup()
        {
            var now = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            var oldTime = now.AddDays(-60);
            var mediaStore = new ReportMediaStore(root);
            Directory.CreateDirectory(dir);

            var oldReportId = Guid.NewGuid().ToString("N");
            var oldJson = WriteLocalJson(oldReportId, oldTime);
            var oldMedia = CreateDirWithFile(mediaStore.ReportMediaDirectory(oldReportId), "a-11111111.png", 2048, oldTime);
            var oldTemp = CreateDirWithFile(mediaStore.ReportTempMediaDirectory(oldReportId), "a-11111111.thumb.jpg", 2048, oldTime);
            var oldStage = CreateDirWithFile(mediaStore.StagingDirectory("op-keep"), "a.png", 1024, oldTime);
            Directory.CreateDirectory(mediaStore.PlansRoot);
            var oldPlan = mediaStore.PlanFilePath(oldReportId);
            File.WriteAllText(oldPlan, "{}");
            File.SetLastWriteTimeUtc(oldPlan, oldTime);

            LogRetentionPolicy.KeepAllOverride = true;
            try
            {
                var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(1), now, null,
                    mediaQuotaBytes: 100, tempTtl: TimeSpan.FromDays(1), tempQuotaBytes: 100);

                Assert.Equal(0, deleted);
                Assert.True(File.Exists(oldJson));
                Assert.True(File.Exists(oldMedia));
                Assert.True(File.Exists(oldTemp));
                Assert.True(File.Exists(oldStage));
                Assert.True(File.Exists(oldPlan));
            }
            finally
            {
                LogRetentionPolicy.KeepAllOverride = false;
            }
        }

        // B1: When reports\ enumeration fails (e.g. path is a file), do NOT wipe active media, temp media, or plans; only sweep stale staging.
        [Fact]
        public void Failed_reports_enumeration_does_not_wipe_active_media_temp_media_or_plans()
        {
            var now = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            var oldTime = now.AddDays(-10);
            var mediaStore = new ReportMediaStore(root);
            Directory.CreateDirectory(root);

            // Plant a file at the reports\ path so reports enumeration fails.
            File.WriteAllText(dir, "not a directory");

            var reportId = Guid.NewGuid().ToString("N");
            var activeFile = CreateDirWithFile(mediaStore.ReportMediaDirectory(reportId), "a-11111111.png", 512, oldTime);
            var tempFile = CreateDirWithFile(mediaStore.ReportTempMediaDirectory(reportId), "a-11111111.thumb.jpg", 256, oldTime);
            var staleStageDir = mediaStore.StagingDirectory("op-stale");
            CreateDirWithFile(staleStageDir, "s.png", 128, oldTime);
            Directory.CreateDirectory(mediaStore.PlansRoot);
            var planFile = mediaStore.PlanFilePath(reportId);
            File.WriteAllText(planFile, "{}");
            File.SetLastWriteTimeUtc(planFile, oldTime);

            var logs = new List<string>();
            var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), now, logs.Add,
                mediaQuotaBytes: 100, tempTtl: TimeSpan.FromDays(1), tempQuotaBytes: 100);

            Assert.Equal(1, deleted); // Only stale staging dir swept
            Assert.NotEmpty(logs);
            Assert.True(File.Exists(activeFile));
            Assert.True(File.Exists(tempFile));
            Assert.True(File.Exists(planFile));
            Assert.False(Directory.Exists(staleStageDir));
        }

        // B2: Junctions under report-media\ are unlinked safely without deleting files in the external target directory.
        [Fact]
        public void Cleanup_and_TryDeleteDirectorySafe_remove_only_junction_link_and_never_delete_target_files()
        {
            if (!OperatingSystem.IsWindows()) return;

            var mediaStore = new ReportMediaStore(root);
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(mediaStore.MediaRoot);

            var externalTarget1 = Path.Combine(root, "external-target-1");
            var externalTarget2 = Path.Combine(root, "external-target-2");
            Directory.CreateDirectory(externalTarget1);
            Directory.CreateDirectory(externalTarget2);
            var precious1 = Path.Combine(externalTarget1, "precious1.txt");
            var precious2 = Path.Combine(externalTarget2, "precious2.txt");
            File.WriteAllText(precious1, "do-not-delete-1");
            File.WriteAllText(precious2, "do-not-delete-2");

            // Case 1: top-level orphan junction under report-media\
            var topJunction = Path.Combine(mediaStore.MediaRoot, Guid.NewGuid().ToString("N"));
            // Case 2: normal orphan dir containing a nested child junction
            var parentOrphan = Path.Combine(mediaStore.MediaRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(parentOrphan);
            var localFile = Path.Combine(parentOrphan, "local.png");
            File.WriteAllBytes(localFile, new byte[] { 1, 2, 3 });
            var nestedJunction = Path.Combine(parentOrphan, "nested-link");

            ReportMediaTests.CreateJunctionOrFail(topJunction, externalTarget1);
            ReportMediaTests.CreateJunctionOrFail(nestedJunction, externalTarget2);

            try
            {
                // InspectDirectorySafe must not follow junctions or count external bytes.
                var topInfo = ReportMediaStore.InspectDirectorySafe(topJunction);
                Assert.True(topInfo.IsReparsePoint);
                Assert.Equal(0, topInfo.TotalBytes);

                var parentInfo = ReportMediaStore.InspectDirectorySafe(parentOrphan);
                Assert.False(parentInfo.IsReparsePoint);
                Assert.Equal(3, parentInfo.TotalBytes);

                // Run cleanup with utcNow 1 hour in the future so junction creation timestamps are past the 5-min grace window.
                var futureNow = DateTime.UtcNow.AddHours(1);
                var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), futureNow, null);

                Assert.True(deleted >= 2);
                Assert.False(Directory.Exists(topJunction));
                Assert.False(Directory.Exists(parentOrphan));
                Assert.False(File.Exists(localFile));
                // External targets and their files MUST remain completely intact!
                Assert.True(File.Exists(precious1));
                Assert.Equal("do-not-delete-1", File.ReadAllText(precious1));
                Assert.True(File.Exists(precious2));
                Assert.Equal("do-not-delete-2", File.ReadAllText(precious2));
            }
            finally
            {
                if (Directory.Exists(topJunction)) Directory.Delete(topJunction, recursive: false);
                if (Directory.Exists(nestedJunction)) Directory.Delete(nestedJunction, recursive: false);
            }
        }

        // M1: InspectDirectorySafe uses Max(dirWriteUtc, maxFileWriteUtc) so fresh dirs with older file timestamps
        // and older dirs with freshly updated files stay protected by the 5-min grace window.
        [Fact]
        public void InspectDirectorySafe_uses_max_write_time_to_honor_grace_window()
        {
            var now = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            var oldTime = now.AddMinutes(-20);
            var freshTime = now.AddMinutes(-1);
            var mediaStore = new ReportMediaStore(root);
            Directory.CreateDirectory(dir);

            // New directory created recently, containing a moved file that kept an older timestamp
            var freshDirOldFileId = Guid.NewGuid().ToString("N");
            var freshDirOldFile = mediaStore.ReportMediaDirectory(freshDirOldFileId);
            Directory.CreateDirectory(freshDirOldFile);
            var oldMovedFile = Path.Combine(freshDirOldFile, "a-11111111.png");
            File.WriteAllBytes(oldMovedFile, new byte[64]);
            File.SetLastWriteTimeUtc(oldMovedFile, oldTime);
            Directory.SetLastWriteTimeUtc(freshDirOldFile, freshTime);

            // Older directory containing a freshly updated file
            var oldDirFreshFileId = Guid.NewGuid().ToString("N");
            var oldDirFreshFile = mediaStore.ReportMediaDirectory(oldDirFreshFileId);
            Directory.CreateDirectory(oldDirFreshFile);
            var freshUpdatedFile = Path.Combine(oldDirFreshFile, "b-22222222.png");
            File.WriteAllBytes(freshUpdatedFile, new byte[64]);
            File.SetLastWriteTimeUtc(freshUpdatedFile, freshTime);
            Directory.SetLastWriteTimeUtc(oldDirFreshFile, oldTime);

            Assert.Equal(freshTime, ReportMediaStore.InspectDirectorySafe(freshDirOldFile).EffectiveWriteUtc);
            Assert.Equal(freshTime, ReportMediaStore.InspectDirectorySafe(oldDirFreshFile).EffectiveWriteUtc);

            var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), now, null);
            Assert.Equal(0, deleted);
            Assert.True(File.Exists(oldMovedFile));
            Assert.True(File.Exists(freshUpdatedFile));
        }

        // M5: Orphan temp dirs inside the 5-min grace window do NOT fall through into file deletion,
        // and fresh live temp files (< 5 min) are excluded from FIFO pruning.
        [Fact]
        public void Temp_media_grace_window_protects_fresh_orphan_dirs_and_fresh_live_files_from_ttl_and_fifo()
        {
            var now = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            var freshTime = now.AddMinutes(-2);
            var oldTtlTime = now.AddDays(-10);
            var olderLiveTime = now.AddDays(-2);
            var mediaStore = new ReportMediaStore(root);
            Directory.CreateDirectory(dir);

            // Orphan temp dir created 2 min ago, even though it contains a file with an old mtime & large size
            var freshOrphanId = Guid.NewGuid().ToString("N");
            var freshOrphanDir = mediaStore.ReportTempMediaDirectory(freshOrphanId);
            Directory.CreateDirectory(freshOrphanDir);
            var orphanFile = Path.Combine(freshOrphanDir, "opt-11111111.thumb.jpg");
            File.WriteAllBytes(orphanFile, new byte[900]);
            File.SetLastWriteTimeUtc(orphanFile, oldTtlTime);
            Directory.SetLastWriteTimeUtc(freshOrphanDir, freshTime);

            // Live temp dir with one older file (2 days ago) and one fresh file (2 min ago)
            var liveId = Guid.NewGuid().ToString("N");
            WriteLocalJson(liveId, olderLiveTime);
            var liveTempDir = mediaStore.ReportTempMediaDirectory(liveId);
            Directory.CreateDirectory(liveTempDir);
            var olderLiveFile = Path.Combine(liveTempDir, "old-22222222.thumb.jpg");
            var freshLiveFile = Path.Combine(liveTempDir, "new-33333333.thumb.jpg");
            File.WriteAllBytes(olderLiveFile, new byte[600]);
            File.SetLastWriteTimeUtc(olderLiveFile, olderLiveTime);
            File.WriteAllBytes(freshLiveFile, new byte[600]);
            File.SetLastWriteTimeUtc(freshLiveFile, freshTime);

            // Tiny 100-byte temp quota: olderLiveFile MUST be pruned, while freshOrphanDir/orphanFile AND freshLiveFile MUST survive!
            var deleted = ReportRetention.Cleanup(dir, TimeSpan.FromDays(30), now, null,
                mediaQuotaBytes: 50L * 1024 * 1024, tempTtl: TimeSpan.FromDays(7), tempQuotaBytes: 100);

            Assert.Equal(1, deleted);
            Assert.True(Directory.Exists(freshOrphanDir));
            Assert.True(File.Exists(orphanFile));
            Assert.False(File.Exists(olderLiveFile));
            Assert.True(File.Exists(freshLiveFile));
        }

        // P1-04: Junction at report-media\ skips active, staging, AND temp sweeps; junction at dataRoot aborts all sweeps.
        [Fact]
        public void P1_04_Cleanup_skips_all_media_sweeps_when_mediaRoot_is_junction_and_aborts_all_when_dataRoot_is_junction()
        {
            if (!OperatingSystem.IsWindows()) return;

            var now = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            var oldTime = now.AddHours(-2);

            // Case 1: report-media\ is a junction pointing to external directory containing old active, staging, and temp subdirs.
            var externalMedia = Path.Combine(root, "external-media");
            var extActiveFile = CreateDirWithFile(Path.Combine(externalMedia, Guid.NewGuid().ToString("N")), "a-11111111.png", 128, oldTime);
            var extStagingFile = CreateDirWithFile(Path.Combine(externalMedia, "staging", "op-old"), "s.png", 64, oldTime);
            var extTempFile = CreateDirWithFile(Path.Combine(externalMedia, "temp", Guid.NewGuid().ToString("N")), "t-11111111.thumb.jpg", 64, oldTime);

            var dataRoot1 = Path.Combine(root, "case1");
            var reportsDir1 = Path.Combine(dataRoot1, "reports");
            Directory.CreateDirectory(reportsDir1);
            var mediaRoot1 = Path.Combine(dataRoot1, "report-media");
            var plansRoot1 = Path.Combine(dataRoot1, "report-plans");
            Directory.CreateDirectory(plansRoot1);
            var orphanPlan = Path.Combine(plansRoot1, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(orphanPlan, "{}");
            File.SetLastWriteTimeUtc(orphanPlan, oldTime);

            ReportMediaTests.CreateJunctionOrFail(mediaRoot1, externalMedia);
            try
            {
                var logs = new List<string>();
                var deleted = ReportRetention.Cleanup(reportsDir1, TimeSpan.FromDays(30), now, logs.Add,
                    mediaQuotaBytes: 0, tempTtl: TimeSpan.FromMinutes(1), tempQuotaBytes: 0);

                // Only the safe sibling orphan plan should be deleted; active, staging, AND temp under mediaRoot MUST stay intact!
                Assert.Equal(1, deleted);
                Assert.False(File.Exists(orphanPlan));
                Assert.Contains(logs, l => l.Contains("report-media") && l.Contains("reparse"));
                Assert.True(File.Exists(extActiveFile));
                Assert.True(File.Exists(extStagingFile));
                Assert.True(File.Exists(extTempFile));
            }
            finally
            {
                if (Directory.Exists(mediaRoot1)) Directory.Delete(mediaRoot1, recursive: false);
            }

            // Case 2: dataRoot itself is a junction -> aborts ALL sweeps (reports, media, staging, temp, plans)!
            var externalDataRoot = Path.Combine(root, "external-data-root");
            var extReportsDir = Path.Combine(externalDataRoot, "reports");
            Directory.CreateDirectory(extReportsDir);
            var extOldJson = Path.Combine(extReportsDir, "20200101T000000000Z-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(extOldJson, "{}");
            File.SetLastWriteTimeUtc(extOldJson, oldTime);
            var extPlan = Path.Combine(externalDataRoot, "report-plans", Guid.NewGuid().ToString("N") + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(extPlan));
            File.WriteAllText(extPlan, "{}");
            File.SetLastWriteTimeUtc(extPlan, oldTime);

            var juncDataRoot = Path.Combine(root, "junc-data-root");
            ReportMediaTests.CreateJunctionOrFail(juncDataRoot, externalDataRoot);
            try
            {
                var logs2 = new List<string>();
                var deleted2 = ReportRetention.Cleanup(Path.Combine(juncDataRoot, "reports"), TimeSpan.FromMinutes(1), now, logs2.Add);
                Assert.Equal(0, deleted2);
                Assert.Contains(logs2, l => l.Contains("reparse"));
                Assert.True(File.Exists(extOldJson));
                Assert.True(File.Exists(extPlan));
            }
            finally
            {
                if (Directory.Exists(juncDataRoot)) Directory.Delete(juncDataRoot, recursive: false);
            }
        }

        // P2-03: ShouldRunThrottledCleanup enforces minimum interval and advances timestamp atomically.
        [Fact]
        public void P2_03_ShouldRunThrottledCleanup_enforces_throttle_interval()
        {
            long lastRunTicks = 0;
            var t0 = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            var interval = TimeSpan.FromMinutes(5);

            Assert.True(ReportRetention.ShouldRunThrottledCleanup(ref lastRunTicks, t0, interval));
            Assert.Equal(t0.Ticks, lastRunTicks);

            Assert.False(ReportRetention.ShouldRunThrottledCleanup(ref lastRunTicks, t0.AddMinutes(4).AddSeconds(59), interval));
            Assert.Equal(t0.Ticks, lastRunTicks);

            var t5 = t0.AddMinutes(5);
            Assert.True(ReportRetention.ShouldRunThrottledCleanup(ref lastRunTicks, t5, interval));
            Assert.Equal(t5.Ticks, lastRunTicks);

            Assert.False(ReportRetention.ShouldRunThrottledCleanup(ref lastRunTicks, t5.AddSeconds(30), interval));
        }

        private string WriteLocalJson(string reportId, DateTime writeUtc)
        {
            var path = Path.Combine(dir, writeUtc.ToString("yyyyMMdd'T'HHmmssfff'Z'") + "-" + reportId + ".json");
            File.WriteAllText(path, ReportJson.Serialize(new AgentReport { ReportId = reportId, TaskId = "t-" + reportId.Substring(0, 6), Summary = "s" }));
            File.SetLastWriteTimeUtc(path, writeUtc);
            return path;
        }

        private static string CreateDirWithFile(string directory, string fileName, int size, DateTime writeUtc)
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, fileName);
            File.WriteAllBytes(path, new byte[size]);
            File.SetLastWriteTimeUtc(path, writeUtc);
            Directory.SetLastWriteTimeUtc(directory, writeUtc);
            return path;
        }
    }
}
