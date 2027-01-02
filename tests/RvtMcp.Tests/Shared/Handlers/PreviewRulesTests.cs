using System.Linq;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests;

public class PreviewRulesTests
{
    private static JArray Move(params long[] ids) => new(new JObject
    {
        ["command"] = "move_elements",
        ["params"] = new JObject { ["elementIds"] = new JArray(ids), ["dx_mm"] = 500, ["dy_mm"] = 0, ["dz_mm"] = 0 }
    });

    [Fact]
    public void Only_supported_commands_with_element_ids_can_be_previewed()
    {
        Assert.Null(PreviewRules.CommandError(Move(1, 2)));
        Assert.Contains("non-empty", PreviewRules.CommandError(null));
        Assert.Contains("non-empty", PreviewRules.CommandError(new JArray()));
        Assert.Contains("elementIds", PreviewRules.CommandError(Move()));
        Assert.Contains("elementIds", PreviewRules.CommandError(JArray.Parse("[{\"command\":\"move_elements\"}]")));
        Assert.Contains("integer", PreviewRules.CommandError(JArray.Parse("[{\"command\":\"move_elements\",\"params\":{\"elementIds\":[\"1\"]}}]")));
        var error = PreviewRules.CommandError(new JArray(Move(1)[0], new JObject { ["command"] = "delete_element" }));
        Assert.Contains("index 1 ('delete_element') cannot be previewed", error);
        Assert.Contains("at most 20", PreviewRules.CommandError(new JArray(Enumerable.Range(0, 21).Select(_ => Move(1)[0]))));
    }

    [Fact]
    public void Element_ids_are_distinct_across_commands() =>
        Assert.Equal(new long[] { 3, 1, 2 }, PreviewRules.ElementIds(new JArray(Move(3, 1)[0], Move(1, 2)[0])));

    [Fact]
    public void ExtractLiteralElementIds_skips_step_bindings_and_keeps_distinct_literals_in_order()
    {
        var commands = JArray.Parse(@"[
            {""command"":""create_line_based_element"",""params"":{""elementType"":""wall"",""startX"":0,""startY"":0,""endX"":5000,""endY"":0}},
            {""command"":""move_elements"",""params"":{""elementIds"":[101,""$step[0].elementId"",202,101],""dx_mm"":500,""dy_mm"":0,""dz_mm"":0}},
            {""command"":""create_point_based_element"",""params"":{""typeId"":55,""host_id"":303,""x"":1000,""y"":0}},
            {""command"":""create_point_based_element"",""params"":{""typeId"":55,""host_id"":""$step[0].elementId"",""x"":2000,""y"":0}},
            {""command"":""custom_step"",""params"":{""element_ids"":[""$step[2].elementId"",404],""elementId"":505,""element_id"":606}}
        ]");

        Assert.Equal(new long[] { 101, 202, 303, 404, 505, 606 }, PreviewRules.ExtractLiteralElementIds(commands));
        Assert.Empty(PreviewRules.ExtractLiteralElementIds(null));
        Assert.Empty(PreviewRules.ExtractLiteralElementIds(new JArray()));
    }

    [Fact]
    public void ExtractLiteralElementIds_handles_malformed_items_params_and_overflow_integers_cleanly()
    {
        var commands = JArray.Parse(@"[
            123,
            null,
            ""raw"",
            {""command"":""move_elements"",""params"":null},
            {""command"":""move_elements"",""params"":[1,2]},
            {""command"":""move_elements"",""params"":""bad""},
            {""command"":""move_elements"",""params"":{""elementIds"":[99999999999999999999999999,42,""bad"",null]}}
        ]");

        Assert.Equal(new long[] { 42 }, PreviewRules.ExtractLiteralElementIds(commands));
    }

    [Theory]
    [InlineData("$step[1].dx", "forward-reference")]
    [InlineData("$step[0].dx", "itself")]
    [InlineData("$step[-1].dx", "Invalid step reference")]
    [InlineData("$step[0].dx\n", "Invalid step reference")]
    public void CommandError_rejects_invalid_or_forward_step_bindings_before_preview_starts(string dxExpr, string expectedFragment)
    {
        var commands = new JArray(
            new JObject
            {
                ["command"] = "move_elements",
                ["params"] = new JObject { ["elementIds"] = new JArray(1), ["dx_mm"] = dxExpr, ["dy_mm"] = 0, ["dz_mm"] = 0 }
            },
            new JObject
            {
                ["command"] = "move_elements",
                ["params"] = new JObject { ["elementIds"] = new JArray(2), ["dx_mm"] = 500, ["dy_mm"] = 0, ["dz_mm"] = 0 }
            });

        var err = PreviewRules.CommandError(commands);
        Assert.NotNull(err);
        Assert.Contains(expectedFragment, err, System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Nothing was changed.", err);
    }

    private static PreviewRules.UnownedElement Unowned(long id, string holder = null) => new(id, holder);

    [Fact]
    public void A_workshared_refusal_says_who_holds_each_element_and_what_to_do()
    {
        Assert.Null(PreviewRules.OwnershipError(new PreviewRules.UnownedElement[0]));
        var lines = PreviewRules.OwnershipError(new[] { Unowned(7, "dana"), Unowned(8), Unowned(9, "dana"), Unowned(10, "omer") }).Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("TASK: Preview refused; nothing was changed.", lines[0]);
        Assert.EndsWith("7, 9 (being edited by dana); 10 (being edited by omer); 8 (not checked out by anyone).", lines[0]);
        Assert.StartsWith("GUIDANCE: ", lines[1]);
        Assert.Contains("dana, omer must synchronize and relinquish", lines[1]);
        Assert.Contains("Make Elements Editable", lines[1]);
        Assert.StartsWith("DO NOT RETRY: until the user confirms", lines[2]);
    }

    [Fact]
    public void A_workshared_refusal_mentions_only_the_cases_that_apply()
    {
        var free = PreviewRules.OwnershipError(new[] { Unowned(8) });
        Assert.DoesNotContain("being edited", free);
        Assert.DoesNotContain("relinquish", free);
        Assert.DoesNotContain("not checked out", PreviewRules.OwnershipError(new[] { Unowned(7, "dana") }));
        Assert.Contains("and 10 more", PreviewRules.OwnershipError(Enumerable.Range(1, 60).Select(i => Unowned(i)).ToList()));
    }

    [Fact]
    public void The_holder_is_also_returned_as_data() =>
        Assert.Equal("{\"element_id\":7,\"held_by\":\"dana\"}", Newtonsoft.Json.JsonConvert.SerializeObject(Unowned(7, "dana")));

    [Fact]
    public void Elements_owned_only_after_the_rollback_are_reported_as_borrowed() =>
        Assert.Equal(new long[] { 5 }, PreviewRules.NewlyOwned(new long[] { 1, 2 }, new long[] { 1, 2, 5 }));

    [Fact]
    public void An_invisible_or_uncomparable_change_is_explained()
    {
        Assert.Null(PreviewRules.Note(12));
        Assert.Contains("not visible", PreviewRules.Note(0));
        Assert.Contains("differ in size", PreviewRules.Note(null));
    }

    [Fact]
    public void The_frame_holds_the_old_and_the_new_place_with_a_margin()
    {
        var frame = PreviewRules.Frame(new[] { new CaptureCropRules.Box2D(0, 0, 4, 2), new CaptureCropRules.Box2D(36, 0, 40, 2) });
        Assert.Equal(-10, frame.MinX, 6);
        Assert.Equal(50, frame.MaxX, 6);
        // A small change still gets a metre around it.
        var small = PreviewRules.Frame(new[] { new CaptureCropRules.Box2D(0, 0, 1, 1) });
        Assert.Equal(-1000 / 304.8, small.MinX, 6);
    }
}
