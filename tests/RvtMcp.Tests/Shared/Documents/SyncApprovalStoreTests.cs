using System;
using System.IO;
using RvtMcp.Plugin.Documents;
using Xunit;

namespace RvtMcp.Tests
{
    public sealed class SyncApprovalStoreTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-sync-approvals-" + Guid.NewGuid().ToString("N"));
        private string StorePath => Path.Combine(_root, "documents", "sync-approvals.json");

        [Fact]
        public void Missing_or_corrupt_store_fails_closed()
        {
            var store = new SyncApprovalStore(StorePath);
            Assert.Null(store.CheckAllowed("phys_central_1", "scope_local_1"));
            Assert.False(store.Load().AllowAll);
            Assert.Empty(store.Load().Projects);

            Directory.CreateDirectory(Path.GetDirectoryName(StorePath));
            File.WriteAllText(StorePath, "{ invalid json");
            Assert.Null(store.CheckAllowed("phys_central_1", "scope_local_1"));

            // Wrong schema version also fails closed.
            File.WriteAllText(StorePath, "{\"schema_version\":99,\"allow_all\":true,\"allow_all_granted_utc\":\"2026-12-26T00:00:00Z\"}");
            Assert.Null(store.CheckAllowed("phys_central_1", "scope_local_1"));

            // AllowAll without valid timestamp fails closed.
            File.WriteAllText(StorePath, "{\"schema_version\":1,\"allow_all\":true,\"allow_all_granted_utc\":\"not-a-date\"}");
            Assert.Null(store.CheckAllowed("phys_central_1", "scope_local_1"));
        }

        [Fact]
        public void GrantProject_matches_same_central_across_locals_and_never_stores_full_paths()
        {
            var store = new SyncApprovalStore(StorePath);
            var now = new DateTimeOffset(2026, 12, 26, 5, 0, 0, TimeSpan.Zero);

            Assert.True(store.GrantProject(
                centralPhysicalKey: "vol1:idx100",
                modelScopeKey: "scope_local_1",
                modelTitle: "Tower_Local_UserA",
                centralFileName: @"\\fileserver\SecretClient\Projects\Tower_Central.rvt",
                client: "antigravity-client",
                windowsUser: "user-a",
                revitUser: "alice",
                utcNow: now));

            // Reload from a fresh store instance.
            var reloaded = new SyncApprovalStore(StorePath);
            Assert.Equal(SyncApprovalStore.ScopeAllowProject, reloaded.CheckAllowed("vol1:idx100", "scope_local_1"));
            // A fresh local copy of the same central file still matches by central physical key.
            Assert.Equal(SyncApprovalStore.ScopeAllowProject, reloaded.CheckAllowed("vol1:idx100", "scope_local_2"));
            // A different central file does NOT match.
            Assert.Null(reloaded.CheckAllowed("vol1:idx999", "scope_local_1"));

            var rawJson = File.ReadAllText(StorePath);
            Assert.Contains("Tower_Central.rvt", rawJson);
            Assert.DoesNotContain("fileserver", rawJson);
            Assert.DoesNotContain("SecretClient", rawJson);

            // Revoking the project removes only that project.
            Assert.True(reloaded.RevokeProject("vol1:idx100", "scope_local_1"));
            Assert.Null(reloaded.CheckAllowed("vol1:idx100", "scope_local_1"));
        }

        [Fact]
        public void GrantAll_covers_every_project_and_revoke_all_preserves_project_entries()
        {
            var store = new SyncApprovalStore(StorePath);
            var now = new DateTimeOffset(2026, 12, 26, 5, 0, 0, TimeSpan.Zero);

            Assert.True(store.GrantProject("vol1:idx100", "scope_1", "ProjectA", "A.rvt", "claude-code", "user-a", "alice", now));
            Assert.True(store.GrantAll("antigravity-client", "user-b", "bob", now));

            var reloaded = new SyncApprovalStore(StorePath);
            Assert.Equal(SyncApprovalStore.ScopeAllowAll, reloaded.CheckAllowed("vol1:idx100", "scope_1"));
            Assert.Equal(SyncApprovalStore.ScopeAllowAll, reloaded.CheckAllowed("vol2:idx200", "scope_2"));

            Assert.True(reloaded.RevokeAll());
            Assert.Equal(SyncApprovalStore.ScopeAllowProject, reloaded.CheckAllowed("vol1:idx100", "scope_1"));
            Assert.Null(reloaded.CheckAllowed("vol2:idx200", "scope_2"));

            Assert.True(reloaded.ClearAll());
            Assert.Null(reloaded.CheckAllowed("vol1:idx100", "scope_1"));
        }

        [Fact]
        public void SafeBasename_handles_long_paths_trailing_slashes_and_net48_invalid_chars()
        {
            var longFolder = @"\\fileserver\" + new string('a', 600) + @"\Tower_Central.rvt";
            Assert.Equal("Tower_Central.rvt", SyncApprovalStore.SafeBasename(longFolder));
            Assert.Null(SyncApprovalStore.SafeBasename(@"C:\Projects\FolderOnly\"));
            Assert.Equal("Tower_Central.rvt", SyncApprovalStore.SafeBasename(@"C:\Projects\Tower<|>""_Central.rvt"));
        }

        [Fact]
        public void PendingSyncPreflightStore_is_single_use_and_expires_after_ttl()
        {
            var now = new DateTimeOffset(2026, 12, 26, 5, 0, 0, TimeSpan.Zero);
            var store = new PendingSyncPreflightStore(() => now);

            var id = store.Store(new PendingSyncPreflight
            {
                ModelScopeKey = "scope_1",
                CentralPhysicalKey = "vol1:idx100",
                ModelTitle = "Tower_Local",
                CentralFileName = "Tower_Central.rvt",
                ContentRevision = "live:1",
                NativeContextHash = "ctx_1",
                RequestHash = "req_1",
                RevitYear = 2027
            });

            Assert.Equal(64, id.Length);
            Assert.True(store.TryConsume(id, out var entry, out var expired));
            Assert.False(expired);
            Assert.Equal("scope_1", entry.ModelScopeKey);
            Assert.False(store.TryConsume(id, out _, out expired));
            Assert.False(expired);

            var expiring = store.Store(new PendingSyncPreflight { ModelScopeKey = "scope_2", RevitYear = 2027 });
            now = now.AddMinutes(10).AddSeconds(1);
            Assert.False(store.TryConsume(expiring, out _, out expired));
            Assert.True(expired);
            // Second attempt after expiration has already been reported is no longer marked expired.
            Assert.False(store.TryConsume(expiring, out _, out expired));
            Assert.False(expired);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                try { Directory.Delete(_root, true); } catch { }
        }
    }
}
