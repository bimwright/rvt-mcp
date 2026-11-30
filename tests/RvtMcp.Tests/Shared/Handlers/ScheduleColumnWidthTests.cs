using System;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    public sealed class ScheduleColumnWidthTests
    {
        [Theory]
        [InlineData(20.0)]
        [InlineData(22.0)]
        [InlineData(1.0)]
        public void Width_conversion_round_trips_in_millimeters(double millimeters)
        {
            var feet = ScheduleColumnWidthContract.ToFeet(millimeters);
            Assert.Equal(millimeters, ScheduleColumnWidthContract.ToMillimeters(feet), 10);
            Assert.True(ScheduleColumnWidthContract.Matches(feet, feet));
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-1.0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void Invalid_width_is_rejected_before_calling_revit(double millimeters)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ScheduleColumnWidthContract.ToFeet(millimeters));
        }
    }
}
