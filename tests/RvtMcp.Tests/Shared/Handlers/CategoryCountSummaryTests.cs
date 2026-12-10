using System.Linq;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022 (2026-12-10): workflow_model_audit with limit_per_section=2 reported
    // "elements_counted 2, Uncategorized 2" for a model with hundreds of elements.
    public class CategoryCountSummaryTests
    {
        private static readonly string[] Model = { null, null, "Walls", "Walls", "Walls", "Doors", "Doors", "Floors" };

        [Fact]
        public void Every_element_is_counted_whatever_the_limit()
        {
            var summary = CategoryCountSummary.Summarize(Model, 2, out _);
            Assert.Equal(8, summary.Value<int>("elements_counted"));
            Assert.Equal(4, summary.Value<int>("category_count"));
        }

        [Fact]
        public void Limit_lists_the_largest_categories_and_marks_truncation()
        {
            var summary = CategoryCountSummary.Summarize(Model, 2, out var truncated);
            Assert.True(truncated);
            Assert.True(summary.Value<bool>("truncated"));
            var listed = summary["categories"]!.Select(c => (c.Value<string>("category"), c.Value<int>("count"))).ToArray();
            Assert.Equal(new[] { ("Walls", 3), ("Doors", 2) }, listed);
        }

        [Fact]
        public void Elements_without_a_category_are_counted_as_uncategorized()
        {
            var summary = CategoryCountSummary.Summarize(Model, 10, out var truncated);
            Assert.False(truncated);
            Assert.Contains(summary["categories"]!, c => c.Value<string>("category") == "Uncategorized" && c.Value<int>("count") == 2);
        }
    }
}
