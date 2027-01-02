using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class ReportRetentionConfigTests
    {
        [Theory]
        [InlineData("{}", 30)]
        [InlineData("{\"reportRetentionDays\":1}", 1)]
        [InlineData("{\"reportRetentionDays\":3650}", 3650)]
        [InlineData("{\"reportRetentionDays\":\" 42 \"}", 42)]
        [InlineData("{\"reportRetentionDays\":0}", 30)]
        [InlineData("{\"reportRetentionDays\":-1}", 30)]
        [InlineData("{\"reportRetentionDays\":3651}", 30)]
        [InlineData("{\"reportRetentionDays\":2.5}", 30)]
        [InlineData("{\"reportRetentionDays\":true}", 30)]
        [InlineData("{\"reportRetentionDays\":[]}", 30)]
        [InlineData("{\"reportRetentionDays\":\"bad\"}", 30)]
        [InlineData("{\"reportRetentionDays\":null}", 30)]
        public void Config_value_is_normalized(string json, int expected)
        {
            Assert.Equal(expected, JsonConvert.DeserializeObject<RvtMcpConfig>(json).ReportRetentionDaysOrDefault);
        }

        [Theory]
        [InlineData("{}", 500)]
        [InlineData("{\"reportMediaMaxMb\":50}", 50)]
        [InlineData("{\"reportMediaMaxMb\":4096}", 4096)]
        [InlineData("{\"reportMediaMaxMb\":\" 750 \"}", 750)]
        [InlineData("{\"reportMediaMaxMb\":49}", 500)]
        [InlineData("{\"reportMediaMaxMb\":4097}", 500)]
        [InlineData("{\"reportMediaMaxMb\":0}", 500)]
        [InlineData("{\"reportMediaMaxMb\":-100}", 500)]
        [InlineData("{\"reportMediaMaxMb\":123.4}", 500)]
        [InlineData("{\"reportMediaMaxMb\":true}", 500)]
        [InlineData("{\"reportMediaMaxMb\":\"bad\"}", 500)]
        [InlineData("{\"reportMediaMaxMb\":null}", 500)]
        public void ReportMediaMaxMb_json_value_is_normalized_to_50_through_4096_or_default_500(string json, int expected)
        {
            Assert.Equal(expected, JsonConvert.DeserializeObject<RvtMcpConfig>(json).ReportMediaMaxMbOrDefault);
        }

        [Fact]
        public void ReportMediaMaxMb_obeys_cli_over_env_over_json_precedence_and_invalid_falls_back()
        {
            var dir = Path.Combine(Path.GetTempPath(), "rvt-media-cfg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var configPath = Path.Combine(dir, "rvtmcp.config.json");
                File.WriteAllText(configPath, "{\"reportMediaMaxMb\": 200}");

                // JSON only
                var fromJson = RvtMcpConfig.Load(args: null, configFilePath: configPath, envLookup: _ => null);
                Assert.Equal(200, fromJson.ReportMediaMaxMbOrDefault);

                // Env overrides JSON
                var env = new Dictionary<string, string> { [RvtMcpConfig.EnvReportMediaMaxMb] = "1024" };
                var fromEnv = RvtMcpConfig.Load(args: null, configFilePath: configPath,
                    envLookup: k => env.TryGetValue(k, out var v) ? v : null);
                Assert.Equal(1024, fromEnv.ReportMediaMaxMbOrDefault);

                // CLI overrides env and JSON
                var fromCli = RvtMcpConfig.Load(args: new[] { "--report-media-max-mb", "2048" }, configFilePath: configPath,
                    envLookup: k => env.TryGetValue(k, out var v) ? v : null);
                Assert.Equal(2048, fromCli.ReportMediaMaxMbOrDefault);

                // Out-of-range env / CLI falls back to default 500
                var invalidCli = RvtMcpConfig.Load(args: new[] { "--report-media-max-mb", "10" }, configFilePath: configPath,
                    envLookup: _ => null);
                Assert.Equal(RvtMcpConfig.DefaultReportMediaMaxMb, invalidCli.ReportMediaMaxMbOrDefault);

                var invalidEnv = RvtMcpConfig.Load(args: null, configFilePath: configPath,
                    envLookup: k => k == RvtMcpConfig.EnvReportMediaMaxMb ? "5000" : null);
                Assert.Equal(RvtMcpConfig.DefaultReportMediaMaxMb, invalidEnv.ReportMediaMaxMbOrDefault);

                // Missing value before another flag must NOT swallow --read-only
                var missingValueBeforeFlag = RvtMcpConfig.Load(
                    args: new[] { "--report-media-max-mb", "--read-only" },
                    configFilePath: configPath,
                    envLookup: _ => null);
                Assert.True(missingValueBeforeFlag.ReadOnlyOrDefault);
                Assert.Equal(200, missingValueBeforeFlag.ReportMediaMaxMbOrDefault);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        // P2-03: --report-media-max-mb propagates from server config to plugin runtime config via ToRuntimeOptions/WithRuntimeOptions.
        [Fact]
        public void P2_03_ReportMediaMaxMb_propagates_through_runtime_options_to_plugin_config()
        {
            var server = new RvtMcpConfig();
            RvtMcpConfig.ApplyCliArgs(server, new[] { "--report-media-max-mb", "128" });
            Assert.Equal(128, server.ReportMediaMaxMbOrDefault);

            var wire = Newtonsoft.Json.Linq.JObject.FromObject(server.ToRuntimeOptions()).ToObject<RvtMcpConfig>();
            var plugin = new RvtMcpConfig { ReportMediaMaxMb = new Newtonsoft.Json.Linq.JValue(500) }
                .WithRuntimeOptions(wire);
            Assert.Equal(128, plugin.ReportMediaMaxMbOrDefault);

            // Default travels cleanly too.
            var pluginWithDefault = new RvtMcpConfig { ReportMediaMaxMb = new Newtonsoft.Json.Linq.JValue(200) }
                .WithRuntimeOptions(new RvtMcpConfig().ToRuntimeOptions());
            Assert.Equal(RvtMcpConfig.DefaultReportMediaMaxMb, pluginWithDefault.ReportMediaMaxMbOrDefault);
        }
    }
}
