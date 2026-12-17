using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

public class ScheduleLayoutHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe =
        new(() => HandlerProbe.Compile(ScheduleLayoutSeam.Seam, ScheduleLayoutSeam.Sources));

    [Fact]
    public void Appearance_applies_text_size_and_column_width_and_reads_both_back()
    {
        var result = Probe.Value("appearance_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"]!;
        Assert.Equal(2.5, data["bodyText"]!.Value<double>("sizeMm"), 2);
        Assert.Equal(74.0, data["columns"]![0]!.Value<double>("widthMm"), 1);
        Assert.Equal("Mark", data["columns"]![0]!.Value<string>("field"));
        Assert.Equal(1, result.Value<int>("transactions"));
        Assert.Equal(2, result.Value<int>("textTypes"));
        Assert.Contains("Schedule Body 2.5mm", result["textTypeNames"]!.Values<string>());
    }

    [Fact]
    public void Appearance_does_not_reuse_bold_annotation_style_and_duplicates_default_instead()
    {
        var result = Probe.Value("appearance_skips_bold_mismatch");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(3, result.Value<int>("textTypes"));
        Assert.NotEqual(6L, result["data"]!["bodyText"]!.Value<long>("textTypeId"));
    }

    [Fact]
    public void Appearance_reuses_existing_text_type_with_matching_size_and_style()
    {
        var result = Probe.Value("appearance_reuses_matching_style");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result.Value<int>("textTypes"));
        Assert.Equal(7L, result["data"]!["bodyText"]!.Value<long>("textTypeId"));
    }

    [Fact]
    public void Appearance_rolls_back_explicitly_when_no_text_type_is_available()
    {
        var result = Probe.Value("appearance_no_text_types_rolls_back");

        Assert.False(result.Value<bool>("success"));
        Assert.Equal(1, result.Value<int>("transactions"));
        Assert.Equal(1, result.Value<int>("rolledBack"));
        Assert.Equal(0, result.Value<int>("committed"));
    }

    [Fact]
    public void Appearance_fails_on_unknown_field_and_lists_available_fields()
    {
        var result = Probe.Value("appearance_unknown_field");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error")!;
        Assert.Contains("Unknown schedule field: Nope", error);
        Assert.Contains("Mark, Volume", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_refuses_call_with_nothing_to_change()
    {
        var result = Probe.Value("appearance_no_change");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Nothing to change", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_requires_schedule_selector()
    {
        var result = Probe.Value("appearance_missing_schedule");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("scheduleId or scheduleName", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_reports_uncommitted_transaction_as_failure()
    {
        var result = Probe.Value("appearance_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
    }

    [Fact]
    public void Appearance_refuses_row_height_before_revit_2024()
    {
        var result = Probe.Value("appearance_row_height");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("added in Revit 2024", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Place_unsplit_uses_four_arg_create_for_revit_2022_0_safety()
    {
        var result = Probe.Value("place_unsplit_uses_four_arg");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("fourArgCreates"));
        Assert.Equal(0, result.Value<int>("fiveArgCreates"));
        Assert.True(result["data"]!.Value<bool>("placed"));
        Assert.Equal(0, result["data"]!.Value<int>("segmentIndex"));
        Assert.Equal(1, result["data"]!.Value<int>("segmentCount"));
    }

    [Fact]
    public void Place_sends_requested_segment_index()
    {
        var result = Probe.Value("place_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("fiveArgCreates"));
        Assert.True(result["data"]!.Value<bool>("placed"));
        Assert.Equal(1, result["data"]!.Value<int>("segmentIndex"));
        Assert.Equal(2, result["data"]!.Value<int>("segmentCount"));
    }

    [Fact]
    public void Place_refuses_segment_index_beyond_split()
    {
        var result = Probe.Value("place_out_of_range");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error")!;
        Assert.Contains("out of range", error);
        Assert.Contains("1 segment", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Place_duplicate_checks_outside_transaction_and_returns_actual_existing_point()
    {
        var result = Probe.Value("place_duplicate");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.False(result["data"]!.Value<bool>("placed"));
        Assert.True(result["data"]!.Value<bool>("already_present"));
        Assert.Equal(70, result["data"]!.Value<long>("schedule_instance_id"));
        Assert.Equal(250.0, result["data"]!["point"]!.Value<double>("x_mm"), 3);
        Assert.Equal(120.0, result["data"]!["point"]!.Value<double>("y_mm"), 3);
        Assert.Equal(1, result.Value<int>("instances"));
    }

    [Fact]
    public void Place_reports_uncommitted_transaction_as_failure()
    {
        var result = Probe.Value("place_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("instances"));
    }

    [Fact]
    public void Place_on_revit_2022_0_allows_unsplit_and_refuses_segmented()
    {
        var ok = Probe.Value("place_r22_0_unsplit_ok");
        Assert.True(ok.Value<bool>("success"), ok.Value<string>("error"));
        Assert.Equal(1, ok.Value<int>("fourArgCreates"));

        var refused = Probe.Value("place_r22_0_segmented_refused");
        Assert.False(refused.Value<bool>("success"));
        Assert.Contains("Revit 2022.1", refused.Value<string>("error"));
        Assert.Equal(0, refused.Value<int>("transactions"));
    }
}
