using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Targeting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using Xunit;
using PluginAuthToken = RvtMcp.Plugin.AuthToken;
using ServerAuthToken = RvtMcp.Server.AuthToken;

namespace RvtMcp.Tests
{
    [Collection("ServerStateConfig")]
    public sealed class SyncApprovalElicitationTests
    {
        [Fact]
        public void BuildPromptMessage_shows_model_central_basename_comment_worksets_and_never_leaks_paths()
        {
            var msgKeep = SyncApprovalSession.BuildPromptMessage(
                "Tower_Local_UserA",
                @"\\fileserver\Projects\SecretClient\Tower_Central.rvt",
                "Level 2 doors",
                relinquishUserWorksets: false);

            Assert.Contains("Sync \"Tower_Local_UserA\"", msgKeep);
            Assert.Contains("Tower_Central.rvt", msgKeep);
            Assert.DoesNotContain("fileserver", msgKeep);
            Assert.DoesNotContain("SecretClient", msgKeep);
            Assert.Contains("whole team", msgKeep);
            Assert.Contains("cannot be undone", msgKeep);
            Assert.Contains("Level 2 doors", msgKeep);
            Assert.Contains("Releases borrowed elements", msgKeep);
            Assert.Contains("keeps your worksets", msgKeep);
            Assert.Contains("10m", msgKeep);
            Assert.True(msgKeep.Length < 400);

            var msgRelease = SyncApprovalSession.BuildPromptMessage(
                "Tower_Local_UserA",
                "Tower_Central.rvt",
                comment: null,
                relinquishUserWorksets: true);
            Assert.Contains("sync with agents", msgRelease);
            Assert.Contains("also releases your user-created worksets", msgRelease);
        }

        [Fact]
        public void BuildElicitRequest_uses_untitled_single_select_enum_with_four_choices_and_no_default()
        {
            var req = SyncApprovalSession.BuildElicitRequest("Synchronize model?");
            Assert.Equal("form", req.Mode);
            Assert.Equal("Synchronize model?", req.Message);
            Assert.NotNull(req.RequestedSchema);
            Assert.Single(req.RequestedSchema.Properties);
            Assert.Equal(new[] { SyncApprovalSession.DecisionField }, req.RequestedSchema.Required);

            var field = Assert.IsType<ElicitRequestParams.UntitledSingleSelectEnumSchema>(
                req.RequestedSchema.Properties[SyncApprovalSession.DecisionField]);
            Assert.Equal("Sync permission", field.Title);
            Assert.Equal(
                new[]
                {
                    SyncApprovalSession.AllowChoice,
                    SyncApprovalSession.AllowProjectChoice,
                    SyncApprovalSession.AllowAllChoice,
                    SyncApprovalSession.DeclineChoice
                },
                field.Enum);
            Assert.Null(field.Default);
        }

        [Fact]
        public void SupportsFormElicitation_handles_form_empty_and_url_only_capabilities()
        {
            Assert.False(SyncApprovalSession.SupportsFormElicitation(null));
            Assert.True(SyncApprovalSession.SupportsFormElicitation(new ElicitationCapability { Form = new FormElicitationCapability() }));
            // Empty elicitation: {} implies form mode per MCP spec.
            Assert.True(SyncApprovalSession.SupportsFormElicitation(new ElicitationCapability()));
            // URL-only elicitation cannot show a form prompt.
            Assert.False(SyncApprovalSession.SupportsFormElicitation(new ElicitationCapability { Url = new UrlElicitationCapability() }));
            Assert.True(SyncApprovalSession.SupportsFormElicitation(new ElicitationCapability
            {
                Form = new FormElicitationCapability(),
                Url = new UrlElicitationCapability()
            }));
        }

        [Fact]
        public void Pending_session_is_single_use_session_scoped_and_expires_after_ttl()
        {
            var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
            var store = new SyncApprovalSession(() => now);

            var token = store.Store(new SyncApprovalSession.PendingSyncApproval
            {
                SessionId = "sess-a",
                TargetId = "revit-2024-1234",
                IncidentId = "inc_1",
                ModelScopeKey = "model_1",
                Action = "sync",
                Comment = "check",
                OriginalErrorResponse = "{}"
            });

            Assert.Equal(64, token.Length);
            // Wrong session does not consume or succeed.
            Assert.False(store.TryConsume(token, "sess-b", out _));
            // Right session consumes once.
            Assert.True(store.TryConsume(token, "sess-a", out var entry));
            Assert.Equal("inc_1", entry.IncidentId);
            // Replay fails.
            Assert.False(store.TryConsume(token, "sess-a", out _));

            // Expiry check (10-minute TTL).
            var expiringToken = store.Store(new SyncApprovalSession.PendingSyncApproval
            {
                SessionId = "sess-a",
                TargetId = "revit-2024-1234",
                IncidentId = "inc_2",
                ModelScopeKey = "model_1",
                Action = "sync",
                OriginalErrorResponse = "{}"
            });
            now = now.AddMinutes(10).AddSeconds(1);
            Assert.False(store.TryConsume(expiringToken, "sess-a", out _));
        }

        [Fact]
        public void TryExtractBlockedSync_accepts_preflight_and_legacy_blocked_synchronize_responses()
        {
            Assert.True(SyncApprovalSession.TryExtractBlockedSync(PreflightSyncEnvelope(), out var preflight));
            Assert.Equal("appr_sync_01", preflight.ApprovalId);
            Assert.Null(preflight.IncidentId);
            Assert.Equal("msk_tower", preflight.ModelScopeKey);
            Assert.Equal("Tower_Local", preflight.ModelTitle);
            Assert.Equal("Tower_Central.rvt", preflight.CentralFileName);

            Assert.True(SyncApprovalSession.TryExtractBlockedSync(BlockedSyncEnvelope(), out var prompt));
            Assert.Equal("inc_sync_01", prompt.IncidentId);
            Assert.Null(prompt.ApprovalId);
            Assert.Equal("msk_tower", prompt.ModelScopeKey);
            Assert.Equal("Tower_Local", prompt.ModelTitle);
            Assert.Equal("Tower_Central.rvt", prompt.CentralFileName);

            // Non-synchronize action is ignored (rule E1).
            var openEnvelope = JObject.Parse(BlockedSyncEnvelope());
            openEnvelope["_failure"]["nativeApproval"]["action"] = "open";
            Assert.False(SyncApprovalSession.TryExtractBlockedSync(openEnvelope.ToString(), out _));

            // Success response is ignored.
            Assert.False(SyncApprovalSession.TryExtractBlockedSync(
                new JObject { ["success"] = true }.ToString(), out _));
        }

        [Theory]
        [InlineData(SyncApprovalSession.AllowChoice, "native_grant")]
        [InlineData(SyncApprovalSession.AllowProjectChoice, "allow_project")]
        [InlineData(SyncApprovalSession.AllowAllChoice, "allow_all")]
        public async Task Mrtr_preflight_allow_choices_set_elicitation_capable_and_forward_approval_id(string choice, string expectedDecision)
        {
            var calls = new List<(bool ElicitationCapable, JObject NativeApproval, string Client)>();

            await RunWithMcpClientAsync(
                clientName: "antigravity-client",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) => ValueTask.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        [SyncApprovalSession.DecisionField] = JsonSerializer.SerializeToElement(choice)
                    }
                }),
                addInSupportsNativeApproval: true,
                targetId: "revit-2027-59128",
                sendHandler: (cmd, args) =>
                {
                    var ctx = TargetCallContext.Current;
                    calls.Add((ctx?.ElicitationCapable == true, ctx?.NativeApproval?.DeepClone() as JObject, ctx?.ClientName));
                    if (calls.Count == 1)
                        return JObject.Parse(PreflightSyncEnvelope());
                    return new JObject
                    {
                        ["success"] = true,
                        ["data"] = new JObject { ["action"] = "sync", ["synced"] = true }
                    };
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object> { ["action"] = "sync", ["comment"] = "Level 2 doors" },
                        cancellationToken: ct);

                    Assert.Equal(2, calls.Count);
                    Assert.True(calls[0].ElicitationCapable);
                    Assert.Null(calls[0].NativeApproval);
                    Assert.False(calls[1].ElicitationCapable);
                    Assert.NotNull(calls[1].NativeApproval);
                    Assert.Equal("appr_sync_01", calls[1].NativeApproval.Value<string>("approval_id"));
                    Assert.Null(calls[1].NativeApproval["incident_id"]);
                    Assert.Equal(expectedDecision, calls[1].NativeApproval.Value<string>("decision"));
                    Assert.Equal("antigravity-client", calls[1].NativeApproval.Value<string>("client"));
                    Assert.Contains("\"synced\": true", ExtractText(result));
                });
        }

        [Fact]
        public async Task Mrtr_preflight_cancel_falls_back_to_revit_issues_without_elicitation_capable()
        {
            var calls = new List<(bool ElicitationCapable, JObject NativeApproval)>();

            await RunWithMcpClientAsync(
                clientName: "claude-code",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
                addInSupportsNativeApproval: true,
                targetId: "revit-2027-59128",
                sendHandler: (cmd, args) =>
                {
                    var ctx = TargetCallContext.Current;
                    calls.Add((ctx?.ElicitationCapable == true, ctx?.NativeApproval?.DeepClone() as JObject));
                    return calls.Count == 1
                        ? JObject.Parse(PreflightSyncEnvelope())
                        : JObject.Parse(BlockedSyncEnvelope());
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object> { ["action"] = "sync" },
                        cancellationToken: ct);

                    Assert.Equal(2, calls.Count);
                    Assert.True(calls[0].ElicitationCapable);
                    Assert.False(calls[1].ElicitationCapable);
                    Assert.Null(calls[1].NativeApproval);
                    var text = ExtractText(result);
                    Assert.Contains("REVIT_OPERATION_REQUIRES_USER", text);
                    Assert.Contains("inc_sync_01", text);
                });
        }

        [Fact]
        public async Task Mrtr_allow_once_elicits_in_client_and_forwards_native_grant_on_retry()
        {
            ElicitRequestParams capturedElicit = null;
            var calls = new List<(string Command, JObject NativeApproval, string Client)>();

            await RunWithMcpClientAsync(
                clientName: "claude-code",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) =>
                {
                    capturedElicit = req;
                    return ValueTask.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, JsonElement>
                        {
                            [SyncApprovalSession.DecisionField] = JsonSerializer.SerializeToElement(SyncApprovalSession.AllowChoice)
                        }
                    });
                },
                addInSupportsNativeApproval: true,
                targetId: "revit-2024-4200",
                sendHandler: (cmd, args) =>
                {
                    var native = TargetCallContext.Current?.NativeApproval?.DeepClone() as JObject;
                    calls.Add((cmd, native, TargetCallContext.Current?.ClientName));
                    if (calls.Count == 1)
                        return JObject.Parse(BlockedSyncEnvelope());
                    return new JObject
                    {
                        ["success"] = true,
                        ["data"] = new JObject { ["action"] = "sync", ["synchronized"] = true }
                    };
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object>
                        {
                            ["action"] = "sync",
                            ["comment"] = "Level 2 doors",
                            ["relinquish_user_worksets"] = false
                        },
                        cancellationToken: ct);

                    Assert.NotNull(capturedElicit);
                    Assert.Equal("form", capturedElicit.Mode);
                    Assert.Contains("Tower_Local", capturedElicit.Message);
                    Assert.Contains("Tower_Central.rvt", capturedElicit.Message);
                    Assert.Contains("Level 2 doors", capturedElicit.Message);
                    var enumSchema = Assert.IsType<ElicitRequestParams.UntitledSingleSelectEnumSchema>(
                        capturedElicit.RequestedSchema.Properties[SyncApprovalSession.DecisionField]);
                    Assert.Null(enumSchema.Default);

                    Assert.Equal(2, calls.Count);
                    Assert.Null(calls[0].NativeApproval);
                    Assert.NotNull(calls[1].NativeApproval);
                    Assert.Equal("inc_sync_01", calls[1].NativeApproval.Value<string>("incident_id"));
                    Assert.Equal("native_grant", calls[1].NativeApproval.Value<string>("decision"));
                    Assert.Equal("claude-code", calls[1].NativeApproval.Value<string>("client"));

                    var text = ExtractText(result);
                    Assert.Contains("\"synchronized\": true", text);
                });
        }

        [Theory]
        [InlineData("accept_decline_choice")]
        [InlineData("decline_action")]
        public async Task Mrtr_decline_forwards_abandon_and_returns_sync_declined(string mode)
        {
            var calls = new List<JObject>();

            await RunWithMcpClientAsync(
                clientName: "codex-mcp-client",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) =>
                {
                    if (mode == "decline_action")
                        return ValueTask.FromResult(new ElicitResult { Action = "decline" });
                    return ValueTask.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, JsonElement>
                        {
                            [SyncApprovalSession.DecisionField] = JsonSerializer.SerializeToElement(SyncApprovalSession.DeclineChoice)
                        }
                    });
                },
                addInSupportsNativeApproval: true,
                targetId: "revit-2024-4200",
                sendHandler: (cmd, args) =>
                {
                    var native = TargetCallContext.Current?.NativeApproval?.DeepClone() as JObject;
                    calls.Add(native);
                    if (calls.Count == 1)
                        return JObject.Parse(BlockedSyncEnvelope());
                    return new JObject
                    {
                        ["success"] = false,
                        ["declined"] = true,
                        ["error"] = "SYNC_DECLINED: The user declined to synchronize with central."
                    };
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object> { ["action"] = "sync" },
                        cancellationToken: ct);

                    Assert.Equal(2, calls.Count);
                    Assert.Null(calls[0]);
                    Assert.Equal("abandon", calls[1].Value<string>("decision"));
                    Assert.Equal("inc_sync_01", calls[1].Value<string>("incident_id"));
                    Assert.Equal("codex-mcp-client", calls[1].Value<string>("client"));

                    var text = ExtractText(result);
                    Assert.Contains("SYNC_DECLINED", text);
                });
        }

        [Theory]
        [InlineData("cancel")]
        [InlineData("accept_empty")]
        public async Task Mrtr_cancel_or_empty_accept_falls_back_to_original_revit_issues_response(string mode)
        {
            var callCount = 0;

            await RunWithMcpClientAsync(
                clientName: "antigravity-client",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) =>
                {
                    if (mode == "cancel")
                        return ValueTask.FromResult(new ElicitResult { Action = "cancel" });
                    return ValueTask.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, JsonElement>()
                    });
                },
                addInSupportsNativeApproval: true,
                targetId: "revit-2024-4200",
                sendHandler: (cmd, args) =>
                {
                    callCount++;
                    return JObject.Parse(BlockedSyncEnvelope());
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object> { ["action"] = "sync" },
                        cancellationToken: ct);

                    // Must NOT make a second call to Revit; leaves incident open for History -> Issues.
                    Assert.Equal(1, callCount);
                    var text = ExtractText(result);
                    Assert.Contains("REVIT_OPERATION_REQUIRES_USER", text);
                    Assert.Contains("inc_sync_01", text);
                });
        }

        [Fact]
        public async Task Target_switch_before_allow_returns_approval_stale_without_calling_revit()
        {
            var callCount = 0;

            await RunWithMcpClientAsync(
                clientName: "claude-code",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) =>
                {
                    // Simulate pinned target changing to a different Revit PID while the prompt was open.
                    ToolGateway.NativeApprovalTargetIdOverrideForTests = "revit-2026-9999";
                    return ValueTask.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, JsonElement>
                        {
                            [SyncApprovalSession.DecisionField] = JsonSerializer.SerializeToElement(SyncApprovalSession.AllowChoice)
                        }
                    });
                },
                addInSupportsNativeApproval: true,
                targetId: "revit-2024-4200",
                sendHandler: (cmd, args) =>
                {
                    callCount++;
                    return JObject.Parse(BlockedSyncEnvelope());
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object> { ["action"] = "sync" },
                        cancellationToken: ct);

                    Assert.Equal(1, callCount);
                    var text = ExtractText(result);
                    Assert.Contains("APPROVAL_STALE", text);
                });
        }

        [Theory]
        [InlineData("no_elicitation_capability", true)]
        [InlineData("url_only_elicitation", true)]
        [InlineData("older_addin_without_capability", false)]
        public async Task Unsupported_client_or_older_addin_falls_back_immediately_without_eliciting(string scenario, bool addInSupports)
        {
            var elicitCalled = false;
            var caps = scenario switch
            {
                "no_elicitation_capability" => new ClientCapabilities(),
                "url_only_elicitation" => new ClientCapabilities { Elicitation = new ElicitationCapability { Url = new UrlElicitationCapability() } },
                _ => FormCapabilities()
            };

            await RunWithMcpClientAsync(
                clientName: "fallback-client",
                capabilities: caps,
                elicitHandler: (req, ct) =>
                {
                    elicitCalled = true;
                    return ValueTask.FromResult(new ElicitResult { Action = "cancel" });
                },
                addInSupportsNativeApproval: addInSupports,
                targetId: "revit-2024-4200",
                sendHandler: (cmd, args) => JObject.Parse(BlockedSyncEnvelope()),
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object> { ["action"] = "sync" },
                        cancellationToken: ct);

                    Assert.False(elicitCalled);
                    Assert.Contains("REVIT_OPERATION_REQUIRES_USER", ExtractText(result));
                });
        }

        [Theory]
        [InlineData("save")]
        [InlineData("save_as")]
        public async Task Save_and_save_as_never_trigger_sync_elicitation(string action)
        {
            var elicitCalled = false;

            await RunWithMcpClientAsync(
                clientName: "claude-code",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) =>
                {
                    elicitCalled = true;
                    return ValueTask.FromResult(new ElicitResult { Action = "cancel" });
                },
                addInSupportsNativeApproval: true,
                targetId: "revit-2024-4200",
                sendHandler: (cmd, args) => JObject.Parse(BlockedSyncEnvelope()),
                run: async (client, ct) =>
                {
                    var toolArgs = new Dictionary<string, object> { ["action"] = action };
                    if (action == "save_as")
                        toolArgs["save_as_path"] = @"C:\Temp\copy.rvt";
                    await client.CallToolAsync("revit_save_sync", toolArgs, cancellationToken: ct);
                    Assert.False(elicitCalled);
                });
        }

        [Theory]
        [InlineData("2025-11-25")]
        [InlineData("2025-06-18")]
        public async Task Legacy_2025_protocol_with_form_elicitation_translates_and_completes_sync(string protocolVersion)
        {
            var originalSend = ToolGateway.SendOverride;
            var originalConfig = ServerState.Config;
            var originalCap = ToolGateway.NativeApprovalCapabilityOverrideForTests;
            var originalTarget = ToolGateway.NativeApprovalTargetIdOverrideForTests;

            SyncApprovalSession.Shared.Clear();
            var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
            ServerState.Config = config;
            ToolGateway.NativeApprovalCapabilityOverrideForTests = true;
            ToolGateway.NativeApprovalTargetIdOverrideForTests = "revit-2024-4200";
            var calls = new List<JObject>();
            ToolGateway.SendOverride = (cmd, args, timeout) =>
            {
                calls.Add(TargetCallContext.Current?.NativeApproval?.DeepClone() as JObject);
                if (calls.Count == 1)
                    return Task.FromResult(JObject.Parse(BlockedSyncEnvelope()));
                return Task.FromResult(new JObject
                {
                    ["success"] = true,
                    ["data"] = new JObject { ["action"] = "sync", ["synchronized"] = true }
                });
            };

            var pipeName = "rvt-elicit-2025-" + Guid.NewGuid().ToString("N");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(serverPipe.WaitForConnectionAsync(cts.Token), clientPipe.ConnectAsync(cts.Token));

            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            var mcp = builder.Services
                .AddMcpServer(Program.ConfigureMcpServerOptions)
                .WithStreamServerTransport(serverPipe, serverPipe);
            Program.RegisterMcpSurfaceWithTransport(mcp, ToolsetFilter.Resolve(config), config, "stdio");

            using var host = builder.Build();
            await host.StartAsync(cts.Token);
            using var reader = new StreamReader(clientPipe, System.Text.Encoding.UTF8, false, 1024, leaveOpen: true);
            using var writer = new StreamWriter(clientPipe, new System.Text.UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            try
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "initialize",
                    @params = new
                    {
                        protocolVersion,
                        capabilities = new { elicitation = new { form = new { } } },
                        clientInfo = new { name = "legacy-2025-client", version = "1.0" }
                    }
                }));
                var initLine = await reader.ReadLineAsync(cts.Token);
                Assert.Contains(protocolVersion, initLine);
                await writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");

                await writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 2,
                    method = "tools/call",
                    @params = new
                    {
                        name = "revit_save_sync",
                        arguments = new { action = "sync" }
                    }
                }));
                // Over stateful stdio, SDK 2.5.0 translates InputRequiredException into legacy elicitation/create for 2025-11-25 clients!
                var elicitLine = await reader.ReadLineAsync(cts.Token);
                Assert.NotNull(elicitLine);
                var elicitReq = JObject.Parse(elicitLine);
                Assert.Equal("elicitation/create", elicitReq.Value<string>("method"));
                Assert.Contains("Tower_Central.rvt", elicitReq["params"]?.Value<string>("message"));

                // Client replies to elicitation/create with "Allow this sync once".
                await writer.WriteLineAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = elicitReq["id"],
                    ["result"] = new JObject
                    {
                        ["action"] = "accept",
                        ["content"] = new JObject { [SyncApprovalSession.DecisionField] = SyncApprovalSession.AllowChoice }
                    }
                }.ToString(Newtonsoft.Json.Formatting.None));

                var finalLine = await reader.ReadLineAsync(cts.Token);
                Assert.NotNull(finalLine);
                Assert.Contains("synchronized", finalLine);
                Assert.Equal(2, calls.Count);
                Assert.Equal("native_grant", calls[1]?.Value<string>("decision"));
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
                ToolGateway.SendOverride = originalSend;
                ServerState.Config = originalConfig;
                ToolGateway.NativeApprovalCapabilityOverrideForTests = originalCap;
                ToolGateway.NativeApprovalTargetIdOverrideForTests = originalTarget;
                SyncApprovalSession.Shared.Clear();
            }
        }

        [Fact]
        public async Task Stale_or_unknown_request_state_returns_approval_stale_without_calling_revit()
        {
            var callCount = 0;

            await RunWithMcpClientAsync(
                clientName: "claude-code",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
                addInSupportsNativeApproval: true,
                targetId: "revit-2024-4200",
                sendHandler: (cmd, args) =>
                {
                    callCount++;
                    return JObject.Parse(BlockedSyncEnvelope());
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        new CallToolRequestParams
                        {
                            Name = "revit_save_sync",
                            Arguments = new Dictionary<string, JsonElement>
                            {
                                ["action"] = JsonSerializer.SerializeToElement("sync")
                            },
                            RequestState = "0000000000000000000000000000000000000000000000000000000000000000"
                        },
                        ct);

                    Assert.Equal(0, callCount);
                    Assert.Contains("APPROVAL_STALE", ExtractText(result));
                });
        }

        [Fact]
        public async Task Changed_arguments_on_mrtr_retry_return_approval_stale_without_calling_revit()
        {
            var callCount = 0;

            await RunWithMcpClientAsync(
                clientName: "antigravity-client",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
                addInSupportsNativeApproval: true,
                targetId: "revit-2027-59128",
                sendHandler: (cmd, args) =>
                {
                    callCount++;
                    return JObject.Parse(PreflightSyncEnvelope());
                },
                run: async (client, ct) =>
                {
                    var stateToken = SyncApprovalSession.Shared.Store(new SyncApprovalSession.PendingSyncApproval
                    {
                        SessionId = "stdio",
                        TargetId = "revit-2027-59128",
                        ApprovalId = "appr_sync_01",
                        ModelScopeKey = "msk_tower",
                        Action = "sync",
                        Comment = "Original comment",
                        RelinquishUserWorksets = false,
                        AllowFormatUpgrade = false,
                        OriginalErrorResponse = PreflightSyncEnvelope()
                    });
                    var result = await client.CallToolAsync(
                        new CallToolRequestParams
                        {
                            Name = "revit_save_sync",
                            Arguments = new Dictionary<string, JsonElement>
                            {
                                ["action"] = JsonSerializer.SerializeToElement("sync"),
                                ["comment"] = JsonSerializer.SerializeToElement("Tampered comment")
                            },
                            RequestState = stateToken
                        },
                        ct);

                    Assert.Equal(0, callCount);
                    var text = ExtractText(result);
                    Assert.Contains("APPROVAL_STALE", text);
                    Assert.Contains("arguments changed", text);
                });
        }

        [Theory]
        [InlineData(true, "revit-2027-99999")]
        [InlineData(false, "revit-2027-59128")]
        public async Task Declined_after_target_switch_or_downgrade_returns_sync_declined_without_calling_revit_or_leaking_preflight(
            bool targetSupportsNative,
            string targetIdOnTurn2)
        {
            var calls = 0;

            await RunWithMcpClientAsync(
                clientName: "antigravity-client",
                capabilities: FormCapabilities(),
                elicitHandler: (req, ct) =>
                {
                    ToolGateway.NativeApprovalCapabilityOverrideForTests = targetSupportsNative;
                    ToolGateway.NativeApprovalTargetIdOverrideForTests = targetIdOnTurn2;
                    return ValueTask.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, JsonElement>
                        {
                            [SyncApprovalSession.DecisionField] = JsonSerializer.SerializeToElement(SyncApprovalSession.DeclineChoice)
                        }
                    });
                },
                addInSupportsNativeApproval: true,
                targetId: "revit-2027-59128",
                sendHandler: (cmd, args) =>
                {
                    calls++;
                    return JObject.Parse(PreflightSyncEnvelope());
                },
                run: async (client, ct) =>
                {
                    var result = await client.CallToolAsync(
                        "revit_save_sync",
                        new Dictionary<string, object> { ["action"] = "sync" },
                        cancellationToken: ct);

                    Assert.Equal(1, calls);
                    var text = ExtractText(result);
                    Assert.Contains("SYNC_DECLINED", text);
                    Assert.DoesNotContain("awaiting_approval", text);
                    Assert.DoesNotContain("SYNC_APPROVAL_REQUIRED", text);
                    var parsed = JObject.Parse(text);
                    Assert.True(parsed.Value<bool>("declined"));
                });
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Native_approval_reaches_real_pipe_transport_only_when_capability_published(bool hasCapability)
        {
            var root = Path.Combine(Path.GetTempPath(), "rvt-elicit-wire-" + Guid.NewGuid().ToString("N"));
            var oldDir = ServerAuthToken.DiscoveryDirOverride;
            var oldYear = PluginAuthToken.RevitVersion;
            var oldConfig = ServerState.Config;
            var oldSend = ToolGateway.SendOverride;
            var oldCap = ToolGateway.NativeApprovalCapabilityOverrideForTests;
            Directory.CreateDirectory(root);
            var nativeDir = Path.Combine(root, "native");
            Directory.CreateDirectory(nativeDir);
            var pipeName = "rvt-native-approval-" + Guid.NewGuid().ToString("N");
            using var transport = new PipeTransportServer(nativeDir, null, pipeName);
            var requests = new ConcurrentQueue<JObject>();
            try
            {
                ToolGateway.SendOverride = null;
                ToolGateway.NativeApprovalCapabilityOverrideForTests = null;
                ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
                ServerAuthToken.DiscoveryDirOverride = root;
                PluginAuthToken.RevitVersion = "2024";
                RevitTargetBinding.ResetForTests(new StaticProcessProbe(Environment.ProcessId), TargetSelector.Auto);
                ToolGateway.CloseConnection();

                transport.Start((line, completion) =>
                {
                    var req = JObject.Parse(line);
                    requests.Enqueue(req);
                    var docTarget = new JObject
                    {
                        ["pid"] = Environment.ProcessId,
                        ["target_id"] = $"revit-2024-{Environment.ProcessId}",
                        ["document_id"] = "doc-sync-wire-1",
                        ["document_title"] = "Tower_Local",
                        ["has_document"] = true,
                        ["is_home"] = false
                    };
                    completion.SetResult(new JObject
                    {
                        ["id"] = req.Value<string>("id"),
                        ["success"] = true,
                        ["data"] = new JObject { ["ok"] = true, ["viewName"] = "Level 1" },
                        ["_target"] = docTarget
                    }.ToString(Newtonsoft.Json.Formatting.None));
                });

                var caps = new JArray("tool_catalog", "controlled_failures_v1", "document_target_v1");
                if (hasCapability) caps.Add("native_approval_v1");
                var probe = new StaticProcessProbe(Environment.ProcessId);
                RevitTargetBinding.ResetForTests(probe, TargetSelector.Auto);
                var desc = new JObject
                {
                    ["schema_version"] = 3,
                    ["host_app"] = "revit",
                    ["target_id"] = $"revit-2024-{Environment.ProcessId}",
                    ["pid"] = Environment.ProcessId,
                    ["process_start_utc"] = probe.StartUtc.ToString("O"),
                    ["host_year"] = 2024,
                    ["transport"] = "pipe",
                    ["pipe_name"] = pipeName,
                    ["auth_token"] = PluginAuthToken.Current,
                    ["capabilities"] = caps
                };
                File.WriteAllText(Path.Combine(root, $"revit-2024-{Environment.ProcessId}.json"), desc.ToString(Newtonsoft.Json.Formatting.Indented));

                // Pin and verify the active target document so writes are permitted.
                var verified = JObject.Parse(await MetaTools.SwitchTarget($"pid:{Environment.ProcessId}", verify: true));
                Assert.True(verified.Value<bool>("ok"), verified.ToString());
                Assert.Equal(hasCapability, ToolGateway.CurrentTargetSupportsNativeApproval(out var boundId));
                Assert.Equal($"revit-2024-{Environment.ProcessId}", boundId);

                var ctx = TargetCallContext.Begin();
                ctx.ElicitationCapable = true;
                ctx.NativeApproval = new JObject
                {
                    ["incident_id"] = "inc_wire_01",
                    ["decision"] = "native_grant",
                    ["client"] = "claude-code"
                };
                try
                {
                    var response = await ToolGateway.SendToRevit("save_sync", new { action = "sync" }, timeoutSeconds: 15);
                    if (hasCapability)
                    {
                        Assert.True(response.Value<bool>("ok"), response.ToString());
                        var saveReq = requests.Last(r => r.Value<string>("command") == "save_sync");
                        Assert.True(saveReq.Value<bool?>("elicitation_capable") == true);
                        Assert.Equal("inc_wire_01", saveReq["native_approval"]?.Value<string>("incident_id"));
                        Assert.Equal("native_grant", saveReq["native_approval"]?.Value<string>("decision"));
                        Assert.Equal("claude-code", saveReq["native_approval"]?.Value<string>("client"));
                    }
                    else
                    {
                        Assert.False(response.Value<bool>("success"));
                        Assert.Contains("PAIRING_REQUIRED", response.Value<string>("error"));
                        Assert.DoesNotContain(requests, r => r.Value<string>("command") == "save_sync");
                    }
                }
                finally
                {
                    TargetCallContext.End(ctx);
                }
            }
            finally
            {
                ToolGateway.CloseConnection();
                transport.Stop();
                ServerAuthToken.DiscoveryDirOverride = oldDir;
                PluginAuthToken.RevitVersion = oldYear;
                ServerState.Config = oldConfig;
                ToolGateway.SendOverride = oldSend;
                ToolGateway.NativeApprovalCapabilityOverrideForTests = oldCap;
                RevitTargetBinding.ResetForTests();
                if (Directory.Exists(root)) try { Directory.Delete(root, true); } catch { }
            }
        }

        [Fact]
        public void Session_distinguishes_10_minute_timeout_from_unknown_token_and_treats_timeout_as_declined()
        {
            var now = new DateTimeOffset(2026, 12, 26, 5, 0, 0, TimeSpan.Zero);
            var session = new SyncApprovalSession(() => now);
            var token = session.Store(new SyncApprovalSession.PendingSyncApproval
            {
                SessionId = "s1",
                ApprovalId = "appr_timeout_1",
                Action = "sync"
            });

            // Before TTL expires: consumes normally.
            var fresh = session.Store(new SyncApprovalSession.PendingSyncApproval
            {
                SessionId = "s1",
                ApprovalId = "appr_fresh_1",
                Action = "sync"
            });
            Assert.True(session.TryConsume(fresh, "s1", out _, out var expired));
            Assert.False(expired);
            // Replaying an already-consumed token is stale, NOT timed out.
            Assert.False(session.TryConsume(fresh, "s1", out _, out expired));
            Assert.False(expired);

            // After 10 minutes: TryConsume reports expired == true so server treats it as SYNC_DECLINED (timed out).
            now = now.AddMinutes(10).AddSeconds(1);
            Assert.False(session.TryConsume(token, "s1", out _, out expired));
            Assert.True(expired);

            var response = JObject.Parse(SyncApprovalSession.ApprovalTimedOutResponse());
            Assert.False(response.Value<bool>("success"));
            Assert.True(response.Value<bool>("declined"));
            Assert.True(response.Value<bool>("timed_out"));
            Assert.Contains("SYNC_DECLINED", response.Value<string>("error"));
            Assert.Contains("10 minutes", response.Value<string>("error"));

            var prompt = SyncApprovalSession.BuildPromptMessage("Tower_Local", "Tower_Central.rvt", null, false);
            Assert.Contains("10m", prompt);
            Assert.Contains("declined", prompt);
        }

        [Fact]
        public void ToolGateway_InterpretResponse_preserves_preflight_and_decline_sync_metadata()
        {
            var rawPreflight = JObject.Parse(PreflightSyncEnvelope());
            rawPreflight["_target"] = new JObject { ["target_id"] = "revit-2027-1234" };
            var interpreted = ToolGateway.InterpretResponse(rawPreflight);

            Assert.True(interpreted.Value<bool?>("awaiting_approval") == true);
            Assert.NotNull(interpreted["nativeApproval"]);
            Assert.True(SyncApprovalSession.TryExtractBlockedSync(interpreted.ToString(), out var prompt));
            Assert.Equal("appr_sync_01", prompt.ApprovalId);
            Assert.Equal("msk_tower", prompt.ModelScopeKey);
            Assert.Equal("Tower_Local", prompt.ModelTitle);
            Assert.Equal("Tower_Central.rvt", prompt.CentralFileName);

            var rawDecline = new JObject
            {
                ["success"] = false,
                ["error"] = "SYNC_DECLINED: Sync approval timed out after 10 minutes.",
                ["declined"] = true,
                ["stale"] = false,
                ["timed_out"] = true,
                ["_target"] = new JObject { ["target_id"] = "revit-2027-1234" }
            };
            var interpretedDecline = ToolGateway.InterpretResponse(rawDecline);
            Assert.True(interpretedDecline.Value<bool?>("declined") == true);
            Assert.True(interpretedDecline.Value<bool?>("timed_out") == true);
            Assert.False(interpretedDecline.Value<bool?>("stale") == true);
        }

        private sealed class StaticProcessProbe : IProcessProbe
        {
            private readonly int _pid;
            public readonly DateTime StartUtc = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
            public StaticProcessProbe(int pid) => _pid = pid;
            public ProcessProbeResult Probe(int pid) =>
                pid == _pid
                    ? new ProcessProbeResult(ProcessState.Running, StartUtc, "Autodesk Revit 2024 - [Tower_Local]")
                    : new ProcessProbeResult(ProcessState.NotFound, null, null);
        }

        private static ClientCapabilities FormCapabilities() =>
            new ClientCapabilities
            {
                Elicitation = new ElicitationCapability { Form = new FormElicitationCapability() }
            };

        private static string PreflightSyncEnvelope() =>
            new JObject
            {
                ["success"] = false,
                ["awaiting_approval"] = true,
                ["error"] = "SYNC_APPROVAL_REQUIRED: Waiting for user sync approval in MCP client.",
                ["nativeApproval"] = new JObject
                {
                    ["action"] = "synchronize",
                    ["approvalId"] = "appr_sync_01",
                    ["modelScopeKey"] = "msk_tower",
                    ["modelTitle"] = "Tower_Local",
                    ["centralFileName"] = "Tower_Central.rvt"
                }
            }.ToString();

        private static string BlockedSyncEnvelope() =>
            new JObject
            {
                ["success"] = false,
                ["error"] = "REVIT_OPERATION_REQUIRES_USER: Synchronize with central must be allowed once in Revit (History > Issues).",
                ["_failure"] = new JObject
                {
                    ["incidentIds"] = new JArray("inc_sync_01"),
                    ["nativeApproval"] = new JObject
                    {
                        ["action"] = "synchronize",
                        ["incidentId"] = "inc_sync_01",
                        ["modelScopeKey"] = "msk_tower",
                        ["modelTitle"] = "Tower_Local",
                        ["centralFileName"] = "Tower_Central.rvt"
                    }
                }
            }.ToString();

        private static string ExtractText(CallToolResult result) =>
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

        private static async Task RunWithMcpClientAsync(
            string clientName,
            ClientCapabilities capabilities,
            Func<ElicitRequestParams, CancellationToken, ValueTask<ElicitResult>> elicitHandler,
            bool addInSupportsNativeApproval,
            string targetId,
            Func<string, object, JObject> sendHandler,
            Func<McpClient, CancellationToken, Task> run,
            string protocolVersion = null)
        {
            var originalSend = ToolGateway.SendOverride;
            var originalConfig = ServerState.Config;
            var originalCap = ToolGateway.NativeApprovalCapabilityOverrideForTests;
            var originalTarget = ToolGateway.NativeApprovalTargetIdOverrideForTests;

            SyncApprovalSession.Shared.Clear();
            var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
            ServerState.Config = config;
            ToolGateway.NativeApprovalCapabilityOverrideForTests = addInSupportsNativeApproval;
            ToolGateway.NativeApprovalTargetIdOverrideForTests = targetId;
            ToolGateway.SendOverride = (cmd, args, timeout) => Task.FromResult(sendHandler(cmd, args));

            var pipeName = "rvt-elicit-" + Guid.NewGuid().ToString("N");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(serverPipe.WaitForConnectionAsync(cts.Token), clientPipe.ConnectAsync(cts.Token));

            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            var mcp = builder.Services
                .AddMcpServer(Program.ConfigureMcpServerOptions)
                .WithStreamServerTransport(serverPipe, serverPipe);
            Program.RegisterMcpSurfaceWithTransport(mcp, ToolsetFilter.Resolve(config), config, "stdio");

            using var host = builder.Build();
            await host.StartAsync(cts.Token);
            try
            {
                var clientOptions = new McpClientOptions
                {
                    ClientInfo = new Implementation { Name = clientName, Version = "1.0.0" },
                    ProtocolVersion = protocolVersion,
                    Capabilities = capabilities,
                    Handlers = capabilities?.Elicitation != null
                        ? new McpClientHandlers { ElicitationHandler = elicitHandler }
                        : new McpClientHandlers()
                };
                await using var client = await McpClient.CreateAsync(
                    new StreamClientTransport(clientPipe, clientPipe),
                    clientOptions,
                    cancellationToken: cts.Token);

                await run(client, cts.Token);
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
                ToolGateway.SendOverride = originalSend;
                ServerState.Config = originalConfig;
                ToolGateway.NativeApprovalCapabilityOverrideForTests = originalCap;
                ToolGateway.NativeApprovalTargetIdOverrideForTests = originalTarget;
                SyncApprovalSession.Shared.Clear();
            }
        }
    }
}
