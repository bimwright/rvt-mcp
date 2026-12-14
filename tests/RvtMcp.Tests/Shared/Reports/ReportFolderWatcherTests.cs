using System;
using System.Collections.Generic;
using System.IO;
using RvtMcp.Plugin.Reports.Storage;
using Xunit;

namespace RvtMcp.Tests.Shared.Reports
{
    public class ReportFolderWatcherTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "report-watcher-tests-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        [Fact]
        public void Creates_missing_directory_and_can_dispose()
        {
            using (var watcher = new ReportFolderWatcher(dir))
            {
                Assert.True(Directory.Exists(dir));
            }
        }

        [Fact]
        public void Existing_directory_can_be_watched_and_disposed_twice()
        {
            Directory.CreateDirectory(dir);

            var watcher = new ReportFolderWatcher(dir);
            watcher.Dispose();
            watcher.Dispose();
        }

        // BW-REPORT-001 RC-SHR-04: a report saved in reports\imported refreshes the window too.
        [Fact]
        public void A_report_written_to_the_imported_folder_raises_changed()
        {
            var imported = Path.Combine(dir, "imported");
            Directory.CreateDirectory(imported);
            using (var changed = new System.Threading.ManualResetEventSlim())
            using (var watcher = new ReportFolderWatcher(dir))
            {
                watcher.Changed += (s, e) => changed.Set();
                File.WriteAllText(Path.Combine(imported, "20261215T000000000Z-" + Guid.NewGuid().ToString("N") + ".json"), "{}");
                Assert.True(changed.Wait(TimeSpan.FromSeconds(10)));
            }
        }

        [Fact]
        public void Startup_failure_is_logged_without_throwing()
        {
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "file");
            File.WriteAllText(file, "x");
            var logs = new List<string>();

            using (new ReportFolderWatcher(file, logs.Add)) { }

            Assert.NotEmpty(logs);
        }
    }
}
