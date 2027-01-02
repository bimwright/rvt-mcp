using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    public class ToolsListSnapshotTests
    {
        private static readonly string GoldenPath = Path.Combine(
            Path.GetDirectoryName(typeof(ToolsListSnapshotTests).Assembly.Location)!,
            "..", "..", "..", "Golden", "tools-list.json");

        private static readonly string AdaptiveGoldenPath = Path.Combine(
            Path.GetDirectoryName(typeof(ToolsListSnapshotTests).Assembly.Location)!,
            "..", "..", "..", "Golden", "tools-list-adaptive-bake.json");

        private static readonly string StructuralGoldenPath = Path.Combine(
            Path.GetDirectoryName(typeof(ToolsListSnapshotTests).Assembly.Location)!,
            "..", "..", "..", "Golden", "tools-list-structural.json");

        private static readonly string PreviewChangesGoldenPath = Path.Combine(
            Path.GetDirectoryName(typeof(ToolsListSnapshotTests).Assembly.Location)!,
            "..", "..", "..", "Golden", "tools-list-preview-changes.json");

        [Fact]
        public void Tools_list_matches_golden_snapshot()
        {
            var captured = CaptureToolsList(AllToolsetsConfig(enableAdaptiveBake: false));

            SnapshotSerializer.VerifyGolden(GoldenPath, captured, "ToolsListSnapshot");
        }

        [Fact]
        public void Adaptive_bake_tools_list_matches_golden_snapshot()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                EnableAdaptiveBake = true,
                Toolsets = new System.Collections.Generic.List<string> { "all" }
            });

            SnapshotSerializer.VerifyGolden(AdaptiveGoldenPath, captured, "ToolsListSnapshot");
        }

        [Fact]
        public void Structural_toolset_matches_golden_snapshot()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                Toolsets = new System.Collections.Generic.List<string> { "structural" }
            });

            SnapshotSerializer.VerifyGolden(StructuralGoldenPath, captured, "ToolsListSnapshot");
        }

        // The experimental revit_preview_changes is listed only when the user turns it on.
        [Fact]
        public void All_toolsets_with_preview_changes_on_match_golden_snapshot()
        {
            var config = AllToolsetsConfig(enableAdaptiveBake: false);
            config.EnablePreviewChanges = true;

            SnapshotSerializer.VerifyGolden(PreviewChangesGoldenPath, CaptureToolsList(config), "ToolsListSnapshot");
        }

        // Q9 9.4 (owner decision 2026-12-13): the suggestion tools follow the toolbaker toolset, so
        // --toolsets all exposes them while adaptive bake (usage recording) stays off.
        [Fact]
        public void All_toolsets_expose_bake_suggestion_tools_while_adaptive_bake_is_off()
        {
            var captured = CaptureToolsList(AllToolsetsConfig(enableAdaptiveBake: false));

            Assert.Contains("\"name\": \"revit_list_bake_suggestions\"", captured);
            Assert.Contains("\"name\": \"revit_accept_bake_suggestion\"", captured);
            Assert.Contains("\"name\": \"revit_dismiss_bake_suggestion\"", captured);
        }

        [Fact]
        public void Default_toolsets_expose_send_code_without_adaptive_bake()
        {
            var captured = CaptureToolsList(new RvtMcpConfig());

            Assert.Contains("\"name\": \"revit_send_code_to_revit\"", captured);
            Assert.Contains("\"name\": \"revit_list_recent_models\"", captured);
            Assert.Contains("\"name\": \"revit_batch_execute\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_list_baked_tools\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_run_baked_tool\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_clash_detection\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_export_pdf\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_list_bake_suggestions\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_accept_bake_suggestion\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_dismiss_bake_suggestion\"", captured);

            var count = (int)Newtonsoft.Json.Linq.JObject.Parse(captured)["tool_count"]!;
            Assert.Contains("revit_get_report", captured);
            Assert.Contains("revit_get_report_activity", captured);
            Assert.Contains("revit_get_report_history", captured);
            Assert.Equal(69, count);
        }

        [Fact]
        public void Read_only_defaults_hide_send_code()
        {
            var captured = CaptureToolsList(new RvtMcpConfig { ReadOnly = true });
            Assert.DoesNotContain("\"name\": \"revit_send_code_to_revit\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_set_dialog_answers\"", captured);
            Assert.Contains("\"name\": \"revit_list_available_targets\"", captured);
        }

        [Fact]
        public void Send_code_has_an_independent_switch_from_toolbaker()
        {
            var captured = CaptureToolsList(new RvtMcpConfig { EnableToolbaker = false });
            Assert.Contains("\"name\": \"revit_send_code_to_revit\"", captured);
            Assert.Contains("\"name\": \"revit_batch_execute\"", captured);
        }

        [Fact]
        public void Approved_bulk_tools_expose_local_file_output_while_send_code_remains_automatic()
        {
            var expected = new[]
            {
                "revit_compute_room_finishes",
                "revit_export_room_data",
                "revit_get_material_takeoff",
                "revit_workflow_takeoff_report",
                "revit_batch_execute",
                "revit_export_shared_parameter_file",
                "revit_run_baked_tool",
                "revit_workflow_data_roundtrip"
            };
            var serverAssembly = typeof(RvtMcp.Server.ToolsetFilter).Assembly;
            var methods = serverAssembly.GetTypes()
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                .Select(method => new
                {
                    Method = method,
                    Tool = method.GetCustomAttribute<McpServerToolAttribute>(),
                    Description = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty
                })
                .Where(item => item.Tool != null)
                .ToArray();

            foreach (var name in expected)
            {
                var tool = Assert.Single(methods, item => item.Tool!.Name == name);
                var output = Assert.Single(tool.Method.GetParameters(), parameter => parameter.Name == "output");
                Assert.Equal(typeof(string), output.ParameterType);
                Assert.Equal("inline", output.DefaultValue);
                Assert.Contains("local same-machine", tool.Description, StringComparison.OrdinalIgnoreCase);
            }

            var sendCode = Assert.Single(methods, item => item.Tool!.Name == "revit_send_code_to_revit");
            Assert.DoesNotContain(sendCode.Method.GetParameters(), parameter => parameter.Name == "output");
            Assert.Contains("auto-spill", sendCode.Description, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Server_instructions_stay_under_2048_utf8_bytes()
        {
            var programType = typeof(RvtMcp.Server.ToolsetFilter).Assembly.GetType("RvtMcp.Server.Program")!;
            var field = programType.GetField("ServerInstructionsText",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(field);
            var text = (string)(field!.GetRawConstantValue() ?? field.GetValue(null)!);
            var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
            Assert.True(bytes <= 2048, $"ServerInstructionsText is {bytes} UTF-8 bytes (family cap 2048, INSTR-MAX-2KB).");
            Assert.DoesNotContain("revit_change prompt", text);
        }

        [Fact]
        public void Adaptive_bake_snapshot_exposes_exactly_three_suggestion_handlers()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                EnableAdaptiveBake = true,
                Toolsets = new System.Collections.Generic.List<string> { "all" }
            });

            Assert.Contains("\"name\": \"revit_list_bake_suggestions\"", captured);
            Assert.Contains("\"name\": \"revit_accept_bake_suggestion\"", captured);
            Assert.Contains("\"name\": \"revit_dismiss_bake_suggestion\"", captured);
            Assert.Equal(3, new[]
            {
                "\"name\": \"revit_list_bake_suggestions\"",
                "\"name\": \"revit_accept_bake_suggestion\"",
                "\"name\": \"revit_dismiss_bake_suggestion\""
            }.Count(captured.Contains));
            Assert.DoesNotContain("\"name\": \"revit_bake_tool\"", captured);
        }

        [Fact]
        public void Generated_tools_snapshot_does_not_include_removed_bake_tool()
        {
            var captured = CaptureToolsList(AllToolsetsConfig(enableAdaptiveBake: false));

            Assert.DoesNotContain("\"name\": \"revit_bake_tool\"", captured);
        }

        // SDK-TOOLS-SNAPSHOT (BW-MCP-UPGRADE-001): wire tools/list on SDK 2.4.0 preserves registration order
        // and exposes the exact same tool set as the golden snapshot.
        [Fact]
        public async Task Wire_tools_list_on_sdk_2_4_0_matches_registered_catalog_order_and_count()
        {
            var config = AllToolsetsConfig(enableAdaptiveBake: false);
            var enabled = ToolsetFilter.Resolve(config);
            var expectedOrder = Program.CreateRegisteredTools(enabled, config)
                .Select(t => t.ProtocolTool.Name)
                .ToArray();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var pipe = "rvt-sdk-tools-snapshot-" + Guid.NewGuid().ToString("N");
            using var input = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var output = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(input.WaitForConnectionAsync(cts.Token), output.ConnectAsync(cts.Token));

            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            var mcp = builder.Services
                .AddMcpServer(Program.ConfigureMcpServerOptions)
                .WithStreamServerTransport(input, input);
            Program.RegisterToolsets(mcp, enabled, config);
            using var host = builder.Build();
            await host.StartAsync(cts.Token);
            try
            {
                await using var client = await McpClient.CreateAsync(
                    new StreamClientTransport(output, output),
                    new McpClientOptions
                    {
                        ProtocolVersion = "2026-07-28",
                        ClientInfo = new Implementation { Name = "sdk-snapshot-test", Version = "1.0" }
                    },
                    cancellationToken: cts.Token);
                Assert.Equal("2026-07-28", client.NegotiatedProtocolVersion);

                var wireTools = await client.ListToolsAsync(cancellationToken: cts.Token);
                var wireNames = wireTools.Select(t => t.Name).ToArray();
                Assert.Equal(expectedOrder, wireNames);

                var golden = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(GoldenPath));
                var goldenNames = ((Newtonsoft.Json.Linq.JArray)golden["tools"]!)
                    .Select(t => t.Value<string>("name")!)
                    .OrderBy(n => n, StringComparer.Ordinal)
                    .ToArray();
                Assert.Equal(goldenNames, wireNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
            }
        }

        private static string CaptureToolsList(RvtMcpConfig config)
        {
            // ToolsetFilter is a public type in Server — gives a stable handle to the
            // Server assembly without forcing `Program` to become public.
            var serverAssembly = typeof(RvtMcp.Server.ToolsetFilter).Assembly;
            var programType = serverAssembly.GetType("RvtMcp.Server.Program")!;
            var resolveToolTypes = programType.GetMethod("ResolveRegisteredToolTypes", BindingFlags.NonPublic | BindingFlags.Static)!;
            var enabled = RvtMcp.Server.ToolsetFilter.Resolve(config);

            var toolClasses = ((Type[])resolveToolTypes.Invoke(null, new object[] { enabled, config })!)
                .OrderBy(t => t.Name, StringComparer.Ordinal)
                .ToArray();

            var tools = toolClasses
                .SelectMany(cls => cls.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                    .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null)
                    .Where(m => !config.ReadOnlyOrDefault || m.GetCustomAttribute<McpServerToolAttribute>()!.ReadOnly)
                    .Where(m => Program.IncludeExperimentalTool(m.GetCustomAttribute<McpServerToolAttribute>()!.Name, config)))
                .Select(ToToolMetadata)
                .ToArray();

            return SnapshotSerializer.Serialize(tools.Length, tools);
        }

        private static RvtMcpConfig AllToolsetsConfig(bool enableAdaptiveBake)
        {
            return new RvtMcpConfig
            {
                EnableAdaptiveBake = enableAdaptiveBake,
                Toolsets = new System.Collections.Generic.List<string> { "all" }
            };
        }

        private static object ToToolMetadata(MethodInfo method)
        {
            var toolAttr = method.GetCustomAttribute<McpServerToolAttribute>()!;
            var descAttr = method.GetCustomAttribute<DescriptionAttribute>();
            var description = descAttr?.Description ?? string.Empty;
            var name = toolAttr.Name ?? ToSnakeCase(method.Name);

            var parameters = method.GetParameters()
                .Select(p => new
                {
                    name = p.Name,
                    type = p.ParameterType.Name,
                    required = !p.HasDefaultValue,
                    description = p.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty
                })
                .ToArray();

            var metadata = Newtonsoft.Json.Linq.JObject.FromObject(new
            {
                name,
                description_hash = SnapshotSerializer.HashDescription(description),
                inputSchema = new
                {
                    type = "object",
                    properties = parameters.ToDictionary(p => p.name!, p => new { type = p.type, description = p.description }),
                    required = parameters.Where(p => p.required).Select(p => p.name).ToArray()
                }
            });
            var annotations = McpServerTool.Create(method, (object)null).ProtocolTool.Annotations;
            if (annotations != null) metadata["annotations"] = Newtonsoft.Json.Linq.JObject.Parse(
                System.Text.Json.JsonSerializer.Serialize(annotations, ModelContextProtocol.McpJsonUtilities.DefaultOptions));
            return metadata;
        }

        private static string ToSnakeCase(string pascal)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < pascal.Length; i++)
            {
                if (i > 0 && char.IsUpper(pascal[i])) sb.Append('_');
                sb.Append(char.ToLowerInvariant(pascal[i]));
            }
            return sb.ToString();
        }
    }
}
