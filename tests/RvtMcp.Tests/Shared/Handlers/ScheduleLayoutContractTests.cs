using System;
using System.Collections.Generic;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    public sealed class ScheduleLayoutContractTests
    {
        [Theory]
        [InlineData(304.8, 1.0)]
        [InlineData(2.5, 2.5 / 304.8)]
        [InlineData(0.01, 0.01 / 304.8)]
        public void Millimetres_convert_to_feet_and_back(double millimeters, double feet)
        {
            Assert.Equal(feet, ScheduleLayoutContract.ToFeet(millimeters), 12);
            Assert.Equal(millimeters, ScheduleLayoutContract.ToMillimeters(feet), 9);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-3.0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void Non_positive_or_non_finite_millimetres_are_rejected(double millimeters)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ScheduleLayoutContract.ToFeet(millimeters));
        }

        [Theory]
        [InlineData(2.5, 2.5, true)]
        [InlineData(2.5, 2.505, true)]
        [InlineData(2.5, 2.52, false)]
        public void Text_size_matching_allows_only_the_stated_tolerance(double actual, double requested, bool matches)
        {
            Assert.Equal(matches, ScheduleLayoutContract.TextSizeMatches(actual, requested));
        }

        [Fact]
        public void Row_counts_must_sum_to_the_current_body_row_count()
        {
            Assert.Null(ScheduleLayoutContract.ValidateRowCounts(new List<int> { 12, 12, 8 }, 32));
        }

        [Fact]
        public void Row_count_mismatch_names_the_actual_count()
        {
            var error = ScheduleLayoutContract.ValidateRowCounts(new List<int> { 12, 12, 9 }, 32);
            Assert.NotNull(error);
            Assert.Contains("33 rows", error);
            Assert.Contains("32 body rows", error);
        }

        [Fact]
        public void A_single_row_count_is_not_a_split()
        {
            var error = ScheduleLayoutContract.ValidateRowCounts(new List<int> { 32 }, 32);
            Assert.NotNull(error);
            Assert.Contains("merge=true", error);
        }

        [Theory]
        [InlineData(new[] { 0, 32 })]
        [InlineData(new[] { -1, 33 })]
        public void Non_positive_row_counts_are_rejected(int[] counts)
        {
            Assert.NotNull(ScheduleLayoutContract.ValidateRowCounts(counts, 32));
        }

        [Fact]
        public void Empty_row_counts_are_rejected()
        {
            Assert.NotNull(ScheduleLayoutContract.ValidateRowCounts(new List<int>(), 32));
            Assert.NotNull(ScheduleLayoutContract.ValidateRowCounts(null, 32));
        }

        [Fact]
        public void Rows_per_segment_expands_and_gives_the_remainder_to_the_last_segment()
        {
            var counts = ScheduleLayoutContract.BuildRowCounts(10, 3, 32, out var error);

            Assert.Null(error);
            Assert.Equal(new[] { 10, 10, 12 }, counts);
        }

        [Fact]
        public void Rows_per_segment_that_cannot_fit_fails_with_the_row_count()
        {
            var counts = ScheduleLayoutContract.BuildRowCounts(20, 3, 32, out var error);

            Assert.Null(counts);
            Assert.Contains("32 body rows", error);
        }

        [Theory]
        [InlineData(0, 3, "rowsPerSegment")]
        [InlineData(10, 1, "segmentCount")]
        [InlineData(10, 10000, "segmentCount")]
        public void Invalid_rows_per_segment_inputs_are_rejected(int rowsPerSegment, int segmentCount, string expected)
        {
            Assert.Null(ScheduleLayoutContract.BuildRowCounts(rowsPerSegment, segmentCount, 32, out var error));
            Assert.Contains(expected, error);
        }

        [Fact]
        public void Segment_height_is_title_plus_header_plus_rows()
        {
            Assert.Equal(10.0, ScheduleLayoutContract.SegmentHeightFeet(2.0, 3.0, 5, 1.0), 9);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-1.0)]
        [InlineData(double.NaN)]
        public void A_segment_with_no_height_is_rejected(double heightFeet)
        {
            Assert.NotNull(ScheduleLayoutContract.ValidateSegmentHeight(heightFeet, 1));
        }

        [Fact]
        public void A_segment_over_revits_height_limit_is_rejected()
        {
            Assert.NotNull(ScheduleLayoutContract.ValidateSegmentHeight(ScheduleLayoutContract.MaxSegmentHeightFeet + 1, 0));
            Assert.Null(ScheduleLayoutContract.ValidateSegmentHeight(ScheduleLayoutContract.MaxSegmentHeightFeet, 0));
        }

        [Theory]
        [InlineData(0, 3, null)]
        [InlineData(2, 3, null)]
        [InlineData(3, 3, "out of range")]
        [InlineData(-1, 3, "out of range")]
        [InlineData(1, 1, "out of range")]
        public void Segment_index_is_validated_against_the_segment_count(int index, int count, string expected)
        {
            var error = ScheduleLayoutContract.ValidateSegmentIndex(index, count);
            if (expected == null) Assert.Null(error);
            else Assert.Contains(expected, error);
        }

        [Fact]
        public void Out_of_range_segment_index_says_how_many_segments_exist()
        {
            var error = ScheduleLayoutContract.ValidateSegmentIndex(4, 2);
            Assert.Contains("2 segments (0..1)", error);
            Assert.Contains("revit_split_schedule", error);
        }

        [Fact]
        public void A_row_height_override_wins_over_measured_rows()
        {
            var height = ScheduleLayoutContract.ResolveRowHeightFeet(
                0.5, true, new List<double> { 1, 1, 1 }, 1, 1, 3, 5, out var derived);

            Assert.Equal(0.5, height, 9);
            Assert.False(derived);
        }

        [Fact]
        public void Without_an_override_the_average_body_row_height_is_used_and_flagged()
        {
            var height = ScheduleLayoutContract.ResolveRowHeightFeet(
                0, false, new List<double> { 2, 4 }, 1, 1, 2, 8, out var derived);

            Assert.Equal(3.0, height, 9);
            Assert.True(derived);
        }

        [Fact]
        public void Without_usable_rows_the_whole_height_is_divided_by_the_row_count()
        {
            var height = ScheduleLayoutContract.ResolveRowHeightFeet(
                0, false, null, 1, 1, 2, 8, out var derived);

            Assert.Equal(3.0, height, 9);
            Assert.True(derived);
        }

        [Fact]
        public void Nothing_measurable_resolves_to_zero_so_the_split_is_refused()
        {
            var height = ScheduleLayoutContract.ResolveRowHeightFeet(0, false, null, 0, 0, 0, 0, out var derived);

            Assert.Equal(0.0, height);
            Assert.True(derived);
        }

        [Fact]
        public void Available_fields_are_distinct_and_name_none_when_empty()
        {
            Assert.Equal("Mark, Volume", ScheduleLayoutContract.DescribeAvailableFields(new[] { "Mark", "mark", "Volume" }));
            Assert.Equal("(none)", ScheduleLayoutContract.DescribeAvailableFields(new string[0]));
        }
    }
}
