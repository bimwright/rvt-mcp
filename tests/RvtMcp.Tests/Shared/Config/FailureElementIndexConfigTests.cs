using System;
using System.IO;
using Newtonsoft.Json;
using RvtMcp.Failures;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests;

public class FailureElementIndexConfigTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rvt-elem-index-cfg-" + Guid.NewGuid().ToString("N"));
    private string ConfigPath => Path.Combine(_folder, "config.json");

    [Theory]
    [InlineData("{}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":1000000}", 1000000)]
    [InlineData("{\"failureElementIndexLimit\":\"1000000\"}", 1000000)]
    [InlineData("{\"failureElementIndexLimit\":5000000}", 5000000)]
    [InlineData("{\"failureElementIndexLimit\":1}", 1)]
    [InlineData("{\"failureElementIndexLimit\":0}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":-10}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":5000001}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":null}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":true}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":{}}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":[1000000]}", 200000)]
    [InlineData("{\"failureElementIndexLimit\":\"bad\"}", 200000)]
    public void Limit_is_lenient_on_load_and_does_not_discard_other_settings(string json, int expected)
    {
        var config = JsonConvert.DeserializeObject<RvtMcpConfig>(json);
        Assert.Equal(expected, config.FailureElementIndexLimitOrDefault);
        Directory.CreateDirectory(_folder);
        var root = Newtonsoft.Json.Linq.JObject.Parse(json);
        root["readOnly"] = true;
        File.WriteAllText(ConfigPath, root.ToString());
        var loaded = RvtMcpConfig.LoadReadOnly(ConfigPath, _ => null);
        Assert.True(loaded.ReadOnlyOrDefault);
        Assert.Equal(expected, loaded.FailureElementIndexLimitOrDefault);
    }

    [Fact]
    public void Cli_overrides_environment_and_environment_overrides_json_without_writing_back()
    {
        Directory.CreateDirectory(_folder);
        const string json = "{\"failureElementIndexLimit\":300000,\"readOnly\":true}";
        File.WriteAllText(ConfigPath, json);
        string Env(string name) => name == RvtMcpConfig.EnvFailureElementIndexLimit ? "1000000" : null;
        Assert.Equal(1000000, RvtMcpConfig.Load(null, ConfigPath, Env).FailureElementIndexLimitOrDefault);
        Assert.Equal(1500000, RvtMcpConfig.Load(new[] { "--failure-element-index-limit", "1500000" }, ConfigPath, Env).FailureElementIndexLimitOrDefault);
        Assert.Equal(json, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void Only_explicit_session_overrides_travel_so_a_server_json_snapshot_cannot_undo_later_host_edits()
    {
        var server = JsonConvert.DeserializeObject<RvtMcpConfig>("{\"failureElementIndexLimit\":1000000}");
        var host = JsonConvert.DeserializeObject<RvtMcpConfig>("{\"failureElementIndexLimit\":750000,\"readOnly\":true}");
        Assert.Equal(750000, host.WithRuntimeOptions(server.ToRuntimeOptions()).FailureElementIndexLimitOrDefault);

        RvtMcpConfig.ApplyCliArgs(server, new[] { "--failure-element-index-limit", "1200000" });
        var merged = host.WithRuntimeOptions(server.ToRuntimeOptions());
        Assert.Equal(1200000, merged.FailureElementIndexLimitOrDefault);
        Assert.True(merged.ReadOnlyOrDefault);
    }

    [Fact]
    public void Invalid_cli_or_env_falls_back_to_default_and_missing_value_does_not_swallow_next_flag()
    {
        var config = JsonConvert.DeserializeObject<RvtMcpConfig>("{\"failureElementIndexLimit\":1000000}");
        RvtMcpConfig.ApplyCliArgs(config, new[] { "--failure-element-index-limit", "--read-only" });
        Assert.Equal(FailureElementIndex.DefaultLimit, config.FailureElementIndexLimitOrDefault);
        Assert.True(config.ReadOnlyOrDefault);

        RvtMcpConfig.ApplyEnvVars(config, name => name == RvtMcpConfig.EnvFailureElementIndexLimit ? "not-a-number" : null, null, false);
        Assert.Equal(FailureElementIndex.DefaultLimit, config.FailureElementIndexLimitOrDefault);
    }

    [Fact]
    public void Settings_patch_persists_valid_limit_and_rejects_out_of_range_without_corrupting_file()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(ConfigPath, "{\"readOnly\":true,\"custom\":{\"keep\":1}}");
        var result = RvtMcpConfig.TryApplySettings(new RvtMcpConfig.SettingsPatch { FailureElementIndexLimit = 1000000 }, ConfigPath);
        Assert.Empty(result.Failed);
        Assert.Contains("failureElementIndexLimit", result.Applied);
        var reread = RvtMcpConfig.LoadReadOnly(ConfigPath, _ => null);
        Assert.Equal(1000000, reread.FailureElementIndexLimitOrDefault);
        Assert.True(reread.ReadOnlyOrDefault);
        Assert.Equal(1, (int)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(ConfigPath))["custom"]!["keep"]!);

        var previous = File.ReadAllText(ConfigPath);
        Assert.False(RvtMcpConfig.TrySaveFailureElementIndexLimit(0, out _, ConfigPath));
        Assert.False(RvtMcpConfig.TrySaveFailureElementIndexLimit(FailureElementIndex.MaxLimit + 1, out _, ConfigPath));
        Assert.Equal(previous, File.ReadAllText(ConfigPath));
    }

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }
}
