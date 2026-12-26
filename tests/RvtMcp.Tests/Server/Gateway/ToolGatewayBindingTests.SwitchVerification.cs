using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Bimwright.Targeting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>
    /// Target binding through the real MCP tools and the fake TCP add-in. A switch whose
    /// verification fails leaves the previous binding exactly as it was: instance, confirmed
    /// document and generation (FC-TGT-01, FC-TGT-03). A changed confirmed document blocks
    /// writes only, until switch_target verifies again (FC-DOC-04, FC-DOC-05).
    /// </summary>
    public partial class ToolGatewayBindingTests
    {
        private const string DocA = "doc-a";
        private const string DocB = "doc-b";

        // The binding as revit_get_current_target and the switch response report it.
        // Live connection and window-title fields are left out.
        private static readonly string[] BindingKeys =
        {
            "selector", "binding", "binding_state", "generation", "bound_target_id", "bound_pid", "bound_host_year",
            "identity_verified", "confirmation_required", "selection_confirmed", "confirmed_document_id",
            "expected_document_id", "last_switch",
        };

        private static RvtMcpConfig SwitchMcpConfig() => new RvtMcpConfig
        {
            Toolsets = new List<string> { "query", "create", "meta" },
            EnableChangeHistory = false
        };

        private static JObject Stamp(int pid, string documentId) => new JObject
        {
            ["target_id"] = "revit-2024-" + pid, ["pid"] = pid, ["host_year"] = 2024, ["document_id"] = documentId
        };

        private static JObject BindingFields(JToken block) =>
            new JObject(BindingKeys.Select(key => new JProperty(key, block[key]?.DeepClone())));

        private static void AssertSameBinding(JObject expected, JToken actual, string where)
        {
            var observed = BindingFields(actual);
            Assert.True(JToken.DeepEquals(expected, observed),
                where + ": expected " + expected.ToString(Formatting.None) + " but was " + observed.ToString(Formatting.None));
        }

        private static Task<ToolArgumentGuardTests.CallResult> SwitchTo(ToolArgumentGuardTests.Harness rpc, int pid,
            bool rebind = false, string expectedDocumentId = null)
        {
            var arguments = new JObject { ["version"] = "pid:" + pid, ["verify"] = true, ["rebind"] = rebind };
            if (expectedDocumentId != null) arguments["expectedDocumentId"] = expectedDocumentId;
            return rpc.CallAsync("revit_switch_target", arguments.ToString(Formatting.None));
        }

        private static async Task<JObject> CurrentTarget(ToolArgumentGuardTests.Harness rpc)
        {
            var current = await rpc.CallAsync("revit_get_current_target", "{}");
            Assert.False(current.IsError, current.Text);
            return current.Data;
        }

        private static Task<ToolArgumentGuardTests.CallResult> CreateLevel(ToolArgumentGuardTests.Harness rpc)
            => rpc.CallAsync("revit_create_level", "{\"elevation\":3000}");

        private void RemoveCapability(int pid, string capability)
        {
            var path = Path.Combine(_dir, $"revit-2024-{pid}.json");
            var descriptor = JObject.Parse(File.ReadAllText(path));
            var capabilities = (JArray)descriptor["capabilities"];
            capabilities.Where(value => value.Value<string>() == capability).ToList().ForEach(value => value.Remove());
            File.WriteAllText(path, descriptor.ToString(Formatting.None));
        }

        private FakeTcpHost StartConfirmableA()
        {
            var hostA = new FakeTcpHost { TargetStamp = Stamp(PidA, DocA) };
            _probe.Set(PidA, ProcessState.Running, StartA, "Revit A");
            WritePerInstanceDescriptor(PidA, 2024, StartA, "tcp", hostA.Port, null, "tok-a");
            return hostA;
        }

        private static async Task<JObject> ConfirmA(ToolArgumentGuardTests.Harness rpc)
        {
            var confirmed = await SwitchTo(rpc, PidA);
            Assert.False(confirmed.IsError, confirmed.Text);
            Assert.True(confirmed.Data.Value<bool>("verified"));
            var current = await CurrentTarget(rpc);
            Assert.Equal(PidA, current.Value<int>("bound_pid"));
            Assert.Equal(DocA, current.Value<string>("confirmed_document_id"));
            Assert.Equal("bound", current.Value<string>("binding_state"));
            return BindingFields(current);
        }

        [Fact]
        public async Task FC_TGT_01_unbound_switch_verifies_and_binds_B_with_its_document()
        {
            using var hostA = StartConfirmableA();
            using var hostB = new FakeTcpHost { TargetStamp = Stamp(PidB, DocB) };
            _probe.Set(PidB, ProcessState.Running, StartB, "Revit B");
            WritePerInstanceDescriptor(PidB, 2024, StartB, "tcp", hostB.Port, null, "tok-b");
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            Assert.Equal("none", (await CurrentTarget(rpc)).Value<string>("binding_state"));

            var result = await SwitchTo(rpc, PidB);

            Assert.False(result.IsError, result.Text);
            Assert.True(result.Data.Value<bool>("ok"));
            Assert.True(result.Data.Value<bool>("verified"));
            Assert.Equal(DocB, result.Data["document"].Value<string>("document_id"));
            var current = await CurrentTarget(rpc);
            AssertSameBinding(BindingFields(result.Data["binding"]), current, "get_current_target after the switch");
            Assert.Equal(PidB, current.Value<int>("bound_pid"));
            Assert.Equal(DocB, current.Value<string>("confirmed_document_id"));
            Assert.True(current.Value<bool>("selection_confirmed"));
            Assert.False(current.Value<bool>("confirmation_required"));
            Assert.True(current.Value<long>("generation") > 0);

            var write = await CreateLevel(rpc);

            Assert.False(write.IsError, write.Text);
            Assert.Equal(new[] { "get_current_view_info", "create_level" }, hostB.Commands);
            Assert.Equal(DocB, hostB.Requests.Last().Value<string>("expected_document_id"));
            Assert.Empty(hostA.Requests);
            Assert.Equal(0, hostA.Connections);
        }

        // FC-TGT-01 / FC-TGT-03: A is confirmed, the agent leaves it with rebind=true, and B cannot be verified.
        [Theory]
        [InlineData("unreachable", "TARGET_UNAVAILABLE", false)]
        [InlineData("handshake_timeout", "TARGET_BUSY", false)]
        [InlineData("older_plugin", "PAIRING_REQUIRED", false)]
        [InlineData("no_document", "DOCUMENT_UNCONFIRMED", true)]
        [InlineData("probe_timed_out", "REVIT_OPERATION_TIMED_OUT", true)]
        public async Task FC_TGT_01_failed_verification_of_B_keeps_A_its_document_and_generation(
            string failure, string code, bool probeReachesB)
        {
            using var hostA = StartConfirmableA();
            FakeTcpHost hostB = null;
            int portB;
            if (failure == "unreachable")
            {
                var closed = new TcpListener(IPAddress.Loopback, 0);
                closed.Start();
                portB = ((IPEndPoint)closed.LocalEndpoint).Port;
                closed.Stop();
            }
            else
            {
                hostB = new FakeTcpHost
                {
                    TargetStamp = Stamp(PidB, failure == "no_document" ? null : DocB),
                    AnswerHandshake = failure != "handshake_timeout"
                };
                if (failure == "probe_timed_out")
                    hostB.ResponseOverride = request => new JObject
                    {
                        ["id"] = request["id"], ["success"] = false, ["error"] = "REVIT_OPERATION_TIMED_OUT",
                        ["_target"] = Stamp(PidB, DocB),
                        ["_operation"] = new JObject
                        {
                            ["operationId"] = request["operation_id"], ["execution"] = "timed_out_running",
                            ["outcome"] = "unknown", ["complete"] = false, ["mutationApplied"] = null
                        }
                    };
                portB = hostB.Port;
            }
            using var disposeB = hostB;
            _probe.Set(PidB, ProcessState.Running, StartB, "Revit B");
            WritePerInstanceDescriptor(PidB, 2024, StartB, "tcp", portB, null, "tok-b");
            if (failure == "older_plugin") RemoveCapability(PidB, "document_target_v1");
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            var before = await ConfirmA(rpc);

            var result = await SwitchTo(rpc, PidB, rebind: true);

            Assert.True(result.IsError, result.Text);
            Assert.False(result.Data.Value<bool>("ok"));
            Assert.False(result.Data.Value<bool>("verified"));
            Assert.True(result.Data.Value<bool>("restored_previous"));
            Assert.Contains(code, result.Data.Value<string>("verifyError"));
            AssertSameBinding(before, result.Data["binding"], "switch response binding");
            AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the failed switch");
            Assert.Equal(probeReachesB ? new[] { "get_current_view_info" } : new string[0],
                hostB?.Requests.Select(request => request.Value<string>("command")).ToArray() ?? new string[0]);
            var requestsAtB = hostB?.Requests.Count ?? 0;
            var connectionsAtB = hostB?.Connections ?? 0;

            // A following write and read still go to A, with A's confirmed document.
            var write = await CreateLevel(rpc);
            Assert.False(write.IsError, write.Text);
            Assert.Equal("create_level", hostA.Commands.Last());
            Assert.Equal(DocA, hostA.Requests.Last().Value<string>("expected_document_id"));
            var read = await rpc.CallAsync("revit_get_current_view_info", "{}");
            Assert.False(read.IsError, read.Text);
            Assert.Equal("get_current_view_info", hostA.Commands.Last());

            // Zero commands reached B after the failure.
            Assert.Equal(requestsAtB, hostB?.Requests.Count ?? 0);
            Assert.Equal(connectionsAtB, hostB?.Connections ?? 0);
            AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the write");
        }

        // B as a live instance whose verification fails the given way; null host when nothing listens.
        private FakeTcpHost StartUnverifiableB(string failure)
        {
            FakeTcpHost hostB = null;
            int portB;
            if (failure == "unreachable")
            {
                var closed = new TcpListener(IPAddress.Loopback, 0);
                closed.Start();
                portB = ((IPEndPoint)closed.LocalEndpoint).Port;
                closed.Stop();
            }
            else
            {
                hostB = new FakeTcpHost
                {
                    TargetStamp = Stamp(PidB, failure == "no_document" ? null : DocB),
                    AnswerHandshake = failure != "handshake_timeout"
                };
                if (failure == "probe_timed_out")
                    hostB.ResponseOverride = request => new JObject
                    {
                        ["id"] = request["id"], ["success"] = false, ["error"] = "REVIT_OPERATION_TIMED_OUT",
                        ["_target"] = Stamp(PidB, DocB),
                        ["_operation"] = new JObject
                        {
                            ["operationId"] = request["operation_id"], ["execution"] = "timed_out_running",
                            ["outcome"] = "unknown", ["complete"] = false, ["mutationApplied"] = null
                        }
                    };
                portB = hostB.Port;
            }
            _probe.Set(PidB, ProcessState.Running, StartB, "Revit B");
            WritePerInstanceDescriptor(PidB, 2024, StartB, "tcp", portB, null, "tok-b");
            if (failure == "older_plugin") RemoveCapability(PidB, "document_target_v1");
            return hostB;
        }

        private static void AssertUnbound(JToken block, string selector, string where)
        {
            Assert.True(block.Value<string>("binding_state") == "none" && block.Value<string>("binding") == "none"
                && block.Value<long>("generation") == 0 && block["bound_pid"].Type == JTokenType.Null
                && block.Value<string>("selector") == selector,
                where + ": expected no binding with selector " + selector + " but was " + BindingFields(block).ToString(Formatting.None));
        }

        // FC-TGT-01: with nothing selected, a switch to B whose verification fails selects nothing.
        // The refusal keeps its code and says the selection is unchanged; the next call is refused
        // as with no selection (two instances, auto selector) and reaches neither instance.
        [Theory]
        [InlineData("unreachable", "TARGET_UNAVAILABLE")]
        [InlineData("handshake_timeout", "TARGET_BUSY")]
        [InlineData("older_plugin", "PAIRING_REQUIRED")]
        [InlineData("no_document", "DOCUMENT_UNCONFIRMED")]
        [InlineData("probe_timed_out", "REVIT_OPERATION_TIMED_OUT")]
        public async Task FC_TGT_01_failed_verification_from_no_selection_leaves_nothing_selected(string failure, string code)
        {
            using var hostA = StartConfirmableA();
            using var hostB = StartUnverifiableB(failure);
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            var before = await CurrentTarget(rpc);
            AssertUnbound(before, "auto", "before the switch");

            var result = await SwitchTo(rpc, PidB);

            Assert.True(result.IsError, result.Text);
            Assert.False(result.Data.Value<bool>("ok"));
            Assert.False(result.Data.Value<bool>("verified"));
            Assert.True(result.Data.Value<bool>("restored_previous"));
            Assert.StartsWith(code, result.Data.Value<string>("verifyError"));
            Assert.Contains("The selection is unchanged: no Revit instance is selected", result.Data.Value<string>("verifyError"));
            AssertSameBinding(BindingFields(before), result.Data["binding"], "switch response binding");
            AssertSameBinding(BindingFields(before), await CurrentTarget(rpc), "get_current_target after the failed switch");
            var requestsAtB = hostB?.Requests.Count ?? 0;
            var connectionsAtB = hostB?.Connections ?? 0;

            var read = await rpc.CallAsync("revit_get_current_view_info", "{}");

            Assert.True(read.IsError, read.Text);
            Assert.StartsWith("AMBIGUOUS_TARGET:", read.Data.Value<string>("error"));
            Assert.Empty(hostA.Requests);
            Assert.Equal(requestsAtB, hostB?.Requests.Count ?? 0);
            Assert.Equal(connectionsAtB, hostB?.Connections ?? 0);
            AssertUnbound(await CurrentTarget(rpc), "auto", "get_current_target after the refused read");

            // A later successful verification binds as usual.
            var confirmed = await SwitchTo(rpc, PidA);
            Assert.False(confirmed.IsError, confirmed.Text);
            Assert.True(confirmed.Data.Value<bool>("verified"));
            var write = await CreateLevel(rpc);
            Assert.False(write.IsError, write.Text);
            Assert.Equal(new[] { "get_current_view_info", "create_level" }, hostA.Commands);
            Assert.Equal(DocA, hostA.Requests.Last().Value<string>("expected_document_id"));
            Assert.Equal(requestsAtB, hostB?.Requests.Count ?? 0);
        }

        // FC-TGT-01: with A confirmed, a failed verification of B keeps A and says so, whether the
        // probe answered (no_document) or never reached B (unreachable).
        [Theory]
        [InlineData("no_document", "DOCUMENT_UNCONFIRMED")]
        [InlineData("unreachable", "TARGET_UNAVAILABLE")]
        public async Task FC_TGT_01_failed_verification_of_B_says_A_stays_selected_with_its_document(string failure, string code)
        {
            using var hostA = StartConfirmableA();
            using var hostB = StartUnverifiableB(failure);
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            var before = await ConfirmA(rpc);

            var result = await SwitchTo(rpc, PidB, rebind: true);

            Assert.True(result.IsError, result.Text);
            Assert.True(result.Data.Value<bool>("restored_previous"));
            Assert.StartsWith(code, result.Data.Value<string>("verifyError"));
            Assert.EndsWith($"The selection is unchanged: this session still uses revit-2024-{PidA} with confirmed document {DocA}.",
                result.Data.Value<string>("verifyError"));
            AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the failed switch");
        }

        // FC-TGT-01: after a failed verification from no selection, the first call auto-binds again
        // (implicit, unconfirmed: writes are refused before sending) under a new generation, and a
        // later verification of the same instance confirms it.
        [Fact]
        public async Task FC_TGT_01_after_a_failed_verification_from_no_selection_the_first_call_auto_binds_as_before()
        {
            using var hostB = StartUnverifiableB("no_document");
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            var before = BindingFields(await CurrentTarget(rpc));

            var result = await SwitchTo(rpc, PidB);

            Assert.True(result.IsError, result.Text);
            Assert.StartsWith("DOCUMENT_UNCONFIRMED:", result.Data.Value<string>("verifyError"));
            AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the failed switch");

            var read = await rpc.CallAsync("revit_get_current_view_info", "{}");

            Assert.False(read.IsError, read.Text);
            var current = await CurrentTarget(rpc);
            Assert.Equal("implicit", current.Value<string>("binding"));
            Assert.Equal(PidB, current.Value<int>("bound_pid"));
            Assert.False(current.Value<bool>("selection_confirmed"));
            // The failed switch used generation 1; the auto-binding does not reuse it.
            Assert.True(current.Value<long>("generation") > 1, current.ToString(Formatting.None));
            var refused = await CreateLevel(rpc);
            Assert.True(refused.IsError, refused.Text);
            Assert.StartsWith("TARGET_UNCONFIRMED:", refused.Data.Value<string>("error"));
            Assert.DoesNotContain("create_level", hostB.Commands);

            hostB.TargetStamp = Stamp(PidB, DocB);
            var confirmed = await SwitchTo(rpc, PidB);
            Assert.False(confirmed.IsError, confirmed.Text);
            Assert.True(confirmed.Data.Value<bool>("verified"));
            var write = await CreateLevel(rpc);
            Assert.False(write.IsError, write.Text);
            Assert.Equal("create_level", hostB.Commands.Last());
            Assert.Equal(DocB, hostB.Requests.Last().Value<string>("expected_document_id"));
        }

        // FC-TGT-01: a failed verification from no selection keeps the start-up --target selector,
        // so the next call binds the instance it names, not the one that failed verification.
        [Fact]
        public async Task FC_TGT_01_after_a_failed_verification_from_no_selection_the_start_up_target_applies_again()
        {
            RevitTargetBinding.ResetForTests(_probe, TargetSelector.ForPid(PidA));
            using var hostA = StartConfirmableA();
            using var hostB = StartUnverifiableB("no_document");
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            AssertUnbound(await CurrentTarget(rpc), "pid:" + PidA, "before the switch");

            var result = await SwitchTo(rpc, PidB);

            Assert.True(result.IsError, result.Text);
            Assert.Contains("The selection is unchanged: no Revit instance is selected (selector pid:" + PidA + ")",
                result.Data.Value<string>("verifyError"));
            AssertUnbound(await CurrentTarget(rpc), "pid:" + PidA, "get_current_target after the failed switch");
            var requestsAtB = hostB.Requests.Count;

            var read = await rpc.CallAsync("revit_get_current_view_info", "{}");

            Assert.False(read.IsError, read.Text);
            Assert.Equal(new[] { "get_current_view_info" }, hostA.Commands);
            Assert.Equal(requestsAtB, hostB.Requests.Count);
            var current = await CurrentTarget(rpc);
            Assert.Equal("explicit", current.Value<string>("binding"));
            Assert.Equal(PidA, current.Value<int>("bound_pid"));
        }

        [Fact]
        public async Task FC_DOC_02_same_pid_reverification_with_the_same_document_keeps_A_and_its_document()
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            await ConfirmA(rpc);

            var result = await SwitchTo(rpc, PidA);

            Assert.False(result.IsError, result.Text);
            Assert.True(result.Data.Value<bool>("verified"));
            Assert.Equal(DocA, result.Data["document"].Value<string>("document_id"));
            var current = await CurrentTarget(rpc);
            AssertSameBinding(BindingFields(result.Data["binding"]), current, "get_current_target after re-verification");
            Assert.Equal(PidA, current.Value<int>("bound_pid"));
            Assert.Equal(DocA, current.Value<string>("confirmed_document_id"));
            Assert.True(current.Value<bool>("selection_confirmed"));

            var write = await CreateLevel(rpc);

            Assert.False(write.IsError, write.Text);
            Assert.Equal("create_level", hostA.Commands.Last());
            Assert.Equal(DocA, hostA.Requests.Last().Value<string>("expected_document_id"));
        }

        // FC-DOC-04: re-verifying the same PID after another document became active is refused
        // without rebind or expectedDocumentId, and A keeps its document and generation.
        [Fact]
        public async Task FC_DOC_04_same_pid_reverification_after_a_document_change_keeps_A_its_document_and_generation()
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            var before = await ConfirmA(rpc);
            hostA.TargetStamp["document_id"] = DocB;

            var result = await SwitchTo(rpc, PidA);

            Assert.True(result.IsError, result.Text);
            Assert.False(result.Data.Value<bool>("verified"));
            Assert.True(result.Data.Value<bool>("restored_previous"));
            Assert.StartsWith("DOCUMENT_CHANGED:", result.Data.Value<string>("verifyError"));
            Assert.Contains("(" + DocB + ")", result.Data.Value<string>("verifyError"));
            AssertSameBinding(before, result.Data["binding"], "switch response binding");
            AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the refused re-verification");

            var write = await CreateLevel(rpc);

            Assert.True(write.IsError, write.Text);
            Assert.StartsWith("DOCUMENT_CHANGED:", write.Data.Value<string>("error"));
            Assert.DoesNotContain("create_level", hostA.Commands);
        }

        // FC-DOC-04 / FC-DOC-05: with another document active, reads and state commands run; a write
        // reaches the add-in's document check and its handler does not run; after switch_target(verify=true)
        // confirms the new document (rebind=true or expectedDocumentId) the write runs.
        [Theory]
        [InlineData(true, null)]
        [InlineData(false, DocB)]
        public async Task FC_DOC_05_changed_document_runs_reads_and_refuses_writes_until_switch_target_verifies_it(
            bool rebind, string expectedDocumentId)
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            var before = await ConfirmA(rpc);
            hostA.TargetStamp["document_id"] = DocB;
            var handled = hostA.Commands.Count;

            foreach (var tool in new[] { "revit_get_current_view_info", "revit_get_document_state", "revit_health",
                         "revit_get_current_target", "revit_list_available_targets" })
            {
                var read = await rpc.CallAsync(tool, "{}");
                Assert.False(read.IsError, tool + ": " + read.Text);
            }
            Assert.Equal(new[] { "get_current_view_info", "get_document_state", "health" }, hostA.Commands.Skip(handled));
            AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the reads");

            var refused = await CreateLevel(rpc);

            Assert.True(refused.IsError, refused.Text);
            Assert.StartsWith("DOCUMENT_CHANGED:", refused.Data.Value<string>("error"));
            Assert.Contains("expectedDocumentId=\"" + DocB + "\"", refused.Data.Value<string>("error"));
            Assert.Equal("not_started", refused.Data["_operation"].Value<string>("outcome"));
            Assert.Equal("create_level", hostA.Requests.Last().Value<string>("command"));
            Assert.Equal(DocA, hostA.Requests.Last().Value<string>("expected_document_id"));
            Assert.DoesNotContain("create_level", hostA.Commands);

            var confirmed = await SwitchTo(rpc, PidA, rebind, expectedDocumentId);

            Assert.False(confirmed.IsError, confirmed.Text);
            Assert.True(confirmed.Data.Value<bool>("verified"));
            Assert.Equal(DocB, (await CurrentTarget(rpc)).Value<string>("confirmed_document_id"));
            var write = await CreateLevel(rpc);
            Assert.False(write.IsError, write.Text);
            Assert.Equal("create_level", hostA.Commands.Last());
            Assert.Equal(DocB, hostA.Requests.Last().Value<string>("expected_document_id"));
        }
    }
}
