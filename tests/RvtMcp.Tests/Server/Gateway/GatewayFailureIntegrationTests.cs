using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Targeting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Server.Memory;
using Xunit;
using ServerAuthToken = RvtMcp.Server.AuthToken;
using PluginAuthToken = RvtMcp.Plugin.AuthToken;
using TargetException = RvtMcp.Server.TargetException;

namespace RvtMcp.Tests
{
    [Collection("ServerStateConfig")]
    public sealed class GatewayFailureIntegrationTests : IDisposable
    {
        private const int Pid = 474747;
        private static readonly DateTime Start = new DateTime(2026, 10, 8, 8, 0, 0, DateTimeKind.Utc);
        // Hang guard for a pending request to finish after its final frame (or cancellation) reaches the gateway.
        // Locally this takes about 0.1 s; a loaded CI runner once needed more than 3 s. It is not a latency check.
        private static readonly TimeSpan ExecutionWait = TimeSpan.FromSeconds(9);
        private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-gateway-failure-" + Guid.NewGuid().ToString("N"));
        private readonly string _oldDir = ServerAuthToken.DiscoveryDirOverride;
        private readonly string _oldCatalogRoot = RevitMessageLookup.RootOverride;
        private readonly RvtMcpConfig _oldConfig = ServerState.Config;
        private readonly RvtMcp.ToolCatalog.ToolCatalog _oldCatalog = ServerState.ToolCatalog;
        private readonly Func<string, object, int?, Task<JObject>> _oldSend = ToolGateway.SendOverride;
        private readonly ChangeHistoryStore _oldHistory = ToolGateway.History;
        private readonly Func<FailureLedgerStore> _oldLedger = FailureTools.StoreFactory;
        private readonly FakeProbe _probe = new FakeProbe();
        private readonly RvtMcpConfig _config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableChangeHistory = false };
        private DialogDocumentContext _dialogContext;
        private readonly FailureLedgerStore _ledger;

        public GatewayFailureIntegrationTests()
        {
            Directory.CreateDirectory(_root);
            ServerAuthToken.DiscoveryDirOverride = _root;
            RevitMessageLookup.RootOverride = _root;
            ToolGateway.ResetForTests();
            ToolGateway.SendOverride = null;
            ToolGateway.History = new ChangeHistoryStore(Path.Combine(_root, "history"));
            ServerState.Config = _config;
            ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(_config), _config);
            RevitTargetBinding.ResetForTests(_probe);
            _ledger = new FailureLedgerStore(Path.Combine(_root, "ledger.db"));
            FailureTools.StoreFactory = () => new FailureLedgerStore(_ledger.DatabasePath, readOnly: true);
        }

        public void Dispose()
        {
            _dialogContext?.Dispose();
            ToolGateway.ResetForTests();
            RevitTargetBinding.ResetForTests();
            ServerAuthToken.DiscoveryDirOverride = _oldDir;
            RevitMessageLookup.RootOverride = _oldCatalogRoot;
            ServerState.Config = _oldConfig;
            ServerState.ToolCatalog = _oldCatalog;
            ToolGateway.SendOverride = _oldSend;
            ToolGateway.History = _oldHistory;
            FailureTools.StoreFactory = _oldLedger;
            try { Directory.Delete(_root, true); } catch { }
        }

        private sealed class FakeProbe : IProcessProbe
        {
            public ProcessProbeResult Probe(int pid) => pid == Pid || pid == Pid + 1
                ? new ProcessProbeResult(ProcessState.Running, Start, "Test Revit")
                : new ProcessProbeResult(ProcessState.NotFound, null, null);
        }

        [Fact]
        public async Task Health_can_pass_a_waiting_operation_without_unblocking_model_writes()
        {
            using var wire = new WireHost();
            JObject waiting = null;
            wire.OnCommand = (request, host) =>
            {
                if (request.Value<string>("command") == "open_model")
                {
                    waiting = request;
                    host.Send(new JObject
                    {
                        ["id"] = request["id"], ["success"] = false,
                        ["_operation"] = new JObject
                        {
                            ["operationId"] = request["operation_id"], ["execution"] = "waiting_for_user",
                            ["outcome"] = "unknown", ["complete"] = false
                        }
                    });
                }
                else host.Send(new JObject
                {
                    ["id"] = request["id"], ["success"] = true,
                    ["data"] = new JObject { ["ok"] = true, ["waiting_for_user"] = true }
                });
            };
            Descriptor(wire.Port);
            await Send("open_model");
            var health = await Send("health");
            Assert.True(health.Value<bool>("ok"));
            Assert.True(health.Value<bool>("waiting_for_user"));
            var blocked = await Send("create_level");
            Assert.StartsWith("REVIT_BUSY:", blocked.Value<string>("error"));
            Assert.Equal(new[] { "open_model", "health" }, wire.Requests.Select(r => r.Value<string>("command")));
            wire.Send(Final(waiting));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("controlled_failures_v1")]
        [InlineData("document_target_v1")]
        public async Task Unconfirmed_first_write_to_legacy_addin_explains_pairing_before_document_verification(string missingCapability)
        {
            using var wire = new WireHost();
            Descriptor(wire.Port, protocol: missingCapability != null, prepareBinding: false, missingCapability: missingCapability);

            var result = await Send("create_wall");

            Assert.StartsWith("PAIRING_REQUIRED:", result.Value<string>("error"));
            Assert.Contains("Revit add-in", result.Value<string>("error"));
            Assert.Contains("restart Revit", result.Value<string>("error"));
            Assert.Contains("MCP client", result.Value<string>("error"));
            Assert.Equal("not_started", result["_operation"].Value<string>("outcome"));
            Assert.False(result["_operation"].Value<bool>("mutationApplied"));
            Assert.Empty(wire.Requests);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("controlled_failures_v1")]
        [InlineData("document_target_v1")]
        public async Task Legacy_switch_verification_explains_update_and_restores_confirmed_binding(string missingCapability)
        {
            using var previous = new WireHost();
            Descriptor(previous.Port);
            using var legacy = new WireHost(Pid + 1);
            Descriptor(legacy.Port, protocol: missingCapability != null, pid: Pid + 1, prepareBinding: false, missingCapability: missingCapability);

            var result = JObject.Parse(await MetaTools.SwitchTarget("pid:" + (Pid + 1), rebind: true));

            Assert.False(result.Value<bool>("verified"));
            Assert.StartsWith("PAIRING_REQUIRED:", result.Value<string>("verifyError"));
            Assert.Contains("restart Revit", result.Value<string>("verifyError"));
            Assert.True(result.Value<bool>("restored_previous"));
            Assert.Equal(Pid, result["binding"].Value<int>("bound_pid"));
            Assert.Equal("doc-" + Pid, result["binding"].Value<string>("confirmed_document_id"));
            Assert.Empty(legacy.Requests);
        }

        [Fact]
        public async Task Current_addin_without_a_document_requests_a_model_instead_of_an_update()
        {
            using var wire = new WireHost();
            wire.OnCommand = (request, host) =>
            {
                var response = Final(request);
                response["_target"] = new JObject
                {
                    ["target_id"] = "revit-2024-" + Pid, ["pid"] = Pid, ["host_year"] = 2024,
                    ["document_id"] = JValue.CreateNull()
                };
                host.Send(response);
            };
            Descriptor(wire.Port, prepareBinding: false);

            var result = JObject.Parse(await MetaTools.SwitchTarget("pid:" + Pid));

            Assert.False(result.Value<bool>("verified"));
            Assert.StartsWith("DOCUMENT_UNCONFIRMED:", result.Value<string>("verifyError"));
            Assert.DoesNotContain("PAIRING_REQUIRED", result.Value<string>("verifyError"));
            Assert.Contains("Open the intended model", result.Value<string>("verifyError"));
            Assert.Equal(new[] { "get_current_view_info" }, wire.Requests.Select(r => r.Value<string>("command")));
        }

        private sealed class WireHost : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly object _gate = new object();
            private TcpClient _client;
            private StreamWriter _writer;
            public int Port { get; }
            public bool CloseHandshake;
            public Action<JObject, WireHost> OnCommand;
            public readonly ConcurrentQueue<JObject> Requests = new ConcurrentQueue<JObject>();
            private readonly int _identityPid;

            public WireHost(int identityPid = Pid)
            {
                _identityPid = identityPid;
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                new Thread(Serve) { IsBackground = true }.Start();
            }

            private void Serve()
            {
                try
                {
                    while (true)
                    {
                        using var client = _listener.AcceptTcpClient();
                        try
                        {
                            _client = client;
                            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
                            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
                            lock (_gate) _writer = writer;
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                using var jsonReader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None };
                                var request = JObject.Load(jsonReader);
                                if (request.Value<string>("command") == "set_tool_catalog")
                                {
                                    if (CloseHandshake) { client.Close(); break; }
                                    Send(Final(request));
                                    continue;
                                }
                                Requests.Enqueue(request);
                                if (OnCommand == null) Send(Final(request));
                                else OnCommand(request, this);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            public void Send(JObject response)
            {
                if (!(response["_target"] is JObject)) response["_target"] = new JObject
                {
                    ["target_id"] = "revit-2024-" + _identityPid, ["pid"] = _identityPid, ["host_year"] = 2024,
                    ["document_id"] = "doc-" + _identityPid
                };
                lock (_gate) _writer.WriteLine(response.ToString(Formatting.None));
            }
            public void CloseClient() => _client?.Close();
            public void Dispose() { _listener.Stop(); CloseClient(); }
        }

        private void Descriptor(int port, bool protocol = true, int pid = Pid, string token = "test-token", string pipe = null, bool prepareBinding = true, string missingCapability = null, bool dialogProtocol = false, string revitBuild = null, string revitLanguage = null)
        {
            var descriptor = new JObject
            {
                ["schema_version"] = 3, ["host_app"] = "revit", ["host_year"] = 2024,
                ["pid"] = pid, ["process_start_utc"] = Start.ToString("o"), ["target_id"] = "revit-2024-" + pid,
                ["transport"] = pipe == null ? "tcp" : "pipe", ["port"] = pipe == null ? (JToken)port : null,
                ["pipe_name"] = pipe, ["auth_token"] = token,
                ["capabilities"] = protocol
                    ? new JArray(new[] { "tool_catalog", "controlled_failures_v1", "document_target_v1" }.Where(value => value != missingCapability))
                    : new JArray("tool_catalog")
            };
            if (!string.IsNullOrWhiteSpace(revitBuild)) descriptor["revit_build"] = revitBuild;
            if (!string.IsNullOrWhiteSpace(revitLanguage)) descriptor["revit_language"] = revitLanguage;
            if (dialogProtocol)
            {
                ((JArray)descriptor["capabilities"]).Add("dialog_answers_v2");
                if (pid == Pid) _dialogContext ??= new DialogDocumentContext("revit-2024-" + pid);
            }
            var path = Path.Combine(_root, "revit-2024-" + pid + ".json");
            File.WriteAllText(path + ".tmp", descriptor.ToString(Formatting.None));
            File.Move(path + ".tmp", path, overwrite: true);
            // Failure-protocol cases exercise requests after target/document verification.
            // Unconfirmed first writes are covered separately by ToolGatewayBindingTests.
            if (prepareBinding && RevitTargetBinding.Snapshot().State == BindingState.None)
            {
                RevitTargetBinding.Switch(TargetSelector.ForPid(pid), RevitTargetBinding.Scan().Live);
                RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-" + pid);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Manual_model_activation_expires_answers_before_open_model(bool backToA)
        {
            using var wire = new WireHost();
            Descriptor(wire.Port, dialogProtocol: true);
            await Send();
            WriteDialogCatalog();
            _dialogContext.Observe("A");
            Assert.True(Declare("session").Value<bool>("success"));
            _dialogContext.Observe("B");
            if (backToA) _dialogContext.Observe("A");

            var reply = Delivered(await Send("open_model"), "revit_open_model");
            Assert.Null(wire.Requests.Last()["dialog_answers"]);
            Assert.Equal("binding_changed", reply["_dialogAnswers"]?.Value<string>("reason"));
            Assert.Null(Delivered(await Send())["_dialogAnswers"]);
        }

        [Fact]
        public async Task Queued_declaration_is_rechecked_at_host_dispatch_even_after_returning_to_A()
        {
            using var wire = new WireHost();
            Descriptor(wire.Port, dialogProtocol: true);
            await Send();
            WriteDialogCatalog();
            _dialogContext.Observe("A");
            Assert.True(Declare().Value<bool>("success"));
            await Send("open_model");
            var request = wire.Requests.Last();
            Assert.NotNull(request["dialog_answers"]);
            var stamp = request.Value<long?>("dialog_answer_context");
            DialogDocumentContext.RequireCurrent(_dialogContext, stamp);
            _dialogContext.Observe("A"); // Another view in the same document.
            DialogDocumentContext.RequireCurrent(_dialogContext, stamp);
            _dialogContext.Observe("B");
            _dialogContext.Observe("A");
            Assert.StartsWith("DOCUMENT_CHANGED", Assert.Throws<InvalidOperationException>(() =>
                DialogDocumentContext.RequireCurrent(_dialogContext, stamp)).Message);
            Assert.Throws<InvalidOperationException>(() => DialogDocumentContext.RequireCurrent(_dialogContext, null));
            Assert.Throws<InvalidOperationException>(() => DialogDocumentContext.RequireCurrent(null, stamp));
        }

        private static JObject WindowFrame(JObject request, string appearance, string title) => new JObject
        {
            ["id"] = request["id"], ["frame"] = "event", ["event"] = "dialog_wait",
            ["_operation"] = new JObject
            {
                ["operationId"] = request["operation_id"], ["execution"] = "waiting_for_user",
                ["dialog"] = new JObject { ["kind"] = "window", ["appearanceId"] = appearance, ["title"] = title }
            }
        };

        [Fact]
        public async Task Rowless_read_status_returns_the_current_window()
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            _ledger.Initialize();
            wire.OnCommand = (request, host) => host.Send(WindowFrame(request, "first", "View activation"));
            var receipt = await Send("activate_view");
            var request = wire.Requests.Single();
            var id = request.Value<string>("operation_id");
            Assert.Equal("View activation", receipt["_operation"]["dialog"]["title"]);
            Assert.Null(_ledger.GetOperation(id));
            var status = JObject.Parse(await FailureTools.GetOperationStatus(id));
            Assert.Equal("waiting_for_user", status["execution"]);
            Assert.Equal("View activation", status["windowDialog"]?["title"]);

            wire.OnCommand = null;
            wire.Send(WindowFrame(request, "second", "Next window"));
            await Send("health"); // Same wire reader processes the newer event before the health reply.
            status = JObject.Parse(await FailureTools.GetOperationStatus(id));
            Assert.Equal("Next window", status["windowDialog"]?["title"]);
            wire.Send(Final(request));
        }

        [Fact]
        public async Task Closing_a_window_resumes_admission_while_execution_continues()
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            _ledger.Initialize();
            wire.OnCommand = (request, host) => host.Send(WindowFrame(request, "new", "Export"));
            await Send("open_model");
            var request = wire.Requests.Single();
            var id = request.Value<string>("operation_id");
            wire.OnCommand = null;
            void Close(string appearance) => wire.Send(new JObject
            {
                ["id"] = request["id"], ["frame"] = "event", ["event"] = "window_closed", ["appearanceId"] = appearance
            });
            Close("old");
            await Send("health");
            Assert.StartsWith("REVIT_BUSY", (await Send("create_wall")).Value<string>("error"));
            Close("new");
            await Send("health");
            // A timeout sampled before close can reach the reader after the resume event.
            wire.Send(new JObject { ["id"] = request["id"], ["_operation"] = new JObject { ["execution"] = "waiting_for_user" } });
            await Send("health");
            var status = JObject.Parse(await FailureTools.GetOperationStatus(id));
            Assert.Equal("running", status["execution"]);
            Assert.Null(status["windowDialog"]);
            Assert.NotNull((await Send("create_wall"))["viewName"]);
            Assert.False(Pending[request.Value<string>("id")].Execution.Task.IsCompleted);
            wire.Send(Final(request));
        }

        private static JObject Final(JObject request) => new JObject
        {
            ["id"] = request["id"], ["success"] = true, ["data"] = new JObject { ["viewName"] = "Test View" },
            ["_operation"] = request["operation_id"] == null ? null : new JObject
            {
                ["operationId"] = request["operation_id"], ["execution"] = "completed", ["outcome"] = "committed",
                ["complete"] = true, ["mutationApplied"] = true
            }
        };

        private static async Task<JObject> Send(string command = "get_current_view_info", int? timeout = null, object parameters = null)
        {
            var context = TargetCallContext.Begin();
            try { return await ToolGateway.SendToRevit(command, parameters, timeoutSeconds: timeout); }
            finally { TargetCallContext.End(context); }
        }

        // What the agent receives: the tool result after the call filter, which attaches finished operations.
        private JObject Delivered(JObject result, string tool = "revit_get_current_view_info") =>
            JObject.Parse(((TextContentBlock)RuntimeToolFilter.Apply(new CallToolRequestParams { Name = tool },
                new CallToolResult { Content = new[] { new TextContentBlock { Text = result.ToString() } } }, _config,
                previousOperations: ToolGateway.PreviousOperations).Content[0]).Text);

        private static ConcurrentDictionary<string, GatewayPendingRequest> Pending =>
            (ConcurrentDictionary<string, GatewayPendingRequest>)typeof(ToolGateway).GetField("_pending", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

        private static long CurrentEpoch()
        {
            var connection = typeof(ToolGateway).GetField("_conn", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            return (long)connection.GetType().GetField("Epoch").GetValue(connection);
        }

        private async Task WithMcp(Func<McpClient, CancellationToken, Task> run)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var name = "rvt-gateway-mcp-" + Guid.NewGuid().ToString("N");
            using var input = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var output = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(input.WaitForConnectionAsync(deadline.Token), output.ConnectAsync(deadline.Token));
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            var mcp = builder.Services.AddMcpServer().WithStreamServerTransport(input, input);
            mcp = RuntimeToolFilter.Register(mcp, _config, new SessionContext(false, Path.Combine(_root, "session")));
            Program.RegisterToolsets(mcp, ToolsetFilter.Resolve(_config), _config);
            using var host = builder.Build();
            await host.StartAsync(deadline.Token);
            await using var client = await McpClient.CreateAsync(new StreamClientTransport(output, output), cancellationToken: deadline.Token);
            await run(client, deadline.Token);
            await client.DisposeAsync();
            await host.StopAsync(deadline.Token);
        }

        private static JObject Text(CallToolResult result) => JObject.Parse(((TextContentBlock)result.Content[0]).Text);

        private void WriteDialogCatalog() => RevitMessageLookup.Write(RevitMessageLookup.CachePath(2024), DialogAnswerTests.Catalog());
        private static JObject Declare(string scope = "next") => JObject.Parse(FailureTools.SetDialogAnswers(DialogAnswerTests.Answer().ToString(), scope));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Dialog_answers_reach_real_TCP_and_pipe_transport(bool pipe)
        {
            var oldYear = PluginAuthToken.RevitVersion; PluginAuthToken.RevitVersion = "2024";
            var nativeDir = Path.Combine(_root, "native"); Directory.CreateDirectory(nativeDir);
            var name = pipe ? "rvt-dialog-" + Guid.NewGuid().ToString("N") : null;
            using ITransportServer transport = pipe ? new PipeTransportServer(nativeDir, null, name) : new TcpTransportServer(nativeDir, null);
            var requests = new ConcurrentQueue<JObject>();
            try
            {
                transport.Start((line, completion) => { var request = JObject.Parse(line); requests.Enqueue(request); completion.SetResult(Final(request).ToString(Formatting.None)); });
                Descriptor(transport is TcpTransportServer tcp ? tcp.Port : 0, token: PluginAuthToken.Current, pipe: name, dialogProtocol: true);
                await Send(); WriteDialogCatalog(); Assert.True(Declare().Value<bool>("success"));
                await Send("open_model"); await Send("open_model");
                var writes = requests.Where(x => x.Value<string>("command") == "open_model").ToArray();
                Assert.Equal("Close", writes[0]["dialog_answers"][0].Value<string>("button"));
                Assert.Null(writes[1]["dialog_answers"]);
            }
            finally { ToolGateway.CloseConnection(); transport.Stop(); PluginAuthToken.RevitVersion = oldYear; }
        }

        private sealed class InterruptedRequestWriter : StreamWriter
        {
            public InterruptedRequestWriter(Stream stream) : base(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { }
            public override void WriteLine(string value)
            {
                Write(value.Substring(0, value.Length / 2));
                Flush();
                throw new IOException("Fixture interrupted a partially written request.");
            }
        }

        [Fact]
        public async Task Dialog_next_is_not_replayed_after_unknown_wire_failure()
        {
            using var wire = new WireHost(); Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            Assert.True(Declare().Value<bool>("success"));
            ToolGateway.BeforeWriteForTests = () => {
                ToolGateway.BeforeWriteForTests = null;
                var conn = typeof(ToolGateway).GetField("_conn", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                var field = conn.GetType().GetField("Writer");
                var writer = (StreamWriter)field.GetValue(conn);
                field.SetValue(conn, new InterruptedRequestWriter(writer.BaseStream));
            };
            var error = await Assert.ThrowsAsync<TargetException>(() => Send("open_model"));
            Assert.Equal("interrupted_unknown", error.Operation.Value<string>("execution"));
            Assert.Equal("unknown", error.Operation.Value<string>("outcome"));
            ToolGateway.CloseConnection();
            await Send("open_model"); Assert.Null(wire.Requests.Last()["dialog_answers"]);
        }

        [Fact]
        public async Task Dialog_declaration_cannot_move_to_a_target_switched_after_call_arrival()
        {
            using var wire = new WireHost(); using var other = new WireHost();
            Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            var ctx = TargetCallContext.Begin();
            try
            {
                Descriptor(other.Port, pid: Pid + 1, dialogProtocol: true);
                Assert.True(ToolGateway.SwitchBinding(TargetSelector.ForPid(Pid + 1), RevitTargetBinding.Scan().Live, out _, rebind: true).Ok);
                Assert.False(Declare().Value<bool>("success"));
            }
            finally { TargetCallContext.End(ctx); }
            await Send("open_model"); Assert.Null(other.Requests.Last()["dialog_answers"]);
        }

        [Fact]
        public async Task Dialog_declaration_validates_binding_capability_catalog_and_clear_without_dispatch()
        {
            Assert.Equal("TARGET_NOT_BOUND", Declare().Value<string>("error"));
            Assert.True(JObject.Parse(FailureTools.SetDialogAnswers(clear: true)).Value<bool>("success"));
            using var wire = new WireHost(); Descriptor(wire.Port); await Send();
            WriteDialogCatalog();
            Assert.Equal("PAIRING_REQUIRED", Declare().Value<string>("error"));
            Descriptor(wire.Port, dialogProtocol: true); ToolGateway.CloseConnection();
            File.Delete(RevitMessageLookup.CachePath(2024));
            Assert.Equal("CATALOG_UNAVAILABLE", Declare().Value<string>("error"));
            WriteDialogCatalog(); Assert.True(Declare().Value<bool>("success"));
            Assert.Single(wire.Requests); // declaration never needs Revit's UI thread
            Assert.Equal("INVALID_ARGUMENT", JObject.Parse(FailureTools.SetDialogAnswers("[null]")).Value<string>("error"));
            Assert.Equal("INVALID_ARGUMENT", JObject.Parse(FailureTools.SetDialogAnswers("{}", clear: true)).Value<string>("error"));
            _config.ReadOnly = true;
            Assert.Equal("READ_ONLY", Declare().Value<string>("error"));
        }

        [Fact]
        public async Task Dialog_answers_and_lookup_use_exact_build_and_language_catalog_per_bound_instance()
        {
            using var enuWire = new WireHost();
            using var korWire = new WireHost();
            using var korContext = new DialogDocumentContext("revit-2024-" + (Pid + 1));
            Descriptor(enuWire.Port, pid: Pid, dialogProtocol: true, revitBuild: "24.2.0.1", revitLanguage: "English_USA");
            Descriptor(korWire.Port, pid: Pid + 1, dialogProtocol: true, prepareBinding: false, revitBuild: "24.2.0.1", revitLanguage: "Korean");
            await Send();

            var legacyCatalog = DialogAnswerTests.Catalog();
            legacyCatalog.TaskDialogs[0].Title = "Legacy Title";
            RevitMessageLookup.Write(RevitMessageLookup.CachePath(2024), legacyCatalog);

            var enuCatalog = DialogAnswerTests.Catalog();
            enuCatalog.Build = "24.2.0.1";
            enuCatalog.Language = "English_USA";
            enuCatalog.TaskDialogs[0].Title = "English Dialog Title";
            RevitMessageLookup.Write(RevitMessageLookup.CachePath(2024, enuCatalog.Build, enuCatalog.Language), enuCatalog);

            var korCatalog = DialogAnswerTests.Catalog();
            korCatalog.Build = "24.2.0.1";
            korCatalog.Language = "Korean";
            korCatalog.TaskDialogs[0].Title = "Korean Dialog Title";
            RevitMessageLookup.Write(RevitMessageLookup.CachePath(2024, korCatalog.Build, korCatalog.Language), korCatalog);

            var enuLookup = JObject.Parse(FailureTools.LookupMessage("TaskDialog_Test_Answer"));
            Assert.True(enuLookup.Value<bool>("found"));
            Assert.Equal("English_USA", enuLookup.Value<string>("language"));
            Assert.Equal("English Dialog Title", enuLookup["entry"].Value<string>("title"));
            Assert.True(Declare().Value<bool>("success"));

            Assert.True(ToolGateway.SwitchBinding(TargetSelector.ForPid(Pid + 1), RevitTargetBinding.Scan().Live, out _, rebind: true).Ok);
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-kor");

            var korLookup = JObject.Parse(FailureTools.LookupMessage("TaskDialog_Test_Answer"));
            Assert.True(korLookup.Value<bool>("found"));
            Assert.Equal("Korean", korLookup.Value<string>("language"));
            Assert.Equal("Korean Dialog Title", korLookup["entry"].Value<string>("title"));
            Assert.True(Declare().Value<bool>("success"));

            // Removing the Korean scoped cache must not fall back to ENU or legacy revit-2024.json.
            File.Delete(RevitMessageLookup.CachePath(2024, korCatalog.Build, korCatalog.Language));
            Assert.Equal("CATALOG_UNAVAILABLE", Declare().Value<string>("error"));
            Assert.False(JObject.Parse(FailureTools.LookupMessage("TaskDialog_Test_Answer")).Value<bool>("available"));
        }

        [Fact]
        public async Task MCP_dialog_next_survives_reads_invalid_replacement_and_server_local_tools_then_reaches_one_write()
        {
            using var wire = new WireHost(); Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            await WithMcp(async (client, ct) => {
                var reply = await client.CallToolAsync("revit_set_dialog_answers", new Dictionary<string, object> { ["answers"] = DialogAnswerTests.Answer().ToString() }, cancellationToken: ct);
                Assert.True(Text(reply).Value<bool>("success"));
                var invalid = await client.CallToolAsync("revit_set_dialog_answers", new Dictionary<string, object> { ["answers"] = DialogAnswerTests.Answer("Invalid").ToString() }, cancellationToken: ct);
                Assert.True(invalid.IsError == true);
                Assert.Equal("INVALID_ARGUMENT", Text(invalid).Value<string>("error"));
                FailureTools.LookupMessage("TaskDialog_Test_Answer");
                await Send();
                await Task.WhenAll(Send("open_model"), Send("create_wall"));
            });
            var requests = wire.Requests.ToArray();
            Assert.Null(requests[0]["dialog_answers"]); Assert.Null(requests[1]["dialog_answers"]);
            Assert.Single(requests.Where(r => r["dialog_answers"] != null));
            Assert.Equal("Close", requests[2]["dialog_answers"][0].Value<string>("button"));
        }

        [Fact]
        public async Task Dialog_next_survives_busy_and_pairing_rejection_before_wire()
        {
            using var wire = new WireHost(); Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            wire.OnCommand = (r, h) => h.Send(new JObject { ["id"] = r["id"], ["frame"] = "event", ["event"] = "dialog_wait" });
            await Send("open_model");
            var blockedRequest = wire.Requests.Last(); var pending = Pending[blockedRequest.Value<string>("id")];
            Assert.True(Declare().Value<bool>("success"));
            Assert.StartsWith("REVIT_BUSY", (await Send("create_wall")).Value<string>("error"));
            wire.Send(Final(blockedRequest)); await pending.Execution.Task.WaitAsync(ExecutionWait);
            wire.OnCommand = null;
            // Same target reconnects with an older add-in: reject before consuming next.
            ToolGateway.CloseConnection(); Descriptor(wire.Port);
            Assert.StartsWith("PAIRING_REQUIRED", (await Send("create_wall")).Value<string>("error"));
            ToolGateway.CloseConnection(); Descriptor(wire.Port, dialogProtocol: true);
            await Send("create_wall");
            Assert.NotNull(wire.Requests.Last()["dialog_answers"]);
            await Send("create_wall"); Assert.Null(wire.Requests.Last()["dialog_answers"]);
        }

        [Fact]
        public async Task Dry_run_leaves_the_dialog_answers_for_the_write()
        {
            using var wire = new WireHost(); Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            Assert.True(Declare().Value<bool>("success"));
            await Send("delete_element", parameters: new { elementIds = new[] { 1 }, dryRun = true });
            Assert.Equal("delete_element", wire.Requests.Last().Value<string>("command"));
            Assert.Null(wire.Requests.Last()["dialog_answers"]);
            await Send("delete_element", parameters: new { elementIds = new[] { 1 }, dryRun = false });
            Assert.NotNull(wire.Requests.Last()["dialog_answers"]);
        }

        [Fact]
        public async Task Dialog_session_persists_until_clear_target_switch_or_document_change()
        {
            using var wire = new WireHost(); using var other = new WireHost();
            Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            Assert.True(Declare("session").Value<bool>("success"));
            await Send("open_model"); await Send("create_wall");
            Assert.Equal(2, wire.Requests.Count(r => r["dialog_answers"] != null));
            Assert.True(JObject.Parse(FailureTools.SetDialogAnswers(clear: true)).Value<bool>("success"));
            await Send("create_wall"); Assert.Null(wire.Requests.Last()["dialog_answers"]);
            Assert.True(Declare("session").Value<bool>("success"));
            Descriptor(other.Port, pid: Pid + 1, dialogProtocol: true);
            Assert.True(ToolGateway.SwitchBinding(TargetSelector.ForPid(Pid + 1), RevitTargetBinding.Scan().Live, out _, rebind: true).Ok);
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-" + (Pid + 1));
            await Send("create_wall"); Assert.Null(other.Requests.Last()["dialog_answers"]);
        }

        [Fact]
        public async Task Dialog_declaration_dropped_by_a_document_change_is_reported_once()
        {
            using var wire = new WireHost();
            Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            Assert.True(Declare("session").Value<bool>("success"));
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-other");
            var first = Delivered(await Send("create_wall"), "revit_create_wall");
            Assert.Null(wire.Requests.Last()["dialog_answers"]);
            Assert.Equal("binding_changed", first["_dialogAnswers"]?.Value<string>("reason"));
            Assert.Equal("session", first["_dialogAnswers"]?.Value<string>("scope"));
            Assert.Null(Delivered(await Send("create_wall"), "revit_create_wall")["_dialogAnswers"]);
            // A clear the agent asked for is not reported.
            Assert.True(Declare("session").Value<bool>("success"));
            Assert.True(JObject.Parse(FailureTools.SetDialogAnswers(clear: true)).Value<bool>("success"));
            Assert.Null(Delivered(await Send("create_wall"), "revit_create_wall")["_dialogAnswers"]);
        }

        [Fact]
        public async Task Dialog_transport_preserves_literal_parameters_and_retains_next_on_serialization_failure()
        {
            using var wire = new WireHost(); Descriptor(wire.Port, dialogProtocol: true); await Send(); WriteDialogCatalog();
            Assert.True(Declare().Value<bool>("success"));
            var recursive = new List<object>(); recursive.Add(recursive);
            await Assert.ThrowsAsync<JsonSerializationException>(() => ToolGateway.SendToRevit("create_wall", recursive));
            const string literal = "2026-10-13T09:20:30.1200+07:00";
            await ToolGateway.SendToRevit("create_wall", new { text = literal });
            // WireHost disables date parsing so the exact JSON string can be inspected.
            var last = wire.Requests.Last();
            Assert.Equal(literal, last["params"].Value<string>("text")); Assert.NotNull(last["dialog_answers"]);
        }

        [Theory]
        [InlineData("eof")]
        [InlineData("switch")]
        [InlineData("not_written")]
        public async Task MCP_interruption_and_known_not_written_preserve_target_and_operation(string mode)
        {
            using var wire = new WireHost();
            using var replacement = new WireHost(Pid + 1);
            var notWritten = mode == "not_written";
            Descriptor(wire.Port);
            if (notWritten) ToolGateway.BeforeWriteForTests = ToolGateway.CloseConnection;
            else wire.OnCommand = (_, host) =>
            {
                if (mode == "eof") host.CloseClient();
                else
                {
                    Descriptor(replacement.Port, pid: Pid + 1);
                    ToolGateway.SwitchBinding(TargetSelector.ForPid(Pid + 1), RevitTargetBinding.Scan().Live, out var beforeSwitch, rebind: true);
                }
            };
            await WithMcp(async (client, ct) =>
            {
                var response = await client.CallToolAsync("revit_get_current_view_info", cancellationToken: ct);
                var envelope = Text(response);
                Assert.True(response.IsError == true);
                Assert.Equal(notWritten ? "TARGET_UNAVAILABLE" : "TARGET_INTERRUPTED", envelope["target"]["code"]);
                Assert.Equal(!notWritten, envelope["target"].Value<bool>("sent"));
                Assert.Equal(notWritten ? "not_started" : "unknown", envelope["_operation"]["outcome"]);
                Assert.Equal(notWritten ? "completed" : "interrupted_unknown", envelope["_operation"]["execution"]);
                Assert.Equal(notWritten ? JTokenType.Boolean : JTokenType.Null, envelope["_operation"]["mutationApplied"].Type);
                Assert.False(string.IsNullOrWhiteSpace(envelope["_operation"].Value<string>("operationId")));
            });
            Assert.Equal(notWritten ? 0 : 1, wire.Requests.Count);
        }

        [Fact]
        public async Task Switch_target_while_call_is_in_flight_reports_interrupted_count_and_warning()
        {
            using var wire = new WireHost();
            using var replacement = new WireHost(Pid + 1);
            Descriptor(wire.Port);
            Descriptor(replacement.Port, pid: Pid + 1);

            var dispatched = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.OnCommand = (request, _) => dispatched.TrySetResult(request);

            // Bind initial target explicitly (Pid) before dispatching an in-flight call.
            var initial = JObject.Parse(await MetaTools.SwitchTarget("pid:" + Pid, verify: false));
            Assert.True(initial.Value<bool>("ok"));
            Assert.Null(initial["interrupted_in_flight_calls"]);
            Assert.Null(initial["warning"]);

            var inFlight = ToolGateway.CallAsync("get_current_view_info");
            await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var switched = JObject.Parse(await MetaTools.SwitchTarget("pid:" + (Pid + 1), verify: false, rebind: true));
            Assert.True(switched.Value<bool>("ok"));
            Assert.Equal(1, switched.Value<int>("interrupted_in_flight_calls"));
            Assert.Contains("Never call revit_switch_target in parallel", switched.Value<string>("warning"));

            var interruptedResult = await inFlight.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("TARGET_INTERRUPTED", interruptedResult);
        }

        [Fact]
        public async Task Timeout_without_intermediate_frame_retains_final_history_and_native_status()
        {
            _config.EnableChangeHistory = true;
            using var wire = new WireHost();
            Descriptor(wire.Port);
            var dispatched = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.OnCommand = (request, _) => dispatched.TrySetResult(request);
            var call = Send(timeout: 1);
            var request = await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var operationId = request.Value<string>("operation_id");
            Assert.Equal(operationId, request["history"].Value<string>("Id"));
            Assert.Equal(1, request.Value<int>("failure_protocol"));
            var capture = ChangeHistoryTests.Capture();
            capture["callId"] = operationId;
            capture["session"] = request["history"]["Session"];
            var final = Final(request);
            final["history_transfer"] = ToolGateway.History.Transfer.Publish(operationId, capture);
            var pending = Pending[request.Value<string>("id")];
            Assert.True(HistoryCallLease.IsActive(operationId));
            ToolGateway.History.RecoverPending();
            Assert.Single(ToolGateway.History.Transfer.PendingFiles());

            var receipt = await call.WaitAsync(TimeSpan.FromSeconds(9));
            Assert.Equal("timed_out_running", receipt["_operation"]["execution"]);
            // No dialog was reported, so the timeout must not read as one.
            Assert.Equal("REVIT_OPERATION_TIMED_OUT", receipt["error"]);
            Assert.Equal(FailureCapture.TimedOutNextStep, receipt["_operation"]["nextStep"]);
            Assert.False(pending.Execution.Task.IsCompleted);
            Assert.True(HistoryCallLease.IsActive(operationId));
            _ledger.SaveOperation(new FailureOperation { OperationId = operationId, Execution = "completed", Outcome = "committed", MutationApplied = true, FinalResult = final });
            wire.Send(final);
            await pending.Execution.Task.WaitAsync(ExecutionWait);
            Assert.False(HistoryCallLease.IsActive(operationId));
            Assert.Equal("recorded", pending.HistoryReceipt["status"]);
            Assert.Equal("timed_out_running", JObject.Parse(await pending.Caller.Task)["_operation"]["execution"]);
            Assert.Equal("committed", JObject.Parse(await FailureTools.GetOperationStatus(operationId))["outcome"]);
            Assert.Single(ToolGateway.History.Query(capture["activeModel"].Value<string>("key"))["calls"]);
            Assert.Empty(ToolGateway.History.Transfer.PendingFiles());
            Assert.False(ToolGateway.RouteResponse(pending.ConnectionId, final));
            Assert.Equal("recorded", pending.HistoryReceipt["status"]);
        }

        [Fact]
        public async Task Immediate_final_wins_and_records_history_in_caller_context_once()
        {
            _config.EnableChangeHistory = true;
            using var wire = new WireHost();
            Descriptor(wire.Port);
            JObject capture = null;
            wire.OnCommand = (request, host) =>
            {
                capture = ChangeHistoryTests.Capture();
                capture["callId"] = request["operation_id"];
                capture["session"] = request["history"]["Session"];
                var final = Final(request);
                final["history_transfer"] = ToolGateway.History.Transfer.Publish(request.Value<string>("operation_id"), capture);
                host.Send(final);
            };
            using var context = new ChangeCaptureContext();
            var data = await Send(timeout: 1);
            Assert.Equal("Test View", data["viewName"]);
            Assert.Null(data["success"]); // Successful data is not a wire envelope.
            Assert.Equal("recorded", context.History["status"]);
            Assert.Single(ToolGateway.History.Query(capture["activeModel"].Value<string>("key"))["calls"]);
            Assert.Empty(ToolGateway.History.Transfer.PendingFiles());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Dialog_wait_names_the_dialog_busy_calls_point_at_it_and_the_final_reaches_the_agent_once(bool readStatus)
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            JObject first = null;
            wire.OnCommand = (request, host) =>
            {
                if (first != null) { host.Send(Final(request)); return; }
                first = request;
                host.Send(new JObject
                {
                    ["id"] = request["id"], ["frame"] = "event", ["event"] = "dialog_wait",
                    ["_operation"] = new JObject { ["operationId"] = request["operation_id"], ["execution"] = "waiting_for_user", ["outcome"] = "unknown",
                        ["complete"] = false, ["mutationApplied"] = null,
                        ["dialog"] = new JObject { ["code"] = "TaskDialog_Test_Sample", ["kind"] = "TaskDialog", ["text"] = "Sample text", ["inCatalog"] = false } }
                });
            };
            var receipt = await Send("open_model");
            var operationId = receipt["_operation"].Value<string>("operationId");
            Assert.Equal("TaskDialog_Test_Sample", receipt["_operation"]["dialog"]["code"]);

            var blocked = await Send("create_wall");
            Assert.StartsWith("REVIT_BUSY:", blocked.Value<string>("error"));
            Assert.Equal(operationId, blocked["_operation"]["blockedBy"]["operationId"]);
            Assert.Equal("Sample text", blocked["_operation"]["blockedBy"]["dialog"]["text"]);
            Assert.Null(Delivered(blocked, "revit_create_wall")["_previousOperation"]);

            var pending = Pending[first.Value<string>("id")];
            var final = Final(first);
            wire.Send(final);
            await pending.Execution.Task.WaitAsync(ExecutionWait);
            if (readStatus)
            {
                _ledger.SaveOperation(new FailureOperation { OperationId = operationId, Execution = "completed", Outcome = "committed", MutationApplied = true, FinalResult = final });
                var status = JObject.Parse(await FailureTools.GetOperationStatus(operationId));
                Assert.Equal("Test View", status["finalResult"]["data"]["viewName"]);
            }

            var next = Delivered(await Send());
            if (readStatus) Assert.Null(next["_previousOperation"]);
            else
            {
                var previous = Assert.Single((JArray)next["_previousOperation"]);
                Assert.Equal(operationId, previous["operationId"]);
                Assert.Equal("revit_open_model", previous["tool"]);
                Assert.Equal("committed", previous["outcome"]);
            }
            Assert.Null(Delivered(await Send())["_previousOperation"]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Dialog_receipt_then_EOF_or_switch_cannot_replace_caller_or_native_outcome(bool switchTarget)
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            var dispatched = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.OnCommand = (request, host) =>
            {
                dispatched.TrySetResult(request);
                host.Send(new JObject { ["id"] = request["id"], ["frame"] = "event", ["event"] = "dialog_wait" });
            };
            var receipt = await Send();
            var request = await dispatched.Task;
            var pending = Pending[request.Value<string>("id")];
            var callerResponse = await pending.Caller.Task;
            Assert.Equal("waiting_for_user", receipt["_operation"]["execution"]);
            var blocked = await Send("create_wall");
            Assert.StartsWith("REVIT_BUSY:", blocked.Value<string>("error"));
            Assert.Equal("not_started", blocked["_operation"]["outcome"]);
            Assert.Single(wire.Requests);
            if (switchTarget)
            {
                using var replacement = new WireHost(Pid + 1);
                Descriptor(replacement.Port, pid: Pid + 1);
                Assert.True(ToolGateway.SwitchBinding(TargetSelector.ForPid(Pid + 1), RevitTargetBinding.Scan().Live, out _, rebind: true).Ok);
            }
            else wire.CloseClient();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.Execution.Task.WaitAsync(ExecutionWait));
            _ledger.SaveOperation(new FailureOperation { OperationId = request.Value<string>("operation_id"), Execution = "completed", Outcome = "rolled_back", MutationApplied = false });
            Assert.Equal(callerResponse, await pending.Caller.Task);
            Assert.Equal("rolled_back", JObject.Parse(await FailureTools.GetOperationStatus(receipt["_operation"].Value<string>("operationId")))["outcome"]);
        }

        [Fact]
        public async Task Reconnect_retry_uses_new_capability_and_actual_dispatch_epoch_and_ignores_old_frames()
        {
            using var first = new WireHost();
            using var second = new WireHost();
            Descriptor(first.Port, protocol: false);
            await Send();
            var oldEpoch = CurrentEpoch();
            var generation = RevitTargetBinding.CaptureGeneration();
            var dispatched = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            second.OnCommand = (request, _) => dispatched.TrySetResult(request);
            var attempts = 0;
            ToolGateway.BeforeWriteForTests = () =>
            {
                if (++attempts != 1) return;
                ToolGateway.CloseConnection();
                Descriptor(second.Port);
            };
            var call = Send("create_wall");
            var request = await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var pending = Pending[request.Value<string>("id")];
            Assert.True(pending.ConnectionId > oldEpoch);
            Assert.Equal(generation, RevitTargetBinding.Snapshot().Generation);
            var final = Final(request);
            Assert.False(ToolGateway.RouteResponse(oldEpoch, final));
            Assert.False(call.IsCompleted);
            second.Send(final);
            Assert.Equal("committed", (await call.WaitAsync(TimeSpan.FromSeconds(3)))["_operation"]["outcome"]);
            Assert.Equal(2, attempts);
            Assert.Single(first.Requests);
            Assert.Single(second.Requests);
        }

        [Fact]
        public async Task Closed_handshake_is_unavailable_not_a_synthetic_operation_answer()
        {
            using var wire = new WireHost { CloseHandshake = true };
            Descriptor(wire.Port, prepareBinding: false);
            var error = await Assert.ThrowsAsync<TargetException>(() => Send());
            Assert.Equal(TargetCode.TargetUnavailable, error.Payload.Code);
            Assert.Equal("not_started", error.Operation["outcome"]);
            Assert.Equal(BindingState.None, RevitTargetBinding.Snapshot().State);
            Assert.Empty(wire.Requests);
        }

        [Theory]
        [InlineData("success", false)]
        [InlineData("pending", true)]
        [InlineData("busy", true)]
        [InlineData("failure", true)]
        [InlineData("error", true)]
        [InlineData("skip", false)]
        public async Task MCP_switch_verification_preserves_binding_but_marks_unsuccessful_probe_as_error(string kind, bool isError)
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            wire.OnCommand = (request, host) =>
            {
                var frame = Final(request);
                if (kind != "success")
                {
                    frame["success"] = false;
                    frame["error"] = kind == "busy" ? "REVIT_BUSY" : "Probe failed";
                    frame["_operation"] = kind == "error" ? null : new JObject
                    {
                        ["operationId"] = request["operation_id"], ["execution"] = kind == "pending" ? "timed_out_running" : "completed",
                        ["outcome"] = kind == "pending" ? "unknown" : "not_started", ["complete"] = kind != "pending"
                    };
                    if (kind == "failure") frame["_failure"] = new JObject { ["operationId"] = request["operation_id"], ["gate"] = "blocked" };
                }
                if (kind == "error") frame.Remove("_operation"); // Legacy failure has no safety receipt.
                host.Send(frame);
            };
            await WithMcp(async (client, ct) =>
            {
                var response = await client.CallToolAsync("revit_switch_target",
                    new Dictionary<string, object> { ["version"] = "pid:" + Pid, ["verify"] = kind != "skip" }, cancellationToken: ct);
                var envelope = Text(response);
                Assert.Equal(!isError, envelope.Value<bool>("ok"));
                Assert.Equal(kind == "success", envelope.Value<bool>("verified"));
                Assert.Equal(isError, response.IsError == true);
                Assert.Equal(Pid, envelope["binding"].Value<int>("bound_pid"));
                if (kind == "pending" || kind == "busy" || kind == "failure")
                    Assert.Equal(Assert.Single(wire.Requests)["operation_id"], envelope["_operation"]["operationId"]);
                if (kind == "failure") Assert.Equal("blocked", envelope["_failure"]["gate"]);
            });
            if (kind == "skip") Assert.Empty(wire.Requests);
        }

        [Theory]
        [InlineData("success", true)]
        [InlineData("pending", false)]
        [InlineData("busy", false)]
        [InlineData("failure", false)]
        [InlineData("error", false)]
        public async Task Switch_verification_distinguishes_data_from_failure_or_pending(string kind, bool verified)
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            wire.OnCommand = (request, host) =>
            {
                var frame = Final(request);
                if (kind != "success")
                {
                    frame["success"] = false;
                    frame["error"] = kind == "busy" ? "REVIT_BUSY" : "Probe failed";
                    frame["_operation"] = kind == "error" ? null : new JObject
                    {
                        ["operationId"] = request["operation_id"], ["execution"] = kind == "pending" ? "timed_out_running" : "completed",
                        ["outcome"] = kind == "pending" ? "unknown" : "not_started", ["complete"] = kind != "pending"
                    };
                    if (kind == "failure") frame["_failure"] = new JObject { ["operationId"] = request["operation_id"], ["gate"] = "blocked" };
                }
                else frame["_userDialogs"] = new JObject { ["model"] = "Sample", ["items"] = new JArray(), ["note"] = UserDialogBuffer.Note };
                if (kind == "error") frame.Remove("_operation"); // A legacy error has no operation receipt.
                host.Send(frame);
            };
            var context = TargetCallContext.Begin();
            try
            {
                var response = JObject.Parse(await MetaTools.SwitchTarget("pid:" + Pid, verify: true));
                Assert.Equal(verified, response.Value<bool>("ok"));
                Assert.Equal(verified, response.Value<bool>("verified"));
                Assert.Null(context.Payload);
                if (kind == "pending" || kind == "busy" || kind == "failure")
                    Assert.Equal(Assert.Single(wire.Requests)["operation_id"], response["_operation"]["operationId"]);
                if (kind == "failure") Assert.Equal("blocked", response["_failure"]["gate"]);
                if (kind == "success")
                {
                    // The verify probe is the call that receives this once-only report; it must not be lost there.
                    Assert.Equal("Sample", response["_userDialogs"]["model"]);
                }
            }
            finally { TargetCallContext.End(context); }
        }

        [Fact]
        public async Task Timed_out_read_has_session_status_and_a_status_wait_returns_when_it_finishes()
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            JObject first = null;
            wire.OnCommand = (request, host) =>
            {
                if (first != null) { host.Send(Final(request)); return; }
                first = request;
                // The add-in's own timeout receipt; reads have no ledger record.
                host.Send(new JObject { ["id"] = request["id"], ["success"] = false, ["error"] = "REVIT_OPERATION_TIMED_OUT",
                    ["_operation"] = new JObject { ["operationId"] = request["operation_id"], ["execution"] = "timed_out_running",
                        ["outcome"] = "unknown", ["complete"] = false, ["mutationApplied"] = null } });
            };
            var receipt = await Send("list_sheets");
            var operationId = receipt["_operation"].Value<string>("operationId");

            var status = JObject.Parse(await FailureTools.GetOperationStatus(operationId));
            Assert.True(status.Value<bool>("available"));
            Assert.Equal("gateway_session", status["source"]);
            Assert.Equal("timed_out_running", status["execution"]);
            Assert.Null(status["waitedSeconds"]);

            var expired = JObject.Parse(await FailureTools.GetOperationStatus(operationId, waitSeconds: 1));
            Assert.True(expired.Value<bool>("stillWaiting"));
            Assert.True(expired.Value<double>("waitedSeconds") >= 1);

            var waiting = FailureTools.GetOperationStatus(operationId, waitSeconds: 30);
            await Task.Delay(200);
            Assert.False(waiting.IsCompleted);
            wire.Send(Final(first));
            var finished = JObject.Parse(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("completed", finished["execution"]);
            Assert.Equal("Test View", finished["finalResult"]["data"]["viewName"]);
            Assert.True(finished.Value<double>("waitedSeconds") < 30);
            Assert.Null(finished["stillWaiting"]);

            // Read once by status: the next response does not repeat it, and status still answers.
            Assert.Null(Delivered(await Send())["_previousOperation"]);
            Assert.Equal("completed", JObject.Parse(await FailureTools.GetOperationStatus(operationId))["execution"]);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Ledger_status_keeps_the_sessions_bounded_user_report_before_marking_it_read(bool summaryFirst, bool oversized)
        {
            using var wire = new WireHost();
            Descriptor(wire.Port);
            JObject first = null;
            wire.OnCommand = (request, host) =>
            {
                if (first != null) { host.Send(Final(request)); return; }
                first = request;
                host.Send(new JObject { ["id"] = request["id"], ["frame"] = "event", ["event"] = "dialog_wait",
                    ["_operation"] = new JObject { ["operationId"] = request["operation_id"],
                        ["execution"] = "waiting_for_user", ["complete"] = false } });
            };
            var receipt = await Send("open_model");
            var operationId = receipt["_operation"].Value<string>("operationId");
            var pending = Pending[first.Value<string>("id")];
            var final = Final(first);
            final["_userDialogs"] = new JObject { ["model"] = "Sample", ["items"] = new JArray(
                new JObject { ["code"] = "OutsideMcp", ["text"] = oversized ? new string('漢', 3000) : "Already closed." }) };
            _ledger.SaveOperation(new FailureOperation { OperationId = operationId, Execution = "completed",
                Outcome = "committed", MutationApplied = true, FinalResult = final });
            Assert.Null(_ledger.GetOperation(operationId).FinalResult["_userDialogs"]); // Ephemeral, never written to the ledger.
            wire.Send(final);
            await pending.Execution.Task.WaitAsync(ExecutionWait);
            if (summaryFirst)
                Assert.Equal("Sample", Assert.Single((JArray)Delivered(await Send())["_previousOperation"])["_userDialogs"]["model"]);

            var status = JObject.Parse(await FailureTools.GetOperationStatus(operationId));
            Assert.Equal("Test View", status["finalResult"]["data"]["viewName"]);
            if (oversized) Assert.Null(status["finalResult"]["_userDialogs"]);
            else Assert.Equal("OutsideMcp", status["finalResult"]["_userDialogs"]?["items"]?[0]?["code"]);
            Assert.Null(Delivered(await Send())["_previousOperation"]);
        }

        [Fact]
        public async Task Status_wait_follows_the_ledger_when_the_session_does_not_hold_the_request()
        {
            var interval = FailureTools.WaitPollInterval;
            FailureTools.WaitPollInterval = TimeSpan.FromMilliseconds(50);
            try
            {
                _ledger.SaveOperation(new FailureOperation { OperationId = "ledger-op", Execution = "waiting_for_user", Outcome = "unknown" });
                var waiting = FailureTools.GetOperationStatus("ledger-op", waitSeconds: 30);
                await Task.Delay(200);
                Assert.False(waiting.IsCompleted);
                _ledger.SaveOperation(new FailureOperation { OperationId = "ledger-op", Execution = "completed", Outcome = "committed", MutationApplied = true });
                var finished = JObject.Parse(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal("committed", finished["outcome"]);
                Assert.Null(finished["stillWaiting"]);
                // Nothing to wait for: an unknown operation answers at once.
                var unknown = JObject.Parse(await FailureTools.GetOperationStatus("unknown-op", waitSeconds: 30).WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.False(unknown.Value<bool>("available"));
            }
            finally { FailureTools.WaitPollInterval = interval; }
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(91)]
        public async Task Status_wait_is_bounded(int waitSeconds)
        {
            var response = JObject.Parse(await FailureTools.GetOperationStatus("any-op", waitSeconds));
            Assert.Equal("INVALID_ARGUMENT", response["error"]);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Oversized_result_suggests_a_narrower_request_only_for_a_read(bool isRead)
        {
            var finished = new TaskCompletionSource<string>();
            finished.SetResult(new JObject { ["success"] = true, ["data"] = new JObject { ["rows"] = new string('x', PreviousOperationTracker.MaxDataBytes) } }.ToString());
            ToolGateway.PreviousOperations.Remember("big-op", "revit_list_sheets", finished.Task, "timed_out_running", isRead);
            var data = ToolGateway.PreviousOperations.Status("big-op")["finalResult"]["data"];
            Assert.True(data.Value<bool>("omitted"));
            Assert.Equal(isRead, data.Value<string>("reason").Contains("narrower"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Real_transport_token_rejection_refreshes_descriptor_and_retries(bool pipe)
        {
            var oldYear = PluginAuthToken.RevitVersion;
            PluginAuthToken.RevitVersion = "2024";
            var nativeDir = Path.Combine(_root, "native");
            Directory.CreateDirectory(nativeDir);
            var pipeName = pipe ? "rvt-gateway-auth-" + Guid.NewGuid().ToString("N") : null;
            var port = 0;
            var connections = 0;
            Action<string> log = message =>
            {
                if (message != "Client connected" && message != "Auth rejected") return;
                Interlocked.Increment(ref connections);
                Descriptor(port, token: PluginAuthToken.Current, pipe: pipeName);
            };
            using ITransportServer transport = pipe
                ? new PipeTransportServer(nativeDir, log, pipeName)
                : new TcpTransportServer(nativeDir, log);
            try
            {
                var dispatched = 0;
                transport.Start((line, completion) =>
                {
                    Interlocked.Increment(ref dispatched);
                    completion.SetResult(Final(JObject.Parse(line)).ToString(Formatting.None));
                });
                if (transport is TcpTransportServer tcp) port = tcp.Port;
                Descriptor(port, token: "stale-token", pipe: pipeName);
                var data = await Send().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal("Test View", data["viewName"]);
                Assert.Equal(2, connections);
                Assert.Equal(1, dispatched);
            }
            finally { ToolGateway.CloseConnection(); transport.Stop(); PluginAuthToken.RevitVersion = oldYear; }
        }
    }
}
