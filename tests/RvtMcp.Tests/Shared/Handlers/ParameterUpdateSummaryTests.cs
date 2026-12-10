using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022 (2026-12-10): set_element_parameter_values failed on every element (unknown parameter)
    // yet answered success with outcome committed. A call that updates nothing now fails with this text.
    public class ParameterUpdateSummaryTests
    {
        [Fact]
        public void Lists_the_first_reasons_and_counts_the_rest()
        {
            var text = ParameterUpdateSummary.NoneUpdated("element", 5, new[] { "1: a", "2: b", "3: c", "4: d", "5: e" });
            Assert.Equal("No element was updated (5 requested): 1: a; 2: b; 3: c (+2 more)", text);
        }

        [Fact]
        public void Names_types_for_the_type_writer()
        {
            Assert.Equal("No type was updated (1 requested): 7: Parameter 'X' not found.",
                ParameterUpdateSummary.NoneUpdated("type", 1, new[] { "7: Parameter 'X' not found." }));
        }

        [Fact]
        public void Says_so_when_no_reason_was_recorded()
        {
            Assert.EndsWith("no reason was recorded.", ParameterUpdateSummary.NoneUpdated("element", 0, new string[0]));
        }
    }
}
