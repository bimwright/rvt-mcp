using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    // Health_reports_config_corrupt_when_server_config_is_corrupt swaps ServerState.Config.
    [Collection("ServerStateConfig")]
    public class RvtMcpConfigTests
    {
        private static System.Func<string, string> EnvLookup(Dictionary<string, string> map) =>
            name => map.TryGetValue(name, out var v) ? v : null;

        // --- ParseBool -----------------------------------------------------

        [Theory]
        [InlineData("1", true)]
        [InlineData("true", true)]
        [InlineData("TRUE", true)]
        [InlineData("yes", true)]
        [InlineData("0", false)]
        [InlineData("false", false)]
        [InlineData("FALSE", false)]
        [InlineData("no", false)]
        public void ParseBool_RecognizedValues_ReturnExpected(string input, bool expected)
        {
            Assert.Equal(expected, RvtMcpConfig.ParseBool(input));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("garbage")]
        [InlineData("2")]
        public void ParseBool_UnrecognizedValues_ReturnNull(string input)
        {
            Assert.Null(RvtMcpConfig.ParseBool(input));
        }

        // --- ParseCsv ------------------------------------------------------

        [Fact]
        public void ParseCsv_SimpleList_Split()
        {
            var result = RvtMcpConfig.ParseCsv("query,create,view");
            Assert.Equal(new[] { "query", "create", "view" }, result);
        }

        [Fact]
        public void ParseCsv_TrimsWhitespaceAndDropsEmpties()
        {
            var result = RvtMcpConfig.ParseCsv(" query ,, view ,");
            Assert.Equal(new[] { "query", "view" }, result);
        }

        // --- ApplyCliArgs --------------------------------------------------

        [Fact]
        public void ApplyCliArgs_StringArgConsumesNext()
        {
            var config = new RvtMcpConfig();
            RvtMcpConfig.ApplyCliArgs(config, new[] { "--target", "2025" });
            Assert.Equal("2025", config.Target);
        }

        [Fact]
        public void ApplyCliArgs_ToolsetsParsedAsCsv()
        {
            var config = new RvtMcpConfig();
            RvtMcpConfig.ApplyCliArgs(config, new[] { "--toolsets", "query,view" });
            Assert.Equal(new[] { "query", "view" }, config.Toolsets);
        }

        [Fact]
        public void ApplyCliArgs_BooleanFlagsSetTrue()
        {
            var config = new RvtMcpConfig();
            RvtMcpConfig.ApplyCliArgs(config,
                new[]
                {
                    "--read-only",
                    "--allow-lan-bind",
                    "--enable-toolbaker",
                    "--enable-adaptive-bake",
                    "--cache-send-code-bodies",
                });
            Assert.True(config.ReadOnly);
            Assert.True(config.AllowLanBind);
            Assert.True(config.EnableToolbaker);
            Assert.True(config.EnableAdaptiveBake);
            Assert.True(config.CacheSendCodeBodies);
        }

        [Fact]
        public void User_skills_default_on_and_turn_off_from_cli_env_or_json()
        {
            Assert.True(new RvtMcpConfig().EnableUserSkillsOrDefault);

            var cli = new RvtMcpConfig();
            RvtMcpConfig.ApplyCliArgs(cli, new[] { "--disable-user-skills" });
            Assert.False(cli.EnableUserSkillsOrDefault);
            RvtMcpConfig.ApplyCliArgs(cli, new[] { "--enable-user-skills" });
            Assert.True(cli.EnableUserSkillsOrDefault);

            var env = new RvtMcpConfig();
            RvtMcpConfig.ApplyEnvVars(env, name => name == RvtMcpConfig.EnvEnableUserSkills ? "0" : null, null, allowPersistenceWriteBack: false);
            Assert.False(env.EnableUserSkillsOrDefault);

            var json = JsonConvert.DeserializeObject<RvtMcpConfig>("{\"enableUserSkills\": false}")!;
            Assert.False(json.EnableUserSkillsOrDefault);
        }

        [Fact]
        public void Disable_update_check_defaults_false_and_follows_cli_env_json_precedence()
        {
            Assert.False(new RvtMcpConfig().DisableUpdateCheckOrDefault);

            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "{\"disableUpdateCheck\": true}");
                var fromJson = RvtMcpConfig.Load(null, path, EnvLookup(new Dictionary<string, string>()));
                Assert.True(fromJson.DisableUpdateCheckOrDefault);

                var envOverride = RvtMcpConfig.Load(null, path, EnvLookup(new Dictionary<string, string>
                {
                    [RvtMcpConfig.EnvDisableUpdateCheck] = "0",
                }));
                Assert.False(envOverride.DisableUpdateCheckOrDefault);

                var cliOverride = RvtMcpConfig.Load(new[] { "--disable-update-check" }, path, EnvLookup(new Dictionary<string, string>
                {
                    [RvtMcpConfig.EnvDisableUpdateCheck] = "0",
                }));
                Assert.True(cliOverride.DisableUpdateCheckOrDefault);

                var cliEnable = RvtMcpConfig.Load(new[] { "--enable-update-check" }, path, EnvLookup(new Dictionary<string, string>
                {
                    [RvtMcpConfig.EnvDisableUpdateCheck] = "1",
                }));
                Assert.False(cliEnable.DisableUpdateCheckOrDefault);

                // Non-boolean disableUpdateCheck fails closed (corrupt config also disables update checks)
                File.WriteAllText(path, "{\"disableUpdateCheck\": \"true\"}");
                var corrupt = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.NotNull(corrupt);
                Assert.True(corrupt.IsConfigCorrupt);
                Assert.True(corrupt.DisableUpdateCheckOrDefault);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void ApplyCliArgs_DisableToolbakerSetsFalse()
        {
            var config = new RvtMcpConfig();
            RvtMcpConfig.ApplyCliArgs(config, new[] { "--disable-toolbaker" });
            Assert.False(config.EnableToolbaker);
        }

        [Fact]
        public void ApplyCliArgs_AdaptiveBakeDisableFlagsSetFalse()
        {
            var config = new RvtMcpConfig
            {
                EnableAdaptiveBake = true,
                CacheSendCodeBodies = true,
            };
            RvtMcpConfig.ApplyCliArgs(config, new[] { "--disable-adaptive-bake", "--no-cache-send-code-bodies" });
            Assert.False(config.EnableAdaptiveBake);
            Assert.False(config.CacheSendCodeBodies);
        }

        [Fact]
        public void ApplyCliArgs_UnknownFlagsIgnored()
        {
            var config = new RvtMcpConfig();
            RvtMcpConfig.ApplyCliArgs(config, new[] { "--weird-flag", "positional" });
            Assert.Null(config.Target);
            Assert.Null(config.ReadOnly);
        }

        // --- ApplyEnvVars --------------------------------------------------

        [Fact]
        public void ApplyEnvVars_AllFieldsPopulated()
        {
            var config = new RvtMcpConfig();
            RvtMcpConfig.ApplyEnvVars(config, EnvLookup(new Dictionary<string, string>
            {
                [RvtMcpConfig.EnvTarget] = "2027",
                [RvtMcpConfig.EnvToolsets] = "query,create",
                [RvtMcpConfig.EnvReadOnly] = "true",
                [RvtMcpConfig.EnvAllowLanBind] = "1",
                [RvtMcpConfig.EnvEnableToolbaker] = "false",
                [RvtMcpConfig.EnvEnableAdaptiveBake] = "true",
                [RvtMcpConfig.EnvCacheSendCodeBodies] = "1",
                [RvtMcpConfig.EnvEnableToast] = "true",
            }));
            Assert.Equal("2027", config.Target);
            Assert.Equal(new[] { "query", "create" }, config.Toolsets);
            Assert.True(config.ReadOnly);
            Assert.True(config.AllowLanBind);
            Assert.False(config.EnableToolbaker);
            Assert.True(config.EnableAdaptiveBake);
            Assert.True(config.CacheSendCodeBodies);
            Assert.True(config.EnableToast);
        }

        [Fact]
        public void ApplyEnvVars_UnsetVarsLeaveFieldUnchanged()
        {
            var config = new RvtMcpConfig { Target = "2023" };
            RvtMcpConfig.ApplyEnvVars(config, EnvLookup(new Dictionary<string, string>()));
            Assert.Equal("2023", config.Target);
            Assert.Null(config.ReadOnly);
        }

        // --- LoadFromJsonFile ---------------------------------------------

        [Fact]
        public void LoadFromJsonFile_MissingFile_ReturnsNull()
        {
            var result = RvtMcpConfig.LoadFromJsonFile(Path.Combine(Path.GetTempPath(), "definitely-missing.json"));
            Assert.Null(result);
        }

        [Theory]
        [InlineData("{not-valid-json")]
        [InlineData("[]")]
        [InlineData("[{\"id\":1}]")]
        [InlineData("\"just a string\"")]
        [InlineData("42")]
        [InlineData("true")]
        [InlineData("null")]
        [InlineData("")]
        [InlineData("   \r\n  ")]
        [InlineData("element_id,Mark\n101,W1\n")]
        [InlineData("{} trailing")]
        [InlineData("{}{}")]
        [InlineData("{\"readOnly\":true,\"readOnly\":false}")]
        [InlineData("{\"enableSendCode\":false,\"EnableSendCode\":true}")]
        [InlineData("{\"readOnly\":\"not-a-bool\"}")]
        [InlineData("{\"readOnly\":\"false\"}")]
        [InlineData("{\"readOnly\":0}")]
        [InlineData("{\"enableSendCode\":\"true\"}")]
        [InlineData("{\"enableToolbaker\":1}")]
        [InlineData("{\"enableAdaptiveBake\":\"1\"}")]
        [InlineData("{\"allowLanBind\":1}")]
        [InlineData("{\"toolsets\":\"all\"}")]
        [InlineData("{\"responseWarnBytes\":500}")]
        [InlineData("{\"responseWarnBytes\":900000,\"responseBudgetBytes\":700000}")]
        [InlineData("{\"responseWarnBytes\":99999999999999999999999}")]
        public void LoadFromJsonFile_CorruptOrNonObjectJson_FailsClosed(string content)
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, content);
                var config = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.NotNull(config);
                Assert.True(config.IsConfigCorrupt);
                Assert.Contains("CONFIG_CORRUPT", config.ConfigLoadError);
                Assert.Equal(config.ConfigLoadError, BakeRedactor.RedactForBake(config.ConfigLoadError));
                Assert.True(config.ReadOnlyOrDefault);
                Assert.False(config.EnableSendCodeOrDefault);
                Assert.False(config.EnableToolbakerOrDefault);
                Assert.False(config.EnableAdaptiveBakeOrDefault);
                Assert.False(config.AllowLanBindOrDefault);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void LoadFromJsonFile_EmptyJsonObject_SucceedsWithDefaults()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "{}");
                var config = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.NotNull(config);
                Assert.False(config.IsConfigCorrupt);
                Assert.Null(config.ConfigLoadError);
                Assert.False(config.ReadOnlyOrDefault);
                Assert.True(config.EnableSendCodeOrDefault);
                Assert.True(config.EnableToolbakerOrDefault);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void LoadFromJsonFile_LockedOrUnreadableFile_FailsClosed()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "{\"readOnly\":true}");
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var config = RvtMcpConfig.LoadFromJsonFile(path);
                    Assert.NotNull(config);
                    Assert.True(config.IsConfigCorrupt);
                    Assert.Contains("CONFIG_CORRUPT", config.ConfigLoadError);
                    Assert.Equal(config.ConfigLoadError, BakeRedactor.RedactForBake(config.ConfigLoadError));
                    Assert.True(config.ReadOnlyOrDefault);
                    Assert.False(config.EnableSendCodeOrDefault);
                    Assert.False(config.EnableToolbakerOrDefault);
                }
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void TypeCorruptConfig_IsNotMutatedOrUnlockedByCliOrTrySave()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvtmcp-type-corrupt-" + Path.GetRandomFileName() + ".json");
            const string original = "{\"readOnly\":\"not-a-bool\",\"enableToast\":\"bad\"}";
            try
            {
                File.WriteAllText(path, original);

                var loaded = RvtMcpConfig.Load(
                    new[] { "--persist-send-code-bodies", "--enable-send-code" },
                    path,
                    EnvLookup(new Dictionary<string, string>
                    {
                        [RvtMcpConfig.EnvPersistSendCodeBodies] = "true",
                    }));

                Assert.True(loaded.IsConfigCorrupt);
                Assert.False(loaded.IsPersistSendCodeBodiesActive());
                Assert.Equal(original, File.ReadAllText(path));

                Assert.False(RvtMcpConfig.TrySaveEnableToast(true, out var saveError, path));
                Assert.False(string.IsNullOrWhiteSpace(saveError));
                Assert.Equal(original, File.ReadAllText(path));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task Health_reports_config_corrupt_when_server_config_is_corrupt()
        {
            var prevConfig = RvtMcp.Server.ServerState.Config;
            var prevSend = RvtMcp.Server.ToolGateway.SendOverride;
            try
            {
                RvtMcp.Server.ServerState.Config = RvtMcpConfig.CreateFailClosed("CONFIG_CORRUPT: configuration file is not valid JSON.");
                RvtMcp.Server.ToolGateway.SendOverride = (cmd, _, _) =>
                    System.Threading.Tasks.Task.FromResult(Newtonsoft.Json.Linq.JObject.Parse("{\"ok\":true}"));

                var result = await RvtMcp.Server.HealthTools.Probe(
                    checkUpdates: false,
                    System.Threading.CancellationToken.None,
                    new RvtMcp.Server.ReleaseUpdateCheck(),
                    new Newtonsoft.Json.Linq.JObject());

                var textBlock = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(result.Content[0]);
                var payload = Newtonsoft.Json.Linq.JObject.Parse(textBlock.Text);
                Assert.Equal(true, payload["config"]?.Value<bool>("corrupt"));
                Assert.Equal("CONFIG_CORRUPT", payload["config"]?.Value<string>("code"));
            }
            finally
            {
                RvtMcp.Server.ServerState.Config = prevConfig;
                RvtMcp.Server.ToolGateway.SendOverride = prevSend;
            }
        }

        [Fact]
        public void LoadFromJsonFile_ValidUtf8Bom_Succeeds()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "{\"readOnly\":true}", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                var config = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.NotNull(config);
                Assert.False(config.IsConfigCorrupt);
                Assert.True(config.ReadOnlyOrDefault);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void LoadFromJsonFile_DirectoryAtConfigPath_FailsClosed()
        {
            var dir = Path.Combine(Path.GetTempPath(), "rvtmcp-corrupt-dir-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                var config = RvtMcpConfig.LoadFromJsonFile(dir);
                Assert.NotNull(config);
                Assert.True(config.IsConfigCorrupt);
                Assert.True(config.ReadOnlyOrDefault);
                Assert.False(config.EnableSendCodeOrDefault);
            }
            finally { Directory.Delete(dir, recursive: true); }
        }

        [Fact]
        public void Load_And_LoadReadOnly_CorruptConfig_CannotBeRelaxedByEnvCliOrRuntimeOptions()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "element_id,Mark\n1,D1\n");
                var relaxEnv = EnvLookup(new Dictionary<string, string>
                {
                    [RvtMcpConfig.EnvReadOnly] = "false",
                    [RvtMcpConfig.EnvEnableSendCode] = "true",
                    [RvtMcpConfig.EnvEnableToolbaker] = "true",
                    [RvtMcpConfig.EnvEnableAdaptiveBake] = "true",
                    [RvtMcpConfig.EnvAllowLanBind] = "true",
                });
                var relaxCli = new[]
                {
                    "--enable-send-code",
                    "--enable-toolbaker",
                    "--enable-adaptive-bake",
                    "--allow-lan-bind",
                };

                var loaded = RvtMcpConfig.Load(relaxCli, path, relaxEnv);
                Assert.True(loaded.IsConfigCorrupt);
                Assert.True(loaded.ReadOnlyOrDefault);
                Assert.False(loaded.EnableSendCodeOrDefault);
                Assert.False(loaded.EnableToolbakerOrDefault);
                Assert.False(loaded.EnableAdaptiveBakeOrDefault);
                Assert.False(loaded.AllowLanBindOrDefault);

                var readOnlyLoaded = RvtMcpConfig.LoadReadOnly(path, relaxEnv);
                var openRuntime = new RvtMcpConfig
                {
                    ReadOnly = false,
                    EnableSendCode = true,
                    EnableToolbaker = true,
                    EnableAdaptiveBake = true,
                };
                var merged = readOnlyLoaded.WithRuntimeOptions(openRuntime);
                Assert.True(merged.IsConfigCorrupt);
                Assert.True(merged.ReadOnlyOrDefault);
                Assert.False(merged.EnableSendCodeOrDefault);
                Assert.False(merged.EnableToolbakerOrDefault);
                Assert.False(merged.EnableAdaptiveBakeOrDefault);

                Assert.Contains("CONFIG_CORRUPT", ToolReadPolicy.Rejection("create_level", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));
                Assert.Contains("CONFIG_CORRUPT", ToolReadPolicy.Rejection("send_code_to_revit", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));
                Assert.Contains("CONFIG_CORRUPT", ToolReadPolicy.Rejection("run_baked_tool", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));
                Assert.Contains("CONFIG_CORRUPT", ToolReadPolicy.Rejection("apply_bake", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));
                Assert.Contains("CONFIG_CORRUPT", ToolReadPolicy.Rejection("batch_execute", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));
                Assert.Contains("CONFIG_CORRUPT", ToolReadPolicy.Rejection("open_model", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));
                Assert.Contains("CONFIG_CORRUPT", ToolReadPolicy.Rejection("list_baked_tools", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));
                Assert.Null(ToolReadPolicy.Rejection("get_document_state", merged.ReadOnlyOrDefault,
                    merged.EnableSendCodeOrDefault, merged.EnableToolbakerOrDefault, merged.EnableAdaptiveBakeOrDefault, merged.IsConfigCorrupt));

                // Server toolset/catalog resolution drops toolbaker and write tools under corrupt config.
                var toolsets = RvtMcp.Server.ToolsetFilter.Resolve(loaded);
                Assert.DoesNotContain("toolbaker", toolsets);
                var catalog = RvtMcp.Server.ServerToolCatalogBuilder.Build(toolsets, loaded);
                Assert.DoesNotContain(catalog.Tools, t => t.McpName == "revit_send_code_to_revit" || t.McpName == "revit_batch_execute" || t.McpName == "revit_run_baked_tool");
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void LoadFromJsonFile_ValidJson_PopulatesFields()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, @"{
                    ""target"":""2024"",
                    ""toolsets"":[""query"",""view""],
                    ""readOnly"":true,
                    ""enableToolbaker"":false,
                    ""enableAdaptiveBake"":true,
                    ""cacheSendCodeBodies"":true
                }");
                var config = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.NotNull(config);
                Assert.Equal("2024", config.Target);
                Assert.Equal(new[] { "query", "view" }, config.Toolsets);
                Assert.True(config.ReadOnly);
                Assert.Null(config.AllowLanBind); // absent → null
                Assert.False(config.EnableToolbaker);
                Assert.True(config.EnableAdaptiveBake);
                Assert.True(config.CacheSendCodeBodies);
            }
            finally { File.Delete(path); }
        }

        // --- Load (end-to-end precedence: CLI > env > JSON) ----------------

        [Fact]
        public void Load_CliOverridesEnvOverridesJson()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, @"{""target"":""2022"",""readOnly"":false}");

                var env = EnvLookup(new Dictionary<string, string>
                {
                    [RvtMcpConfig.EnvTarget]    = "2025",
                    [RvtMcpConfig.EnvReadOnly]  = "true",
                });

                var cli = new[] { "--target", "2027" }; // CLI only overrides target

                var config = RvtMcpConfig.Load(cli, path, env);

                Assert.Equal("2027", config.Target);   // CLI wins
                Assert.True(config.ReadOnly);          // env wins (CLI didn't set)
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Load_NoArgs_SkipsCliLayer()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, @"{""target"":""2024""}");
                var config = RvtMcpConfig.Load(args: null, configFilePath: path, envLookup: EnvLookup(new Dictionary<string, string>()));
                Assert.Equal("2024", config.Target);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Load_NoSourcesAtAll_ReturnsDefaults()
        {
            var config = RvtMcpConfig.Load(
                args: System.Array.Empty<string>(),
                configFilePath: Path.Combine(Path.GetTempPath(), "never-exists.json"),
                envLookup: EnvLookup(new Dictionary<string, string>()));
            Assert.Null(config.Target);
            Assert.Null(config.Toolsets);
            Assert.False(config.ReadOnlyOrDefault);
            Assert.False(config.AllowLanBindOrDefault);
            Assert.True(config.EnableToolbakerOrDefault); // default ON per aspect #5
            Assert.False(config.EnableAdaptiveBakeOrDefault);
            Assert.False(config.CacheSendCodeBodiesOrDefault);
            Assert.True(config.EnableToastOrDefault);
        }

        // --- OrDefault accessors ------------------------------------------

        [Fact]
        public void OrDefault_UnsetFieldsFallToCodeDefaults()
        {
            var config = new RvtMcpConfig();
            Assert.False(config.ReadOnlyOrDefault);
            Assert.False(config.AllowLanBindOrDefault);
            Assert.True(config.EnableToolbakerOrDefault);
            Assert.False(config.EnableAdaptiveBakeOrDefault);
            Assert.False(config.CacheSendCodeBodiesOrDefault);
            Assert.True(config.EnableToastOrDefault);
        }

        [Fact]
        public void OrDefault_ExplicitValuesWinOverDefaults()
        {
            var config = new RvtMcpConfig
            {
                ReadOnly = true,
                AllowLanBind = true,
                EnableToolbaker = false,
                EnableAdaptiveBake = true,
                CacheSendCodeBodies = true,
                EnableToast = true,
            };
            Assert.True(config.ReadOnlyOrDefault);
            Assert.True(config.AllowLanBindOrDefault);
            Assert.False(config.EnableToolbakerOrDefault);
            Assert.True(config.EnableAdaptiveBakeOrDefault);
            Assert.True(config.CacheSendCodeBodiesOrDefault);
            Assert.True(config.EnableToastOrDefault);
        }

        [Fact]
        public void SaveEnableToast_PreservesOtherKeysAndSetsFlag()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvtmcp-toast-save-" + Path.GetRandomFileName() + ".json");
            try
            {
                File.WriteAllText(path, @"{""target"":""2026"",""readOnly"":true}");
                RvtMcpConfig.SaveEnableToast(true, path);

                var reloaded = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.NotNull(reloaded);
                Assert.Equal("2026", reloaded.Target);
                Assert.True(reloaded.ReadOnly);
                Assert.True(reloaded.EnableToast);

                RvtMcpConfig.SaveEnableToast(false, path);
                reloaded = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.False(reloaded.EnableToast);
                Assert.Equal("2026", reloaded.Target);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void TrySaveEnableToast_reports_malformed_config_without_overwriting_it()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvtmcp-toast-save-invalid-" + Path.GetRandomFileName() + ".json");
            const string original = "{ invalid json";
            try
            {
                File.WriteAllText(path, original);

                string error;
                var ok = RvtMcpConfig.TrySaveEnableToast(true, out error, path);

                Assert.False(ok);
                Assert.False(string.IsNullOrWhiteSpace(error));
                Assert.Equal(original, File.ReadAllText(path));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void TrySaveEnableToast_retries_when_destination_is_briefly_held_open_for_read()
        {
            var dir = Path.Combine(Path.GetTempPath(), "rvtmcp-config-retry-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "rvtmcp.config.json");
            try
            {
                Assert.True(RvtMcpConfig.TrySaveEnableToast(false, out _, path));
                using (var opened = new ManualResetEventSlim())
                {
                    var holder = new Thread(() =>
                    {
                        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            opened.Set();
                            Thread.Sleep(30);
                        }
                    }) { IsBackground = true };
                    holder.Start();
                    try
                    {
                        Assert.True(opened.Wait(TimeSpan.FromSeconds(5)));
                        var ok = RvtMcpConfig.TrySaveEnableToast(true, out var error, path);
                        Assert.True(ok, error);
                    }
                    finally { holder.Join(TimeSpan.FromSeconds(5)); }
                }

                var reloaded = RvtMcpConfig.LoadFromJsonFile(path);
                Assert.NotNull(reloaded);
                Assert.True(reloaded.EnableToast);
                Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TrySaveEnableToast_returns_false_and_cleans_temp_file_when_destination_stays_locked()
        {
            var dir = Path.Combine(Path.GetTempPath(), "rvtmcp-config-locked-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "rvtmcp.config.json");
            try
            {
                Assert.True(RvtMcpConfig.TrySaveEnableToast(false, out _, path));
                var original = File.ReadAllText(path);

                bool ok;
                string error;
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    ok = RvtMcpConfig.TrySaveEnableToast(true, out error, path);

                Assert.False(ok);
                Assert.False(string.IsNullOrWhiteSpace(error));
                Assert.Equal(original, File.ReadAllText(path));
                Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
