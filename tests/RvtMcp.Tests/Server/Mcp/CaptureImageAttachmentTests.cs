using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public sealed class CaptureImageAttachmentTests
    {
        private static CallToolResult Text(string path, bool error = false, string sha256 = null)
        {
            var obj = new JObject { ["view_id"] = 7, ["saved_path"] = path, ["pixel_size"] = 800 };
            if (sha256 != null) obj["sha256"] = sha256;
            return new CallToolResult
            {
                Content = new[] { new TextContentBlock { Text = obj.ToString() } },
                IsError = error
            };
        }

        private static string TempFile(string extension, int size)
        {
            var path = Path.Combine(Path.GetTempPath(), "rvt-capture-" + Guid.NewGuid().ToString("N") + extension);
            File.WriteAllBytes(path, Enumerable.Repeat((byte)0x89, size).ToArray());
            return path;
        }

        [Fact]
        public void Capture_result_carries_the_image_after_the_text()
        {
            var path = TempFile(".png", 2048);
            try
            {
                var result = RuntimeToolFilter.Apply(new CallToolRequestParams { Name = "revit_capture_view_image" }, Text(path), new RvtMcpConfig());

                Assert.Equal(2, result.Content.Count);
                Assert.Equal(path, JObject.Parse(((TextContentBlock)result.Content[0]).Text).Value<string>("saved_path"));
                var image = Assert.IsType<ImageContentBlock>(result.Content[1]);
                Assert.Equal("image/png", image.MimeType);
                Assert.Equal(File.ReadAllBytes(path), image.DecodedData.ToArray());
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Include_image_false_omits_image_block()
        {
            var path = TempFile(".png", 2048);
            try
            {
                var request = new CallToolRequestParams
                {
                    Name = "revit_capture_view_image",
                    Arguments = new Dictionary<string, JsonElement>
                    {
                        ["include_image"] = JsonSerializer.SerializeToElement(false)
                    }
                };
                var result = RuntimeToolFilter.Apply(request, Text(path), new RvtMcpConfig());

                var block = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
                var json = JObject.Parse(block.Text);
                Assert.Equal(path, json.Value<string>("saved_path"));
                Assert.Null(json["image"]);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Sha256_match_attaches_and_mismatch_refuses()
        {
            var path = TempFile(".png", 1024);
            try
            {
                var actualSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
                var ok = Text(path, sha256: actualSha);
                RuntimeToolFilter.AttachCaptureImage("capture_view_image", ok, 1024 * 1024);
                Assert.Equal(2, ok.Content.Count);
                Assert.IsType<ImageContentBlock>(ok.Content[1]);

                var bad = Text(path, sha256: new string('0', 64));
                RuntimeToolFilter.AttachCaptureImage("capture_view_image", bad, 1024 * 1024);
                var block = Assert.IsType<TextContentBlock>(Assert.Single(bad.Content));
                Assert.Contains("checksum mismatch", JObject.Parse(block.Text).Value<string>("image"));
            }
            finally { File.Delete(path); }
        }

        [Theory]
        [InlineData(@"\\attacker\share\shot.png")]
        [InlineData(@"C:\Windows\System32\drivers\etc\shot.png")]
        public void Path_outside_allowed_roots_is_refused(string badPath)
        {
            var result = Text(badPath);
            RuntimeToolFilter.AttachCaptureImage("capture_view_image", result, 1024 * 1024, captureRoots: Array.Empty<string>());

            var block = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
            Assert.Contains("outside allowed capture folders", JObject.Parse(block.Text).Value<string>("image"));
        }

        [Fact]
        public void Junction_inside_temp_is_refused()
        {
            if (!OperatingSystem.IsWindows()) return;
            var root = Path.Combine(Path.GetTempPath(), "rvt-capture-junc-" + Guid.NewGuid().ToString("N"));
            var targetDir = Path.Combine(root, "real");
            var linkDir = Path.Combine(root, "link");
            Directory.CreateDirectory(targetDir);
            var realFile = Path.Combine(targetDir, "shot.png");
            File.WriteAllBytes(realFile, Enumerable.Repeat((byte)0x89, 512).ToArray());
            try
            {
                using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkDir}\" \"{targetDir}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                proc?.WaitForExit(5000);
                if (!Directory.Exists(linkDir)) return;

                var linkedFile = Path.Combine(linkDir, "shot.png");
                var result = Text(linkedFile);
                RuntimeToolFilter.AttachCaptureImage("capture_view_image", result, 1024 * 1024, captureRoots: Array.Empty<string>());

                var block = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
                Assert.Contains("outside allowed capture folders", JObject.Parse(block.Text).Value<string>("image"));
            }
            finally
            {
                if (Directory.Exists(linkDir)) Directory.Delete(linkDir);
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void Empty_file_is_left_out_with_a_reason()
        {
            var path = TempFile(".png", 0);
            try
            {
                var result = Text(path);
                RuntimeToolFilter.AttachCaptureImage("capture_view_image", result, 1024 * 1024);

                var block = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
                Assert.Contains("empty", JObject.Parse(block.Text).Value<string>("image"));
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Image_over_the_cap_is_left_out_with_a_reason()
        {
            var path = TempFile(".jpg", 64 * 1024);
            try
            {
                var result = Text(path);
                RuntimeToolFilter.AttachCaptureImage("capture_view_image", result, 16 * 1024);

                var block = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
                Assert.StartsWith("Not attached:", JObject.Parse(block.Text).Value<string>("image"));
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Missing_file_is_reported_in_the_text()
        {
            var result = Text(Path.Combine(Path.GetTempPath(), "rvt-capture-missing-" + Guid.NewGuid().ToString("N") + ".png"));
            RuntimeToolFilter.AttachCaptureImage("capture_view_image", result, 1024 * 1024);

            var block = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
            Assert.StartsWith("Not attached:", JObject.Parse(block.Text).Value<string>("image"));
        }

        [Theory]
        [InlineData("capture_view_image", true)]
        [InlineData("get_current_view_info", false)]
        public void Failed_or_other_results_are_unchanged(string command, bool error)
        {
            var path = TempFile(".png", 256);
            try
            {
                var result = Text(path, error);
                var before = ((TextContentBlock)result.Content[0]).Text;
                RuntimeToolFilter.AttachCaptureImage(command, result, 1024 * 1024);

                Assert.Equal(before, Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            }
            finally { File.Delete(path); }
        }

        [Theory]
        [InlineData(1024 * 1024, new[] { "after", "diff", "before" })]
        [InlineData(16 * 1024, new[] { "after", "diff" })]
        public void A_preview_attaches_its_images_in_the_listed_order_while_they_fit(int limit, string[] expected)
        {
            var paths = new[] { "before", "after", "diff" }.ToDictionary(name => name, _ => TempFile(".png", 5000));
            try
            {
                var data = new JObject { ["images"] = new JObject(paths.Select(p => new JProperty(p.Key, new JObject { ["saved_path"] = p.Value }))) };
                var result = new CallToolResult { Content = new List<ContentBlock> { new TextContentBlock { Text = data.ToString() } } };
                RuntimeToolFilter.AttachCaptureImage("preview_changes", result, limit);

                Assert.Equal(expected.Length, result.Content.OfType<ImageContentBlock>().Count());
                var json = JObject.Parse(((TextContentBlock)result.Content[0]).Text);
                Assert.Equal(expected, json["inline_images"].Values<string>());
                Assert.Equal(expected.Contains("before"), json["images"]["before"]["image"] == null);
            }
            finally { foreach (var path in paths.Values) File.Delete(path); }
        }
    }
}
