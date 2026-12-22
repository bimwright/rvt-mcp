namespace RvtMcp.Tests;

/// <summary>
/// What ParameterWriter.cs needs from a test-only Revit API seam and most seams do not have. These are extension
/// methods, so a seam that defines a member itself keeps its own. HandlerProbe adds them with the source file.
/// </summary>
internal static class ParameterWriterSeam
{
    public const string Source = "src/shared/Infrastructure/ParameterWriter.cs";

    public const string Types = """

namespace Autodesk.Revit.Exceptions { public class RegenerationFailedException : System.Exception {} }
namespace Autodesk.Revit.DB {
 public static class ParameterWriterSeam {
  public static string AsString(this Parameter p) => throw new System.NotSupportedException(); public static int AsInteger(this Parameter p) => throw new System.NotSupportedException();
  public static double AsDouble(this Parameter p) => throw new System.NotSupportedException(); public static ElementId AsElementId(this Parameter p) => throw new System.NotSupportedException();
  public static bool Set(this Parameter p, string v) => throw new System.NotSupportedException(); public static bool Set(this Parameter p, int v) => throw new System.NotSupportedException();
  public static bool Set(this Parameter p, double v) => throw new System.NotSupportedException(); public static bool Set(this Parameter p, ElementId v) => throw new System.NotSupportedException();
  public static bool SetValueString(this Parameter p, string v) => throw new System.NotSupportedException(); public static string AsValueString(this Parameter p) => null;
  public static object GetUnits(this Document d) => null; public static void Regenerate(this Document d) {}
 }
}
""";

    public const string SpecResolverSource = "src/shared/Infrastructure/ParameterSpecResolver.cs";
    public const string UnitConverterSource = "src/shared/Infrastructure/ParameterUnitConverter.cs";

    /// <summary>For a seam without unit types: every parameter is a plain number.</summary>
    public const string SpecResolver = """

namespace RvtMcp.Plugin { internal static class ParameterSpecResolver { internal static void Resolve(Autodesk.Revit.DB.Parameter parameter, out string specId, out string specKind) { specId = null; specKind = ParameterUnitConverter.SpecDimensionless; } } }
""";

    public const string UnitFormat = """

namespace Autodesk.Revit.DB { public static class UnitFormatUtils { public static bool TryParse(object units, object spec, string text, out double value) => throw new System.NotSupportedException(); public static string Format(object units, object spec, double value, bool forEditing) => throw new System.NotSupportedException(); } }
""";
}
