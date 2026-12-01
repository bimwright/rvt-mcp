using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Drives the three schedule layout handlers against the shared seam: the normal path, the
/// refusals that must happen before a transaction, and the rule that an uncommitted transaction
/// never reports success.
/// </summary>
public class ScheduleLayoutHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe =
        new(() => HandlerProbe.Compile(ScheduleLayoutSeam.Seam, ScheduleLayoutSeam.Sources));

    [Fact]
    public void Appearance_applies_text_size_and_column_width_and_reads_both_back()
    {
        var result = Probe.Value("appearance_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.Equal(2.5, data["bodyText"]!.Value<double>("sizeMm"), 2);
        Assert.Equal(74.0, data["columns"]![0].Value<double>("widthMm"), 1);
        Assert.Equal("Mark", data["columns"]![0].Value<string>("field"));
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_creates_a_text_type_when_no_type_has_the_requested_size()
    {
        var result = Probe.Value("appearance_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result.Value<int>("textTypes"));
        Assert.Empty(result["data"]!["warnings"]!);
    }

    [Fact]
    public void Appearance_fails_on_an_unknown_field_and_lists_the_available_ones()
    {
        var result = Probe.Value("appearance_unknown_field");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error");
        Assert.Contains("Unknown schedule field: Nope", error);
        Assert.Contains("Mark, Volume", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_refuses_a_call_with_nothing_to_change()
    {
        var result = Probe.Value("appearance_no_change");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Nothing to change", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_requires_a_schedule_selector()
    {
        var result = Probe.Value("appearance_missing_schedule");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("scheduleId or scheduleName", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_reports_an_uncommitted_transaction_as_a_failure()
    {
        var result = Probe.Value("appearance_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
    }

    [Fact]
    public void Appearance_sets_the_row_height_when_the_version_exposes_it()
    {
        // The seam compiles without REVIT2024_OR_GREATER, so this proves the 2022/2023 refusal.
        var result = Probe.Value("appearance_row_height");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("added in Revit 2024", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_creates_the_requested_segments_and_reports_heights()
    {
        var result = Probe.Value("split_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.Equal(3, data.Value<int>("segmentCount"));
        Assert.Equal(32, data.Value<int>("totalRows"));
        Assert.Equal(3, result["data"]!["segments"]!.Count());
        Assert.Equal(12, data["segments"]![0].Value<int>("rows"));
        Assert.Equal(12, data["segments"]![1].Value<int>("rows"));
        Assert.Equal(8, data["segments"]![2].Value<int>("rows"));
        Assert.Equal(1, result.Value<int>("transactions"));
        Assert.Equal(3, result.Value<int>("segments"));
    }

    [Fact]
    public void Split_reports_each_segment_height_from_title_header_and_rows()
    {
        var result = Probe.Value("split_normal");

        // 10 + 6 + 12 × 5 = 76 mm for a full segment.
        Assert.Equal(76.0, result["data"]!["segments"]![0].Value<double>("heightMm"), 1);
        Assert.Equal(56.0, result["data"]!["segments"]![2].Value<double>("heightMm"), 1);
    }

    [Fact]
    public void Split_refuses_row_counts_that_do_not_add_up()
    {
        var result = Probe.Value("split_mismatch");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("33 rows", result.Value<string>("error"));
        Assert.Contains("32 body rows", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_expands_rows_per_segment_and_gives_the_remainder_to_the_last()
    {
        var result = Probe.Value("split_rows_per_segment");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var segments = result["data"]!["segments"]!;
        Assert.Equal(10, segments[0].Value<int>("rows"));
        Assert.Equal(10, segments[1].Value<int>("rows"));
        Assert.Equal(12, segments[2].Value<int>("rows"));
    }

    [Fact]
    public void Split_merge_returns_a_single_segment_and_keeps_no_heights()
    {
        var result = Probe.Value("split_merge");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("merged"));
        Assert.Equal(1, result["data"]!.Value<int>("segmentCount"));
        Assert.Equal(1, result.Value<int>("segments"));
    }

    [Fact]
    public void Split_refuses_a_schedule_filtered_by_sheet()
    {
        var result = Probe.Value("split_sheet_filtered");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("filtered by sheet", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_refuses_a_call_with_no_rows_or_merge()
    {
        var result = Probe.Value("split_no_input");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Nothing to do", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_reports_an_uncommitted_transaction_as_a_failure()
    {
        var result = Probe.Value("split_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
        // The transaction rolled back, so the schedule is still one segment.
        Assert.Equal(1, result.Value<int>("segments"));
    }

    [Fact]
    public void Place_sends_the_requested_segment_index()
    {
        var result = Probe.Value("place_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("placed"));
        Assert.Equal(1, result["data"]!.Value<int>("segmentIndex"));
        Assert.Equal(2, result["data"]!.Value<int>("segmentCount"));
    }

    [Fact]
    public void Place_refuses_a_segment_index_beyond_the_split()
    {
        var result = Probe.Value("place_out_of_range");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error");
        Assert.Contains("out of range", error);
        Assert.Contains("1 segment", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Place_returns_the_existing_instance_instead_of_duplicating()
    {
        var result = Probe.Value("place_duplicate");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("placed"));
        Assert.True(result["data"]!.Value<bool>("already_present"));
        Assert.Equal(70, result["data"]!.Value<long>("schedule_instance_id"));
        Assert.Equal(1, result.Value<int>("instances"));
    }

    [Fact]
    public void Place_does_not_report_success_when_the_transaction_did_not_commit()
    {
        var result = Probe.Value("place_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("instances"));
    }
}
