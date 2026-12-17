using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class CreatePointBasedElementHandler : IRevitCommand
    {
        private const double MmPerFoot = 304.8;
        private const double PlacementTolerance = 1.0 / 304.8;
        private const double AngleTolerance = 1e-6;
        public string Name => "create_point_based_element";
        public string Description => "Create a OneLevelBased, OneLevelBasedHosted or WorkPlaneBased family at model coordinates in mm, with optional rotation_degrees (incremental counterclockwise degrees about the vertical Z axis for level-based families, or about the reference-plane normal for WorkPlaneBased families, relative to the instance's initial orientation). " +
            "Hosted families require host_id; no host is inferred. Non-hosted families ignore host_id with a warning. " +
            "WorkPlaneBased families require reference_plane_id or reference_plane_name (create one with create_reference_plane) and optionally reference_direction, the family's local X axis in that plane; without it the plane's own X axis is used with a warning. " +
            "Face-based and other placement types are unsupported. Host, actual position (within 1 mm), orientation and requested rotation are verified in one transaction before commit; returns requested rotation_degrees and actual_rotation_degrees.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""typeId"":{""type"":""integer""},""x"":{""type"":""number""},""y"":{""type"":""number""},""z"":{""type"":""number""},""level"":{""type"":""string""},""host_id"":{""type"":""integer"",""description"":""Required for OneLevelBasedHosted families; ignored with a warning for OneLevelBased families. Local host ElementId; no automatic host selection.""},""reference_plane_id"":{""type"":""integer"",""description"":""Reference plane ElementId for WorkPlaneBased families. Provide reference_plane_id or reference_plane_name, not both.""},""reference_plane_name"":{""type"":""string"",""description"":""Unique reference plane name for WorkPlaneBased families; provide reference_plane_id or reference_plane_name, not both.""},""reference_direction"":{""type"":""object"",""description"":""Plane-local X direction {x,y,z} for WorkPlaneBased families; must be perpendicular to the plane normal. Defaults to the plane's own X axis with a warning."",""properties"":{""x"":{""type"":""number""},""y"":{""type"":""number""},""z"":{""type"":""number""}},""required"":[""x"",""y"",""z""]},""rotation_degrees"":{""type"":""number"",""description"":""Optional incremental counterclockwise rotation in degrees about the vertical Z axis (level-based) or the reference-plane normal (WorkPlaneBased) through the placed point, relative to the placed instance's initial orientation, applied in the same transaction before commit.""}},""required"":[""typeId"",""x"",""y""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            try { return ExecuteCore(app, paramsJson); }
            catch (Exception ex) { return CommandResult.Fail($"Failed to create instance: {ex.Message}"); }
        }

        private CommandResult ExecuteCore(UIApplication app, string paramsJson)
        {
            var doc = app?.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var typeId = request.Value<long?>("typeId");
            if (!typeId.HasValue) return CommandResult.Fail("typeId is required.");
            var x = Coordinate(request, "x");
            var y = Coordinate(request, "y");
            var z = request["z"] == null || request["z"].Type == JTokenType.Null ? 0 : Coordinate(request, "z");
            var levelName = request.Value<string>("level");
            var hostId = request.Value<long?>("host_id");
            var rotationDegrees = OptionalRotation(request);
            var referencePlaneId = request.Value<long?>("reference_plane_id");
            var referencePlaneName = request.Value<string>("reference_plane_name")?.Trim();
            var referenceDirection = OptionalDirection(request["reference_direction"]);

            var point = new XYZ(x / MmPerFoot, y / MmPerFoot, z / MmPerFoot);

            var familySymbol = doc.GetElement(RevitCompat.ToElementId(typeId.Value)) as FamilySymbol;
            if (familySymbol == null)
                return CommandResult.Fail($"Family type with ID {typeId} not found. Use get_available_family_types to find valid IDs.");

            // Metadata failures must not fall through to the unhosted overload.
            var placementType = familySymbol.Family.FamilyPlacementType;
            var isWorkPlane = placementType == FamilyPlacementType.WorkPlaneBased;
            Element host = null;
            ReferencePlane referencePlane = null;
            XYZ planeNormal = null;
            XYZ referenceDirectionToUse = null;
            string warning = null;
            if (referencePlaneId.HasValue && !string.IsNullOrEmpty(referencePlaneName))
                return CommandResult.Fail("Provide reference_plane_id or reference_plane_name, not both.");
            switch (placementType)
            {
                case FamilyPlacementType.OneLevelBased:
                    if (hostId.HasValue) warning = "host_id ignored: this OneLevelBased family does not require a host.";
                    if (referencePlaneId.HasValue || !string.IsNullOrEmpty(referencePlaneName))
                        warning = AppendWarning(warning, "reference plane ignored: this OneLevelBased family is placed on a level.");
                    break;
                case FamilyPlacementType.OneLevelBasedHosted:
                    if (!hostId.HasValue)
                        return CommandResult.Fail("FamilyPlacementType=OneLevelBasedHosted requires host_id. Select the intended host element; no host was inferred and nothing was created.");
                    host = doc.GetElement(RevitCompat.ToElementId(hostId.Value));
                    if (host == null) return CommandResult.Fail($"Host element {hostId.Value} was not found in the active document.");
                    if (referencePlaneId.HasValue || !string.IsNullOrEmpty(referencePlaneName))
                        warning = AppendWarning(warning, "reference plane ignored: this hosted family is placed on host_id.");
                    // Conventional hosted doors/windows require a wall, not an arbitrary element or linked model.
                    var categoryId = familySymbol.Category == null ? (long?)null : RevitCompat.GetId(familySymbol.Category.Id);
                    if ((categoryId == (long)BuiltInCategory.OST_Doors || categoryId == (long)BuiltInCategory.OST_Windows) && !(host is Wall))
                        return CommandResult.Fail("This hosted door/window requires host_id of a wall in the active document.");
                    break;
                case FamilyPlacementType.WorkPlaneBased:
                    if (hostId.HasValue) warning = "host_id ignored: WorkPlaneBased families are hosted by reference_plane_id or reference_plane_name.";
                    referencePlane = ResolveReferencePlane(doc, referencePlaneId, referencePlaneName, out var planeError);
                    if (planeError != null)
                        return CommandResult.Fail(planeError);
                    if (referencePlane == null)
                        return CommandResult.Fail(referencePlaneId.HasValue || !string.IsNullOrEmpty(referencePlaneName)
                            ? "The requested reference plane was not found in the active document. Nothing was created."
                            : "FamilyPlacementType=WorkPlaneBased requires reference_plane_id or reference_plane_name (create one with revit_create_reference_plane). Nothing was created.");
                    var plane = referencePlane.GetPlane();
                    if (plane == null)
                        return CommandResult.Fail($"Reference plane {RevitCompat.GetId(referencePlane.Id)} has no geometry. Nothing was created.");
                    planeNormal = plane.Normal;
                    if (planeNormal == null || planeNormal.GetLength() < 0.5)
                        return CommandResult.Fail($"Reference plane {RevitCompat.GetId(referencePlane.Id)} has no usable normal. Nothing was created.");
                    planeNormal = planeNormal.Normalize();
                    if (referenceDirection != null)
                    {
                        if (Math.Abs(referenceDirection.DotProduct(planeNormal)) > 1e-6)
                            return CommandResult.Fail("reference_direction must lie in the reference plane (perpendicular to its normal). Nothing was created.");
                        referenceDirectionToUse = referenceDirection.Normalize();
                    }
                    else
                    {
                        referenceDirectionToUse = plane.XVec != null && plane.XVec.GetLength() > 0.5
                            ? plane.XVec.Normalize()
                            : new XYZ(0, 1, 0);
                        warning = AppendWarning(warning, "reference_direction omitted: the reference plane's own X axis is used, which may face either way. Pass reference_direction for a deterministic orientation.");
                    }
                    if (Math.Abs((point - plane.Origin).DotProduct(planeNormal)) > PlacementTolerance)
                        return CommandResult.Fail("The placement point is not on the reference plane (more than 1 mm off it). Move x/y/z onto the plane or create the plane through that point. Nothing was created.");
                    host = referencePlane;
                    break;
                default:
                    return CommandResult.Fail($"FamilyPlacementType={placementType} is not supported by this point-placement tool. Nothing was created.");
            }

            // Find level
            Level level = null;
            if (!isWorkPlane)
            {
                if (!string.IsNullOrEmpty(levelName))
                {
                    level = new FilteredElementCollector(doc).OfClass(typeof(Level))
                        .Cast<Level>()
                        .FirstOrDefault(lv => lv.Name.Equals(levelName, StringComparison.OrdinalIgnoreCase));
                    if (level == null) return CommandResult.Fail($"Level '{levelName}' was not found.");
                }
                if (level == null)
                {
                    level = new FilteredElementCollector(doc).OfClass(typeof(Level))
                        .Cast<Level>()
                        .OrderBy(lv => lv.Elevation)
                        .FirstOrDefault();
                }
                if (level == null)
                    return CommandResult.Fail("No level found in the project.");
            }
            else if (!string.IsNullOrEmpty(levelName))
            {
                warning = AppendWarning(warning, "level ignored: WorkPlaneBased instances are hosted by the reference plane.");
            }

            using (var tx = new Transaction(doc, "MCP: Create family instance"))
            {
                tx.Start();
                try
                {
                    if (!familySymbol.IsActive)
                    {
                        familySymbol.Activate();
                        doc.Regenerate();
                    }

                    FamilyInstance instance;
                    if (isWorkPlane)
                    {
                        instance = doc.Create.NewFamilyInstance(referencePlane.GetReference(), point, referenceDirectionToUse, familySymbol);
                    }
                    else
                    {
                        instance = host == null
                            ? doc.Create.NewFamilyInstance(point, familySymbol, level, StructuralType.NonStructural)
                            : doc.Create.NewFamilyInstance(point, familySymbol, host, level, StructuralType.NonStructural);
                    }
                    if (instance == null) throw new InvalidOperationException("NewFamilyInstance returned null.");
                    doc.Regenerate();
                    var actualHost = instance.Host;
                    if (host != null && (actualHost == null || actualHost.Id != host.Id))
                        throw new InvalidOperationException(isWorkPlane
                            ? "Revit did not host the instance on the requested reference plane. Placement was rolled back."
                            : "Revit did not assign the requested host. Placement was rolled back.");
                    var actualLocation = instance.Location as LocationPoint;
                    var actualPoint = actualLocation?.Point;
                    // Some OneLevelBased families interpret the input Z as an offset from
                    // the level. Correct only that measured pattern, not arbitrary constraints.
                    if (!isWorkPlane && host == null && actualHost == null && actualPoint != null
                        && actualPoint.DistanceTo(point) > PlacementTolerance
                        && Math.Abs(actualPoint.X - point.X) <= PlacementTolerance
                        && Math.Abs(actualPoint.Y - point.Y) <= PlacementTolerance
                        && Math.Abs(actualPoint.Z - point.Z - level.ProjectElevation) <= PlacementTolerance)
                    {
                        ElementTransformUtils.MoveElement(doc, instance.Id, new XYZ(0, 0, point.Z - actualPoint.Z));
                        doc.Regenerate();
                        actualLocation = instance.Location as LocationPoint;
                        actualPoint = actualLocation?.Point;
                        actualHost = instance.Host;
                        if (actualHost != null)
                            throw new InvalidOperationException("Revit assigned a host during position correction. Placement was rolled back.");
                    }
                    if (!isWorkPlane && host == null && instance.LevelId != level.Id)
                        throw new InvalidOperationException("Revit did not assign the requested level. Placement was rolled back.");
                    if (actualLocation == null || actualPoint == null || actualPoint.DistanceTo(point) > PlacementTolerance)
                        throw new InvalidOperationException("Revit did not place the instance within 1 mm of the requested model coordinates. Check the host, level and family placement constraints. " + PlacementDiagnostics(point, actualPoint, level) + " Placement was rolled back.");

                    if (isWorkPlane && !BasisMatches(instance, referenceDirectionToUse, planeNormal))
                        throw new InvalidOperationException("Revit placed the instance with an orientation other than the requested reference_direction and plane normal. Placement was rolled back.");

                    var initialRotation = actualLocation.Rotation;
                    XYZ workPlaneInitialBasisX = null;
                    XYZ workPlaneNormal = null;
                    if (rotationDegrees.HasValue)
                    {
                        var radians = (rotationDegrees.Value % 360.0) * Math.PI / 180.0;
                        if (isWorkPlane)
                        {
                            var transform = instance.GetTransform();
                            workPlaneInitialBasisX = transform.BasisX;
                            workPlaneNormal = transform.BasisZ;
                        }
                        if (Math.Abs(radians) > 1e-12)
                        {
                            var axisPoint = actualPoint;
                            var axisDirection = isWorkPlane ? workPlaneNormal : XYZ.BasisZ;
                            ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateBound(axisPoint, axisPoint + axisDirection), radians);
                            doc.Regenerate();
                        }
                        actualLocation = instance.Location as LocationPoint;
                        actualPoint = actualLocation?.Point;
                        actualHost = instance.Host;
                        if (host != null && (actualHost == null || actualHost.Id != host.Id))
                            throw new InvalidOperationException("Revit changed the host during rotation. Placement was rolled back.");
                        if (!isWorkPlane && host == null && actualHost != null)
                            throw new InvalidOperationException("Revit assigned a host during rotation. Placement was rolled back.");
                        if (!isWorkPlane && host == null && instance.LevelId != level.Id)
                            throw new InvalidOperationException("Revit changed the level during rotation. Placement was rolled back.");
                        if (actualLocation == null || actualPoint == null || actualPoint.DistanceTo(point) > PlacementTolerance)
                            throw new InvalidOperationException("Revit moved the instance outside 1 mm of the requested coordinates during rotation. Placement was rolled back.");
                        if (isWorkPlane)
                        {
                            var actualBasisX = instance.GetTransform().BasisX;
                            var expectedBasisX = RotateVector(workPlaneInitialBasisX, workPlaneNormal, radians);
                            if (Math.Abs(actualBasisX.DotProduct(expectedBasisX) - 1.0) > AngleTolerance)
                                throw new InvalidOperationException("Revit did not apply the requested rotation_degrees about the reference-plane normal. Placement was rolled back.");
                        }
                        else if (Math.Abs(Math.IEEERemainder(actualLocation.Rotation - initialRotation - radians, 2 * Math.PI)) > AngleTolerance)
                            throw new InvalidOperationException("Revit did not apply the requested rotation_degrees (for example a hosted or constrained family). Placement was rolled back.");
                    }

                    double? actualRotationDegrees;
                    object basisX = null, basisZ = null;
                    if (isWorkPlane)
                    {
                        var transform = instance.GetTransform();
                        actualRotationDegrees = rotationDegrees.HasValue && workPlaneInitialBasisX != null
                            ? SignedAngleDegrees(workPlaneInitialBasisX, transform.BasisX, workPlaneNormal ?? transform.BasisZ)
                            : 0.0;
                        basisX = ToDirection(transform.BasisX);
                        basisZ = ToDirection(transform.BasisZ);
                    }
                    else
                    {
                        actualRotationDegrees = actualLocation.Rotation * 180.0 / Math.PI;
                    }

                    var result = new
                    {
                        elementId = RevitCompat.GetId(instance.Id),
                        familyName = familySymbol.FamilyName,
                        typeName = familySymbol.Name,
                        category = instance.Category?.Name,
                        placement_type = placementType.ToString(),
                        host_id = actualHost == null ? (long?)null : RevitCompat.GetId(actualHost.Id),
                        reference_plane_id = isWorkPlane ? (long?)RevitCompat.GetId(referencePlane.Id) : null,
                        location_mm = new { x = actualPoint.X * MmPerFoot, y = actualPoint.Y * MmPerFoot, z = actualPoint.Z * MmPerFoot },
                        rotation_degrees = rotationDegrees,
                        actual_rotation_degrees = actualRotationDegrees,
                        basis_x = basisX,
                        basis_z = basisZ,
                        warning
                    };
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit family placement.");
                    return CommandResult.Ok(result);
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to create instance: {ex.Message}");
                }
            }
        }

        private static ReferencePlane ResolveReferencePlane(Document doc, long? id, string name, out string error)
        {
            error = null;
            if (id.HasValue)
                return doc.GetElement(RevitCompat.ToElementId(id.Value)) as ReferencePlane;
            if (string.IsNullOrEmpty(name))
                return null;
            var matches = new FilteredElementCollector(doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>()
                .Where(plane => plane.Name != null && plane.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count > 1)
            {
                error = $"Ambiguous reference_plane_name '{name}': {matches.Count} reference planes share that name. Pass reference_plane_id instead. Nothing was created.";
                return null;
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        private static bool BasisMatches(FamilyInstance instance, XYZ expectedX, XYZ expectedNormal)
        {
            var transform = instance.GetTransform();
            return Math.Abs(transform.BasisZ.DotProduct(expectedNormal) - 1.0) <= 1e-6
                && Math.Abs(transform.BasisX.DotProduct(expectedX) - 1.0) <= 1e-6;
        }

        private static XYZ RotateVector(XYZ vector, XYZ normal, double radians)
        {
            var cos = Math.Cos(radians);
            var sin = Math.Sin(radians);
            var perpendicular = normal.CrossProduct(vector);
            return vector * cos + perpendicular * sin;
        }

        private static double SignedAngleDegrees(XYZ from, XYZ to, XYZ normal)
        {
            var cross = from.CrossProduct(to);
            return Math.Atan2(normal.DotProduct(cross), from.DotProduct(to)) * 180.0 / Math.PI;
        }

        private static object ToDirection(XYZ vector) => new
        {
            x = Math.Round(vector.X, 9),
            y = Math.Round(vector.Y, 9),
            z = Math.Round(vector.Z, 9)
        };

        private static string AppendWarning(string existing, string addition) =>
            string.IsNullOrEmpty(existing) ? addition : existing + " " + addition;

        private static double Coordinate(JObject request, string name)
        {
            var value = request.Value<double?>(name);
            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
                throw new ArgumentException($"{name} must be a finite number in mm.");
            return value.Value;
        }

        private static double? OptionalRotation(JObject request)
        {
            var token = request["rotation_degrees"];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw new ArgumentException("rotation_degrees must be a finite number in degrees.");
            var value = token.Value<double>();
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentException("rotation_degrees must be a finite number in degrees.");
            return value;
        }

        private static XYZ OptionalDirection(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Object)
                throw new ArgumentException("reference_direction must be an object {x,y,z} of finite numbers.");
            var obj = (JObject)token;
            double? Read(string key)
            {
                var value = obj.Value<double?>(key);
                return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) ? value : null;
            }
            var dx = Read("x"); var dy = Read("y"); var dz = Read("z");
            if (!dx.HasValue || !dy.HasValue || !dz.HasValue)
                throw new ArgumentException("reference_direction must be an object {x,y,z} of finite numbers.");
            var direction = new XYZ(dx.Value, dy.Value, dz.Value);
            if (direction.GetLength() < 1e-6)
                throw new ArgumentException("reference_direction must be a non-zero vector.");
            return direction;
        }

        // Records where Revit put the instance before rollback, so a placement miss can be
        // told apart: Z off by the level elevation, an elevation-base offset, or a family constraint.
        private static string PlacementDiagnostics(XYZ requested, XYZ actual, Level level) =>
            FormattableString.Invariant(
                $"requested_mm=({Mm(requested)}), actual_mm=({(actual == null ? "none" : Mm(actual))}), level '{(level == null ? "none" : level.Name)}' elevation_mm={(level == null ? 0 : level.Elevation * MmPerFoot):0.###}, project_elevation_mm={(level == null ? 0 : level.ProjectElevation * MmPerFoot):0.###}.");

        private static string Mm(XYZ p) =>
            FormattableString.Invariant($"{p.X * MmPerFoot:0.###}, {p.Y * MmPerFoot:0.###}, {p.Z * MmPerFoot:0.###}");
    }
}
