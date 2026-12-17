using System;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests;

public class ScheduleLayoutContractTests
{
    [Fact]
    public void Millimeters_convert_to_feet_and_back()
    {
        var feet = ScheduleLayoutContract.ToFeet(304.8);
        Assert.Equal(1.0, feet, 9);
        Assert.Equal(304.8, ScheduleLayoutContract.ToMillimeters(feet), 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Non_positive_or_non_finite_millimeters_throw(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ScheduleLayoutContract.ToFeet(value));
    }

    [Theory]
    [InlineData(2.5, 2.5, true)]
    [InlineData(2.505, 2.5, true)]
    [InlineData(2.52, 2.5, false)]
    public void Text_size_matching_uses_0_01_mm_tolerance(double actual, double requested, bool expected)
    {
        Assert.Equal(expected, ScheduleLayoutContract.TextSizeMatches(actual, requested));
    }

    [Theory]
    [InlineData(0, 1, null)]
    [InlineData(1, 2, null)]
    [InlineData(-1, 2, "out of range")]
    [InlineData(2, 2, "out of range")]
    [InlineData(1, 1, "1 segment")]
    public void Segment_index_validation_bounds_indices(int index, int count, string expectedFragment)
    {
        var error = ScheduleLayoutContract.ValidateSegmentIndex(index, count);
        if (expectedFragment == null) Assert.Null(error);
        else Assert.Contains(expectedFragment, error);
    }

    [Fact]
    public void Describe_available_fields_deduplicates_preserving_order()
    {
        Assert.Equal("Mark, Volume", ScheduleLayoutContract.DescribeAvailableFields(new[] { "Mark", "mark", "", "Volume" }));
        Assert.Equal("(none)", ScheduleLayoutContract.DescribeAvailableFields(Array.Empty<string>()));
    }
}
