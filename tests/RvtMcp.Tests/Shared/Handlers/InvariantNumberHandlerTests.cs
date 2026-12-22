using System;
using Newtonsoft.Json.Linq;
using RvtMcp.Tests.Shared.Handlers;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Numbers the agent sends as text use a dot. Handlers used to parse them with the Windows regional
/// format, so "2.5" became 25 on vi-VN and es-ES and was refused on ru-RU and fr-FR, or with a style
/// that reads "2,5" as 25 on every machine.
/// </summary>
public class InvariantNumberHandlerTests
{
    private const string FormatHint = "Use a dot as the decimal separator";

    // ---- schedule filters ----

    private static readonly Lazy<Func<string, JObject>> ScheduleProbe = new(() => HandlerProbe.Compile(
        WithProbe(SpecUnitHandlerTests.ScheduleSeam, """
public static class Probe {
 public static string Run(string scenario) {
  var request = JObject.Parse(scenario);
  var spec = (string)request["spec"] == "text" ? new ForgeTypeId("autodesk.spec:spec.string-2.0.0") : (string)request["spec"] == "number" ? SpecTypeId.Number : SpecTypeId.PipeSize;
  var build = typeof(RvtMcp.Plugin.Handlers.CreateScheduleHandler).GetMethod("BuildScheduleFilter", BindingFlags.NonPublic | BindingFlags.Static)!;
  try {
   var f = (ScheduleFilter)build.Invoke(null, new object[] { new Document(), new ViewSchedule(), new ScheduleFieldId(1), ScheduleFilterType.GreaterThan, request["value"]!, spec })!;
   return new JObject { ["kind"] = f.CtorKind, ["number"] = f.DoubleVal, ["text"] = f.StringVal }.ToString();
  } catch (TargetInvocationException ex) { return new JObject { ["error"] = ex.InnerException!.Message }.ToString(); }
 }
}
"""), new[]
        {
            "src/shared/Handlers/Schedules/GetScheduleDefinitionHandler.cs",
            "src/shared/Handlers/Schedules/ApplyScheduleFilterSortHandler.cs",
            "src/shared/Handlers/Schedules/CreateScheduleHandler.cs",
            "src/shared/Infrastructure/ParameterWriter.cs",
            "src/shared/Handlers/Schedules/ScheduleCombinedField.cs",
            "src/shared/Handlers/Schedules/ScheduleColumnWidth.cs",
            "src/shared/Handlers/Schedules/ScheduleColumnWidthContract.cs",
            "src/shared/Handlers/Schedules/ScheduleParameterDisplayName.cs",
            "src/shared/Handlers/Schedules/ScheduleFieldKindInput.cs",
            "src/shared/Handlers/Schedules/ScheduleSortInput.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Schedule_filter_reads_number_text_the_same_in_every_culture(string culture)
    {
        foreach (var value in new JToken[] { "2.5", 2.5 })
        {
            var length = Run(ScheduleProbe, culture, new { spec = "length", value });
            Assert.Equal("double", length.Value<string>("kind"));
            Assert.Equal(2.5 / 304.8, length.Value<double>("number"), 9);
        }
        Assert.Equal(0.5, Run(ScheduleProbe, culture, new { spec = "number", value = "0.5" }).Value<double>("number"));
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Schedule_filter_on_a_numeric_field_refuses_text_that_is_not_a_number(string culture)
    {
        foreach (var value in new[] { "2,5", "abc" })
        {
            var result = Run(ScheduleProbe, culture, new { spec = "length", value });
            Assert.Contains($"value '{value}' is not a number", result.Value<string>("error"));
            Assert.Contains(FormatHint, result.Value<string>("error"));
        }
    }

    [Fact]
    public void Schedule_filter_on_a_text_field_keeps_the_text()
    {
        foreach (var value in new[] { "2,5", "2.5", "abc" })
        {
            var result = Run(ScheduleProbe, "vi-VN", new { spec = "text", value });
            Assert.Equal("string", result.Value<string>("kind"));
            Assert.Equal(value, result.Value<string>("text"));
        }
    }

    // ---- titleblock parameters ----

    private static readonly Lazy<Func<string, JObject>> TitleblockProbe = new(() => HandlerProbe.Compile(
        WithProbe(SpecUnitHandlerTests.TitleblockSeam
            .Replace("public bool Set(string v) => true;", "public string S; public bool Set(string v) { S = v; return true; }"), """
public static class Probe {
 public static string Run(string scenario) {
  var doc = new Document();
  var symbol = new FamilySymbol { Id = new ElementId(20) };
  var tb = new FamilyInstance { Id = new ElementId(30), TypeId = symbol.Id };
  var offset = new Parameter { Definition = new Definition { Name = "Border Offset", Spec = SpecTypeId.SheetLength }, StorageType = StorageType.Double, D = 1 };
  var note = new Parameter { Definition = new Definition { Name = "Note" }, StorageType = StorageType.String, S = "old" };
  tb.Parameters.Items.Add(offset); tb.Parameters.Items.Add(note);
  doc.Items[10] = new ViewSheet { Id = new ElementId(10) }; doc.Items[20] = symbol; doc.Items[30] = tb; doc.Titleblocks.Add(tb);
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  var request = new JObject { ["sheet_id"] = 10, ["target"] = "instance", ["parameters"] = JObject.Parse(scenario) };
  var result = new RvtMcp.Plugin.Handlers.SetTitleblockParametersHandler().Execute(app, request.ToString());
  return new JObject { ["success"] = result.Success, ["error"] = result.Error, ["offsetFt"] = offset.D, ["note"] = note.S }.ToString();
 }
}
"""), new[]
        {
            "src/shared/Handlers/Sheets/SetTitleblockParametersHandler.cs",
            "src/shared/Infrastructure/ParameterWriter.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Titleblock_number_parameter_takes_json_numbers_and_number_text(string culture)
    {
        foreach (var value in new JToken[] { "2.5", 2.5 })
        {
            var result = Run(TitleblockProbe, culture, new JObject { ["Border Offset"] = value });
            Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
            Assert.Equal(2.5 / 304.8, result.Value<double>("offsetFt"), 9);
        }
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Titleblock_number_parameter_refuses_a_decimal_comma(string culture)
    {
        var result = Run(TitleblockProbe, culture, new JObject { ["Border Offset"] = "2,5" });
        Assert.False(result.Value<bool>("success"));
        Assert.Contains(FormatHint, result.Value<string>("error"));
        Assert.Equal(1, result.Value<double>("offsetFt"));
    }

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Titleblock_text_parameter_gets_a_json_number_with_a_dot(string culture)
    {
        Assert.Equal("2.5", Run(TitleblockProbe, culture, new JObject { ["Note"] = 2.5 }).Value<string>("note"));
        Assert.Equal("2,5", Run(TitleblockProbe, culture, new JObject { ["Note"] = "2,5" }).Value<string>("note"));
        Assert.Equal("", Run(TitleblockProbe, culture, new JObject { ["Note"] = null }).Value<string>("note"));
    }

    // ---- view filter rules ----

    private static readonly Lazy<Func<string, JObject>> ViewFilterProbe = new(() => HandlerProbe.Compile(
        WithProbe(ViewFilterSeam(), """
public static class Probe {
 public static JObject Rule;
 public static ForgeTypeId SpecOf(ElementId id) => id.IntegerValue == -5 ? SpecTypeId.PipeSize : id.IntegerValue == -6 ? SpecTypeId.Number : new ForgeTypeId("autodesk.spec:spec.string-2.0.0");
 public static string Run(string scenario) {
  Rule = null;
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = new Document() } };
  var request = new JObject { ["name"] = "F", ["categories"] = new JArray("Pipes"), ["rules"] = new JArray(JObject.Parse(scenario)) };
  var result = new RvtMcp.Plugin.Handlers.CreateViewFilterHandler().Execute(app, request.ToString());
  return new JObject { ["success"] = result.Success, ["error"] = result.Error, ["data"] = JObject.FromObject(result.Data ?? new object()), ["rule"] = Rule }.ToString();
 }
}
"""), new[]
        {
            "src/shared/Handlers/Graphics/CreateViewFilterHandler.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void View_filter_rule_reads_number_text_the_same_in_every_culture(string culture)
    {
        foreach (var value in new JToken[] { "2.5", 2.5 })
        {
            var length = Run(ViewFilterProbe, culture, new { parameter_name = "PIPE_SIZE", evaluator = "equals", value });
            Assert.True(length.Value<bool>("success"), length.Value<string>("error"));
            Assert.Equal(2.5 / 304.8, length["rule"]!.Value<double>("number"), 9);
            var number = Run(ViewFilterProbe, culture, new { parameter_name = "PLAIN_NUMBER", evaluator = "equals", value });
            Assert.Equal(2.5, number["rule"]!.Value<double>("number"), 9);
        }
    }

    [Theory]
    [InlineData("PIPE_SIZE", "2,5")]
    [InlineData("PLAIN_NUMBER", "2,5")]
    [InlineData("PIPE_SIZE", "abc")]
    public void View_filter_rule_on_a_numeric_parameter_refuses_text_that_is_not_a_number(string parameter, string value)
    {
        foreach (var culture in new[] { "en-US", "vi-VN" })
        {
            var result = Run(ViewFilterProbe, culture, new { parameter_name = parameter, evaluator = "equals", value });
            Assert.False(result.Value<bool>("success"));
            Assert.Equal(JTokenType.Null, result["rule"]!.Type);
            var error = result["data"]!["rules"]![0]!.Value<string>("error");
            Assert.Contains($"value '{value}' is not a number", error);
            Assert.Contains(FormatHint, error);
        }
    }

    [Fact]
    public void View_filter_rule_on_a_text_parameter_keeps_a_decimal_comma_as_text()
    {
        var result = Run(ViewFilterProbe, "en-US", new { parameter_name = "PLAIN_TEXT", evaluator = "equals", value = "2,5" });
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("2,5", result["rule"]!.Value<string>("text"));
    }

    private static string ViewFilterSeam()
    {
        var seam = SpecUnitHandlerTests.ViewFilterSeam;
        seam = Replace(seam, "public enum BuiltInParameter { INVALID = -1 }", "public enum BuiltInParameter { INVALID = -1, PIPE_SIZE = -5, PLAIN_NUMBER = -6, PLAIN_TEXT = -7 }");
        seam = Replace(seam, "public class ParameterElement : Element { public Definition GetDefinition() => null; }", "public class ParameterElement : Element { public Definition Def; public Definition GetDefinition() => Def; }");
        seam = Replace(seam, "public BindingMap ParameterBindings = new BindingMap(); public Element GetElement(ElementId id) => null;",
            "public BindingMap ParameterBindings = new BindingMap(); public Element GetElement(ElementId id) => new ParameterElement { Def = new Definition { Spec = global::Probe.SpecOf(id) } };");
        return Replace(seam, "public static class ParameterFilterRuleFactory {}", """
public static class ParameterFilterRuleFactory {
  public static FilterRule CreateEqualsRule(ElementId id, double value, double epsilon) { global::Probe.Rule = new JObject { ["number"] = value }; return new FilterRule(); }
  public static FilterRule CreateEqualsRule(ElementId id, string value) { global::Probe.Rule = new JObject { ["text"] = value }; return new FilterRule(); }
 }
""");
    }

    // ---- shared ----

    private static JObject Run(Lazy<Func<string, JObject>> probe, string culture, object scenario)
    {
        var text = JObject.FromObject(scenario).ToString();
        var run = probe.Value;
        return Cultures.Run(culture, () => run(text));
    }

    private static string WithProbe(string seam, string probe)
    {
        var start = seam.IndexOf("public static class Probe {", StringComparison.Ordinal);
        Assert.True(start > 0);
        return seam.Substring(0, start) + probe;
    }

    private static string Replace(string text, string oldValue, string newValue)
    {
        Assert.Contains(oldValue, text);
        return text.Replace(oldValue, newValue);
    }
}
