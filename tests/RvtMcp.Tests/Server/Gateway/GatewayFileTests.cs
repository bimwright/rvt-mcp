using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Bimwright.Targeting;
using Newtonsoft.Json.Linq;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Issue #160: a gateway whose program file was replaced by an update must ask for a client restart.
/// The same failure with the real packaged exe is covered by tests/installer/StaleGateway.Tests.ps1.
/// </summary>
[Collection("ServerStateConfig")]
public sealed class GatewayFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rvt-gateway-file-").FullName;
    private string Exe => Path.Combine(_dir, "rvt-mcp.exe");

    public void Dispose()
    {
        GatewayFile.OverrideForTests = null;
        Directory.Delete(_dir, true);
    }

    private GatewayFile Started(string content = "build A")
    {
        File.WriteAllText(Exe, content);
        return new GatewayFile(Exe, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Exe))).ToLowerInvariant());
    }

    [Fact]
    public void An_untouched_file_is_not_replaced() => Assert.False(Started().IsReplaced());

    [Fact]
    public void Another_build_is_replaced_also_when_it_has_the_same_size()
    {
        var file = Started("build A");
        File.WriteAllText(Exe, "build B");
        File.SetLastWriteTimeUtc(Exe, DateTime.UtcNow.AddMinutes(1));
        Assert.True(file.IsReplaced());
        File.WriteAllText(Exe, "a longer build");
        Assert.True(file.IsReplaced());
    }

    [Fact]
    public void The_same_build_with_a_new_date_is_not_replaced()
    {
        var file = Started();
        File.Delete(Exe);
        File.WriteAllText(Exe, "build A");
        File.SetLastWriteTimeUtc(Exe, DateTime.UtcNow.AddMinutes(1));
        Assert.False(file.IsReplaced());
    }

    [Fact]
    public void A_removed_file_is_replaced()
    {
        var file = Started();
        File.Delete(Exe);
        Assert.True(file.IsReplaced());
    }

    [Fact]
    public void Only_a_failed_library_load_is_described_as_a_replaced_gateway()
    {
        GatewayFile.OverrideForTests = true;
        Assert.Equal(GatewayFile.Message, GatewayFile.Describe(new FileNotFoundException("")));
        Assert.Equal("bad input", GatewayFile.Describe(new ArgumentException("bad input")));
        GatewayFile.OverrideForTests = false;
        Assert.Equal("no such file", GatewayFile.Describe(new FileNotFoundException("no such file")));
    }

    [Fact]
    public async Task A_replaced_gateway_asks_for_a_restart_in_every_response()
    {
        await ClientSandboxProtocolTests.WithServer(ClientSandboxResult.NotDetected, liveTarget: true, async (call, _) =>
        {
            GatewayFile.OverrideForTests = true;

            var (listError, list) = await call("revit_list_available_targets");
            Assert.False(listError);
            Assert.Equal(1, list.Value<int>("count"));
            Assert.Equal(GatewayFile.Message, list.Value<string>("gateway_restart_required"));
            Assert.Equal(JTokenType.Null, list["update_available"].Type);

            var (currentError, current) = await call("revit_get_current_target");
            Assert.False(currentError);
            Assert.Equal(GatewayFile.Message, current.Value<string>("gateway_restart_required"));

            var (toolError, tool) = await call("revit_get_current_view_info");
            Assert.True(toolError);
            Assert.Equal(GatewayFile.Message, tool.Value<string>("error"));
            Assert.Equal("GATEWAY_RESTART_REQUIRED", tool["target"].Value<string>("code"));
            Assert.False(tool["target"].Value<bool>("sent"));
            Assert.Equal(JTokenType.Null, tool["target"]["recommended_next_tool"].Type);

            var (healthError, health) = await call("revit_health");
            Assert.True(healthError);
            Assert.Equal("GATEWAY_RESTART_REQUIRED", health["target"].Value<string>("code"));
            Assert.Equal(GatewayFile.Message, health.Value<string>("gateway_restart_required"));
        });
    }

    [Fact]
    public async Task A_library_load_failure_that_escapes_a_tool_still_asks_for_a_restart()
    {
        await ClientSandboxProtocolTests.WithServer(ClientSandboxResult.NotDetected, liveTarget: true, async (call, _) =>
        {
            GatewayFile.OverrideForTests = true;
            ToolGateway.SendOverride = (_, _, _) => throw new TypeLoadException("");

            var (isError, health) = await call("revit_health");

            Assert.True(isError);
            Assert.Equal(GatewayFile.Message, health.Value<string>("error"));
        });
    }

    [Fact]
    public async Task A_gateway_whose_file_is_intact_keeps_the_normal_errors()
    {
        await ClientSandboxProtocolTests.WithServer(ClientSandboxResult.NotDetected, liveTarget: true, async (call, _) =>
        {
            var (_, list) = await call("revit_list_available_targets");
            Assert.Null(list["gateway_restart_required"]);
            var (_, tool) = await call("revit_get_current_view_info");
            Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
        });
    }
}
