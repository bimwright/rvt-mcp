using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Handlers;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    [Collection("ServerStateConfig")]
    public sealed class BatchStepBindingCapabilityTests
    {
        [Fact]
        public async Task Old_addin_without_batch_step_binding_v1_rejects_interpolation_in_batch_execute_with_zero_wire_writes()
        {
            using var wire = new ReportTestWire(agentReports: true, batchStepBinding: false);
            var result = await wire.Send("batch_execute", new
            {
                commands = new object[]
                {
                    new { command = "create_grid", @params = new { startX = 0, startY = 0, endX = 5000, endY = 0 } },
                    new { command = "create_text_note", @params = new { text = "Grid ${step[0].elementId}" } }
                }
            });

            Assert.False(result.Value<bool>("success"));
            Assert.StartsWith("PAIRING_REQUIRED:", result.Value<string>("error"));
            Assert.Equal("not_started", result["_operation"]!.Value<string>("outcome"));
            Assert.Empty(wire.Requests);
            Assert.False(ToolGateway.ConnectedSupportsBatchStepBinding);
        }

        [Fact]
        public async Task Old_addin_without_batch_step_binding_v1_rejects_whole_token_in_batch_execute_with_zero_wire_writes()
        {
            using var wire = new ReportTestWire(agentReports: true, batchStepBinding: false);
            var result = await wire.Send("batch_execute", new
            {
                commands = new object[]
                {
                    new { command = "create_level", @params = new { elevation = 3000 } },
                    new { command = "set_wall_top", @params = new { wall_ids = new object[] { "$step[0].elementId" }, top_level = "Level 2" } }
                }
            });

            Assert.False(result.Value<bool>("success"));
            Assert.StartsWith("PAIRING_REQUIRED:", result.Value<string>("error"));
            Assert.Equal("not_started", result["_operation"]!.Value<string>("outcome"));
            Assert.Empty(wire.Requests);
        }

        [Fact]
        public async Task Old_addin_without_batch_step_binding_v1_rejects_preview_changes_with_step_binding_and_zero_wire_writes()
        {
            using var wire = new ReportTestWire(agentReports: true, batchStepBinding: false);
            var result = await wire.Send("preview_changes", new
            {
                commands = new object[]
                {
                    new { command = "move_elements", @params = new { elementIds = new object[] { "$step[0].elementId" }, dx_mm = 100, dy_mm = 0, dz_mm = 0 } }
                }
            });

            Assert.False(result.Value<bool>("success"));
            Assert.StartsWith("PAIRING_REQUIRED:", result.Value<string>("error"));
            Assert.Equal("not_started", result["_operation"]!.Value<string>("outcome"));
            Assert.Empty(wire.Requests);
        }

        [Fact]
        public async Task Old_addin_without_batch_step_binding_v1_still_allows_plain_batch_execute()
        {
            using var wire = new ReportTestWire(agentReports: true, batchStepBinding: false);
            var result = await wire.Send("batch_execute", new
            {
                commands = new object[]
                {
                    new { command = "create_level", @params = new { elevation = 3000 } },
                    new { command = "create_grid", @params = new { startX = 0, startY = 0, endX = 5000, endY = 0 } }
                }
            });

            Assert.True(result.Value<bool>("ok"));
            Assert.Equal("batch_execute", Assert.Single(wire.Requests).Value<string>("command"));
        }

        [Fact]
        public async Task Capable_addin_with_batch_step_binding_v1_accepts_batch_execute_and_preview_changes_bindings()
        {
            using var wire = new ReportTestWire(agentReports: true, batchStepBinding: true);

            var batchResult = await wire.Send("batch_execute", new
            {
                commands = new object[]
                {
                    new { command = "create_level", @params = new { elevation = 3000 } },
                    new { command = "create_text_note", @params = new { levelId = "$step[0].elementId", text = "Grid ${step[0].elementId}" } }
                }
            });
            Assert.True(batchResult.Value<bool>("ok"));
            Assert.True(ToolGateway.ConnectedSupportsBatchStepBinding);

            var previewResult = await wire.Send("preview_changes", new
            {
                commands = new object[]
                {
                    new { command = "move_elements", @params = new { elementIds = new object[] { "$step[0].elementId" }, dx_mm = 100, dy_mm = 0, dz_mm = 0 } }
                }
            });
            Assert.True(previewResult.Value<bool>("ok"));
            Assert.Equal(2, wire.Requests.Count);
        }

        [Fact]
        public void ContainsBinding_detects_markers_ignores_plain_values_and_fails_closed_above_max_depth()
        {
            Assert.False(BatchStepBinding.ContainsBinding(null));
            Assert.False(BatchStepBinding.ContainsBinding(JValue.CreateNull()));
            Assert.False(BatchStepBinding.ContainsBinding(new JObject { ["text"] = "plain $100 value" }));
            // Property names containing binding markers do not trigger binding detection; only string values do.
            Assert.False(BatchStepBinding.ContainsBinding(new JObject { ["$step[0].id"] = "plain", ["${step[0].id}"] = 123 }));
            Assert.True(BatchStepBinding.ContainsBinding(new JObject { ["id"] = "$step[0].elementId" }));
            Assert.True(BatchStepBinding.ContainsBinding(new JArray(new JObject { ["nested"] = new JArray("Grid ${step[0].elementId}") })));

            // Depth > MaxDepth fails closed (returns true) even without binding markers.
            JToken deep = new JValue("plain");
            for (var i = 0; i <= BatchStepBinding.MaxDepth + 1; i++)
                deep = new JObject { ["n"] = deep };
            Assert.True(BatchStepBinding.ContainsBinding(deep));
        }

        [Fact]
        public void RequiresBatchStepBindingCapability_only_applies_to_batch_execute_and_preview_changes()
        {
            var withBinding = new JObject
            {
                ["commands"] = new JArray(new JObject
                {
                    ["command"] = "create_text_note",
                    ["params"] = new JObject { ["text"] = "Grid ${step[0].elementId}" }
                })
            };

            Assert.True(ToolGateway.RequiresBatchStepBindingCapability("batch_execute", withBinding));
            Assert.True(ToolGateway.RequiresBatchStepBindingCapability("BATCH_EXECUTE", withBinding));
            Assert.True(ToolGateway.RequiresBatchStepBindingCapability("preview_changes", withBinding));
            Assert.True(ToolGateway.RequiresBatchStepBindingCapability("PREVIEW_CHANGES", withBinding));
            Assert.False(ToolGateway.RequiresBatchStepBindingCapability("create_text_note", new JObject { ["text"] = "${step[0].elementId}" }));
            Assert.False(ToolGateway.RequiresBatchStepBindingCapability("batch_execute", new JObject
            {
                ["commands"] = new JArray(new JObject { ["command"] = "create_grid", ["params"] = new JObject() })
            }));

            // Raw JSON string commands payload containing binding marker still triggers capability check.
            Assert.True(ToolGateway.RequiresBatchStepBindingCapability("batch_execute", new JObject
            {
                ["commands"] = "[{\"command\":\"create_text_note\",\"params\":{\"text\":\"${step[0].id}\"}}]"
            }));

            // Exact MaxDepth binding-free params must not trip depth > MaxDepth due to outer commands array/item wrapper.
            JToken maxDepthPlain = new JValue("plain");
            for (var i = 0; i < BatchStepBinding.MaxDepth; i++)
                maxDepthPlain = new JObject { ["n"] = maxDepthPlain };
            Assert.False(ToolGateway.RequiresBatchStepBindingCapability("batch_execute", new JObject
            {
                ["commands"] = new JArray(new JObject
                {
                    ["command"] = "create_grid",
                    ["params"] = maxDepthPlain
                })
            }));
        }

        [Fact]
        public async Task MetaTools_BatchExecute_rejects_binding_against_old_addin_with_zero_wire_writes()
        {
            using var wire = new ReportTestWire(agentReports: true, batchStepBinding: false);
            var commandsJson = "[{\"command\":\"create_grid\",\"params\":{\"startX\":0,\"startY\":0,\"endX\":5000,\"endY\":0}},{\"command\":\"create_grid\",\"params\":{\"startX\":0,\"startY\":1000,\"endX\":5000,\"endY\":1000,\"name\":\"G-${step[0].elementId}\"}}]";

            var context = TargetCallContext.Begin();
            string raw;
            try
            {
                raw = await MetaTools.BatchExecute(commandsJson);
            }
            finally
            {
                TargetCallContext.End(context);
            }

            var result = JObject.Parse(raw);
            Assert.False(result.Value<bool>("success"));
            Assert.StartsWith("PAIRING_REQUIRED:", result.Value<string>("error"));
            Assert.Empty(wire.Requests);
        }

        [Fact]
        public void DiscoveryPublisher_publishes_batch_step_binding_v1_capability()
        {
            var dir = Path.Combine(Path.GetTempPath(), "bw-cap-binding-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var publisher = new DiscoveryPublisher(dir, "2026", Environment.ProcessId, DateTime.UtcNow);
                Assert.True(publisher.Publish("pipe", null, "test-pipe", "token"));
                var json = JObject.Parse(File.ReadAllText(Path.Combine(dir, publisher.FileName)));
                Assert.Contains((JArray)json["capabilities"]!, v => v.Value<string>() == "batch_step_binding_v1");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
