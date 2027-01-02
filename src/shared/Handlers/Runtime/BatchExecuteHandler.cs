using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Failures;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// A6 batch execution (aspect #3 §A6). Wraps N MCP commands in a single
    /// <see cref="TransactionGroup"/> so the whole batch resolves to one Revit undo
    /// step. Inner handlers each open their own <see cref="Transaction"/>; TransactionGroup
    /// permits that (nested Transactions are forbidden, but inner-tx-inside-tx-group is fine).
    ///
    /// Iteration + rollback-decision logic lives in <see cref="BatchExecutor"/> so it can
    /// be unit-tested without a live document. This handler owns only the TransactionGroup
    /// lifecycle + the final Assimilate/RollBack call based on the outcome.
    /// </summary>
    public class BatchExecuteHandler : IRevitCommand
    {
        private readonly CommandDispatcher _dispatcher;

        public BatchExecuteHandler(CommandDispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        public string Name => "batch_execute";
        public string Description => "Run multiple MCP commands in one Revit TransactionGroup (one undo step).";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""commands"":{""type"":""array"",""items"":{""type"":""object""}},""continueOnError"":{""type"":""boolean""},""output"":{""type"":""string"",""enum"": [""inline"", ""file""],""default"":""inline""}},""required"":[""commands""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            return Execute(app, paramsJson, RvtMcpConfig.LoadReadOnly());
        }

        public CommandResult Execute(UIApplication app, string paramsJson, RvtMcpConfig runtimeConfig)
        {
            var effectiveConfig = runtimeConfig ?? RvtMcpConfig.LoadReadOnly();
            var batchPolicyError = ToolReadPolicy.Rejection(
                Name,
                effectiveConfig.ReadOnlyOrDefault,
                effectiveConfig.EnableSendCodeOrDefault,
                effectiveConfig.EnableToolbakerOrDefault,
                effectiveConfig.EnableAdaptiveBakeOrDefault,
                effectiveConfig.IsConfigCorrupt);
            if (batchPolicyError != null) return CommandResult.Fail(batchPolicyError);

            var doc = app.ActiveUIDocument?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var commandsArr = request["commands"] as JArray;
            if (commandsArr == null || commandsArr.Count == 0)
                return CommandResult.Fail("'commands' must be a non-empty array.");

            if (commandsArr.Count > BatchExecutor.MaxCommands)
                return CommandResult.Fail(BatchExecutor.TooManyCommandsMessage(commandsArr.Count));

            if (!BatchStepBinding.ValidateStatic(commandsArr, out _, out var bindingError))
                return CommandResult.Fail(bindingError);

            var continueOnError = request.Value<bool?>("continueOnError") ?? false;
            var expectedDocument = DocumentTargetGuard.Capture(app).Value<string>("document_id");

            using (FailureControl.BeginBatch(doc))
            using (var tg = new TransactionGroup(doc, "MCP: batch_execute"))
            {
                tg.Start();

                var outcome = RunCommands(app, _dispatcher, commandsArr, continueOnError, expectedDocument, effectiveConfig);

                bool rolledBack;
                if (outcome.ShouldRollBack(continueOnError) || FailureControl.IsStopped)
                {
                    TransactionStatus rollbackStatus;
                    try
                    {
                        rollbackStatus = tg.RollBack();
                    }
                    catch (Exception ex)
                    {
                        FailureControl.NotifyBatchRollbackUnconfirmed();
                        return new CommandResult
                        {
                            Success = false,
                            Error = "Batch rollback threw an exception and was not confirmed: " + ex.Message,
                            Data = new { results = outcome.Results, rolledBack = false }
                        };
                    }
                    if (rollbackStatus != TransactionStatus.RolledBack)
                    {
                        FailureControl.NotifyBatchRollbackUnconfirmed();
                        return new CommandResult
                        {
                            Success = false,
                            Error = "Batch rollback was not confirmed (status: " + rollbackStatus + ").",
                            Data = new { results = outcome.Results, rolledBack = false }
                        };
                    }
                    try
                    {
                        FailureControl.NotifyBatchRolledBack();
                    }
                    catch (Exception ex)
                    {
                        FailureControl.NotifyBatchRollbackUnconfirmed();
                        return new CommandResult
                        {
                            Success = false,
                            Error = "Batch rollback verification failed and rollback was not confirmed: " + ex.Message,
                            Data = new { results = outcome.Results, rolledBack = false }
                        };
                    }
                    var stillDeleted = FailureControl.DeletedDespiteRollback;
                    var checkedOut = FailureControl.CheckedOutDespiteRollback;
                    if (stillDeleted.Count > 0 || checkedOut.Count > 0)
                        return new CommandResult
                        {
                            Success = false,
                            Error = BatchExecutor.NotRolledBackMessage(stillDeleted, checkedOut),
                            Data = new
                            {
                                results = outcome.Results,
                                rolledBack = false,
                                still_deleted_count = stillDeleted.Count,
                                still_deleted_ids = stillDeleted.Take(200).ToList(),
                                checked_out_count = checkedOut.Count,
                                checked_out_worksets = checkedOut.Take(200).ToList()
                            }
                        };
                    rolledBack = true;
                }
                else
                {
                    var groupStatus = tg.Assimilate();
                    if (groupStatus != TransactionStatus.Committed)
                        return CommandResult.Fail("Batch transaction group did not commit (status: " + groupStatus + ").");
                    rolledBack = false;
                }

                if (outcome.PolicyStopped || FailureControl.IsStopped)
                    return new CommandResult
                    {
                        Success = false,
                        Error = "REVIT_FAILURE_ROLLED_BACK: Failure policy stopped the batch and its transaction group was rolled back.",
                        Data = new { results = outcome.Results, rolledBack }
                    };

                return CommandResult.Ok(new { results = outcome.Results, rolledBack });
            }
        }

        /// <summary>
        /// Runs the commands with batch_execute's checks, inside the caller's batch marker and transaction group.
        /// preview_changes uses it too, so what was previewed is what batch_execute later runs.
        /// </summary>
        internal static BatchExecutor.Outcome RunCommands(UIApplication app, CommandDispatcher dispatcher, JArray commandsArr,
            bool continueOnError, string expectedDocument, RvtMcpConfig config)
        {
            return BatchExecutor.Run(commandsArr, continueOnError, (cmdName, subParams) =>
            {
                var documentError = ToolReadPolicy.DocumentRejection(cmdName, expectedDocument,
                    DocumentTargetGuard.Capture(app).Value<string>("document_id"));
                if (documentError != null) return BatchExecutor.InvokeResult.Fail(documentError);
                var handler = dispatcher.GetCommand(cmdName);
                if (handler == null) return BatchExecutor.InvokeResult.Unknown();
                var validation = SchemaValidator.Validate(
                    handler.ParametersSchema,
                    subParams,
                    rejectUnknownKeys: !ToolReadPolicy.IsReadOnly(cmdName),
                    rejectSafetyScopeKeys: true);
                if (!validation.IsValid) return BatchExecutor.InvokeResult.Fail(validation.Error);
                var r = handler.Execute(app, subParams);
                return r.Success
                    ? BatchExecutor.InvokeResult.Ok(r.Data)
                    : BatchExecutor.InvokeResult.Fail(r.Error, r.Data);
            }, dispatcher.IsBakedCommand, () => FailureControl.IsStopped, runtimeConfig: config);
        }
    }
}
