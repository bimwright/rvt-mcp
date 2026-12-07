using System;
using System.Globalization;
using System.IO;
using System.Linq;
using RvtMcp.Plugin.ToolBaker;
using RvtMcp.Server.Bake;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    public class BakedToolRegistryTests
    {
        [Fact]
        public void GetAllSortedForList_orders_by_recent_usage_score()
        {
            AssertOrdersByRecentUsageScore();
        }

        [Theory]
        [InlineData("en-GB")]
        [InlineData("he-IL")]
        [InlineData("vi-VN")]
        public void GetAllSortedForList_orders_by_recent_usage_score_under_day_first_culture(string culture)
        {
            var previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                AssertOrdersByRecentUsageScore();
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }

        private static void AssertOrdersByRecentUsageScore()
        {
            using var sandbox = new TempDir();
            var bakedDir = Path.Combine(sandbox.Path, "baked");
            using var db = new BakeDb(Path.Combine(sandbox.Path, "bake.db"));
            db.Migrate();
            // Avoid Month == Day (12 days/year) where MM/dd == dd/MM would mask day-first parsing bugs.
            var recent = DateTimeOffset.UtcNow;
            if (recent.Day == recent.Month)
                recent = recent.AddDays(-1);
            Assert.True(db.TryInsertRegistryRecord(Record(
                "old_tool",
                usageCount: 10,
                history: @"[{""event"":""run_succeeded"",""at"":""" + recent.AddDays(-40).ToString("o") + @"""}]")));
            Assert.True(db.TryInsertRegistryRecord(Record(
                "recent_tool",
                usageCount: 1,
                history: @"[{""event"":""run_succeeded"",""at"":""" + recent.ToString("o") + @"""}]")));

            var registry = new BakedToolRegistry(bakedDir);

            var tools = registry.GetAllSortedForList().ToArray();
            Assert.Equal(new[] { "recent_tool", "old_tool" }, tools.Select(t => t.Name).ToArray());
            Assert.Equal(1, tools[0].UsageScore30d);
            Assert.Equal(0, tools[1].UsageScore30d);
        }

        [Fact]
        public void LoadBakeDb_tolerates_pre_task9_registry_schema()
        {
            using var sandbox = new TempDir();
            CreateTask8Registry(Path.Combine(sandbox.Path, "bake.db"));

            var registry = new BakedToolRegistry(Path.Combine(sandbox.Path, "baked"));

            var tool = Assert.Single(registry.GetAllSortedForList());
            Assert.Equal("task8_tool", tool.Name);
            Assert.Equal(0, tool.UsageCount);
            Assert.Equal("accepted", tool.LifecycleState);
        }

        [Fact]
        public void GetAllSortedForList_refreshes_after_external_registry_run_update()
        {
            using var sandbox = new TempDir();
            var bakedDir = Path.Combine(sandbox.Path, "baked");
            using var db = new BakeDb(Path.Combine(sandbox.Path, "bake.db"));
            db.Migrate();
            Assert.True(db.TryInsertRegistryRecord(Record("shared_tool", usageCount: 0, history: "[]")));
            var registry = new BakedToolRegistry(bakedDir);

            Assert.True(db.TryRecordRegistryRun("shared_tool", "2027", success: true, error: null, DateTimeOffset.UtcNow));

            var tool = Assert.Single(registry.GetAllSortedForList());
            var tested = (JObject)JObject.Parse(tool.CompatMap)["tested"];
            Assert.True(tested["2027"].Value<bool>("ok"));
            Assert.Equal(1, tool.UsageCount);
        }

        [Fact]
        public void Registry_blocks_path_traversal_and_invalid_names_in_GetSource_Save_and_legacy_json()
        {
            using var sandbox = new TempDir();
            var bakedDir = Path.Combine(sandbox.Path, "baked");
            Directory.CreateDirectory(bakedDir);

            // Real file outside baked/ that a traversal or absolute name could target.
            var outsideFile = Path.Combine(sandbox.Path, "secret.cs");
            File.WriteAllText(outsideFile, "// secret");
            File.WriteAllText(Path.Combine(bakedDir, "good_tool.cs"), "// good");
            File.WriteAllText(Path.Combine(bakedDir, "registry.json"), @"[
                {""Name"":""../secret"",""Description"":""bad""},
                {""Name"":""UpperTool"",""Description"":""bad""},
                {""Name"":""good_tool"",""Description"":""good""}
            ]");

            var registry = new BakedToolRegistry(bakedDir);
            Assert.Null(registry.GetSource("../secret"));
            Assert.Null(registry.GetSource(@"..\secret"));
            Assert.Null(registry.GetSource(Path.Combine(sandbox.Path, "secret")));
            Assert.Null(registry.GetSource("con"));
            Assert.Equal("// good", registry.GetSource("good_tool"));

            var names = registry.GetAll().Select(t => t.Name).ToArray();
            Assert.Equal(new[] { "good_tool" }, names);

            // Save ignores invalid names.
            registry.Save(new BakedToolMeta { Name = "../escape" }, "// bad");
            Assert.Null(registry.GetMeta("../escape"));

            // loadLegacyJson: false skips legacy registry.json and disk .cs fallback completely.
            var disabledLegacy = new BakedToolRegistry(bakedDir, loadLegacyJson: false);
            Assert.Empty(disabledLegacy.GetAll());
            Assert.Null(disabledLegacy.GetSource("good_tool"));

            // Invalid names inserted directly into bake.db are ignored.
            using var db = new BakeDb(Path.Combine(sandbox.Path, "bake.db"));
            db.Migrate();
            Assert.True(db.TryInsertRegistryRecord(Record("../evil_db", usageCount: 0, history: "[]")));
            Assert.True(db.TryInsertRegistryRecord(Record("good_db_tool", usageCount: 0, history: "[]")));
            var dbRegistry = new BakedToolRegistry(bakedDir, loadLegacyJson: false);
            Assert.Equal(new[] { "good_db_tool" }, dbRegistry.GetAll().Select(t => t.Name).ToArray());
        }

        [Fact]
        public void BakedToolStartupPolicy_enforces_config_name_and_junction_rules()
        {
            Assert.True(BakedToolStartupPolicy.ShouldLoadAtPluginStartup(new RvtMcp.Plugin.RvtMcpConfig()));
            Assert.False(BakedToolStartupPolicy.ShouldLoadAtPluginStartup(null));
            Assert.False(BakedToolStartupPolicy.ShouldLoadAtPluginStartup(new RvtMcp.Plugin.RvtMcpConfig { EnableToolbaker = false }));
            Assert.False(BakedToolStartupPolicy.ShouldLoadAtPluginStartup(new RvtMcp.Plugin.RvtMcpConfig { ReadOnly = true }));
            Assert.False(BakedToolStartupPolicy.ShouldLoadAtPluginStartup(RvtMcp.Plugin.RvtMcpConfig.CreateFailClosed("CONFIG_CORRUPT: bad")));
            Assert.False(BakedToolStartupPolicy.ShouldImportLegacyAtServerStartup(null));

            Assert.True(BakedToolStartupPolicy.IsValidToolName("count_walls_2026"));
            Assert.True(BakedToolStartupPolicy.IsValidToolName("abc"));
            Assert.True(BakedToolStartupPolicy.IsValidToolName("a" + new string('b', 63)));  // length 64
            Assert.False(BakedToolStartupPolicy.IsValidToolName("a" + new string('b', 64))); // length 65
            Assert.False(BakedToolStartupPolicy.IsValidToolName("a"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("ab"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("_lead"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("1digit"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("a-b"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("BadName"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("good_tool\n"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("con\n"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("../escape"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName(@"C:\temp\evil"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("con"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("nul"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("com1"));
            Assert.False(BakedToolStartupPolicy.IsValidToolName("lpt1"));

            // Junction-backed baked directory is rejected.
            using var sandbox = new TempDir();
            var realBaked = Path.Combine(sandbox.Path, "real_baked");
            var junctionBaked = Path.Combine(sandbox.Path, "junction_baked");
            Directory.CreateDirectory(realBaked);
            File.WriteAllText(Path.Combine(realBaked, "registry.json"), "[]");
            File.WriteAllText(Path.Combine(realBaked, "good_tool.cs"), "// src");

            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionBaked}\" \"{realBaked}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var proc = System.Diagnostics.Process.Start(psi))
            {
                proc.WaitForExit(5000);
                Assert.Equal(0, proc.ExitCode);
            }

            try
            {
                Assert.False(BakedToolStartupPolicy.TryResolveLegacyRegistryPath(junctionBaked, out _, out var regReason));
                Assert.Equal("unsafe-registry-path", regReason);
                Assert.False(BakedToolStartupPolicy.TryResolveLegacySourcePath(junctionBaked, "good_tool", out _, out var srcReason));
                Assert.Equal("unsafe-source-path", srcReason);
            }
            finally
            {
                if (Directory.Exists(junctionBaked))
                    Directory.Delete(junctionBaked, recursive: false);
            }
        }

        private static BakedToolRecord Record(string name, int usageCount, string history)
        {
            return new BakedToolRecord
            {
                Name = name,
                Description = name,
                Source = "send_code",
                ParamsSchema = "{}",
                CompatMap = @"{""origin"":""2026"",""tested"":{}}",
                ReviewedByUser = true,
                CreatedAt = DateTimeOffset.UtcNow.ToString("o"),
                UsageCount = usageCount,
                FailureRate = 0,
                VersionHistoryBlob = history,
                LifecycleState = "accepted"
            };
        }

        private static void CreateTask8Registry(string dbPath)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = @"
CREATE TABLE registry(
    name TEXT PRIMARY KEY,
    description TEXT NOT NULL,
    source TEXT NOT NULL,
    params_schema TEXT NOT NULL,
    compat_map TEXT NOT NULL,
    dll_bytes BLOB NULL,
    source_code TEXT NULL,
    created_from_suggestion_id TEXT NULL,
    reviewed_by_user INTEGER NOT NULL,
    created_at TEXT NOT NULL,
    last_used_at TEXT NULL,
    failure_rate REAL NOT NULL,
    version_history_blob TEXT NOT NULL
);
INSERT INTO registry(
    name, description, source, params_schema, compat_map, source_code,
    reviewed_by_user, created_at, last_used_at, failure_rate, version_history_blob
) VALUES (
    'task8_tool', 'Task 8', 'send_code', '{}', '{""origin"":""2026"",""tested"":{}}', 'source',
    1, '2026-04-27T00:00:00Z', NULL, 0, '[]'
);";
            command.ExecuteNonQuery();
        }

        private sealed class TempDir : IDisposable
        {
            public TempDir()
            {
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bimwright-registry-test-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
            }

            public string Path { get; }

            public void Dispose()
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
        }
    }
}
