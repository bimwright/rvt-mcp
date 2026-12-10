using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022 (2026-12-10): workflow_sheet_set accepted renumber_strategy=prefix and reported success,
    // but the strategy was never read after validation.
    public class SheetSetInputTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("none")]
        [InlineData(" None ")]
        public void None_or_omitted_strategy_is_accepted(string strategy)
        {
            Assert.Null(SheetSetInput.RenumberStrategyError(strategy));
        }

        [Theory]
        [InlineData("prefix")]
        [InlineData("replace")]
        public void Unimplemented_strategy_is_refused_and_points_to_renumber_sheets(string strategy)
        {
            var error = SheetSetInput.RenumberStrategyError(strategy);
            Assert.Contains("not implemented", error);
            Assert.Contains("revit_renumber_sheets", error);
        }

        [Fact]
        public void Unknown_strategy_is_refused()
        {
            Assert.Equal("renumber_strategy must be 'none'.", SheetSetInput.RenumberStrategyError("shift"));
        }
    }
}
