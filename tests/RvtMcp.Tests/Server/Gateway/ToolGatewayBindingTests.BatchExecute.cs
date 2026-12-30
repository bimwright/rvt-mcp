using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>
    /// revit_batch_execute through the real MCP tool and the fake TCP add-in (Q1/A2): a batch with a
    /// failed command, rolled back or not, answers success=false with MCP isError=true and keeps every
    /// command's result and the receipts. The batch is sent once and never again.
    /// </summary>
    public partial class ToolGatewayBindingTests
    {
        private const string ThreeCommands =
            "[{\"command\":\"create_level\",\"params\":{\"elevation\":3000}}," +
            "{\"command\":\"create_grid\",\"params\":{\"startX\":0,\"startY\":0,\"endX\":5000,\"endY\":0}}," +
            "{\"command\":\"create_level\",\"params\":{\"elevation\":6000}}]";

        private static JObject Step(int index, bool ok, JObject data = null) => ok
            ? new JObject { ["index"] = index, ["ok"] = true, ["data"] = data ?? new JObject { ["elementId"] = 1000 + index } }
            : new JObject { ["index"] = index, ["ok"] = false, ["error"] = "Grid line is too short." };

        // The add-in's answer: BatchExecuteHandler's {results, rolledBack} with its receipts.
        private static JObject BatchAnswer(JObject request, JArray results, bool rolledBack, string error = null) => new JObject
        {
            ["id"] = request["id"],
            ["success"] = error == null,
            ["error"] = error,
            ["data"] = new JObject { ["results"] = results, ["rolledBack"] = rolledBack },
            ["_target"] = Stamp(PidA, DocA),
            ["_operation"] = new JObject
            {
                ["operationId"] = request["operation_id"], ["execution"] = "completed", ["complete"] = true,
                ["outcome"] = rolledBack ? "rolled_back" : "committed", ["mutationApplied"] = !rolledBack
            }
        };

        private async Task<(ToolArgumentGuardTests.CallResult Result, FakeTcpHost Host)> RunBatch(
            ToolArgumentGuardTests.Harness rpc, FakeTcpHost hostA, bool continueOnError, JArray results, bool rolledBack,
            string error = null)
        {
            hostA.ResponseOverride = request => request.Value<string>("command") == "batch_execute"
                ? BatchAnswer(request, results, rolledBack, error) : null;
            var arguments = new JObject { ["commands"] = ThreeCommands, ["continueOnError"] = continueOnError };
            var result = await rpc.CallAsync("revit_batch_execute", arguments.ToString(Formatting.None));
            // Never re-sent: exactly one batch request reached the add-in.
            Assert.Single(hostA.Requests, request => request.Value<string>("command") == "batch_execute");
            return (result, hostA);
        }

        private static void AssertKeepsResults(ToolArgumentGuardTests.CallResult result, JArray expected, bool rolledBack)
        {
            Assert.True(JToken.DeepEquals(expected, result.Data["results"]), result.Text);
            Assert.Equal(rolledBack, result.Data.Value<bool>("rolledBack"));
            Assert.Equal(rolledBack ? "rolled_back" : "committed", result.Data["_operation"].Value<string>("outcome"));
            Assert.Equal(PidA, result.Data["_target"].Value<int>("pid"));
        }

        // Q1/A2: default stop at the first failure; the add-in rolled the TransactionGroup back.
        [Theory]
        [InlineData(0, 2)]
        [InlineData(1, 1)]
        public async Task Q1_A2_batch_stopped_at_a_failed_command_and_rolled_back_is_an_error(int failedIndex, int notRun)
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            await ConfirmA(rpc);
            var results = new JArray(Enumerable.Range(0, failedIndex + 1).Select(i => Step(i, i != failedIndex)));

            var (result, _) = await RunBatch(rpc, hostA, continueOnError: false, results, rolledBack: true);

            Assert.True(result.IsError, result.Text);
            Assert.False(result.Data.Value<bool>("success"));
            var name = failedIndex == 0 ? "create_level" : "create_grid";
            Assert.Equal($"BATCH_ROLLED_BACK: command index {failedIndex} ('{name}') failed, so the TransactionGroup was rolled back " +
                $"and no command's changes were kept; {notRun} command(s) did not run. Each command's outcome is in results.",
                result.Data.Value<string>("error"));
            AssertKeepsResults(result, results, rolledBack: true);
        }

        // Q1/A2: with continueOnError the other commands ran and their changes were kept.
        [Fact]
        public async Task Q1_A2_batch_with_a_failed_command_under_continueOnError_is_an_error_and_keeps_every_result()
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            await ConfirmA(rpc);
            var results = new JArray(Step(0, true), Step(1, false), Step(2, true));

            var (result, host) = await RunBatch(rpc, hostA, continueOnError: true, results, rolledBack: false);

            Assert.True(result.IsError, result.Text);
            Assert.False(result.Data.Value<bool>("success"));
            Assert.Equal("BATCH_STEP_FAILED: 1 of 3 command(s) failed, first command index 1 ('create_grid'); " +
                "the changes of the other commands were kept. Each command's outcome is in results.",
                result.Data.Value<string>("error"));
            AssertKeepsResults(result, results, rolledBack: false);
            Assert.True(host.Requests.Single(request => request.Value<string>("command") == "batch_execute")["params"]
                .Value<bool>("continueOnError"));
        }

        // Q1/A2: a failure-policy stop rolls the group back even with continueOnError; the add-in
        // already answers it as a failure, which keeps its own code.
        [Fact]
        public async Task Q1_A2_batch_rolled_back_by_the_failure_policy_stays_an_error_with_its_code_and_results()
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            await ConfirmA(rpc);
            var results = new JArray(Step(0, true), new JObject
            {
                ["index"] = 1, ["ok"] = false, ["error"] = "Failure policy stopped the batch; remaining commands were not run."
            });
            const string policyStop = "REVIT_FAILURE_ROLLED_BACK: Failure policy stopped the batch and its transaction group was rolled back.";

            var (result, _) = await RunBatch(rpc, hostA, continueOnError: true, results, rolledBack: true, error: policyStop);

            Assert.True(result.IsError, result.Text);
            Assert.False(result.Data.Value<bool>("success"));
            Assert.Equal(policyStop, result.Data.Value<string>("error"));
            AssertKeepsResults(result, results, rolledBack: true);
        }

        // The add-in's group rollback left deleted elements deleted: its own code and ids reach the client, not BATCH_ROLLED_BACK.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Batch_whose_rollback_left_elements_deleted_keeps_the_add_ins_error_and_ids(bool continueOnError)
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            await ConfirmA(rpc);
            const string stillDeleted = "MODEL_MAY_HAVE_CHANGED: a command failed and the batch was rolled back, but Revit did not bring back 1 deleted element(s)";
            var results = new JArray(Step(0, true), Step(1, false));
            hostA.ResponseOverride = request =>
            {
                if (request.Value<string>("command") != "batch_execute") return null;
                var answer = BatchAnswer(request, results, rolledBack: false, stillDeleted);
                answer["data"]["still_deleted_count"] = 1;
                answer["data"]["still_deleted_ids"] = new JArray(401);
                answer["_operation"]["outcome"] = "partial";
                answer["_operation"]["complete"] = false;
                return answer;
            };

            var result = await rpc.CallAsync("revit_batch_execute",
                new JObject { ["commands"] = ThreeCommands, ["continueOnError"] = continueOnError }.ToString(Formatting.None));

            Assert.True(result.IsError, result.Text);
            Assert.False(result.Data.Value<bool>("success"));
            Assert.Equal(stillDeleted, result.Data.Value<string>("error"));
            Assert.False(result.Data.Value<bool>("rolledBack"));
            Assert.Equal(new[] { 401 }, result.Data["still_deleted_ids"].Values<int>());
            Assert.Equal("partial", result.Data["_operation"].Value<string>("outcome"));
            Assert.True(JToken.DeepEquals(results, result.Data["results"]), result.Text);
        }

        // Q1/A2: every command succeeded, so the batch is a success. An ok field inside a command's own
        // data is host data, not a batch failure.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Q1_A2_batch_whose_commands_all_succeed_is_not_an_error(bool okFalseInsideData)
        {
            using var hostA = StartConfirmableA();
            await using var rpc = await ToolArgumentGuardTests.Harness.StartAsync(SwitchMcpConfig(), useGateway: true);
            await ConfirmA(rpc);
            var results = new JArray(Step(0, true),
                Step(1, true, okFalseInsideData ? new JObject { ["ok"] = false, ["success"] = false } : null), Step(2, true));

            var (result, _) = await RunBatch(rpc, hostA, continueOnError: false, results, rolledBack: false);

            Assert.False(result.IsError, result.Text);
            Assert.Null(result.Data["success"]);
            Assert.Null(result.Data["error"]);
            AssertKeepsResults(result, results, rolledBack: false);
        }
    }
}
