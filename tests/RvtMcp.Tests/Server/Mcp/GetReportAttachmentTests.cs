using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Reports.Activity;
using RvtMcp.Plugin.Reports.Binding;
using RvtMcp.Plugin.Reports.Changes;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;
using RvtMcp.Server;
using RvtMcp.Tests.Shared.Reports;
using Xunit;

namespace RvtMcp.Tests.Server.Mcp
{
    /// <summary>
    /// End-to-end server tool + RuntimeToolFilter.AttachReportImage coverage for
    /// revit_get_report (BW-REPORT-002 RV-MCP, RV-SEC-04, FC-RSP-05).
    /// </summary>
    [Collection("ServerStateConfig")]
    public sealed class GetReportAttachmentTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-get-report-tests-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousOverride = ReportTools.DataRootOverrideForTests;
        private string ReportsDir => Path.Combine(_root, "reports");
        private string CapturesDir => Path.Combine(_root, "captures");

        public GetReportAttachmentTests()
        {
            Directory.CreateDirectory(ReportsDir);
            Directory.CreateDirectory(CapturesDir);
            ReportTools.DataRootOverrideForTests = _root;
        }

        public void Dispose()
        {
            ReportTools.DataRootOverrideForTests = _previousOverride;
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        private (string ReportId, byte[] FullBytes, byte[] ThumbBytes, string FullPath, string ThumbPath) SeedReportWithAttachment(
            string taskId = "job-1",
            string attachmentId = "plan_after",
            int extraFullBytes = 512,
            byte salt = 0x55)
        {
            var store = new ReportStore(ReportsDir);
            var mediaStore = new ReportMediaStore(_root);
            var fullBytes = ReportMediaTests.CreateSyntheticPng(800, 600, extraTrailingBytes: extraFullBytes, salt: salt);
            var capturePath = Path.Combine(CapturesDir, attachmentId + ".png");
            File.WriteAllBytes(capturePath, fullBytes);

            var stage = mediaStore.StageFromCaptures("op-" + Guid.NewGuid().ToString("N").Substring(0, 8),
                new[]
                {
                    new ReportAttachmentInput
                    {
                        Id = attachmentId,
                        SourcePath = capturePath,
                        Kind = "2d",
                        Caption = "Level 1 plan",
                        ViewName = "Level 1"
                    }
                },
                CapturesDir,
                ReportMediaTests.FakeThumbEncoder);

            var sessionId = Guid.NewGuid().ToString("N");
            var saved = ReportBuilder.BuildAndSave(taskId, "completed", "Visual report",
                $"See ![Level 1 plan](attachment:{attachmentId})",
                resolver: null, source: new ReportSource { ClientSession = sessionId },
                buffer: new ReportChangeBuffer(), store: store,
                scope: new ReportSubmissionScope { Session = sessionId },
                stagedMedia: stage, mediaStore: mediaStore);

            var att = Assert.Single(saved.Report.Attachments);
            var fullPath = mediaStore.ResolveAttachmentFile(saved.Saved.ReportId, att, thumbnail: false).Path;
            var thumbPath = mediaStore.ResolveAttachmentFile(saved.Saved.ReportId, att, thumbnail: true).Path;
            return (saved.Saved.ReportId, fullBytes, File.ReadAllBytes(thumbPath), fullPath, thumbPath);
        }

        private static CallToolRequestParams GetReportRequest(string reportId, string attachmentId, string variant = "full", bool? includeImage = null)
        {
            var args = new Dictionary<string, JsonElement>
            {
                ["report_id"] = JsonSerializer.SerializeToElement(reportId),
                ["attachment_id"] = JsonSerializer.SerializeToElement(attachmentId),
                ["variant"] = JsonSerializer.SerializeToElement(variant)
            };
            if (includeImage.HasValue)
                args["include_image"] = JsonSerializer.SerializeToElement(includeImage.Value);
            return new CallToolRequestParams { Name = "revit_get_report", Arguments = args };
        }

        private static CallToolResult AsTextResult(string text) => new CallToolResult
        {
            Content = new[] { new TextContentBlock { Text = text } }
        };

        [Fact]
        public void GetReport_lists_reports_reads_one_report_and_excludes_imported()
        {
            var (id1, _, _, _, _) = SeedReportWithAttachment(taskId: "t1", attachmentId: "a1", salt: 0x11);
            System.Threading.Thread.Sleep(20);
            var (id2, _, _, _, _) = SeedReportWithAttachment(taskId: "t2", attachmentId: "a2", salt: 0x22);

            var store = new ReportStore(ReportsDir);
            var imported = store.SaveImported(new AgentReport
            {
                TaskId = "imp",
                Outcome = "completed",
                Summary = "Shared",
                CreatedUtc = "2027-01-02T00:00:00.0000000Z",
                Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = Guid.NewGuid().ToString("N") }
            });

            // Page 1 (limit 1) returns newest first (id2) with next_offset=1
            var page1 = JObject.Parse(ReportTools.GetReport(offset: 0, limit: 1));
            Assert.Equal(2, page1.Value<int>("total"));
            Assert.Equal(1, page1.Value<int>("next_offset"));
            Assert.Equal(id2, Assert.Single(page1["reports"]).Value<string>("report_id"));

            // Page 2 returns id1 with next_offset=null
            var page2 = JObject.Parse(ReportTools.GetReport(offset: 1, limit: 1));
            Assert.Equal(JTokenType.Null, page2["next_offset"].Type);
            Assert.Equal(id1, Assert.Single(page2["reports"]).Value<string>("report_id"));

            // Read one report returns body + attachment manifest
            var single = JObject.Parse(ReportTools.GetReport(report_id: id1));
            Assert.Equal(id1, single.Value<string>("report_id"));
            Assert.Contains("attachment:#0", single.Value<string>("body"));
            var att = Assert.Single(single["attachments"]);
            Assert.Equal("a1", att.Value<string>("id"));
            Assert.Equal("available", att.Value<string>("status"));
            Assert.True(att.Value<bool>("thumbnail_available"));

            // Imported report is refused with REPORT_NOT_FOUND
            var err = ReportTools.GetReport(report_id: imported.ReportId);
            Assert.StartsWith("Error:", err);
            Assert.Contains("REPORT_NOT_FOUND", err);
        }

        [Theory]
        [InlineData("not-hex", 0, 20, null, "full")]
        [InlineData(null, -1, 20, null, "full")]
        [InlineData(null, 0, 0, null, "full")]
        [InlineData(null, 0, 51, null, "full")]
        [InlineData(null, 0, 20, "plan_1", "full")]
        [InlineData("0123456789abcdef0123456789abcdef", 0, 20, "CON", "full")]
        [InlineData("0123456789abcdef0123456789abcdef", 0, 20, "plan_1", "webp")]
        public void GetReport_rejects_invalid_arguments_cleanly(string reportId, int offset, int limit, string attachmentId, string variant)
        {
            var result = ReportTools.GetReport(reportId, offset, limit, attachmentId, variant);
            Assert.StartsWith("Error:", result);
            Assert.Contains("INVALID_ARGUMENT", result);
        }

        // RV-MCP: AttachReportImage attaches 1 verified ImageContentBlock for variant="full" when within budget.
        [Fact]
        public void AttachReportImage_attaches_verified_full_image_within_response_cap()
        {
            var (reportId, fullBytes, _, _, _) = SeedReportWithAttachment(extraFullBytes: 1024);

            var rawText = ReportTools.GetReport(report_id: reportId, attachment_id: "plan_after", variant: "full", include_image: true);
            var result = RuntimeToolFilter.Apply(
                GetReportRequest(reportId, "plan_after", "full", includeImage: true),
                AsTextResult(rawText),
                new RvtMcpConfig());

            Assert.NotEqual(true, result.IsError);
            Assert.Equal(2, result.Content.Count);
            var json = JObject.Parse(((TextContentBlock)result.Content[0]).Text);
            Assert.True(json["image_delivery"].Value<bool>("attached"));
            Assert.Equal("full", json["image_delivery"].Value<string>("variant"));
            Assert.Equal(fullBytes.Length, json["image_delivery"].Value<int>("byte_size"));
            Assert.Equal(ReportMediaStore.ComputeSha256Hex(fullBytes), json["image_delivery"].Value<string>("sha256"));

            var image = Assert.IsType<ImageContentBlock>(result.Content[1]);
            Assert.Equal("image/png", image.MimeType);
            Assert.Equal(fullBytes, image.DecodedData.ToArray());
        }

        // RV-MCP: oversized full image omits ImageContentBlock without failing, reports exceeds_response_cap + thumbnail_available,
        // and re-querying with variant="thumbnail" succeeds with an inline JPEG ImageContentBlock.
        [Fact]
        public void AttachReportImage_falls_back_cleanly_from_oversized_full_to_thumbnail_variant()
        {
            // Full image ~24 KiB exceeds a tight 16 KiB transport cap; thumbnail (~200 B) fits easily.
            var (reportId, fullBytes, thumbBytes, fullPath, _) = SeedReportWithAttachment(extraFullBytes: 24 * 1024);
            var tightConfig = new RvtMcpConfig
            {
                EnableResponseGuard = false,
                MaxResponseBytes = 16 * 1024
            };

            var fullText = ReportTools.GetReport(report_id: reportId, attachment_id: "plan_after", variant: "full");
            var fullResult = RuntimeToolFilter.Apply(
                GetReportRequest(reportId, "plan_after", "full"),
                AsTextResult(fullText),
                tightConfig);

            Assert.NotEqual(true, fullResult.IsError);
            var textOnly = Assert.IsType<TextContentBlock>(Assert.Single(fullResult.Content));
            var fullJson = JObject.Parse(textOnly.Text);
            var delivery = (JObject)fullJson["image_delivery"];
            Assert.False(delivery.Value<bool>("attached"));
            Assert.Equal("exceeds_response_cap", delivery.Value<string>("reason"));
            Assert.Equal(fullBytes.Length, delivery.Value<int>("byte_size"));
            Assert.True(delivery.Value<int>("max_inline_bytes") > 0);
            Assert.Equal(fullPath, delivery.Value<string>("saved_path"));
            Assert.True(delivery.Value<bool>("thumbnail_available"));

            // Re-query with variant="thumbnail" under the exact same tight cap -> attaches JPEG thumbnail!
            var thumbText = ReportTools.GetReport(report_id: reportId, attachment_id: "plan_after", variant: "thumbnail");
            var thumbResult = RuntimeToolFilter.Apply(
                GetReportRequest(reportId, "plan_after", "thumbnail"),
                AsTextResult(thumbText),
                tightConfig);

            Assert.NotEqual(true, thumbResult.IsError);
            Assert.Equal(2, thumbResult.Content.Count);
            var thumbJson = JObject.Parse(((TextContentBlock)thumbResult.Content[0]).Text);
            Assert.True(thumbJson["image_delivery"].Value<bool>("attached"));
            Assert.Equal("thumbnail", thumbJson["image_delivery"].Value<string>("variant"));
            var thumbImage = Assert.IsType<ImageContentBlock>(thumbResult.Content[1]);
            Assert.Equal("image/jpeg", thumbImage.MimeType);
            Assert.Equal(thumbBytes, thumbImage.DecodedData.ToArray());
        }

        [Fact]
        public void AttachReportImage_omits_image_when_include_image_is_false()
        {
            var (reportId, _, _, _, _) = SeedReportWithAttachment();
            var rawText = ReportTools.GetReport(report_id: reportId, attachment_id: "plan_after", variant: "full", include_image: false);
            var result = RuntimeToolFilter.Apply(
                GetReportRequest(reportId, "plan_after", "full", includeImage: false),
                AsTextResult(rawText),
                new RvtMcpConfig());

            Assert.NotEqual(true, result.IsError);
            var block = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
            Assert.Null(JObject.Parse(block.Text)["image_delivery"]);
        }

        [Fact]
        public void AttachReportImage_rejects_sha256_tamper_and_pruned_or_missing_files_cleanly()
        {
            var (reportId, _, _, fullPath, _) = SeedReportWithAttachment();

            // Tamper with the stored file bytes -> sha256_mismatch, no ImageContentBlock.
            var tampered = ReportMediaTests.CreateSyntheticPng(800, 600, extraTrailingBytes: 512, salt: 0xEE);
            File.WriteAllBytes(fullPath, tampered);

            var rawTampered = ReportTools.GetReport(report_id: reportId, attachment_id: "plan_after", variant: "full");
            var tamperedResult = RuntimeToolFilter.Apply(
                GetReportRequest(reportId, "plan_after", "full"),
                AsTextResult(rawTampered),
                new RvtMcpConfig());

            Assert.NotEqual(true, tamperedResult.IsError);
            var block = Assert.IsType<TextContentBlock>(Assert.Single(tamperedResult.Content));
            var json = JObject.Parse(block.Text);
            Assert.False(json["image_delivery"].Value<bool>("attached"));
            Assert.Equal("sha256_mismatch", json["image_delivery"].Value<string>("reason"));

            // Delete the entire media dir -> status="pruned" -> image_delivery.reason="pruned".
            Directory.Delete(Path.GetDirectoryName(fullPath), recursive: true);
            var rawPruned = ReportTools.GetReport(report_id: reportId, attachment_id: "plan_after", variant: "full");
            var prunedResult = RuntimeToolFilter.Apply(
                GetReportRequest(reportId, "plan_after", "full"),
                AsTextResult(rawPruned),
                new RvtMcpConfig());

            Assert.NotEqual(true, prunedResult.IsError);
            var prunedJson = JObject.Parse(Assert.IsType<TextContentBlock>(Assert.Single(prunedResult.Content)).Text);
            Assert.Equal("pruned", prunedJson.Value<string>("status"));
            Assert.False(prunedJson["image_delivery"].Value<bool>("attached"));
            Assert.Equal("pruned", prunedJson["image_delivery"].Value<string>("reason"));
        }

        [Fact]
        public void AttachReportImage_rejects_paths_outside_report_media_and_junctions()
        {
            var outsidePath = Path.Combine(CapturesDir, "outside.png");
            var png = ReportMediaTests.CreateSyntheticPng(64, 64);
            File.WriteAllBytes(outsidePath, png);
            var sha = ReportMediaStore.ComputeSha256Hex(png);

            var payload = new JObject
            {
                ["report_id"] = Guid.NewGuid().ToString("N"),
                ["attachment_id"] = "plan_after",
                ["variant"] = "full",
                ["status"] = "available",
                ["mime_type"] = "image/png",
                ["byte_size"] = png.Length,
                ["sha256"] = sha,
                ["expected_sha256"] = sha,
                ["saved_path"] = outsidePath,
                ["thumbnail_available"] = false
            };

            var outsideResult = AsTextResult(payload.ToString(Newtonsoft.Json.Formatting.None));
            RuntimeToolFilter.AttachReportImage("get_report", outsideResult, 1024 * 1024, includeImage: true, dataRootOverride: _root);
            var outsideJson = JObject.Parse(Assert.IsType<TextContentBlock>(Assert.Single(outsideResult.Content)).Text);
            Assert.False(outsideJson["image_delivery"].Value<bool>("attached"));
            Assert.Equal("outside_root", outsideJson["image_delivery"].Value<string>("reason"));

            if (!OperatingSystem.IsWindows()) return;
            var mediaStore = new ReportMediaStore(_root);
            Directory.CreateDirectory(mediaStore.MediaRoot);
            var juncDir = Path.Combine(mediaStore.MediaRoot, "junc");
            ReportMediaTests.CreateJunctionOrFail(juncDir, CapturesDir);
            try
            {
                payload["saved_path"] = Path.Combine(juncDir, "outside.png");
                var juncResult = AsTextResult(payload.ToString(Newtonsoft.Json.Formatting.None));
                RuntimeToolFilter.AttachReportImage("get_report", juncResult, 1024 * 1024, includeImage: true, dataRootOverride: _root);
                var juncJson = JObject.Parse(Assert.IsType<TextContentBlock>(Assert.Single(juncResult.Content)).Text);
                Assert.False(juncJson["image_delivery"].Value<bool>("attached"));
                var reason = juncJson["image_delivery"].Value<string>("reason");
                Assert.True(reason == "reparse_point" || reason == "outside_root", "Unexpected reason: " + reason);
            }
            finally
            {
                if (Directory.Exists(juncDir)) Directory.Delete(juncDir);
            }
        }

        [Fact]
        public void ReportActivityLog_and_lookup_accept_lightbox_opened_and_lightbox_closed()
        {
            Assert.True(ReportActivityLog.IsKnownAction("lightbox_opened"));
            Assert.True(ReportActivityLog.IsKnownAction("lightbox_closed"));

            var reportId = Guid.NewGuid().ToString("N");
            var now = DateTimeOffset.UtcNow;
            ReportActivityLog.WriteDirect(_root, new JObject
            {
                ["action"] = "lightbox_opened",
                ["report_id"] = reportId,
                ["attachment_id"] = "plan_after"
            }, revitYear: "2026", now: now.AddSeconds(-5));
            ReportActivityLog.WriteDirect(_root, new JObject
            {
                ["action"] = "lightbox_closed",
                ["report_id"] = reportId,
                ["attachment_id"] = "plan_after"
            }, revitYear: "2026", now: now);

            var lookup = new ReportActivityLookup(_root);
            var opened = lookup.Read(reportId: reportId, action: "lightbox_opened");
            Assert.Equal(1, opened.Value<int>("count"));
            Assert.Equal("plan_after", opened["events"][0].Value<string>("attachment_id"));

            var closed = lookup.Read(reportId: reportId, action: "lightbox_closed");
            Assert.Equal(1, closed.Value<int>("count"));
        }

        // P2-04: variant="thumbnail" returns actual thumbnail width/height (not full image width/height),
        // including JPEG header fallback when older saved report JSON omits thumb_width/thumb_height.
        [Fact]
        public void P2_04_GetReport_thumbnail_variant_returns_thumbnail_dimensions_with_legacy_header_fallback()
        {
            var store = new ReportStore(ReportsDir);
            var mediaStore = new ReportMediaStore(_root);
            var fullBytes = ReportMediaTests.CreateSyntheticPng(1024, 768, extraTrailingBytes: 256, salt: 0x42);
            var capturePath = Path.Combine(CapturesDir, "plan_hd.png");
            File.WriteAllBytes(capturePath, fullBytes);

            static ThumbnailEncoded Encode320x240(byte[] _)
            {
                var thumbBytes = ReportMediaTests.CreateSyntheticJpeg(320, 240, extraAppBytes: 32, salt: 0x42);
                return new ThumbnailEncoded
                {
                    Bytes = thumbBytes,
                    Sha256 = ReportMediaStore.ComputeSha256Hex(thumbBytes),
                    Width = 320,
                    Height = 240
                };
            }

            var stage = mediaStore.StageFromCaptures("op-p204",
                new[] { new ReportAttachmentInput { Id = "plan_hd", SourcePath = capturePath, Kind = "2d" } },
                CapturesDir, Encode320x240);
            var sessionId = Guid.NewGuid().ToString("N");
            var saved = ReportBuilder.BuildAndSave("task-p204", "completed", "HD plan", "![Plan](attachment:plan_hd)",
                resolver: null, source: new ReportSource { ClientSession = sessionId },
                buffer: new ReportChangeBuffer(), store: store,
                scope: new ReportSubmissionScope { Session = sessionId },
                stagedMedia: stage, mediaStore: mediaStore);
            var reportId = saved.Saved.ReportId;

            // 1. Saved metadata carries thumb_width/thumb_height
            var persistedAtt = Assert.Single(store.LoadById(reportId).Attachments);
            Assert.Equal(320, persistedAtt.ThumbWidth);
            Assert.Equal(240, persistedAtt.ThumbHeight);

            // 2. variant="full" returns 1024x768; variant="thumbnail" returns 320x240
            var fullJson = JObject.Parse(ReportTools.GetReport(report_id: reportId, attachment_id: "plan_hd", variant: "full"));
            Assert.Equal(1024, fullJson.Value<int>("width"));
            Assert.Equal(768, fullJson.Value<int>("height"));

            var thumbJson = JObject.Parse(ReportTools.GetReport(report_id: reportId, attachment_id: "plan_hd", variant: "thumbnail"));
            Assert.Equal(320, thumbJson.Value<int>("width"));
            Assert.Equal(240, thumbJson.Value<int>("height"));

            // 3. Strip thumb_width/thumb_height from JSON on disk (simulating an older saved report) ->
            // ReportLookup.ReadAttachment falls back to JPEG header inspection and STILL returns 320x240!
            var jsonPath = Directory.GetFiles(ReportsDir, "*-" + reportId + ".json").Single();
            var rawDoc = JObject.Parse(File.ReadAllText(jsonPath));
            var attObj = (JObject)rawDoc["attachments"][0];
            attObj.Remove("thumb_width");
            attObj.Remove("thumb_height");
            File.WriteAllText(jsonPath, rawDoc.ToString(Newtonsoft.Json.Formatting.None));

            var legacyThumbJson = JObject.Parse(ReportTools.GetReport(report_id: reportId, attachment_id: "plan_hd", variant: "thumbnail"));
            Assert.Equal(320, legacyThumbJson.Value<int>("width"));
            Assert.Equal(240, legacyThumbJson.Value<int>("height"));

            // 4. Delete media dir -> legacy JSON without thumb_width/thumb_height returns null width/height instead of lying with 1024x768!
            Directory.Delete(mediaStore.ReportMediaDirectory(reportId), recursive: true);
            var prunedThumbJson = JObject.Parse(ReportTools.GetReport(report_id: reportId, attachment_id: "plan_hd", variant: "thumbnail"));
            Assert.Equal("pruned", prunedThumbJson.Value<string>("status"));
            Assert.Equal(JTokenType.Null, prunedThumbJson["width"].Type);
            Assert.Equal(JTokenType.Null, prunedThumbJson["height"].Type);
        }
    }
}
