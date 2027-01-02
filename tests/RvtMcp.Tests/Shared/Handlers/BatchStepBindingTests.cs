using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Handlers;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    public class BatchStepBindingTests
    {
        private const string MoveElementsSchema =
            @"{""type"":""object"",""properties"":{""elementIds"":{""type"":""array"",""items"":{""type"":""integer""}},""dx_mm"":{""type"":""number""},""dy_mm"":{""type"":""number""},""dz_mm"":{""type"":""number""}},""required"":[""elementIds"",""dx_mm"",""dy_mm"",""dz_mm""]}";

        private const string SetParamSchema =
            @"{""type"":""object"",""properties"":{""elementIds"":{""type"":""array"",""items"":{""type"":""integer""}},""parameterName"":{""type"":""string""},""value"":{""type"":""string""}},""required"":[""elementIds"",""parameterName"",""value""]}";

        [Fact]
        public void WholeToken_PreservesIntegerType_AndPassesRealSchemaValidator()
        {
            string capturedMoveParams = null;

            var commands = JArray.Parse(@"[
                {""command"":""create_line_based_element"",""params"":{""elementType"":""wall"",""startX"":0,""startY"":0,""endX"":5000,""endY"":0}},
                {""command"":""move_elements"",""params"":{""elementIds"":[""$step[0].elementId""],""dx_mm"":500,""dy_mm"":0,""dz_mm"":0}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "create_line_based_element")
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 42001L, name = "Basic Wall" });

                var validation = SchemaValidator.Validate(MoveElementsSchema, subParams, rejectUnknownKeys: true, rejectSafetyScopeKeys: true);
                if (!validation.IsValid)
                    return BatchExecutor.InvokeResult.Fail(validation.Error);

                capturedMoveParams = subParams;
                return BatchExecutor.InvokeResult.Ok(new { moved = 1 });
            });

            Assert.False(outcome.AnyFailed);
            Assert.Equal(2, outcome.Results.Count);
            Assert.NotNull(capturedMoveParams);

            var parsed = JObject.Parse(capturedMoveParams);
            var ids = Assert.IsType<JArray>(parsed["elementIds"]);
            Assert.Single(ids);
            Assert.Equal(JTokenType.Integer, ids[0].Type);
            Assert.Equal(42001L, ids[0].Value<long>());
        }

        [Fact]
        public void WholeToken_PreservesAllJsonTypes_FloatBooleanStringArrayObject()
        {
            JObject captured = null;
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""step1"",""params"":{
                    ""flt"":""$step[0].ratio"",
                    ""flag"":""$step[0].active"",
                    ""label"":""$step[0].title"",
                    ""ids"":""$step[0].ids"",
                    ""meta"":""$step[0].meta""
                }}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "step0")
                {
                    return BatchExecutor.InvokeResult.Ok(new JObject
                    {
                        ["ratio"] = 3.25,
                        ["active"] = true,
                        ["title"] = "North",
                        ["ids"] = new JArray(10, 20),
                        ["meta"] = new JObject { ["k"] = "v" }
                    });
                }

                captured = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { ok = true });
            });

            Assert.False(outcome.AnyFailed);
            Assert.NotNull(captured);
            Assert.Equal(JTokenType.Float, captured["flt"]!.Type);
            Assert.Equal(3.25, captured["flt"]!.Value<double>(), 6);
            Assert.Equal(JTokenType.Boolean, captured["flag"]!.Type);
            Assert.True(captured["flag"]!.Value<bool>());
            Assert.Equal(JTokenType.String, captured["label"]!.Type);
            Assert.Equal("North", captured["label"]!.Value<string>());
            Assert.Equal(JTokenType.Array, captured["ids"]!.Type);
            Assert.Equal(new[] { 10, 20 }, captured["ids"]!.Values<int>());
            Assert.Equal(JTokenType.Object, captured["meta"]!.Type);
            Assert.Equal("v", captured["meta"]!["k"]!.Value<string>());
        }

        [Fact]
        public void NestedPaths_AndArrayIndexing_ResolveAccuratelyAcrossMultipleSteps()
        {
            JObject step2Params = null;
            var commands = JArray.Parse(@"[
                {""command"":""create_area"",""params"":{}},
                {""command"":""create_items"",""params"":{""parent"":""$step[0].area.element_id"",""firstSep"":""$step[0].separator_ids[0]""}},
                {""command"":""consume"",""params"":{
                    ""areaId"":""$step[0].area.element_id"",
                    ""sep0"":""$step[0].separator_ids[0]"",""sep1"":""$step[0].separator_ids[1]"",
                    ""nestedItemId"":""$step[1].items[1].id"",
                    ""topArrayItem"":""$step[1].matrix[0][1]""
                }}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "create_area")
                {
                    return BatchExecutor.InvokeResult.Ok(new JObject
                    {
                        ["area"] = new JObject { ["element_id"] = 7001L },
                        ["separator_ids"] = new JArray(8001L, 8002L)
                    });
                }
                if (cmd == "create_items")
                {
                    var p = JObject.Parse(subParams);
                    Assert.Equal(7001L, p.Value<long>("parent"));
                    Assert.Equal(8001L, p.Value<long>("firstSep"));
                    return BatchExecutor.InvokeResult.Ok(new JObject
                    {
                        ["items"] = new JArray(
                            new JObject { ["id"] = 9001L },
                            new JObject { ["id"] = 9002L }),
                        ["matrix"] = new JArray { new JArray("a", "b") }
                    });
                }

                step2Params = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { done = true });
            });

            Assert.False(outcome.AnyFailed);
            Assert.NotNull(step2Params);
            Assert.Equal(7001L, step2Params.Value<long>("areaId"));
            Assert.Equal(8001L, step2Params.Value<long>("sep0"));
            Assert.Equal(8002L, step2Params.Value<long>("sep1"));
            Assert.Equal(9002L, step2Params.Value<long>("nestedItemId"));
            Assert.Equal("b", step2Params.Value<string>("topArrayItem"));
        }

        [Fact]
        public void TopLevelArrayStepOutput_SupportsLeadingArrayIndexSegment()
        {
            JObject captured = null;
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""step1"",""params"":{""id"":""$step[0][1].id""}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "step0")
                    return BatchExecutor.InvokeResult.Ok(new JArray(
                        new JObject { ["id"] = 10 },
                        new JObject { ["id"] = 20 }));

                captured = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { ok = true });
            });

            Assert.False(outcome.AnyFailed);
            Assert.Equal(20, captured!.Value<int>("id"));
        }

        [Fact]
        public void StringInterpolation_FormatsMultipleScalarsWithInvariantCulture_AndLowercaseBooleans()
        {
            var prevCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                // Comma decimal culture verifies CultureInfo.InvariantCulture formatting.
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

                JObject captured = null;
                var commands = JArray.Parse(@"[
                    {""command"":""step0"",""params"":{}},
                    {""command"":""step1"",""params"":{}},
                    {""command"":""set_element_parameter_values"",""params"":{
                        ""elementIds"":[""$step[0].elementId""],
                        ""parameterName"":""Mark"",
                        ""value"":""Door-${step[0].elementId}-${step[1].level}-${step[1].width}-${step[1].ok}-${step[1].disabled}""
                    }}
                ]");

                var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
                {
                    if (cmd == "step0")
                        return BatchExecutor.InvokeResult.Ok(new { elementId = 512L });
                    if (cmd == "step1")
                        return BatchExecutor.InvokeResult.Ok(new { level = "L2", width = 1.25, ok = true, disabled = false });

                    var validation = SchemaValidator.Validate(SetParamSchema, subParams, rejectUnknownKeys: true, rejectSafetyScopeKeys: true);
                    Assert.True(validation.IsValid, validation.Error);
                    captured = JObject.Parse(subParams);
                    return BatchExecutor.InvokeResult.Ok(new { updated = 1 });
                });

                Assert.False(outcome.AnyFailed);
                Assert.NotNull(captured);
                Assert.Equal(JTokenType.String, captured["value"]!.Type);
                Assert.Equal("Door-512-L2-1.25-true-false", captured.Value<string>("value"));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = prevCulture;
            }
        }

        [Fact]
        public void StandaloneInterpolation_ProducesStringToken_NotInteger()
        {
            JObject captured = null;
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""set_element_parameter_values"",""params"":{
                    ""elementIds"":[""$step[0].elementId""],
                    ""parameterName"":""Comments"",
                    ""value"":""${step[0].elementId}""
                }}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "step0")
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 900L });

                var validation = SchemaValidator.Validate(SetParamSchema, subParams, rejectUnknownKeys: true, rejectSafetyScopeKeys: true);
                Assert.True(validation.IsValid, validation.Error);
                captured = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { updated = 1 });
            });

            Assert.False(outcome.AnyFailed);
            Assert.Equal(JTokenType.String, captured!["value"]!.Type);
            Assert.Equal("900", captured.Value<string>("value"));
        }

        [Theory]
        [InlineData("obj", "object")]
        [InlineData("arr", "array")]
        [InlineData("nil", "null")]
        public void StringInterpolation_RejectsNonScalarValues_AndListsTopLevelKeys(string propName, string expectedTypeOrNull)
        {
            var invokedStep1 = false;
            var commands = JArray.Parse($@"[
                {{""command"":""step0"",""params"":{{}}}},
                {{""command"":""step1"",""params"":{{""label"":""Tag-${{step[0].{propName}}}""}}}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, _) =>
            {
                if (cmd == "step0")
                {
                    return BatchExecutor.InvokeResult.Ok(new JObject
                    {
                        ["elementId"] = 10,
                        ["obj"] = new JObject { ["nested"] = 1 },
                        ["arr"] = new JArray(1, 2),
                        ["nil"] = JValue.CreateNull()
                    });
                }
                invokedStep1 = true;
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.False(invokedStep1);
            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            var err = JObject.FromObject(outcome.Results[1]).Value<string>("error");
            Assert.Contains(expectedTypeOrNull, err, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("elementId", err);
            Assert.Contains("Available top-level keys from step 0", err);
        }

        [Fact]
        public void WrongResolvedType_StringPassedToIntegerElementIds_RejectedByRealSchemaValidator_AndTriggersRollback()
        {
            var commands = JArray.Parse(@"[
                {""command"":""create_line_based_element"",""params"":{}},
                {""command"":""move_elements"",""params"":{""elementIds"":[""$step[0].name""],""dx_mm"":100,""dy_mm"":0,""dz_mm"":0}},
                {""command"":""never_runs"",""params"":{}}
            ]");

            var invoked = new List<string>();
            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                invoked.Add(cmd);
                if (cmd == "create_line_based_element")
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 77L, name = "Wall-A" });

                var validation = SchemaValidator.Validate(MoveElementsSchema, subParams, rejectUnknownKeys: true, rejectSafetyScopeKeys: true);
                if (!validation.IsValid)
                    return BatchExecutor.InvokeResult.Fail(validation.Error);

                return BatchExecutor.InvokeResult.Ok(new { moved = 1 });
            });

            Assert.Equal(new[] { "create_line_based_element", "move_elements" }, invoked);
            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            var second = JObject.FromObject(outcome.Results[1]);
            Assert.False(second.Value<bool>("ok"));
            Assert.Contains("must be integer, got string", second.Value<string>("error"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReferencingFailedStep_NeverInvokesDownstreamHandler(bool continueOnError)
        {
            var invoked = new List<string>();
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""step1"",""params"":{""elementIds"":[""$step[0].elementId""]}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError, (cmd, _) =>
            {
                invoked.Add(cmd);
                if (cmd == "step0")
                    return BatchExecutor.InvokeResult.Fail("creation failed");
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.Equal(new[] { "step0" }, invoked);
            Assert.True(outcome.AnyFailed);
            if (continueOnError)
            {
                Assert.Equal(2, outcome.Results.Count);
                var second = JObject.FromObject(outcome.Results[1]);
                Assert.False(second.Value<bool>("ok"));
                Assert.Contains("step 0", second.Value<string>("error"));
                Assert.Contains("failed", second.Value<string>("error"));
            }
            else
            {
                Assert.Single(outcome.Results);
                Assert.True(outcome.ShouldRollBack(false));
            }
        }

        [Fact]
        public void ReferencingPartialFailureStep_UnderContinueOnError_FailsCleanlyWithoutInvokingDownstream()
        {
            var invoked = new List<string>();
            var commands = JArray.Parse(@"[
                {""command"":""delete_element"",""params"":{}},
                {""command"":""step1"",""params"":{""id"":""$step[0].deleted""}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: true, (cmd, _) =>
            {
                invoked.Add(cmd);
                if (cmd == "delete_element")
                    return BatchExecutor.InvokeResult.Ok(new { deleted = 1, failed = 1 });
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.Equal(new[] { "delete_element" }, invoked);
            Assert.True(outcome.AnyFailed);
            Assert.Equal(2, outcome.Results.Count);
            var second = JObject.FromObject(outcome.Results[1]);
            Assert.False(second.Value<bool>("ok"));
            Assert.Contains("step 0", second.Value<string>("error"));
        }

        [Fact]
        public void ReferencingNullDataStep_FailsWithClearNoDataError()
        {
            var invokedStep1 = false;
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""step1"",""params"":{""id"":""$step[0].elementId""}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, _) =>
            {
                if (cmd == "step0")
                    return BatchExecutor.InvokeResult.Ok(null);
                invokedStep1 = true;
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.False(invokedStep1);
            Assert.True(outcome.AnyFailed);
            var err = JObject.FromObject(outcome.Results[1]).Value<string>("error");
            Assert.Contains("returned no data", err);
        }

        [Theory]
        [InlineData("$step[0].missing_key", "not found")]
        [InlineData("$step[0].items[5]", "out of range")]
        [InlineData("$step[0].elementId.nested", "cannot access property")]
        [InlineData("$step[0].elementId[0]", "cannot index")]
        [InlineData("$step[0].nullable", "null")]
        [InlineData("$step[0].nullable.inner", "null")]
        public void RuntimePathFailures_ExplainReasonAndListAvailableTopLevelKeys(string expr, string expectedReason)
        {
            var invokedStep1 = false;
            var commands = new JArray(
                new JObject { ["command"] = "step0", ["params"] = new JObject() },
                new JObject { ["command"] = "step1", ["params"] = new JObject { ["target"] = expr } });

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, _) =>
            {
                if (cmd == "step0")
                {
                    return BatchExecutor.InvokeResult.Ok(new JObject
                    {
                        ["elementId"] = 123,
                        ["items"] = new JArray(1, 2),
                        ["nullable"] = JValue.CreateNull()
                    });
                }
                invokedStep1 = true;
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.False(invokedStep1);
            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(false));
            var err = JObject.FromObject(outcome.Results[1]).Value<string>("error");
            Assert.Contains(expectedReason, err, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Available top-level keys from step 0: elementId, items, nullable.", err);
        }

        [Theory]
        // Forward / self / out-of-range
        [InlineData(0, "$step[0].id", "itself")]
        [InlineData(0, "$step[1].id", "forward-reference")]
        [InlineData(1, "$step[1].id", "itself")]
        [InlineData(0, "$step[9].id", "out-of-range")]
        [InlineData(0, "Prefix-${step[1].id}", "forward-reference")]
        [InlineData(1, "Prefix-${step[1].id}", "itself")]
        // Malformed whole-token syntax
        [InlineData(1, "$step[-1].id", "Invalid step reference")]
        [InlineData(1, "$step[abc].id", "Invalid step reference")]
        [InlineData(1, "$step[0]", "Invalid step reference")]
        [InlineData(1, "$step[0].", "Invalid step reference")]
        [InlineData(1, "$step[0].a[-1]", "Invalid step reference")]
        [InlineData(1, "$step[0].a[x]", "Invalid step reference")]
        [InlineData(1, "$step[0].123", "Invalid step reference")]
        [InlineData(1, "$step[].id", "Invalid step reference")]
        [InlineData(1, "$step[0].id\n", "Invalid step reference")]
        [InlineData(1, " $step[0].id ", "only allowed as the entire string value")]
        [InlineData(1, "$step[0].id ", "Invalid step reference")]
        [InlineData(1, "$step[\u0660].id", "Invalid step reference")]
        [InlineData(1, "$step[999999999999].id", "Invalid step index")]
        [InlineData(1, "$step[0].a[999999999999]", "Invalid array index")]
        [InlineData(1, "Door-$step[0].id", "only allowed as the entire string value")]
        // Malformed interpolation syntax
        [InlineData(1, "Door-${step[0].id", "missing closing")]
        [InlineData(1, "Door-${step[-1].id}", "Invalid step interpolation")]
        [InlineData(1, "Door-${step[abc].id}", "Invalid step interpolation")]
        [InlineData(1, "Door-${step[\u0660].id}", "Invalid step interpolation")]
        [InlineData(1, "Door-${step[0]}", "Invalid step interpolation")]
        [InlineData(1, "Door-${step[0].}", "Invalid step interpolation")]
        [InlineData(1, "Door-${step[0].a[-1]}", "Invalid step interpolation")]
        [InlineData(1, "Door-${step}", "Invalid step interpolation")]
        [InlineData(1, "${step[0].a${step[1].b}}", "Invalid step interpolation")]
        [InlineData(1, "Door-${step[0].id}-${step[0].broken", "missing closing")]
        public void StaticPreValidation_RejectsInvalidBindingsBeforeAnyStepRuns(int badStepIndex, string expr, string expectedFragment)
        {
            foreach (var continueOnError in new[] { false, true })
            {
                var invoked = 0;
                var commands = new JArray(
                    new JObject { ["command"] = "step0", ["params"] = new JObject { ["v"] = badStepIndex == 0 ? expr : "ok" } },
                    new JObject { ["command"] = "step1", ["params"] = new JObject { ["v"] = badStepIndex == 1 ? expr : "ok" } });

                var outcome = BatchExecutor.Run(commands, continueOnError, (_, __) =>
                {
                    invoked++;
                    return BatchExecutor.InvokeResult.Ok(new { id = 1 });
                });

                Assert.Equal(0, invoked);
                Assert.True(outcome.AnyFailed);
                Assert.Single(outcome.Results);
                var row = JObject.FromObject(outcome.Results[0]);
                Assert.False(row.Value<bool>("ok"));
                Assert.Equal(badStepIndex, row.Value<int>("index"));
                Assert.Contains(expectedFragment, row.Value<string>("error"), StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void PathSegmentLimit_Allows16Segments_Rejects17Segments()
        {
            var seg16 = "$step[0]" + string.Concat(System.Linq.Enumerable.Repeat(".a", 16));
            var seg17 = "$step[0]" + string.Concat(System.Linq.Enumerable.Repeat(".a", 17));

            var okBatch = new JArray(
                new JObject { ["command"] = "step0", ["params"] = new JObject() },
                new JObject { ["command"] = "step1", ["params"] = new JObject { ["v"] = seg16 } });
            Assert.True(BatchStepBinding.ValidateStatic(okBatch, out var okIdx, out var okErr));
            Assert.Equal(-1, okIdx);
            Assert.Null(okErr);

            var badBatch = new JArray(
                new JObject { ["command"] = "step0", ["params"] = new JObject() },
                new JObject { ["command"] = "step1", ["params"] = new JObject { ["v"] = seg17 } });
            Assert.False(BatchStepBinding.ValidateStatic(badBatch, out var badIdx, out var badErr));
            Assert.Equal(1, badIdx);
            Assert.Contains("16", badErr);
        }

        [Fact]
        public void MaxDepthGuard_AllowsDepth32_RejectsDepth33()
        {
            JObject BuildNested(int depth, JToken leaf)
            {
                JToken current = leaf;
                for (var i = 0; i < depth; i++)
                    current = new JObject { ["n"] = current };
                return (JObject)current;
            }

            // Root params object is depth 0; 32 nested objects puts the leaf value at depth 32.
            var okBatch = new JArray(
                new JObject { ["command"] = "step0", ["params"] = new JObject() },
                new JObject { ["command"] = "step1", ["params"] = BuildNested(32, new JValue("$step[0].id")) });
            Assert.True(BatchStepBinding.ValidateStatic(okBatch, out _, out _));

            // 33 nested objects puts the leaf value at depth 33 (> MaxDepth 32).
            var tooDeepBatch = new JArray(
                new JObject { ["command"] = "step0", ["params"] = new JObject() },
                new JObject { ["command"] = "step1", ["params"] = BuildNested(33, new JValue("$step[0].id")) });
            Assert.False(BatchStepBinding.ValidateStatic(tooDeepBatch, out var badIdx, out var badErr));
            Assert.Equal(1, badIdx);
            Assert.Contains("depth", badErr, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Resolution_DoesNotMutateCallersOriginalCommandsArray()
        {
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""step1"",""params"":{""elementIds"":[""$step[0].elementId""],""label"":""Door-${step[0].elementId}""}}
            ]");
            var originalSnapshot = commands.ToString();

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "step0")
                    return BatchExecutor.InvokeResult.Ok(new { elementId = 888L });

                var p = JObject.Parse(subParams);
                Assert.Equal(888L, p["elementIds"]![0]!.Value<long>());
                Assert.Equal("Door-888", p.Value<string>("label"));
                return BatchExecutor.InvokeResult.Ok(new { ok = true });
            });

            Assert.False(outcome.AnyFailed);
            Assert.Equal(originalSnapshot, commands.ToString());
            Assert.Equal("$step[0].elementId", commands[1]!["params"]!["elementIds"]![0]!.Value<string>());
            Assert.Equal("Door-${step[0].elementId}", commands[1]!["params"]!.Value<string>("label"));
        }

        [Fact]
        public void Resolution_IsSinglePass_DoesNotReEvaluateBindingsInsideStepOutputData()
        {
            JObject captured = null;
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""step1"",""params"":{""note"":""$step[0].comment""}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "step0")
                    return BatchExecutor.InvokeResult.Ok(new { comment = "$step[99].should_stay_literal" });

                captured = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { ok = true });
            });

            Assert.False(outcome.AnyFailed);
            Assert.Equal("$step[99].should_stay_literal", captured!.Value<string>("note"));
        }

        [Fact]
        public void Interpolation_IsSinglePass_DoesNotReEvaluateBindingsInsideStepOutputData()
        {
            JObject captured = null;
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{}},
                {""command"":""step1"",""params"":{""msg"":""Msg:${step[0].comment}|${step[0].raw}""}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
            {
                if (cmd == "step0")
                    return BatchExecutor.InvokeResult.Ok(new { comment = "${step[99].evil}", raw = "$step[0].id" });

                captured = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { ok = true });
            });

            Assert.False(outcome.AnyFailed);
            Assert.Equal("Msg:${step[99].evil}|$step[0].id", captured!.Value<string>("msg"));
        }

        [Fact]
        public void StringInterpolation_FormatsClrGuidAndDateTimeScalarsInvariantly()
        {
            var prevCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

                var guid = new Guid("12345678-9abc-def0-1234-56789abcdef0");
                var dt = new DateTime(2027, 1, 2, 13, 45, 30, DateTimeKind.Utc);
                var dto = new DateTimeOffset(2027, 1, 2, 13, 45, 30, TimeSpan.FromHours(7));

                JObject captured = null;
                var commands = JArray.Parse(@"[
                    {""command"":""step0"",""params"":{}},
                    {""command"":""step1"",""params"":{""label"":""${step[0].uid}|${step[0].when}|${step[0].offset}""}}
                ]");

                var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, subParams) =>
                {
                    if (cmd == "step0")
                        return BatchExecutor.InvokeResult.Ok(new { uid = guid, when = dt, offset = dto });

                    captured = JObject.Parse(subParams);
                    return BatchExecutor.InvokeResult.Ok(new { ok = true });
                });

                Assert.False(outcome.AnyFailed);
                Assert.Equal(
                    "12345678-9abc-def0-1234-56789abcdef0|2027-01-02T13:45:30.0000000Z|2027-01-02T13:45:30.0000000+07:00",
                    captured!.Value<string>("label"));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = prevCulture;
            }
        }

        [Fact]
        public void ValidateStatic_SkipsNonJObjectCommandEntries_WhileValidatingSubsequentObjects()
        {
            var okBatch = new JArray(
                new JValue(123),
                JValue.CreateNull(),
                new JObject { ["command"] = "step2", ["params"] = new JObject { ["v"] = "$step[0].id" } });
            Assert.True(BatchStepBinding.ValidateStatic(okBatch, out var okIdx, out var okErr));
            Assert.Equal(-1, okIdx);
            Assert.Null(okErr);

            var badBatch = new JArray(
                new JValue("not-an-object"),
                new JObject { ["command"] = "step1", ["params"] = new JObject { ["v"] = "$step[1].id" } });
            Assert.False(BatchStepBinding.ValidateStatic(badBatch, out var badIdx, out var badErr));
            Assert.Equal(1, badIdx);
            Assert.Contains("itself", badErr);
        }

        [Fact]
        public void PathFailureDiagnostics_DescribeEmptyObjectArrayAndPrimitiveStepOutputs()
        {
            // Empty JObject output
            var emptyOut = BatchExecutor.Run(
                JArray.Parse(@"[{""command"":""s0"",""params"":{}},{""command"":""s1"",""params"":{""v"":""$step[0].id""}}]"),
                continueOnError: false,
                (cmd, _) => cmd == "s0" ? BatchExecutor.InvokeResult.Ok(new JObject()) : BatchExecutor.InvokeResult.Ok(null));
            Assert.True(emptyOut.AnyFailed);
            Assert.Contains("output object has no properties", JObject.FromObject(emptyOut.Results[1]).Value<string>("error"));

            // JArray output
            var arrOut = BatchExecutor.Run(
                JArray.Parse(@"[{""command"":""s0"",""params"":{}},{""command"":""s1"",""params"":{""v"":""$step[0].id""}}]"),
                continueOnError: false,
                (cmd, _) => cmd == "s0" ? BatchExecutor.InvokeResult.Ok(new JArray(1, 2)) : BatchExecutor.InvokeResult.Ok(null));
            Assert.True(arrOut.AnyFailed);
            Assert.Contains("output is an array of length 2", JObject.FromObject(arrOut.Results[1]).Value<string>("error"));

            // Primitive output
            var primOut = BatchExecutor.Run(
                JArray.Parse(@"[{""command"":""s0"",""params"":{}},{""command"":""s1"",""params"":{""v"":""$step[0].id""}}]"),
                continueOnError: false,
                (cmd, _) => cmd == "s0" ? BatchExecutor.InvokeResult.Ok(new JValue(42)) : BatchExecutor.InvokeResult.Ok(null));
            Assert.True(primOut.AnyFailed);
            Assert.Contains("output type is integer", JObject.FromObject(primOut.Results[1]).Value<string>("error"));
        }

        [Fact]
        public void PlainStringsWithoutMarkers_PassThroughUntouched()
        {
            JObject captured = null;
            var commands = JArray.Parse(@"[
                {""command"":""step0"",""params"":{""a"":""$step"",""b"":""${other}"",""c"":""$100"",""d"":""plain text""}}
            ]");

            var outcome = BatchExecutor.Run(commands, continueOnError: false, (_, subParams) =>
            {
                captured = JObject.Parse(subParams);
                return BatchExecutor.InvokeResult.Ok(new { ok = true });
            });

            Assert.False(outcome.AnyFailed);
            Assert.Equal("$step", captured!.Value<string>("a"));
            Assert.Equal("${other}", captured.Value<string>("b"));
            Assert.Equal("$100", captured.Value<string>("c"));
            Assert.Equal("plain text", captured.Value<string>("d"));
        }
    }

    [Collection("ServerStateConfig")]
    public class BatchStepBindingServerPolicyTests
    {
        private static async Task<(string Response, bool Sent)> RunBatchAsync(string payload)
        {
            var prevConfig = ServerState.Config;
            var prevCatalog = ServerState.ToolCatalog;
            var sent = false;

            try
            {
                var config = new RvtMcpConfig(); // DefaultOn: query, create, view, meta
                ServerState.Config = config;
                ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config);

                string response = null;
                await Capture.WithSendOverride((_, __, ___) =>
                {
                    sent = true;
                    return Task.FromResult(new JObject { ["results"] = new JArray(), ["rolledBack"] = false });
                }, async () =>
                {
                    response = await MetaTools.BatchExecute(payload);
                });

                return (response, sent);
            }
            finally
            {
                ServerState.Config = prevConfig;
                ServerState.ToolCatalog = prevCatalog;
            }
        }

        [Theory]
        [InlineData("[{\"command\":\"create_level\",\"params\":{\"elevation\":\"$step[1].id\"}},{\"command\":\"create_level\",\"params\":{\"elevation\":3000}}]", "forward-reference")]
        [InlineData("[{\"command\":\"create_level\",\"params\":{\"elevation\":\"$step[0].id\"}}]", "itself")]
        [InlineData("[{\"command\":\"create_level\",\"params\":{\"elevation\":3000}},{\"command\":\"create_level\",\"params\":{\"elevation\":\"$step[-1].id\"}}]", "Invalid step reference")]
        [InlineData("[{\"command\":\"create_level\",\"params\":{\"elevation\":3000}},{\"command\":\"create_level\",\"params\":{\"elevation\":\"$step[0]\"}}]", "Invalid step reference")]
        [InlineData("[{\"command\":\"create_level\",\"params\":{\"elevation\":3000}},{\"command\":\"create_level\",\"params\":{\"name\":\"L-${step[0].id\"}}]", "missing closing")]
        public async Task Server_MetaTools_BatchExecute_RejectsInvalidBindingsBeforeSendingOverWire(string payload, string expectedError)
        {
            var (response, sent) = await RunBatchAsync(payload);

            Assert.False(sent);
            var json = JObject.Parse(response);
            Assert.False(json.Value<bool>("success"));
            Assert.Contains(expectedError, json.Value<string>("error"), StringComparison.OrdinalIgnoreCase);
            Assert.True(RuntimeToolFilter.IsFailure(response, "batch_execute"));
        }

        [Fact]
        public async Task Server_MetaTools_BatchExecute_AllowsValidBackwardStepBindingsOverWire()
        {
            var payload = "["
                + "{\"command\":\"create_level\",\"params\":{\"elevation\":3000}},"
                + "{\"command\":\"create_level\",\"params\":{\"elevation\":\"$step[0].elevation\",\"name\":\"Copy-${step[0].elementId}\"}}"
                + "]";

            var (response, sent) = await RunBatchAsync(payload);

            Assert.True(sent);
            Assert.False(RuntimeToolFilter.IsFailure(response, "batch_execute"));
        }
    }
}
