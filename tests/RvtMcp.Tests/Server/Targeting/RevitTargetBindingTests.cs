using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Bimwright.Targeting;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>
    /// Server binding facade over the shared core: snapshot shape, generation
    /// pinning, switch semantics, next-target proposal — with a fake probe.
    /// </summary>
    [Collection("ServerStateConfig")]
    public class RevitTargetBindingTests : IDisposable
    {
        private const int PidA = 424242;
        private const int PidB = 434343;
        private static readonly DateTime StartA = new DateTime(2026, 10, 6, 8, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime StartB = new DateTime(2026, 10, 6, 9, 0, 0, DateTimeKind.Utc);

        private sealed class FakeProbe : IProcessProbe
        {
            private readonly Dictionary<int, ProcessProbeResult> _byPid = new();

            public void Set(int pid, ProcessState state, DateTime? start = null, string title = null)
                => _byPid[pid] = new ProcessProbeResult(state, start, title);

            public ProcessProbeResult Probe(int pid)
                => _byPid.TryGetValue(pid, out var r) ? r : new ProcessProbeResult(ProcessState.NotFound, null, null);
        }

        private readonly FakeProbe _probe = new FakeProbe();

        public RevitTargetBindingTests()
        {
            _probe.Set(PidA, ProcessState.Running, StartA, "Revit A");
            _probe.Set(PidB, ProcessState.Running, StartB, "Revit B");
            RevitTargetBinding.ResetForTests(_probe);
        }

        public void Dispose() => RevitTargetBinding.ResetForTests();

        private static TargetCandidate Candidate(int pid, int year, DateTime start, string title)
        {
            var d = new TargetDescriptor
            {
                Product = HostProduct.Revit,
                HostApp = "revit",
                HostYear = year,
                Pid = pid,
                ProcessStartUtc = start,
                TargetId = $"revit-{year}-{pid}",
                Transport = "tcp",
                Port = 49301,
                AuthToken = "tok",
                Capabilities = new[] { "tool_catalog" },
                Source = DescriptorSource.PerInstance,
                FileName = $"revit-{year}-{pid}.json",
            };
            return new TargetCandidate(d, identityVerified: true, observedStartUtc: start, windowTitle: title);
        }

        private IReadOnlyList<TargetCandidate> Live() => TargetScan.Order(new[]
        {
            Candidate(PidA, 2024, StartA, "Revit A"),
            Candidate(PidB, 2024, StartB, "Revit B"),
        });

        [Fact]
        public void Pipe_access_denied_reports_target_unavailable_with_same_user_and_elevation_next_step()
        {
            var binding = new TargetBinding(HostProduct.Revit, TargetSelector.Auto, _probe, () => DateTime.UtcNow);

            var denied = binding.ReportConnectFailure(0, ConnectFailure.AccessDenied, Live());

            Assert.Equal(TargetCode.TargetUnavailable, denied.Code);
            Assert.Equal("pipe_access_denied", denied.Reason);
            Assert.False(denied.Sent);
            Assert.Equal("not_started", denied.Outcome);
            Assert.Equal(TargetBinding.AccessDeniedNextStep(HostProduct.Revit), denied.NextStep);
            Assert.Contains("same elevation", denied.NextStep);
            Assert.StartsWith("TARGET_UNAVAILABLE: ", denied.Message);
            Assert.EndsWith(denied.NextStep, denied.Message);
        }

        [Theory]
        [InlineData("DescriptorMissing", "descriptor_missing", "discovery file")]
        [InlineData("PipeNotFound", "pipe_not_found", "Named Pipe is not listening")]
        [InlineData("PipePidMismatch", "pipe_pid_mismatch", "process ID did not match")]
        [InlineData("TcpConnectFailed", "tcp_connect_failed", "TCP connection")]
        [InlineData("HandshakeClosed", "handshake_closed", "startup handshake")]
        [InlineData("TokenRejected", "token_rejected", "authentication token")]
        [InlineData("ConnectError", "connect_error", "rvt-mcp.log")]
        [InlineData("ConnectionClosedBeforeWrite", "connection_closed", "before the command was written")]
        public void Specific_unavailable_reasons_surface_reason_code_next_step_and_log_hint(
            string kindName, string expectedReason, string expectedPhrase)
        {
            var kind = Enum.Parse<ConnectFailure>(kindName);
            var binding = new TargetBinding(HostProduct.Revit, TargetSelector.Auto, _probe, () => DateTime.UtcNow);

            var payload = binding.ReportConnectFailure(0, kind, Live(), detail: "test_detail");

            Assert.Equal(TargetCode.TargetUnavailable, payload.Code);
            Assert.Equal(expectedReason, payload.Reason);
            Assert.False(payload.Sent);
            Assert.Equal("not_started", payload.Outcome);
            Assert.Contains(expectedPhrase, payload.NextStep);
            Assert.Contains(TargetBinding.GatewayLogHint, payload.NextStep);
            Assert.Equal(expectedReason, payload.ToJson().Value<string>("reason"));
        }

        [Fact]
        public void Client_sandboxed_connect_failure_reports_client_sandboxed_with_no_next_tool()
        {
            var binding = new TargetBinding(HostProduct.Revit, TargetSelector.Auto, _probe, () => DateTime.UtcNow);
            var originalOverride = ClientSandbox.OverrideForTests;
            var originalIntegrity = ClientSandbox.IntegrityRidOverrideForTests;
            try
            {
                ClientSandbox.OverrideForTests = ClientSandboxResult.NotDetected;
                ClientSandbox.IntegrityRidOverrideForTests = 0x1000u;

                var payload = binding.ReportConnectFailure(0, ConnectFailure.ClientSandboxed, Live());

                Assert.Equal(TargetCode.ClientSandboxed, payload.Code);
                Assert.Equal("client_sandboxed", payload.Reason);
                Assert.False(payload.Sent);
                Assert.Equal("not_started", payload.Outcome);
                Assert.Null(payload.RecommendedNextTool);
                Assert.Equal(ClientSandboxGuidance.LowIntegrityMessage, payload.Message);
                Assert.DoesNotContain("same elevation", payload.NextStep);
            }
            finally
            {
                ClientSandbox.OverrideForTests = originalOverride;
                ClientSandbox.IntegrityRidOverrideForTests = originalIntegrity;
            }
        }

        [Fact]
        public void Unavailable_and_busy_connect_failures_keep_their_default_next_step()
        {
            var binding = new TargetBinding(HostProduct.Revit, TargetSelector.Auto, _probe, () => DateTime.UtcNow);

            var unavailable = binding.ReportConnectFailure(0, ConnectFailure.Unavailable, Live());
            Assert.Equal(TargetCode.TargetUnavailable, unavailable.Code);
            Assert.DoesNotContain("elevation", unavailable.NextStep);

            var busy = binding.ReportConnectFailure(0, ConnectFailure.Busy, Live());
            Assert.Equal(TargetCode.TargetBusy, busy.Code);
            Assert.DoesNotContain("elevation", busy.NextStep);
        }

        [Fact]
        public void Fresh_auto_binding_with_multiple_instances_requires_selection()
        {
            var plan = RevitTargetBinding.Binding.PlanCall(0, Live());

            var failure = Assert.IsType<FailPlan>(plan);
            Assert.Equal(TargetCode.AmbiguousTarget, failure.Payload.Code);
            Assert.Equal(2, failure.Payload.Candidates.Count);
            Assert.False(failure.Payload.Sent);
            Assert.Equal(BindingState.None, RevitTargetBinding.Snapshot().State);
        }

        [Fact]
        public void Ambiguous_switch_preserves_existing_binding()
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);
            var before = RevitTargetBinding.Snapshot();

            var result = RevitTargetBinding.Switch(TargetSelector.Auto, live);

            Assert.False(result.Ok);
            Assert.Equal(TargetCode.AmbiguousTarget, result.Failure.Code);
            Assert.Equal(before, RevitTargetBinding.Snapshot());
        }

        [Fact]
        public void Confirmed_target_requires_rebind_before_switching_to_another_live_instance()
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-a");
            var before = RevitTargetBinding.Snapshot();

            var result = RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), live);

            Assert.False(result.Ok);
            Assert.Equal(TargetCode.TargetRebindRequired, result.Failure.Code);
            Assert.Contains("rebind=true", result.Failure.NextStep);
            Assert.DoesNotContain("pid:" + PidB, result.Failure.NextStep);
            Assert.Equal(before, RevitTargetBinding.Snapshot());
        }

        [Theory]
        [InlineData("auto", false)]
        [InlineData("auto", true)]
        [InlineData("2024", false)]
        [InlineData("2024", true)]
        public void Lost_target_requires_an_explicit_instance_or_rebind(string selectorText, bool observeLoss)
        {
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-a");
            _probe.Set(PidA, ProcessState.Exited, StartA);
            var onlyB = new[] { Candidate(PidB, 2024, StartB, "Revit B") };
            if (observeLoss) RevitTargetBinding.Binding.PlanCall(RevitTargetBinding.CaptureGeneration(), onlyB);
            Assert.True(SelectorParser.TryParse(HostProduct.Revit, selectorText, out var selector, out _, out _));
            var before = RevitTargetBinding.Snapshot();

            var refused = RevitTargetBinding.Switch(selector, onlyB);

            Assert.False(refused.Ok);
            Assert.Equal(TargetCode.TargetRebindRequired, refused.Failure.Code);
            Assert.Contains($"revit_switch_target(version=\"pid:{PidB}\")", refused.Failure.NextStep);
            Assert.False(refused.Failure.Sent);
            Assert.Equal(before, RevitTargetBinding.Snapshot());
            Assert.True(RevitTargetBinding.Switch(selector, onlyB, rebind: true).Ok);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Same_pid_confirmation_cannot_replace_the_previous_document(bool selectTwice)
        {
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-a");
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());
            if (selectTwice) RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());
            var generation = RevitTargetBinding.CaptureGeneration();

            Assert.False(RevitTargetBinding.Binding.ConfirmDocument(generation, "doc-b"));
            Assert.False(RevitTargetBinding.Binding.CanWrite(generation, true, out var unconfirmed));
            Assert.Equal(TargetCode.TargetUnconfirmed, unconfirmed.Code);
            Assert.Contains("doc-a", unconfirmed.NextStep);
            Assert.Contains("expectedDocumentId", unconfirmed.NextStep);
            Assert.True(RevitTargetBinding.Binding.ConfirmDocument(generation, "doc-a"));
            Assert.True(RevitTargetBinding.Binding.CanWrite(RevitTargetBinding.CaptureGeneration(), true, out _));
        }

        [Fact]
        public void Reconfirming_another_document_invalidates_calls_that_arrived_before_confirmation()
        {
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-a");
            var pinned = RevitTargetBinding.CaptureGeneration();

            RevitTargetBinding.Binding.ConfirmDocument(pinned, "doc-b");

            Assert.False(RevitTargetBinding.Binding.CanSend(pinned, Live(), out var failure));
            Assert.Equal(TargetCode.TargetChanged, failure.Code);
            Assert.Equal("doc-b", RevitTargetBinding.Snapshot().Record.DocumentId);
        }

        [Fact]
        public void Failed_verification_cannot_undo_a_newer_switch_to_the_same_pid()
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-a");
            var before = RevitTargetBinding.Snapshot();
            var provisional = RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), live, rebind: true);
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), live);

            var restored = RevitTargetBinding.Binding.RestoreAfterFailedVerification(before, provisional.Current.Generation);

            Assert.False(restored);
            Assert.Equal(PidB, RevitTargetBinding.Snapshot().Record.Pid);
        }

        // FC-TGT-01: a failed verification restores the previous binding exactly, generation included,
        // and no later binding reuses the provisional generation a call may still hold.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Failed_verification_restores_the_generation_and_never_reissues_the_provisional_one(bool confirmAnotherDocument)
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-a");
            var before = RevitTargetBinding.Snapshot();
            var provisional = RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), live, rebind: true).Current.Generation;

            Assert.True(RevitTargetBinding.Binding.RestoreAfterFailedVerification(before, provisional));

            Assert.Equal(before, RevitTargetBinding.Snapshot());
            Assert.True(RevitTargetBinding.Binding.CanWrite(before.Generation, true, out _));
            Assert.False(RevitTargetBinding.Binding.CanSend(provisional, live, out _));
            if (confirmAnotherDocument)
                Assert.True(RevitTargetBinding.Binding.ConfirmDocument(before.Generation, "doc-c"));
            else
                Assert.True(RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live).Ok);
            Assert.True(RevitTargetBinding.CaptureGeneration() > provisional);
            Assert.False(RevitTargetBinding.Binding.CanSend(provisional, live, out _));
        }

        // FC-TGT-01: with nothing selected, a failed verification selects nothing. A call still
        // pinned to the provisional generation is not sent, and the next first binding neither
        // reuses that generation nor stops a call that arrived with nothing selected from adopting it.
        [Fact]
        public void Failed_verification_from_no_selection_returns_to_none_and_never_reissues_the_provisional_generation()
        {
            var onlyB = new[] { Candidate(PidB, 2024, StartB, "Revit B") };
            var before = RevitTargetBinding.Snapshot();
            Assert.Equal(BindingState.None, before.State);
            var provisional = RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), onlyB).Current.Generation;

            Assert.True(RevitTargetBinding.Binding.RestoreAfterFailedVerification(before, provisional));

            Assert.Equal(before, RevitTargetBinding.Snapshot());
            var stale = Assert.IsType<FailPlan>(RevitTargetBinding.Binding.PlanCall(provisional, onlyB));
            Assert.Equal(TargetCode.TargetChanged, stale.Payload.Code);
            Assert.False(stale.Payload.Sent);
            var first = Assert.IsType<ConnectPlan>(RevitTargetBinding.Binding.PlanCall(0, onlyB));
            Assert.Equal(PidB, first.FirstCandidate.Pid);
            Assert.True(RevitTargetBinding.Binding.TryCommitFirst(0, first.FirstCandidate, out var generation, out _));
            Assert.True(generation > provisional);
            Assert.Equal(BindingKind.Implicit, RevitTargetBinding.Snapshot().Record.Kind);
            Assert.False(RevitTargetBinding.Binding.CanSend(provisional, onlyB, out _));
            Assert.IsType<FailPlan>(RevitTargetBinding.Binding.PlanCall(provisional, onlyB));
            var adopted = Assert.IsType<ConnectPlan>(RevitTargetBinding.Binding.PlanCall(0, onlyB));
            Assert.Equal(generation, adopted.EffectiveGeneration);
        }

        [Fact]
        public void Selecting_the_same_process_requires_fresh_document_verification()
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);
            RevitTargetBinding.Binding.ConfirmDocument(RevitTargetBinding.CaptureGeneration(), "doc-a");

            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);

            Assert.False(RevitTargetBinding.Binding.CanWrite(RevitTargetBinding.CaptureGeneration(), true, out var failure));
            Assert.Equal(TargetCode.TargetUnconfirmed, failure.Code);
            Assert.Null(RevitTargetBinding.Snapshot().Record.DocumentId);
        }

        [Fact]
        public void Fresh_binding_is_none_with_generation_zero()
        {
            var snap = RevitTargetBinding.Snapshot();
            Assert.Equal(BindingState.None, snap.State);
            Assert.Equal(0, snap.Generation);
            Assert.Null(snap.Record);
            Assert.Equal(0, RevitTargetBinding.CaptureGeneration());
        }

        [Fact]
        public void Switch_to_live_candidate_binds_with_generation_one()
        {
            var result = RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());

            Assert.True(result.Ok);
            Assert.False(result.InstanceChanged); // nothing was bound before
            var snap = RevitTargetBinding.Snapshot();
            Assert.Equal(BindingState.Bound, snap.State);
            Assert.Equal(1, snap.Generation);
            Assert.Equal(PidA, snap.Record.Pid);
            Assert.Equal(BindingKind.Explicit, snap.Record.Kind);
        }

        [Fact]
        public void Switch_to_same_instance_advances_generation_and_updates_selector()
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);
            var before = RevitTargetBinding.Snapshot();

            var result = RevitTargetBinding.Switch(TargetSelector.ForTargetId("revit-2024-" + PidA), live);

            Assert.True(result.Ok);
            Assert.False(result.InstanceChanged);
            var snap = RevitTargetBinding.Snapshot();
            Assert.True(snap.Generation > before.Generation);
            Assert.Equal(PidA, snap.Record.Pid);
            Assert.Equal(SelectorKind.TargetId, snap.Record.Selector.Kind);
        }

        [Fact]
        public void Switch_to_different_instance_bumps_generation_and_records_last_switch()
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);

            var result = RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), live, rebind: true);

            Assert.True(result.Ok);
            Assert.True(result.InstanceChanged);
            var snap = RevitTargetBinding.Snapshot();
            Assert.Equal(2, snap.Generation);
            Assert.Equal(PidB, snap.Record.Pid);
            Assert.Equal("revit-2024-" + PidA, snap.LastSwitch.From);
            Assert.Equal("revit-2024-" + PidB, snap.LastSwitch.To);
        }

        [Fact]
        public void Switch_to_dead_candidate_fails_without_touching_binding()
        {
            var live = Live();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), live);
            var before = RevitTargetBinding.Snapshot();
            _probe.Set(PidB, ProcessState.Exited, StartB);

            var result = RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), live);

            Assert.False(result.Ok);
            Assert.Equal(TargetCode.NoTarget, result.Failure.Code);
            var snap = RevitTargetBinding.Snapshot();
            Assert.Equal(before.Generation, snap.Generation);
            Assert.Equal(PidA, snap.Record.Pid);
        }

        [Fact]
        public void Switch_with_no_match_returns_no_target_and_keeps_binding()
        {
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());

            var result = RevitTargetBinding.Switch(TargetSelector.ForYear(2026), Live());

            Assert.False(result.Ok);
            Assert.Equal(TargetCode.NoTarget, result.Failure.Code);
            Assert.Equal(PidA, RevitTargetBinding.Snapshot().Record.Pid);
        }

        [Fact]
        public void NextTargetId_does_not_propose_one_of_several_unbound_matches()
        {
            // §6.3 order: same year → later start first → B (StartB > StartA).
            Assert.Null(RevitTargetBinding.NextTargetId(Live()));
        }

        [Fact]
        public void NextTargetId_is_null_while_bound()
        {
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());
            Assert.Null(RevitTargetBinding.NextTargetId(Live()));
        }

        [Fact]
        public void CanSend_rejects_stale_pinned_generation()
        {
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidA), Live());
            var pinned = RevitTargetBinding.CaptureGeneration();
            RevitTargetBinding.Switch(TargetSelector.ForPid(PidB), Live(), rebind: true);

            var ok = RevitTargetBinding.Binding.CanSend(pinned, Live(), out var failure);

            Assert.False(ok);
            Assert.Equal(TargetCode.TargetChanged, failure.Code);
            Assert.True(failure.ToJson()["target"] != null || failure.Current != null);
        }

        [Fact]
        public void Implicit_binding_with_single_replacement_waits_for_switch_confirmation()
        {
            // Single-Revit restart: the bound instance exits and exactly one new instance is live.
            RevitTargetBinding.Switch(TargetSelector.Auto, new[] { Candidate(PidA, 2024, StartA, "Revit A") });
            var pinned = RevitTargetBinding.CaptureGeneration();
            _probe.Set(PidA, ProcessState.Exited, StartA);
            var onlyB = new[] { Candidate(PidB, 2024, StartB, "Revit B") };

            for (var i = 0; i < 2; i++) // never rebinds on its own, however often the call repeats
            {
                var plan = Assert.IsType<FailPlan>(RevitTargetBinding.Binding.PlanCall(pinned, onlyB));
                Assert.Equal(TargetCode.TargetChanged, plan.Payload.Code);
                Assert.False(plan.Payload.Sent);
                Assert.Equal("revit-2024-" + PidB, plan.Payload.Current.TargetId);
                Assert.Contains($"revit_switch_target(version=\"pid:{PidB}\")", plan.Payload.NextStep);
                Assert.True(RevitTargetBinding.Snapshot().ConfirmationRequired);
            }

            var result = RevitTargetBinding.Switch(TargetSelector.Auto, onlyB);

            Assert.False(result.Ok);
            Assert.Equal(TargetCode.TargetRebindRequired, result.Failure.Code);
            Assert.Equal(PidA, RevitTargetBinding.Snapshot().Record.Pid);
            Assert.True(RevitTargetBinding.Switch(TargetSelector.Auto, onlyB, rebind: true).Ok);
            var snap = RevitTargetBinding.Snapshot();
            Assert.Equal(PidB, snap.Record.Pid);
            Assert.True(snap.ConfirmationRequired); // Process selected; its document is not verified yet.
            Assert.True(RevitTargetBinding.Binding.CanSend(snap.Generation, onlyB, out _));
        }

        [Fact]
        public void Title_cache_prunes_entries_older_than_ttl()
        {
            var probe = new SystemProcessProbe(withTitles: true);
            var cache = (System.Collections.IDictionary)typeof(SystemProcessProbe)
                .GetField("_titleCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(probe);
            using var p1 = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
                { CreateNoWindow = true, UseShellExecute = false });
            using var p2 = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
                { CreateNoWindow = true, UseShellExecute = false });
            try
            {
                probe.Probe(p1.Id);
                Assert.Single(cache);
                Thread.Sleep(2100); // past the 2 s TTL — p1's entry is now stale
                probe.Probe(p2.Id); // cache miss: inserts p2 and prunes the stale p1 entry
                Assert.Single(cache);
            }
            finally
            {
                try { p1.Kill(); } catch { }
                try { p2.Kill(); } catch { }
            }
        }
    }
}
