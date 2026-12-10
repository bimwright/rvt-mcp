using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022 (2026-12-10): a Walls filter with rule parameter_name "Comments" was refused with
    // "One of the given rules refers to a parameter that does not apply to this filter's categories",
    // because the first built-in labelled "Comments" was the type comment, not the instance comment.
    public class CreateViewFilterHandlerTests
    {
        private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam(), new[]
        {
            "src/shared/Handlers/Graphics/CreateViewFilterHandler.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        [Fact]
        public void Shared_label_resolves_to_the_built_in_the_categories_can_filter()
        {
            var result = Probe.Value("instance_filterable");
            Assert.Equal(-1001, result.Value<int>("parameterId"));
        }

        [Fact]
        public void Shared_label_keeps_the_first_built_in_when_no_filterable_list_is_available()
        {
            var result = Probe.Value("no_filterable_list");
            Assert.Equal(-1002, result.Value<int>("parameterId"));
        }

        [Fact]
        public void Rules_that_cannot_be_applied_fail_and_keep_the_rule_details()
        {
            // Live Revit 2022 (2026-12-10): created=false with an error came back as success.
            var result = Probe.Value("rule_error");
            Assert.False(result.Value<bool>("success"));
            Assert.Equal("Filter rules were requested but could not be applied: no requested rules could be built.", result.Value<string>("error"));
            Assert.False(result["data"]!.Value<bool>("created"));
            Assert.Equal("MCP Filter", result["data"]!.Value<string>("name"));
            Assert.Equal(result.Value<string>("error"), result["data"]!.Value<string>("error"));
        }

        private static string Seam()
        {
            var seam = RvtMcp.Tests.Shared.Handlers.SpecUnitHandlerTests.ViewFilterSeam;
            seam = Replace(seam, "public enum BuiltInParameter { INVALID = -1 }",
                "public enum BuiltInParameter { INVALID = -1, ALL_MODEL_TYPE_COMMENTS = -1002, ALL_MODEL_INSTANCE_COMMENTS = -1001 }");
            seam = Replace(seam, "public static string GetLabelFor(BuiltInParameter p) => p.ToString();",
                "public static string GetLabelFor(BuiltInParameter p) => p.ToString().EndsWith(\"_COMMENTS\") ? \"Comments\" : p.ToString();");
            seam = Replace(seam, "public static ICollection<ElementId> GetFilterableParametersInCommon(Document d, ICollection<ElementId> c) => new List<ElementId>();",
                "public static ICollection<ElementId> GetFilterableParametersInCommon(Document d, ICollection<ElementId> c) => global::Probe.Filterable;");
            var probeStart = seam.IndexOf("public static class Probe {", StringComparison.Ordinal);
            Assert.True(probeStart > 0);
            return seam.Substring(0, probeStart) + """
public static class Probe {
 public static ICollection<ElementId> Filterable = new List<ElementId>();
 public static string Run(string scenario) {
  if (scenario == "rule_error") {
   var ruleError = typeof(RvtMcp.Plugin.Handlers.CreateViewFilterHandler).GetMethod("RuleError", BindingFlags.NonPublic | BindingFlags.Static)!;
   var failed = (RvtMcp.Plugin.CommandResult)ruleError.Invoke(null, new object[] { "MCP Filter", 1, new List<string> { "Walls" }, new List<string>(), new List<string>(), new List<object>(), "no requested rules could be built." })!;
   return new JObject { ["success"] = failed.Success, ["error"] = failed.Error, ["data"] = JObject.FromObject(failed.Data) }.ToString();
  }
  Filterable = scenario == "instance_filterable" ? new List<ElementId> { new ElementId(-1001), new ElementId(-1010) } : new List<ElementId>();
  var method = typeof(RvtMcp.Plugin.Handlers.CreateViewFilterHandler).GetMethod("ResolveParameterId", BindingFlags.NonPublic | BindingFlags.Static)!;
  var id = (ElementId)method.Invoke(null, new object[] { new Document(), "Comments", new List<Element>(), new List<ElementId> { new ElementId(-2000011) } })!;
  return new JObject { ["parameterId"] = id.IntegerValue }.ToString();
 }
}
""";
        }

        private static string Replace(string text, string oldValue, string newValue)
        {
            Assert.Contains(oldValue, text);
            return text.Replace(oldValue, newValue);
        }
    }
}
