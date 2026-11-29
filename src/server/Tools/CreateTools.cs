using System.Threading.Tasks;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("create")]
    public class CreateTools
    {
        [McpServerTool(Name = "revit_create_line_based_element", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a wall from two points. Params: elementType (wall is the only supported value), startX/Y, endX/Y (mm), level (name), typeId (optional; must be a wall type, any other type fails), height (mm, default 3000).")]
        public static async Task<string> CreateLineBasedElement(string elementType, double startX, double startY, double endX, double endY, string level = "", long? typeId = null, double height = 3000)
            => await ToolGateway.CallAsync("create_line_based_element", new { elementType, startX, startY, endX, endY, level, typeId, height });

        [McpServerTool(Name = "revit_create_point_based_element", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a OneLevelBased or OneLevelBasedHosted family (door, window, furniture). typeId from revit_get_available_family_types; x/y/z are model coordinates in mm; level is a name; optional rotation_degrees is an incremental counterclockwise rotation about the vertical Z axis at the placed point relative to the instance's initial orientation, applied in the same transaction. Hosted families require host_id of the intended local host; no host is inferred. Non-hosted families ignore host_id with a warning. Work-plane/face and other placement types are unsupported. Validates actual host, position within 1 mm, and rotation before commit; returns placement_type, actual host_id, location_mm, requested rotation_degrees and actual_rotation_degrees.")]
        public static async Task<string> CreatePointBasedElement(long typeId, double x, double y, double z = 0, string level = "", long? host_id = null, double? rotation_degrees = null)
            => await ToolGateway.CallAsync("create_point_based_element", new { typeId, x, y, z, level, host_id, rotation_degrees });

        [McpServerTool(Name = "revit_create_surface_based_element", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a surface-based element (floor, ceiling). Params: elementType, points (JSON array of {x,y} in mm, min 3), level (name), typeId (optional). Example points: [{\"x\":0,\"y\":0},{\"x\":6000,\"y\":0},{\"x\":6000,\"y\":4000},{\"x\":0,\"y\":4000}].")]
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

        [McpServerTool(Name = "revit_create_room", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create and place a room. Params: x/y (mm), level (name), name (optional), number (optional).")]
        public static async Task<string> CreateRoom(double x, double y, string level = "", string name = "", string number = "")
            => await ToolGateway.CallAsync("create_room", new { x, y, level, name, number });

        [McpServerTool(Name = "revit_create_group_from_elements", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a Revit group from two or more element ids. Optional name renames the generated group type.")]
        public static async Task<string> CreateGroupFromElements(long[] elementIds, string name = "")
            => await ToolGateway.CallAsync("create_group_from_elements", new { elementIds, name });
    }
}
