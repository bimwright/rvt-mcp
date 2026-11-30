using System;
using System.Collections.Generic;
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
            Func<bool> isPolicyStopped = null)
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

            for (var i = 0; i < commandsArr.Count; i++)
            {
                if (MarkPolicyStop(outcome, isPolicyStopped))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "Failure policy stopped the batch; remaining commands were not run." });
                    return outcome;
                }

                var cmd = commandsArr[i] as JObject;
                var cmdName = cmd?.Value<string>("command");

                if (string.IsNullOrEmpty(cmdName))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "Missing 'command' field." });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                // Nested batch_execute would double-wrap the TransactionGroup — block explicitly.
                if (string.Equals(cmdName, "batch_execute", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "Nested batch_execute is not supported." });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                if (string.Equals(cmdName, "run_baked_tool", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = RunBakedToolNotSupportedMessage() });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                // Baking compiles and smoke-runs dynamic code; it must use revit_accept_bake_suggestion
                // directly so ToolBaker/adaptive-bake policy gates cannot be bypassed through a batch.
                if (string.Equals(cmdName, "apply_bake", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "apply_bake cannot be invoked through batch_execute; use revit_accept_bake_suggestion directly." });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                // Arbitrary code must use its own MCP tool and session switch, not an
                // annotated batch tool that could bypass send_code exposure controls.
                if (string.Equals(cmdName, "send_code_to_revit", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "send_code_to_revit cannot be invoked through batch_execute; call send_code_to_revit directly." });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                // Batch changes enter the report buffer only after the batch finishes.
                if (string.Equals(cmdName, "report_task_result", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "report_task_result cannot be invoked through batch_execute; call report_task_result directly." });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                if (string.Equals(cmdName, "open_model", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = "open_model cannot be invoked through batch_execute; open and confirm the document before starting a batch." });
                    outcome.AnyFailed = true;
                    if (!continueOnError) return outcome;
                    continue;
                }

                if (string.Equals(cmdName, "save_document", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cmdName, "save_checkpoint", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cmdName, "manage_checkpoints", StringComparison.OrdinalIgnoreCase))
                {
                    outcome.Results.Add(new { index = i, ok = false, error = cmdName + " cannot be invoked through batch_execute; call it directly." });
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

                var subParams = cmd["params"]?.ToString() ?? "{}";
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
                    if (TryGetPayloadFailure(r.Data, out var payloadError))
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

                    if (TryGetPartialFailureCount(r.Data, out var failedCount))
                    {
                        outcome.Results.Add(new
                        {
                            index = i,
                            ok = false,
                            error = $"Command completed with {failedCount} partial failure(s).",
                            data = r.Data
                        });
                        outcome.AnyFailed = true;
                        if (!continueOnError) return outcome;
                        continue;
                    }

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

        private static bool TryGetPayloadFailure(object data, out string error)
        {
            error = null;
            if (data == null)
                return false;

            try
            {
                var obj = data as JObject ?? JObject.FromObject(data);
                var successToken = obj["success"];
                if (successToken != null && successToken.Type == JTokenType.Boolean && !successToken.Value<bool>())
                {
                    error = obj.Value<string>("message")
                        ?? obj.Value<string>("error")
                        ?? obj.Value<string>("error_code")
                        ?? "Command reported success=false.";
                    return true;
                }

                var errorToken = obj["error"];
                if (errorToken != null && errorToken.Type == JTokenType.String)
                {
                    var errText = errorToken.Value<string>();
                    if (!string.IsNullOrWhiteSpace(errText))
                    {
                        error = errText;
                        return true;
                    }
                }

                return false;
            }
            catch
            {
                error = null;
                return false;
            }
        }

        private static bool TryGetPartialFailureCount(object data, out int failedCount)
        {
            failedCount = 0;
            if (data == null)
                return false;

            try
            {
                var obj = data as JObject ?? JObject.FromObject(data);
                var token = obj["failedCount"];
                if (token == null || token.Type != JTokenType.Integer)
                    return false;

                failedCount = token.Value<int>();
                return failedCount > 0;
            }
            catch
            {
                failedCount = 0;
                return false;
            }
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
