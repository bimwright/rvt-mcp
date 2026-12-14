using System.Linq;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests.Server.Memory
{
    public class DocumentChangeAccumulatorReportTests
    {
        [Fact]
        public void Accessor_returns_sorted_final_values_and_hides_incomplete_data()
        {
            var changes = new DocumentChangeAccumulator();
            changes.Observe(9, "added", "old", "uid");
            changes.Observe(9, "modified", "new");
            changes.Observe(2, "added");
            changes.Observe(3, "deleted");

            var added = changes.ReportElements("added").ToArray();

            Assert.False(changes.IsIncomplete);
            Assert.Equal(new[] { 2L, 9L }, added.Select(x => x.Id));
            Assert.Equal("new", added[1].Category);
            Assert.Equal("uid", added[1].UniqueId);
            Assert.Single(changes.ReportElements("deleted"));
            changes.MarkIncomplete("rollback");
            Assert.True(changes.IsIncomplete);
            Assert.Empty(changes.ReportElements("added"));
        }

        // RC-PRF-04: past the tracking limit the set is discarded, so the host lookup stops at the first ID over it.
        [Fact]
        public void ObserveAll_stops_resolving_once_the_tracking_limit_marks_the_set_incomplete()
        {
            var changes = new DocumentChangeAccumulator();
            var resolved = 0;
            changes.ObserveAll(Enumerable.Range(1, 60000), "modified", id =>
            {
                resolved++;
                return new DocumentChangeAccumulator.ObservedElement(id, "Walls", null);
            });

            Assert.True(changes.IsIncomplete);
            Assert.Equal(DocumentChangeAccumulator.TrackingLimit + 1, resolved);

            changes.ObserveAll(Enumerable.Range(1, 10), "added", id => { resolved++; return new DocumentChangeAccumulator.ObservedElement(id, null, null); });
            Assert.Equal(DocumentChangeAccumulator.TrackingLimit + 1, resolved);
        }
    }
}
