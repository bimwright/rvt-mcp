using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests.Shared.Survey;

/// <summary>The survey's before values belong to the write, so the dry run that comes first must not use them up.</summary>
public class SurveyDryRunTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Infrastructure/DryRunRequest.cs",
        "src/shared/Infrastructure/ToolReadPolicy.cs",
        "src/shared/Survey/SurveyHistoryBridge.cs",
        "src/shared/Survey/SurveySnapshotCache.cs",
    }));

    [Theory]
    [InlineData("{\"dryRun\":true}", "none", "selected")]
    [InlineData("{\"dry_run\":true}", "none", "selected")]
    [InlineData("{\"dryRun\":false}", "selected", "unavailable")]
    [InlineData("{}", "selected", "unavailable")]
    public void Only_a_real_write_uses_the_survey(string first, string firstStatus, string writeStatus)
    {
        var result = Probe.Value(first);
        Assert.Equal(firstStatus, result.Value<string>("first"));
        Assert.Equal(writeStatus, result.Value<string>("write"));
    }

    private const string Seam = """
using System; using System.Collections.Generic; using Newtonsoft.Json.Linq; using Autodesk.Revit.DB; using Autodesk.Revit.UI; using RvtMcp.Plugin; using RvtMcp.Plugin.Survey;
namespace Autodesk.Revit.DB {
 public enum BuiltInParameter { ALL_MODEL_MARK, ALL_MODEL_INSTANCE_COMMENTS, ALL_MODEL_TYPE_COMMENTS, ELEM_TYPE_PARAM }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public class ElementId { public int Value; }
 public class Definition { public string Name; }
 public class Parameter { public Definition Definition; public StorageType StorageType; public bool HasValue; public string AsString() => ""; public int AsInteger() => 0; public double AsDouble() => 0; public ElementId AsElementId() => null; public string AsValueString() => ""; }
 public class Element { public ElementId Id; public string UniqueId = "u1"; public Parameter get_Parameter(BuiltInParameter b) => null; }
 public class Document { public bool IsDetached, IsValidObject = true; public string PathName = "C:/model.rvt"; public Element GetElement(ElementId id) => new Element { Id = id }; }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document = new Document(); } public class UIApplication { public UIDocument ActiveUIDocument = new UIDocument(); } }
namespace RvtMcp.Plugin {
 public static class RevitCompat { public static ElementId ToElementId(long id) => new ElementId { Value = (int)id }; public static long GetId(ElementId id) => id.Value; }
 public class CommandResult { public bool Success; public object Data; }
 public class ChangeHistoryRequest { public string Id = new string('a', 32), Session = new string('b', 32); public bool IsValid => true; }
 public class PendingRequest { public string CommandName, ParamsJson; public ChangeHistoryRequest History = new ChangeHistoryRequest(); }
 public static class App { public static void DebugLog(string text) {} }
 public static class HistoryDiagnostics { public static void Report(string stage, Exception ex, string id = null, Action<string> log = null) => throw new InvalidOperationException(stage, ex); }
 public static class McpChangeTracker { public static class Scope { public static JObject Identity(Document d) => new JObject { ["key"] = "model" }; } }
}
namespace RvtMcp.Plugin.Survey { public static class SurveyContract { public static JObject Bound(JObject report) => report; } }
public static class Probe {
 public static string Run(string first) {
  var app = new UIApplication();
  SurveyHistoryBridge.Remember(app, new PendingRequest { CommandName = "survey_change_impact" }, true, new CommandResult { Success = true,
   Data = new JObject { ["surveyId"] = new string('c', 32), ["targets"] = new JArray(new JObject { ["status"] = "resolved", ["effectiveTargetId"] = 10 }) } });
  Func<string, string> status = json => (string)SurveyHistoryBridge.Before(app, new PendingRequest { CommandName = "set_element_parameter_values", ParamsJson = json }, true)?.Selection["status"] ?? "none";
  return new JObject { ["first"] = status(first), ["write"] = status("{\"dryRun\":false}") }.ToString();
 }
}
""";
}
