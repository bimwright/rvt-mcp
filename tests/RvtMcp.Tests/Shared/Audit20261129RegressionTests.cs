using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Handlers;
using RvtMcp.Plugin.ToolBaker;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    // ToolArgumentGuard_rejects_misspelled_dry_run_on_destructive_tools_before_dispatch swaps
    // ServerState.Config through ToolArgumentGuardTests.Harness.
    [Collection("ServerStateConfig")]
    public class Audit20261129RegressionTests
    {
        // --- VF-03 / N-01 / N-07: Batch & ToolBaker policy ---

        [Theory]
        [InlineData("apply_bake", false)]
        [InlineData("APPLY_BAKE", true)]
        [InlineData("  apply_bake  ", false)]
        [InlineData("  SEND_CODE_TO_REVIT  ", true)]
        [InlineData("BATCH_EXECUTE", false)]
        [InlineData("RUN_BAKED_TOOL", true)]
        public void BatchExecutor_blocks_apply_bake_and_case_variants_before_invoke(string command, bool continueOnError)
        {
            var invoked = false;
            var commands = new JArray(new JObject { ["command"] = command, ["params"] = new JObject() });

            var outcome = BatchExecutor.Run(commands, continueOnError, (_, __) =>
            {
                invoked = true;
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.False(invoked);
            Assert.True(outcome.AnyFailed);
            var step = JObject.FromObject(Assert.Single(outcome.Results));
            Assert.False(step.Value<bool>("ok"));
        }

        [Fact]
        public void BatchExecutor_trims_command_name_and_rejects_whitespace_or_non_string_command()
        {
            var invokedNames = new System.Collections.Generic.List<string>();
            var invokedParams = new System.Collections.Generic.List<string>();
            var commands = new JArray(
                new JObject { ["command"] = "  create_level  ", ["params"] = JValue.CreateNull() },
                new JObject { ["command"] = "   ", ["params"] = new JObject() },
                new JObject { ["command"] = new JArray("create_level"), ["params"] = new JObject() });

            var outcome = BatchExecutor.Run(commands, continueOnError: true, (cmd, subParams) =>
            {
                invokedNames.Add(cmd);
                invokedParams.Add(subParams);
                return BatchExecutor.InvokeResult.Ok(new { });
            });

            Assert.Equal(new[] { "create_level" }, invokedNames);
            Assert.Equal(new[] { "{}" }, invokedParams);
            Assert.True(outcome.AnyFailed);
            Assert.Equal(3, outcome.Results.Count);
            Assert.True(JObject.FromObject(outcome.Results[0]).Value<bool>("ok"));
            Assert.False(JObject.FromObject(outcome.Results[1]).Value<bool>("ok"));
            Assert.False(JObject.FromObject(outcome.Results[2]).Value<bool>("ok"));
        }

        [Fact]
        public void BakedToolRuntimeSource_TryValidateSpec_rejects_preset_and_macro_targeting_send_code_and_baked_tools()
        {
            var presetSendCode = BakedToolRuntimeSource.BuildPreset("send_code_to_revit", new JObject { ["code"] = "return 1;" });
            Assert.False(BakedToolRuntimeSource.TryValidateSpec(presetSendCode, null, out var spec1, out var err1));
            Assert.Null(spec1);
            Assert.Contains("send_code_to_revit", err1);

            var presetPadded = "// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"preset\",\"tool\":\"  SEND_CODE_TO_REVIT  \",\"fixed_args\":{}}";
            Assert.False(BakedToolRuntimeSource.TryValidateSpec(presetPadded, null, out _, out var err2));
            Assert.Contains("SEND_CODE_TO_REVIT", err2);

            var macroSendCode = BakedToolRuntimeSource.BuildMacro(new[] { "create_level", "send_code_to_revit" });
            Assert.False(BakedToolRuntimeSource.TryValidateSpec(macroSendCode, null, out var spec3, out var err3));
            Assert.Null(spec3);
            Assert.Contains("send_code_to_revit", err3);

            var macroPadded = "// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"macro\",\"sequence\":[\"create_level\",\"  SEND_CODE_TO_REVIT  \"]}";
            Assert.False(BakedToolRuntimeSource.TryValidateSpec(macroPadded, null, out _, out var err3b));
            Assert.Contains("SEND_CODE_TO_REVIT", err3b);

            var presetBakedChain = BakedToolRuntimeSource.BuildPreset("my_existing_baked_tool", new JObject());
            Assert.False(BakedToolRuntimeSource.TryValidateSpec(
                presetBakedChain,
                name => name == "my_existing_baked_tool",
                out _,
                out var err4));
            Assert.Contains("my_existing_baked_tool", err4);

            var macroBakedChain = BakedToolRuntimeSource.BuildMacro(new[] { "create_level", "my_existing_baked_tool" });
            Assert.False(BakedToolRuntimeSource.TryValidateSpec(
                macroBakedChain,
                name => name == "my_existing_baked_tool",
                out _,
                out var err4b));
            Assert.Contains("my_existing_baked_tool", err4b);

            Assert.False(BakedToolRuntimeSource.TryValidateSpec(BakedToolRuntimeSource.BuildPreset("", new JObject()), null, out _, out _));
            Assert.False(BakedToolRuntimeSource.TryValidateSpec(BakedToolRuntimeSource.BuildMacro(new[] { "   " }), null, out _, out _));

            var validPreset = BakedToolRuntimeSource.BuildPreset("  create_level  ", new JObject { ["elevation"] = 3000 });
            Assert.True(BakedToolRuntimeSource.TryValidateSpec(validPreset, _ => false, out var okSpec, out var okErr), okErr);
            Assert.Equal("create_level", okSpec.Tool);

            // Backward compatibility: null entries inside macro sequence are skipped rather than rejecting the spec.
            var macroWithNullSlot = "// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"macro\",\"sequence\":[\"create_level\",null,\"  get_current_view_info  \"]}";
            Assert.True(BakedToolRuntimeSource.TryValidateSpec(macroWithNullSlot, _ => false, out var nullSlotSpec, out var nullSlotErr), nullSlotErr);
            Assert.Equal(new[] { "create_level", "get_current_view_info" }, nullSlotSpec.Sequence);

            // Malformed non-string tool / sequence elements, wrong-typed fixed_args/sequence, and duplicate keys must return false without throwing.
            Assert.False(BakedToolRuntimeSource.TryValidateSpec("// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"preset\",\"tool\":[\"send_code_to_revit\"]}", null, out _, out _));
            Assert.False(BakedToolRuntimeSource.TryValidateSpec("// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"macro\",\"sequence\":[\"create_level\",123]}", null, out _, out _));
            Assert.False(BakedToolRuntimeSource.TryValidateSpec("// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"preset\",\"tool\":\"create_level\",\"fixed_args\":[1,2]}", null, out _, out _));
            Assert.False(BakedToolRuntimeSource.TryValidateSpec("// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"preset\",\"tool\":\"create_level\",\"sequence\":\"bad\"}", null, out _, out _));
            Assert.False(BakedToolRuntimeSource.TryValidateSpec("// BIMWRIGHT_BAKED_RUNTIME_SPEC {\"kind\":\"preset\",\"tool\":\"create_level\",\"tool\":\"send_code_to_revit\"}", null, out _, out _));
        }

        [Fact]
        public void BatchExecutor_and_BakedToolRuntimeSource_share_blocked_target_parity()
        {
            foreach (var blocked in BakedToolRuntimeSource.BlockedTargets)
            {
                Assert.NotNull(BatchExecutor.GetDisallowedSubcommandError(blocked));
                Assert.NotNull(BatchExecutor.GetDisallowedSubcommandError("  " + blocked.ToUpperInvariant() + "  "));
            }

            Assert.True(BakedToolRuntimeSource.IsBlockedRuntimeTarget("get_change_records"));
            Assert.NotNull(BatchExecutor.GetDisallowedSubcommandError("get_change_records"));
        }

        [Fact]
        public void BatchExecutor_enforces_runtimeConfig_policy_per_subcommand_before_invoke()
        {
            // --disable-toolbaker blocks list_baked_tools while allowing ordinary read/write commands.
            var toolbakerOff = new RvtMcpConfig { EnableToolbaker = false };
            var invoked = new System.Collections.Generic.List<string>();
            var outcome1 = BatchExecutor.Run(
                new JArray(
                    new JObject { ["command"] = "get_current_view_info", ["params"] = new JObject() },
                    new JObject { ["command"] = "list_baked_tools", ["params"] = new JObject() }),
                continueOnError: true,
                (cmd, _) =>
                {
                    invoked.Add(cmd);
                    return BatchExecutor.InvokeResult.Ok(new { });
                },
                runtimeConfig: toolbakerOff);

            Assert.Equal(new[] { "get_current_view_info" }, invoked);
            Assert.True(outcome1.AnyFailed);
            var step1 = JObject.FromObject(outcome1.Results[1]);
            Assert.False(step1.Value<bool>("ok"));
            Assert.StartsWith("TOOLBAKER_DISABLED:", step1.Value<string>("error"));

            // ReadOnly blocks write subcommands before invoke.
            var readOnly = new RvtMcpConfig { ReadOnly = true };
            var writeInvoked = false;
            var outcome2 = BatchExecutor.Run(
                new JArray(new JObject { ["command"] = "create_level", ["params"] = new JObject() }),
                continueOnError: false,
                (_, __) =>
                {
                    writeInvoked = true;
                    return BatchExecutor.InvokeResult.Ok(new { });
                },
                runtimeConfig: readOnly);

            Assert.False(writeInvoked);
            Assert.True(outcome2.AnyFailed);
            Assert.StartsWith("READ_ONLY:", JObject.FromObject(Assert.Single(outcome2.Results)).Value<string>("error"));

            // Corrupt config blocks both writes and list_baked_tools before invoke.
            var corrupt = RvtMcpConfig.CreateFailClosed("CONFIG_CORRUPT: bad");
            var corruptInvoked = false;
            var outcome3 = BatchExecutor.Run(
                new JArray(
                    new JObject { ["command"] = "list_baked_tools", ["params"] = new JObject() },
                    new JObject { ["command"] = "create_level", ["params"] = new JObject() }),
                continueOnError: true,
                (_, __) =>
                {
                    corruptInvoked = true;
                    return BatchExecutor.InvokeResult.Ok(new { });
                },
                runtimeConfig: corrupt);

            Assert.False(corruptInvoked);
            Assert.True(outcome3.AnyFailed);
            Assert.StartsWith("CONFIG_CORRUPT:", JObject.FromObject(outcome3.Results[0]).Value<string>("error"));
            Assert.StartsWith("CONFIG_CORRUPT:", JObject.FromObject(outcome3.Results[1]).Value<string>("error"));
        }

        [Fact]
        public void BatchExecutor_marks_soft_failure_payload_success_false_as_failed()
        {
            var commands = new JArray(
                new JObject { ["command"] = "soft_fail", ["params"] = new JObject() },
                new JObject { ["command"] = "should_not_run", ["params"] = new JObject() });

            var ranSecond = false;
            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, _) =>
            {
                if (cmd == "should_not_run") ranSecond = true;
                return BatchExecutor.InvokeResult.Ok(new { success = false, error_code = "compile_failed", message = "Compilation failed." });
            });

            Assert.False(ranSecond);
            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(continueOnError: false));
            var step = JObject.FromObject(Assert.Single(outcome.Results));
            Assert.False(step.Value<bool>("ok"));
            Assert.Equal("Compilation failed.", step.Value<string>("error"));
        }

        [Theory]
        [InlineData("send_code_to_revit", true)]
        [InlineData("SEND_CODE_TO_REVIT", true)]
        [InlineData("apply_bake", true)]
        [InlineData("run_baked_tool", true)]
        [InlineData("batch_execute", true)]
        [InlineData("open_model", true)]
        [InlineData("save_document", true)]
        [InlineData("create_level", false)]
        [InlineData("list_schedules", false)]
        public void BakedToolRuntimeSource_blocks_restricted_targets(string target, bool expectedBlocked)
        {
            Assert.Equal(expectedBlocked, BakedToolRuntimeSource.IsBlockedRuntimeTarget(target));
        }

        [Fact]
        public void RuntimeOptions_forward_and_tighten_toolbaker_and_adaptive_bake_policies()
        {
            var serverDisabled = new RvtMcpConfig { EnableToolbaker = false, EnableAdaptiveBake = false };
            var pluginDefault = new RvtMcpConfig();
            var merged = pluginDefault.WithRuntimeOptions(serverDisabled.ToRuntimeOptions());

            Assert.False(merged.EnableToolbakerOrDefault);
            Assert.False(merged.EnableAdaptiveBakeOrDefault);
            Assert.Contains("TOOLBAKER_DISABLED",
                ToolReadPolicy.Rejection("run_baked_tool", merged.ReadOnlyOrDefault, merged.EnableSendCodeOrDefault,
                    merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault));
            Assert.Contains("TOOLBAKER_DISABLED",
                ToolReadPolicy.Rejection("list_baked_tools", merged.ReadOnlyOrDefault, merged.EnableSendCodeOrDefault,
                    merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault));
            Assert.Contains("TOOLBAKER_DISABLED",
                ToolReadPolicy.Rejection("  list_baked_tools  ", merged.ReadOnlyOrDefault, merged.EnableSendCodeOrDefault,
                    merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault));
            Assert.Contains("ADAPTIVE_BAKE_DISABLED",
                ToolReadPolicy.Rejection("apply_bake", merged.ReadOnlyOrDefault, merged.EnableSendCodeOrDefault,
                    merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault));

            // Plugin explicit false cannot be relaxed by client runtime options.
            var pluginLocked = new RvtMcpConfig { EnableToolbaker = false, EnableAdaptiveBake = false };
            var clientRelax = new RvtMcpConfig { EnableToolbaker = true, EnableAdaptiveBake = true };
            var lockedMerged = pluginLocked.WithRuntimeOptions(clientRelax.ToRuntimeOptions());
            Assert.False(lockedMerged.EnableToolbakerOrDefault);
            Assert.False(lockedMerged.EnableAdaptiveBakeOrDefault);

            // Server CLI --enable-adaptive-bake works when plugin leaves EnableAdaptiveBake unset.
            var serverEnabled = new RvtMcpConfig { EnableAdaptiveBake = true };
            var enabledMerged = pluginDefault.WithRuntimeOptions(serverEnabled.ToRuntimeOptions());
            Assert.True(enabledMerged.EnableAdaptiveBakeOrDefault);
            Assert.Null(ToolReadPolicy.Rejection("apply_bake", enabledMerged.ReadOnlyOrDefault, enabledMerged.EnableSendCodeOrDefault,
                enabledMerged.EnableToolbakerOrDefault, enabledMerged.EnableAdaptiveBakeOrDefault));
        }

        // --- VF-02 / N-05 / N-09 / N-12: Argument safety & preview semantics ---

        [Fact]
        public async Task ToolArgumentGuard_rejects_misspelled_dry_run_on_destructive_tools_before_dispatch()
        {
            var config = new RvtMcpConfig
            {
                Toolsets = new System.Collections.Generic.List<string> { "all" },
                EnableCallLog = true,
                EnableChangeHistory = false
            };
            await using var h = await ToolArgumentGuardTests.Harness.StartAsync(config);

            var unload = await h.CallAsync("revit_unload_family", "{\"familyName\":\"Brick Standard\",\"dry_run\":true}");
            Assert.True(unload.IsError);
            Assert.StartsWith("INVALID_ARGUMENT:", unload.Data.Value<string>("error"));
            Assert.Contains("Rename 'dry_run' to 'dryRun'.", unload.Data.Value<string>("suggestion"));

            var replace = await h.CallAsync("revit_replace_family_type", "{\"fromTypeId\":\"1\",\"toTypeId\":\"2\",\"view_id\":123,\"dry_run\":true}");
            Assert.True(replace.IsError);
            Assert.StartsWith("INVALID_ARGUMENT:", replace.Data.Value<string>("error"));
            Assert.Contains("Rename 'view_id' to 'viewId'.", replace.Data.Value<string>("suggestion"));
            Assert.Contains("Rename 'dry_run' to 'dryRun'.", replace.Data.Value<string>("suggestion"));

            // Misspelled scope key on a read-only tool is also rejected.
            var readScope = await h.CallAsync("revit_get_family_instances", "{\"familyName\":\"Brick\",\"view_only\":true}");
            Assert.True(readScope.IsError);
            Assert.Contains("Rename 'view_only' to 'viewOnly'.", readScope.Data.Value<string>("suggestion"));

            Assert.Empty(h.Dispatched);
        }

        [Fact]
        public void SchemaValidator_accepts_union_string_or_integer_and_optional_null()
        {
            const string schema = @"{
                ""type"": ""object"",
                ""required"": [""from_type_id"", ""to_type_id""],
                ""properties"": {
                    ""from_type_id"": {""type"": ""string""},
                    ""to_type_id"": {""type"": ""string""},
                    ""view_id"": {""type"": [""string"", ""integer""]}
                }
            }";

            Assert.True(SchemaValidator.Validate(schema, @"{""from_type_id"":""1"",""to_type_id"":""2"",""view_id"":77}").IsValid);
            Assert.True(SchemaValidator.Validate(schema, @"{""from_type_id"":""1"",""to_type_id"":""2"",""view_id"":""77""}").IsValid);
            Assert.True(SchemaValidator.Validate(schema, @"{""from_type_id"":""1"",""to_type_id"":""2"",""view_id"":null}").IsValid);
            Assert.False(SchemaValidator.Validate(schema, @"{""from_type_id"":""1"",""to_type_id"":""2"",""view_id"":true}").IsValid);
        }

        [Fact]
        public void ResponseSizePolicyCatalog_suggests_valid_active_view_scope_for_replace_family_type()
        {
            var hint = ResponseSizePolicyCatalog.GetNarrowingHint("replace_family_type");
            Assert.Contains("scope=active_view", hint);
            Assert.DoesNotContain("scope=view`", hint);
        }

        [Fact]
        public void FailureCompletion_marks_unmodified_dry_run_as_not_started_and_not_mutated()
        {
            var dryOp = new FailureOperation { OperationId = "op-dry", Complete = true };
            FailureCompletion.Apply(dryOp, new FailureCompletionFacts
            {
                ExecutionStarted = true,
                HandlerSucceeded = true,
                IsReadOnly = false,
                IsDryRun = true,
                AnyCommittedChanges = false,
                NativeCommitted = false
            });
            Assert.Equal("not_started", dryOp.Outcome);
            Assert.Equal(false, dryOp.MutationApplied);

            // If a buggy dry_run actually committed changes, it must still report committed/true.
            var leakyOp = new FailureOperation { OperationId = "op-leak", Complete = true };
            FailureCompletion.Apply(leakyOp, new FailureCompletionFacts
            {
                ExecutionStarted = true,
                HandlerSucceeded = true,
                IsReadOnly = false,
                IsDryRun = true,
                AnyCommittedChanges = true,
                NativeCommitted = false
            });
            Assert.Equal("committed", leakyOp.Outcome);
            Assert.Equal(true, leakyOp.MutationApplied);
        }

        // --- N-02 / N-03: Unit conversion ---

        [Fact]
        public void BatchExecutor_marks_soft_failure_payload_with_error_string_as_failed()
        {
            var commands = new JArray(
                new JObject { ["command"] = "unload_family", ["params"] = new JObject { ["family_name"] = "Missing" } },
                new JObject { ["command"] = "should_not_run", ["params"] = new JObject() });

            var ranSecond = false;
            var outcome = BatchExecutor.Run(commands, continueOnError: false, (cmd, _) =>
            {
                if (cmd == "should_not_run") ranSecond = true;
                return BatchExecutor.InvokeResult.Ok(new { unloaded = false, error = "No Family found with name 'Missing'." });
            });

            Assert.False(ranSecond);
            Assert.True(outcome.AnyFailed);
            Assert.True(outcome.ShouldRollBack(continueOnError: false));
            var step = JObject.FromObject(Assert.Single(outcome.Results));
            Assert.False(step.Value<bool>("ok"));
            Assert.Contains("No Family found", step.Value<string>("error"));
        }

        [Fact]
        public void SchemaValidator_strict_mode_rejects_misspelled_dryRun_in_batch_subcommands()
        {
            const string unloadSchema = @"{
                ""type"": ""object"",
                ""properties"": {
                    ""family_name"": {""type"": ""string""},
                    ""dry_run"": {""type"": ""boolean"", ""default"": false}
                }
            }";

            var bad = SchemaValidator.Validate(
                unloadSchema,
                @"{""family_name"":""Brick"",""dryRun"":true}",
                rejectUnknownKeys: true,
                rejectSafetyScopeKeys: true);
            Assert.False(bad.IsValid);
            Assert.Contains("INVALID_ARGUMENT", bad.Error);
            Assert.Contains("Rename 'dryRun' to 'dry_run'.", bad.Suggestion);

            // Read-only sub-command mode tolerates benign extra key but still rejects safety/scope typos.
            const string readSchema = @"{
                ""type"": ""object"",
                ""properties"": {
                    ""view_only"": {""type"": ""boolean""}
                }
            }";
            Assert.True(SchemaValidator.Validate(readSchema, @"{""extra"":1}", rejectUnknownKeys: false, rejectSafetyScopeKeys: true).IsValid);
            var badScope = SchemaValidator.Validate(readSchema, @"{""viewOnly"":true}", rejectUnknownKeys: false, rejectSafetyScopeKeys: true);
            Assert.False(badScope.IsValid);
            Assert.Contains("Rename 'viewOnly' to 'view_only'.", badScope.Suggestion);
        }

        [Fact]
        public void ParameterUnitConverter_converts_m2_and_m3_correctly_to_internal_feet()
        {
            // Literal expected values: 25 m2 = 269.09776041774306 ft2; 2 m3 = 70.62933344297719 ft3.
            const double expected25M2Ft2 = 269.09776041774306;
            const double expected2M3Ft3 = 70.62933344297719;

            var areaFt2 = ParameterUnitConverter.ConvertByUnitToInternal(25.0, "area", "m2", out var areaUnit, out var areaErr);
            Assert.Null(areaErr);
            Assert.Equal("m2", areaUnit);
            Assert.Equal(expected25M2Ft2, areaFt2, precision: 6);

            var autoAreaFt2 = ParameterUnitConverter.ConvertByUnitToInternal(25.0, "area", "auto", out var autoAreaUnit, out var autoAreaErr);
            Assert.Null(autoAreaErr);
            Assert.Equal("m2", autoAreaUnit);
            Assert.Equal(expected25M2Ft2, autoAreaFt2, precision: 6);

            var volFt3 = ParameterUnitConverter.ConvertByUnitToInternal(2.0, "volume", "m3", out var volUnit, out var volErr);
            Assert.Null(volErr);
            Assert.Equal("m3", volUnit);
            Assert.Equal(expected2M3Ft3, volFt3, precision: 6);

            // Incompatible unit on typed spec must be refused (e.g. unit="mm" on Area).
            ParameterUnitConverter.ConvertByUnitToInternal(25.0, "area", "mm", out _, out var incompatibleErr);
            Assert.NotNull(incompatibleErr);
            Assert.Contains("incompatible", incompatibleErr, StringComparison.OrdinalIgnoreCase);

            // Non-finite numbers must be refused.
            ParameterUnitConverter.ConvertByUnitToInternal(double.NaN, "area", "m2", out _, out var nanErr);
            Assert.NotNull(nanErr);
            ParameterUnitConverter.ConvertByUnitToInternal(double.PositiveInfinity, "length", "mm", out _, out var infErr);
            Assert.NotNull(infErr);
        }

        [Fact]
        public void ParameterUnitConverter_unifies_plain_area_and_volume_to_m2_and_m3_across_all_writers()
        {
            const double expected25M2Ft2 = 269.09776041774306;
            const double expected2M3Ft3 = 70.62933344297719;

            // Plain "25" on area now matches across element writer and GUID writer (both = 25 m2).
            Assert.True(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "25", "area", out var plainNum, out var elemFt2, out var elemUnit, out var elemErr));
            Assert.Null(elemErr);
            Assert.Equal(25, plainNum);
            Assert.Equal("squareMeters", elemUnit);
            Assert.Equal(expected25M2Ft2, elemFt2, precision: 6);

            Assert.True(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "25", "area", "auto", out var guidFt2, out var guidUnit, out var guidErr));
            Assert.Null(guidErr);
            Assert.Equal("m2", guidUnit);
            Assert.Equal(expected25M2Ft2, guidFt2, precision: 6);

            // GUID writer also accepts explicit unit suffixes ("25 m2", "25m²", "25000000 mm2").
            Assert.True(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "25 m2", "area", "auto", out var guidSuffixFt2, out var guidSuffixUnit, out var guidSuffixErr));
            Assert.Null(guidSuffixErr);
            Assert.Equal("m2", guidSuffixUnit);
            Assert.Equal(expected25M2Ft2, guidSuffixFt2, precision: 6);

            Assert.True(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "25000000 mm2", "area", "auto", out var guidMm2Ft2, out var guidMm2Unit, out var guidMm2Err));
            Assert.Null(guidMm2Err);
            Assert.Equal("mm2", guidMm2Unit);
            Assert.Equal(expected25M2Ft2, guidMm2Ft2, precision: 5);

            // Conflicting inline suffix vs unit parameter fails cleanly.
            Assert.False(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "25 m2", "area", "mm2", out _, out _, out var conflictErr));
            Assert.Contains("Conflicting", conflictErr, StringComparison.OrdinalIgnoreCase);

            // Explicit mm2 override on element writer still converts mm2 cleanly.
            Assert.True(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "25000000 mm2", "area", out _, out var elemMm2Ft2, out var elemMm2Unit, out _));
            Assert.Equal("squareMillimeters", elemMm2Unit);
            Assert.Equal(expected25M2Ft2, elemMm2Ft2, precision: 5);

            // Plain volume = m3.
            Assert.True(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "2", "volume", out _, out var volFt3, out var volUnit, out _));
            Assert.Equal("cubicMeters", volUnit);
            Assert.Equal(expected2M3Ft3, volFt3, precision: 6);

            // Non-finite strings ("NaN", "Infinity", "1e400") are refused.
            Assert.False(ParameterUnitConverter.TryParseAndConvertElementParameterDouble("NaN", "area", out _, out _, out _, out _));
            Assert.False(ParameterUnitConverter.TryParseAndConvertElementParameterDouble("1e400", "area", out _, out _, out _, out _));
            Assert.False(ParameterUnitConverter.TryParseAndConvertByGuidDouble("Infinity", "area", "m2", out _, out _, out _));

            // Incompatible unit suffix fails cleanly.
            Assert.False(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "45 deg", "area", out _, out _, out _, out var badErr));
            Assert.Contains("incompatible", badErr, StringComparison.OrdinalIgnoreCase);
        }

        // --- VF-07 & VF-09: Ghost execution on disconnect & Raise rejection ---

        [Fact]
        public async Task TransportResponseWriter_Dispose_cancels_queued_requests_so_they_never_start()
        {
            using var ms = new MemoryStream();
            var sw = new StreamWriter(ms, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            TaskCompletionSource<string> queuedTcs = null;
            TaskCompletionSource<string> startedTcs = null;

            using (var writer = new TransportResponseWriter(sw))
            {
                writer.Dispatch(new JObject
                {
                    ["id"] = "req-started",
                    ["command"] = "get_current_view_info",
                    ["timeout_seconds"] = 60
                }, "{}", (_, tcs) =>
                {
                    startedTcs = tcs;
                    Assert.True(PendingRequestLifecycle.For(tcs).TryStart());
                });

                writer.Dispatch(new JObject
                {
                    ["id"] = "req-queued",
                    ["command"] = "create_text_note",
                    ["failure_protocol"] = 1,
                    ["timeout_seconds"] = 60
                }, "{}", (_, tcs) => queuedTcs = tcs);
            } // Dispose simulates client disconnect

            Assert.NotNull(queuedTcs);
            Assert.NotNull(startedTcs);

            // Queued request must be cancelled immediately so Revit never starts it later.
            Assert.False(PendingRequestLifecycle.For(queuedTcs).TryStart());
            Assert.True(queuedTcs.Task.IsCompleted);
            var payload = JObject.Parse(await queuedTcs.Task);
            Assert.Equal("REVIT_REQUEST_NOT_STARTED", payload.Value<string>("error"));
            Assert.Equal("not_started", payload["_operation"]?.Value<string>("outcome"));

            // Already-started request must remain uncancelled so it can complete cleanly.
            Assert.False(startedTcs.Task.IsCompleted);
            startedTcs.TrySetResult("{\"id\":\"req-started\",\"success\":true}");
        }

        [Fact]
        public async Task PendingRequestLifecycle_FailRaiseRejected_completes_immediately_as_not_started()
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var lifecycle = PendingRequestLifecycle.For(tcs);
            lifecycle.Configure("req-denied", null, null);

            Assert.True(lifecycle.FailRaiseRejected("Denied"));
            Assert.False(lifecycle.TryStart());
            Assert.True(tcs.Task.IsCompleted);

            var payload = JObject.Parse(await tcs.Task);
            Assert.Equal("REVIT_REQUEST_NOT_STARTED", payload.Value<string>("error"));
            Assert.Contains("Denied", payload.Value<string>("message"));
            Assert.Equal("not_started", payload["_operation"]?.Value<string>("outcome"));
        }

        // --- VF-05 / VF-08 / N-10 / N-15: BoundedLineReader, non-JSON drop, Pipe PID ---

        [Fact]
        public void BoundedLineReader_counts_utf8_bytes_and_carriage_returns()
        {
            // Repeated '\r' beyond maxBytes must overflow (N-15).
            using (var crReader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(new string('\r', 20) + "ok\n"))))
            {
                var line = BoundedLineReader.ReadLine(crReader, 10, out var overflow);
                Assert.True(overflow);
                Assert.Null(line);
            }

            // 4 CJK characters = 12 UTF-8 bytes -> overflows a 10-byte cap (VF-08 #2).
            using (var utf8Reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("中文测试\n")), Encoding.UTF8))
            {
                var line = BoundedLineReader.ReadLine(utf8Reader, 10, out var overflow);
                Assert.True(overflow);
                Assert.Null(line);
            }

            // 3 CJK characters = 9 UTF-8 bytes -> fits a 10-byte cap.
            using (var utf8Fit = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("中文测\r\n")), Encoding.UTF8))
            {
                var line = BoundedLineReader.ReadLine(utf8Fit, 10, out var overflow);
                Assert.False(overflow);
                Assert.Equal("中文测", line);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Transport_drops_connection_immediately_on_non_json_frame(bool usePipe)
        {
            var dir = Path.Combine(Path.GetTempPath(), "rvt-nonjson-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var pipeName = "rvtmcp-nonjson-" + Guid.NewGuid().ToString("N");
            using ITransportServer server = usePipe
                ? new PipeTransportServer(dir, _ => { }, pipeName)
                : new TcpTransportServer(dir, _ => { });
            try
            {
                server.Start((_, tcs) => tcs.TrySetResult("{\"success\":true}"));
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

                Stream stream;
                IDisposable clientOwner;
                if (usePipe)
                {
                    var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(3000, cts.Token);
                    stream = pipe;
                    clientOwner = pipe;
                }
                else
                {
                    var tcp = new TcpClient();
                    await tcp.ConnectAsync(IPAddress.Loopback, ((TcpTransportServer)server).Port, cts.Token);
                    stream = tcp.GetStream();
                    clientOwner = tcp;
                }

                using (clientOwner)
                using (var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true))
                {
                    var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                    try
                    {
                        await writer.WriteLineAsync("POST / HTTP/1.1");
                    }
                    finally
                    {
                        // The server deliberately drops this connection on non-JSON input;
                        // disposing the writer flushes the pipe, which may already be broken.
                        try { writer.Dispose(); } catch (IOException) { }
                    }

                    var eof = await reader.ReadLineAsync(cts.Token);
                    Assert.Null(eof);
                }
            }
            finally
            {
                server.Stop();
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task Pipe_security_verifies_local_client_and_server_pid()
        {
            Assert.True(ToolGateway.ClientPipeOptions.HasFlag(PipeOptions.CurrentUserOnly));
            Assert.True(ToolGateway.ClientPipeOptions.HasFlag(PipeOptions.Asynchronous));

            var pipeName = "rvtmcp-pidcheck-" + Guid.NewGuid().ToString("N");
            using var serverPipe = PipeTransportServer.CreatePipe(pipeName);
            using var clientPipe = ToolGateway.CreatePipeClient(pipeName);

            var acceptTask = serverPipe.WaitForConnectionAsync();
            await clientPipe.ConnectAsync(3000);
            await acceptTask.WaitAsync(TimeSpan.FromSeconds(3));

            Assert.True(PipeTransportServer.IsLocalPipeClient(serverPipe.SafePipeHandle));
            Assert.True(ToolGateway.VerifyPipeServerPid(clientPipe, Environment.ProcessId, out var actualPid));
            Assert.Equal((uint)Environment.ProcessId, actualPid);
            Assert.False(ToolGateway.VerifyPipeServerPid(clientPipe, Environment.ProcessId + 1, out _));
        }

        [Fact]
        public void Ipc_mutex_names_use_local_session_namespace_and_lock_cleanly()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "rvt-mutex-test-" + Guid.NewGuid().ToString("N"));
            var discoveryName = DiscoveryCoordination.Name(tempDir, "2027");
            var logPath = Path.Combine(tempDir, "mcp-calls.jsonl");
            var logMutexName = BoundedLogFile.MutexName(logPath);

            Assert.DoesNotContain(@"Global\", discoveryName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"Global\", logMutexName, StringComparison.OrdinalIgnoreCase);

            if (Path.DirectorySeparatorChar == '\\')
            {
                Assert.StartsWith(@"Local\RvtMcp.Discovery.", discoveryName, StringComparison.Ordinal);
                Assert.StartsWith(@"Local\RvtMcp.Log.", logMutexName, StringComparison.Ordinal);
                Assert.Equal(discoveryName, DiscoveryCoordination.Name(tempDir.ToUpperInvariant(), "2027"));
                Assert.Equal(logMutexName, BoundedLogFile.MutexName(logPath.ToUpperInvariant()));
            }
            else
            {
                Assert.StartsWith("RvtMcp.Discovery.", discoveryName, StringComparison.Ordinal);
                Assert.StartsWith("RvtMcp.Log.", logMutexName, StringComparison.Ordinal);
            }

            var discoveryRan = false;
            DiscoveryCoordination.Run(discoveryName, () => discoveryRan = true);
            Assert.True(discoveryRan);

            var logLockResult = BoundedLogFile.WithLock(logPath, () => 42);
            Assert.Equal(42, logLockResult);

            // Prove real mutual exclusion on the Local\ kernel mutex across threads.
            using var held = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var holder = new Thread(() =>
            {
                using var external = new Mutex(false, logMutexName);
                var owned = external.WaitOne(2000);
                try
                {
                    if (owned)
                    {
                        held.Set();
                        release.Wait(5000);
                    }
                }
                finally
                {
                    if (owned) external.ReleaseMutex();
                }
            }) { IsBackground = true };
            holder.Start();
            try
            {
                Assert.True(held.Wait(2000));
                Assert.Throws<TimeoutException>(() => BoundedLogFile.WithLock(logPath, () => 1, timeoutMilliseconds: 50));
            }
            finally
            {
                release.Set();
                Assert.True(holder.Join(5000));
            }
        }

        [Fact]
        public void ScriptReferences_caches_metadata_references_for_repeated_paths()
        {
            var path = typeof(object).Assembly.Location;
            var first = ScriptReferences.FromPaths(new[] { path }, out var skipped1);
            var second = ScriptReferences.FromPaths(new[] { path }, out var skipped2);

            Assert.Empty(skipped1);
            Assert.Empty(skipped2);
            Assert.Single(first);
            Assert.Single(second);
            Assert.Same(first[0], second[0]);
        }
    }

    [CollectionDefinition("CollectibleAssemblyUnload", DisableParallelization = true)]
    public class CollectibleAssemblyUnloadCollection
    {
    }

    [Collection("CollectibleAssemblyUnload")]
    public class SendCodeAssemblyUnloadTests
    {
        // --- VF-01: Collectible ALC unload & caching ---

        [Fact]
        public void SendCodeAssemblyLoader_unloads_collectible_context_and_detaches_dynamic_return_object()
        {
            var source = @"
public static class DynamicSample
{
    public static object Run() => new { answer = 42, label = ""ok"" };
}";
            var refs = new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location)
            };
            var compilation = CSharpCompilation.Create(
                "CollectibleTest_" + Guid.NewGuid().ToString("N"),
                new[] { CSharpSyntaxTree.ParseText(source) },
                refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            byte[] dllBytes;
            using (var ms = new MemoryStream())
            {
                var emit = compilation.Emit(ms);
                Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
                dllBytes = ms.ToArray();
            }

            object result = RunInCollectible(dllBytes, out var alcRef);
            var json = Assert.IsType<JObject>(result);
            Assert.Equal(42, json.Value<int>("answer"));
            Assert.Equal("ok", json.Value<string>("label"));

            WaitForUnload(alcRef);
            Assert.False(alcRef.IsAlive);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object RunInCollectible(byte[] dllBytes, out WeakReference alcRef)
        {
            return SendCodeAssemblyLoader.ExecuteCollectible(dllBytes, assembly =>
            {
                var type = assembly.GetType("DynamicSample");
                var method = type!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
                return method.Invoke(null, null);
            }, out alcRef);
        }

        [Fact]
        public void SendCodeAssemblyLoader_preserves_numeric_enums_unloads_container_anons_and_bounds_wrapper_graphs()
        {
            var source = @"
using System;
using System.Collections.Generic;
public sealed class WrapperNode
{
    public WrapperNode Left => new WrapperNode();
    public WrapperNode Right => new WrapperNode();
}
public static class DynamicSample
{
    public static object RunEnum() => new { day = DayOfWeek.Monday };
    public static object RunList() => new List<object> { new { id = 1 }, new { id = 2 } };
    public static object RunDict() => new Dictionary<string, object> { [""item""] = new { id = 3 } };
    public static object RunGraph() => new WrapperNode();
}";
            var refs = new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Collections.Generic.List<object>).Assembly.Location),
                MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location)
            };
            var compilation = CSharpCompilation.Create(
                "CollectibleComplexTest_" + Guid.NewGuid().ToString("N"),
                new[] { CSharpSyntaxTree.ParseText(source) },
                refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            byte[] dllBytes;
            using (var ms = new MemoryStream())
            {
                var emit = compilation.Emit(ms);
                Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
                dllBytes = ms.ToArray();
            }

            // 1. Enum inside anonymous object must serialize as integer (1), matching Newtonsoft.Json / Revit 2022.
            var enumResult = Assert.IsType<JObject>(RunNamedInCollectible(dllBytes, "RunEnum", out var enumAlc));
            Assert.Equal(JTokenType.Integer, enumResult["day"]!.Type);
            Assert.Equal(1, enumResult.Value<int>("day"));

            // 2. List<object> holding anonymous objects must detach and unload cleanly.
            var listResult = Assert.IsType<JArray>(RunNamedInCollectible(dllBytes, "RunList", out var listAlc));
            Assert.Equal(2, listResult.Count);
            Assert.Equal(2, listResult[1].Value<int>("id"));

            // 3. Dictionary<string, object> holding anonymous objects must detach and unload cleanly.
            var dictResult = Assert.IsType<JObject>(RunNamedInCollectible(dllBytes, "RunDict", out var dictAlc));
            Assert.Equal(3, dictResult["item"]!.Value<int>("id"));

            // 4. Exponential wrapper graph must terminate quickly under node budget (no UI hang).
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var graphResult = RunNamedInCollectible(dllBytes, "RunGraph", out var graphAlc);
            sw.Stop();
            Assert.NotNull(graphResult);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "Graph walk took too long: " + sw.Elapsed);

            foreach (var r in new[] { enumAlc, listAlc, dictAlc, graphAlc })
            {
                WaitForUnload(r);
                Assert.False(r.IsAlive);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object RunNamedInCollectible(byte[] dllBytes, string methodName, out WeakReference alcRef)
        {
            return SendCodeAssemblyLoader.ExecuteCollectible(dllBytes, assembly =>
            {
                var type = assembly.GetType("DynamicSample");
                var method = type!.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)!;
                return method.Invoke(null, null);
            }, out alcRef);
        }

        private static void WaitForUnload(WeakReference alcRef)
        {
            for (int i = 0; i < 20 && alcRef.IsAlive; i++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                if (alcRef.IsAlive)
                    Thread.Sleep(15);
            }
        }
    }
}
