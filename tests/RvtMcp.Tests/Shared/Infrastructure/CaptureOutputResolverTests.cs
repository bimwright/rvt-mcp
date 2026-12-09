using System;
using System.IO;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class CaptureOutputResolverTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "rvtmcp-capture-test-" + Guid.NewGuid().ToString("N"));

        public CaptureOutputResolverTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }

        private string Old(string name)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllText(path, "old");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
            return path;
        }

        [Fact]
        public void FindActualOutput_picks_the_revit_suffixed_file_written_by_this_export()
        {
            var requested = Path.Combine(_dir, "demo.png");
            Old("demo - Sheet - A - Old.png");
            var before = CaptureOutputResolver.Snapshot(requested, "png");
            var written = Path.Combine(_dir, "demo - Sheet - P000 - COVER SHEET.png");
            File.WriteAllText(written, "new");

            Assert.Equal(written, CaptureOutputResolver.FindActualOutput(requested, "png", before));
        }

        [Fact]
        public void FindActualOutput_returns_nothing_when_the_export_wrote_nothing()
        {
            var requested = Path.Combine(_dir, "demo.png");
            Old("demo.png");
            Old("demo - Floor Plan - Level 1.png");
            var before = CaptureOutputResolver.Snapshot(requested, "png");

            Assert.Null(CaptureOutputResolver.FindActualOutput(requested, "png", before));
        }

        [Fact]
        public void FindActualOutput_prefers_the_written_file_over_an_older_exact_name()
        {
            var requested = Path.Combine(_dir, "demo.png");
            Old("demo.png");
            var before = CaptureOutputResolver.Snapshot(requested, "png");
            var written = Path.Combine(_dir, "demo - Floor Plan - Level 1.png");
            File.WriteAllText(written, "new");

            Assert.Equal(written, CaptureOutputResolver.FindActualOutput(requested, "png", before));
        }

        [Fact]
        public void FindActualOutput_accepts_a_file_this_export_rewrote()
        {
            var requested = Path.Combine(_dir, "demo.jpg");
            var rewritten = Old("demo - Floor Plan - Level 1.jpg");
            var before = CaptureOutputResolver.Snapshot(requested, "jpeg");
            File.WriteAllText(rewritten, "new");

            Assert.Equal(rewritten, CaptureOutputResolver.FindActualOutput(requested, "jpeg", before));
        }

        [Fact]
        public void IsRevitExportMatch_rejects_ztest_when_base_is_z()
        {
            Assert.True(CaptureOutputResolver.IsRevitExportMatch("z - Sheet - A.png", "z", "png"));
            Assert.False(CaptureOutputResolver.IsRevitExportMatch("ztest - Sheet - A.png", "z", "png"));
        }
    }
}
