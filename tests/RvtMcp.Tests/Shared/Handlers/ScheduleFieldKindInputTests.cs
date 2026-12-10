using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022 and 2027 (2026-12-10): type=formula always failed deep inside the handler with
    // "does not expose AddField(ScheduleFieldType, string, ForgeTypeId)"; neither API year can set a formula.
    public class ScheduleFieldKindInputTests
    {
        [Theory]
        [InlineData("parameter", "parameter")]
        [InlineData("Combined", "combined")]
        public void Supported_kinds_are_normalized(string kind, string expected)
        {
            Assert.Null(ScheduleFieldKindInput.Validate(kind, out var normalized));
            Assert.Equal(expected, normalized);
        }

        [Fact]
        public void Formula_is_refused_with_the_reason_and_the_Revit_alternative()
        {
            var error = ScheduleFieldKindInput.Validate("formula", out var normalized);
            Assert.Null(normalized);
            Assert.Equal(ScheduleFieldKindInput.FormulaUnsupported, error);
            Assert.Contains("Calculated Value", error);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("count")]
        public void Missing_or_unknown_kind_lists_only_supported_kinds(string kind)
        {
            var error = ScheduleFieldKindInput.Validate(kind, out _);
            Assert.Contains("'parameter', 'combined'", error);
            Assert.DoesNotContain("'formula'", error);
        }
    }
}
