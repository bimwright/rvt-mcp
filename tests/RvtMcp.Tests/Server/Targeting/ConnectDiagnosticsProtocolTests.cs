using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Targeting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Server.Memory;
using Xunit;
using ServerAuthToken = RvtMcp.Server.AuthToken;

namespace RvtMcp.Tests;

/// <summary>
/// Issues #202 (FC-TGT-07 low-integrity pipe sandbox) and #203 (specific TARGET_UNAVAILABLE reasons + Gateway logs).
/// Exercises the real MCP server, ToolGatewayConnection, and real Named Pipe / TCP endpoints without Revit.
/// </summary>
[Collection("ServerStateConfig")]
public sealed class ConnectDiagnosticsProtocolTests
{
    private const int FakePid = 525252;
    private static readonly DateTime FakeStart = new DateTime(2026, 10, 6, 8, 0, 0, DateTimeKind.Utc);
    private const string SecretToken = "tok-super-secret-never-echo-998877";

    [Fact]
    public async Task FC_TGT_07_low_integrity_pipe_access_denied_reports_client_sandboxed_across_tools_switch_and_health()
    {
        var pipeName = "rvt-lowil-denied-" + Guid.NewGuid().ToString("N");
        await WithServer(
            descriptor: PipeDescriptor(2026, pipeName, capabilities: Array.Empty<string>()),
            integrityRid: 0x1000u,
            setup: () =>
            {
                ToolGateway.PipeExistsOverrideForTests = _ => true;
                ToolGateway.BeforePipeConnectForTests = _ => throw new UnauthorizedAccessException("Access to the path is denied.");
            },
            body: async (call, dir) =>
            {
                var (listError, list) = await call("revit_list_available_targets");
                Assert.False(listError);
                Assert.Equal(1, list.Value<int>("count"));

                var (toolError, tool) = await call("revit_get_current_view_info");
                Assert.True(toolError);
                Assert.Equal(ClientSandboxGuidance.LowIntegrityMessage, tool.Value<string>("error"));
                Assert.DoesNotContain("same elevation", tool.Value<string>("error"));
                Assert.Equal("CLIENT_SANDBOXED", tool["target"].Value<string>("code"));
                Assert.Equal("client_sandboxed", tool["target"].Value<string>("reason"));
                Assert.False(tool["target"].Value<bool>("sent"));
                Assert.Equal("not_started", tool["target"].Value<string>("outcome"));
                Assert.Equal(JTokenType.Null, tool["target"]["recommended_next_tool"].Type);
                AssertLowIntegritySandbox(tool["target"]["sandbox"], dir);

                var (healthError, health) = await call("revit_health");
                Assert.True(healthError);
                Assert.False(health.Value<bool>("host_connected"));
                Assert.Equal(ClientSandboxGuidance.LowIntegrityMessage, health.Value<string>("error"));
                Assert.Equal("CLIENT_SANDBOXED", health["target"].Value<string>("code"));
                AssertLowIntegritySandbox(health["sandbox"], dir);

                var (switchError, sw) = await call("revit_switch_target", new { version = $"pid:{FakePid}", verify = true });
                Assert.True(switchError);
                Assert.False(sw.Value<bool>("ok"));
                Assert.False(sw.Value<bool>("verified"));
                Assert.StartsWith(ClientSandboxGuidance.LowIntegrityMessage, sw.Value<string>("verifyError"));
                Assert.Equal("CLIENT_SANDBOXED", sw["verify_target"].Value<string>("code"));
                Assert.Equal(JTokenType.Null, sw["verify_target"]["recommended_next_tool"].Type);
                AssertLowIntegritySandbox(sw["verify_target"]["sandbox"], dir);
            });
    }

    [Fact]
    public async Task FC_TGT_07_medium_integrity_pipe_access_denied_keeps_user_and_elevation_guidance()
    {
        var pipeName = "rvt-medil-denied-" + Guid.NewGuid().ToString("N");
        await WithServer(
            descriptor: PipeDescriptor(2026, pipeName, capabilities: Array.Empty<string>()),
            integrityRid: 0x2000u,
            setup: () =>
            {
                ToolGateway.PipeExistsOverrideForTests = _ => true;
                ToolGateway.BeforePipeConnectForTests = _ => throw new UnauthorizedAccessException("Access to the path is denied.");
            },
            body: async (call, _) =>
            {
                var (toolError, tool) = await call("revit_get_current_view_info");
                Assert.True(toolError);
                Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                Assert.Equal("pipe_access_denied", tool["target"].Value<string>("reason"));
                Assert.Contains("same elevation", tool.Value<string>("error"));
                Assert.Null(tool["target"]["sandbox"]);

                var (healthError, health) = await call("revit_health");
                Assert.True(healthError);
                Assert.Equal("TARGET_UNAVAILABLE", health["target"].Value<string>("code"));
                Assert.Equal("pipe_access_denied", health["target"].Value<string>("reason"));
                Assert.Null(health["sandbox"]);
            });
    }

    [Fact]
    public async Task FC_TGT_07_low_integrity_keeps_revit_2022_2024_tcp_working_and_absent_pipe_stays_pipe_not_found()
    {
        // 1. Real TCP listener (2024) still connects cleanly when process is Low integrity.
        var tcpDir = Path.Combine(Path.GetTempPath(), "rvt-lowil-tcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tcpDir);
        using var tcpServer = new TcpTransportServer(tcpDir, _ => { });
        HostHealthSnapshot.Initialize(typeof(ConnectDiagnosticsProtocolTests).Assembly, 2024);
        HostHealthSnapshot.ObserveDocument(true, "Sample.rvt", false);
        try
        {
            tcpServer.Start((_, tcs) => tcs.TrySetResult("{\"ok\":true}"));
            await WithServer(
                descriptor: TcpDescriptor(2024, tcpServer.Port, RvtMcp.Plugin.AuthToken.Current, capabilities: Array.Empty<string>()),
                integrityRid: 0x1000u,
                setup: null,
                body: async (call, _) =>
                {
                    var (healthError, health) = await call("revit_health");
                    Assert.False(healthError);
                    Assert.True(health.Value<bool>("ok"));
                    Assert.True(health.Value<bool>("host_connected"));
                    Assert.Null(health["sandbox"]);
                });
        }
        finally
        {
            tcpServer.Stop();
            try { Directory.Delete(tcpDir, true); } catch (IOException) { }
        }

        // 2. Low integrity with an absent pipe reports pipe_not_found, not CLIENT_SANDBOXED.
        var absentPipe = "rvt-lowil-absent-" + Guid.NewGuid().ToString("N");
        await WithServer(
            descriptor: PipeDescriptor(2026, absentPipe, capabilities: Array.Empty<string>()),
            integrityRid: 0x1000u,
            setup: null,
            body: async (call, _) =>
            {
                var (toolError, tool) = await call("revit_get_current_view_info");
                Assert.True(toolError);
                Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                Assert.Equal("pipe_not_found", tool["target"].Value<string>("reason"));
                Assert.Null(tool["target"]["sandbox"]);
            });
    }

    [Fact]
    public async Task Issue203_absent_pipe_reports_pipe_not_found_and_logs_gateway_line()
    {
        var pipeName = "rvt-203-absent-" + Guid.NewGuid().ToString("N");
        await WithServer(
            descriptor: PipeDescriptor(2026, pipeName, capabilities: Array.Empty<string>()),
            integrityRid: 0x2000u,
            setup: null,
            body: async (call, logDir) =>
            {
                Assert.False(ToolGateway.PipeExists(pipeName));

                var (toolError, tool) = await call("revit_get_current_view_info");
                Assert.True(toolError);
                Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                Assert.Equal("pipe_not_found", tool["target"].Value<string>("reason"));
                Assert.Contains("Named Pipe is not listening", tool.Value<string>("error"));
                Assert.Contains(TargetBinding.GatewayLogHint, tool.Value<string>("error"));
                AssertGatewayLogContains(logDir, "ERROR_FILE_NOT_FOUND");
            });
    }

    [Fact]
    public async Task Issue203_busy_existing_pipe_is_detected_by_waitnamedpipe_as_existing_not_missing()
    {
        var pipeName = "rvt-203-busy-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var holder = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), holder.ConnectAsync(3000));

        // The sole server instance is occupied, so WaitNamedPipeW returns ERROR_SEM_TIMEOUT (!= ERROR_FILE_NOT_FOUND):
        // PipeExists must return true so the gateway does not falsely report pipe_not_found.
        Assert.True(ToolGateway.PipeExists(pipeName));
    }

    [Fact]
    public async Task Issue203_pipe_pid_mismatch_reports_reason_and_logs_gateway_line()
    {
        var pipeName = "rvt-203-pid-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = server.WaitForConnectionAsync(cts.Token);

        await WithServer(
            descriptor: PipeDescriptor(2026, pipeName, capabilities: Array.Empty<string>()),
            integrityRid: 0x2000u,
            setup: () => ToolGateway.VerifyPipeServerPidOverrideForTests = (_, _) => (false, 99999u),
            body: async (call, logDir) =>
            {
                var (toolError, tool) = await call("revit_get_current_view_info");
                Assert.True(toolError);
                Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                Assert.Equal("pipe_pid_mismatch", tool["target"].Value<string>("reason"));
                Assert.Contains($"expected PID {FakePid}, got PID 99999", tool.Value<string>("error"));
                AssertGatewayLogContains(logDir, "got PID 99999");
            });

        cts.Cancel();
        try { await acceptTask; } catch { }
    }

    [Fact]
    public async Task Issue203_refused_tcp_port_reports_tcp_connect_failed_and_logs_gateway_line()
    {
        // Bind and immediately release an ephemeral port so connecting to it fails with ConnectionRefused.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        await WithServer(
            descriptor: TcpDescriptor(2024, closedPort, SecretToken, capabilities: Array.Empty<string>()),
            integrityRid: 0x2000u,
            setup: null,
            body: async (call, logDir) =>
            {
                var (toolError, tool) = await call("revit_get_current_view_info");
                Assert.True(toolError);
                Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                Assert.Equal("tcp_connect_failed", tool["target"].Value<string>("reason"));
                Assert.Contains("TCP connection", tool.Value<string>("error"));
                AssertGatewayLogContains(logDir, $"TCP connect to revit-2024-{FakePid} on port {closedPort} failed");
            });
    }

    [Fact]
    public async Task Issue203_handshake_closed_reports_handshake_closed_and_logs_gateway_line()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverLoop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(cts.Token);
                    using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
                    await reader.ReadLineAsync(cts.Token);
                    client.Close(); // close without answering handshake
                }
                catch { break; }
            }
        });

        try
        {
            await WithServer(
                descriptor: TcpDescriptor(2024, port, SecretToken, capabilities: new[] { "tool_catalog" }),
                integrityRid: 0x2000u,
                setup: null,
                body: async (call, logDir) =>
                {
                    var (toolError, tool) = await call("revit_get_current_view_info");
                    Assert.True(toolError);
                    Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                    Assert.Equal("handshake_closed", tool["target"].Value<string>("reason"));
                    Assert.Contains("startup handshake", tool.Value<string>("error"));
                    AssertGatewayLogContains(logDir, "Tool catalog handshake failed");
                });
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            try { await serverLoop; } catch { }
        }
    }

    [Fact]
    public async Task Issue203_handshake_token_rejected_reports_token_rejected_without_leaking_secret()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverLoop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(cts.Token);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                    var line = await reader.ReadLineAsync(cts.Token);
                    if (line == null) continue;
                    var req = JObject.Parse(line);
                    await writer.WriteLineAsync(new JObject
                    {
                        ["id"] = req["id"],
                        ["success"] = false,
                        ["error"] = "Unauthorized: invalid token"
                    }.ToString(Formatting.None));
                }
                catch { break; }
            }
        });

        try
        {
            await WithServer(
                descriptor: TcpDescriptor(2024, port, SecretToken, capabilities: new[] { "tool_catalog" }),
                integrityRid: 0x2000u,
                setup: null,
                body: async (call, logDir) =>
                {
                    var (toolError, tool) = await call("revit_get_current_view_info");
                    Assert.True(toolError);
                    Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                    Assert.Equal("token_rejected", tool["target"].Value<string>("reason"));
                    Assert.Contains("authentication token", tool.Value<string>("error"));
                    Assert.DoesNotContain(SecretToken, tool.ToString(Formatting.None));

                    var logText = ReadLog(logDir);
                    Assert.Contains("Auth token rejected", logText);
                    Assert.DoesNotContain(SecretToken, logText);
                });
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            try { await serverLoop; } catch { }
        }
    }

    [Fact]
    public async Task Issue203_unexpected_connect_exception_reports_connect_error_type_and_hresult_without_echoing_raw_paths()
    {
        var pipeName = "rvt-203-ex-" + Guid.NewGuid().ToString("N");
        const string privatePath = @"C:\Users\secret-person\PrivateProject\tower.rvt";
        await WithServer(
            descriptor: PipeDescriptor(2026, pipeName, capabilities: Array.Empty<string>()),
            integrityRid: 0x2000u,
            setup: () =>
            {
                ToolGateway.PipeExistsOverrideForTests = _ => true;
                ToolGateway.BeforePipeConnectForTests = _ => throw new IOException("Pipe error near " + privatePath, unchecked((int)0x800700E7));
            },
            body: async (call, logDir) =>
            {
                var (toolError, tool) = await call("revit_get_current_view_info");
                Assert.True(toolError);
                Assert.Equal("TARGET_UNAVAILABLE", tool["target"].Value<string>("code"));
                Assert.Equal("connect_error", tool["target"].Value<string>("reason"));
                Assert.Contains("IOException 0x800700E7", tool.Value<string>("error"));
                Assert.DoesNotContain("secret-person", tool.Value<string>("error"));
                Assert.DoesNotContain("tower.rvt", tool.Value<string>("error"));
                AssertGatewayLogContains(logDir, "IOException 800700E7");
            });
    }

    private static void AssertLowIntegritySandbox(JToken sandbox, string dir)
    {
        Assert.NotNull(sandbox);
        Assert.True(sandbox.Value<bool>("detected"));
        Assert.Equal(ClientSandbox.KindLowIntegrity, sandbox.Value<string>("kind"));
        Assert.Equal(new[] { ClientSandbox.EvidenceLowIntegrity }, sandbox["evidence"].Values<string>());
        Assert.Equal(dir, sandbox.Value<string>("data_dir"));
    }

    private static void AssertGatewayLogContains(string dir, string expected)
    {
        var text = ReadLog(dir);
        Assert.Contains("[Gateway]", text);
        Assert.Contains(expected, text);
    }

    private static string ReadLog(string dir)
    {
        Assert.True(DiagnosticLog.Flush(5000), "DiagnosticLog did not flush within 5 s");
        var path = Path.Combine(dir, "Bimwright", "rvt-mcp", "rvt-mcp.log");
        Assert.True(File.Exists(path), $"Expected gateway diagnostic log at {path}");
        return File.ReadAllText(path);
    }

    private static JObject PipeDescriptor(int year, string pipeName, string[] capabilities) => new JObject
    {
        ["schema_version"] = 3,
        ["host_app"] = "revit",
        ["host_year"] = year,
        ["target_id"] = $"revit-{year}-{FakePid}",
        ["pid"] = FakePid,
        ["process_start_utc"] = FakeStart.ToString("o"),
        ["transport"] = "pipe",
        ["pipe_name"] = pipeName,
        ["auth_token"] = SecretToken,
        ["capabilities"] = new JArray(capabilities)
    };

    private static JObject TcpDescriptor(int year, int port, string token, string[] capabilities) => new JObject
    {
        ["schema_version"] = 3,
        ["host_app"] = "revit",
        ["host_year"] = year,
        ["target_id"] = $"revit-{year}-{FakePid}",
        ["pid"] = FakePid,
        ["process_start_utc"] = FakeStart.ToString("o"),
        ["transport"] = "tcp",
        ["port"] = port,
        ["auth_token"] = token,
        ["capabilities"] = new JArray(capabilities)
    };

    private sealed class FakeProbe : IProcessProbe
    {
        public ProcessProbeResult Probe(int pid) => pid == FakePid
            ? new ProcessProbeResult(ProcessState.Running, FakeStart, "Autodesk Revit 2026 - [Test.rvt]")
            : new ProcessProbeResult(ProcessState.NotFound, null, null);
    }

    private static async Task WithServer(JObject descriptor, uint? integrityRid, Action setup,
        Func<ClientSandboxProtocolTests.Call, string, Task> body)
    {
        var root = Path.Combine(Path.GetTempPath(), "rvt-connect-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var year = descriptor.Value<int>("host_year");
        File.WriteAllText(Path.Combine(root, $"revit-{year}-{FakePid}.json"), descriptor.ToString());

        var originalDir = ServerAuthToken.DiscoveryDirOverride;
        var originalConfig = ServerState.Config;
        var originalCatalog = ServerState.ToolCatalog;
        var originalSend = ToolGateway.SendOverride;
        var originalSandbox = ClientSandbox.OverrideForTests;
        var originalIntegrity = ClientSandbox.IntegrityRidOverrideForTests;
        var originalLogRoot = DiagnosticLog.LocalAppDataOverride;
        var name = "rvt-connect-diag-" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var input = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var output = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(input.WaitForConnectionAsync(timeout.Token), output.ConnectAsync(timeout.Token));
        try
        {
            ServerAuthToken.DiscoveryDirOverride = root;
            DiagnosticLog.LocalAppDataOverride = root;
            ClientSandbox.OverrideForTests = ClientSandboxResult.NotDetected;
            ClientSandbox.IntegrityRidOverrideForTests = integrityRid;
            RevitTargetBinding.ResetForTests(new FakeProbe());
            ToolGateway.ResetForTests();
            ToolGateway.SendOverride = null;
            setup?.Invoke();
            var config = new RvtMcpConfig { Toolsets = new List<string> { "query", "meta" } };
            ServerState.Config = config;
            ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config);
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            var mcp = builder.Services.AddMcpServer(Program.ConfigureMcpServerOptions).WithStreamServerTransport(input, input);
            mcp = RuntimeToolFilter.Register(mcp, config, new SessionContext(false, root));
            Program.RegisterToolsets(mcp, ToolsetFilter.Resolve(config), config);
            using var host = builder.Build();
            await host.StartAsync(timeout.Token);
            using var reader = new StreamReader(output, Encoding.UTF8, false, 1024, leaveOpen: true);
            using var writer = new StreamWriter(output, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            try
            {
                await Request(writer, reader, 1, "initialize", new
                { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "connect-diag-test", version = "1" } });
                await writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                var id = 1;
                await body(async (tool, arguments) =>
                {
                    var reply = await Request(writer, reader, ++id, "tools/call", new { name = tool, arguments = arguments ?? new { } });
                    return (reply["result"].Value<bool?>("isError") == true,
                        JObject.Parse(reply["result"]["content"][0].Value<string>("text")));
                }, root);
            }
            finally { await host.StopAsync(timeout.Token); }
        }
        finally
        {
            ServerAuthToken.DiscoveryDirOverride = originalDir;
            DiagnosticLog.LocalAppDataOverride = originalLogRoot;
            ServerState.Config = originalConfig;
            ServerState.ToolCatalog = originalCatalog;
            ToolGateway.SendOverride = originalSend;
            ClientSandbox.OverrideForTests = originalSandbox;
            ClientSandbox.IntegrityRidOverrideForTests = originalIntegrity;
            ToolGateway.ResetForTests();
            RevitTargetBinding.ResetForTests();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static async Task<JObject> Request(StreamWriter writer, StreamReader reader, int id, string method, object parameters)
    {
        await writer.WriteLineAsync(JsonConvert.SerializeObject(new { jsonrpc = "2.0", id, method, @params = parameters }));
        while (true)
        {
            var reply = JObject.Parse(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            if (reply.Value<int?>("id") != id) continue;
            Assert.Null(reply["error"]);
            return reply;
        }
    }
}
