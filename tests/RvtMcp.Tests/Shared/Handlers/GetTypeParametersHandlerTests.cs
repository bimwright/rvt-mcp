using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022/2027 (2026-12-10): familyName was null for every system type (walls, conduits) because
    // only FamilySymbol was read, and a parameter without a spec reported dataType
    // "Autodesk.Revit.DB.ForgeTypeId" (the class name). A wall type listed "Category" twice with nothing to tell
    // the two built-in parameters apart.
    public class GetTypeParametersHandlerTests
    {
        private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam(), new[]
        {
            "src/shared/Handlers/Parameters/GetTypeParametersHandler.cs",
            "src/shared/Infrastructure/ParameterSpecResolver.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }));

        [Fact]
        public void System_type_reports_its_family_name()
        {
            Assert.Equal("Conduit with Fittings", Probe.Value("x").Value<string>("systemFamily"));
        }

        [Fact]
        public void Empty_family_name_is_reported_as_null()
        {
            Assert.Equal(JTokenType.Null, Probe.Value("x")["emptyFamily"]!.Type);
        }

        [Fact]
        public void Parameter_without_a_spec_has_no_data_type()
        {
            var result = Probe.Value("x");
            Assert.Equal(JTokenType.Null, result["noSpec"]!.Type);
            Assert.Equal("autodesk.spec:spec.string-2.0.0", result.Value<string>("stringSpec"));
        }

        [Fact]
        public void Built_in_parameter_names_tell_two_parameters_with_the_same_label_apart()
        {
            var result = Probe.Value("x");
            Assert.Equal("ELEM_CATEGORY_PARAM", result.Value<string>("category"));
            Assert.Equal("ELEM_CATEGORY_PARAM_MT", result.Value<string>("categoryMt"));
        }

        [Fact]
        public void Shared_and_invalid_parameters_have_no_built_in_name()
        {
            var result = Probe.Value("x");
            Assert.Equal(JTokenType.Null, result["shared"]!.Type);
            Assert.Equal(JTokenType.Null, result["invalid"]!.Type);
        }

        private static string Seam()
        {
            var seam = RvtMcp.Tests.Shared.Handlers.SpecUnitHandlerTests.ViewFilterSeam.Replace("\r\n", "\n");
            seam = Replace(seam, """
 public class Parameter {
  public ElementId Id = new ElementId(1); public Definition Definition; public StorageType StorageType;
  public double AsDouble() => 0;
 }
""", """
 public class Parameter {
  public ElementId Id = new ElementId(1); public Definition Definition; public StorageType StorageType; public bool IsReadOnly;
  public double AsDouble() => 0; public string AsString() => null; public int AsInteger() => 0;
  public ElementId AsElementId() => ElementId.InvalidElementId; public string AsValueString() => null;
 }
 public class ElementType : Element { public string FamilyName; }
""");
            seam = Replace(seam, " public enum BuiltInParameter { INVALID = -1 }",
                " public enum BuiltInParameter { INVALID = -1, ELEM_CATEGORY_PARAM = -1140362, ELEM_CATEGORY_PARAM_MT = -1140363 }");
            var probeStart = seam.IndexOf("public static class Probe {", StringComparison.Ordinal);
            Assert.True(probeStart > 0);
            return seam.Substring(0, probeStart) + """
public static class Probe {
 public static string Run(string scenario) {
  var type = typeof(RvtMcp.Plugin.Handlers.GetTypeParametersHandler);
  var familyName = type.GetMethod("FamilyNameOf", BindingFlags.NonPublic | BindingFlags.Static)!;
  var dataType = type.GetMethod("GetDataType", BindingFlags.NonPublic | BindingFlags.Static)!;
  object Spec(string id) => dataType.Invoke(null, new object[] { new Parameter { Definition = new Definition { Spec = new ForgeTypeId(id) } } });
  var builtIn = type.GetMethod("BuiltInParameterOf", BindingFlags.NonPublic | BindingFlags.Static)!;
  string BuiltIn(Definition d) => builtIn.Invoke(null, new object[] { d })?.ToString();
  return new JObject {
   ["systemFamily"] = (string)familyName.Invoke(null, new object[] { new ElementType { FamilyName = "Conduit with Fittings" } }),
   ["emptyFamily"] = (string)familyName.Invoke(null, new object[] { new ElementType { FamilyName = "" } }),
   ["noSpec"] = (string)Spec(""),
   ["stringSpec"] = (string)Spec("autodesk.spec:spec.string-2.0.0"),
   ["category"] = BuiltIn(new InternalDefinition { Name = "Category", BuiltInParameter = BuiltInParameter.ELEM_CATEGORY_PARAM }),
   ["categoryMt"] = BuiltIn(new InternalDefinition { Name = "Category", BuiltInParameter = BuiltInParameter.ELEM_CATEGORY_PARAM_MT }),
   ["shared"] = BuiltIn(new Definition { Name = "Shared" }),
   ["invalid"] = BuiltIn(new InternalDefinition { Name = "Project" })
  }.ToString();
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
