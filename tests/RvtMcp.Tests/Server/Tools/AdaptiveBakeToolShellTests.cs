using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Server.Bake;
using RvtMcp.Server.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>
    /// Q9 9.4 (owner decision 2026-12-13): the bake suggestion tools register whenever the toolbaker toolset is on,
    /// as in dwg/ipt/nwd-mcp, while adaptive bake (usage recording) stays opt-in. These cases call the real server
    /// methods; the bake store lives in a temporary folder and the wire is recorded, never sent.
    /// </summary>
    [Collection("ServerStateConfig")]
    public sealed class AdaptiveBakeToolShellTests : IDisposable
    {
        private static readonly string[] SuggestionTools =
        {
            "revit_list_bake_suggestions",
            "revit_accept_bake_suggestion",
            "revit_dismiss_bake_suggestion"
        };

        private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-adaptive-bake-shell-" + Guid.NewGuid().ToString("N"));
        private readonly RvtMcpConfig _originalConfig = ServerState.Config;
        private readonly Func<BakePaths> _originalPaths = AdaptiveBakeTools.PathsFactory;
        private readonly Func<BakeDb> _originalAcceptStore = AdaptiveBakeTools.AcceptStoreFactory;
        private readonly Func<string, object, int?, Task<JObject>> _originalSend = ToolGateway.SendOverride;
        private readonly UsageEventLogger _originalLogger = ToolGateway.UsageLogger;
        private readonly List<string> _wireCalls = new List<string>();

        public AdaptiveBakeToolShellTests()
        {
            Directory.CreateDirectory(_root);
            AdaptiveBakeTools.PathsFactory = () => new BakePaths(_root);
            AdaptiveBakeTools.AcceptStoreFactory = () => new BakeDb(new BakePaths(_root));
            ToolGateway.UsageLogger = null;
            ToolGateway.SendOverride = (command, _, _) =>
            {
                _wireCalls.Add(command);
                return Task.FromResult(new JObject { ["success"] = true });
            };
        }

        public void Dispose()
        {
            ServerState.Config = _originalConfig;
            AdaptiveBakeTools.PathsFactory = _originalPaths;
            AdaptiveBakeTools.AcceptStoreFactory = _originalAcceptStore;
            ToolGateway.SendOverride = _originalSend;
            ToolGateway.UsageLogger = _originalLogger;
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        [Theory]
        [InlineData("--toolsets all", null, true)]
        [InlineData("--toolsets all --disable-adaptive-bake", null, true)]
        [InlineData("--toolsets all", "0", true)]
        [InlineData("--toolsets all --enable-adaptive-bake", null, true)]
        [InlineData("--toolsets toolbaker", null, true)]
        [InlineData("", null, false)]
        [InlineData("--toolsets all --disable-toolbaker", null, false)]
        [InlineData("--toolsets all --read-only", null, false)]
        public void Q9_suggestion_tools_follow_the_toolbaker_toolset_whatever_the_adaptive_bake_setting(
            string cliLine, string adaptiveEnv, bool expected)
        {
            var args = cliLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var config = RvtMcpConfig.Load(args, Path.Combine(_root, "missing.json"),
                name => name == RvtMcpConfig.EnvEnableAdaptiveBake ? adaptiveEnv : null);

            var names = Program.ResolveRegisteredToolMethods(ToolsetFilter.Resolve(config), config)
                .Select(method => method.GetCustomAttribute<McpServerToolAttribute>().Name)
                .ToArray();

            foreach (var tool in SuggestionTools)
                Assert.Equal(expected, names.Contains(tool));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(false)]
        public void Q9_list_bake_suggestions_with_adaptive_bake_off_is_empty_says_how_to_enable_and_opens_no_store(bool? adaptive)
        {
            ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableAdaptiveBake = adaptive };

            var root = JObject.Parse(AdaptiveBakeTools.ListBakeSuggestions(startIndex: 3, limit: 50));

            Assert.Equal(0, (int)root["count"]!);
            Assert.Equal(3, (int)root["start_index"]!);
            Assert.Equal(0, (int)root["returned_count"]!);
            Assert.False((bool)root["truncated"]!);
            Assert.Equal(JTokenType.Null, root["next_index"]!.Type);
            Assert.Empty((JArray)root["suggestions"]!);
            Assert.False((bool)root["adaptive_bake_enabled"]!);
            var message = (string)root["message"]!;
            Assert.Contains("--enable-adaptive-bake", message);
            Assert.Contains("BIMWRIGHT_ENABLE_ADAPTIVE_BAKE=1", message);
            Assert.Contains("\"enableAdaptiveBake\": true", message);
            // Nothing is recorded or created while it is off: no bake.db, no usage.jsonl, no wire call.
            Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
            Assert.Empty(_wireCalls);

            // Paging stays validated the same way as when adaptive bake is on.
            Assert.StartsWith("Error: ", AdaptiveBakeTools.ListBakeSuggestions(limit: 501));
            Assert.Contains("hard maximum", AdaptiveBakeTools.ListBakeSuggestions(limit: 501));
        }

        [Fact]
        public void Q9_list_bake_suggestions_with_adaptive_bake_off_hides_suggestions_stored_by_an_earlier_opt_in()
        {
            SeedSuggestion("s1");
            ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableAdaptiveBake = false };

            var root = JObject.Parse(AdaptiveBakeTools.ListBakeSuggestions());

            Assert.Equal(0, (int)root["count"]!);
            Assert.Empty((JArray)root["suggestions"]!);
            Assert.False((bool)root["adaptive_bake_enabled"]!);
        }

        [Fact]
        public void Q9_list_bake_suggestions_with_adaptive_bake_on_lists_the_stored_suggestions_unchanged()
        {
            SeedSuggestion("s1");
            ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableAdaptiveBake = true };

            var root = JObject.Parse(AdaptiveBakeTools.ListBakeSuggestions());

            Assert.Equal(1, (int)root["count"]!);
            Assert.Equal("s1", (string)Assert.Single((JArray)root["suggestions"]!)["id"]);
            Assert.Null(root["adaptive_bake_enabled"]);
            Assert.Null(root["message"]);
            Assert.Empty(_wireCalls);
        }

        [Fact]
        public async Task Q9_accept_and_dismiss_keep_not_found_for_an_unknown_id_while_adaptive_bake_is_off()
        {
            ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableAdaptiveBake = false };

            var accept = JObject.Parse(await AdaptiveBakeTools.AcceptBakeSuggestion("missing", "make_level"));
            var dismiss = JObject.Parse(AdaptiveBakeTools.DismissBakeSuggestion("missing", "never"));

            Assert.False((bool)accept["ok"]!);
            Assert.Equal("not_found", (string)accept["error_code"]);
            Assert.False((bool)dismiss["ok"]!);
            Assert.Equal("not_found", (string)dismiss["error_code"]);
            Assert.Empty(_wireCalls);
        }

        [Fact]
        public async Task Q9_accept_of_a_stored_suggestion_while_adaptive_bake_is_off_is_refused_before_reaching_revit()
        {
            SeedSuggestion("s1");
            ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableAdaptiveBake = false };

            var accept = JObject.Parse(await AdaptiveBakeTools.AcceptBakeSuggestion("s1", "make_level"));

            Assert.False((bool)accept["ok"]!);
            Assert.Equal("plugin_apply_failed", (string)accept["error_code"]);
            Assert.Contains("ADAPTIVE_BAKE_DISABLED", (string)accept["message"]);
            Assert.Empty(_wireCalls);
            using var db = new BakeDb(new BakePaths(_root));
            Assert.Empty(db.ReadRegistryRecords());
            Assert.Equal("open", db.GetSuggestion("s1")!.State);
        }

        [Fact]
        public void Q9_dismiss_of_a_stored_suggestion_uses_the_bake_store_and_never_reaches_revit()
        {
            SeedSuggestion("s1");
            ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableAdaptiveBake = true };

            var dismiss = JObject.Parse(AdaptiveBakeTools.DismissBakeSuggestion("s1", "snooze_30d"));

            Assert.True((bool)dismiss["ok"]!);
            Assert.Equal("snoozed", (string)dismiss["state"]);
            using var db = new BakeDb(new BakePaths(_root));
            Assert.Equal("snoozed", db.GetSuggestion("s1")!.State);
            Assert.Empty(_wireCalls);
        }

        private void SeedSuggestion(string id)
        {
            using var db = new BakeDb(new BakePaths(_root));
            db.Migrate();
            db.UpsertSuggestion(ToolBakerHandlersTests.Suggestion(id, "preset:create_level:elevation,name", "preset"));
        }
    }
}
