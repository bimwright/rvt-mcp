using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Targeting;
using RvtMcp.Plugin; // RvtMcpConfig
using RvtMcp.Server.Bake;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Scripting;

namespace RvtMcp.Server
{
    /// <summary>
    /// Shared plugin-connection plumbing used by every toolset class. Owns the socket/
    /// pipe lifecycle, response read loop, pending-request correlation, and session
    /// call recording. Toolset classes contain only the MCP tool-method shells.
    /// Every wire command is gated by <see cref="RevitTargetBinding"/> (spec §6):
    /// a call pins the binding generation when it arrives, and the command is only
    /// written to the connection while the pinned generation still matches.
    /// </summary>
    internal static partial class ToolGateway
    {
        public static Memory.SessionContext Session { get; set; }
        internal static Memory.ChangeHistoryStore History { get; set; }
        private static readonly string HistorySession = Guid.NewGuid().ToString("N");
        public static UsageEventLogger UsageLogger { get; set; }

        /// <summary>
        /// clientInfo.name the MCP client sent at initialize (e.g. "claude-code"). Passed to the add-in for the toast
        /// title only; the client declares it, so it is never used for any decision.
        /// </summary>
        internal static volatile string ClientName;

        /// <summary>Calendar year of the bound Revit instance, or null when nothing is bound.</summary>
        public static string CurrentRevitVersion =>
            RevitTargetBinding.Snapshot().Record?.HostYear.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // Plugin-side wait is the primary timeout authority; the server adds a
        // short grace so the plugin's structured timeout response wins the race.
        private static readonly TimeSpan TransportGrace = TimeSpan.FromSeconds(5);

        // Tests assign this to record the wire call without opening a socket.
        internal static Func<string, object, int?, Task<JObject>> SendOverride;

        public static async Task<JObject> SendToRevit(string command, object parameters = null, int? timeoutSeconds = null, bool requireWriteCapabilities = false,
            ScriptRuntimeMetadata script = null)
        {
            var config = ServerState.Config;
            var rejection = ToolReadPolicy.Rejection(command,
                config?.ReadOnlyOrDefault ?? false,
                config?.EnableSendCodeOrDefault ?? true,
                config?.EnableToolbakerOrDefault ?? true,
                config == null ? true : config.EnableAdaptiveBakeOrDefault,
                config?.IsConfigCorrupt ?? false);
            if (rejection != null) throw new InvalidOperationException(rejection);
            var taskCtx = RevitTaskContext.Current;
            var sendOverride = SendOverride;
            if (sendOverride != null)
            {
                if (taskCtx != null && !taskCtx.TryMarkDispatched(command, TargetCallContext.Current?.Cancellation ?? CancellationToken.None))
                    throw new OperationCanceledException(TargetCallContext.Current?.Cancellation ?? CancellationToken.None);
                return await sendOverride(command, parameters, timeoutSeconds);
            }

            var callCtx = TargetCallContext.Current;
            long pinned;
            if (callCtx != null && callCtx.InToolCall)
            {
                pinned = callCtx.PinnedGeneration;
            }
            else
            {
                // Code outside a tool call must never trigger first selection (§6.4);
                // it may reuse the existing binding only.
                var snap = RevitTargetBinding.Snapshot();
                if (snap.State == BindingState.None || snap.Record == null)
                    throw new InvalidOperationException(
                        "No Revit target is bound; this call did not come through an MCP tool request.");
                pinned = snap.Generation;
            }

            var id = $"req-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Guid.NewGuid().ToString("N").Substring(0, 6)}";
            var operationId = taskCtx?.TaskId ?? Guid.NewGuid().ToString("N");
            var history = config.EnableChangeHistoryOrDefault ? new ChangeHistoryRequest { Id = operationId, Session = HistorySession } : null;
            var binding = RevitTargetBinding.Binding;

            // Establishment can take seconds (scan, descriptor wait, socket connect,
            // catalog handshake) — run it off the caller's context.
            Conn conn;
            long effectiveGeneration;
            GatewayPendingRequest pending;
            try
            {
                (conn, effectiveGeneration) = await Task.Run(() => EnsureConnectedFor(pinned, callCtx));
                (conn, effectiveGeneration, pending) = await WriteRequest(
                    conn, effectiveGeneration, id, operationId, command, parameters, timeoutSeconds, config, history, callCtx, requireWriteCapabilities, script);
            }
            catch (TargetException ex) when (!ex.Payload.Sent && ex.Operation == null)
            {
                throw new TargetException(ex.Payload, GatewayPendingRequest.NotStarted(operationId));
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            int budgetSeconds = timeoutSeconds ?? 60;
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(budgetSeconds) + TransportGrace);
            var completedTask = await Task.WhenAny(pending.Caller.Task, timeoutTask);

            if (completedTask == timeoutTask)
            {
                // The TCS chooses the only caller response. A final that won this race
                // must be returned, not a freshly constructed timeout receipt.
                pending.Timeout();
            }

            sw.Stop();
            string responseLine;
            try
            {
                responseLine = await pending.Caller.Task;
            }
            catch (ConnectionInterruptedException)
            {
                var paramsStr = parameters != null ? JsonConvert.SerializeObject(parameters, RequestJsonSettings) : null;
                if (script == null) UsageLogger?.RecordToolCall(command, paramsStr, false);
                throw new TargetException(binding.Interrupted(effectiveGeneration), pending.Pending("interrupted_unknown")["_operation"] as JObject);
            }
            var response = JObject.Parse(responseLine);
            var paramsJson = parameters != null ? JsonConvert.SerializeObject(parameters, RequestJsonSettings) : null;
            // TASK-ON-OPERATION: an MCP task awaits final host completion (staying Working while Revit runs or waits for a dialog).
            var execution = (response["_operation"] as JObject)?.Value<string>("execution");
            if (execution == "waiting_for_user" || execution == "timed_out_running" || execution == "running" || execution == "queued")
            {
                PreviousOperations.Remember(pending.OperationId, "revit_" + command, pending.Execution.Task, execution, ToolReadPolicy.IsReadOnly(command), pending);
                if (taskCtx != null)
                {
                    var remaining = taskCtx.DeadlineUtc - DateTimeOffset.UtcNow;
                    if (remaining > TimeSpan.FromHours(1)) remaining = TimeSpan.FromHours(1);
                    if (remaining > TimeSpan.Zero)
                    {
                        using var delayCts = new CancellationTokenSource();
                        await Task.WhenAny(pending.Execution.Task, Task.Delay(remaining, delayCts.Token));
                        delayCts.Cancel();
                    }
                    if (pending.Execution.Task.Status == TaskStatus.RanToCompletion)
                    {
                        responseLine = await pending.Execution.Task;
                        response = JObject.Parse(responseLine);
                        PreviousOperations.MarkRead(pending.OperationId);
                    }
                    else if (pending.Execution.Task.IsCompleted)
                    {
                        if (script == null) UsageLogger?.RecordToolCall(command, paramsJson, false);
                        throw new TargetException(binding.Interrupted(effectiveGeneration), pending.Pending("interrupted_unknown")["_operation"] as JObject);
                    }
                }
            }
            if (script == null) UsageLogger?.RecordToolCall(command, paramsJson, response.Value<bool>("success"));
            if (pending.HistoryReceipt != null) ChangeCaptureContext.RecordHistory(pending.HistoryReceipt);
            return InterpretResponse(response);
        }

        internal static readonly PreviousOperationTracker PreviousOperations = new PreviousOperationTracker();
        internal static readonly AgentReportReminder ReportReminder = new AgentReportReminder(() => ConnectedSupportsAgentReports);

        /// <summary>
        /// A tool that sends its own call to Revit and answers with a response it builds itself must pass on
        /// what that call reported once: dialogs the user handled. Finished pending operations need no carrying;
        /// RuntimeToolFilter attaches them to every response.
        /// </summary>
        internal static void CarryOnce(JObject from, JObject to)
        {
            if (from == null || to == null) return;
            if (from["_report_capture"] != null) to["_report_capture"] = from["_report_capture"].DeepClone();
            if (from["_userDialogs"] != null && to["_userDialogs"] == null) to["_userDialogs"] = from["_userDialogs"].DeepClone();
        }

        /// <summary><see cref="CarryOnce(JObject, JObject)"/> for a tool that answers with JSON text; other text is returned unchanged.</summary>
        internal static string CarryOnce(JObject from, string json)
        {
            if (from?["_userDialogs"] == null && from?["_report_capture"] == null) return json;
            JObject to;
            try { to = JObject.Parse(json); } catch (JsonException) { return json; }
            CarryOnce(from, to);
            return to.ToString(Formatting.None);
        }

        /// <summary>
        /// Standard tool-shell call: send the command, return the plug-in data as indented JSON,
        /// and surface any failure to the agent as "Error: ..." text instead of throwing.
        /// Shells that parse or validate input must do it inside their own try, not in the arguments here.
        /// </summary>
        internal static async Task<string> CallAsync(string command, object parameters = null, int? timeoutSeconds = null)
        {
            try
            {
                var result = await SendToRevit(command, parameters, timeoutSeconds);
                return JsonConvert.SerializeObject(result, Formatting.Indented);
            }
            catch (OperationCanceledException) when (ShouldPropagatePreDispatchCancel())
            {
                throw;
            }
            catch (Exception ex) { return $"Error: {GatewayFile.Describe(ex)}"; }
        }

        /// <summary>
        /// <see cref="CallAsync"/> for shells that parse or normalize input: the parameters are built
        /// inside the same try, so bad input surfaces as "Error: ..." text and never reaches the wire.
        /// </summary>
        internal static async Task<string> CallWithParamsAsync(string command, Func<object> buildParameters, int? timeoutSeconds = null)
        {
            try
            {
                object parameters;
                try { parameters = buildParameters(); }
                catch (JsonReaderException ex)
                {
                    // A bare Newtonsoft message ("Unexpected character ... Path '', line 0") does not say which input was wrong.
                    return "Error: INVALID_ARGUMENT: an argument that takes JSON text is not valid JSON (" + ex.Message
                        + ") Pass the JSON object or array shown in the parameter description, not a plain name or number.";
                }
                var result = await SendToRevit(command, parameters, timeoutSeconds);
                return JsonConvert.SerializeObject(result, Formatting.Indented);
            }
            catch (OperationCanceledException) when (ShouldPropagatePreDispatchCancel())
            {
                throw;
            }
            catch (Exception ex) { return $"Error: {GatewayFile.Describe(ex)}"; }
        }

        private static bool ShouldPropagatePreDispatchCancel()
            => RevitTaskContext.Current?.DispatchedToHost != true
                && (RevitTaskContext.Current != null || TargetCallContext.Current?.Cancellation.IsCancellationRequested == true);

        internal static JObject CaptureHistory(JObject response, ChangeHistoryRequest request, bool recordContext = true)
        {
            if (request == null) return null;
            JObject receipt = null;
            var marker = response["history_transfer"] as JObject;
            if (marker?.Value<string>("id") == request.Id)
            {
                try { receipt = (History ??= new Memory.ChangeHistoryStore()).Consume(request.Id); }
                catch (Exception ex) { HistoryDiagnostics.Report("history_consume", ex, request.Id); receipt = new JObject { ["status"] = "storage_failed", ["callId"] = request.Id,
                    ["note"] = "Change history could not be recorded. The private capture remains pending for recovery. Do not repeat the model operation." }; }
            }
            else if (marker?.Value<string>("status") == "skipped_identity")
                receipt = new JObject { ["status"] = "skipped_identity", ["skippedDocuments"] = marker["skippedDocuments"],
                    ["note"] = "Changed documents have no stable identity; history was skipped without writing pending files. Do not replay the model operation." };
            else if (marker != null || response["changes"] != null)
                receipt = new JObject { ["status"] = "unavailable",
                    ["note"] = "Change history is unavailable for this operation. Check plugin compatibility or local storage; do not repeat the model operation." };
            if (receipt != null && recordContext) ChangeCaptureContext.RecordHistory(receipt);
            return receipt;
        }

        internal static JObject InterpretResponse(JObject response)
        {
            if (response["_target"] is JObject actualTarget && TargetCallContext.Current != null)
                TargetCallContext.Current.ActualTarget = (JObject)actualTarget.DeepClone();
            var changes = ChangeSummary.ForAgent(response["changes"]);
            ChangeCaptureContext.Record(changes);
            ChangeCaptureContext.RecordReport(response["_report_capture"] as JObject);

            if (response.Value<bool>("success"))
            {
                var data = response["data"] as JObject ?? new JObject();
                data.Remove("_report_capture");
                data.Remove("_report_captures");
                var responseWarning = response.Value<string>("warning");
                if (!string.IsNullOrWhiteSpace(responseWarning))
                    data["_response_warning"] = responseWarning;
                if (changes != null) data["_changes"] = changes;
                SafetyResponseMetadata.Attach(data, response);
                return data;
            }
            else
            {
                var error = response.Value<string>("error") ?? "Unknown error from Revit";
                if (response["_failure"] != null || response["_operation"] != null || response["_target"] != null || response["_task"] != null || response["_script"] != null || response["_report_capture"] != null
                    || response.Value<bool?>("awaiting_approval") == true || response["nativeApproval"] != null
                    || response.Value<bool?>("declined") == true || response.Value<bool?>("stale") == true || response.Value<bool?>("timed_out") == true)
                {
                    // A failed request can still have committed partial effects or carry structured
                    // sync approval / decline / staleness metadata for the MCP elicitation layer.
                    var data = response["data"] is JObject details ? (JObject)details.DeepClone() : new JObject();
                    data.Remove("_report_capture");
                    data.Remove("_report_captures");
                    data["success"] = false;
                    data["error"] = error;
                    if (response["awaiting_approval"] != null) data["awaiting_approval"] = response["awaiting_approval"].DeepClone();
                    if (response["nativeApproval"] != null) data["nativeApproval"] = response["nativeApproval"].DeepClone();
                    if (response["declined"] != null) data["declined"] = response["declined"].DeepClone();
                    if (response["stale"] != null) data["stale"] = response["stale"].DeepClone();
                    if (response["timed_out"] != null) data["timed_out"] = response["timed_out"].DeepClone();
                    if (changes != null) data["_changes"] = changes;
                    SafetyResponseMetadata.Attach(data, response);
                    return data;
                }
                throw new InvalidOperationException(UnknownCommandGuidance(error, CurrentRevitVersion) ?? WithGuidance(error, response));
            }
        }

        /// <summary>
        /// The add-in's parameter validation answers with a suggestion and a hint that lists what the schema
        /// allows; keep both in the error text the agent receives.
        /// </summary>
        private static string WithGuidance(string error, JObject response)
        {
            var suggestion = response.Value<string>("suggestion");
            var hint = response.Value<string>("hint");
            if (!string.IsNullOrWhiteSpace(suggestion)) error += "\nSuggestion: " + suggestion;
            if (!string.IsNullOrWhiteSpace(hint)) error += "\nHint: " + hint;
            return error;
        }

        internal static bool IsFailureOrPending(JObject response) => response != null
            && (response.Value<bool?>("success") == false || response.Value<bool?>("ok") == false
                || IsPendingOrUnknown(response));

        internal static bool IsPendingOrUnknown(JObject response)
        {
            var operation = response?["_operation"] as JObject;
            var execution = operation?.Value<string>("execution");
            return operation?.Value<bool?>("complete") == false
                || execution == "waiting_for_user" || execution == "timed_out_running"
                || execution == "running" || execution == "queued" || execution == "interrupted_unknown";
        }

        /// <summary>
        /// A plugin that predates a tool answers "Unknown command: &lt;name&gt;". Say what that means and what to do,
        /// because the same server can reach several Revit years that carry different add-in builds.
        /// Returns null when the text is not that error.
        /// </summary>
        internal static string UnknownCommandGuidance(string error, string revitYear)
        {
            const string prefix = "Unknown command: ";
            if (string.IsNullOrWhiteSpace(error) || !error.StartsWith(prefix, StringComparison.Ordinal))
                return null;

            var command = error.Substring(prefix.Length).Trim();
            if (command.Length == 0 || command.Any(char.IsWhiteSpace))
                return null;

            var year = string.IsNullOrWhiteSpace(revitYear) ? "this Revit" : "Revit " + revitYear;
            return $"The add-in loaded in {year} does not know the command '{command}'. It is most likely an older build than this server. "
                 + "Install the add-in from the same release as the server for that Revit year and restart Revit. "
                 + "If another Revit instance already has the newer add-in, call revit_list_available_targets to see its pid, "
                 + (ServerState.IsReadOnly ? ServerState.ReadOnlyTargetGuidance
                    : "then pin it with revit_switch_target(\"pid:<n>\") — never guess.");
        }

        /// <summary>
        /// Long-run tools accept a per-call plugin wait of 1-900 seconds (default 600).
        /// Out-of-range values are rejected rather than clamped so a wrong unit
        /// (e.g. 600000 milliseconds) surfaces as an error instead of a silent cap.
        /// </summary>
        internal static string ValidateTimeoutSeconds(int timeoutSeconds)
        {
            if (timeoutSeconds < 1 || timeoutSeconds > 900)
                return $"Error: timeout_seconds must be between 1 and 900 seconds (got {timeoutSeconds}). The default is 600 and the unit is seconds, not milliseconds.";
            return null;
        }
    }
}
