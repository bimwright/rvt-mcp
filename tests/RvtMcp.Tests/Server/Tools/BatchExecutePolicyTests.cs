using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    [Collection("ServerStateConfig")]
    public class BatchExecutePolicyTests
    {
        private static async Task<(string Response, bool Sent, string SentCommand, JObject SentParams)> RunWithConfigAsync(
            RvtMcpConfig config,
            bool populateCatalog,
            Func<Task<string>> action)
        {
            var prevConfig = ServerState.Config;
            var prevCatalog = ServerState.ToolCatalog;
            var sent = false;
            string sentCommand = null;
            JObject sentParams = null;

            try
            {
                ServerState.Config = config;
                ServerState.ToolCatalog = populateCatalog && config != null
                    ? ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config)
                    : null;

                string response = null;
                await Capture.WithSendOverride((cmd, parameters, _) =>
                {
                    sent = true;
                    sentCommand = cmd;
                    sentParams = parameters == null ? new JObject() : JObject.FromObject(parameters);
                    return Task.FromResult(new JObject { ["results"] = new JArray(), ["rolledBack"] = false });
                }, async () =>
                {
                    response = await action();
                });

                return (response, sent, sentCommand, sentParams);
            }
            finally
            {
                ServerState.Config = prevConfig;
                ServerState.ToolCatalog = prevCatalog;
            }
        }

        [Theory]
        [InlineData("delete_element", false)]
        [InlineData("delete_element", true)]
        [InlineData("export_elements_data", false)]
        [InlineData("export_elements_data", true)]
        [InlineData("unload_family", false)]
        [InlineData("workflow_data_roundtrip", false)]
        [InlineData("list_baked_tools", false)]
        [InlineData("apply_bake", false)]
        public async Task Default_toolsets_reject_disabled_subcommands_before_sending_to_revit(
            string disabledCommand, bool continueOnError)
        {
            var config = new RvtMcpConfig(); // DefaultOn: query, create, view, meta
            var payload = $"[{{\"command\":\"create_level\",\"params\":{{\"elevation\":3000}}}},{{\"command\":\"{disabledCommand}\",\"params\":{{}}}}]";

            var (response, sent, _, _) = await RunWithConfigAsync(
                config,
                populateCatalog: true,
                () => MetaTools.BatchExecute(payload, continueOnError));

            Assert.False(sent);
            var json = JObject.Parse(response);
            Assert.False(json.Value<bool>("success"));
            Assert.Contains(disabledCommand, json.Value<string>("error"));
            Assert.True(RuntimeToolFilter.IsFailure(response, "batch_execute"));
        }

        [Fact]
        public async Task Default_toolsets_allow_enabled_subcommands_and_normalize_whitespace()
        {
            var config = new RvtMcpConfig(); // DefaultOn: query, create, view, meta
            var payload = "[{\"command\":\"  create_level  \",\"params\":{\"elevation\":3000}},{\"command\":\"get_current_view_info\"}]";

            var (response, sent, sentCommand, sentParams) = await RunWithConfigAsync(
                config,
                populateCatalog: true,
                () => MetaTools.BatchExecute(payload));

            Assert.True(sent);
            Assert.Equal("batch_execute", sentCommand);
            Assert.Equal("create_level", sentParams["commands"]![0]!.Value<string>("command"));
            Assert.Equal("get_current_view_info", sentParams["commands"]![1]!.Value<string>("command"));
            Assert.False(RuntimeToolFilter.IsFailure(response, "batch_execute"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Restricted_toolsets_query_meta_blocks_create_and_allows_query(bool populateCatalog)
        {
            var config = new RvtMcpConfig { Toolsets = new List<string> { "query", "meta" } };

            var blocked = await RunWithConfigAsync(
                config,
                populateCatalog,
                () => MetaTools.BatchExecute("[{\"command\":\"create_level\",\"params\":{\"elevation\":3000}}]"));

            Assert.False(blocked.Sent);
            var blockedJson = JObject.Parse(blocked.Response);
            Assert.False(blockedJson.Value<bool>("success"));
            Assert.Contains("TOOL_DISABLED", blockedJson.Value<string>("error"));

            var allowed = await RunWithConfigAsync(
                config,
                populateCatalog,
                () => MetaTools.BatchExecute("[{\"command\":\"get_selected_elements\",\"params\":{\"max_results\":5}}]"));

            Assert.True(allowed.Sent);
            Assert.Equal("batch_execute", allowed.SentCommand);
        }

        [Fact]
        public async Task All_toolsets_with_disable_toolbaker_blocks_list_baked_tools_and_run_baked_tool()
        {
            var config = new RvtMcpConfig
            {
                Toolsets = new List<string> { "all" },
                EnableToolbaker = false
            };

            var listBlocked = await RunWithConfigAsync(
                config,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"list_baked_tools\"}]"));

            Assert.False(listBlocked.Sent);
            Assert.StartsWith("TOOLBAKER_DISABLED:", JObject.Parse(listBlocked.Response).Value<string>("error"));

            var runBlocked = await RunWithConfigAsync(
                config,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"run_baked_tool\",\"params\":{\"name\":\"foo\"}}]"));

            Assert.False(runBlocked.Sent);
            Assert.Contains("cannot be invoked through batch_execute", JObject.Parse(runBlocked.Response).Value<string>("error"));
        }

        [Theory]
        [InlineData("send_code_to_revit")]
        [InlineData("  SEND_CODE_TO_REVIT  ")]
        [InlineData("apply_bake")]
        [InlineData("  APPLY_BAKE  ")]
        [InlineData("batch_execute")]
        [InlineData("run_baked_tool")]
        [InlineData("open_model")]
        [InlineData("save_document")]
        [InlineData("save_checkpoint")]
        [InlineData("manage_checkpoints")]
        [InlineData("report_task_result")]
        public async Task All_toolsets_rejects_disallowed_subcommands_before_sending_even_with_continueOnError(string disallowed)
        {
            var config = new RvtMcpConfig
            {
                Toolsets = new List<string> { "all" },
                EnableSendCode = true,
                EnableToolbaker = true,
                EnableAdaptiveBake = true
            };

            var payload = $"[{{\"command\":\"create_level\",\"params\":{{\"elevation\":3000}}}},{{\"command\":\"{disallowed}\",\"params\":{{}}}}]";

            var (response, sent, _, _) = await RunWithConfigAsync(
                config,
                populateCatalog: true,
                () => MetaTools.BatchExecute(payload, continueOnError: true));

            Assert.False(sent);
            var json = JObject.Parse(response);
            Assert.False(json.Value<bool>("success"));
        }

        [Fact]
        public async Task ReadOnly_and_corrupt_config_reject_batch_execute_before_sending()
        {
            var roConfig = new RvtMcpConfig { Toolsets = new List<string> { "all" }, ReadOnly = true };
            var ro = await RunWithConfigAsync(
                roConfig,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"get_current_view_info\"}]"));

            Assert.False(ro.Sent);
            Assert.Equal("read_only_mode", JObject.Parse(ro.Response).Value<string>("error"));

            var corruptConfig = RvtMcpConfig.CreateFailClosed("CONFIG_CORRUPT: invalid json");
            var corrupt = await RunWithConfigAsync(
                corruptConfig,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"get_current_view_info\"}]"));

            Assert.False(corrupt.Sent);
            Assert.Contains("CONFIG_CORRUPT", JObject.Parse(corrupt.Response).Value<string>("error"));
        }

        [Theory]
        [InlineData("[]", "non-empty")]
        [InlineData("[123]", "JSON object")]
        [InlineData("[{\"params\":{}}]", "missing a string 'command'")]
        [InlineData("[{\"command\":123}]", "missing a string 'command'")]
        [InlineData("[{\"command\":\"   \"}]", "non-empty 'command'")]
        [InlineData("[{\"command\":\"revit_create_level\"}]", "Omit the 'revit_' prefix")]
        [InlineData("[{\"command\":\"create_level\",\"params\":[1,2]}]", "expected a JSON object")]
        [InlineData("[{\"command\":\"DELETE_ELEMENT\"}]", "TOOL_DISABLED")]
        [InlineData("[{\"command\":\"CREATE_LEVEL\"}]", "TOOL_DISABLED")]
        [InlineData("[{\"command\":\"LIST_BAKED_TOOLS\"}]", "TOOL_DISABLED")]
        [InlineData("[{\"command\":\"create_level\\u200b\"}]", "TOOL_DISABLED")]
        [InlineData("[{\"command\":\"\\u0073end_code_to_revit\"}]", "send_code_to_revit")]
        public async Task Malformed_or_prefixed_subcommands_are_rejected_before_sending(string payload, string expectedError)
        {
            var config = new RvtMcpConfig();
            var (response, sent, _, _) = await RunWithConfigAsync(
                config,
                populateCatalog: true,
                () => MetaTools.BatchExecute(payload));

            Assert.False(sent);
            var json = JObject.Parse(response);
            Assert.False(json.Value<bool>("success"));
            Assert.Contains(expectedError, json.Value<string>("error"));
        }

        [Fact]
        public async Task Duplicate_command_keys_are_rejected_before_sending()
        {
            var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
            var (response, sent, _, _) = await RunWithConfigAsync(
                config,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"get_current_view_info\",\"command\":\"delete_element\"}]"));

            Assert.False(sent);
            Assert.StartsWith("Error:", response);
            Assert.True(RuntimeToolFilter.IsFailure(response, "batch_execute"));
        }

        [Fact]
        public async Task Null_params_is_allowed_and_internal_or_disabled_feature_commands_are_rejected()
        {
            var allConfig = new RvtMcpConfig
            {
                Toolsets = new List<string> { "all" },
                EnableSendCode = false,
                EnableToolbaker = true,
                EnableAdaptiveBake = false
            };

            // null params allowed for an active tool.
            var ok = await RunWithConfigAsync(
                allConfig,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"get_current_view_info\",\"params\":null}]"));
            Assert.True(ok.Sent);

            // get_model_overview has no MCP tool (plugin-only internal handler) — rejected even with all toolsets.
            var overview = await RunWithConfigAsync(
                allConfig,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"get_model_overview\"}]"));
            Assert.False(overview.Sent);
            Assert.Contains("TOOL_DISABLED", JObject.Parse(overview.Response).Value<string>("error"));

            // get_change_records internal plugin probe, save_code_module, delete_code_module blocked in batch.
            foreach (var internalCmd in new[] { "get_change_records", "save_code_module", "delete_code_module" })
            {
                var blocked = await RunWithConfigAsync(
                    allConfig,
                    populateCatalog: true,
                    () => MetaTools.BatchExecute($"[{{\"command\":\"{internalCmd}\"}}]"));
                Assert.False(blocked.Sent);
                Assert.Contains("cannot be invoked through batch_execute", JObject.Parse(blocked.Response).Value<string>("error"));
            }

            // send_code_to_revit and apply_bake rejected under --disable-send-code / --disable-adaptive-bake.
            var sendCode = await RunWithConfigAsync(
                allConfig,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"send_code_to_revit\"}]"));
            Assert.False(sendCode.Sent);

            var applyBake = await RunWithConfigAsync(
                allConfig,
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"apply_bake\"}]"));
            Assert.False(applyBake.Sent);

            // set_structural_load blocked under default toolsets; purge_unused blocked under ReadOnly.
            var defaultStructural = await RunWithConfigAsync(
                new RvtMcpConfig(),
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"set_structural_load\"}]"));
            Assert.False(defaultStructural.Sent);
            Assert.Contains("TOOL_DISABLED", JObject.Parse(defaultStructural.Response).Value<string>("error"));

            var roPurge = await RunWithConfigAsync(
                new RvtMcpConfig { Toolsets = new List<string> { "all" }, ReadOnly = true },
                populateCatalog: true,
                () => MetaTools.BatchExecute("[{\"command\":\"purge_unused\",\"params\":{\"dry_run\":false}}]"));
            Assert.False(roPurge.Sent);
            Assert.Equal("read_only_mode", JObject.Parse(roPurge.Response).Value<string>("error"));
        }

        [Fact]
        public async Task Stale_broader_ToolCatalog_cannot_override_narrower_ServerState_Config()
        {
            var prevConfig = ServerState.Config;
            var prevCatalog = ServerState.ToolCatalog;
            var sent = false;

            try
            {
                var broadConfig = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
                ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(broadConfig), broadConfig);
                ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "query", "meta" } };

                string response = null;
                await Capture.WithSendOverride((_, __, ___) =>
                {
                    sent = true;
                    return Task.FromResult(new JObject());
                }, async () =>
                {
                    response = await MetaTools.BatchExecute("[{\"command\":\"delete_element\",\"params\":{\"elementIds\":[1]}}]");
                });

                Assert.False(sent);
                Assert.Contains("TOOL_DISABLED", JObject.Parse(response).Value<string>("error"));
            }
            finally
            {
                ServerState.Config = prevConfig;
                ServerState.ToolCatalog = prevCatalog;
            }
        }
    }
}
