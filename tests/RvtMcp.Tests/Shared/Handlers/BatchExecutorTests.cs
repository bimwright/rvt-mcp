using System;
using System.Collections.Generic;
using RvtMcp.Plugin.Handlers;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    public class BatchExecutorTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void Policy_stop_rolls_back_prior_commands_even_when_current_handler_reports_success(
            bool continueOnError, bool throws)
        {
            var stopped = false;
            var invoked = new List<string>();
            var outcome = BatchExecutor.Run(Cmds(("first", null), ("failure", null), ("must_not_run", null)),
                continueOnError, (name, _) =>
                {
                    invoked.Add(name);
                    if (name == "failure")
                    {
                        stopped = true;
                        if (throws) throw new InvalidOperationException("Policy cancelled transaction");
                    }
                    return BatchExecutor.InvokeResult.Ok(new { created = true });
                }, isPolicyStopped: () => stopped);

            Assert.Equal(new[] { "first", "failure" }, invoked);
            Assert.True(outcome.PolicyStopped);
            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(continueOnError));
            Assert.False(JObject.FromObject(outcome.Results[1]).Value<bool>("ok"));
        }

        [Fact]
        public void Batch_cannot_open_another_model_outside_its_confirmed_document()
        {
            var invoked = false;
            var outcome = BatchExecutor.Run(Cmds(("open_model", new { path = "other.rvt" })), true, (_, __) =>
            {
                invoked = true;
                return BatchExecutor.InvokeResult.Ok(null);
            });

            Assert.False(invoked);
            Assert.True(outcome.AnyFailed);
            Assert.Contains("open_model", Newtonsoft.Json.JsonConvert.SerializeObject(outcome.Results));
        }

        [Theory]
        [InlineData("save_sync", false)]
        [InlineData("SAVE_SYNC", true)]
        [InlineData("save_checkpoint", false)]
        [InlineData("SAVE_CHECKPOINT", true)]
        [InlineData("manage_checkpoints", false)]
        [InlineData("MANAGE_CHECKPOINTS", true)]
        public void Document_file_commands_are_never_dispatched_in_batch(string command, bool continueOnError)
        {
            var invoked = false;
            var outcome = BatchExecutor.Run(Cmds((command, null)), continueOnError, (_, __) =>
            {
                invoked = true;
                return BatchExecutor.InvokeResult.Ok(null);
            });
            Assert.False(invoked);
            Assert.True(outcome.AnyFailed);
            Assert.Contains("cannot be invoked through batch_execute", Newtonsoft.Json.JsonConvert.SerializeObject(outcome.Results));
        }

        [Fact]
        public void Policy_stop_before_first_command_prevents_dispatch()
        {
            var invoked = false;
            var outcome = BatchExecutor.Run(Cmds(("must_not_run", null)), true, (_, __) =>
            {
                invoked = true;
                return BatchExecutor.InvokeResult.Ok(null);
            }, isPolicyStopped: () => true);

            Assert.False(invoked);
            Assert.True(outcome.ShouldRollBack(true));
        }

        [Fact]
        public void Ordinary_command_failure_can_continue_without_becoming_a_policy_stop()
        {
            var invoked = new List<string>();
            var outcome = BatchExecutor.Run(Cmds(("ordinary_failure", null), ("next", null)), true, (name, _) =>
            {
                invoked.Add(name);
                return name == "ordinary_failure" ? BatchExecutor.InvokeResult.Fail("invalid argument")
                    : BatchExecutor.InvokeResult.Ok(null);
            }, isPolicyStopped: () => false);

            Assert.Equal(2, invoked.Count);
            Assert.True(outcome.AnyFailed);
            Assert.False(outcome.PolicyStopped);
            Assert.False(outcome.ShouldRollBack(true));
            Assert.True(outcome.ShouldRollBack(false));
        }

        // FC-B-04 (b): each step's result, including why a failed step failed.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Failed_command_keeps_its_data_in_the_step_result(bool continueOnError)
        {
            var outcome = BatchExecutor.Run(Cmds(("create_dimensions", null)), continueOnError, (name, _) =>
                BatchExecutor.InvokeResult.Fail("Fewer than two valid references were successfully resolved. See failed_references.",
                    new JObject { ["created"] = false, ["failed_references"] = new JArray(new JObject { ["element_id"] = 999, ["error"] = "Element not found." }) }));

            var step = JArray.FromObject(outcome.Results)[0];
            Assert.False(step.Value<bool>("ok"));
            Assert.Equal(999, step["data"]!["failed_references"]![0]!.Value<long>("element_id"));
            Assert.Equal(!continueOnError, outcome.ShouldRollBack(continueOnError));
        }

        [Fact]
        public void Failed_command_without_data_keeps_the_old_step_shape()
        {
            var outcome = BatchExecutor.Run(Cmds(("bad", null)), false, (name, _) => BatchExecutor.InvokeResult.Fail("invalid argument"));
            Assert.Null(JArray.FromObject(outcome.Results)[0]["data"]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Send_code_cannot_bypass_its_own_MCP_switch_through_a_batch(bool continueOnError)
        {
            var invoked = false;
            var outcome = BatchExecutor.Run(new JArray(new JObject
            {
                ["command"] = "send_code_to_revit", ["params"] = new JObject { ["code"] = "return 1;" }
            }), continueOnError, (name, parameters) =>
            {
                invoked = true;
                return BatchExecutor.InvokeResult.Ok(new { });
            });
            Assert.False(invoked);
            Assert.True(outcome.AnyFailed);
            Assert.Contains("call send_code_to_revit directly", Newtonsoft.Json.JsonConvert.SerializeObject(outcome.Results));
        }

        [Theory]
        [InlineData(false, "report_task_result")]
        [InlineData(true, "REPORT_TASK_RESULT")]
        public void Report_task_result_must_run_outside_batch(bool continueOnError, string command)
        {
            var invoked = false;
            var commands = new JArray(new JObject { ["command"] = command, ["params"] = new JObject() });

            var outcome = BatchExecutor.Run(commands, continueOnError, (name, parameters) =>
            {
                invoked = true;
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.False(invoked);
            Assert.True(outcome.AnyFailed);
            Assert.Contains("call report_task_result directly", Newtonsoft.Json.JsonConvert.SerializeObject(outcome.Results));
        }

        // Scripted dispatcher: dict of commandName → (params → InvokeResult)
        private static Func<string, string, BatchExecutor.InvokeResult> Dispatch(
            Dictionary<string, Func<string, BatchExecutor.InvokeResult>> scripts) =>
            (name, pj) => scripts.TryGetValue(name, out var f)
                ? f(pj)
                : BatchExecutor.InvokeResult.Unknown();

        private static JArray Cmds(params (string name, object prms)[] cmds)
        {
            var arr = new JArray();
            foreach (var (name, prms) in cmds)
            {
                arr.Add(new JObject
                {
                    ["command"] = name,
                    ["params"] = prms == null ? null : JToken.FromObject(prms),
                });
            }
            return arr;
        }

        // --- P3-007 required cases -----------------------------------------

        [Fact]
        public void Run_ThreeCommandsAllSucceed_AssimilatePath()
        {
            // Happy path: 3/3 succeed → AnyFailed=false → caller calls Assimilate
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["create_level"] = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 1 }),
                ["create_grid"]  = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 2 }),
            });

            var cmds = Cmds(
                ("create_level", new { elevation = 3000 }),
                ("create_level", new { elevation = 6000 }),
                ("create_grid",  new { startX = 0, startY = 0, endX = 5000, endY = 0 }));

            var outcome = BatchExecutor.Run(cmds, continueOnError: false, dispatch);

            Assert.False(outcome.AnyFailed);
            Assert.Equal(3, outcome.Results.Count);
        }

        [Fact]
        public void Run_MiddleCommandFails_StopsAndFlags_ForRollback()
        {
            // Middle fails + continueOnError=false → stops at index 1, outcome.AnyFailed = true.
            // Caller interprets AnyFailed && !continueOnError → RollBack the TransactionGroup.
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["create_level"] = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 1 }),
                ["bad_command"]  = _ => BatchExecutor.InvokeResult.Fail("intentional failure"),
                ["create_grid"]  = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 3 }),
            });

            var cmds = Cmds(
                ("create_level", null),
                ("bad_command",  null),
                ("create_grid",  null));

            var outcome = BatchExecutor.Run(cmds, continueOnError: false, dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.Equal(2, outcome.Results.Count); // third command not attempted
        }

        [Fact]
        public void Run_ContinueOnErrorTrue_AllCommandsAttempted()
        {
            // continueOnError=true: every sub-command runs, per-command ok/error recorded.
            // Caller sees AnyFailed=true but continueOnError → Assimilate (keep what succeeded).
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["create_level"] = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 1 }),
                ["bad_command"]  = _ => BatchExecutor.InvokeResult.Fail("intentional failure"),
                ["create_grid"]  = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 3 }),
            });

            var cmds = Cmds(
                ("create_level", null),
                ("bad_command",  null),
                ("create_grid",  null));

            var outcome = BatchExecutor.Run(cmds, continueOnError: true, dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.Equal(3, outcome.Results.Count);
        }

        [Fact]
        public void Run_MoreThanMaxCommands_FailsBeforeInvoke()
        {
            var invoked = 0;
            var cmds = new JArray();
            for (var i = 0; i < 21; i++)
                cmds.Add(new JObject { ["command"] = "create_grid", ["params"] = new JObject() });

            var outcome = BatchExecutor.Run(cmds, continueOnError: false, (_, __) =>
            {
                invoked++;
                return BatchExecutor.InvokeResult.Ok(new { elementId = 1 });
            });

            Assert.Equal(0, invoked);
            Assert.True(outcome.AnyFailed);
            Assert.Single(outcome.Results);
            var row = JObject.FromObject(outcome.Results[0]);
            Assert.False(row.Value<bool>("ok"));
            Assert.Contains("20", row.Value<string>("error"));
        }

        [Fact]
        public void Run_SuccessPayloadWithFailedCount_StopsAndFlags_ForRollback()
        {
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["set_element_parameter_values"] = _ => BatchExecutor.InvokeResult.Ok(new { updatedCount = 1, failedCount = 1 }),
                ["create_grid"] = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 3 }),
            });

            var cmds = Cmds(
                ("set_element_parameter_values", null),
                ("create_grid", null));

            var outcome = BatchExecutor.Run(cmds, continueOnError: false, dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.Single(outcome.Results);
            var result = JObject.FromObject(outcome.Results[0]);
            Assert.False(result.Value<bool>("ok"));
            Assert.Equal(1, result["data"]?.Value<int>("failedCount"));
            Assert.Contains("partial failure", result.Value<string>("error"));
        }

        // FC-B-04 (#45): the response shape tag_elements now returns for a partial failure (a failed array plus
        // failedCount) stops the batch for rollback. The handler's own output is checked live, not here.
        [Fact]
        public void Run_TagElementsResponseShapeWithFailedCount_StopsForRollback()
        {
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["create_level"] = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 10 }),
                ["tag_elements"] = _ => BatchExecutor.InvokeResult.Ok(new JObject
                {
                    ["tagged"] = true,
                    ["created"] = 1,
                    ["failed"] = new JArray(new JObject { ["element_id"] = 7, ["error"] = "Element is not visible in target view." }),
                    ["failedCount"] = 1
                }),
            });

            var outcome = BatchExecutor.Run(Cmds(("create_level", null), ("tag_elements", null)), continueOnError: false, dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.Equal(2, outcome.Results.Count);
            var second = JObject.FromObject(outcome.Results[1]);
            Assert.False(second.Value<bool>("ok"));
            Assert.Contains("1 partial failure", second.Value<string>("error"));
        }

        [Fact]
        public void Run_SuccessPayloadWithFailedCount_ContinueOnErrorTrue_AttemptsRemaining()
        {
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["set_type_parameter_values"] = _ => BatchExecutor.InvokeResult.Ok(new JObject
                {
                    ["updatedCount"] = 1,
                    ["failedCount"] = 2
                }),
                ["create_grid"] = _ => BatchExecutor.InvokeResult.Ok(new { elementId = 3 }),
            });

            var cmds = Cmds(
                ("set_type_parameter_values", null),
                ("create_grid", null));

            var outcome = BatchExecutor.Run(cmds, continueOnError: true, dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.Equal(2, outcome.Results.Count);
            Assert.False(JObject.FromObject(outcome.Results[0]).Value<bool>("ok"));
            Assert.True(JObject.FromObject(outcome.Results[1]).Value<bool>("ok"));
        }

        // --- Edge / guard cases --------------------------------------------

        [Fact]
        public void Run_MissingCommandField_FailsThatIndex()
        {
            var cmds = new JArray
            {
                new JObject { ["params"] = new JObject() }, // no 'command' key
            };

            var outcome = BatchExecutor.Run(cmds, continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(null));

            Assert.True(outcome.AnyFailed);
            Assert.Single(outcome.Results);
        }

        [Fact]
        public void Run_UnknownCommand_FailsThatIndex()
        {
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>());
            var cmds = Cmds(("never_registered", null));

            var outcome = BatchExecutor.Run(cmds, continueOnError: false, dispatch);

            Assert.True(outcome.AnyFailed);
        }

        [Fact]
        public void Run_NestedBatchExecute_Rejected()
        {
            var cmds = Cmds(("batch_execute", new { commands = new object[0] }));

            var outcome = BatchExecutor.Run(cmds, continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(null));

            Assert.True(outcome.AnyFailed);
        }

        [Fact]
        public void Run_BakedCommandName_RejectedBeforeInvoke()
        {
            var invoked = false;
            var cmds = Cmds(("custom_baked_command", new { value = 1 }));

            var outcome = BatchExecutor.Run(
                cmds,
                continueOnError: false,
                (_, __) =>
                {
                    invoked = true;
                    return BatchExecutor.InvokeResult.Ok(null);
                },
                isBakedCommand: name => name == "custom_baked_command");

            Assert.True(outcome.AnyFailed);
            Assert.False(invoked);
            var result = JObject.FromObject(outcome.Results[0]);
            Assert.Equal("Baked tool 'custom_baked_command' cannot be run through batch_execute. Use run_baked_tool instead.", result.Value<string>("error"));
        }

        [Fact]
        public void Run_RunBakedToolCommand_RejectedBeforeInvoke()
        {
            var invoked = false;
            var cmds = Cmds(("run_baked_tool", new { name = "custom_baked_command", @params = new { value = 1 } }));

            var outcome = BatchExecutor.Run(
                cmds,
                continueOnError: false,
                (_, __) =>
                {
                    invoked = true;
                    return BatchExecutor.InvokeResult.Ok(null);
                });

            Assert.True(outcome.AnyFailed);
            Assert.False(invoked);
            var result = JObject.FromObject(outcome.Results[0]);
            Assert.Equal("run_baked_tool cannot be invoked through batch_execute; call run_baked_tool directly.", result.Value<string>("error"));
        }

        [Fact]
        public void Run_HandlerThrows_CapturedAsFailure()
        {
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["boom"] = _ => throw new InvalidOperationException("kaboom"),
            });

            var cmds = Cmds(("boom", null));

            var outcome = BatchExecutor.Run(cmds, continueOnError: false, dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.Single(outcome.Results);
        }

        [Fact]
        public void Run_NullCommandsArray_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                BatchExecutor.Run(null, false, (_, __) => BatchExecutor.InvokeResult.Ok(null)));
        }

        [Fact]
        public void Run_NullInvoke_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                BatchExecutor.Run(new JArray(), false, null));
        }

        // --- RO-FIX-04: normalized partial-failure detection ----------------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Run_DeleteElementIntegerFailed_TriggersPartialFailureAndRespectsContinueOnError(bool continueOnError)
        {
            var invoked = new List<string>();
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["delete_element"] = _ =>
                {
                    invoked.Add("delete_element");
                    return BatchExecutor.InvokeResult.Ok(new
                    {
                        deleted = 1,
                        failed = 1,
                        deletedIds = new long[] { 100 },
                        failedIds = new long[] { 999 }
                    });
                },
                ["create_grid"] = _ =>
                {
                    invoked.Add("create_grid");
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                },
            });

            var outcome = BatchExecutor.Run(
                Cmds(("delete_element", null), ("create_grid", null)),
                continueOnError,
                dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.Equal(!continueOnError, outcome.ShouldRollBack(continueOnError));
            Assert.Equal(continueOnError ? 2 : 1, invoked.Count);
            Assert.Equal(continueOnError ? 2 : 1, outcome.Results.Count);

            var first = JObject.FromObject(outcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains("1 partial failure(s)", first.Value<string>("error"));
            Assert.Equal(1, first["data"]?.Value<int>("failed"));
            if (continueOnError)
                Assert.True(JObject.FromObject(outcome.Results[1]).Value<bool>("ok"));
        }

        [Fact]
        public void Run_PurgeUnusedIntegerFailed_StopsForRollback()
        {
            var invoked = 0;
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["purge_unused"] = _ =>
                {
                    invoked++;
                    return BatchExecutor.InvokeResult.Ok(new { purged = 3, failed = 2 });
                },
                ["create_grid"] = _ =>
                {
                    invoked++;
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                },
            });

            var outcome = BatchExecutor.Run(
                Cmds(("purge_unused", null), ("create_grid", null)),
                continueOnError: false,
                dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            Assert.Equal(1, invoked);
            var first = JObject.FromObject(outcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains("2 partial failure(s)", first.Value<string>("error"));
        }

        [Fact]
        public void Run_TagAllAreasSnakeCaseFailedCount_StopsForRollback()
        {
            var invoked = 0;
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                ["tag_all_areas"] = _ =>
                {
                    invoked++;
                    return BatchExecutor.InvokeResult.Ok(new { tagged = 4, failed_count = 1 });
                },
                ["create_grid"] = _ =>
                {
                    invoked++;
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                },
            });

            var outcome = BatchExecutor.Run(
                Cmds(("tag_all_areas", null), ("create_grid", null)),
                continueOnError: false,
                dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            Assert.Equal(1, invoked);
            var first = JObject.FromObject(outcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains("1 partial failure(s)", first.Value<string>("error"));
        }

        [Theory]
        [InlineData("set_element_phase")]
        [InlineData("override_element_graphics")]
        [InlineData("clear_element_overrides")]
        [InlineData("set_system_classification")]
        [InlineData("set_category_visibility")]
        [InlineData("apply_keynote_to_element")]
        [InlineData("wipe_empty_tags")]
        [InlineData("batch_export_sheets")]
        [InlineData("export_pdf")]
        public void Run_ArrayBasedFailedPayloads_StopForRollback(string commandName)
        {
            var invoked = new List<string>();
            var dispatch = Dispatch(new Dictionary<string, Func<string, BatchExecutor.InvokeResult>>
            {
                [commandName] = _ =>
                {
                    invoked.Add(commandName);
                    return BatchExecutor.InvokeResult.Ok(new JObject
                    {
                        ["updated"] = 1,
                        ["failed"] = new JArray(
                            new JObject { ["element_id"] = 101, ["error"] = "Element not found." },
                            new JObject { ["element_id"] = 102, ["error"] = "Read-only." })
                    });
                },
                ["create_grid"] = _ =>
                {
                    invoked.Add("create_grid");
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                },
            });

            var outcome = BatchExecutor.Run(
                Cmds((commandName, null), ("create_grid", null)),
                continueOnError: false,
                dispatch);

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            Assert.Equal(new[] { commandName }, invoked);
            var first = JObject.FromObject(outcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains("2 partial failure(s)", first.Value<string>("error"));
        }

        [Fact]
        public void Run_NormalizedPartialFailurePrecedence_ChecksFailedCountThenSnakeThenFailed()
        {
            // When failedCount > 0, it takes precedence over failed array length.
            var outcome1 = BatchExecutor.Run(
                Cmds(("cmd1", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(new JObject
                {
                    ["failedCount"] = 3,
                    ["failed_count"] = 2,
                    ["failed"] = new JArray(new JObject { ["id"] = 1 })
                }));
            Assert.True(outcome1.AnyFailed);
            Assert.Contains("3 partial failure(s)", JObject.FromObject(outcome1.Results[0]).Value<string>("error"));

            // When failedCount == 0, fall through to failed_count / non-empty failed array.
            var outcome2 = BatchExecutor.Run(
                Cmds(("cmd2", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(new JObject
                {
                    ["failedCount"] = 0,
                    ["failed"] = new JArray(new JObject { ["id"] = 1 }, new JObject { ["id"] = 2 })
                }));
            Assert.True(outcome2.AnyFailed);
            Assert.Contains("2 partial failure(s)", JObject.FromObject(outcome2.Results[0]).Value<string>("error"));
        }

        public static IEnumerable<object[]> CleanPayloads()
        {
            yield return new object[] { new JObject { ["deleted"] = 2, ["failed"] = 0 } };
            yield return new object[] { new JObject { ["tagged"] = 3, ["failed_count"] = 0 } };
            yield return new object[] { new JObject { ["updated"] = 1, ["failedCount"] = 0 } };
            yield return new object[] { new JObject { ["updated"] = 1, ["failed"] = new JArray() } };
            yield return new object[] { new JObject { ["updated"] = 1, ["failed"] = JValue.CreateNull() } };
            yield return new object[] { new JObject { ["updated"] = 1, ["failed"] = false } };
            yield return new object[] { new JObject { ["updated"] = 1, ["failed"] = "none" } };
            yield return new object[] { new JObject { ["updated"] = 1, ["failed"] = new JObject() } };
            yield return new object[] { new JObject { ["updated"] = 1, ["failed"] = -1 } };
            yield return new object[] { new JArray(1, 2, 3) };
            yield return new object[] { new JValue("ok") };
            yield return new object[] { null };
        }

        [Theory]
        [MemberData(nameof(CleanPayloads))]
        public void Run_CleanPayloads_DoNotTriggerPartialFailure(object payload)
        {
            var outcome = BatchExecutor.Run(
                Cmds(("clean_cmd", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(payload));

            Assert.False(outcome.AnyFailed);
            Assert.False(outcome.ShouldRollBack(false));
            Assert.Single(outcome.Results);
            Assert.True(JObject.FromObject(outcome.Results[0]).Value<bool>("ok"));
        }

        [Theory]
        [InlineData("analyze_geometry_complexity")]
        [InlineData("get_element_bounding_box")]
        public void Run_ReadOnlyQueryWithNonEmptyFailedArray_DoesNotFailBatch_AndFeedsDownstreamStepBinding(string readOnlyCommand)
        {
            JObject capturedDownstream = null;
            var commands = JArray.Parse($@"[
                {{""command"":""{readOnlyCommand}"",""params"":{{""elementIds"":[100,999]}}}},
                {{""command"":""move_elements"",""params"":{{""elementIds"":[""$step[0].results[0].element_id""],""dx_mm"":100,""dy_mm"":0,""dz_mm"":0}}}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == readOnlyCommand)
                {
                    return BatchExecutor.InvokeResult.Ok(new JObject
                    {
                        ["results"] = new JArray(new JObject { ["element_id"] = 100L }),
                        ["failed"] = new JArray(new JObject { ["element_id"] = 999L, ["error"] = "Element not found." })
                    });
                }

                capturedDownstream = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { moved = 1 });
            });

            Assert.False(outcome.AnyFailed);
            Assert.False(outcome.ShouldRollBack(false));
            Assert.Equal(2, outcome.Results.Count);
            Assert.True(JObject.FromObject(outcome.Results[0]).Value<bool>("ok"));
            Assert.True(JObject.FromObject(outcome.Results[1]).Value<bool>("ok"));
            Assert.NotNull(capturedDownstream);
            Assert.Equal(100L, capturedDownstream["elementIds"]![0]!.Value<long>());
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void Run_SetSystemClassification_DryReportExemptFromPartialFailure_WriteBranchTriggersRollback(bool dryReport, bool expectFailure)
        {
            var invoked = new List<string>();
            var outcome = BatchExecutor.Run(
                Cmds(("set_system_classification", null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) =>
                {
                    invoked.Add(cmd);
                    if (cmd == "set_system_classification")
                    {
                        return BatchExecutor.InvokeResult.Ok(new JObject
                        {
                            ["dry_report"] = dryReport,
                            ["added"] = new JArray(),
                            ["failed"] = new JArray(new JObject { ["element_id"] = "999", ["error"] = "Element is not assigned to any MEP system." })
                        });
                    }
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                });

            Assert.Equal(expectFailure, outcome.AnyFailed);
            Assert.Equal(expectFailure, outcome.ShouldRollBack(false));
            Assert.Equal(expectFailure ? 1 : 2, invoked.Count);
        }

        [Fact]
        public void Run_AlignViewportsRealPayload_FailedViewportsTriggersRollback_EmptyPasses()
        {
            var invoked = new List<string>();
            var partialOutcome = BatchExecutor.Run(
                Cmds(("align_viewports", null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) =>
                {
                    invoked.Add(cmd);
                    if (cmd == "align_viewports")
                    {
                        return BatchExecutor.InvokeResult.Ok(new JObject
                        {
                            ["dry_run"] = false,
                            ["applied"] = false,
                            ["status"] = "partially_applied",
                            ["moved_count"] = 1,
                            ["planned_move_count"] = 3,
                            ["failed_viewports"] = new JArray(
                                new JObject { ["viewport_id"] = 201L, ["position_error_mm"] = 12.5 },
                                new JObject { ["viewport_id"] = 202L, ["position_error_mm"] = 8.0 })
                        });
                    }
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                });

            Assert.True(partialOutcome.AnyFailed);
            Assert.True(partialOutcome.ShouldRollBack(false));
            Assert.Equal(new[] { "align_viewports" }, invoked);
            var first = JObject.FromObject(partialOutcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains("2 partial failure(s)", first.Value<string>("error"));

            var cleanOutcome = BatchExecutor.Run(
                Cmds(("align_viewports", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(new JObject
                {
                    ["dry_run"] = false,
                    ["applied"] = true,
                    ["status"] = "applied",
                    ["failed_viewports"] = new JArray()
                }));

            Assert.False(cleanOutcome.AnyFailed);
            Assert.True(JObject.FromObject(cleanOutcome.Results[0]).Value<bool>("ok"));
        }

        [Fact]
        public void Run_ReplaceFamilyTypeRealPayload_FailedCountTriggersRollback()
        {
            var invoked = new List<string>();
            var outcome = BatchExecutor.Run(
                Cmds(("replace_family_type", null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) =>
                {
                    invoked.Add(cmd);
                    if (cmd == "replace_family_type")
                    {
                        return BatchExecutor.InvokeResult.Ok(new JObject
                        {
                            ["replaced"] = true,
                            ["from_type_id"] = "10",
                            ["to_type_id"] = "20",
                            ["instance_count"] = 2,
                            ["successfully_changed"] = 1,
                            ["failedCount"] = 1,
                            ["errors"] = new JArray(new JObject
                            {
                                ["instance_id"] = "301",
                                ["error"] = "Target type is not valid for this instance (host-incompatible)."
                            }),
                            ["dry_run"] = false,
                            ["scope"] = "model"
                        });
                    }
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                });

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            Assert.Equal(new[] { "replace_family_type" }, invoked);
            var first = JObject.FromObject(outcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains("1 partial failure(s)", first.Value<string>("error"));
        }

        [Fact]
        public void Run_HugeBigIntegerFailedCount_ClampsPositiveToIntMax_AndIgnoresNegative()
        {
            var hugePos = BatchExecutor.Run(
                Cmds(("mutate_cmd", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(JObject.Parse("{\"failedCount\":99999999999999999999999999}")));

            Assert.True(hugePos.AnyFailed);
            Assert.Contains(int.MaxValue.ToString(), JObject.FromObject(hugePos.Results[0]).Value<string>("error"));

            var hugeNeg = BatchExecutor.Run(
                Cmds(("mutate_cmd", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(JObject.Parse("{\"failedCount\":-99999999999999999999999999}")));

            Assert.False(hugeNeg.AnyFailed);

            var boxedEnum = BatchExecutor.Run(
                Cmds(("mutate_cmd", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(new JObject { ["failedCount"] = new JValue(DayOfWeek.Sunday) }));

            Assert.False(boxedEnum.AnyFailed);
        }

        // --- F-01: normalized workflow envelope & outcome classification -----

        private static JObject MakeWorkflowEnvelope(
            string workflow,
            bool dryRun,
            string status,
            string stepError = null,
            string rollbackReason = null)
        {
            var steps = new JArray
            {
                new JObject
                {
                    ["name"] = "Validate",
                    ["tool"] = workflow,
                    ["status"] = "succeeded",
                    ["inputs_summary"] = "validate inputs",
                    ["result"] = new JObject { ["ok"] = true },
                    ["error"] = JValue.CreateNull()
                },
                new JObject
                {
                    ["name"] = "Execute",
                    ["tool"] = workflow,
                    ["status"] = status == "succeeded" ? "succeeded" : "failed",
                    ["inputs_summary"] = "execute workflow step",
                    ["result"] = JValue.CreateNull(),
                    ["error"] = stepError == null ? JValue.CreateNull() : new JValue(stepError)
                }
            };

            return new JObject
            {
                ["workflow"] = workflow,
                ["dry_run"] = dryRun,
                ["status"] = status,
                ["steps"] = steps,
                ["created_ids"] = new JArray(),
                ["modified_ids"] = new JArray(),
                ["warnings"] = new JArray(),
                ["rollback"] = new JObject
                {
                    ["strategy"] = "TransactionGroup",
                    ["rolled_back"] = status == "failed",
                    ["reason"] = rollbackReason ?? string.Empty
                }
            };
        }

        public static IEnumerable<object[]> MutatingWorkflowFailureCases()
        {
            var workflows = new[]
            {
                "workflow_sheet_set",
                "workflow_room_documentation",
                "workflow_clash_review",
                "workflow_data_roundtrip",
                "workflow_naming_normalization",
                "workflow_takeoff_report",
                "workflow_view_cleanup"
            };

            foreach (var workflow in workflows)
            {
                foreach (var status in new[] { "partial", "failed" })
                {
                    foreach (var continueOnError in new[] { false, true })
                        yield return new object[] { workflow, status, continueOnError };
                }
            }
        }

        [Theory]
        [MemberData(nameof(MutatingWorkflowFailureCases))]
        public void Run_MutatingWorkflowEnvelopePartialOrFailed_FailsStep_PreservesData_AndRespectsContinueOnError(
            string workflow,
            string status,
            bool continueOnError)
        {
            var invoked = new List<string>();
            var envelope = MakeWorkflowEnvelope(
                workflow,
                dryRun: false,
                status: status,
                stepError: "Element 42 could not be updated.",
                rollbackReason: "Workflow step error.");

            var outcome = BatchExecutor.Run(
                Cmds((workflow, null), ("create_grid", null)),
                continueOnError,
                (cmd, _) =>
                {
                    invoked.Add(cmd);
                    return cmd == workflow
                        ? BatchExecutor.InvokeResult.Ok(envelope)
                        : BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                });

            Assert.True(outcome.AnyFailed);
            Assert.Equal(!continueOnError, outcome.ShouldRollBack(continueOnError));
            Assert.Equal(continueOnError ? 2 : 1, invoked.Count);
            Assert.Equal(continueOnError ? 2 : 1, outcome.Results.Count);

            var first = JObject.FromObject(outcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains(workflow, first.Value<string>("error"));
            Assert.Contains(status, first.Value<string>("error"));
            Assert.Contains("Element 42 could not be updated.", first.Value<string>("error"));
            Assert.Equal(status, first["data"]?.Value<string>("status"));
            Assert.Equal(workflow, first["data"]?.Value<string>("workflow"));

            if (continueOnError)
                Assert.True(JObject.FromObject(outcome.Results[1]).Value<bool>("ok"));
        }

        [Theory]
        [InlineData("workflow_sheet_set")]
        [InlineData("workflow_naming_normalization")]
        public void Run_WorkflowDryRunPartial_DoesNotFailOrRollBack(string workflow)
        {
            var invoked = new List<string>();
            var envelope = MakeWorkflowEnvelope(
                workflow,
                dryRun: true,
                status: "partial",
                stepError: null,
                rollbackReason: "Dry-run; no write operations attempted.");

            var kind = BatchExecutor.AssessSuccessPayload(workflow, envelope, out var assessedError);
            Assert.Equal(BatchExecutor.BatchPayloadKind.DiagnosticOrReadOnly, kind);
            Assert.Null(assessedError);

            var outcome = BatchExecutor.Run(
                Cmds((workflow, null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) =>
                {
                    invoked.Add(cmd);
                    return cmd == workflow
                        ? BatchExecutor.InvokeResult.Ok(envelope)
                        : BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                });

            Assert.False(outcome.AnyFailed);
            Assert.False(outcome.ShouldRollBack(false));
            Assert.Equal(new[] { workflow, "create_grid" }, invoked);
            Assert.True(JObject.FromObject(outcome.Results[0]).Value<bool>("ok"));
            Assert.True(JObject.FromObject(outcome.Results[1]).Value<bool>("ok"));
        }

        [Theory]
        [InlineData("workflow_clash_review", "Read-only clash detection failed.")]
        [InlineData("workflow_data_roundtrip", "Import file validation failed.")]
        public void Run_WorkflowDryRunFailed_StillFailsAndRollsBack(string workflow, string rollbackReason)
        {
            var invoked = new List<string>();
            var envelope = MakeWorkflowEnvelope(
                workflow,
                dryRun: true,
                status: "failed",
                stepError: null,
                rollbackReason: rollbackReason);

            var kind = BatchExecutor.AssessSuccessPayload(workflow, envelope, out var assessedError);
            Assert.Equal(BatchExecutor.BatchPayloadKind.Failed, kind);
            Assert.Contains(rollbackReason, assessedError);

            var outcome = BatchExecutor.Run(
                Cmds((workflow, null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) =>
                {
                    invoked.Add(cmd);
                    return cmd == workflow
                        ? BatchExecutor.InvokeResult.Ok(envelope)
                        : BatchExecutor.InvokeResult.Ok(new { elementId = 3 });
                });

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            Assert.Equal(new[] { workflow }, invoked);
            var first = JObject.FromObject(outcome.Results[0]);
            Assert.False(first.Value<bool>("ok"));
            Assert.Contains(rollbackReason, first.Value<string>("error"));
        }

        [Theory]
        [InlineData("succeeded")]
        [InlineData("partial")]
        [InlineData("failed")]
        public void Run_WorkflowModelAuditReadOnly_NeverFailsOnWorkflowStatus(string status)
        {
            var envelope = MakeWorkflowEnvelope("workflow_model_audit", dryRun: false, status: status);

            var kind = BatchExecutor.AssessSuccessPayload("workflow_model_audit", envelope, out var assessedError);
            Assert.Equal(BatchExecutor.BatchPayloadKind.DiagnosticOrReadOnly, kind);
            Assert.Null(assessedError);

            var outcome = BatchExecutor.Run(
                Cmds(("workflow_model_audit", null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) => cmd == "workflow_model_audit"
                    ? BatchExecutor.InvokeResult.Ok(envelope)
                    : BatchExecutor.InvokeResult.Ok(new { elementId = 3 }));

            Assert.False(outcome.AnyFailed);
            Assert.False(outcome.ShouldRollBack(false));
            Assert.Equal(2, outcome.Results.Count);
        }

        [Fact]
        public void Run_WorkflowModelAuditReadOnly_StillFailsOnExplicitPayloadFailure()
        {
            var explicitSuccessFalse = new JObject { ["success"] = false, ["message"] = "Audit aborted." };
            Assert.Equal(BatchExecutor.BatchPayloadKind.Failed,
                BatchExecutor.AssessSuccessPayload("workflow_model_audit", explicitSuccessFalse, out var err1));
            Assert.Equal("Audit aborted.", err1);

            var explicitError = new JObject { ["error"] = "Document not ready." };
            var outcome = BatchExecutor.Run(
                Cmds(("workflow_model_audit", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(explicitError));

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            Assert.Equal("Document not ready.", JObject.FromObject(outcome.Results[0]).Value<string>("error"));
        }

        [Theory]
        [InlineData("partial")]
        [InlineData("failed")]
        public void Run_NonWorkflowCommandWithStatusField_DoesNotTriggerWorkflowRule(string status)
        {
            var payload = new JObject
            {
                ["status"] = status,
                ["updated"] = 1
            };

            var kind = BatchExecutor.AssessSuccessPayload("set_project_info", payload, out var assessedError);
            Assert.Equal(BatchExecutor.BatchPayloadKind.Succeeded, kind);
            Assert.Null(assessedError);

            var outcome = BatchExecutor.Run(
                Cmds(("set_project_info", null)),
                continueOnError: false,
                (_, __) => BatchExecutor.InvokeResult.Ok(payload));

            Assert.False(outcome.AnyFailed);
            Assert.False(outcome.ShouldRollBack(false));
            Assert.True(JObject.FromObject(outcome.Results[0]).Value<bool>("ok"));
        }

        [Fact]
        public void Run_WorkflowRoomDocumentationPartialWithCommittedRollback_ReportsWarningNotCommittedReason()
        {
            var envelopeWithWarning = new JObject
            {
                ["workflow"] = "workflow_room_documentation",
                ["dry_run"] = false,
                ["status"] = "partial",
                ["steps"] = new JArray
                {
                    new JObject
                    {
                        ["name"] = "DocumentRooms",
                        ["tool"] = "workflow_room_documentation",
                        ["status"] = "partial",
                        ["error"] = JValue.CreateNull()
                    }
                },
                ["warnings"] = new JArray("Room 101: elevation marker skipped."),
                ["rollback"] = new JObject
                {
                    ["strategy"] = "TransactionGroup",
                    ["rolled_back"] = false,
                    ["reason"] = "Room documentation transaction group committed."
                }
            };

            var outcome = BatchExecutor.Run(
                Cmds(("workflow_room_documentation", null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) => cmd == "workflow_room_documentation"
                    ? BatchExecutor.InvokeResult.Ok(envelopeWithWarning)
                    : BatchExecutor.InvokeResult.Ok(new { elementId = 3 }));

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            var err = JObject.FromObject(outcome.Results[0]).Value<string>("error");
            Assert.Contains("Room 101: elevation marker skipped.", err);
            Assert.DoesNotContain("committed", err, StringComparison.OrdinalIgnoreCase);

            // Without warnings and with rolled_back=false, omit the committed rollback reason cleanly.
            var envelopeNoWarnings = (JObject)envelopeWithWarning.DeepClone();
            envelopeNoWarnings["warnings"] = new JArray();
            var kind = BatchExecutor.AssessSuccessPayload("workflow_room_documentation", envelopeNoWarnings, out var noWarnErr);
            Assert.Equal(BatchExecutor.BatchPayloadKind.PartiallySucceeded, kind);
            Assert.Equal("Workflow 'workflow_room_documentation' completed with partial failures (status 'partial').", noWarnErr);
        }

        [Fact]
        public void Run_WorkflowStatusSucceededWithPartialFailureCount_StillFallsThroughToFailedCount()
        {
            var envelope = MakeWorkflowEnvelope("workflow_sheet_set", dryRun: false, status: "succeeded");
            envelope["failedCount"] = 1;

            var kind = BatchExecutor.AssessSuccessPayload("workflow_sheet_set", envelope, out var err);
            Assert.Equal(BatchExecutor.BatchPayloadKind.PartiallySucceeded, kind);
            Assert.Contains("1 partial failure(s)", err);

            var outcome = BatchExecutor.Run(
                Cmds(("workflow_sheet_set", null), ("create_grid", null)),
                continueOnError: false,
                (cmd, _) => cmd == "workflow_sheet_set"
                    ? BatchExecutor.InvokeResult.Ok(envelope)
                    : BatchExecutor.InvokeResult.Ok(new { elementId = 3 }));

            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
        }

        [Fact]
        public void Run_PayloadSuccessFalseWithEmptyMessage_FallsThroughToError()
        {
            var payload = new JObject
            {
                ["success"] = false,
                ["message"] = "   ",
                ["error"] = "Real failure"
            };

            var kind = BatchExecutor.AssessSuccessPayload("move_elements", payload, out var err);
            Assert.Equal(BatchExecutor.BatchPayloadKind.Failed, kind);
            Assert.Equal("Real failure", err);
        }

        [Fact]
        public void Run_WorkflowFailedWithNullStepErrorAndNullRollback_UsesCleanFallbackMessage()
        {
            var envelope = new JObject
            {
                ["workflow"] = "workflow_view_cleanup",
                ["dry_run"] = false,
                ["status"] = "failed",
                ["steps"] = new JArray
                {
                    new JObject
                    {
                        ["name"] = "Cleanup",
                        ["status"] = "failed",
                        ["error"] = JValue.CreateNull()
                    }
                },
                ["warnings"] = new JArray(),
                ["rollback"] = JValue.CreateNull()
            };

            var kind = BatchExecutor.AssessSuccessPayload("workflow_view_cleanup", envelope, out var err);
            Assert.Equal(BatchExecutor.BatchPayloadKind.Failed, kind);
            Assert.Equal("Workflow 'workflow_view_cleanup' reported status 'failed'.", err);
        }
    }
}
