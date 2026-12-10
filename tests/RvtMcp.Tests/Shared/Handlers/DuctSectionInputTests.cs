using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2027 (2026-12-10): diameter=300 with the default rectangular duct type made a 304.8 x 304.8
    // rectangular duct and reported success.
    public class DuctSectionInputTests
    {
        [Fact]
        public void Diameter_requires_a_round_type()
        {
            Assert.Null(DuctSectionInput.Validate(300, null, null, out var shape));
            Assert.Equal("Round", shape);
        }

        [Fact]
        public void Width_or_height_requires_a_rectangular_type()
        {
            Assert.Null(DuctSectionInput.Validate(null, 400, 200, out var shape));
            Assert.Equal("Rectangular", shape);
        }

        [Fact]
        public void No_size_accepts_any_type()
        {
            Assert.Null(DuctSectionInput.Validate(null, null, null, out var shape));
            Assert.Null(shape);
        }

        [Fact]
        public void Diameter_with_width_is_refused()
        {
            Assert.Contains("not both", DuctSectionInput.Validate(300, 400, null, out _));
        }

        [Theory]
        [InlineData(0.0, null, null)]
        [InlineData(null, -1.0, 200.0)]
        [InlineData(null, 400.0, 0.0)]
        public void Size_that_is_not_positive_is_refused(double? diameter, double? width, double? height)
        {
            Assert.NotNull(DuctSectionInput.Validate(diameter, width, height, out _));
        }

        [Fact]
        public void Explicit_rectangular_type_with_diameter_is_a_mismatch_naming_the_type()
        {
            var error = DuctSectionInput.ShapeMismatch("Mitered Elbows / Taps", "Rectangular", "Round");
            Assert.Contains("'Mitered Elbows / Taps' is Rectangular", error);
            Assert.Contains("ductTypeId", error);
        }

        [Fact]
        public void Matching_type_or_no_size_is_not_a_mismatch()
        {
            Assert.Null(DuctSectionInput.ShapeMismatch("Round Duct", "Round", "Round"));
            Assert.Null(DuctSectionInput.ShapeMismatch("Any", "Oval", null));
        }
    }
}
