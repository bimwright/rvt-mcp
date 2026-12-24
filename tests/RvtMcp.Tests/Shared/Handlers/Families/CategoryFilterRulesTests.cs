using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests.Shared.Handlers.Families;

public class CategoryFilterRulesTests
{
    private static readonly string[] Categories = { "Columns", "Structural Columns", "Doors", "Furniture", "Furniture Systems" };

    [Fact]
    public void An_exact_category_name_does_not_pull_in_categories_that_contain_it()
    {
        Assert.Equal(new[] { "Columns" }, CategoryFilterRules.Select("Columns", Categories, out var by));
        Assert.Equal(CategoryFilterRules.Exact, by);
        Assert.Equal(new[] { "Furniture" }, CategoryFilterRules.Select("furniture", Categories, out _));
    }

    [Fact]
    public void A_partial_name_still_finds_every_category_containing_it()
    {
        Assert.Equal(new[] { "Columns", "Structural Columns" }, CategoryFilterRules.Select("Column", Categories, out var by));
        Assert.Equal(CategoryFilterRules.Contains, by);
    }

    [Fact]
    public void A_filter_that_matches_nothing_says_so()
    {
        Assert.Empty(CategoryFilterRules.Select("Windws", Categories, out var by));
        Assert.Equal(CategoryFilterRules.None, by);
    }
}
