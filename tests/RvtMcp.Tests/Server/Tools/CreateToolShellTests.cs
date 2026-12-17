using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    [Collection("ServerStateConfig")]
    public class CreateToolShellTests
    {
        [Fact]
        public async Task Create_reference_plane_sends_origin_direction_normal_and_bubble_length()
        {
            var sent = await Capture.Send(() => CreateTools.CreateReferencePlane(
                "Plane_X0", 100, 200, 300, 0, 1, 0, 1, 0, 0, 3500));

            Assert.Equal("create_reference_plane", sent.Command);
            var json = sent.Json();
            Assert.Equal("Plane_X0", json.Value<string>("name"));
            Assert.Equal(100, json["origin"]!.Value<double>("x"));
            Assert.Equal(200, json["origin"]!.Value<double>("y"));
            Assert.Equal(300, json["origin"]!.Value<double>("z"));
            Assert.Equal(1, json["x_direction"]!.Value<double>("y"));
            Assert.Equal(1, json["normal"]!.Value<double>("x"));
            Assert.Equal(3500, json.Value<double>("bubble_length_mm"));
        }

        [Fact]
        public async Task Create_point_based_element_forwards_work_plane_and_rotation_fields()
        {
            var sent = await Capture.Send(() => CreateTools.CreatePointBasedElement(
                10, 0, 2000, 900, "", null, 36.0, 50, "", 0, 1, 0));

            Assert.Equal("create_point_based_element", sent.Command);
            var json = sent.Json();
            Assert.Equal(36.0, json.Value<double>("rotation_degrees"));
            Assert.Equal(50, json.Value<long>("reference_plane_id"));
            Assert.Equal(0, json["reference_direction"]!.Value<double>("x"));
            Assert.Equal(1, json["reference_direction"]!.Value<double>("y"));
            Assert.Equal(0, json["reference_direction"]!.Value<double>("z"));
        }

        [Fact]
        public async Task Create_point_based_element_rejects_partial_reference_direction()
        {
            var response = await CreateTools.CreatePointBasedElement(
                10, 0, 2000, 900, "", null, null, 50, "", 1, null, null);

            Assert.StartsWith("Error:", response);
            Assert.Contains("reference_direction_x", response);
        }
    }
}
