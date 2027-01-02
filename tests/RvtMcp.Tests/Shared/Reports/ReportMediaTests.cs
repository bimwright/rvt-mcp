using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Reports.Binding;
using RvtMcp.Plugin.Reports.Changes;
using RvtMcp.Plugin.Reports.History;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;
using Xunit;

namespace RvtMcp.Tests.Shared.Reports
{
    /// <summary>
    /// Host-free coverage for BW-REPORT-002 v1.1 PR 1 (RV-SEC-01..04, RV-STO-01..02, RV-PRF-03).
    /// </summary>
    public sealed class ReportMediaTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-report-media-tests-" + Guid.NewGuid().ToString("N"));
        private string ReportsDir => Path.Combine(_root, "reports");
        private string CapturesDir => Path.Combine(_root, "captures");

        public ReportMediaTests()
        {
            Directory.CreateDirectory(ReportsDir);
            Directory.CreateDirectory(CapturesDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        // ---------------------------------------------------------------------
        // Helpers: deterministic synthetic PNG / JPEG byte generators
        // ---------------------------------------------------------------------

        internal static byte[] CreateSyntheticPng(int width, int height, int extraTrailingBytes = 0, byte salt = 0x11)
        {
            var payload = new byte[33 + extraTrailingBytes];
            // 8-byte PNG signature
            byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            Buffer.BlockCopy(sig, 0, payload, 0, 8);
            // IHDR length = 13
            payload[11] = 13;
            // "IHDR"
            payload[12] = (byte)'I';
            payload[13] = (byte)'H';
            payload[14] = (byte)'D';
            payload[15] = (byte)'R';
            // Big-endian width & height
            payload[16] = (byte)((width >> 24) & 0xFF);
            payload[17] = (byte)((width >> 16) & 0xFF);
            payload[18] = (byte)((width >> 8) & 0xFF);
            payload[19] = (byte)(width & 0xFF);
            payload[20] = (byte)((height >> 24) & 0xFF);
            payload[21] = (byte)((height >> 16) & 0xFF);
            payload[22] = (byte)((height >> 8) & 0xFF);
            payload[23] = (byte)(height & 0xFF);
            // Bit depth 8, color type 2 (RGB), compression/filter/interlace 0
            payload[24] = 8;
            payload[25] = 2;
            payload[29] = salt;
            for (var i = 33; i < payload.Length; i++)
                payload[i] = salt;
            return payload;
        }

        internal static byte[] CreateSyntheticJpeg(int width, int height, int extraAppBytes = 0, byte salt = 0x22)
        {
            using var ms = new MemoryStream();
            // SOI
            ms.WriteByte(0xFF); ms.WriteByte(0xD8);
            // Optional APP1 filler segment (for exact byte-size tests)
            var remaining = extraAppBytes;
            while (remaining > 0)
            {
                var chunk = Math.Min(remaining, 60000);
                var segLen = chunk + 2;
                ms.WriteByte(0xFF); ms.WriteByte(0xE1);
                ms.WriteByte((byte)((segLen >> 8) & 0xFF));
                ms.WriteByte((byte)(segLen & 0xFF));
                var filler = new byte[chunk];
                Array.Fill(filler, salt);
                ms.Write(filler, 0, filler.Length);
                remaining -= chunk;
            }
            // SOF0 (length 11: 2 len + 1 precision + 2 height + 2 width + 1 components + 3 comp info)
            ms.WriteByte(0xFF); ms.WriteByte(0xC0);
            ms.WriteByte(0x00); ms.WriteByte(0x0B);
            ms.WriteByte(0x08);
            ms.WriteByte((byte)((height >> 8) & 0xFF));
            ms.WriteByte((byte)(height & 0xFF));
            ms.WriteByte((byte)((width >> 8) & 0xFF));
            ms.WriteByte((byte)(width & 0xFF));
            ms.WriteByte(0x01);
            ms.WriteByte(0x01); ms.WriteByte(0x11); ms.WriteByte(salt);
            // EOI
            ms.WriteByte(0xFF); ms.WriteByte(0xD9);
            return ms.ToArray();
        }

        internal static ThumbnailEncoded FakeThumbEncoder(byte[] sourceBytes)
        {
            var salt = sourceBytes != null && sourceBytes.Length > 29 ? sourceBytes[29] : (byte)0x33;
            var thumbBytes = CreateSyntheticJpeg(160, 120, extraAppBytes: 32, salt: salt);
            return new ThumbnailEncoded
            {
                Bytes = thumbBytes,
                Sha256 = ReportMediaStore.ComputeSha256Hex(thumbBytes),
                Width = 160,
                Height = 120
            };
        }

        // ---------------------------------------------------------------------
        // RV-SEC-01: ExportPathPolicy.TryGetFinalPathName(SafeFileHandle)
        // ---------------------------------------------------------------------

        [Fact]
        public void TryGetFinalPathName_SafeFileHandle_returns_real_path_and_handles_null_or_closed()
        {
            Assert.Null(ExportPathPolicy.TryGetFinalPathName((SafeFileHandle)null));

            var realFile = Path.Combine(CapturesDir, "real.png");
            File.WriteAllBytes(realFile, CreateSyntheticPng(64, 64));

            SafeFileHandle closedHandle;
            using (var stream = new FileStream(realFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                closedHandle = stream.SafeFileHandle;
                if (OperatingSystem.IsWindows())
                {
                    var finalPath = ExportPathPolicy.TryGetFinalPathName(stream.SafeFileHandle);
                    Assert.False(string.IsNullOrWhiteSpace(finalPath));
                    Assert.Equal(
                        ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(realFile)),
                        finalPath,
                        ignoreCase: true);
                }
            }
            Assert.Null(ExportPathPolicy.TryGetFinalPathName(closedHandle));
        }

        internal static void CreateJunctionOrFail(string junctionPath, string targetPath)
        {
            using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc == null)
                Assert.Fail($"Failed to start cmd.exe to create junction '{junctionPath}' -> '{targetPath}'.");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(5000))
                Assert.Fail($"Timed out creating junction '{junctionPath}' -> '{targetPath}'.");
            if (proc.ExitCode != 0 || !Directory.Exists(junctionPath) || !ReportMediaStore.IsReparsePoint(junctionPath))
                Assert.Fail($"Failed to create junction '{junctionPath}' -> '{targetPath}' (exit={proc.ExitCode}): {stderr} {stdout}".Trim());
        }

        [Fact]
        public void TryGetFinalPathName_SafeFileHandle_detects_junction_resolving_outside_root()
        {
            if (!OperatingSystem.IsWindows()) return;

            var outsideDir = Path.Combine(_root, "outside");
            Directory.CreateDirectory(outsideDir);
            var secretFile = Path.Combine(outsideDir, "secret.png");
            File.WriteAllBytes(secretFile, CreateSyntheticPng(64, 64));

            var junctionDir = Path.Combine(CapturesDir, "junc");
            CreateJunctionOrFail(junctionDir, outsideDir);
            try
            {
                var linkedFile = Path.Combine(junctionDir, "secret.png");
                var canonicalCaptures = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(CapturesDir));
                var canonicalOutside = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(secretFile));

                using (var stream = new FileStream(linkedFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var finalPath = ExportPathPolicy.TryGetFinalPathName(stream.SafeFileHandle);
                    Assert.Equal(canonicalOutside, finalPath, ignoreCase: true);
                    Assert.False(PathAllowlist.IsUnderRoot(finalPath, canonicalCaptures));
                }

                // TryReadBoundedBytes refuses junction/reparse point inside expected root.
                Assert.False(ReportMediaStore.TryReadBoundedBytes(linkedFile, CapturesDir, 1024 * 1024, out var bytes, out var err));
                Assert.Null(bytes);
                Assert.True(err == "reparse_point" || err == "outside_root", "Unexpected error: " + err);
            }
            finally
            {
                if (Directory.Exists(junctionDir)) Directory.Delete(junctionDir);
            }
        }

        // ---------------------------------------------------------------------
        // RV-STO-01..02: ReportAttachmentLimits header & ID validation
        // ---------------------------------------------------------------------

        [Theory]
        [InlineData("a", true)]
        [InlineData("plan_after-01", true)]
        [InlineData("0123456789abcdef0123456789abcdef", true)] // 32 chars
        [InlineData("0123456789abcdef0123456789abcdef0", false)] // 33 chars
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("UpperCase", false)]
        [InlineData("_leading_underscore", false)]
        [InlineData("-leading-dash", false)]
        [InlineData("..", false)]
        [InlineData("a/../b", false)]
        [InlineData("con", false)]
        [InlineData("CON", false)]
        [InlineData("prn", false)]
        [InlineData("aux", false)]
        [InlineData("nul", false)]
        [InlineData("com1", false)]
        [InlineData("lpt9", false)]
        public void IsValidAttachmentId_enforces_pattern_and_reserved_device_names(string id, bool expected)
        {
            Assert.Equal(expected, ReportAttachmentLimits.IsValidAttachmentId(id));
        }

        [Fact]
        public void TryInspectImageHeader_accepts_valid_png_and_jpeg_and_rejects_webp_fake_and_oversized()
        {
            var png = CreateSyntheticPng(1024, 768);
            Assert.True(ReportAttachmentLimits.TryInspectImageHeader(png, out var pExt, out var pMime, out var pw, out var ph, out var pErr));
            Assert.Equal("png", pExt);
            Assert.Equal("image/png", pMime);
            Assert.Equal(1024, pw);
            Assert.Equal(768, ph);
            Assert.Null(pErr);

            var jpg = CreateSyntheticJpeg(4096, 4096); // exact 4096x4096 = 16,777,216 px boundary
            Assert.True(ReportAttachmentLimits.TryInspectImageHeader(jpg, out var jExt, out var jMime, out var jw, out var jh, out var jErr));
            Assert.Equal("jpg", jExt);
            Assert.Equal("image/jpeg", jMime);
            Assert.Equal(4096, jw);
            Assert.Equal(4096, jh);
            Assert.Null(jErr);

            // WebP (RIFF....WEBP) must be rejected.
            var webp = Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WEBPVP8 \x18\x00\x00\x00");
            Assert.False(ReportAttachmentLimits.TryInspectImageHeader(webp, out _, out _, out _, out _, out var webpErr));
            Assert.Equal("invalid_format", webpErr);

            // Plain text masquerading as .png must be rejected.
            var fakePng = Encoding.UTF8.GetBytes("not actually a png file at all");
            Assert.False(ReportAttachmentLimits.TryInspectImageHeader(fakePng, out _, out _, out _, out _, out var fakeErr));
            Assert.Equal("invalid_format", fakeErr);

            // Tall image 280x8000 (total pixels 2.24M < 16.78M, but height 8000 > 4096 edge cap!) must be rejected.
            var tallPng = CreateSyntheticPng(280, 8000);
            Assert.False(ReportAttachmentLimits.TryInspectImageHeader(tallPng, out _, out _, out _, out _, out var tallErr));
            Assert.Equal("dimensions_exceeded", tallErr);

            // Wide image 4097x100 (> 4096 edge cap) must be rejected.
            var wideJpg = CreateSyntheticJpeg(4097, 100);
            Assert.False(ReportAttachmentLimits.TryInspectImageHeader(wideJpg, out _, out _, out _, out _, out var wideErr));
            Assert.Equal("dimensions_exceeded", wideErr);
        }

        [Fact]
        public void ParseAttachmentInputs_enforces_max_12_unique_ids_and_field_rules()
        {
            Assert.Null(ReportAttachmentLimits.ParseAttachmentInputs((string)null));

            var tooMany = "[" + string.Join(",", Enumerable.Range(0, 13)
                .Select(i => $"{{\"id\":\"a{i}\",\"source_path\":\"C:\\\\captures\\\\f{i}.png\"}}")) + "]";
            Assert.Throws<ArgumentException>(() => ReportAttachmentLimits.ParseAttachmentInputs(tooMany));

            var duplicate = "[{\"id\":\"a1\",\"source_path\":\"C:\\\\a.png\"},{\"id\":\"a1\",\"source_path\":\"C:\\\\b.png\"}]";
            Assert.Throws<ArgumentException>(() => ReportAttachmentLimits.ParseAttachmentInputs(duplicate));

            var multilineCaption = "[{\"id\":\"a1\",\"source_path\":\"C:\\\\a.png\",\"caption\":\"line1\\nline2\"}]";
            Assert.Throws<ArgumentException>(() => ReportAttachmentLimits.ParseAttachmentInputs(multilineCaption));

            var badSha = "[{\"id\":\"a1\",\"source_path\":\"C:\\\\a.png\",\"expected_sha256\":\"short\"}]";
            Assert.Throws<ArgumentException>(() => ReportAttachmentLimits.ParseAttachmentInputs(badSha));
        }

        // ---------------------------------------------------------------------
        // RV-SEC-02 & RV-STO-01: StageFromCaptures, content-addressed naming, atomic update & rollback
        // ---------------------------------------------------------------------

        [Fact]
        public void StageFromCaptures_rejects_outside_captures_ads_oversize_batch_count_and_sha_mismatch()
        {
            var mediaStore = new ReportMediaStore(_root);

            // Outside captures directory
            var outsideFile = Path.Combine(_root, "outside.png");
            File.WriteAllBytes(outsideFile, CreateSyntheticPng(64, 64));

            // Inside captures: valid PNG, oversized > 4 MiB PNG, WebP, SHA mismatch
            var validPngBytes = CreateSyntheticPng(320, 240, salt: 0x41);
            var validPngPath = Path.Combine(CapturesDir, "valid.png");
            File.WriteAllBytes(validPngPath, validPngBytes);
            var validSha = ReportMediaStore.ComputeSha256Hex(validPngBytes);

            var over4MiBPath = Path.Combine(CapturesDir, "huge.png");
            File.WriteAllBytes(over4MiBPath, CreateSyntheticPng(100, 100, extraTrailingBytes: (int)ReportAttachmentLimits.MaxBytesPerFile));

            var webpPath = Path.Combine(CapturesDir, "anim.webp");
            File.WriteAllBytes(webpPath, Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WEBPVP8 \x18\x00\x00\x00"));

            var tallPath = Path.Combine(CapturesDir, "tall.png");
            File.WriteAllBytes(tallPath, CreateSyntheticPng(280, 8000));

            var inputs = new List<ReportAttachmentInput>
            {
                new ReportAttachmentInput { Id = "ok_1", SourcePath = validPngPath, ExpectedSha256 = validSha, Kind = "2d", Caption = "Good" },
                new ReportAttachmentInput { Id = "out_1", SourcePath = outsideFile },
                new ReportAttachmentInput { Id = "ads_1", SourcePath = validPngPath + ":evil" },
                new ReportAttachmentInput { Id = "huge_1", SourcePath = over4MiBPath },
                new ReportAttachmentInput { Id = "webp_1", SourcePath = webpPath },
                new ReportAttachmentInput { Id = "tall_1", SourcePath = tallPath },
                new ReportAttachmentInput { Id = "bad_sha", SourcePath = validPngPath, ExpectedSha256 = new string('0', 64) }
            };

            var batch = mediaStore.StageFromCaptures("op-sec-02", inputs, CapturesDir, FakeThumbEncoder);
            try
            {
                var staged = Assert.Single(batch.Staged);
                Assert.Equal("ok_1", staged.Metadata.Id);
                Assert.Equal($"ok_1-{validSha.Substring(0, 8)}.png", staged.Metadata.File);
                Assert.Equal($"ok_1-{staged.Metadata.ThumbSha256.Substring(0, 8)}.thumb.jpg", staged.Metadata.ThumbFile);
                Assert.NotEqual($"ok_1-{validSha.Substring(0, 8)}.thumb.jpg", staged.Metadata.ThumbFile);
                Assert.True(File.Exists(staged.StagedFilePath));
                Assert.True(File.Exists(staged.StagedThumbPath));

                Assert.Equal(6, batch.Rejected.Count);
                Assert.Equal("outside_captures", batch.Rejected.Single(r => r.Id == "out_1").Reason);
                Assert.Equal("outside_captures", batch.Rejected.Single(r => r.Id == "ads_1").Reason);
                Assert.Equal("too_large", batch.Rejected.Single(r => r.Id == "huge_1").Reason);
                Assert.Equal("invalid_format", batch.Rejected.Single(r => r.Id == "webp_1").Reason);
                Assert.Equal("dimensions_exceeded", batch.Rejected.Single(r => r.Id == "tall_1").Reason);
                Assert.Equal("sha256_mismatch", batch.Rejected.Single(r => r.Id == "bad_sha").Reason);
            }
            finally
            {
                mediaStore.CleanupStaged("op-sec-02");
            }
        }

        [Fact]
        public void StageFromCaptures_enforces_24_MiB_batch_cap_and_12_file_cap()
        {
            var mediaStore = new ReportMediaStore(_root);

            // 7 files of 3.6 MiB each = 25.2 MiB > 24 MiB cap -> first 6 succeed (21.6 MiB), 7th rejected as too_large.
            var bigChunk = CreateSyntheticPng(640, 480, extraTrailingBytes: 3_600_000);
            var bigPath = Path.Combine(CapturesDir, "chunk.png");
            File.WriteAllBytes(bigPath, bigChunk);

            var batchInputs = Enumerable.Range(0, 7)
                .Select(i => new ReportAttachmentInput { Id = $"b{i}", SourcePath = bigPath })
                .ToList();
            var sizeBatch = mediaStore.StageFromCaptures("op-batch-cap", batchInputs, CapturesDir, FakeThumbEncoder);
            try
            {
                Assert.Equal(6, sizeBatch.Staged.Count);
                var rejected = Assert.Single(sizeBatch.Rejected);
                Assert.Equal("b6", rejected.Id);
                Assert.Equal("too_large", rejected.Reason);
            }
            finally { mediaStore.CleanupStaged("op-batch-cap"); }

            // 13 tiny files -> first 12 succeed, 13th rejected as too_large.
            var smallPath = Path.Combine(CapturesDir, "small.png");
            File.WriteAllBytes(smallPath, CreateSyntheticPng(64, 64));
            var countInputs = Enumerable.Range(0, 13)
                .Select(i => new ReportAttachmentInput { Id = $"c{i}", SourcePath = smallPath })
                .ToList();
            var countBatch = mediaStore.StageFromCaptures("op-count-cap", countInputs, CapturesDir, FakeThumbEncoder);
            try
            {
                Assert.Equal(12, countBatch.Staged.Count);
                var rejected = Assert.Single(countBatch.Rejected);
                Assert.Equal("c12", rejected.Id);
                Assert.Equal("too_large", rejected.Reason);
            }
            finally { mediaStore.CleanupStaged("op-count-cap"); }
        }

        [Fact]
        public void Updating_attachment_writes_new_hash_name_cleans_on_failed_save_and_deletes_old_only_after_save_succeeds()
        {
            var store = new ReportStore(ReportsDir);
            var mediaStore = new ReportMediaStore(_root);
            var buffer = new ReportChangeBuffer();

            var v1Bytes = CreateSyntheticPng(320, 240, salt: 0x11);
            var v2Bytes = CreateSyntheticPng(320, 240, salt: 0x99);
            var v1Path = Path.Combine(CapturesDir, "v1.png");
            var v2Path = Path.Combine(CapturesDir, "v2.png");
            File.WriteAllBytes(v1Path, v1Bytes);
            File.WriteAllBytes(v2Path, v2Bytes);

            var v1Sha = ReportMediaStore.ComputeSha256Hex(v1Bytes);
            var v2Sha = ReportMediaStore.ComputeSha256Hex(v2Bytes);
            Assert.NotEqual(v1Sha.Substring(0, 8), v2Sha.Substring(0, 8));

            var sessionId = Guid.NewGuid().ToString("N");

            // 1. Initial save with v1
            var stage1 = mediaStore.StageFromCaptures("op-v1",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = v1Path, Kind = "2d" } },
                CapturesDir, FakeThumbEncoder);
            var res1 = ReportBuilder.BuildAndSave("task-att", "completed", "Initial", "![View](attachment:shot)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stage1, mediaStore: mediaStore);

            var reportId = res1.Saved.ReportId;
            var mediaDir = mediaStore.ReportMediaDirectory(reportId);
            var v1Att = Assert.Single(res1.Report.Attachments);
            var v1File = Path.Combine(mediaDir, $"shot-{v1Sha.Substring(0, 8)}.png");
            var v1Thumb = Path.Combine(mediaDir, $"shot-{v1Att.ThumbSha256.Substring(0, 8)}.thumb.jpg");
            Assert.True(File.Exists(v1File));
            Assert.True(File.Exists(v1Thumb));
            Assert.Contains("![View](attachment:#0)", res1.Report.Body);

            // 2. Lock the report JSON so ReportStore.Save throws IOException when updating to v2.
            var reportJsonPath = Directory.GetFiles(ReportsDir, "*-" + reportId + ".json").Single();
            var originalJson = File.ReadAllText(reportJsonPath);
            var stage2Fail = mediaStore.StageFromCaptures("op-v2-fail",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = v2Path, Kind = "2d" } },
                CapturesDir, FakeThumbEncoder);
            var v2ThumbName = Assert.Single(stage2Fail.Staged).Metadata.ThumbFile;
            var v2File = Path.Combine(mediaDir, $"shot-{v2Sha.Substring(0, 8)}.png");
            var v2Thumb = Path.Combine(mediaDir, v2ThumbName);
            using (new FileStream(reportJsonPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Throws<IOException>(() => ReportBuilder.BuildAndSave("task-att", "completed", "Updated", "![View](attachment:shot)",
                    resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                    scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stage2Fail, mediaStore: mediaStore));
            }

            // Failed save MUST clean up newly moved v2 files and leave v1 files + original JSON intact!
            Assert.False(File.Exists(v2File));
            Assert.False(File.Exists(v2Thumb));
            Assert.True(File.Exists(v1File));
            Assert.True(File.Exists(v1Thumb));
            Assert.Equal(originalJson, File.ReadAllText(reportJsonPath));

            // 3. Retry save after lock clears -> v2 saved with new hash filename and v1 removed AFTER Save succeeds.
            var stage2Ok = mediaStore.StageFromCaptures("op-v2-ok",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = v2Path, Kind = "2d" } },
                CapturesDir, FakeThumbEncoder);
            var res2 = ReportBuilder.BuildAndSave("task-att", "completed", "Updated", "![View](attachment:shot)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stage2Ok, mediaStore: mediaStore);

            Assert.True(res2.Saved.Replaced);
            Assert.Equal(reportId, res2.Saved.ReportId);
            Assert.True(File.Exists(v2File));
            Assert.True(File.Exists(v2Thumb));
            Assert.False(File.Exists(v1File));
            Assert.False(File.Exists(v1Thumb));
            Assert.Equal(v2Sha, store.LoadById(reportId).Attachments.Single().Sha256);
        }

        // ---------------------------------------------------------------------
        // RV-SEC-04: ReportLookup refuses reports\imported\ and Share != null
        // ---------------------------------------------------------------------

        [Fact]
        public void ReportLookup_excludes_imported_reports_and_returns_REPORT_NOT_FOUND()
        {
            var store = new ReportStore(ReportsDir);
            var local = store.Save(new AgentReport { TaskId = "local", Outcome = "completed", Summary = "Local" });

            var imported = store.SaveImported(new AgentReport
            {
                TaskId = "imp",
                Outcome = "completed",
                Summary = "Imported",
                CreatedUtc = "2027-01-02T00:00:00.0000000Z",
                Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = Guid.NewGuid().ToString("N") }
            });

            // Also plant a report with Share != null directly in top-level reports\.
            var plantedId = Guid.NewGuid().ToString("N");
            File.WriteAllText(
                Path.Combine(ReportsDir, "20270102T010000000Z-" + plantedId + ".json"),
                ReportJson.Serialize(new AgentReport
                {
                    ReportId = plantedId,
                    TaskId = "planted",
                    Outcome = "completed",
                    Summary = "Planted",
                    CreatedUtc = "2027-01-02T01:00:00.0000000Z",
                    Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = plantedId }
                }));

            var lookup = new ReportLookup(_root);

            var list = lookup.ReadList();
            Assert.Equal(1, list.Value<int>("total"));
            Assert.Equal(local.ReportId, Assert.Single(list["reports"]).Value<string>("report_id"));

            var ex1 = Assert.Throws<InvalidOperationException>(() => lookup.ReadReport(imported.ReportId));
            Assert.Contains("REPORT_NOT_FOUND", ex1.Message);

            var ex2 = Assert.Throws<InvalidOperationException>(() => lookup.ReadAttachment(imported.ReportId, "a1"));
            Assert.Contains("REPORT_NOT_FOUND", ex2.Message);

            var ex3 = Assert.Throws<InvalidOperationException>(() => lookup.ReadReport(plantedId));
            Assert.Contains("REPORT_NOT_FOUND", ex3.Message);
        }

        // ---------------------------------------------------------------------
        // M2, M3, M4, M6, M7, External Open & Backend Nits
        // ---------------------------------------------------------------------

        [Theory]
        [InlineData("shot-12345678.png", true)]
        [InlineData("shot-12345678.jpg", true)]
        [InlineData("shot-12345678.jpeg", true)]
        [InlineData("shot-12345678.thumb.jpg", true)]
        [InlineData("CON.png", false)]
        [InlineData("con.thumb.jpg", false)]
        [InlineData("PRN.jpg", false)]
        [InlineData("AUX.jpeg", false)]
        [InlineData("NUL.png", false)]
        [InlineData("COM1.png", false)]
        [InlineData("LPT9.png", false)]
        [InlineData("evil.exe", false)]
        [InlineData("vector.svg", false)]
        [InlineData("shot.png.", false)]
        [InlineData(" shot.png", false)]
        [InlineData("shot.png ", false)]
        [InlineData("a*b.png", false)]
        [InlineData("a?b.png", false)]
        [InlineData("a<b.png", false)]
        [InlineData("a:b.png", false)]
        [InlineData("a..b.png", false)]
        [InlineData("../a.png", false)]
        [InlineData(".png", false)]
        [InlineData("a\tb.png", false)]
        [InlineData(null, false)]
        [InlineData("", false)]
        public void IsSafeMediaFileName_enforces_extensions_chars_and_reserved_names(string fileName, bool expected)
        {
            Assert.Equal(expected, ReportMediaStore.IsSafeMediaFileName(fileName));
        }

        [Fact]
        public void CommitStaged_cleans_already_moved_files_on_partial_failure()
        {
            var mediaStore = new ReportMediaStore(_root);
            var reportId = Guid.NewGuid().ToString("N");
            var png1 = Path.Combine(CapturesDir, "p1.png");
            var png2 = Path.Combine(CapturesDir, "p2.png");
            File.WriteAllBytes(png1, CreateSyntheticPng(64, 64, salt: 0x11));
            File.WriteAllBytes(png2, CreateSyntheticPng(64, 64, salt: 0x22));

            var batch = mediaStore.StageFromCaptures("op-partial",
                new[]
                {
                    new ReportAttachmentInput { Id = "first", SourcePath = png1 },
                    new ReportAttachmentInput { Id = "second", SourcePath = png2 }
                },
                CapturesDir, FakeThumbEncoder);

            // Corrupt the second staged file path so the second move throws after the first moved.
            batch.Staged[1].StagedFilePath = Path.Combine(batch.StagingDirectory, "does-not-exist.png");

            Assert.ThrowsAny<IOException>(() => mediaStore.CommitStaged(batch.OperationId, reportId, batch, existingAttachments: null));

            // Zero leaked files in report-media\<reportId>\ and staging dir cleaned up.
            var destDir = mediaStore.ReportMediaDirectory(reportId);
            Assert.True(!Directory.Exists(destDir) || Directory.GetFiles(destDir).Length == 0);
            Assert.False(Directory.Exists(batch.StagingDirectory));
        }

        [Fact]
        public void MoveStagedFileNoOverwrite_disambiguates_on_sha8_collision_and_throws_if_sha16_also_mismatches()
        {
            var mediaStore = new ReportMediaStore(_root);
            var reportId = Guid.NewGuid().ToString("N");
            var pngBytes = CreateSyntheticPng(64, 64, salt: 0x77);
            var pngPath = Path.Combine(CapturesDir, "shot.png");
            File.WriteAllBytes(pngPath, pngBytes);
            var expectedSha = ReportMediaStore.ComputeSha256Hex(pngBytes);

            var batch = mediaStore.StageFromCaptures("op-collide",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = pngPath } },
                CapturesDir, FakeThumbEncoder);
            var staged = Assert.Single(batch.Staged);
            var sha8Name = staged.Metadata.File;
            var sha16Name = $"shot-{expectedSha.Substring(0, 16)}.png";

            // Pre-plant a different file at the 8-hex destination name.
            var destDir = mediaStore.ReportMediaDirectory(reportId);
            Directory.CreateDirectory(destDir);
            var existingMismatchedPath = Path.Combine(destDir, sha8Name);
            var decoyBytes = CreateSyntheticPng(64, 64, salt: 0xFE);
            File.WriteAllBytes(existingMismatchedPath, decoyBytes);

            var commit = mediaStore.CommitStaged(batch.OperationId, reportId, batch, existingAttachments: null);
            var committed = Assert.Single(commit.Attachments);

            // Original mismatched file untouched; new valid bytes moved to 16-hex disambiguated name!
            Assert.Equal(sha16Name, committed.File);
            Assert.Equal(decoyBytes, File.ReadAllBytes(existingMismatchedPath));
            var disambiguatedPath = Path.Combine(destDir, sha16Name);
            Assert.True(File.Exists(disambiguatedPath));
            Assert.Equal(pngBytes, File.ReadAllBytes(disambiguatedPath));
            Assert.Contains(sha16Name, commit.NewlyMovedFiles);

            // Now corrupt BOTH 8-hex and 16-hex files -> CommitStaged must throw and NOT leave staged bytes dropped.
            File.WriteAllBytes(disambiguatedPath, decoyBytes);
            var batch2 = mediaStore.StageFromCaptures("op-collide2",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = pngPath } },
                CapturesDir, FakeThumbEncoder);
            Assert.Throws<IOException>(() => mediaStore.CommitStaged(batch2.OperationId, reportId, batch2, existingAttachments: null));
        }

        [Fact]
        public void TryValidateExternalImagePath_enforces_root_staging_extension_magic_bytes_and_reparse_rules()
        {
            var mediaStore = new ReportMediaStore(_root);
            var reportId = Guid.NewGuid().ToString("N");
            var activeDir = mediaStore.ReportMediaDirectory(reportId);
            var tempDir = mediaStore.ReportTempMediaDirectory(reportId);
            var stageDir = mediaStore.StagingDirectory("op-ext");
            Directory.CreateDirectory(activeDir);
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(stageDir);

            var validPng = Path.Combine(activeDir, "a-11111111.png");
            File.WriteAllBytes(validPng, CreateSyntheticPng(32, 32));
            var validJpg = Path.Combine(tempDir, "a-22222222.thumb.jpg");
            File.WriteAllBytes(validJpg, CreateSyntheticJpeg(32, 32));
            var stagedPng = Path.Combine(stageDir, "a-11111111.png");
            File.WriteAllBytes(stagedPng, CreateSyntheticPng(32, 32));
            var outsidePng = Path.Combine(CapturesDir, "outside.png");
            File.WriteAllBytes(outsidePng, CreateSyntheticPng(32, 32));
            var corruptPng = Path.Combine(activeDir, "corrupt-33333333.png");
            File.WriteAllBytes(corruptPng, Encoding.UTF8.GetBytes("not a real png"));
            var badExe = Path.Combine(activeDir, "evil.exe");
            File.WriteAllBytes(badExe, CreateSyntheticPng(32, 32));
            var badHtml = Path.Combine(activeDir, "evil.html");
            File.WriteAllText(badHtml, "<html></html>");
            var badSvg = Path.Combine(activeDir, "evil.svg");
            File.WriteAllText(badSvg, "<svg></svg>");
            var badBat = Path.Combine(activeDir, "evil.bat");
            File.WriteAllText(badBat, "@echo off");

            Assert.True(mediaStore.TryValidateExternalImagePath(validPng, out var canonPng, out var errPng));
            Assert.Null(errPng);
            Assert.False(string.IsNullOrWhiteSpace(canonPng));

            Assert.True(mediaStore.TryValidateExternalImagePath(validJpg, out var canonJpg, out var errJpg));
            Assert.Null(errJpg);
            Assert.False(string.IsNullOrWhiteSpace(canonJpg));

            // Rejections
            foreach (var bad in new[]
            {
                null, "", "   ", "relative\\a.png",
                @"\\server\share\a.png", "//server/share/a.png",
                " " + validPng, validPng + " ", validPng + ":ads",
                outsidePng, stagedPng, corruptPng, badExe, badHtml, badSvg, badBat
            })
            {
                Assert.False(mediaStore.TryValidateExternalImagePath(bad, out var outPath, out var err), "Should reject: " + bad);
                Assert.Null(outPath);
                Assert.False(string.IsNullOrWhiteSpace(err));
            }

            // Junction inside report-media\ pointing outside must be rejected.
            if (OperatingSystem.IsWindows())
            {
                var juncDir = Path.Combine(mediaStore.MediaRoot, "junc-open");
                CreateJunctionOrFail(juncDir, CapturesDir);
                try
                {
                    var viaJunction = Path.Combine(juncDir, "outside.png");
                    Assert.False(mediaStore.TryValidateExternalImagePath(viaJunction, out var outPath, out _));
                    Assert.Null(outPath);
                }
                finally
                {
                    Directory.Delete(juncDir, recursive: false);
                }
            }
        }

        [Fact]
        public void ReportStore_Save_rejects_conflicting_prepopulated_report_id_for_existing_task()
        {
            var store = new ReportStore(ReportsDir);
            var first = store.Save(new AgentReport { TaskId = "dup-task", Outcome = "completed", Summary = "First" });

            var conflicting = new AgentReport
            {
                ReportId = Guid.NewGuid().ToString("N"),
                TaskId = "dup-task",
                Outcome = "completed",
                Summary = "Conflict"
            };
            Assert.NotEqual(first.ReportId, conflicting.ReportId);

            Assert.Throws<InvalidOperationException>(() => store.Save(conflicting));
        }

        [Fact]
        public void ReportLookup_caches_unchanged_list_summaries_and_reports_thumbnail_only_for_temp_storage()
        {
            var store = new ReportStore(ReportsDir);
            var mediaStore = new ReportMediaStore(_root);
            var saved = store.Save(new AgentReport
            {
                TaskId = "temp-task",
                Outcome = "completed",
                Summary = "Temp thumb",
                Attachments = new List<ReportAttachment>
                {
                    new ReportAttachment
                    {
                        Id = "opt_a",
                        File = null,
                        ThumbFile = "opt_a-12345678.thumb.jpg",
                        ThumbSha256 = new string('a', 64),
                        ThumbByteSize = 128,
                        Storage = ReportAttachmentStorage.Temp,
                        MimeType = "image/png",
                        ExpiresUtc = "2027-02-01T00:00:00.0000000Z"
                    }
                }
            });

            var tempDir = mediaStore.ReportTempMediaDirectory(saved.ReportId);
            Directory.CreateDirectory(tempDir);
            File.WriteAllBytes(Path.Combine(tempDir, "opt_a-12345678.thumb.jpg"), CreateSyntheticJpeg(64, 64));

            ReportLookup.ClearSummaryCacheForTests();
            var before = ReportLookup.ParsedListFileCount;
            var list1 = new ReportLookup(_root).ReadList();
            var afterFirst = ReportLookup.ParsedListFileCount;
            var list2 = new ReportLookup(_root).ReadList();
            var afterSecond = ReportLookup.ParsedListFileCount;

            Assert.Equal(1, list1.Value<int>("total"));
            Assert.Equal(1, list2.Value<int>("total"));
            Assert.Equal(before + 1, afterFirst);
            Assert.Equal(afterFirst, afterSecond); // Cache hit across fresh ReportLookup instances!

            var readBeforeExpiry = new ReportLookup(_root).ReadReport(saved.ReportId, utcNow: new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc));
            var att = Assert.Single(readBeforeExpiry["attachments"]);
            Assert.Equal("thumbnail_only", att.Value<string>("status"));
            Assert.Equal("expired", att.Value<string>("full_status"));
            Assert.True(att.Value<bool>("thumbnail_available"));

            var readAfterExpiry = new ReportLookup(_root).ReadReport(saved.ReportId, utcNow: new DateTime(2027, 2, 2, 0, 0, 0, DateTimeKind.Utc));
            var expiredAtt = Assert.Single(readAfterExpiry["attachments"]);
            Assert.Equal("expired", expiredAtt.Value<string>("status"));
            Assert.False(expiredAtt.Value<bool>("thumbnail_available"));
        }

        [Fact]
        public void ParseAttachmentInputs_allows_one_string_layer_rejects_nested_strings_and_truncated_png()
        {
            var singleEncoded = "\"[{\\\"id\\\":\\\"a1\\\",\\\"source_path\\\":\\\"C:\\\\\\\\captures\\\\\\\\a.png\\\"}]\"";
            var parsed = ReportAttachmentLimits.ParseAttachmentInputs(singleEncoded);
            Assert.Equal("a1", Assert.Single(parsed).Id);

            // Triple-nested JSON string must be rejected (no unbounded unwrapping).
            var tripleEncoded = Newtonsoft.Json.JsonConvert.SerializeObject(singleEncoded);
            Assert.Throws<ArgumentException>(() => ReportAttachmentLimits.ParseAttachmentInputs(tripleEncoded));
            Assert.Throws<ArgumentException>(() => ReportAttachmentLimits.ParseAttachmentInputs(new Newtonsoft.Json.Linq.JValue(singleEncoded)));

            // Truncated PNG (24 bytes, missing rest of 25-byte IHDR chunk + CRC) must be rejected.
            var fullPng = CreateSyntheticPng(64, 64);
            var truncatedPng = new byte[24];
            Buffer.BlockCopy(fullPng, 0, truncatedPng, 0, 24);
            Assert.False(ReportAttachmentLimits.TryInspectImageHeader(truncatedPng, out _, out _, out _, out _, out var err));
            Assert.Equal("invalid_format", err);

            // ResponseSizePolicyCatalog includes a get_report narrowing hint.
            var hint = ResponseSizePolicyCatalog.GetNarrowingHint("get_report");
            Assert.Contains("limit", hint);
            Assert.Contains("thumbnail", hint);

            // ReportBuilder.Build reports unresolved attachment references in attachments.unresolved and rewrites them to attachment-<id>.
            var built = ReportBuilder.Build(
                "task-unres",
                "completed",
                "Unresolved attachment",
                "See ![Ghost](attachment:ghost_id) and ![Bad](attachment:#0) and ![Res](attachment:con)",
                resolver: null,
                changes: null,
                source: null,
                stagedMedia: null);
            Assert.Contains("![Ghost](attachment-ghost_id)", built.Report.Body);
            Assert.Contains("![Bad](attachment-#0)", built.Report.Body);
            Assert.Contains("![Res](attachment-con)", built.Report.Body);
            Assert.NotNull(built.AttachmentCheck);
            Assert.Equal(3, built.AttachmentCheck.Unresolved.Count);
            Assert.Equal("attachment_not_found", built.AttachmentCheck.Unresolved[0].Reason);
            Assert.Equal("bad_syntax", built.AttachmentCheck.Unresolved[1].Reason);
            Assert.Equal("bad_syntax", built.AttachmentCheck.Unresolved[2].Reason);
        }

        [Fact]
        public void ReportLookup_ReadList_over_500_reports_does_not_thrash_newest_500_cache()
        {
            var dataRoot = Path.Combine(Path.GetTempPath(), "rvt-lookup-505-" + Guid.NewGuid().ToString("N"));
            var reportsDir = Path.Combine(dataRoot, "reports");
            Directory.CreateDirectory(reportsDir);
            ReportLookup.ClearSummaryCacheForTests();
            try
            {
                var baseTime = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                for (var i = 0; i < 505; i++)
                {
                    var id = (i + 1).ToString("x32");
                    var ts = baseTime.AddSeconds(i);
                    var report = new AgentReport
                    {
                        SchemaVersion = 1,
                        ReportId = id,
                        TaskId = "task-" + i,
                        Outcome = "completed",
                        Summary = "Report " + i,
                        CreatedUtc = ReportJson.FormatUtc(ts),
                        UpdatedUtc = ReportJson.FormatUtc(ts)
                    };
                    var fileName = ts.ToString("yyyyMMdd'T'HHmmssfff'Z'", System.Globalization.CultureInfo.InvariantCulture) + "-" + id + ".json";
                    File.WriteAllText(Path.Combine(reportsDir, fileName), ReportJson.Serialize(report));
                }

                var lookup = new ReportLookup(dataRoot);
                var parsedBeforeFirst = ReportLookup.ParsedListFileCount;
                var first = lookup.ReadList(0, 20);
                Assert.Equal(505, first.Value<int>("total"));
                Assert.Equal(20, first.Value<int>("count"));
                Assert.Equal(505, ReportLookup.ParsedListFileCount - parsedBeforeFirst);

                var secondLookup = new ReportLookup(dataRoot);
                var parsedBeforeSecond = ReportLookup.ParsedListFileCount;
                var second = secondLookup.ReadList(0, 20);
                Assert.Equal(505, second.Value<int>("total"));
                Assert.Equal(20, second.Value<int>("count"));
                // Only the 5 uncached tail files past index 499 should be parsed on repeat calls; newest 500 stay cached!
                Assert.Equal(5, ReportLookup.ParsedListFileCount - parsedBeforeSecond);
            }
            finally
            {
                ReportLookup.ClearSummaryCacheForTests();
                if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
            }
        }

        // ---------------------------------------------------------------------
        // P1-01: Interleaved Delete / external file delete cannot resurrect report
        // ---------------------------------------------------------------------

        private sealed class CallbackResolver : IReportResolver
        {
            private readonly Action _onResolve;
            public CallbackResolver(Action onResolve) { _onResolve = onResolve; }
            public ReportDocument ActiveDocument
            {
                get
                {
                    _onResolve?.Invoke();
                    return null;
                }
            }
            public ReportDocument FindDocument(string token) => null;
            public ReportElement FindElement(string token, long id) => null;
            public ReportView FindView(string token, long id) => null;
        }

        [Fact]
        public void P1_01_Interleaved_Delete_during_BuildAndSave_cannot_resurrect_deleted_report()
        {
            var store = new ReportStore(ReportsDir);
            var mediaStore = new ReportMediaStore(_root);
            var buffer = new ReportChangeBuffer();
            var sessionId = Guid.NewGuid().ToString("N");

            var v1Path = Path.Combine(CapturesDir, "p101-v1.png");
            var v2Path = Path.Combine(CapturesDir, "p101-v2.png");
            File.WriteAllBytes(v1Path, CreateSyntheticPng(120, 90, salt: 0x11));
            File.WriteAllBytes(v2Path, CreateSyntheticPng(120, 90, salt: 0x22));

            var stage1 = mediaStore.StageFromCaptures("op-p101-1",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = v1Path } },
                CapturesDir, FakeThumbEncoder);
            var initial = ReportBuilder.BuildAndSave("task-p101", "completed", "Initial", "![Shot](attachment:shot)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stage1, mediaStore: mediaStore);
            var reportId = initial.Saved.ReportId;
            var mediaDir = mediaStore.ReportMediaDirectory(reportId);
            Assert.True(Directory.Exists(mediaDir));

            // Simulate concurrent ReportStore.Delete(reportId) running after prior is loaded and before SaveWithMedia enters lock.
            var stage2 = mediaStore.StageFromCaptures("op-p101-2",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = v2Path } },
                CapturesDir, FakeThumbEncoder);
            var deleteResolver = new CallbackResolver(() => store.Delete(reportId));

            var ex = Assert.Throws<InvalidOperationException>(() =>
                ReportBuilder.BuildAndSave("task-p101", "completed", "Resend after delete", "![Shot](attachment:shot)",
                    resolver: deleteResolver, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                    scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stage2, mediaStore: mediaStore));
            Assert.StartsWith("REPORT_DELETED_OR_CONFLICT:", ex.Message);

            // Deleted report MUST NOT be resurrected, media dir MUST NOT exist, and staging MUST be cleaned up!
            Assert.False(store.Exists(reportId));
            Assert.Empty(Directory.GetFiles(ReportsDir, "*.json"));
            Assert.False(Directory.Exists(mediaDir));
            Assert.False(Directory.Exists(stage2.StagingDirectory));
        }

        [Fact]
        public void P1_01_External_file_delete_during_BuildAndSave_throws_conflict_and_evicts_stale_task()
        {
            var store = new ReportStore(ReportsDir);
            var mediaStore = new ReportMediaStore(_root);
            var buffer = new ReportChangeBuffer();
            var sessionId = Guid.NewGuid().ToString("N");

            var v1Path = Path.Combine(CapturesDir, "p101-ext-v1.png");
            File.WriteAllBytes(v1Path, CreateSyntheticPng(120, 90, salt: 0x31));
            var stage1 = mediaStore.StageFromCaptures("op-p101-ext-1",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = v1Path } },
                CapturesDir, FakeThumbEncoder);
            var initial = ReportBuilder.BuildAndSave("task-p101-ext", "completed", "Initial", "![Shot](attachment:shot)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stage1, mediaStore: mediaStore);
            var reportId = initial.Saved.ReportId;
            var jsonPath = Directory.GetFiles(ReportsDir, "*-" + reportId + ".json").Single();
            var mediaDir = mediaStore.ReportMediaDirectory(reportId);

            // Simulate external deletion by another Revit process or ReportRetention while update is in flight.
            var externalDeleteResolver = new CallbackResolver(() =>
            {
                if (File.Exists(jsonPath)) File.Delete(jsonPath);
                if (Directory.Exists(mediaDir)) Directory.Delete(mediaDir, recursive: true);
            });

            var ex = Assert.Throws<InvalidOperationException>(() =>
                ReportBuilder.BuildAndSave("task-p101-ext", "completed", "Update after external delete", "Updated body",
                    resolver: externalDeleteResolver, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                    scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: null, mediaStore: mediaStore));
            Assert.StartsWith("REPORT_DELETED_OR_CONFLICT:", ex.Message);
            Assert.False(File.Exists(jsonPath));

            // Stale _tasks[key] entry was evicted so a fresh submission creates a new report_id cleanly.
            var fresh = ReportBuilder.BuildAndSave("task-p101-ext", "completed", "Fresh report", "Body",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: null, mediaStore: mediaStore);
            Assert.False(fresh.Saved.Replaced);
            Assert.NotEqual(reportId, fresh.Saved.ReportId);
        }

        // ---------------------------------------------------------------------
        // P1-02: Explicit 4-state attachment update contract on resend
        // ---------------------------------------------------------------------

        [Fact]
        public void P1_02_Resend_4_state_attachment_contract_preserve_rejected_replace_and_clear()
        {
            var store = new ReportStore(ReportsDir);
            var mediaStore = new ReportMediaStore(_root);
            var buffer = new ReportChangeBuffer();
            var sessionId = Guid.NewGuid().ToString("N");

            var aV1Path = Path.Combine(CapturesDir, "a-v1.png");
            var bV1Path = Path.Combine(CapturesDir, "b-v1.png");
            var aV2Path = Path.Combine(CapturesDir, "a-v2.png");
            File.WriteAllBytes(aV1Path, CreateSyntheticPng(200, 150, salt: 0x11));
            File.WriteAllBytes(bV1Path, CreateSyntheticPng(200, 150, salt: 0x22));
            File.WriteAllBytes(aV2Path, CreateSyntheticPng(200, 150, salt: 0x33));

            // Initial save with shot_a (v1) and shot_b (v1)
            var stageInit = mediaStore.StageFromCaptures("op-4s-init",
                new[]
                {
                    new ReportAttachmentInput { Id = "shot_a", SourcePath = aV1Path, Kind = "2d" },
                    new ReportAttachmentInput { Id = "shot_b", SourcePath = bV1Path, Kind = "3d" }
                },
                CapturesDir, FakeThumbEncoder);
            var r0 = ReportBuilder.BuildAndSave("task-4s", "completed", "Init", "![A](attachment:shot_a) ![B](attachment:shot_b)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stageInit, mediaStore: mediaStore);
            var reportId = r0.Saved.ReportId;
            var mediaDir = mediaStore.ReportMediaDirectory(reportId);
            var aV1Att = r0.Report.Attachments.Single(a => a.Id == "shot_a");
            var bV1Att = r0.Report.Attachments.Single(a => a.Id == "shot_b");
            var aV1File = Path.Combine(mediaDir, aV1Att.File);
            var bV1File = Path.Combine(mediaDir, bV1Att.File);

            // State 1: Omitted attachments (stagedMedia == null -> Preserve) keeps ALL prior attachments & resolves body refs!
            var r1 = ReportBuilder.BuildAndSave("task-4s", "completed", "Text fix only", "Fixed: ![A](attachment:shot_a) and ![B](attachment:shot_b)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: null, mediaStore: mediaStore);
            Assert.True(r1.Saved.Replaced);
            Assert.Equal(2, r1.Report.Attachments.Count);
            Assert.Contains("![A](attachment:#0)", r1.Report.Body);
            Assert.Contains("![B](attachment:#1)", r1.Report.Body);
            Assert.True(File.Exists(aV1File));
            Assert.True(File.Exists(bV1File));
            Assert.Equal(2, store.LoadById(reportId).Attachments.Count);

            // State 3a: ALL supplied replacements rejected (sha256_mismatch) -> preserves ALL prior attachments & reports rejected!
            var stageAllBad = mediaStore.StageFromCaptures("op-4s-allbad",
                new[] { new ReportAttachmentInput { Id = "shot_a", SourcePath = aV2Path, ExpectedSha256 = new string('0', 64) } },
                CapturesDir, FakeThumbEncoder);
            Assert.Empty(stageAllBad.Staged);
            Assert.Single(stageAllBad.Rejected);
            var r2 = ReportBuilder.BuildAndSave("task-4s", "completed", "All rejected resend", "Still ![A](attachment:shot_a) ![B](attachment:shot_b)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stageAllBad, mediaStore: mediaStore);
            Assert.Equal(2, r2.Report.Attachments.Count);
            Assert.Equal(aV1Att.Sha256, r2.Report.Attachments.Single(a => a.Id == "shot_a").Sha256);
            Assert.Equal(bV1Att.Sha256, r2.Report.Attachments.Single(a => a.Id == "shot_b").Sha256);
            Assert.Contains("![A](attachment:#0)", r2.Report.Body);
            Assert.Contains("![B](attachment:#1)", r2.Report.Body);
            Assert.Equal("sha256_mismatch", Assert.Single(r2.AttachmentCheck.Rejected).Reason);
            Assert.True(File.Exists(aV1File));
            Assert.True(File.Exists(bV1File));

            // State 3b: Partial rejection (shot_a valid v2, shot_b rejected sha256_mismatch) ->
            // shot_a swaps atomically to v2 (aV1 deleted), shot_b prior is preserved (bV1 kept) and reported in rejected!
            var stagePartial = mediaStore.StageFromCaptures("op-4s-partial",
                new[]
                {
                    new ReportAttachmentInput { Id = "shot_a", SourcePath = aV2Path, Kind = "2d" },
                    new ReportAttachmentInput { Id = "shot_b", SourcePath = bV1Path, ExpectedSha256 = new string('f', 64) }
                },
                CapturesDir, FakeThumbEncoder);
            var r3 = ReportBuilder.BuildAndSave("task-4s", "completed", "Partial replace", "![A2](attachment:shot_a) ![B1](attachment:shot_b)",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stagePartial, mediaStore: mediaStore);
            Assert.Equal(2, r3.Report.Attachments.Count);
            var aV2Att = r3.Report.Attachments.Single(a => a.Id == "shot_a");
            var bKeptAtt = r3.Report.Attachments.Single(a => a.Id == "shot_b");
            Assert.NotEqual(aV1Att.Sha256, aV2Att.Sha256);
            Assert.Equal(bV1Att.Sha256, bKeptAtt.Sha256);
            Assert.Contains("![A2](attachment:#0)", r3.Report.Body);
            Assert.Contains("![B1](attachment:#1)", r3.Report.Body);
            Assert.Equal("shot_b", Assert.Single(r3.AttachmentCheck.Rejected).Id);
            Assert.Equal("sha256_mismatch", Assert.Single(r3.AttachmentCheck.Rejected).Reason);
            Assert.False(File.Exists(aV1File));
            Assert.True(File.Exists(Path.Combine(mediaDir, aV2Att.File)));
            Assert.True(File.Exists(bV1File));

            // State 2: Explicit empty array (attachments: [] -> Clear) actively clears all attachments & removes files after Save!
            var stageClear = mediaStore.StageFromCaptures("op-4s-clear",
                Array.Empty<ReportAttachmentInput>(),
                CapturesDir, FakeThumbEncoder);
            Assert.Equal(ReportAttachmentUpdateMode.Clear, stageClear.UpdateMode);
            var r4 = ReportBuilder.BuildAndSave("task-4s", "completed", "Cleared", "No images",
                resolver: null, source: new ReportSource { ClientSession = sessionId }, buffer: buffer, store: store,
                scope: new ReportSubmissionScope { Session = sessionId }, stagedMedia: stageClear, mediaStore: mediaStore);
            Assert.Null(r4.Report.Attachments);
            Assert.Null(store.LoadById(reportId).Attachments);
            Assert.False(Directory.Exists(mediaDir));
        }

        // ---------------------------------------------------------------------
        // P1-03: Zero UI-thread hashing on resend & zero UI-thread fallback ingest
        // ---------------------------------------------------------------------

        [Fact]
        public void P1_03_CommitStaged_reuses_attested_prior_file_and_disambiguates_collision_without_reading_or_hashing_dest()
        {
            var mediaStore = new ReportMediaStore(_root);
            var reportId = Guid.NewGuid().ToString("N");
            var pngBytes = CreateSyntheticPng(256, 192, salt: 0x5A);
            var pngPath = Path.Combine(CapturesDir, "p103.png");
            File.WriteAllBytes(pngPath, pngBytes);

            // 1. Initial commit
            var stage1 = mediaStore.StageFromCaptures("op-p103-1",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = pngPath } },
                CapturesDir, FakeThumbEncoder);
            var commit1 = mediaStore.CommitStaged(stage1.OperationId, reportId, stage1, existingAttachments: null);
            var priorAtt = Assert.Single(commit1.Attachments);
            var destDir = mediaStore.ReportMediaDirectory(reportId);
            var destFile = Path.Combine(destDir, priorAtt.File);
            var destThumb = Path.Combine(destDir, priorAtt.ThumbFile);

            // 2. Resend identical bytes while holding BOTH dest files open with FileShare.None.
            // Any read/hash on destPath would throw IOException; O(1) prior-attestation reuse succeeds!
            var stage2 = mediaStore.StageFromCaptures("op-p103-2",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = pngPath } },
                CapturesDir, FakeThumbEncoder);
            using (new FileStream(destFile, FileMode.Open, FileAccess.Read, FileShare.None))
            using (new FileStream(destThumb, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var commit2 = mediaStore.CommitStaged(stage2.OperationId, reportId, stage2, existingAttachments: commit1.Attachments);
                var reused = Assert.Single(commit2.Attachments);
                Assert.Equal(priorAtt.File, reused.File);
                Assert.Equal(priorAtt.ThumbFile, reused.ThumbFile);
                Assert.Empty(commit2.NewlyMovedFiles);
                Assert.Empty(commit2.OldFilesToDelete);
            }
            Assert.False(Directory.Exists(stage2.StagingDirectory));

            // 3. Unreferenced colliding file locked with FileShare.None -> disambiguates to sha16 WITHOUT opening/hashing!
            var reportId2 = Guid.NewGuid().ToString("N");
            var destDir2 = mediaStore.ReportMediaDirectory(reportId2);
            Directory.CreateDirectory(destDir2);
            var stage3 = mediaStore.StageFromCaptures("op-p103-3",
                new[] { new ReportAttachmentInput { Id = "shot", SourcePath = pngPath } },
                CapturesDir, FakeThumbEncoder);
            var sha8File = Path.Combine(destDir2, stage3.Staged[0].Metadata.File);
            File.WriteAllBytes(sha8File, CreateSyntheticPng(64, 64, salt: 0xEE));

            using (new FileStream(sha8File, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var commit3 = mediaStore.CommitStaged(stage3.OperationId, reportId2, stage3, existingAttachments: null);
                var expectedSha16 = $"shot-{priorAtt.Sha256.Substring(0, 16)}.png";
                Assert.Equal(expectedSha16, Assert.Single(commit3.Attachments).File);
                Assert.True(File.Exists(Path.Combine(destDir2, expectedSha16)));
            }
        }

        [Fact]
        public void P1_03_ResolvePreStagedAttachments_rejects_unstaged_non_empty_and_allows_empty_clear_and_omitted()
        {
            // Non-empty attachments without worker pre-staging -> fail closed with REPORT_MEDIA_NOT_PRE_STAGED!
            var nonEmptyToken = new Newtonsoft.Json.Linq.JValue("[{\"id\":\"shot_1\",\"source_path\":\"C:\\\\captures\\\\a.png\"}]");
            Assert.False(ReportBuilder.ResolvePreStagedAttachments(nonEmptyToken, stagedAttachments: null, stagedError: null, out var batch1, out var err1));
            Assert.Null(batch1);
            Assert.StartsWith("REPORT_MEDIA_NOT_PRE_STAGED:", err1);

            // Empty attachments array [] -> zero-I/O Clear batch
            var emptyToken = new Newtonsoft.Json.Linq.JArray();
            Assert.True(ReportBuilder.ResolvePreStagedAttachments(emptyToken, stagedAttachments: null, stagedError: null, out var batch2, out var err2));
            Assert.Null(err2);
            Assert.NotNull(batch2);
            Assert.Equal(ReportAttachmentUpdateMode.Clear, batch2.UpdateMode);

            // Omitted / null -> null batch (Preserve)
            Assert.True(ReportBuilder.ResolvePreStagedAttachments(null, stagedAttachments: null, stagedError: null, out var batch3, out var err3));
            Assert.Null(err3);
            Assert.Null(batch3);

            // Pre-staging error propagates
            Assert.False(ReportBuilder.ResolvePreStagedAttachments(nonEmptyToken, stagedAttachments: null, stagedError: "INVALID_ARGUMENT: bad", out _, out var err4));
            Assert.Equal("INVALID_ARGUMENT: bad", err4);
        }

        // ---------------------------------------------------------------------
        // P1-04: Fail-closed ancestor junction check on write/stage/commit/delete
        // ---------------------------------------------------------------------

        [Fact]
        public void P1_04_EnsureSafeDirectoryHierarchy_and_write_commit_delete_reject_junction_ancestors()
        {
            if (!OperatingSystem.IsWindows()) return;

            var externalTarget = Path.Combine(_root, "external-victim");
            Directory.CreateDirectory(externalTarget);
            var preciousFile = Path.Combine(externalTarget, "keep.txt");
            File.WriteAllText(preciousFile, "precious");

            var victimSub = Path.Combine(externalTarget, "staging", "op-junc");
            Directory.CreateDirectory(victimSub);
            var victimStagedFile = Path.Combine(victimSub, "do-not-delete.txt");
            File.WriteAllText(victimStagedFile, "precious-staged");

            var mediaStore = new ReportMediaStore(_root);
            CreateJunctionOrFail(mediaStore.MediaRoot, externalTarget);
            try
            {
                var reportId = Guid.NewGuid().ToString("N");
                Assert.False(ReportMediaStore.IsSafeDirectoryChain(mediaStore.ReportMediaDirectory(reportId), _root));
                Assert.False(ReportMediaStore.IsSafeDirectoryChain(mediaStore.StagingDirectory("op-junc"), _root));
                Assert.Throws<IOException>(() => mediaStore.EnsureSafeDirectoryHierarchy(mediaStore.ReportMediaDirectory(reportId)));

                var pngPath = Path.Combine(CapturesDir, "p104.png");
                File.WriteAllBytes(pngPath, CreateSyntheticPng(64, 64));
                Assert.Throws<IOException>(() => mediaStore.StageFromCaptures("op-junc-write",
                    new[] { new ReportAttachmentInput { Id = "shot", SourcePath = pngPath } },
                    CapturesDir, FakeThumbEncoder));

                // CleanupStaged and DeleteReportArtifacts MUST NOT traverse through report-media junction to delete external files!
                mediaStore.CleanupStaged("op-junc");
                mediaStore.DeleteReportArtifacts(reportId);
                Assert.True(File.Exists(preciousFile));
                Assert.True(File.Exists(victimStagedFile));
            }
            finally
            {
                if (Directory.Exists(mediaStore.MediaRoot))
                    Directory.Delete(mediaStore.MediaRoot, recursive: false);
            }
        }
    }
}
