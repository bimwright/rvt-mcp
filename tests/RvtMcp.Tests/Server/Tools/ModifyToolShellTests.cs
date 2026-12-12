using System.Threading.Tasks;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    public class ModifyToolShellTests
    {
        [Fact]
        public async Task Set_wall_top_sends_ids_level_and_offset()
        {
            var sent = await Capture.Send(() => ModifyTools.SetWallTop(new long[] { 11, 12 }, "Roof", 150));

            Assert.Equal("set_wall_top", sent.Command);
            var json = sent.Json();
            Assert.Equal(12, json["wall_ids"].Value<long>(1));
            Assert.Equal("Roof", json.Value<string>("top_level"));
            Assert.Equal(150, json.Value<double>("top_offset"));
        }

        [Fact]
        public async Task Preview_changes_sends_the_parsed_batch_list()
        {
            const string commands = "[{\"command\":\"move_elements\",\"params\":{\"elementIds\":[7],\"dx_mm\":500,\"dy_mm\":0,\"dz_mm\":0}}]";
            var sent = await Capture.Send(() => ModifyTools.PreviewChanges(commands, 42, 800, "view", include_image: false));

            Assert.Equal("preview_changes", sent.Command);
            var json = sent.Json();
            Assert.Equal("move_elements", json["commands"][0].Value<string>("command"));
            Assert.Equal(7, json["commands"][0]["params"]["elementIds"].Value<long>(0));
            Assert.Equal(42, json.Value<long>("view_id"));
            Assert.Equal(800, json.Value<int>("pixel_size"));
            Assert.Equal("view", json.Value<string>("frame"));
            Assert.Null(json["include_image"]);
        }

        [Fact]
        public async Task Preview_changes_refuses_other_commands_before_revit()
        {
            var result = await ModifyTools.PreviewChanges("[{\"command\":\"delete_element\",\"params\":{\"elementIds\":[7]}}]");
            Assert.StartsWith("Error:", result);
            Assert.Contains("cannot be previewed", result);
        }
    }
}
