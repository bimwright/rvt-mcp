using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests;

public class InvariantNumberTests
{
    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Reads_dot_decimals_the_same_in_every_culture(string culture) => Cultures.Run(culture, () =>
    {
        Assert.True(InvariantNumber.TryParse("2.5", out var a));
        Assert.Equal(2.5, a);
        Assert.True(InvariantNumber.TryParse("0.5", out var b));
        Assert.Equal(0.5, b);
        Assert.True(InvariantNumber.TryParse(" -1.5e3 ", out var c));
        Assert.Equal(-1500, c);
        return true;
    });

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Refuses_commas_and_values_that_are_not_finite_numbers(string culture) => Cultures.Run(culture, () =>
    {
        foreach (var text in new[] { "2,5", "1,234.5", "1.234,5", "1 234", "abc", "", null, "NaN", "Infinity" })
            Assert.False(InvariantNumber.TryParse(text, out _), text ?? "null");
        return true;
    });

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Json_numbers_and_number_strings_read_the_same_in_every_culture(string culture) => Cultures.Run(culture, () =>
    {
        var request = JObject.Parse("{\"number\":2.5,\"integer\":3,\"text\":\"2.5\",\"comma\":\"2,5\",\"flag\":true,\"none\":null}");
        Assert.True(InvariantNumber.TryRead(request["number"], out var number));
        Assert.Equal(2.5, number);
        Assert.True(InvariantNumber.TryRead(request["integer"], out var integer));
        Assert.Equal(3, integer);
        Assert.True(InvariantNumber.TryRead(request["text"], out var text));
        Assert.Equal(2.5, text);
        Assert.False(InvariantNumber.TryRead(request["comma"], out _));
        Assert.False(InvariantNumber.TryRead(request["flag"], out _));
        Assert.False(InvariantNumber.TryRead(request["none"], out _));
        Assert.False(InvariantNumber.TryRead(null, out _));
        return true;
    });

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Json_token_text_keeps_the_dot_in_every_culture(string culture) => Cultures.Run(culture, () =>
    {
        Assert.Equal("2.5", InvariantNumber.Text(new JValue(2.5)));
        Assert.Equal("-3", InvariantNumber.Text(new JValue(-3)));
        Assert.Equal("2,5", InvariantNumber.Text(new JValue("2,5")));
        Assert.Equal("True", InvariantNumber.Text(new JValue(true)));
        return true;
    });

    // Why Text and TryRead exist: a JSON number printed with ToString() no longer parses as an invariant number.
    [Fact]
    public void JValue_ToString_writes_a_json_number_in_the_current_culture()
    {
        var token = JObject.Parse("{\"v\":2.5}")["v"]!;
        Assert.Equal("2,5", Cultures.Run("vi-VN", () => token.ToString()));
        Assert.Equal("2.5", Cultures.Run("vi-VN", () => token.Value<string>()));
        Assert.Equal(2.5, Cultures.Run("vi-VN", () => token.Value<double>()));
    }

    [Theory]
    [InlineData("2,5", true)]
    [InlineData("-1 234,50", true)]
    [InlineData("1'234.50", true)]
    [InlineData("2.5", true)]
    [InlineData("$2.50", false)]
    [InlineData("2.50 USD", false)]
    [InlineData("free", false)]
    [InlineData("-", false)]
    [InlineData("", false)]
    public void Bare_number_text_is_told_apart_from_text_with_units(string text, bool expected) =>
        Assert.Equal(expected, InvariantNumber.LooksLikeNumber(text));
}
