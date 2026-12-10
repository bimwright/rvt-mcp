using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022 (2026-12-10): a dry run with limit 5 was refused because 7 circuits exceeded it.
    public class AutoRoomLimitTests
    {
        [Fact]
        public void Dry_run_above_the_limit_reports_the_count_needed()
        {
            Assert.Null(AutoRoomLimit.Check(7, 5, dryRun: true, out var warning));
            Assert.Equal("7 enclosed circuits exceed limit 5: candidates lists the first 5, and a real run needs limit >= 7.", warning);
        }

        [Fact]
        public void Real_run_above_the_limit_is_refused()
        {
            var error = AutoRoomLimit.Check(7, 5, dryRun: false, out var warning);
            Assert.Equal("Enclosed plan circuit count (7) exceeds the specified limit (5). Raise the limit parameter to proceed.", error);
            Assert.Null(warning);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Count_within_the_limit_passes_without_a_warning(bool dryRun)
        {
            Assert.Null(AutoRoomLimit.Check(5, 5, dryRun, out var warning));
            Assert.Null(warning);
        }
    }
}
