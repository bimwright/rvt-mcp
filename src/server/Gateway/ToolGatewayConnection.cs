using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Targeting;
using RvtMcp.Plugin; // RvtMcpConfig, ChangeHistoryRequest
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Scripting;
using RvtMcp.Failures;

namespace RvtMcp.Server
{
    /// <summary>
    /// Connection half of <see cref="ToolGateway"/> (see ToolGateway.cs for the tool-call
    /// half): the socket/pipe lifecycle, response read loop, pending-request
    /// correlation, establishment serialization and the generation-checked write.
    /// Every wire command is gated by <see cref="RevitTargetBinding"/> (spec §6):
    /// a call pins the binding generation when it arrives, and the command is only
    /// written to the connection while the pinned generation still matches.
    /// </summary>
    internal static partial class ToolGateway
    {
        private sealed class Conn
        {
            public long Epoch;
            public long Generation;
            public Stream Stream;
            public StreamReader Reader;
            public StreamWriter Writer;
            public TcpClient Tcp;
            public NamedPipeClientStream Pipe;
            public string Token;
            public string TargetId;
            public string Year;
            public int Pid;
            public int Closed;
            public bool FailureProtocol;
            public bool DocumentGuard;
            public bool ScriptProtocol;
            public bool AgentReports;
            public bool ReportProvenance;
            public bool ReportMedia;
            public bool BatchStepBinding;
            public bool DialogAnswersProtocol;
            public bool DescribeApi;
            public bool ParameterDryRun;
            public bool NativeApprovalProtocol;
            /// <summary>
            /// Serializes wire writes on this connection so a blocked writer (plugin
            /// not reading) stalls only this call — never <c>_connectLock</c>, so
            /// switch_target and other callers stay responsive. Lock order is always
            /// <c>WriteLock → _connectLock</c>; close paths take only
            /// <c>_connectLock</c> and abort a blocked write by closing the stream.
            /// </summary>
            public readonly object WriteLock = new object();
            public bool Alive => Closed == 0 && (Tcp?.Connected == true || Pipe?.IsConnected == true);
        }

        /// <summary>Raised into a pending request when its connection closes mid-flight (§6.7).</summary>
        private sealed class ConnectionInterruptedException : Exception { }

        private static readonly ConcurrentDictionary<string, GatewayPendingRequest> _pending = new ConcurrentDictionary<string, GatewayPendingRequest>();
        private static readonly object _connectLock = new object();
        private static readonly JsonSerializerSettings RequestJsonSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            Converters = { new McpJsonInput.JsonElementConverter() }
        };
        private static Conn _conn;
        private static long _nextEpoch;
        private static readonly SemaphoreSlim _establishGate = new SemaphoreSlim(1, 1);
        private static string _busyIdentity;
        private static long _busyUntil;
        internal static Action BeforeWriteForTests;
        private static readonly DialogAnswerSession DialogAnswers = new DialogAnswerSession();

        internal static JObject ConfigureDialogAnswers(JArray answers, string scope, bool clear)
        {
            lock (_connectLock)
            {
                if (clear) { DialogAnswers.Clear(); return new JObject { ["success"] = true, ["cleared"] = true }; }
                var snap = RevitTargetBinding.Snapshot();
                if (snap.State != BindingState.Bound || snap.Record == null)
                    return new JObject { ["success"] = false, ["error"] = "TARGET_NOT_BOUND", ["message"] = "Bind a Revit target before declaring dialog answers." };
                var call = TargetCallContext.Current;
                var pinned = call?.InToolCall == true ? call.PinnedGeneration : snap.Generation;
                if (!RevitTargetBinding.Binding.CanSend(pinned, Array.Empty<TargetCandidate>(), out var failure))
                    throw new TargetException(failure);
                var record = snap.Record;
                var descriptor = AuthToken.ReadDescriptorFor(record.Pid, record.HostYear);
                if (descriptor?.TargetId != record.TargetId || descriptor.Capabilities?.Contains("dialog_answers_v2", StringComparer.OrdinalIgnoreCase) != true
                    || (_conn is { Alive: true } c && c.Generation == snap.Generation && !c.DialogAnswersProtocol))
                    return new JObject { ["success"] = false, ["error"] = "PAIRING_REQUIRED", ["message"] = "The bound add-in must support dialog_answers_v2; update gateway and add-in together." };
                var catalog = FailureTools.Catalog(record.HostYear, descriptor.RevitBuild, descriptor.RevitLanguage);
                if (catalog == null || catalog.RevitYear != record.HostYear || catalog.TaskDialogError != null)
                    return new JObject { ["success"] = false, ["error"] = "CATALOG_UNAVAILABLE", ["message"] = "No complete TaskDialog catalogue for the bound Revit instance is available." };
                var accepted = DialogAnswerPolicy.Validate(answers, catalog);
                var stamp = DialogDocumentContext.Read(record.TargetId);
                if (!stamp.HasValue)
                    return new JObject { ["success"] = false, ["error"] = "DIALOG_CONTEXT_UNAVAILABLE", ["message"] = "The add-in has no live document context for dialog answers." };
                DialogAnswers.Set(record.TargetId, snap.Generation, scope, accepted, stamp.Value);
                return new JObject { ["success"] = true, ["answers"] = accepted, ["scope"] = scope, ["target_id"] = record.TargetId,
                    ["appliesTo"] = scope == "next" ? "next dispatched write (unknown delivery consumes it)" : "subsequent writes until cleared, or until the target or its active document changes" };
            }
        }

        /// <summary>Once-only notice that a declaration was dropped by a target or document change; null when none.</summary>
        internal static JObject TakeDialogAnswerNotice() { lock (_connectLock) return DialogAnswers.TakeNotice(); }

        internal static void ReturnDialogAnswerNotice(JObject notice) { lock (_connectLock) DialogAnswers.ReturnNotice(notice); }

        /// <summary>Target id of the instance the open connection serves, or null.</summary>
        internal static string ConnectedTargetId => _conn is { Alive: true } c ? c.TargetId : null;

        /// <summary>PID of the instance the open connection serves, or null.</summary>
        internal static int? ConnectedPid => _conn is { Alive: true } c ? c.Pid : (int?)null;
        internal static bool ConnectedSupportsAgentReports => _conn is { Alive: true } c && c.AgentReports;
        internal static bool ConnectedSupportsReportMedia => _conn is { Alive: true } c && c.ReportMedia;
        internal static bool ConnectedSupportsBatchStepBinding => _conn is { Alive: true } c && c.BatchStepBinding;

        internal static bool RequiresBatchStepBindingCapability(string command, JObject parameters)
        {
            if (parameters == null || string.IsNullOrWhiteSpace(command)) return false;
            var normalizedCommand = command.Trim();
            if (!string.Equals(normalizedCommand, "batch_execute", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(normalizedCommand, "preview_changes", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var commands = parameters["commands"];
            if (commands is JArray cmds)
            {
                for (var i = 0; i < cmds.Count; i++)
                {
                    if (cmds[i] is JObject item)
                    {
                        if (RvtMcp.Plugin.Handlers.BatchStepBinding.ContainsBinding(item["params"]))
                            return true;
                    }
                    else if (RvtMcp.Plugin.Handlers.BatchStepBinding.ContainsBinding(cmds[i]))
                    {
                        return true;
                    }
                }
                return false;
            }

            return RvtMcp.Plugin.Handlers.BatchStepBinding.ContainsBinding(commands);
        }

        internal static bool RequiresReportMediaCapability(string command, JObject parameters)
        {
            return RequiresReportMediaCapabilityCore(command, parameters, depth: 0);
        }

        private static bool RequiresReportMediaCapabilityCore(string command, JObject parameters, int depth)
        {
            if (parameters == null || string.IsNullOrWhiteSpace(command) || depth > 8) return false;
            var normalizedCommand = command.Trim();
            if (string.Equals(normalizedCommand, "batch_execute", StringComparison.OrdinalIgnoreCase))
            {
                if (parameters["commands"] is JArray cmds)
                {
                    for (var i = 0; i < cmds.Count; i++)
                    {
                        if (cmds[i] is JObject item
                            && RequiresReportMediaCapabilityCore(item.Value<string>("command"), item["params"] as JObject, depth + 1))
                        {
                            return true;
                        }
                    }
                }
                return false;
            }
            if (string.Equals(normalizedCommand, "report_task_result", StringComparison.OrdinalIgnoreCase))
            {
                var attachments = parameters["attachments"];
                return attachments != null && attachments.Type != JTokenType.Null;
            }
            if (string.Equals(normalizedCommand, "show_report", StringComparison.OrdinalIgnoreCase))
            {
                var attachmentId = parameters["attachment_id"];
                if (attachmentId != null && attachmentId.Type == JTokenType.String && !string.IsNullOrWhiteSpace(attachmentId.Value<string>()))
                    return true;
                var openLightbox = parameters["open_lightbox"];
                if (openLightbox != null && openLightbox.Type == JTokenType.Boolean && openLightbox.Value<bool>())
                    return true;
            }
            return false;
        }

        /// <summary>JIT warm-up for the wire paths: request serialization, pending map,
        /// response parse, plus a private 127.0.0.1 socket pair — no Revit listener is touched.</summary>
        internal static void WarmUpWire()
        {
            try
            {
                var wire = JsonConvert.SerializeObject(new
                {
                    id = "warmup",
                    command = "warmup",
                    @params = new { },
                    token = "warmup",
                    timeout_seconds = 1,
                    runtime = (object)null,
                    history = (object)null
                }, RequestJsonSettings);
                _ = wire.Length;
                _ = JObject.Parse("{\"id\":\"warmup\",\"success\":true,\"data\":{}}");
                _pending["warmup"] = new GatewayPendingRequest(null, 0);
                _pending.TryRemove("warmup", out _);

                // A loopback socket exercises the real connect path — TcpClient.Connect,
                // stream wrap, ReadLoop thread, WriteLine, close — without touching a
                // live listener (nothing ever accepts or answers).
                var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
                listener.Start();
                try
                {
                    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                    var accept = listener.AcceptTcpClientAsync();
                    var client = new TcpClient();
                    client.Connect("127.0.0.1", port);
                    var conn = NewConn(client, new Bimwright.Targeting.TargetDescriptor
                    {
                        TargetId = "warmup",
                        HostYear = 2024,
                        Transport = "tcp",
                        Port = port,
                        AuthToken = "warmup"
                    });
                    conn.Writer.WriteLine("{}");
                    var serverSide = accept.Result;
                    try { serverSide.GetStream().ReadByte(); } catch { }
                    CloseConn(conn);
                    serverSide.Dispose();
                }
                finally { listener.Stop(); }
            }
            catch { }
        }

        // Commands whose dry run arrived with parameter_dry_run_v1.
        internal static readonly HashSet<string> ParameterDryRunCommands = new HashSet<string>(StringComparer.Ordinal)
        {
            "set_element_parameter_values", "set_type_parameter_values", "set_parameter_value_by_guid", "set_titleblock_parameters",
            "set_material_identity", "assign_material_to_element", "set_structural_load", "set_project_info",
            "set_element_phase", "set_view_phase", "assign_elements_to_workset", "set_wall_top"
        };

        /// <summary>The command whose dry run an add-in without parameter_dry_run_v1 would carry out as a write, or null.</summary>
        internal static string UnsupportedDryRun(string command, JObject parameters)
        {
            if (parameters == null) return null;
            if (command == "batch_execute")
                return (parameters["commands"] as JArray)?.OfType<JObject>()
                    .Select(step => UnsupportedDryRun(step["command"]?.ToString(), step["params"] as JObject))
                    .FirstOrDefault(found => found != null);
            // A baked tool can wrap any of the commands, and the gateway does not know which one.
            if (command == "run_baked_tool")
                return DryRunRequest.IsRequested(parameters["params"]) ? command : null;
            return ParameterDryRunCommands.Contains(command) && DryRunRequest.IsRequested(parameters) ? command : null;
        }

        internal static bool ShouldSendToolCatalog(RvtMcp.ToolCatalog.ToolCatalog catalog, IReadOnlyList<string> capabilities)
        {
            return catalog != null && capabilities != null
                && capabilities.Any(value => string.Equals(value, "tool_catalog", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Ensure a live connection for <paramref name="pinned"/> exists; returns it with
        /// the generation it serves. Throws <see cref="TargetException"/> for every
        /// failure (§6.10 payloads). Can block for seconds — callers should offload it.
        /// </summary>
        private static (Conn Conn, long EffectiveGeneration) EnsureConnectedFor(long pinned, TargetCallContext callCtx)
        {
            var cancellation = callCtx?.Cancellation ?? CancellationToken.None;
            cancellation.ThrowIfCancellationRequested();
            if (callCtx != null && callCtx.ConnectionDeadlineTicks == 0)
                callCtx.ConnectionDeadlineTicks = System.Diagnostics.Stopwatch.GetTimestamp() + 10 * System.Diagnostics.Stopwatch.Frequency;
            lock (_connectLock)
                if (TryFastPath(pinned, callCtx, out var fast, out var fastGen)) return (fast, fastGen);

            // Serialize establishment: parallel calls must not open competing sockets
            // against a single-client listener (they would see our own TARGET_BUSY).
            int gateWait;
            try { gateWait = ConnectionWait(callCtx, 10000); }
            catch (TimeoutException) { throw new TargetException(RevitTargetBinding.Binding.ReportConnectFailure(pinned, ConnectFailure.Busy, Array.Empty<TargetCandidate>())); }
            if (!_establishGate.Wait(gateWait, cancellation))
                throw new TargetException(RevitTargetBinding.Binding.ReportConnectFailure(pinned, ConnectFailure.Busy, Array.Empty<TargetCandidate>()));
            try
            {
                lock (_connectLock)
                    if (TryFastPath(pinned, callCtx, out var fast, out var fastGen)) return (fast, fastGen);
                try { return EstablishLocked(pinned, callCtx); }
                catch (TimeoutException) { throw new TargetException(RevitTargetBinding.Binding.ReportConnectFailure(pinned, ConnectFailure.Busy, Array.Empty<TargetCandidate>())); }
            }
            finally
            {
                _establishGate.Release();
            }
        }

        private static int ConnectionWait(TargetCallContext context, int maximum)
        {
            context?.Cancellation.ThrowIfCancellationRequested();
            if (context == null || context.ConnectionDeadlineTicks == 0) return maximum;
            var left = (context.ConnectionDeadlineTicks - System.Diagnostics.Stopwatch.GetTimestamp()) * 1000 / System.Diagnostics.Stopwatch.Frequency;
            if (left <= 0) throw new TimeoutException("Connection establishment budget expired.");
            return (int)Math.Min(maximum, left);
        }

        /// <summary>
        /// Steady-state path (caller holds <c>_connectLock</c>): reuse the open connection only
        /// when it serves exactly the pinned generation. The open authenticated connection is
        /// proof of life, so no directory scan is needed.
        /// </summary>
        private static bool TryFastPath(long pinned, TargetCallContext callCtx, out Conn conn, out long effectiveGeneration)
        {
            conn = null;
            effectiveGeneration = 0;
            var current = _conn;
            if (current == null || !current.Alive) return false;
            if (pinned == 0)
            {
                // Captured in state none while a concurrent call established the first
                // binding: only that binding (no instance switch since) may be adopted.
                var first = RevitTargetBinding.Binding.FirstGeneration;
                if (current.Generation != first)
                {
                    if (!RevitTargetBinding.Binding.CanSend(0, Array.Empty<Bimwright.Targeting.TargetCandidate>(), out var failure))
                        throw new TargetException(failure);
                    return false;
                }
                if (callCtx != null) callCtx.PinnedGeneration = first;
                effectiveGeneration = first;
                conn = current;
                return true;
            }
            if (current.Generation != pinned) return false;
            effectiveGeneration = pinned;
            conn = current;
            return true;
        }

        private static (Conn Conn, long EffectiveGeneration) EstablishLocked(long pinned, TargetCallContext callCtx)
        {
            // Connect path uses the title-free probe: MainWindowTitle costs an
            // EnumWindows sweep per pid; display paths fill titles separately.
            var scan = RevitTargetBinding.ScanNoTitles();
            var live = scan.Live;
            var binding = RevitTargetBinding.Binding;
            var plan = binding.PlanCall(pinned, live);
            if (plan is FailPlan fail)
                throw new TargetException(fail.Payload);
            var cp = (ConnectPlan)plan;
            var effectiveGeneration = cp.EffectiveGeneration;

            // Any open connection now is dead or serves another generation; it must be
            // released before connecting (the listener accepts a single client).
            lock (_connectLock)
            {
                CloseConnLocked(_conn);
                _conn = null;
            }

            TargetDescriptor desc;
            if (cp.Record != null)
            {
                // Reconnect to the bound instance: read *that* instance's descriptor —
                // per-instance file by target_id, else the legacy file with the same pid.
                // Absent → retry up to 2 s (listener restart window), then UNAVAILABLE
                // with the binding kept (§6.4 step 2).
                var deadline = DateTime.UtcNow.AddSeconds(2);
                do
                {
                    desc = AuthToken.ReadDescriptorFor(cp.Record.Pid, cp.Record.HostYear);
                    if (desc == null)
                    {
                        var wait = ConnectionWait(callCtx, 200);
                        var token = callCtx?.Cancellation ?? CancellationToken.None;
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            if (token.WaitHandle.WaitOne(wait))
                                token.ThrowIfCancellationRequested();
                        }
                        catch (ObjectDisposedException) when (token.IsCancellationRequested)
                        {
                            throw new OperationCanceledException(token);
                        }
                    }
                } while (desc == null && DateTime.UtcNow < deadline);
                if (desc == null)
                {
                    DiagnosticLog.Write("Gateway", $"Descriptor missing for {cp.Record.TargetId} after 2 s reconnect wait",
                        cp.Record.HostYear.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    throw new TargetException(ConnectFailed(binding,
                        effectiveGeneration, ConnectFailure.DescriptorMissing, live));
                }
            }
            else
            {
                desc = cp.FirstCandidate.Descriptor;
            }

            var conn = ConnectAndHandshake(desc, effectiveGeneration, live);

            if (cp.FirstCandidate != null)
            {
                if (!binding.TryCommitFirst(pinned, cp.FirstCandidate, out var gen, out var commitFailure))
                {
                    CloseConn(conn);
                    throw new TargetException(commitFailure);
                }
                effectiveGeneration = gen;
                // A call that arrived in state none pins to the generation it established.
                if (callCtx != null && pinned == 0) callCtx.PinnedGeneration = gen;
            }

            conn.Generation = effectiveGeneration;
            lock (_connectLock)
            {
                // A switch_target may have run while we connected: never install a
                // connection for a generation that is no longer current.
                if (!binding.CanSend(effectiveGeneration, live, out var installFailure))
                {
                    CloseConn(conn);
                    throw new TargetException(installFailure);
                }
                var old = _conn;
                _conn = conn;
                if (old != conn) CloseConnLocked(old);
            }
            return (conn, effectiveGeneration);
        }

        /// <summary>
        /// switch_target entry point: the binding change and closing the old connection happen
        /// under one <c>_connectLock</c>, so no call captured under the new generation can reach
        /// the old instance's still-open connection (§6.6, §6.8).
        /// </summary>
        internal static SwitchResult SwitchBinding(TargetSelector selector, IReadOnlyList<Bimwright.Targeting.TargetCandidate> live,
            out BindingSnapshot before, bool rebind = false, string expectedDocumentId = null)
            => SwitchBinding(selector, live, out before, out _, rebind, expectedDocumentId);

        internal static SwitchResult SwitchBinding(TargetSelector selector, IReadOnlyList<Bimwright.Targeting.TargetCandidate> live,
            out BindingSnapshot before, out int interruptedInFlight, bool rebind = false, string expectedDocumentId = null)
        {
            lock (_connectLock)
            {
                interruptedInFlight = 0;
                // Verification rollback must use the binding immediately before this switch.
                before = RevitTargetBinding.Snapshot();
                var result = RevitTargetBinding.Switch(selector, live, rebind, expectedDocumentId);
                if (result.Ok && RevitTargetBinding.CaptureGeneration() != before.Generation)
                {
                    DialogAnswers.Drop();
                    var conn = _conn;
                    _conn = null;
                    interruptedInFlight = CloseConnLocked(conn); // pending requests end as TARGET_INTERRUPTED
                }
                return result;
            }
        }

        private enum HandshakeResult { Ok, AnsweredRejected, TokenRejected, TimedOut, Closed }

        internal static bool ConfirmDocument(long generation, JObject stamp)
        {
            lock (_connectLock)
            {
                var record = RevitTargetBinding.Snapshot().Record;
                if (record == null || record.Generation != generation || stamp?.Value<int?>("pid") != record.Pid
                    || stamp.Value<string>("target_id") != record.TargetId || _conn?.DocumentGuard != true
                    || !RevitTargetBinding.Binding.ConfirmDocument(generation, stamp.Value<string>("document_id"))) return false;
                var confirmed = RevitTargetBinding.CaptureGeneration();
                if (confirmed != generation) { var conn = _conn; _conn = null; CloseConnLocked(conn); }
                if (TargetCallContext.Current != null) TargetCallContext.Current.PinnedGeneration = confirmed;
                return true;
            }
        }

        internal static bool RestoreAfterFailedVerification(BindingSnapshot before, long provisionalGeneration)
        {
            lock (_connectLock)
            {
                if (!RevitTargetBinding.Binding.RestoreAfterFailedVerification(before, provisionalGeneration)) return false;
                var conn = _conn;
                _conn = null;
                CloseConnLocked(conn);
                if (TargetCallContext.Current != null) TargetCallContext.Current.PinnedGeneration = RevitTargetBinding.CaptureGeneration();
                return true;
            }
        }

        /// <summary>§6.4 connect: busy vs no-listener distinction, handshake precondition.</summary>
        private static Conn ConnectAndHandshake(TargetDescriptor desc, long effectiveGeneration,
            IReadOnlyList<Bimwright.Targeting.TargetCandidate> live)
        {
            var binding = RevitTargetBinding.Binding;
            var descriptor = desc;
            var tokenRetried = false;
            while (true)
            {
                var identity = descriptor.TargetId + "|" + descriptor.ProcessStartUtc?.Ticks + "|" + effectiveGeneration;
                lock (_connectLock)
                    if (_busyIdentity == identity && System.Diagnostics.Stopwatch.GetTimestamp() < _busyUntil)
                        throw new TargetException(ConnectFailed(binding, effectiveGeneration, ConnectFailure.Busy, live));
                var conn = OpenTransport(descriptor, out var failure, out var detail);
                if (conn == null)
                {
                    if (failure == ConnectFailure.Busy) RememberBusy(identity);
                    throw new TargetException(ConnectFailed(binding, effectiveGeneration, failure, live, detail));
                }

                if (!ShouldSendToolCatalog(ServerState.ToolCatalog, descriptor.Capabilities))
                    return conn; // no handshake to send — socket connect counts as success

                switch (Handshake(conn))
                {
                    case HandshakeResult.Ok:
                    case HandshakeResult.AnsweredRejected:
                        // A rejection that is not an auth failure still proves the listener
                        // answered within the handshake budget — the connection is live.
                        return conn;
                    case HandshakeResult.TimedOut:
                        RememberBusy(identity);
                        CloseConn(conn);
                        throw new TargetException(ConnectFailed(binding,
                            effectiveGeneration, ConnectFailure.Busy, live));
                    case HandshakeResult.Closed:
                        CloseConn(conn);
                        throw new TargetException(ConnectFailed(binding,
                            effectiveGeneration, ConnectFailure.HandshakeClosed, live));
                    default: // TokenRejected
                        CloseConn(conn);
                        if (tokenRetried)
                        {
                            DiagnosticLog.Write("Gateway", $"Auth token rejected by {descriptor.TargetId} during handshake after descriptor reload", descriptor.HostYear.ToString());
                            throw new TargetException(ConnectFailed(binding,
                                effectiveGeneration, ConnectFailure.TokenRejected, live));
                        }
                        DiagnosticLog.Write("Gateway", $"Auth token rejected by {descriptor.TargetId} during handshake — reloading descriptor to retry once", descriptor.HostYear.ToString());
                        tokenRetried = true;
                        // Re-read that instance's descriptor once — the token may have rotated.
                        var fresh = AuthToken.ReadDescriptorFor(descriptor.Pid, descriptor.HostYear);
                        if (fresh == null)
                        {
                            DiagnosticLog.Write("Gateway", $"Auth token rejected by {descriptor.TargetId} and descriptor is no longer present", descriptor.HostYear.ToString());
                            throw new TargetException(ConnectFailed(binding,
                                effectiveGeneration, ConnectFailure.TokenRejected, live));
                        }
                        descriptor = fresh;
                        break;
                }
            }
        }

        // A replaced gateway fails at whichever library it needs next, so no connect failure of its own can be blamed on Revit.
        private static TargetPayload ConnectFailed(TargetBinding binding, long generation, ConnectFailure failure,
            IReadOnlyList<Bimwright.Targeting.TargetCandidate> live, string detail = null) =>
            binding.ReportConnectFailure(generation,
                failure != ConnectFailure.Busy && failure != ConnectFailure.ClientSandboxed && failure != ConnectFailure.AccessDenied && GatewayFile.Replaced
                    ? ConnectFailure.GatewayReplaced
                    : failure,
                live, detail);

        private static void RememberBusy(string identity)
        {
            lock (_connectLock) { _busyIdentity = identity; _busyUntil = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency; }
        }

        /// <summary>Test seam: overrides WaitNamedPipe existence probe.</summary>
        internal static Func<string, bool> PipeExistsOverrideForTests;

        /// <summary>Test seam: runs immediately before NamedPipeClientStream.ConnectAsync (e.g. to simulate AccessDenied).</summary>
        internal static Action<string> BeforePipeConnectForTests;

        /// <summary>Test seam: overrides GetNamedPipeServerProcessId verification.</summary>
        internal static Func<NamedPipeClientStream, int, (bool Ok, uint ActualPid)> VerifyPipeServerPidOverrideForTests;

        /// <summary>Open the socket/pipe only; distinguishes busy from specific unavailable reasons (§6.4).</summary>
        private static Conn OpenTransport(TargetDescriptor desc, out ConnectFailure failure, out string detail)
        {
            failure = ConnectFailure.ConnectError;
            detail = null;
            NamedPipeClientStream openedPipe = null;
            TcpClient openedTcp = null;
            try
            {
                if (desc.Transport == "pipe")
                {
                    // Probe pipe existence via WaitNamedPipeW without opening a handle: only
                    // ERROR_FILE_NOT_FOUND (2) means no listener; busy or access-denied proceeds to ConnectAsync.
                    var name = desc.PipeName;
                    if (!PipeExists(name))
                    {
                        failure = ConnectFailure.PipeNotFound;
                        DiagnosticLog.Write("Gateway", $"Pipe {name} not present (ERROR_FILE_NOT_FOUND) — no listener", desc.HostYear.ToString());
                        return null;
                    }
                    var pipe = CreatePipeClient(name);
                    openedPipe = pipe;
                    try
                    {
                        BeforePipeConnectForTests?.Invoke(name);
                        pipe.ConnectAsync(ConnectionWait(TargetCallContext.Current, 4500), TargetCallContext.Current?.Cancellation ?? CancellationToken.None).GetAwaiter().GetResult();
                    }
                    catch (TimeoutException)
                    {
                        try { pipe.Dispose(); } catch { }
                        failure = ConnectFailure.Busy;
                        return null;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        try { pipe.Dispose(); } catch { }
                        openedPipe = null;
                        var sandbox = ClientSandbox.ForPipeAccessDenied();
                        if (sandbox.Detected)
                        {
                            failure = ConnectFailure.ClientSandboxed;
                            DiagnosticLog.Write("Gateway", $"Refused pipe {name}: blocked by client sandbox ({sandbox.Kind}): {ex.Message}", desc.HostYear.ToString());
                            return null;
                        }
                        // CurrentUserOnly: the pipe owner is not this process's owner SID. An elevated
                        // process owns objects as BUILTIN\Administrators, so a user/elevation mismatch lands here.
                        failure = ConnectFailure.AccessDenied;
                        DiagnosticLog.Write("Gateway", $"Refused pipe {name}: owner or UAC elevation mismatch (run Revit and the MCP client under the same user and elevation level): {ex.Message}", desc.HostYear.ToString());
                        return null;
                    }
                    if ((VerifyPipeServerPidOverrideForTests != null || RevitTargetBinding.Probe is SystemProcessProbe)
                        && desc.Pid > 0)
                    {
                        bool pidOk;
                        uint actualServerPid;
                        if (VerifyPipeServerPidOverrideForTests != null)
                        {
                            (pidOk, actualServerPid) = VerifyPipeServerPidOverrideForTests(pipe, desc.Pid);
                        }
                        else
                        {
                            pidOk = VerifyPipeServerPid(pipe, desc.Pid, out actualServerPid);
                        }
                        if (!pidOk)
                        {
                            try { pipe.Dispose(); } catch { }
                            openedPipe = null;
                            failure = ConnectFailure.PipePidMismatch;
                            detail = actualServerPid > 0 ? $"expected PID {desc.Pid}, got PID {actualServerPid}" : $"expected PID {desc.Pid}";
                            DiagnosticLog.Write("Gateway", $"Refused pipe {name}: expected PID {desc.Pid}, got PID {actualServerPid}", desc.HostYear.ToString());
                            return null;
                        }
                    }
                    var c = NewConn(pipe, desc);
                    openedPipe = null;
                    DiagnosticLog.Write("Gateway", $"Connected to {desc.TargetId} via Named Pipe: {name}", c.Year);
                    return c;
                }
                else
                {
                    var tcp = new TcpClient();
                    openedTcp = tcp;
                    try
                    {
                        if (!tcp.ConnectAsync("127.0.0.1", desc.Port.Value).Wait(ConnectionWait(TargetCallContext.Current, 4500), TargetCallContext.Current?.Cancellation ?? CancellationToken.None))
                            throw new TimeoutException("TCP connection timed out.");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (TimeoutException)
                    {
                        try { tcp.Close(); } catch { }
                        failure = ConnectFailure.Busy;
                        return null;
                    }
                    catch (Exception ex)
                    {
                        try { tcp.Close(); } catch { }
                        var inner = ex is AggregateException ae && ae.InnerExceptions.Count == 1 ? ae.InnerException : ex;
                        failure = ConnectFailure.TcpConnectFailed;
                        detail = inner is SocketException se
                            ? $"SocketException: {se.SocketErrorCode}"
                            : $"{inner.GetType().Name} 0x{inner.HResult:X8}";
                        DiagnosticLog.Write("Gateway", $"TCP connect to {desc.TargetId} on port {desc.Port} failed ({inner.GetType().Name} {inner.HResult:X8}): {inner.Message}", desc.HostYear.ToString());
                        return null;
                    }
                    var c = NewConn(tcp, desc);
                    openedTcp = null;
                    DiagnosticLog.Write("Gateway", $"Connected to {desc.TargetId} via TCP on port {desc.Port}", c.Year);
                    return c;
                }
            }
            catch (OperationCanceledException)
            {
                try { openedPipe?.Dispose(); openedTcp?.Dispose(); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                try { openedPipe?.Dispose(); openedTcp?.Dispose(); } catch { }
                failure = ConnectFailure.ConnectError;
                detail = $"{ex.GetType().Name} 0x{ex.HResult:X8}";
                DiagnosticLog.Write("Gateway", $"Connect to {desc.TargetId} failed ({ex.GetType().Name} {ex.HResult:X8}): {ex.Message}" +
                    (GatewayFile.Replaced ? " The program file of this gateway was replaced while it was running; restart the MCP client." : ""), desc.HostYear.ToString());
                return null;
            }
        }

        internal const PipeOptions ClientPipeOptions = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

        internal static NamedPipeClientStream CreatePipeClient(string pipeName) =>
            new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, ClientPipeOptions, System.Security.Principal.TokenImpersonationLevel.Identification);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true, EntryPoint = "WaitNamedPipeW")]
        private static extern bool WaitNamedPipe(string name, uint timeoutMs);

        private const int ErrorFileNotFound = 2;

        internal static bool VerifyPipeServerPid(NamedPipeClientStream pipe, int expectedPid, out uint actualPid)
        {
            actualPid = 0;
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
                return true;
            if (pipe == null || expectedPid <= 0)
                return false;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out actualPid))
                return false;
            return actualPid == (uint)expectedPid;
        }

        /// <summary>
        /// True when at least one instance of the pipe exists (free, busy, or access-denied).
        /// WaitNamedPipeW with 1 ms fails with ERROR_FILE_NOT_FOUND (2) only when no pipe exists,
        /// avoiding Directory.GetFiles(\\.\pipe\) which fails closed in restricted tokens.
        /// </summary>
        internal static bool PipeExists(string name)
        {
            if (PipeExistsOverrideForTests != null) return PipeExistsOverrideForTests(name);
            if (string.IsNullOrEmpty(name)) return false;
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
                return true;
            if (WaitNamedPipe(@"\\.\pipe\" + name, 1)) return true;
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error() != ErrorFileNotFound;
        }

        /// <summary>Test seam: overrides add-in native_approval_v1 capability detection when using SendOverride.</summary>
        internal static bool? NativeApprovalCapabilityOverrideForTests;

        /// <summary>Test seam: overrides the bound target_id for sync approval binding tests.</summary>
        internal static string NativeApprovalTargetIdOverrideForTests;

        internal static bool CurrentTargetSupportsNativeApproval(out string targetId)
        {
            if (NativeApprovalCapabilityOverrideForTests.HasValue)
            {
                targetId = NativeApprovalTargetIdOverrideForTests ?? "test-target";
                return NativeApprovalCapabilityOverrideForTests.Value;
            }
            lock (_connectLock)
            {
                var snap = RevitTargetBinding.Binding.Snapshot();
                var record = snap.Record;
                targetId = _conn?.TargetId ?? record?.TargetId;
                if (_conn != null && _conn.Closed == 0)
                    return _conn.NativeApprovalProtocol;
                if (record == null) return false;
                var desc = AuthToken.ReadDescriptorFor(record.Pid, record.HostYear);
                return desc?.TargetId == record.TargetId
                    && desc.Capabilities?.Any(c => string.Equals(c, "native_approval_v1", StringComparison.OrdinalIgnoreCase)) == true;
            }
        }

        private static Conn NewConn(object transport, TargetDescriptor desc)
        {
            var conn = new Conn
            {
                Epoch = Interlocked.Increment(ref _nextEpoch),
                Token = desc.AuthToken,
                TargetId = desc.TargetId,
                Year = desc.HostYear.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Pid = desc.Pid,
                FailureProtocol = desc.Capabilities?.Any(c => string.Equals(c, "controlled_failures_v1", StringComparison.OrdinalIgnoreCase)) == true,
                DocumentGuard = desc.Capabilities?.Any(c => string.Equals(c, "document_target_v1", StringComparison.OrdinalIgnoreCase)) == true,
                ScriptProtocol = desc.Capabilities?.Any(c => string.Equals(c, RvtMcp.Scripting.ScriptProtocol.Capability, StringComparison.OrdinalIgnoreCase)) == true,
                AgentReports = desc.Capabilities?.Any(c => string.Equals(c, "agent_reports_v1", StringComparison.OrdinalIgnoreCase)) == true,
                ReportProvenance = desc.Capabilities?.Any(c => string.Equals(c, "agent_report_provenance_v1", StringComparison.OrdinalIgnoreCase)) == true,
                ReportMedia = desc.Capabilities?.Any(c => string.Equals(c, "report_media_v1", StringComparison.OrdinalIgnoreCase)) == true,
                BatchStepBinding = desc.Capabilities?.Any(c => string.Equals(c, "batch_step_binding_v1", StringComparison.OrdinalIgnoreCase)) == true,
                DialogAnswersProtocol = desc.Capabilities?.Any(c => string.Equals(c, "dialog_answers_v2", StringComparison.OrdinalIgnoreCase)) == true,
                DescribeApi = desc.Capabilities?.Any(c => string.Equals(c, "describe_api_v1", StringComparison.OrdinalIgnoreCase)) == true,
                ParameterDryRun = desc.Capabilities?.Any(c => string.Equals(c, "parameter_dry_run_v1", StringComparison.OrdinalIgnoreCase)) == true,
                NativeApprovalProtocol = desc.Capabilities?.Any(c => string.Equals(c, "native_approval_v1", StringComparison.OrdinalIgnoreCase)) == true,
            };
            if (transport is TcpClient tcp)
            {
                conn.Tcp = tcp;
                conn.Stream = tcp.GetStream();
            }
            else
            {
                conn.Pipe = (NamedPipeClientStream)transport;
                conn.Stream = conn.Pipe;
            }
            conn.Reader = new StreamReader(conn.Stream, Encoding.UTF8);
            conn.Writer = new StreamWriter(conn.Stream, new UTF8Encoding(false)) { AutoFlush = true };
            var readThread = new Thread(ReadLoop) { IsBackground = true, Name = "RvtMcp.ResponseReader" };
            readThread.Start(conn);
            return conn;
        }

        /// <summary>
        /// Catalog handshake (§6.4): set_tool_catalog must round-trip within 5 s before
        /// any real command is sent. A timeout is the only Busy outcome; a connection
        /// that dies or fails mid-handshake is Closed → Unavailable.
        /// </summary>
        private static HandshakeResult Handshake(Conn conn)
        {
            var id = $"catalog-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Guid.NewGuid().ToString("N").Substring(0, 6)}";
            var request = new JObject
            {
                ["id"] = id,
                ["command"] = "set_tool_catalog",
                ["params"] = JObject.FromObject(ServerState.ToolCatalog),
                ["token"] = conn.Token
            };
            var pending = new GatewayPendingRequest(null, conn.Epoch);
            var tcs = pending.Caller;
            var cancellation = TargetCallContext.Current?.Cancellation ?? CancellationToken.None;
            using var budget = new CancellationTokenSource();
            _pending[id] = pending;
            try
            {
                // The handshake budget includes a blocked catalog write, not just its response.
                budget.CancelAfter(ConnectionWait(TargetCallContext.Current, 4500));
                using var abortBudget = budget.Token.Register(() => CloseConn(conn));
                using var abortCancellation = cancellation.Register(() => CloseConn(conn));
                cancellation.ThrowIfCancellationRequested();
                conn.Writer.WriteLine(request.ToString(Formatting.None));
                try
                {
                    if (!tcs.Task.Wait(ConnectionWait(TargetCallContext.Current, 4500), cancellation))
                    {
                        DiagnosticLog.Write("Gateway", "Tool catalog handshake timed out — treating target as busy.", conn.Year);
                        return HandshakeResult.TimedOut;
                    }
                }
                catch when (budget.IsCancellationRequested && !cancellation.IsCancellationRequested) { return HandshakeResult.TimedOut; }

                var response = JObject.Parse(tcs.Task.GetAwaiter().GetResult());
                if (response.Value<bool>("success")) return HandshakeResult.Ok;
                var error = response.Value<string>("error") ?? "";
                if (error.IndexOf("Unauthorized", StringComparison.OrdinalIgnoreCase) >= 0)
                    return HandshakeResult.TokenRejected;
                DiagnosticLog.Write("Gateway", $"Tool catalog rejected: {error}", conn.Year);
                return HandshakeResult.AnsweredRejected;
            }
            catch (OperationCanceledException) { CloseConn(conn); throw; }
            catch (TimeoutException) { return HandshakeResult.TimedOut; }
            catch (Exception ex)
            {
                if (cancellation.IsCancellationRequested) { CloseConn(conn); cancellation.ThrowIfCancellationRequested(); }
                if (budget.IsCancellationRequested) return HandshakeResult.TimedOut;
                // A faulted tcs.Task reaches Wait() wrapped in AggregateException, so a
                // mid-handshake ConnectionInterruptedException lands here too — both mean Closed.
                DiagnosticLog.Write("Gateway", $"Tool catalog handshake failed ({ex.HResult:X8}): {ex.Message}", conn.Year);
                return HandshakeResult.Closed; // e.g. write failed on a closing stream → unavailable
            }
            finally { _pending.TryRemove(id, out _); }
        }

        /// <summary>
        /// Register the pending entry and write the request line once the connection is
        /// proven to still be the current one serving <paramref name="effectiveGeneration"/>.
        /// CanSend + the identity check run under <c>_connectLock</c> (atomic with
        /// switch_target); the wire write runs under the connection's own
        /// <c>WriteLock</c> so a plugin that is not reading can block this call without
        /// blocking switch_target or other callers (lock order: conn.WriteLock →
        /// _connectLock; close paths take only _connectLock and abort a blocked write
        /// by closing the stream). If the connection was swapped or closed before the
        /// write, re-establishes once and retries, then fails with TARGET_UNAVAILABLE.
        /// </summary>
        private static async Task<(Conn Conn, long EffectiveGeneration, GatewayPendingRequest Pending)> WriteRequest(
            Conn conn, long effectiveGeneration, string id, string operationId, string command, object parameters,
            int? timeoutSeconds, RvtMcpConfig config, ChangeHistoryRequest history,
            TargetCallContext callCtx, bool requireWriteCapabilities, ScriptRuntimeMetadata script)
        {
            var binding = RevitTargetBinding.Binding;
            for (var attempt = 0; ; attempt++)
            {
                var requestObject = JObject.FromObject(new
                {
                    id,
                    command,
                    @params = parameters ?? new { },
                    token = conn.Token,
                    timeout_seconds = timeoutSeconds,
                    runtime = config.ToRuntimeOptions(),
                    history,
                    report_context = new ReportCallContext { CallId = operationId, Session = HistorySession, HistoryRequested = history != null,
                        ClientName = callCtx?.ClientNameResolved == true ? callCtx.ClientName : ClientName },
                    operation_id = operationId,
                    failure_protocol = 1,
                    // Lets the add-in tell an unconfirmed document from a gateway that predates confirmation.
                    document_protocol = 1,
                    expected_document_id = binding.Snapshot().Record?.DocumentId,
                    script_protocol = script == null ? (int?)null : ScriptLimits.ProtocolVersion,
                    script
                }, JsonSerializer.Create(RequestJsonSettings));
                var request = requestObject.ToString(Formatting.None);
                var requestParameters = requestObject["params"] as JObject;
                var current = false;
                var scriptReceipt = script == null ? null : ScriptTelemetry.Create(JObject.FromObject(script),
                    parameters == null ? null : JsonConvert.SerializeObject(parameters, RequestJsonSettings));
                if (scriptReceipt != null) scriptReceipt["wire_request_bytes"] = ScriptIdentity.Utf8Bytes(request);
                GatewayPendingRequest pending = null;
                BeforeWriteForTests?.Invoke();
                lock (conn.WriteLock)
                {
                    callCtx?.Cancellation.ThrowIfCancellationRequested();
                    lock (_connectLock)
                    {
                        if (!binding.CanSend(effectiveGeneration, Array.Empty<Bimwright.Targeting.TargetCandidate>(), out var sendFailure))
                            throw new TargetException(sendFailure);
                        if (_conn == conn && conn.Generation == effectiveGeneration && conn.Closed == 0)
                        {
                            string rejection = null;
                            GatewayPendingRequest blocking = null;
                            var declared = DialogAnswers.ForWrite(conn.TargetId, effectiveGeneration,
                                !ToolReadPolicy.IsReadOnly(command) && !DryRunRequest.IsRequested(requestParameters));
                            if (declared != null)
                            {
                                requestObject["dialog_answer_context"] = DialogAnswers.DocumentStamp;
                                requestObject["dialog_answers"] = declared;
                                request = requestObject.ToString(Formatting.None);
                                if (scriptReceipt != null) scriptReceipt["wire_request_bytes"] = ScriptIdentity.Utf8Bytes(request);
                            }
                            var nativeApproval = callCtx?.NativeApproval;
                            if (nativeApproval != null)
                            {
                                requestObject["native_approval"] = nativeApproval;
                                request = requestObject.ToString(Formatting.None);
                            }
                            if (callCtx?.ElicitationCapable == true
                                && string.Equals(command, "save_sync", StringComparison.Ordinal)
                                && conn.NativeApprovalProtocol)
                            {
                                requestObject["elicitation_capable"] = true;
                                request = requestObject.ToString(Formatting.None);
                            }
                            if (script != null)
                            {
                                if (!conn.ScriptProtocol)
                                    rejection = ScriptErrorCodes.CapabilityRequired + ": The pinned Revit add-in does not support script inputs.";
                                else if (ScriptIdentity.Utf8Bytes(request) > ScriptLimits.WireBytes)
                                    rejection = ScriptErrorCodes.RequestTooLarge + ": Serialized script request exceeds the wire UTF-8 budget.";
                            }
                            if (rejection == null && string.Equals(command, "report_task_result", StringComparison.OrdinalIgnoreCase) && !conn.AgentReports)
                                rejection = "AGENT_REPORTS_CAPABILITY_REQUIRED: The pinned Revit add-in does not support agent reports. Update the gateway and Revit add-in together from the same rvt-mcp Setup release, restart Revit, and reconnect/restart the MCP client.";
                            // An older add-in treats describe_api as a write it does not know; refuse it here with a clear reason.
                            if (rejection == null && string.Equals(command, "describe_api", StringComparison.Ordinal) && !conn.DescribeApi)
                                rejection = "CAPABILITY_REQUIRED: the pinned Revit add-in predates revit_describe_api. Update the gateway and Revit add-in together from the same rvt-mcp Setup release, then restart Revit.";
                            // An older add-in ignores the dry-run key on these commands and would write to the model.
                            if (rejection == null && !conn.ParameterDryRun && UnsupportedDryRun(command, requestParameters) is string dryRunCommand)
                                rejection = "CAPABILITY_REQUIRED: the pinned Revit add-in predates the dry run of revit_" + dryRunCommand + " and would change the model. Nothing was sent. Update the gateway and Revit add-in together from the same rvt-mcp Setup release, then restart Revit.";
                            if (rejection == null && command == "report_task_result" && parameters != null
                                && JObject.FromObject(parameters)["call_ids"]?.Type == JTokenType.String && !conn.ReportProvenance)
                                rejection = "AGENT_REPORT_PROVENANCE_REQUIRED: Explicit call selection requires a matching gateway and Revit add-in with provenance support.";
                            if (rejection == null && !conn.ReportMedia && RequiresReportMediaCapability(command, requestParameters))
                                rejection = "REPORT_MEDIA_CAPABILITY_REQUIRED: Report attachments and Lightbox options require a matching gateway and Revit add-in with report_media_v1 support. Update the gateway and Revit add-in together from the same rvt-mcp Setup release, restart Revit, and reconnect/restart the MCP client.";
                            if (rejection == null && !conn.BatchStepBinding && RequiresBatchStepBindingCapability(command, requestParameters))
                                rejection = "PAIRING_REQUIRED: The pinned Revit add-in does not support batch step bindings ($step[i] / ${step[i]}). Nothing was sent. Update the gateway and Revit add-in together from the same rvt-mcp Setup release, restart Revit, and reconnect/restart the MCP client.";
                            if (rejection == null && (!ToolReadPolicy.IsReadOnly(command) || requireWriteCapabilities) && (!conn.FailureProtocol || !conn.DocumentGuard))
                                rejection = ToolReadPolicy.AddinPairingRequired;
                            else if (rejection == null && !ToolReadPolicy.IsReadOnly(command)
                                // Send-code also supports Home; the add-in checks the actual document at execution.
                                && !binding.CanWrite(effectiveGeneration, command != "open_model" && command != "send_code_to_revit", out var writeFailure))
                                throw new TargetException(writeFailure);
                            else if (rejection == null && declared != null && !conn.DialogAnswersProtocol)
                                rejection = "PAIRING_REQUIRED: the bound add-in does not support dialog_answers_v2. Clear declarations or update the add-in.";
                            else if (rejection == null && nativeApproval != null && (!string.Equals(command, "save_sync", StringComparison.Ordinal) || !conn.NativeApprovalProtocol))
                                rejection = "PAIRING_REQUIRED: the bound add-in does not support native_approval_v1 for revit_save_sync. Update the add-in or approve in Revit (History > Issues).";
                            else if (rejection == null && command != "health"
                                && (blocking = _pending.Values.FirstOrDefault(value => value.ConnectionId == conn.Epoch && value.WaitingForUser)) != null)
                                rejection = "REVIT_BUSY: Revit is waiting for native user input. _operation.blockedBy names the waiting operation and its dialog. Use the local failure or operation queries.";
                            if (rejection != null)
                            {
                                var notStarted = GatewayPendingRequest.NotStarted(operationId);
                                if (blocking != null) notStarted["blockedBy"] = blocking.BlockedBy();
                                pending = new GatewayPendingRequest(operationId, conn.Epoch, script: scriptReceipt);
                                var rejected = new JObject { ["success"] = false, ["error"] = rejection, ["_operation"] = notStarted };
                                if (script != null) rejected["data"] = new JObject { ["sent"] = false, ["executed"] = false };
                                pending.Route(rejected);
                                return (conn, effectiveGeneration, pending);
                            }
                            var taskCtx = RevitTaskContext.Current;
                            if (taskCtx != null && !taskCtx.TryMarkDispatched(command, callCtx?.Cancellation ?? CancellationToken.None))
                                throw new OperationCanceledException(callCtx?.Cancellation ?? CancellationToken.None);
                            pending = new GatewayPendingRequest(operationId, conn.Epoch, history, scriptReceipt,
                                script == null ? null : final => {
                                    if (UsageLogger?.RecordScriptCall(final) == false)
                                        final["_script"]["telemetry_status"] = "write_failed";
                                });
                            _pending[id] = pending;
                            // From here a write may partially reach Revit. Never replay a next declaration.
                            if (declared != null) DialogAnswers.Sending();
                            current = true;
                        }
                    }
                    if (current)
                    {
                        try
                        {
                            conn.Writer.WriteLine(request);
                            return (conn, effectiveGeneration, pending);
                        }
                        catch
                        {
                            _pending.TryRemove(id, out _);
                            pending.Interrupt(new ConnectionInterruptedException());
                            // The write may be partial — never claim sent:false (§6.7).
                            throw new TargetException(binding.Interrupted(effectiveGeneration), pending.Pending("interrupted_unknown")["_operation"] as JObject);
                        }
                    }
                }
                // Nothing was written: the connection closed or was replaced in between.
                if (attempt > 0)
                {
                    DiagnosticLog.Write("Gateway", $"Connection to {conn?.TargetId ?? "target"} closed before request write after reconnect", conn?.Year);
                    throw new TargetException(ConnectFailed(binding,
                        effectiveGeneration, ConnectFailure.ConnectionClosedBeforeWrite, RevitTargetBinding.ScanNoTitles().Live));
                }
                (conn, effectiveGeneration) = await Task.Run(() => EnsureConnectedFor(effectiveGeneration, callCtx));
            }
        }

        internal const int MinServerMaxResponseLineBytes = 4 * 1024 * 1024;

        private static int EffectiveMaxResponseLineBytes()
        {
            var configured = ServerState.Config?.MaxResponseBytesOrDefault ?? (1024 * 1024);
            var scaled = configured > int.MaxValue / 2 ? int.MaxValue : configured * 2;
            return Math.Max(MinServerMaxResponseLineBytes, scaled);
        }

        private static void ReadLoop(object state)
        {
            var conn = (Conn)state;
            try
            {
                var maxBytes = EffectiveMaxResponseLineBytes();
                while (conn.Closed == 0)
                {
                    var line = BoundedLineReader.ReadLine(conn.Reader, maxBytes, out var overflow);
                    if (overflow)
                    {
                        DiagnosticLog.Write("Gateway", $"Dropped oversized response frame (>{maxBytes} bytes) from {conn.TargetId}", conn.Year);
                        CloseConn(conn);
                        break;
                    }
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    try
                    {
                        var obj = JObject.Parse(line);
                        RouteResponse(conn.Epoch, obj);
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                // §6.7: every pending request of this connection completes immediately
                // with TARGET_INTERRUPTED — never wait for the command timeout.
                FailPending(conn);
            }
        }

        internal static bool RouteResponse(long epoch, JObject frame)
        {
            var id = frame.Value<string>("id");
            if (id == null || !_pending.TryGetValue(id, out var pending) || pending.ConnectionId != epoch) return false;
            if (pending.Route(frame)) _pending.TryRemove(id, out _);
            return true;
        }

        /// <summary>Fail every pending request that belongs to <paramref name="conn"/> and return how many were interrupted.</summary>
        private static int FailPending(Conn conn)
        {
            if (conn == null) return 0;
            Interlocked.Exchange(ref conn.Closed, 1);
            var interrupted = 0;
            foreach (var kv in _pending)
            {
                if (kv.Value.ConnectionId == conn.Epoch && _pending.TryRemove(kv.Key, out var pending))
                {
                    pending.Interrupt(new ConnectionInterruptedException());
                    interrupted++;
                }
            }
            return interrupted;
        }

        private static int CloseConn(Conn conn)
        {
            if (conn == null) return 0;
            var interrupted = FailPending(conn);
            try { conn.Stream?.Close(); } catch { }
            return interrupted;
        }

        private static int CloseConnLocked(Conn conn) => CloseConn(conn);

        /// <summary>
        /// Close the current Server↔Plugin connection (called by revit_switch_target after
        /// the binding moved to a different instance). Pending requests complete with
        /// TARGET_INTERRUPTED immediately (§6.7).
        /// </summary>
        internal static void CloseConnection()
        {
            lock (_connectLock)
            {
                var conn = _conn;
                _conn = null;
                CloseConnLocked(conn);
            }
        }

        /// <summary>Test seam: drop any connection/pending state between tests.</summary>
        internal static void ResetForTests()
        {
            BeforeWriteForTests = null;
            PipeExistsOverrideForTests = null;
            BeforePipeConnectForTests = null;
            VerifyPipeServerPidOverrideForTests = null;
            FailureTools.ClearCatalogCache();
            PreviousOperations.Clear();
            lock (_connectLock) { _busyIdentity = null; _busyUntil = 0; }
            lock (_connectLock)
            {
                DialogAnswers.Clear();
                var conn = _conn;
                _conn = null;
                CloseConnLocked(conn);
            }
            foreach (var kv in _pending)
                if (_pending.TryRemove(kv.Key, out var pending))
                    pending.Interrupt(new ConnectionInterruptedException());
        }
    }
}
