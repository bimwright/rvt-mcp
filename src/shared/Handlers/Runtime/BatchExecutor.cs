using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// A6 batch iteration logic, factored out of <see cref="BatchExecuteHandler"/> so it
    /// can be unit-tested without a live Revit document or TransactionGroup. The handler
    /// still owns the TransactionGroup Start/Assimilate/RollBack calls and decides what
    /// to do based on <see cref="Outcome.AnyFailed"/>.
    /// </summary>
    public static class BatchExecutor
    {
        internal enum BatchPayloadKind
        {
            Succeeded,
            PartiallySucceeded,
            Failed,
            DiagnosticOrReadOnly
        }

        public class Outcome
        {
            public List<object> Results { get; set; } = new List<object>();
            public bool AnyFailed { get; set; }
            public bool PolicyStopped { get; set; }

            public bool ShouldRollBack(bool continueOnError) =>
                PolicyStopped || (AnyFailed && !continueOnError);
        }

        public const int MaxCommands = 20;

        public static string TooManyCommandsMessage(int count) =>
            $"batch_execute supports at most {MaxCommands} commands (got {count}). Split the batch.";

        /// <summary>A failed batch on a workshared model whose rollback left changes in the model, though Revit reported it as done.</summary>
        /// <param name="deletedIds">Elements that are still deleted.</param>
        /// <param name="checkedOut">View and family worksets that the batch checked out, whose changes Revit kept.</param>
        public static string NotRolledBackMessage(IReadOnlyCollection<long> deletedIds, IReadOnlyCollection<string> checkedOut)
        {
            var kept = new List<string>();
            if (deletedIds.Count > 0)
                kept.Add("did not bring back " + deletedIds.Count.ToString(CultureInfo.InvariantCulture) + " deleted element(s) of this workshared model, e.g. "
                    + string.Join(", ", deletedIds.Take(20)));
            if (checkedOut.Count > 0)
                kept.Add("kept changes to " + checkedOut.Count.ToString(CultureInfo.InvariantCulture)
                    + " view(s) or family(ies) that the batch checked out from the central model, e.g. " + string.Join(", ", checkedOut.Take(20)));
            return "MODEL_MAY_HAVE_CHANGED: a command failed and the batch was rolled back, but Revit " + string.Join(", and ", kept)
                + ". Changes of the batch's earlier commands may still be in the model too. Check it, and tell the user what is missing or changed"
                + " (still_deleted_ids, checked_out_worksets): Revit Undo may restore it, and closing without saving or synchronizing keeps the"
                + " central model as it was.";
        }

        /// <param name="commandsArr">The <c>commands</c> JArray from the request params.</param>
        /// <param name="continueOnError">If false, stops at first failure.</param>
        /// <param name="invoke">
        /// Called for each valid sub-command. Receives command name + params JSON, returns
        /// (success, dataOrError). Implementations wrap the real dispatcher in the handler;
        /// tests wrap a dictionary-backed stub.
        /// </param>
        /// <param name="isBakedCommand">
        /// Optional predicate used by the Revit handler to keep baked tools out of
        /// batch_execute; baked tools must run through run_baked_tool.
        /// </param>
        /// <param name="isPolicyStopped">
        /// Native failure-scope stop flag. Unlike an ordinary command error, this
        /// unconditionally stops dispatch and requires the outer group to roll back.
        /// </param>
        public static Outcome Run(
            JArray commandsArr,
            bool continueOnError,
            Func<string, string, InvokeResult> invoke,
            Func<string, bool> isBakedCommand = null,
            Func<bool> isPolicyStopped = null,
            RvtMcpConfig runtimeConfig = null)
        {
            if (commandsArr == null) throw new ArgumentNullException(nameof(commandsArr));
            if (invoke == null) throw new ArgumentNullException(nameof(invoke));

            var outcome = new Outcome();

            if (commandsArr.Count > MaxCommands)
            {
                outcome.AnyFailed = true;
                outcome.Results.Add(new { index = -1, ok = false, error = TooManyCommandsMessage(commandsArr.Count) });
                return outcome;
            }

            if (!BatchStepBinding.ValidateStatic(commandsArr, out var bindingErrorIndex, out var bindingError))
            {
                outcome.AnyFailed = true;
                outcome.Results.Add(new { index = bindingErrorIndex, ok = false, error = bindingError });
                return outcome;
            }

            var stepOutputs = new JToken[commandsArr.Count];
            var stepSucceeded = new bool[commandsArr.Count];

            for (var i = 0; i < commandsArr.Count; i++)
            {
                if (MarkPolicyStop(outcome, isPolicyStopped))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "Failure policy stopped the batch; remaining commands were not run." });
                    return outcome;
                }

                var cmd = commandsArr[i] as JObject;
                var cmdToken = cmd?["command"];
                var cmdName = cmdToken is JValue cmdVal && cmdVal.Type == JTokenType.String
                    ? cmdVal.Value<string>()?.Trim()
                    : null;

                if (string.IsNullOrEmpty(cmdName))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "Missing 'command' field." });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                var disallowedError = GetDisallowedSubcommandError(cmdName);
                if (disallowedError != null)
                {
                    outcome.Results.Add(new { index = i, ok = false, error = disallowedError });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                if (isBakedCommand != null && isBakedCommand(cmdName))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = BakedCommandNotSupportedMessage(cmdName) });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                if (runtimeConfig != null)
                {
                    var policyError = ToolReadPolicy.Rejection(
                        cmdName,
                        runtimeConfig.ReadOnlyOrDefault,
                        runtimeConfig.EnableSendCodeOrDefault,
                        runtimeConfig.EnableToolbakerOrDefault,
                        runtimeConfig.EnableAdaptiveBakeOrDefault,
                        runtimeConfig.IsConfigCorrupt);
                    if (policyError != null)
                    {
                        outcome.Results.Add(new { index = i, ok = false, error = policyError });
                        outcome.AnyFailed = true;
                        if (!continueOnError) return outcome;
                        continue;
                    }
                }

                var paramsToken = cmd["params"];
                string subParams;
                if (paramsToken == null || paramsToken.Type == JTokenType.Null)
                {
                    subParams = "{}";
                }
                else
                {
                    if (!BatchStepBinding.TryResolve(
                        paramsToken,
                        i,
                        stepOutputs,
                        stepSucceeded,
                        out var resolvedToken,
                        out var bindError))
                    {
                        outcome.Results.Add(new { index = i, ok = false, error = bindError });
                        outcome.AnyFailed = true;
                        if (!continueOnError) return outcome;
                        continue;
                    }

                    subParams = JsonConvert.SerializeObject(resolvedToken, Formatting.None);
                }
                InvokeResult r;
                try
                {
                    r = invoke(cmdName, subParams);
                }
                catch (Exception ex)
                {
                    outcome.Results.Add(new { index = i, ok = false, error = ex.Message });
                    outcome.AnyFailed = true;
                    if (MarkPolicyStop(outcome, isPolicyStopped) || !continueOnError) return outcome;
                    continue;
                }

                // A native pre-event can cancel an operation whose API returns normally.
                // Policy stop is authoritative even when the handler reports success.
                if (MarkPolicyStop(outcome, isPolicyStopped))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "Failure policy stopped the batch; its transaction group must roll back.", data = r.Data });
                    return outcome;
                }

                if (r.UnknownCommand)
                {
                    outcome.Results.Add(new { index = i, ok = false, error = $"Unknown command: {cmdName}" });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                if (r.Success)
                {
                    var payloadKind = AssessSuccessPayload(cmdName, r.Data, out var payloadError);
                    if (payloadKind == BatchPayloadKind.Failed || payloadKind == BatchPayloadKind.PartiallySucceeded)
                    {
                        outcome.Results.Add(new
                        {
                            index = i,
                            ok = false,
                            error = payloadError,
                            data = r.Data
                        });
                        outcome.AnyFailed = true;
                        if (!continueOnError) return outcome;
                        continue;
                    }

                    stepOutputs[i] = r.Data == null
                        ? null
                        : (r.Data as JToken ?? JToken.FromObject(r.Data));
                    stepSucceeded[i] = true;
                    outcome.Results.Add(new { index = i, ok = true, data = r.Data });
                }
                else
                {
                    // A failed command's data (for example failed_references) explains the error.
                    outcome.Results.Add(r.Data == null
                        ? (object)new { index = i, ok = false, error = r.Error }
                        : new { index = i, ok = false, error = r.Error, data = r.Data });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                }
            }

            return outcome;
        }

        private static bool MarkPolicyStop(Outcome outcome, Func<bool> isPolicyStopped)
        {
            if (isPolicyStopped == null || !isPolicyStopped()) return false;
            outcome.PolicyStopped = true;
            outcome.AnyFailed = true;
            return true;
        }

        public static string BakedCommandNotSupportedMessage(string name) =>
            $"Baked tool '{name}' cannot be run through batch_execute. Use run_baked_tool instead.";

        public static string RunBakedToolNotSupportedMessage() =>
            "run_baked_tool cannot be invoked through batch_execute; call run_baked_tool directly.";

        /// <summary>
        /// Single source of truth for wire commands that must never run inside <c>batch_execute</c>.
        /// Enforced by both the MCP server (<c>MetaTools.BatchExecute</c>) and the Revit plugin (<see cref="Run"/>).
        /// </summary>
        public static string GetDisallowedSubcommandError(string commandName)
        {
            var trimmed = commandName?.Trim();
            if (string.IsNullOrEmpty(trimmed))
                return null;

            // Nested batch_execute would double-wrap the TransactionGroup — block explicitly.
            if (string.Equals(trimmed, "batch_execute", StringComparison.OrdinalIgnoreCase))
                return "Nested batch_execute is not supported.";

            // A preview rolls its own groups back and reports on the state before them.
            if (string.Equals(trimmed, "preview_changes", StringComparison.OrdinalIgnoreCase))
                return "preview_changes cannot be invoked through batch_execute; call it directly, then run the approved commands.";

            if (string.Equals(trimmed, "run_baked_tool", StringComparison.OrdinalIgnoreCase))
                return RunBakedToolNotSupportedMessage();

            // Baking compiles and smoke-runs dynamic code; it must use revit_accept_bake_suggestion
            // directly so ToolBaker/adaptive-bake policy gates cannot be bypassed through a batch.
            if (string.Equals(trimmed, "apply_bake", StringComparison.OrdinalIgnoreCase))
                return "apply_bake cannot be invoked through batch_execute; use revit_accept_bake_suggestion directly.";

            // Arbitrary code must use its own MCP tool and session switch, not an
            // annotated batch tool that could bypass send_code exposure controls.
            if (string.Equals(trimmed, "send_code_to_revit", StringComparison.OrdinalIgnoreCase))
                return "send_code_to_revit cannot be invoked through batch_execute; call send_code_to_revit directly.";

            // Batch changes enter the report buffer only after the batch finishes.
            if (string.Equals(trimmed, "report_task_result", StringComparison.OrdinalIgnoreCase))
                return "report_task_result cannot be invoked through batch_execute; call report_task_result directly.";

            if (string.Equals(trimmed, "open_model", StringComparison.OrdinalIgnoreCase))
                return "open_model cannot be invoked through batch_execute; open and confirm the document before starting a batch.";

            if (string.Equals(trimmed, "save_sync", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "save_checkpoint", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "manage_checkpoints", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "save_code_module", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "delete_code_module", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "get_change_records", StringComparison.OrdinalIgnoreCase))
                return trimmed + " cannot be invoked through batch_execute; call it directly.";

            return null;
        }

        /// <summary>
        /// Unified host-free classification for a sub-command payload returned with <c>Success == true</c>.
        /// Evaluates explicit payload failures first (all commands), exempts read-only commands and
        /// <c>dry_report</c> diagnostics, normalizes <c>WorkflowSupport.Envelope</c> <c>status</c>
        /// (<c>failed</c> / non-dry-run <c>partial</c>), and finally checks normalized partial-failure counters.
        /// </summary>
        internal static BatchPayloadKind AssessSuccessPayload(string cmdName, object data, out string error)
        {
            error = null;
            var isReadOnly = ToolReadPolicy.IsReadOnly(cmdName);
            if (!TryAsJObject(data, out var obj))
                return isReadOnly ? BatchPayloadKind.DiagnosticOrReadOnly : BatchPayloadKind.Succeeded;

            if (TryGetPayloadFailure(obj, out error))
                return BatchPayloadKind.Failed;

            if (isReadOnly)
                return BatchPayloadKind.DiagnosticOrReadOnly;

            if (obj["dry_report"]?.Type == JTokenType.Boolean && obj.Value<bool>("dry_report"))
                return BatchPayloadKind.DiagnosticOrReadOnly;

            if (TryAssessWorkflowEnvelope(obj, out var workflowKind, out error))
                return workflowKind;

            if (TryGetPartialFailureCount(obj, out var failedCount))
            {
                error = $"Command completed with {failedCount} partial failure(s).";
                return BatchPayloadKind.PartiallySucceeded;
            }

            return BatchPayloadKind.Succeeded;
        }

        private static bool TryAsJObject(object data, out JObject obj)
        {
            obj = data as JObject;
            if (obj != null)
                return true;
            if (data == null || data is JToken)
                return false;
            try
            {
                obj = JObject.FromObject(data);
                return obj != null;
            }
            catch
            {
                obj = null;
                return false;
            }
        }

        private static bool TryGetPayloadFailure(JObject obj, out string error)
        {
            error = null;
            if (obj == null)
                return false;

            var successToken = obj["success"];
            if (successToken != null && successToken.Type == JTokenType.Boolean && !successToken.Value<bool>())
            {
                error = TryGetNonEmptyStringProperty(obj, "message")
                    ?? TryGetNonEmptyStringProperty(obj, "error")
                    ?? TryGetNonEmptyStringProperty(obj, "error_code")
                    ?? "Command reported success=false.";
                return true;
            }

            var errText = TryGetNonEmptyStringProperty(obj, "error");
            if (errText != null)
            {
                error = errText;
                return true;
            }

            return false;
        }

        private static bool TryAssessWorkflowEnvelope(JObject obj, out BatchPayloadKind kind, out string error)
        {
            kind = BatchPayloadKind.Succeeded;
            error = null;

            var workflowName = TryGetStringProperty(obj, "workflow");
            if (string.IsNullOrWhiteSpace(workflowName))
                return false;
            if (!(obj["steps"] is JArray steps))
                return false;

            var statusRaw = TryGetStringProperty(obj, "status");
            if (statusRaw == null)
                return false;

            workflowName = workflowName.Trim();
            var status = statusRaw.Trim();
            var isDryRun = obj["dry_run"]?.Type == JTokenType.Boolean && obj.Value<bool>("dry_run");

            if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase))
            {
                var detail = ExtractWorkflowFailureDetail(steps, obj, isPartial: false);
                error = string.IsNullOrWhiteSpace(detail)
                    ? $"Workflow '{workflowName}' reported status 'failed'."
                    : $"Workflow '{workflowName}' reported status 'failed': {detail}";
                kind = BatchPayloadKind.Failed;
                return true;
            }

            if (string.Equals(status, "partial", StringComparison.OrdinalIgnoreCase))
            {
                if (isDryRun)
                {
                    kind = BatchPayloadKind.DiagnosticOrReadOnly;
                    return true;
                }

                var detail = ExtractWorkflowFailureDetail(steps, obj, isPartial: true);
                error = string.IsNullOrWhiteSpace(detail)
                    ? $"Workflow '{workflowName}' completed with partial failures (status 'partial')."
                    : $"Workflow '{workflowName}' completed with partial failures (status 'partial'): {detail}";
                kind = BatchPayloadKind.PartiallySucceeded;
                return true;
            }

            return false;
        }

        private static string ExtractWorkflowFailureDetail(JArray steps, JObject envelope, bool isPartial)
        {
            string fallbackStepError = null;
            for (var i = 0; i < steps.Count; i++)
            {
                if (!(steps[i] is JObject step))
                    continue;

                var stepError = TryGetNonEmptyStringProperty(step, "error");
                if (stepError == null)
                    continue;

                var stepStatus = TryGetStringProperty(step, "status");
                if (string.Equals(stepStatus?.Trim(), "failed", StringComparison.OrdinalIgnoreCase))
                    return stepError.Trim();

                if (fallbackStepError == null)
                    fallbackStepError = stepError.Trim();
            }

            if (fallbackStepError != null)
                return fallbackStepError;

            var firstWarning = TryGetFirstNonEmptyWarning(envelope);
            if (isPartial && firstWarning != null)
                return firstWarning;

            if (envelope["rollback"] is JObject rollback)
            {
                var rolledBack = rollback["rolled_back"]?.Type == JTokenType.Boolean && rollback.Value<bool>("rolled_back");
                if (!isPartial || rolledBack)
                {
                    var reason = TryGetNonEmptyStringProperty(rollback, "reason");
                    if (reason != null)
                        return reason.Trim();
                }
            }

            return firstWarning;
        }

        private static string TryGetFirstNonEmptyWarning(JObject envelope)
        {
            if (!(envelope?["warnings"] is JArray warnings))
                return null;

            for (var i = 0; i < warnings.Count; i++)
            {
                if (warnings[i]?.Type == JTokenType.String)
                {
                    var text = warnings[i].Value<string>();
                    if (!string.IsNullOrWhiteSpace(text))
                        return text.Trim();
                }
            }

            return null;
        }

        private static string TryGetNonEmptyStringProperty(JObject obj, string propertyName)
        {
            var value = TryGetStringProperty(obj, propertyName);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static string TryGetStringProperty(JObject obj, string propertyName)
        {
            var token = obj?[propertyName];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        private static bool TryGetPartialFailureCount(JObject obj, out int failedCount)
        {
            failedCount = 0;
            if (obj == null)
                return false;

            if (TryGetPositiveInt(obj["failedCount"], out failedCount))
                return true;

            if (TryGetPositiveInt(obj["failed_count"], out failedCount))
                return true;

            var failedToken = obj["failed"];
            if (TryGetPositiveInt(failedToken, out failedCount))
                return true;

            if (failedToken is JArray failedArr && failedArr.Count > 0)
            {
                failedCount = failedArr.Count;
                return true;
            }

            var failedViewportsToken = obj["failed_viewports"];
            if (failedViewportsToken is JArray failedViewportsArr && failedViewportsArr.Count > 0)
            {
                failedCount = failedViewportsArr.Count;
                return true;
            }

            failedCount = 0;
            return false;
        }

        private static bool TryGetPositiveInt(JToken token, out int count)
        {
            count = 0;
            if (!(token is JValue val) || val.Type != JTokenType.Integer || val.Value == null)
                return false;

            if (val.Value is int i)
            {
                if (i <= 0) return false;
                count = i;
                return true;
            }

            if (val.Value is long l)
            {
                if (l <= 0) return false;
                count = l > int.MaxValue ? int.MaxValue : (int)l;
                return true;
            }

            var text = val.Value is IFormattable fmt
                ? fmt.ToString(null, CultureInfo.InvariantCulture)
                : val.Value.ToString();
            if (string.IsNullOrEmpty(text) || text[0] == '-' || text == "0")
                return false;

            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                if (parsed <= 0) return false;
                count = parsed > int.MaxValue ? int.MaxValue : (int)parsed;
                return true;
            }

            // Positive integer larger than Int64.MaxValue (e.g., ulong or BigInteger); reject non-digit enum names.
            var hasNonZeroDigit = false;
            for (var idx = 0; idx < text.Length; idx++)
            {
                var ch = text[idx];
                if (ch < '0' || ch > '9') return false;
                if (ch != '0') hasNonZeroDigit = true;
            }
            if (!hasNonZeroDigit) return false;
            count = int.MaxValue;
            return true;
        }

        public class InvokeResult
        {
            public bool Success { get; set; }
            public object Data { get; set; }
            public string Error { get; set; }
            public bool UnknownCommand { get; set; }

            public static InvokeResult Ok(object data) =>
                new InvokeResult { Success = true, Data = data };

            public static InvokeResult Fail(string error, object data = null) =>
                new InvokeResult { Success = false, Error = error, Data = data };

            public static InvokeResult Unknown() =>
                new InvokeResult { UnknownCommand = true };
        }
    }
}
