using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    // Live sweep 2026-12-10: create tools named the new id duct_id, sheet_id, created_id, instance_id, ...
    // A successful result now also carries elementId; the tool's own key stays.
    public class CreatedElementIdTests
    {
        public static IEnumerable<object[]> ListedCommands() =>
            CreatedElementId.SourceKeys.Where(p => p.Key != "create_room_separator").Select(p => new object[] { p.Key, p.Value });

        [Theory]
        [MemberData(nameof(ListedCommands))]
        public void Result_gets_elementId_right_after_the_tool_key(string command, string key)
        {
            var data = new JObject { ["created"] = true, [key] = 42L, ["name"] = "x" };

            var result = (JObject)CreatedElementId.Apply(command, data);

            Assert.Equal(42L, result.Value<long>("elementId"));
            Assert.Equal(42L, result.Value<long>(key));
            var names = result.Properties().Select(p => p.Name).ToList();
            Assert.Equal(names.IndexOf(key) + 1, names.IndexOf("elementId"));
        }

        [Fact]
        public void A_list_of_created_ids_gets_elementIds()
        {
            var result = (JObject)CreatedElementId.Apply("create_room_separator",
                JObject.FromObject(new { created = true, separator_ids = new[] { 7L, 8L } }));

            Assert.Equal(new[] { 7L, 8L }, result["elementIds"]!.Values<long>());
            Assert.Equal(new[] { 7L, 8L }, result["separator_ids"]!.Values<long>());
        }

        [Fact]
        public void An_anonymous_result_object_is_converted()
        {
            var result = (JObject)CreatedElementId.Apply("create_duct", new { created = true, duct_id = 5L, shape = "Round" });

            Assert.Equal(5L, result.Value<long>("elementId"));
            Assert.Equal("Round", result.Value<string>("shape"));
        }

        [Fact]
        public void Data_without_a_created_id_is_returned_unchanged()
        {
            var nullId = new JObject { ["fitting_id"] = null };
            var missing = new JObject { ["created"] = false };
            var already = new JObject { ["sheet_id"] = 3L, ["elementId"] = 3L };
            var notListed = new { elementId = 9L };

            Assert.Same(nullId, CreatedElementId.Apply("create_mep_fitting", nullId));
            Assert.Null(nullId["elementId"]);
            Assert.Same(missing, CreatedElementId.Apply("create_material", missing));
            Assert.Same(already, CreatedElementId.Apply("create_sheet", already));
            Assert.Same(notListed, CreatedElementId.Apply("create_level", notListed));
            Assert.Null(CreatedElementId.Apply("create_duct", null));
            Assert.Equal("text", CreatedElementId.Apply("create_duct", "text"));
        }

        [Fact]
        public void Every_listed_command_is_the_wire_command_of_a_registered_tool()
        {
            var golden = JObject.Parse(File.ReadAllText(Path.Combine(TestsRoot(), "Golden", "server-tool-wrappers.json")));
            var wireCommands = new HashSet<string>(golden.Descendants().OfType<JProperty>()
                .Where(p => p.Name == "command" && p.Value.Type == JTokenType.String)
                .Select(p => (string)p.Value!));

            Assert.Empty(CreatedElementId.SourceKeys.Keys.Where(c => !wireCommands.Contains(c)));
        }

        private static string TestsRoot([CallerFilePath] string file = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
    }
}
