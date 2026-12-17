using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Creates a named model ReferencePlane from an origin, an in-plane X direction and a plane
    /// normal (all millimetres). WorkPlaneBased families are hosted on such a plane, allowing
    /// placement oriented out of the horizontal level plane.
    /// </summary>
    public class CreateReferencePlaneHandler : IRevitCommand
    {
        private const double MmPerFoot = 304.8;
        private const double DirectionTolerance = 1e-6;
        private const double PlaneTolerance = 1e-6;

        public string Name => "create_reference_plane";
        public string Description => "Create a named reference plane from origin (mm), an in-plane x_direction and a normal. Returns plane_id, elementId, name, x_axis, y_axis and normal (mm). WorkPlaneBased families are hosted on this plane.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""name"":{""type"":""string"",""description"":""Unique name for the reference plane.""},""origin"":{""type"":""object"",""description"":""Plane origin {x,y,z} in mm."",""properties"":{""x"":{""type"":""number""},""y"":{""type"":""number""},""z"":{""type"":""number""}},""required"":[""x"",""y"",""z""]},""x_direction"":{""type"":""object"",""description"":""In-plane local X direction {x,y,z}; must be perpendicular to normal.""},""normal"":{""type"":""object"",""description"":""Plane normal {x,y,z}; defines the local Z axis and the side the plane faces.""},""bubble_length_mm"":{""type"":""number"",""default"":2000,""exclusiveMinimum"":0}},""required"":[""name"",""origin"",""x_direction"",""normal""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app?.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try { request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson); }
            catch (Exception ex) { return CommandResult.Fail("Parameters must be a JSON object: " + ex.Message); }

            var name = request.Value<string>("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return CommandResult.Fail("name is required.");
            if (name.Length > 100)
                return CommandResult.Fail("name must be 100 characters or fewer.");
            var originMm = ReadPoint(request["origin"]);
            if (originMm == null) return CommandResult.Fail("origin {x,y,z} in mm is required.");
            var xDirectionMm = ReadPoint(request["x_direction"]);
            if (xDirectionMm == null) return CommandResult.Fail("x_direction {x,y,z} is required.");
            var normalMm = ReadPoint(request["normal"]);
            if (normalMm == null) return CommandResult.Fail("normal {x,y,z} is required.");
            var bubbleLengthMm = request.Value<double?>("bubble_length_mm") ?? 2000.0;

            if (bubbleLengthMm <= 0 || double.IsNaN(bubbleLengthMm) || double.IsInfinity(bubbleLengthMm))
                return CommandResult.Fail("bubble_length_mm must be a positive finite number.");
            if (xDirectionMm.GetLength() < DirectionTolerance)
                return CommandResult.Fail("x_direction must be a non-zero vector.");
            if (normalMm.GetLength() < DirectionTolerance)
                return CommandResult.Fail("normal must be a non-zero vector.");

            var xDirection = xDirectionMm.Normalize();
            var normal = normalMm.Normalize();
            if (Math.Abs(xDirection.DotProduct(normal)) > DirectionTolerance)
                return CommandResult.Fail("x_direction must be perpendicular to normal.");

            var origin = originMm * (1.0 / MmPerFoot);
            var bubbleEnd = origin;
            var freeEnd = origin + xDirection * (bubbleLengthMm / MmPerFoot);
            // Revit orients the reference plane's own Z as -(line direction x cut direction):
            // pass cut = x_direction x normal so the plane's reported normal stays the requested one.
            var cut = xDirection.CrossProduct(normal);

            var view = SelectModelView(doc);
            if (view == null)
                return CommandResult.Fail("No model view (plan, section, elevation or 3D view) is available to create the reference plane.");

            using (var tx = new Transaction(doc, "MCP: Create reference plane"))
            {
                tx.Start();
                try
                {
                    var plane = doc.Create.NewReferencePlane(bubbleEnd, freeEnd, cut, view);
                    if (plane == null)
                        throw new InvalidOperationException("Revit returned no reference plane.");
                    plane.Name = name;
                    doc.Regenerate();

                    if (!string.Equals(plane.Name, name, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Revit renamed the reference plane to '{plane.Name}'; the requested name '{name}' is not unique.");

                    var geometry = plane.GetPlane();
                    if (geometry == null)
                        throw new InvalidOperationException("The new reference plane has no geometry.");
                    var actualNormal = geometry.Normal;
                    if (actualNormal == null || actualNormal.GetLength() < 0.5 || Math.Abs(actualNormal.DotProduct(normal) - 1.0) > PlaneTolerance)
                        throw new InvalidOperationException("Revit oriented the reference plane with normal " + Describe(actualNormal) + " instead of the requested " + Describe(normal) + ".");
                    if (Math.Abs((origin - geometry.Origin).DotProduct(normal)) > PlaneTolerance)
                        throw new InvalidOperationException("The reference plane does not pass through the requested origin.");

                    var id = RevitCompat.GetId(plane.Id);
                    var result = new
                    {
                        plane_id = id,
                        elementId = id,
                        name = plane.Name,
                        view = view.Name,
                        origin_mm = ToMillimetres(geometry.Origin),
                        x_axis = ToDirection(geometry.XVec),
                        y_axis = ToDirection(geometry.YVec),
                        normal = ToDirection(geometry.Normal),
                        bubble_length_mm = bubbleLengthMm
                    };
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit the reference plane.");
                    return CommandResult.Ok(result);
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to create reference plane: {ex.Message}");
                }
            }
        }

        private static View SelectModelView(Document doc)
        {
            if (IsValidModelView(doc.ActiveView))
                return doc.ActiveView;

            var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .FirstOrDefault(v => IsValidModelView(v));
            if (plans != null)
                return plans;

            return new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(v => IsValidModelView(v));
        }

        private static bool IsValidModelView(View view)
        {
            if (view == null || view.IsTemplate)
                return false;
            switch (view.ViewType)
            {
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                case ViewType.AreaPlan:
                case ViewType.Elevation:
                case ViewType.Section:
                case ViewType.Detail:
                case ViewType.ThreeD:
                    return true;
                default:
                    return false;
            }
        }

        private static XYZ ReadPoint(JToken token)
        {
            if (token == null || token.Type != JTokenType.Object)
                return null;
            var obj = (JObject)token;
            double? Read(string key)
            {
                var value = obj.Value<double?>(key);
                return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) ? value : null;
            }
            var x = Read("x"); var y = Read("y"); var z = Read("z");
            if (!x.HasValue || !y.HasValue || !z.HasValue)
                return null;
            return new XYZ(x.Value, y.Value, z.Value);
        }

        private static object ToMillimetres(XYZ point) => new
        {
            x = Math.Round(point.X * MmPerFoot, 6),
            y = Math.Round(point.Y * MmPerFoot, 6),
            z = Math.Round(point.Z * MmPerFoot, 6)
        };

        private static object ToDirection(XYZ vector) => new
        {
            x = Math.Round(vector.X, 9),
            y = Math.Round(vector.Y, 9),
            z = Math.Round(vector.Z, 9)
        };

        private static string Describe(XYZ vector) => vector == null
            ? "none"
            : FormattableString.Invariant($"({vector.X:0.######}, {vector.Y:0.######}, {vector.Z:0.######})");
    }
}
