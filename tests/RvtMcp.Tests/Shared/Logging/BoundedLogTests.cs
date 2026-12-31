using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using RvtMcp.Plugin;
using RvtMcp.Server.Memory;
using Xunit;

namespace RvtMcp.Tests;

[Collection("ServerStateConfig")]
public sealed class BoundedLogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rvtmcp-bounded-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Utf8_append_enforces_both_file_and_group_budgets_and_keeps_unknown_files()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "usage.jsonl");
        var unknown = Path.Combine(_root, "usage-owner-notes.jsonl");
        File.WriteAllText(unknown, "owner data");
        for (int i = 0; i < 25; i++) BoundedLogFile.Append(path, new string('界', 50), fileBytes: 256, groupBytes: 1024);
        var generated = BoundedLogFile.Files(_root, "usage");
        Assert.All(generated, file => Assert.InRange(new FileInfo(file).Length, 1, 256));
        Assert.True(generated.Sum(file => new FileInfo(file).Length) <= 1024);
        Assert.Equal("owner data", File.ReadAllText(unknown));
    }

    [Fact]
    public void Daily_rotation_happens_once_per_day_not_on_every_append()
    {
        // Windows file-name tunneling gives a file re-created right after its rename the old
        // creation time, so a creation-time check rotated on every append and left one
        // one-line archive per call (tens of thousands of files that each append re-scanned).
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "usage.jsonl");
        File.WriteAllText(path, "yesterday\n");
        var yesterday = DateTime.UtcNow.AddDays(-1);
        File.SetCreationTimeUtc(path, yesterday);
        File.SetLastWriteTimeUtc(path, yesterday);

        for (var i = 0; i < 3; i++) BoundedLogFile.Append(path, "today " + i);

        var archives = BoundedLogFile.Files(_root, "usage").Where(file => file != path).ToArray();
        Assert.Single(archives);
        Assert.Equal(new[] { "yesterday" }, File.ReadAllLines(archives[0]));
        Assert.Equal(new[] { "today 0", "today 1", "today 2" }, File.ReadAllLines(path));
    }

    [Fact]
    public void Retention_prunes_old_generated_archives()
    {
        Directory.CreateDirectory(_root);
        var old = Path.Combine(_root, "usage-20200101-000000.jsonl");
        File.WriteAllText(old, "old");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-31));
        BoundedLogFile.Append(Path.Combine(_root, "usage.jsonl"), "new");
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void A_locked_active_file_never_falls_back_to_a_second_or_unbounded_file()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "usage.jsonl");
        File.WriteAllText(path, "old\n");
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => BoundedLogFile.Append(path, "new"));
        Assert.Equal("old\n", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void Diagnostics_collapse_interleaved_repeats_and_include_date_pid_and_year()
    {
        var previous = DiagnosticLog.LocalAppDataOverride;
        try
        {
            DiagnosticLog.LocalAppDataOverride = _root;
            for (var i = 0; i < 40; i++)
            {
                DiagnosticLog.Write("Pipe", "busy", "2027");
                DiagnosticLog.Write("Pipe", "disconnected", "2027");
            }
            Assert.True(DiagnosticLog.Flush(5000));
            var path = Path.Combine(_root, "Bimwright", "rvt-mcp", "rvt-mcp.log");
            var lines = File.ReadAllLines(path);
            Assert.Equal(4, lines.Length);
            Assert.All(lines, line => { Assert.Contains("pid=", line); Assert.Contains("revit=2027", line); Assert.Contains(DateTime.UtcNow.ToString("yyyy-MM-dd"), line); });
            Assert.Equal(2, lines.Count(line => line.Contains("repeated=39")));
        }
        finally { DiagnosticLog.LocalAppDataOverride = previous; }
    }

    [Fact]
    public void Diagnostics_file_lock_does_not_block_the_caller_or_grow_a_fallback_log()
    {
        var previous = DiagnosticLog.LocalAppDataOverride;
        try
        {
            DiagnosticLog.LocalAppDataOverride = _root;
            var dir = Path.Combine(_root, "Bimwright", "rvt-mcp");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "rvt-mcp.log");
            File.WriteAllText(path, "held");
            var before = DiagnosticLog.Dropped;
            using (var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var sw = Stopwatch.StartNew();
                DiagnosticLog.Write("Pipe", "locked", "2022");
                Assert.True(sw.ElapsedMilliseconds < 100);
                Assert.True(DiagnosticLog.Flush(5000));
            }
            Assert.True(DiagnosticLog.Dropped > before);
            Assert.Equal("held", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { DiagnosticLog.LocalAppDataOverride = previous; }
    }

    [Fact]
    public void Legacy_cleanup_retains_a_bounded_tail_and_preserves_configuration()
    {
        var previous = DiagnosticLog.LocalAppDataOverride;
        try
        {
            DiagnosticLog.LocalAppDataOverride = _root;
            var legacy = Path.Combine(_root, "RvtMcp");
            Directory.CreateDirectory(legacy);
            var old = Path.Combine(legacy, "revit-mcp.log");
            File.WriteAllText(old, string.Concat(Enumerable.Repeat("old noise\n", 20000)) + "last useful message\n");
            var config = Path.Combine(legacy, "rvtmcp.config.json");
            File.WriteAllText(config, "{\"owner\":true}");
            DiagnosticLog.MaintainLegacyLogs();
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.True(new FileInfo(old).Length <= 64 * 1024);
            Assert.Contains("last useful message", File.ReadAllText(old));
            Assert.Equal("{\"owner\":true}", File.ReadAllText(config));
        }
        finally { DiagnosticLog.LocalAppDataOverride = previous; }
    }

    [Fact]
    public void Legacy_cleanup_retries_a_locked_file_after_release_and_reports_completion()
    {
        using var clock = new CleanupClock(_root);
        var legacy = Path.Combine(_root, "RvtMcp");
        Directory.CreateDirectory(legacy);
        var path = Path.Combine(legacy, "revit-mcp.log");
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("old noise\n", 20000)) + "last useful message sk-private-test-token-123456789\n");
        using (var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var timer = Stopwatch.StartNew();
            DiagnosticLog.MaintainLegacyLogs();
            Assert.True(timer.ElapsedMilliseconds < 100);
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.Contains("item=RvtMcp/revit-mcp.log status=pending attempt=1/3 reason=io_busy_or_unavailable", File.ReadAllText(clock.LogPath));
        }
        clock.Advance(5);
        Assert.InRange(new FileInfo(path).Length, 1, 64 * 1024);
        Assert.Contains("last useful message", File.ReadAllText(path));
        var diagnostics = File.ReadAllText(clock.LogPath);
        Assert.Contains("Legacy cleanup status=complete attempt=2/3", diagnostics);
        Assert.Contains("[REDACTED]", diagnostics);
        Assert.DoesNotContain("sk-private-test-token-123456789", diagnostics);
        Assert.Equal(2, File.ReadAllLines(clock.LogPath).Count(line => line.Contains("Legacy cleanup status=")));
    }

    [Fact]
    public void Legacy_cleanup_exhausts_three_attempts_and_deduplicates_repeated_startup_calls()
    {
        using var clock = new CleanupClock(_root);
        var legacy = Path.Combine(_root, "RvtMcp");
        Directory.CreateDirectory(legacy);
        var path = Path.Combine(legacy, "debug.log");
        var contents = string.Concat(Enumerable.Repeat("locked legacy noise\n", 10000));
        File.WriteAllText(path, contents);
        using (var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            for (var i = 0; i < 100; i++) DiagnosticLog.MaintainLegacyLogs();
            Assert.True(DiagnosticLog.Flush(5000));
            clock.Advance(4);
            Assert.Single(File.ReadAllLines(clock.LogPath).Where(line => line.Contains("Legacy cleanup status=")));
            clock.Advance(1);
            clock.Advance(29);
            Assert.Equal(2, File.ReadAllLines(clock.LogPath).Count(line => line.Contains("Legacy cleanup status=")));
            clock.Advance(1);
            for (var i = 0; i < 100; i++) DiagnosticLog.MaintainLegacyLogs();
            clock.Advance(3600);
        }
        var diagnostics = File.ReadAllText(clock.LogPath);
        Assert.Contains("item=RvtMcp/debug.log status=exhausted attempt=3/3 reason=io_busy_or_unavailable", diagnostics);
        Assert.Contains("Legacy cleanup status=exhausted attempt=3/3", diagnostics);
        Assert.Equal(3, File.ReadAllLines(clock.LogPath).Count(line => line.Contains("Legacy cleanup status=")));
        Assert.Equal(contents, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(legacy, "*.compact-*"));
    }

    [Fact]
    public void Legacy_cleanup_refuses_linked_paths_without_retrying_or_touching_the_target()
    {
        using var clock = new CleanupClock(_root);
        var owner = Path.Combine(_root, "owner");
        Directory.CreateDirectory(owner);
        var path = Path.Combine(owner, "revit-mcp.log");
        var contents = string.Concat(Enumerable.Repeat("owner data\n", 10000));
        File.WriteAllText(path, contents);
        var link = Path.Combine(_root, "RvtMcp");
        Directory.CreateSymbolicLink(link, owner);
        try
        {
            DiagnosticLog.MaintainLegacyLogs();
            Assert.True(DiagnosticLog.Flush(5000));
            clock.Advance(3600);
            Assert.Equal(contents, File.ReadAllText(path));
            var diagnostics = File.ReadAllText(clock.LogPath);
            Assert.Contains("item=RvtMcp/revit-mcp.log status=skipped attempt=1/3 reason=unsafe_link", diagnostics);
            Assert.Contains("Legacy cleanup status=completed_with_skips attempt=1/3", diagnostics);
            Assert.DoesNotContain("status=pending", diagnostics);
            Assert.Single(File.ReadAllLines(clock.LogPath).Where(line => line.Contains("Legacy cleanup status=")));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Startup_retention_retries_a_locked_archive_and_preserves_unknown_files()
    {
        using var clock = new CleanupClock(_root);
        var current = Path.GetDirectoryName(clock.LogPath)!;
        Directory.CreateDirectory(current);
        var old = Path.Combine(current, "usage-20200101-000000.jsonl");
        File.WriteAllText(old, "old generated record\n");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-31));
        var owner = Path.Combine(current, "usage-owner-notes.jsonl");
        File.WriteAllText(owner, "owner data");
        using (var held = new FileStream(old, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            DiagnosticLog.MaintainLegacyLogs();
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.Contains("item=current/usage status=pending attempt=1/3", File.ReadAllText(clock.LogPath));
        }
        clock.Advance(5);
        Assert.False(File.Exists(old));
        Assert.Equal("owner data", File.ReadAllText(owner));
        Assert.Contains("Legacy cleanup status=complete attempt=2/3", File.ReadAllText(clock.LogPath));
    }

    [Fact]
    public void A_daily_journal_reader_includes_rotated_segments_without_allocating_all_lines()
    {
        Directory.CreateDirectory(_root);
        var day = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var path = Path.Combine(_root, day + ".jsonl");
        BoundedLogFile.Append(path, "{\"Tool\":\"first\"}", "journal", fileBytes: 40);
        BoundedLogFile.Append(path, "{\"Tool\":\"second\"}", "journal", fileBytes: 40);
        var logger = new JournalLogger(true, _root);
        Assert.Equal(new[] { "first", "second" }, logger.ReadDayEntries(day).Select(entry => entry.Tool));
        Assert.Equal(new[] { day }, logger.ListDates());
    }

    [Fact]
    public void Startup_retention_also_cleans_an_inactive_log_group()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "usage.jsonl");
        File.WriteAllText(path, "old\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-31));
        BoundedLogFile.MaintainGroup(_root, "usage");
        Assert.Empty(BoundedLogFile.Files(_root, "usage"));
    }

    [Fact]
    public void Maintenance_refuses_a_linked_directory_and_preserves_its_target()
    {
        Directory.CreateDirectory(_root);
        var target = Path.Combine(_root, "owner");
        Directory.CreateDirectory(target);
        var path = Path.Combine(target, "usage.jsonl");
        File.WriteAllText(path, "owner data");
        var link = Path.Combine(_root, "linked");
        Directory.CreateSymbolicLink(link, target);
        try
        {
            Assert.ThrowsAny<IOException>(() => BoundedLogFile.MaintainGroup(link, "usage"));
            Assert.ThrowsAny<IOException>(() => BoundedLogFile.Append(Path.Combine(link, "usage.jsonl"), "new"));
            Assert.Equal("owner data", File.ReadAllText(path));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Diagnostics_compact_oversized_existing_files_and_keep_only_one_backup()
    {
        var previous = DiagnosticLog.LocalAppDataOverride;
        try
        {
            DiagnosticLog.LocalAppDataOverride = _root;
            var dir = Path.Combine(_root, "Bimwright", "rvt-mcp");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "rvt-mcp.log");
            var old = string.Concat(Enumerable.Repeat(new string('x', 1023) + "\n", 11000));
            File.WriteAllText(path, old);
            File.WriteAllText(path + ".1", old);
            DiagnosticLog.Write("Pipe", "rotation check", "2024");
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.All(Directory.GetFiles(dir), file => Assert.InRange(new FileInfo(file).Length, 1, DiagnosticLog.FileBytes));
            Assert.Equal(2, Directory.GetFiles(dir).Length);
            Assert.Contains("rotation check", File.ReadAllText(path));
        }
        finally { DiagnosticLog.LocalAppDataOverride = previous; }
    }

    [Fact]
    public void Diagnostics_masks_discovery_descriptor_auth_token()
    {
        var previous = DiagnosticLog.LocalAppDataOverride;
        try
        {
            DiagnosticLog.LocalAppDataOverride = _root;
            var descriptor = "{\"schema_version\":3,\"host_app\":\"revit\",\"host_year\":2026,\"target_id\":\"revit-2026-12345\",\"auth_token\":\"abc123def456\"}";
            DiagnosticLog.Write("Discovery", "Read descriptor: " + descriptor, "2026");
            Assert.True(DiagnosticLog.Flush(5000));
            var path = Path.Combine(_root, "Bimwright", "rvt-mcp", "rvt-mcp.log");
            var log = File.ReadAllText(path);
            Assert.DoesNotContain("abc123def456", log);
            Assert.Contains("\"auth_token\":\"[REDACTED]\"", log);
            Assert.Contains("\"target_id\":\"revit-2026-12345\"", log);
        }
        finally { DiagnosticLog.LocalAppDataOverride = previous; }
    }

    [Fact]
    public void Diagnostics_sanitizes_absolute_paths_and_masks_pem_and_password_secrets()
    {
        var previous = DiagnosticLog.LocalAppDataOverride;
        try
        {
            DiagnosticLog.LocalAppDataOverride = _root;
            DiagnosticLog.Write(
                "Host",
                @"Failed opening C:\Users\alice\Documents\Tower East.rvt and \\fileserver\Client\secret.rvt with password=topsecret and /Users/alice/id_rsa:" +
                "\n-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFsynthetic\n-----END PRIVATE KEY-----",
                "2026");
            Assert.True(DiagnosticLog.Flush(5000));
            var path = Path.Combine(_root, "Bimwright", "rvt-mcp", "rvt-mcp.log");
            var log = File.ReadAllText(path);
            Assert.DoesNotContain(@"C:\Users\alice", log);
            Assert.DoesNotContain(@"\\fileserver\Client", log);
            Assert.DoesNotContain("/Users/alice", log);
            Assert.DoesNotContain("topsecret", log);
            Assert.DoesNotContain("MIIEvQIBADANBgkqhkiG9w0BAQEFsynthetic", log);
            Assert.Contains("Tower East.rvt", log);
            Assert.Contains("secret.rvt", log);
            Assert.Contains("password=[REDACTED]", log);
            Assert.Contains("[REDACTED]", log);
        }
        finally { DiagnosticLog.LocalAppDataOverride = previous; }
    }

    [Fact]
    public void CompactDiagnostics_retries_when_log_is_briefly_held_open()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "rvt-mcp.log");
        const long budget = 64 * 1024;
        var original = BuildOversizedLogBytes(out var lastLine);
        File.WriteAllBytes(path, original);
        Assert.True(original.Length > budget);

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
                BoundedLogFile.CompactDiagnostics(path, budget);
            }
            finally { holder.Join(TimeSpan.FromSeconds(5)); }
        }

        Assert.InRange(new FileInfo(path).Length, 1, budget);
        Assert.EndsWith(lastLine + "\n", File.ReadAllText(path, new UTF8Encoding(false)));
        Assert.Empty(Directory.GetFiles(_root, "*.compact-*"));
    }

    [Fact]
    public void CompactDiagnostics_moves_tail_into_place_when_log_vanishes_during_retry()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "rvt-mcp.log");
        const long budget = 64 * 1024;
        var original = BuildOversizedLogBytes(out var lastLine);
        File.WriteAllBytes(path, original);
        Assert.True(original.Length > budget);

        using var held = new ManualResetEventSlim(false);
        using var compactionFinished = new ManualResetEventSlim(false);
        Exception holderError = null;
        var holder = new Thread(() =>
        {
            FileStream logHold = null;
            FileStream tempHold = null;
            try
            {
                // Hold the log with FileShare.Read so CompactDiagnostics can read it and write
                // its .compact-* tail, while File.Replace fails on attempt 1.
                logHold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                held.Set();

                // Once CompactDiagnostics finishes writing and closes its .compact-* file, hold
                // that temp file too so neither File.Replace nor File.Move can succeed while we
                // remove the log: there is no window where the log exists unlocked.
                var deadline = Stopwatch.StartNew();
                var spin = new SpinWait();
                while (tempHold == null && !compactionFinished.IsSet && deadline.Elapsed < TimeSpan.FromSeconds(5))
                {
                    foreach (var candidate in Directory.GetFiles(_root, "*.compact-*"))
                    {
                        try
                        {
                            tempHold = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
                            break;
                        }
                        catch (IOException) { }
                    }
                    if (tempHold == null) spin.SpinOnce();
                }

                if (tempHold == null)
                    throw new TimeoutException("Timed out waiting to hold the .compact-* temp file.");

                // Hold briefly so attempt 1 fails against the open handles, then delete the log
                // before releasing tempHold.
                Thread.Sleep(20);

                logHold.Dispose();
                logHold = null;

                var deleteDeadline = Stopwatch.StartNew();
                while (File.Exists(path) && deleteDeadline.Elapsed < TimeSpan.FromSeconds(2))
                {
                    try { File.Delete(path); }
                    catch (IOException) { spin.SpinOnce(); }
                }
                if (File.Exists(path))
                    throw new IOException("Expected log file to be deleted before releasing the temp file.");
            }
            catch (Exception ex)
            {
                holderError = ex;
                held.Set();
            }
            finally
            {
                logHold?.Dispose();
                tempHold?.Dispose();
            }
        }) { IsBackground = true };

        holder.Start();
        try
        {
            Assert.True(held.Wait(TimeSpan.FromSeconds(5)));
            Assert.Null(holderError);
            BoundedLogFile.CompactDiagnostics(path, budget);
        }
        finally
        {
            compactionFinished.Set();
            Assert.True(holder.Join(TimeSpan.FromSeconds(5)));
        }

        Assert.Null(holderError);
        Assert.True(File.Exists(path));
        Assert.InRange(new FileInfo(path).Length, 1, budget);
        Assert.EndsWith(lastLine + "\n", File.ReadAllText(path, new UTF8Encoding(false)));
        Assert.Empty(Directory.GetFiles(_root, "*.compact-*"));
    }

    [Fact]
    public void CompactDiagnostics_throws_and_keeps_log_when_log_stays_held_open()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "rvt-mcp.log");
        const long budget = 64 * 1024;
        var original = BuildOversizedLogBytes(out _);
        File.WriteAllBytes(path, original);
        Assert.True(original.Length > budget);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => BoundedLogFile.CompactDiagnostics(path, budget));

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_root, "*.compact-*"));
    }

    [Fact]
    public void Legacy_cleanup_is_quiet_on_noop_and_never_repeats_retained_tail_for_already_bounded_file()
    {
        var previousRoot = DiagnosticLog.LocalAppDataOverride;
        var previousNow = DiagnosticLog.MaintenanceUtcNow;
        var previousCooldown = DiagnosticLog.MaintenanceCooldown;
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            Assert.True(DiagnosticLog.Flush(5000));
            DiagnosticLog.LocalAppDataOverride = _root;
            DiagnosticLog.MaintenanceUtcNow = () => now;
            DiagnosticLog.MaintenanceCooldown = TimeSpan.FromHours(6);

            var current = Path.Combine(_root, "Bimwright", "rvt-mcp");
            var logPath = Path.Combine(current, "rvt-mcp.log");
            var legacyDir = Path.Combine(_root, "RvtMcp");
            Directory.CreateDirectory(legacyDir);
            var boundedLegacy = Path.Combine(legacyDir, "revit-mcp.log");
            File.WriteAllText(boundedLegacy, "already small line\n");

            // 1. Clean no-op startup with already-bounded legacy file stays completely silent and writes stamp.
            DiagnosticLog.MaintainLegacyLogs("server");
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.False(File.Exists(logPath));
            Assert.True(File.Exists(Path.Combine(current, ".log-maintenance.stamp")));

            // 2. Oversized legacy file after cooldown expires compacts ONCE and emits Retained tail ONCE.
            now = now.AddHours(7);
            File.WriteAllText(boundedLegacy, string.Concat(Enumerable.Repeat("oversized legacy line\n", 5000)) + "final marker\n");
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            DiagnosticLog.MaintainLegacyLogs("server");
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.True(new FileInfo(boundedLegacy).Length <= 64 * 1024);
            var firstLines = File.ReadAllLines(logPath);
            Assert.Equal(1, firstLines.Count(l => l.Contains("Retained tail from RvtMcp/revit-mcp.log")));
            Assert.Equal(1, firstLines.Count(l => l.Contains("Legacy cleanup status=complete")));

            // 3. Another startup after another 7 hours sees the already-compacted <=64 KiB file -> ZERO new Retained tail or status lines.
            now = now.AddHours(7);
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            DiagnosticLog.MaintainLegacyLogs("server");
            Assert.True(DiagnosticLog.Flush(5000));
            var afterLines = File.ReadAllLines(logPath);
            Assert.Equal(firstLines.Length, afterLines.Length);
        }
        finally
        {
            DiagnosticLog.Flush(5000);
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            DiagnosticLog.MaintenanceCooldown = previousCooldown;
            DiagnosticLog.MaintenanceUtcNow = previousNow;
            DiagnosticLog.LocalAppDataOverride = previousRoot;
        }
    }

    [Fact]
    public void Legacy_cleanup_enforces_cooldown_per_role_keep_all_notice_single_flight_and_invalidation()
    {
        var previousRoot = DiagnosticLog.LocalAppDataOverride;
        var previousNow = DiagnosticLog.MaintenanceUtcNow;
        var previousCooldown = DiagnosticLog.MaintenanceCooldown;
        var previousKeepAll = LogRetentionPolicy.KeepAllOverride;
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            Assert.True(DiagnosticLog.Flush(5000));
            DiagnosticLog.LocalAppDataOverride = _root;
            DiagnosticLog.MaintenanceUtcNow = () => now;
            DiagnosticLog.MaintenanceCooldown = TimeSpan.FromHours(6);
            LogRetentionPolicy.KeepAllOverride = true;

            var current = Path.Combine(_root, "Bimwright", "rvt-mcp");
            var logPath = Path.Combine(current, "rvt-mcp.log");
            Directory.CreateDirectory(current);

            // 1. First server startup logs [LogRetention] once (revit=server) and stays silent on no-op cleanup.
            DiagnosticLog.MaintainLegacyLogs("server");
            Assert.True(DiagnosticLog.Flush(5000));
            var lines1 = File.ReadAllLines(logPath);
            Assert.Single(lines1);
            Assert.Contains("revit=server [LogRetention]", lines1[0]);

            // 2. Repeated server spawns within 6h cooldown emit ZERO lines.
            now = now.AddMinutes(10);
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            DiagnosticLog.MaintainLegacyLogs("server");
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.Single(File.ReadAllLines(logPath));

            // 3. A different role (Revit 2027 add-in) within cooldown gets its own single [LogRetention] notice.
            now = now.AddMinutes(5);
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            DiagnosticLog.MaintainLegacyLogs("2027");
            Assert.True(DiagnosticLog.Flush(5000));
            var lines3 = File.ReadAllLines(logPath);
            Assert.Equal(2, lines3.Length);
            Assert.Contains("revit=2027 [LogRetention]", lines3[1]);

            // 4. Turning KeepAll OFF invalidates cooldown immediately and prunes old archives without waiting 6h.
            var oldArchive = Path.Combine(current, "usage-20200101-000000.jsonl");
            File.WriteAllText(oldArchive, "expired archive\n");
            File.SetLastWriteTimeUtc(oldArchive, DateTime.UtcNow.AddDays(-31));
            LogRetentionPolicy.KeepAllOverride = false;
            now = now.AddMinutes(5);
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            DiagnosticLog.MaintainLegacyLogs("server");
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.False(File.Exists(oldArchive));
            Assert.Contains(File.ReadAllLines(logPath), l => l.Contains("Legacy cleanup status=complete"));

            // 5. Single-flight mutex held by another process causes non-blocking skip with zero log spam.
            now = now.AddHours(7);
            LogRetentionPolicy.KeepAllOverride = true;
            var linesBeforeHold = File.ReadAllLines(logPath).Length;
            var lockPath = Path.Combine(current, ".log-maintenance.lock");
            using (var held = new Mutex(false, BoundedLogFile.MutexName(lockPath)))
            {
                Assert.True(held.WaitOne(TimeSpan.FromSeconds(2)));
                try
                {
                    DiagnosticLog.ResetMaintenanceDeduplicationForTests();
                    var sw = Stopwatch.StartNew();
                    DiagnosticLog.MaintainLegacyLogs("server");
                    Assert.True(DiagnosticLog.Flush(5000));
                    Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
                    Assert.Equal(linesBeforeHold, File.ReadAllLines(logPath).Length);
                }
                finally { held.ReleaseMutex(); }
            }

            // 6. After release and past cooldown, [LogRetention] notice is logged again.
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            DiagnosticLog.MaintainLegacyLogs("server");
            Assert.True(DiagnosticLog.Flush(5000));
            Assert.Equal(linesBeforeHold + 1, File.ReadAllLines(logPath).Length);
        }
        finally
        {
            DiagnosticLog.Flush(5000);
            DiagnosticLog.ResetMaintenanceDeduplicationForTests();
            LogRetentionPolicy.KeepAllOverride = previousKeepAll;
            DiagnosticLog.MaintenanceCooldown = previousCooldown;
            DiagnosticLog.MaintenanceUtcNow = previousNow;
            DiagnosticLog.LocalAppDataOverride = previousRoot;
        }
    }

    private static byte[] BuildOversizedLogBytes(out string lastLine)
    {
        var pad = new string('x', 40);
        var sb = new StringBuilder(110 * 1024);
        lastLine = string.Empty;
        for (var i = 1; i <= 2000; i++)
        {
            lastLine = $"line-{i:D5} {pad}";
            sb.Append(lastLine).Append('\n');
        }
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }

    private sealed class CleanupClock : IDisposable
    {
        private readonly string _previousRoot = DiagnosticLog.LocalAppDataOverride;
        private readonly Func<long> _previousTimestamp = DiagnosticLog.LegacyCleanupTimestamp;
        private long _timestamp;
        public string LogPath { get; }

        public CleanupClock(string root)
        {
            Assert.True(DiagnosticLog.Flush(5000));
            LogPath = Path.Combine(root, "Bimwright", "rvt-mcp", "rvt-mcp.log");
            DiagnosticLog.LocalAppDataOverride = root;
            DiagnosticLog.LegacyCleanupTimestamp = () => Interlocked.Read(ref _timestamp);
        }

        public void Advance(int seconds)
        {
            Interlocked.Add(ref _timestamp, seconds * Stopwatch.Frequency);
            Assert.True(DiagnosticLog.Flush(5000));
        }

        public void Dispose()
        {
            try { Advance(60); Advance(60); }
            finally
            {
                DiagnosticLog.LegacyCleanupTimestamp = _previousTimestamp;
                DiagnosticLog.LocalAppDataOverride = _previousRoot;
            }
        }
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
