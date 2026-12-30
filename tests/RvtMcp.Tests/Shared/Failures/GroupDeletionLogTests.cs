using System.Collections.Generic;
using RvtMcp.Plugin.Failures;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests.Shared.Failures
{
    public class GroupDeletionLogTests
    {
        private static readonly long[] None = new long[0];

        [Fact]
        public void Reports_only_what_existed_before_the_group_and_did_not_come_back()
        {
            var log = new GroupDeletionLog();
            var mark = log.Mark;
            log.Committed(new long[] { 900 }, new long[] { 11, 401 });
            log.Committed(None, new long[] { 900, 402 }); // 900 was made by the group: gone is right
            Assert.Equal(new List<long> { 401, 402 }, log.RolledBack(mark, id => id == 11));
        }

        [Fact]
        public void An_inner_rollback_does_not_blame_a_delete_the_outer_group_made_before_it()
        {
            var log = new GroupDeletionLog();
            var outer = log.Mark;
            log.Committed(None, new long[] { 11 });
            var inner = log.Mark;
            log.Committed(None, new long[] { 401 });
            Assert.Empty(log.RolledBack(inner, id => id == 401)); // 11 is still deleted, as the outer group meant
            Assert.Equal(new List<long> { 11 }, log.RolledBack(outer, id => id == 401));
        }

        [Fact]
        public void What_an_inner_rollback_left_missing_is_still_missing_for_the_outer_group()
        {
            var log = new GroupDeletionLog();
            var outer = log.Mark;
            var inner = log.Mark;
            log.Committed(None, new long[] { 401 });
            Assert.Equal(new List<long> { 401 }, log.RolledBack(inner, id => false));
            Assert.Equal(new List<long> { 401 }, log.RolledBack(outer, id => false));
        }

        [Fact]
        public void The_batch_message_names_the_missing_elements_and_never_says_no_changes_were_kept()
        {
            var message = BatchExecutor.NotRolledBackMessage(new List<long> { 11, 401 }, new List<string>());
            Assert.StartsWith("MODEL_MAY_HAVE_CHANGED", message);
            Assert.Contains("did not bring back 2 deleted element(s) of this workshared model, e.g. 11, 401", message);
            Assert.Contains("earlier commands may still be in the model", message);
            Assert.DoesNotContain("no command's changes were kept", message);
            Assert.DoesNotContain("checked out from", message);
        }

        [Fact]
        public void The_batch_message_names_the_views_whose_changes_were_kept()
        {
            var renamed = BatchExecutor.NotRolledBackMessage(new List<long>(), new List<string> { "View \"Plan\"" });
            Assert.StartsWith("MODEL_MAY_HAVE_CHANGED", renamed);
            Assert.Contains("but Revit kept changes to 1 view(s) or family(ies) that the batch checked out from the central model, e.g. View \"Plan\".", renamed);
            Assert.DoesNotContain("did not bring back", renamed);

            var both = BatchExecutor.NotRolledBackMessage(new List<long> { 401 }, new List<string> { "View \"Plan\"" });
            Assert.Contains("e.g. 401, and kept changes to 1 view(s)", both);
        }
    }
}
