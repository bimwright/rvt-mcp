using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    [Collection("ServerStateConfig")]
    public class DocumentToolShellTests
    {
        [Fact]
        public async Task State_forwards_scope()
        {
            var sent = await Capture.Send(() => MetaTools.GetDocumentState("all"));
            Assert.Equal("get_document_state", sent.Command);
            Assert.Equal("all", sent.Json().Value<string>("scope"));
        }

        [Fact]
        public async Task Save_forwards_upgrade_consent_and_timeout_separately()
        {
            var sent = await Capture.Send(() => DocumentTools.SaveSync(allow_format_upgrade: true, timeout_seconds: 900));
            Assert.Equal("save_sync", sent.Command);
            Assert.Equal("save", sent.Json().Value<string>("action"));
            Assert.True(sent.Json().Value<bool>("allow_format_upgrade"));
            Assert.Null(sent.Json()["timeout_seconds"]);
            Assert.Equal(900, sent.TimeoutSeconds);
        }

        [Fact]
        public async Task Save_is_the_default_and_sends_nothing_of_the_other_actions()
        {
            var plain = await Capture.Send(() => DocumentTools.SaveSync());
            Assert.Equal("save", plain.Json().Value<string>("action"));
            // The gateway drops null arguments, so a normal save sends no path and no comment at all.
            Assert.Null(plain.Json()["save_as_path"]);
            Assert.Null(plain.Json()["comment"]);
            Assert.False(plain.Json().Value<bool>("relinquish_user_worksets"));
        }

        [Fact]
        public async Task Save_as_forwards_the_path()
        {
            var sent = await Capture.Send(() => DocumentTools.SaveSync("save_as", @"C:\Projects\Office.rvt"));
            Assert.Equal("save_sync", sent.Command);
            Assert.Equal("save_as", sent.Json().Value<string>("action"));
            Assert.Equal(@"C:\Projects\Office.rvt", sent.Json().Value<string>("save_as_path"));
        }

        [Fact]
        public async Task Sync_forwards_the_comment_and_the_relinquish_choice()
        {
            var sent = await Capture.Send(() => DocumentTools.SaveSync("sync", comment: "Level 2 doors", relinquish_user_worksets: true));
            Assert.Equal("save_sync", sent.Command);
            Assert.Equal("sync", sent.Json().Value<string>("action"));
            Assert.Equal("Level 2 doors", sent.Json().Value<string>("comment"));
            Assert.True(sent.Json().Value<bool>("relinquish_user_worksets"));
            Assert.Equal(600, sent.TimeoutSeconds);
        }

        [Fact]
        public async Task Checkpoint_and_manage_forward_their_explicit_arguments()
        {
            var checkpoint = await Capture.Send(() => DocumentTools.SaveCheckpoint("before", "approved", true, true, 42));
            Assert.Equal("save_checkpoint", checkpoint.Command);
            Assert.Equal("before", checkpoint.Json().Value<string>("label"));
            Assert.Equal("approved", checkpoint.Json().Value<string>("reason"));
            Assert.True(checkpoint.Json().Value<bool>("milestone"));
            Assert.True(checkpoint.Json().Value<bool>("allow_format_upgrade"));
            Assert.Equal(42, checkpoint.TimeoutSeconds);

            var manage = await Capture.Send(() => DocumentTools.ManageCheckpoints("prune", 7, false, "plan", null));
            Assert.Equal("manage_checkpoints", manage.Command);
            Assert.Equal(7, manage.Json().Value<int>("keep_last"));
            Assert.False(manage.Json().Value<bool>("dry_run"));
            Assert.Equal("plan", manage.Json().Value<string>("plan_hash"));
            Assert.Equal(600, manage.TimeoutSeconds);
        }

        [Fact]
        public async Task Restore_forwards_its_timeout_separately()
        {
            // Restoring a large model copies the whole file (SPEC r7 O6).
            var sent = await Capture.Send(() => DocumentTools.ManageCheckpoints("restore", checkpoint_id: "20260101-000000", timeout_seconds: 900));
            Assert.Equal("manage_checkpoints", sent.Command);
            Assert.Equal("20260101-000000", sent.Json().Value<string>("checkpoint_id"));
            Assert.Null(sent.Json()["timeout_seconds"]);
            Assert.Equal(900, sent.TimeoutSeconds);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(901)]
        public async Task Invalid_timeout_never_dispatches(int timeout)
        {
            var calls = 0;
            await Capture.WithSendOverride((_, __, ___) => { calls++; return Task.FromResult(new JObject()); }, async () =>
            {
                Assert.StartsWith("Error:", await DocumentTools.SaveSync(timeout_seconds: timeout));
                Assert.StartsWith("Error:", await DocumentTools.SaveCheckpoint("test", timeout_seconds: timeout));
                Assert.StartsWith("Error:", await DocumentTools.ManageCheckpoints("restore", checkpoint_id: "x", timeout_seconds: timeout));
                Assert.Equal(0, calls);
            });
        }

        [Fact]
        public async Task Read_only_blocks_all_document_writes_before_dispatch()
        {
            var before = ServerState.Config;
            try
            {
                ServerState.Config = new RvtMcpConfig { ReadOnly = true };
                var calls = 0;
                await Capture.WithSendOverride((_, __, ___) => { calls++; return Task.FromResult(new JObject()); }, async () =>
                {
                    Assert.Equal("read_only_mode", JObject.Parse(await DocumentTools.SaveSync()).Value<string>("error"));
                    Assert.Equal("read_only_mode", JObject.Parse(await DocumentTools.SaveCheckpoint("test")).Value<string>("error"));
                    Assert.Equal("read_only_mode", JObject.Parse(await DocumentTools.ManageCheckpoints("list")).Value<string>("error"));
                    Assert.Equal(0, calls);
                });
            }
            finally { ServerState.Config = before; }
        }
    }
}
