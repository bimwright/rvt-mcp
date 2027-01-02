using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Targeting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using Xunit;
using ServerAuthToken = RvtMcp.Server.AuthToken;

namespace RvtMcp.Tests
{
    [Collection("ServerStateConfig")]
    public sealed class AgentReportsCapabilityTests
    {
        [Fact]
        public async Task Missing_capability_is_rejected_before_the_report_reaches_the_addin()
        {
            using var wire = new ReportTestWire(agentReports: false);
            var result = await wire.Send();

            var error = result.Value<string>("error");
            Assert.StartsWith("AGENT_REPORTS_CAPABILITY_REQUIRED:", error);
            Assert.Contains("gateway", error);
            Assert.Contains("add-in", error);
            Assert.Contains("Setup", error);
            Assert.Equal("not_started", result["_operation"].Value<string>("outcome"));
            Assert.Empty(wire.Requests);
        }

        [Fact]
        public async Task Advertised_capability_allows_the_report_to_reach_the_addin()
        {
            using var wire = new ReportTestWire(agentReports: true);
            var result = await wire.Send();

            Assert.True(result.Value<bool>("ok"));
            Assert.Equal("report_task_result", Assert.Single(wire.Requests).Value<string>("command"));
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task Explicit_selection_requires_provenance_capability_and_metadata_is_gateway_owned(bool supported)
        {
            using var wire = new ReportTestWire(true, provenance: supported);
            var result = await wire.Send(new { task_id = "job", outcome = "completed", summary = "Done", call_ids = "[]" });
            if (!supported)
            {
                Assert.StartsWith("AGENT_REPORT_PROVENANCE_REQUIRED:", result.Value<string>("error")); Assert.Empty(wire.Requests);
            }
            else
            {
                var context = Assert.Single(wire.Requests)["report_context"].ToObject<ReportCallContext>();
                Assert.True(context.IsValid); Assert.Equal(Assert.Single(wire.Requests).Value<string>("operation_id"), context.CallId);
            }
        }

        [Theory]
        [InlineData("claude-code")] [InlineData(null)]
        public async Task The_agent_name_reaches_the_addin_only_when_the_client_sent_one(string clientName)
        {
            var previous = ToolGateway.ClientName;
            ToolGateway.ClientName = clientName;
            try
            {
                using var wire = new ReportTestWire(agentReports: true);
                await wire.Send();
                var context = (JObject)Assert.Single(wire.Requests)["report_context"];
                Assert.Equal(clientName, context.Value<string>("client_name"));
                Assert.Equal(clientName != null, context.ContainsKey("client_name"));
            }
            finally { ToolGateway.ClientName = previous; }
        }

        [Theory]
        [InlineData(true)] [InlineData(false)]
        public async Task Describe_api_needs_an_addin_that_advertises_it_with_or_without_a_document(bool confirmDocument)
        {
            using (var old = new ReportTestWire(agentReports: true, confirmDocument: confirmDocument))
            {
                var refused = await old.Send("describe_api", new { type = "Wall" });
                Assert.StartsWith("CAPABILITY_REQUIRED: the pinned Revit add-in predates revit_describe_api.", refused.Value<string>("error"));
                Assert.Empty(old.Requests);
            }
            using var current = new ReportTestWire(agentReports: true, confirmDocument: confirmDocument, describeApi: true);
            var result = await current.Send("describe_api", new { type = "Wall" });
            Assert.True(result.Value<bool>("ok"));
            Assert.Equal("describe_api", Assert.Single(current.Requests).Value<string>("command"));
        }

        [Fact]
        public async Task Parameter_dry_run_is_not_sent_to_an_addin_that_would_ignore_it()
        {
            foreach (var command in ToolGateway.ParameterDryRunCommands)
            {
                using (var old = new ReportTestWire(agentReports: true))
                {
                    foreach (var parameters in new object[] { new { dryRun = true }, new { dry_run = true } })
                    {
                        var refused = await old.Send(command, parameters);
                        Assert.StartsWith("CAPABILITY_REQUIRED: the pinned Revit add-in predates the dry run of revit_" + command, refused.Value<string>("error"));
                    }
                    Assert.Empty(old.Requests);
                    Assert.True((await old.Send(command, new { dryRun = false })).Value<bool>("ok"));
                }
                using var current = new ReportTestWire(agentReports: true, parameterDryRun: true);
                Assert.True((await current.Send(command, new { dryRun = true })).Value<bool>("ok"));
                Assert.Equal(command, Assert.Single(current.Requests).Value<string>("command"));
            }
        }

        [Fact]
        public async Task Dry_run_inside_a_batch_or_baked_tool_is_not_sent_to_an_addin_that_would_ignore_it()
        {
            object Batch(object parameters) => new { commands = new object[] { new { command = "create_level", @params = new { elevation = 1 } }, new { command = "set_wall_top", @params = parameters } } };
            object Baked(object parameters) => new { name = "preset", @params = parameters };
            using (var old = new ReportTestWire(agentReports: true))
            {
                Assert.Contains("dry run of revit_set_wall_top", (await old.Send("batch_execute", Batch(new { dry_run = true }))).Value<string>("error"));
                Assert.Contains("dry run of revit_run_baked_tool", (await old.Send("run_baked_tool", Baked(new { dryRun = "yes" }))).Value<string>("error"));
                Assert.Empty(old.Requests);
                Assert.True((await old.Send("batch_execute", Batch(new { dry_run = false }))).Value<bool>("ok"));
                Assert.True((await old.Send("run_baked_tool", Baked(new { }))).Value<bool>("ok"));
            }
            using var current = new ReportTestWire(agentReports: true, parameterDryRun: true);
            Assert.True((await current.Send("batch_execute", Batch(new { dry_run = true }))).Value<bool>("ok"));
        }

        // RV-CAP-01: report_media_v1 gates report attachments and show_report lightbox/attachment options.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Report_attachments_require_report_media_v1_capability(bool supported)
        {
            using var wire = new ReportTestWire(agentReports: true, reportMedia: supported);
            var result = await wire.Send("report_task_result", new
            {
                task_id = "job-media",
                outcome = "completed",
                summary = "Done",
                attachments = "[{\"id\":\"shot_1\",\"source_path\":\"C:\\\\captures\\\\a.png\"}]"
            });

            if (!supported)
            {
                Assert.StartsWith("REPORT_MEDIA_CAPABILITY_REQUIRED:", result.Value<string>("error"));
                Assert.Empty(wire.Requests);
            }
            else
            {
                Assert.True(result.Value<bool>("ok"));
                Assert.Equal("report_task_result", Assert.Single(wire.Requests).Value<string>("command"));
            }
        }

        [Theory]
        [InlineData(false, "plan_1", false)]
        [InlineData(false, null, true)]
        [InlineData(true, "plan_1", true)]
        public async Task Show_report_attachment_or_lightbox_requires_report_media_v1_capability(bool supported, string attachmentId, bool openLightbox)
        {
            using var wire = new ReportTestWire(agentReports: true, reportMedia: supported);
            var result = await wire.Send("show_report", new
            {
                report_id = "0123456789abcdef0123456789abcdef",
                attachment_id = attachmentId,
                open_lightbox = openLightbox ? (bool?)true : null
            });

            if (!supported)
            {
                Assert.StartsWith("REPORT_MEDIA_CAPABILITY_REQUIRED:", result.Value<string>("error"));
                Assert.Empty(wire.Requests);
            }
            else
            {
                Assert.True(result.Value<bool>("ok"));
                Assert.Equal("show_report", Assert.Single(wire.Requests).Value<string>("command"));
            }
        }

        [Fact]
        public async Task Plain_report_and_show_report_still_work_without_report_media_v1()
        {
            using var wire = new ReportTestWire(agentReports: true, reportMedia: false);
            var reportResult = await wire.Send("report_task_result", new
            {
                task_id = "job-plain",
                outcome = "completed",
                summary = "Done"
            });
            var showResult = await wire.Send("show_report", new
            {
                report_id = "0123456789abcdef0123456789abcdef"
            });

            Assert.True(reportResult.Value<bool>("ok"));
            Assert.True(showResult.Value<bool>("ok"));
            Assert.Equal(2, wire.Requests.Count);
        }

        // P2-01: batch_execute wrapping show_report(attachment_id/open_lightbox) or report_task_result(attachments)
        // must NOT bypass report_media_v1 capability check.
        [Fact]
        public async Task P2_01_Batch_execute_cannot_bypass_report_media_v1_capability_check()
        {
            const string reportId = "0123456789abcdef0123456789abcdef";
            object BatchWith(string subCommand, object subParams) => new
            {
                commands = new object[]
                {
                    new { command = "get_project_info", @params = new { } },
                    new { command = subCommand, @params = subParams }
                }
            };

            using (var old = new ReportTestWire(agentReports: true, reportMedia: false))
            {
                var r1 = await old.Send("batch_execute", BatchWith("show_report", new { report_id = reportId, attachment_id = "plan_1" }));
                Assert.StartsWith("REPORT_MEDIA_CAPABILITY_REQUIRED:", r1.Value<string>("error"));

                var r2 = await old.Send("batch_execute", BatchWith("show_report", new { report_id = reportId, open_lightbox = true }));
                Assert.StartsWith("REPORT_MEDIA_CAPABILITY_REQUIRED:", r2.Value<string>("error"));

                var r3 = await old.Send("batch_execute", BatchWith("report_task_result", new
                {
                    task_id = "job-batch",
                    outcome = "completed",
                    summary = "Done",
                    attachments = "[{\"id\":\"a1\",\"source_path\":\"C:\\\\captures\\\\a.png\"}]"
                }));
                Assert.StartsWith("REPORT_MEDIA_CAPABILITY_REQUIRED:", r3.Value<string>("error"));
                Assert.Empty(old.Requests);

                // Plain show_report inside batch_execute without media args is still allowed without report_media_v1.
                var plainOk = await old.Send("batch_execute", BatchWith("show_report", new { report_id = reportId }));
                Assert.True(plainOk.Value<bool>("ok"));
                Assert.Single(old.Requests);
            }

            using var current = new ReportTestWire(agentReports: true, reportMedia: true);
            var ok = await current.Send("batch_execute", BatchWith("show_report", new { report_id = reportId, attachment_id = "plan_1", open_lightbox = true }));
            Assert.True(ok.Value<bool>("ok"));
            Assert.Single(current.Requests);
        }

        [Fact]
        public async Task Fake_host_diagnostics_are_written_only_to_the_test_directory()
        {
            using var wire = new ReportTestWire(agentReports: true);
            await wire.Send();
            Assert.Equal(TestDiagnostics.Root, DiagnosticLog.LocalAppDataOverride);
            Assert.True(DiagnosticLog.Flush(5000));
            var log = Path.Combine(TestDiagnostics.Root, "Bimwright", "rvt-mcp", "rvt-mcp.log");
            Assert.Contains("revit-2024-484848", File.ReadAllText(log));
        }
    }

    // An isolated fake descriptor and loopback add-in; never scans or contacts a live Revit.
    internal sealed class ReportTestWire : IDisposable
    {
        private const int Pid = 484848;
        private static readonly DateTime Start = new DateTime(2026, 10, 8, 8, 0, 0, DateTimeKind.Utc);
        private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-report-wire-" + Guid.NewGuid().ToString("N"));
        private readonly string _oldDir = ServerAuthToken.DiscoveryDirOverride;
        private readonly RvtMcpConfig _oldConfig = ServerState.Config;
        private readonly RvtMcp.ToolCatalog.ToolCatalog _oldCatalog = ServerState.ToolCatalog;
        private readonly Func<string, object, int?, Task<JObject>> _oldSend = ToolGateway.SendOverride;
        private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        private TcpClient _client;
        public ConcurrentQueue<JObject> Requests { get; } = new ConcurrentQueue<JObject>();

        public ReportTestWire(bool agentReports, bool readOnly = false, bool confirmDocument = true, bool provenance = false, bool describeApi = false, bool parameterDryRun = false, bool reportMedia = false, bool batchStepBinding = false)
        {
            Directory.CreateDirectory(_root);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            new Thread(Serve) { IsBackground = true }.Start();
            var capabilities = new JArray("tool_catalog", "controlled_failures_v1", "document_target_v1");
            if (agentReports) capabilities.Add("agent_reports_v1");
            if (provenance) capabilities.Add("agent_report_provenance_v1");
            if (reportMedia) capabilities.Add("report_media_v1");
            if (describeApi) capabilities.Add("describe_api_v1");
            if (parameterDryRun) capabilities.Add("parameter_dry_run_v1");
            if (batchStepBinding) capabilities.Add("batch_step_binding_v1");
            var descriptor = new JObject
            {
                ["schema_version"] = 3, ["host_app"] = "revit", ["host_year"] = 2024,
                ["pid"] = Pid, ["process_start_utc"] = Start.ToString("o"), ["target_id"] = "revit-2024-" + Pid,
                ["transport"] = "tcp", ["port"] = port, ["auth_token"] = "synthetic-token",
                ["capabilities"] = capabilities
            };
            File.WriteAllText(Path.Combine(_root, "revit-2024-" + Pid + ".json"), descriptor.ToString(Formatting.None));
            ServerAuthToken.DiscoveryDirOverride = _root;
            ToolGateway.ResetForTests();
            ToolGateway.SendOverride = null;
            var config = new RvtMcpConfig { EnableChangeHistory = false, ReadOnly = readOnly };
            ServerState.Config = config;
            ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config);
            RevitTargetBinding.ResetForTests(new FakeProbe());
            RevitTargetBinding.Switch(TargetSelector.ForPid(Pid), RevitTargetBinding.Scan().Live);
            if (confirmDocument) RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "synthetic-doc");
        }

        private sealed class FakeProbe : IProcessProbe
        {
            public ProcessProbeResult Probe(int pid) => pid == Pid
                ? new ProcessProbeResult(ProcessState.Running, Start, "Synthetic Revit")
                : new ProcessProbeResult(ProcessState.NotFound, null, null);
        }

        private void Serve()
        {
            try
            {
                using var client = _listener.AcceptTcpClient();
                _client = client;
                using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
                using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var request = JObject.Parse(line);
                    if (request.Value<string>("command") != "set_tool_catalog") Requests.Enqueue(request);
                    var response = new JObject { ["id"] = request["id"], ["success"] = true, ["data"] = new JObject { ["ok"] = true } };
                    writer.WriteLine(response.ToString(Formatting.None));
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        public Task<JObject> Send(object parameters = null) =>
            Send("report_task_result", parameters ?? new { task_id = "job-1", outcome = "completed", summary = "Done" });

        public async Task<JObject> Send(string command, object parameters)
        {
            var context = TargetCallContext.Begin();
            try { return await ToolGateway.SendToRevit(command, parameters); }
            finally { TargetCallContext.End(context); }
        }

        public void Dispose()
        {
            ToolGateway.ResetForTests();
            RevitTargetBinding.ResetForTests();
            ServerAuthToken.DiscoveryDirOverride = _oldDir;
            ServerState.Config = _oldConfig;
            ServerState.ToolCatalog = _oldCatalog;
            ToolGateway.SendOverride = _oldSend;
            _client?.Close();
            _listener.Stop();
            try { TestDiagnostics.DeleteTempDirectory(_root, "rvt-report-wire-"); } catch (IOException) { }
        }
    }
}
