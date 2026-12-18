using System;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("create")]
    public class CreateTools
    {
        [McpServerTool(Name = "revit_create_line_based_element", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a wall from two points. Params: elementType (wall is the only supported value), startX/Y, endX/Y (mm), level (name of an existing level; omitted = first level), typeId (optional; must be a wall type, any other type fails), height (mm, default 3000).")]
        public static async Task<string> CreateLineBasedElement(string elementType, double startX, double startY, double endX, double endY, string level = "", long? typeId = null, double height = 3000)
            => await ToolGateway.CallAsync("create_line_based_element", new { elementType, startX, startY, endX, endY, level, typeId, height });

        [McpServerTool(Name = "revit_create_point_based_element", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a OneLevelBased, OneLevelBasedHosted or WorkPlaneBased family (door, window, furniture, work-plane component). typeId from revit_get_available_family_types; x/y/z are model coordinates in mm; level is a name; optional rotation_degrees is an incremental counterclockwise rotation about the vertical Z axis (level-based) or the reference-plane normal (WorkPlaneBased) at the placed point relative to the instance's initial orientation, applied in the same transaction. Hosted families require host_id of the intended local host; no host is inferred. Non-hosted families ignore host_id with a warning. WorkPlaneBased families require reference_plane_id or reference_plane_name (see revit_create_reference_plane) and accept an optional reference_direction_x/y/z giving the family's local X axis in that plane; without it the plane's own X axis is used with a warning. Face-based and other placement types are unsupported. Validates actual host, position within 1 mm, orientation and rotation before commit; returns placement_type, actual host_id, reference_plane_id, location_mm, requested rotation_degrees and actual_rotation_degrees.")]
        public static async Task<string> CreatePointBasedElement(long typeId, double x, double y, double z = 0, string level = "", long? host_id = null, double? rotation_degrees = null, long? reference_plane_id = null, string reference_plane_name = "", double? reference_direction_x = null, double? reference_direction_y = null, double? reference_direction_z = null)
            => await ToolGateway.CallWithParamsAsync("create_point_based_element", () =>
            {
                object direction = null;
                if (reference_direction_x.HasValue || reference_direction_y.HasValue || reference_direction_z.HasValue)
                {
                    if (!reference_direction_x.HasValue || !reference_direction_y.HasValue || !reference_direction_z.HasValue)
                        throw new ArgumentException("reference_direction_x, reference_direction_y and reference_direction_z are required together.");
                    direction = new { x = reference_direction_x.Value, y = reference_direction_y.Value, z = reference_direction_z.Value };
                }
                return new { typeId, x, y, z, level, host_id, rotation_degrees, reference_plane_id, reference_plane_name, reference_direction = direction };
            });

        [McpServerTool(Name = "revit_create_surface_based_element", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a surface-based element (floor, ceiling). Params: elementType, points (JSON array of {x,y} in mm, min 3), level (name of an existing level; omitted = first level), typeId (optional; must be a floor or ceiling type matching elementType). Example points: [{\"x\":0,\"y\":0},{\"x\":6000,\"y\":0},{\"x\":6000,\"y\":4000},{\"x\":0,\"y\":4000}].")]
        public static async Task<string> CreateSurfaceBasedElement(string elementType, string points, string level = "", long? typeId = null)
            => await ToolGateway.CallWithParamsAsync("create_surface_based_element", () =>
            {
                var parsedPoints = JArray.Parse(points);
                return new { elementType, points = parsedPoints, level, typeId };
            });

        [McpServerTool(Name = "revit_create_level", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a level at specified elevation. Params: elevation (mm), name (optional).")]
        public static async Task<string> CreateLevel(double elevation, string name = "")
            => await ToolGateway.CallAsync("create_level", new { elevation, name });

        [McpServerTool(Name = "revit_create_grid", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a grid line. Params: startX/Y, endX/Y (mm), name (optional).")]
        public static async Task<string> CreateGrid(double startX, double startY, double endX, double endY, string name = "")
            => await ToolGateway.CallAsync("create_grid", new { startX, startY, endX, endY, name });

        [McpServerTool(Name = "revit_create_reference_plane", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a named model reference plane from an origin (mm), an in-plane X direction and a normal, then return its plane_id, elementId, name, axes and normal in mm. WorkPlaneBased families are hosted on this plane; revit_create_point_based_element takes its plane_id or name plus a reference direction. The normal sets the plane's local Z and the side instances extrude toward; x_direction sets its local X and must be perpendicular to the normal. Fails if Revit orients the plane differently from the request, and nothing is created.")]
        public static async Task<string> CreateReferencePlane(string name, double originX, double originY, double originZ, double xDirectionX, double xDirectionY, double xDirectionZ, double normalX, double normalY, double normalZ, double bubbleLengthMm = 2000)
            => await ToolGateway.CallAsync("create_reference_plane", new
            {
                name,
                origin = new { x = originX, y = originY, z = originZ },
                x_direction = new { x = xDirectionX, y = xDirectionY, z = xDirectionZ },
                normal = new { x = normalX, y = normalY, z = normalZ },
                bubble_length_mm = bubbleLengthMm
            });

        [McpServerTool(Name = "revit_create_room", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create and place a room at a point. Params: x/y (mm), level (name of an existing level; omitted = first level; no plan view of it is needed), name (optional), number (optional).")]
        public static async Task<string> CreateRoom(double x, double y, string level = "", string name = "", string number = "")
            => await ToolGateway.CallAsync("create_room", new { x, y, level, name, number });

        [McpServerTool(Name = "revit_create_group_from_elements", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a Revit group from two or more element ids. Optional name renames the generated group type.")]
        public static async Task<string> CreateGroupFromElements(long[] elementIds, string name = "")
            => await ToolGateway.CallAsync("create_group_from_elements", new { elementIds, name });
    }
}
