using System;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests.Shared.Handlers
{
    public class ScheduleColumnWidthTests
    {
        [Fact]
        public void Millimeters_round_trip_to_feet_and_back()
        {
            var feet = ScheduleColumnWidthContract.ToFeet(76.2);
            Assert.True(ScheduleColumnWidthContract.Matches(feet, 0.25));
            Assert.Equal(76.2, ScheduleColumnWidthContract.ToMillimeters(feet), 9);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-12.5)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void Non_positive_or_non_finite_widths_are_rejected(double widthMm)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ScheduleColumnWidthContract.ToFeet(widthMm));
        }

        [Fact]
        public void Matches_accepts_tiny_rounding_drift_and_rejects_large_mismatch()
        {
            Assert.True(ScheduleColumnWidthContract.Matches(0.25 + 1e-10, 0.25));
            Assert.False(ScheduleColumnWidthContract.Matches(0.24, 0.25));
        }
    }
}
