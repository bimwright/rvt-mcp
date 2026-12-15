using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using RvtMcp.Plugin;
using RvtMcp.Server;
using Xunit;
using Xunit.Abstractions;

namespace RvtMcp.Tests
{
    public class ToolSurfaceBudgetTests
    {
        private readonly ITestOutputHelper _output;
        public ToolSurfaceBudgetTests(ITestOutputHelper output) => _output = output;

        // Canonical descriptor benchmark: omit volatile health runtime identity, sort names,
        // retain descriptions, annotations and SDK-generated schemas. Bytes are not model tokens.
        internal static string SerializeSurface(RvtMcpConfig config)
        {
            var tools = Program.CreateRegisteredTools(ToolsetFilter.Resolve(config), config)
                .Select(tool => tool.ProtocolTool).OrderBy(tool => tool.Name, System.StringComparer.Ordinal).ToArray();
            foreach (var tool in tools) tool.Meta = null;
            return JsonSerializer.Serialize(new ListToolsResult
            {
                Tools = tools
            }, McpJsonUtilities.DefaultOptions);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void Full_surface_reports_protocol_bytes(bool all, bool readOnly)
        {
            var config = new RvtMcpConfig { ReadOnly = readOnly,
                Toolsets = all ? new List<string> { "all" } : null };
            var surface = SerializeSurface(config);
            var bytes = Encoding.UTF8.GetByteCount(surface);
            using var document = JsonDocument.Parse(surface);
            var count = document.RootElement.GetProperty("tools").GetArrayLength();
            _output.WriteLine($"descriptor all={all} readOnly={readOnly}: tools={count}; bytes={bytes}; runtime metadata excluded");
            Assert.True(bytes > 0);
        }

        [Fact]
        public void Full_instructions_fit_discovery_budget()
        {
            var text = (string)typeof(Program).GetField("ServerInstructionsText",
                BindingFlags.NonPublic | BindingFlags.Static).GetRawConstantValue();
            Assert.True(Encoding.UTF8.GetByteCount(text) <= 2048);
        }

        // INSTR-MOVE-TO-TOOL (BW-MCP-UPGRADE-001): Claude Code truncates a preloaded tool description at
        // 4,096 characters; every tool in every toolset (including adaptive bake), read-only or not, stays
        // within 4,096 characters and UTF-8 bytes, and every parameter description stays within 2,048 UTF-8 bytes.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Every_tool_description_fits_in_4096_characters(bool readOnly)
        {
            var config = new RvtMcpConfig
            {
                ReadOnly = readOnly,
                EnableAdaptiveBake = true,
                Toolsets = new List<string> { "all" }
            };
            var tools = Program.CreateRegisteredTools(ToolsetFilter.Resolve(config), config)
                .Select(tool => tool.ProtocolTool).ToList();
            Assert.True(tools.Count > 30, "expected the full tool catalog, found " + tools.Count);
            var tooLong = tools.Where(t => (t.Description ?? "").Length > 4096
                    || Encoding.UTF8.GetByteCount(t.Description ?? "") > 4096)
                .Select(t => $"{t.Name}={t.Description!.Length}ch/{Encoding.UTF8.GetByteCount(t.Description)}B").ToList();
            Assert.True(tooLong.Count == 0, "Descriptions over 4096 chars/UTF-8 bytes: " + string.Join(", ", tooLong));

            var tooLongParams = new List<string>();
            foreach (var tool in tools)
            {
                if (!tool.InputSchema.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var prop in props.EnumerateObject())
                {
                    if (!prop.Value.TryGetProperty("description", out var desc) || desc.ValueKind != JsonValueKind.String)
                        continue;
                    var bytes = Encoding.UTF8.GetByteCount(desc.GetString() ?? "");
                    if (bytes > 2048)
                        tooLongParams.Add($"{tool.Name}.{prop.Name}={bytes}B");
                }
            }
            Assert.True(tooLongParams.Count == 0, "Parameter descriptions over 2048 UTF-8 bytes: " + string.Join(", ", tooLongParams));
        }

        [Fact]
        public void Core_descriptions_fit_per_tool_budget()
        {
            var core = new[] { "revit_health", "revit_list_available_targets", "revit_switch_target",
                "revit_get_current_target", "revit_get_current_view_info", "revit_get_selected_elements",
                "revit_capture_view_image", "revit_list_recent_models", "revit_open_model",
                "revit_get_operation_status", "revit_send_code_to_revit" };
            var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
            foreach (var tool in Program.CreateRegisteredTools(ToolsetFilter.Resolve(config), config)
                .Where(tool => core.Contains(tool.ProtocolTool.Name)))
                Assert.True(tool.ProtocolTool.Description.Length <= 600, tool.ProtocolTool.Name);
        }

        // Eager (alwaysLoad) descriptor caps protect clients with shared customization budgets (e.g. Antigravity's
        // 20,000-token pool where oversized eager tools are evicted largest-first): <= 1,200 UTF-8 bytes per eager
        // tool (~400 tokens at 3 B/token) and <= 2,800 UTF-8 bytes total per server (~900 tokens for the 3 startup tools).
        internal const int MaxEagerToolBytes = 1200;
        internal const int MaxServerEagerBytes = 2800;

        private static int MeasureEagerDescriptorBytes(Tool tool)
        {
            var json = JsonSerializer.Serialize(new
            {
                name = tool.Name,
                description = tool.Description,
                inputSchema = tool.InputSchema
            }, McpJsonUtilities.DefaultOptions);
            return Encoding.UTF8.GetByteCount(json);
        }

        [Fact]
        public void Always_load_tools_each_fit_eager_descriptor_budget()
        {
            var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
            var eager = Program.CreateRegisteredTools(ToolsetFilter.Resolve(config), config)
                .Select(t => t.ProtocolTool)
                .Where(t => Program.AlwaysLoadToolNames.Contains(t.Name, System.StringComparer.Ordinal))
                .ToList();
            Assert.Equal(Program.AlwaysLoadToolNames.Length, eager.Count);

            var oversized = new List<string>();
            foreach (var tool in eager)
            {
                var bytes = MeasureEagerDescriptorBytes(tool);
                _output.WriteLine($"eager {tool.Name}: {bytes} B (desc {tool.Description?.Length ?? 0} ch)");
                if (bytes > MaxEagerToolBytes)
                    oversized.Add($"{tool.Name}={bytes}B (cap {MaxEagerToolBytes}B)");
            }
            Assert.True(oversized.Count == 0, "Eager tools over per-tool byte budget: " + string.Join(", ", oversized));
        }

        [Fact]
        public void Always_load_tools_total_fits_server_eager_budget()
        {
            var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
            var eager = Program.CreateRegisteredTools(ToolsetFilter.Resolve(config), config)
                .Select(t => t.ProtocolTool)
                .Where(t => Program.AlwaysLoadToolNames.Contains(t.Name, System.StringComparer.Ordinal))
                .ToList();
            Assert.Equal(Program.AlwaysLoadToolNames.Length, eager.Count);

            var totalBytes = eager.Sum(MeasureEagerDescriptorBytes);
            _output.WriteLine($"eager total ({eager.Count} tools): {totalBytes} B / {MaxServerEagerBytes} B");
            Assert.True(totalBytes <= MaxServerEagerBytes,
                $"Total eager tool descriptors = {totalBytes} UTF-8 bytes, cap is {MaxServerEagerBytes} bytes.");
        }
    }
}
