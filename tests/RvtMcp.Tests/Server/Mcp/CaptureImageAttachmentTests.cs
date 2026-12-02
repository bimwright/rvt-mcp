using System;
using System.IO;
using System.Linq;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public sealed class CaptureImageAttachmentTests
    {
        private static CallToolResult Text(string path, bool error = false) => new CallToolResult
        {
            Content = new[] { new TextContentBlock { Text = new JObject { ["view_id"] = 7, ["saved_path"] = path, ["pixel_size"] = 800 }.ToString() } },
            IsError = error
        };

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
    }
}
