using System.Threading.Tasks;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Handlers;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("modify")]
    public class ModifyTools
    {
        [McpServerTool(Name = "revit_move_elements", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Translate existing elements by dx_mm/dy_mm/dz_mm along the model X/Y/Z axes (project north, not true north); every element moves by the same delta; restore with Revit Undo. Use for furniture placement and offsets. All three millimetre deltas are required. Rejects missing IDs, types, pinned elements and individual group members. Supports elements with a point or bounded curve location; constrained movement rolls back the entire selection. Returns actual before/after placement. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> MoveElements(long[] elementIds, double dx_mm, double dy_mm, double dz_mm)
            => await ToolGateway.CallAsync("move_elements", new { elementIds, dx_mm, dy_mm, dz_mm });

        [McpServerTool(Name = "revit_preview_changes", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description(
            "Show what commands would do before doing them: runs them, exports one view before and after, attempts to roll everything back and returns before, after and diff images (old place orange, new place blue). " +
            "Use it to let the user approve a change. Call revit_survey_change_impact first, preview, and after approval send the same commands to revit_batch_execute, then read back the result. " +
            "Only move_elements can be previewed for now. " +
            "Experimental, listed only when the user turns it on (--enable-preview-changes or Settings > Experimental). " +
            "Use it for small edits: moving a few elements seen in one view. It cannot preview creating elements or compare design options, and should not be used on large workshared models yet; " +
            "for those, describe the change and use revit_survey_change_impact instead of falling back to revit_send_code_to_revit. " +
            "Input: commands - the JSON array revit_batch_execute takes, e.g. " +
            "'[{\"command\":\"move_elements\",\"params\":{\"elementIds\":[1234],\"dx_mm\":500,\"dy_mm\":0,\"dz_mm\":0}}]'. " +
            "results[].data.before holds each element's placement; compare it with the model before committing, in case it changed since the preview. " +
            "Preview attempts to roll back all model changes; if rollback cannot be confirmed or Revit retains changes (MODEL_MAY_HAVE_CHANGED, group_rolled_back=false), inspect the returned diagnostics and use Revit Undo or close without saving to restore before proceeding. On a workshared model, elements you do not already own are refused; borrowed_element_ids, confirmed_borrowed_ids, and indirect_owned_touched_ids report ownership side effects. " +
            "Returns saved paths, and the images inline when they fit the response cap (inline_images gives their order).")]
        public static async Task<string> PreviewChanges(
            string commands,
            [System.ComponentModel.Description("Plan, elevation, section or 3D view to export; default the active view.")] long? view_id = null,
            int pixel_size = 1024,
            [System.ComponentModel.Description("'changes' (default) crops both images to the changed elements for the export only; 'view' keeps the view's own crop.")] string frame = "changes",
            bool include_image = true)
        {
            var blocked = ServerState.BlockIfReadOnly("preview_changes");
            if (blocked != null) return blocked;

            _ = include_image; // Applied server-side by RuntimeToolFilter.AttachCaptureImage; not forwarded to the plugin.
            return await ToolGateway.CallWithParamsAsync("preview_changes", () =>
            {
                var parsed = JArray.Parse(commands, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
                var error = PreviewRules.CommandError(parsed);
                if (error != null) throw new System.ArgumentException(error);
                return new { commands = parsed, view_id, pixel_size, frame };
            });
        }

        [McpServerTool(Name = "revit_rotate_elements", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Rotate existing elements about a vertical axis; restore with Revit Undo. angle_degrees is positive counterclockwise when viewed from above. There is no default pivot; pass exactly one of: " +
            "(1) pivot_x_mm and pivot_y_mm (pivot_z_mm is optional and does not change a vertical-axis turn): one pivot for the whole selection, which turns together like Revit Rotate with a placed center. The pivot is in model coordinates (mm from the internal origin, the frame of location_mm), not Project Base Point or Survey Point coordinates. " +
            "(2) pivot_mode='each_location': each element turns in place about its own location, which is a family instance's insertion point (not its geometric center) or the midpoint of a wall's or beam's location line. " +
            "Supports point or bounded curve locations. Invalid or constrained selections roll back atomically; returns actual before/after placement. Example: elementIds=[123,456], angle_degrees=90, pivot_mode='each_location'. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> RotateElements(long[] elementIds, double angle_degrees, double? pivot_x_mm = null, double? pivot_y_mm = null, double? pivot_z_mm = null,
            string pivot_mode = null)
            => await ToolGateway.CallAsync("rotate_elements", new { elementIds, angle_degrees, pivot_x_mm, pivot_y_mm, pivot_z_mm, pivot_mode });

        [McpServerTool(Name = "revit_operate_element", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Change element visibility or graphics; restore document changes with Revit Undo. Select/hide/isolate/color elements in current view. operation: select (highlight), hide, unhide, isolate (hide everything else), setcolor (RGB override). elementIds: JSON int array e.g. '[12345, 67890]'. For setcolor: r/g/b 0-255 (default red 255,0,0). Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> OperateElement(string operation, string elementIds, byte r = 255, byte g = 0, byte b = 0)
            => await ToolGateway.CallWithParamsAsync("operate_element", () =>
            {
                var parsedIds = JArray.Parse(elementIds).ToObject<long[]>();
                return new { operation, elementIds = parsedIds, r, g, b };
            });

        [McpServerTool(Name = "revit_color_elements", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Overwrite element graphics; restore them with Revit Undo. Color-code all matching elements by parameter value. maxGroups caps response detail only; mutation summary remains complete. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> ColorElements(string category, string parameterName, int maxGroups = 100)
            => await ToolGateway.CallAsync("color_elements", new { category, parameterName, max_groups = maxGroups });

        [McpServerTool(Name = "revit_set_element_parameter_values", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Replace instance parameter values; restore them with Revit Undo. Set an instance parameter on multiple elements. valueType can be auto/string/integer/double/elementId/display/internal. Plain numeric doubles use mm (all length-family specs including PipeSize/DuctSize/insulation), m2 (area), m3 (volume), and deg (angle); append an explicit Metric or Imperial unit (e.g. '32 mm', '4 in', '1.5 ft', '25000000 mm2') to override. Use valueType='display' for project-formatted strings or unmapped physical specs (Flow/Pressure/Slope), or valueType='internal' for raw Revit internal units. dryRun=true returns old and planned values without writing. For many elements, change one first and check it before the rest. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> SetElementParameterValues(long[] elementIds, string parameterName, string value, string valueType = "auto", bool dryRun = false)
            => await ToolGateway.CallAsync("set_element_parameter_values", new { elementIds, parameterName, value, valueType, dryRun });

        [McpServerTool(Name = "revit_set_type_parameter_values", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Replace type parameter values; restore them with Revit Undo. Set a type parameter on explicit type ids or on the types resolved from element ids. valueType can be auto/string/integer/double/elementId/display/internal. Plain numeric doubles use mm (all length-family specs including PipeSize/DuctSize/insulation), m2 (area), m3 (volume), and deg (angle); append an explicit Metric or Imperial unit (e.g. '32 mm', '4 in', '1.5 ft', '25000000 mm2') to override. Use valueType='display' for project-formatted strings or unmapped physical specs (Flow/Pressure/Slope), or valueType='internal' for raw Revit internal units. dryRun=true returns old and planned values without writing. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> SetTypeParameterValues(string parameterName, string value, long[] typeIds = null, long[] elementIds = null, string valueType = "auto", bool dryRun = false)
            => await ToolGateway.CallAsync("set_type_parameter_values", new { parameterName, value, typeIds, elementIds, valueType, dryRun });

        [McpServerTool(Name = "revit_change_element_type", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Replace element types; restore them with Revit Undo. Change one or more elements to a target ElementType id after validating type compatibility. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> ChangeElementType(long[] elementIds, long typeId)
            => await ToolGateway.CallAsync("change_element_type", new { elementIds, typeId });

        [McpServerTool(Name = "revit_assign_elements_to_workset", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Replace element workset assignments; restore them with Revit Undo. Assign elements to a user workset by worksetId or worksetName in a workshared document. dryRun=true checks every element without writing. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> AssignElementsToWorkset(long[] elementIds, long? worksetId = null, string worksetName = "", bool dryRun = false)
            => await ToolGateway.CallAsync("assign_elements_to_workset", new { elementIds, worksetId, worksetName, dryRun });

        [McpServerTool(Name = "revit_set_wall_top", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description(
            "Replace walls' top constraint; restore it with Revit Undo. Attach walls to a level (Top Constraint: Up to level) with an optional top_offset in mm. " +
            "Use after revit_create_line_based_element, which only sets an unconnected height. Every wall is checked first: a non-wall id or a top at or below a wall's base changes nothing. " +
            "Returns the stored constraint, offset and height per wall. Example: wall_ids=[1234,1235], top_level='Roof', top_offset=0. dry_run=true runs the checks without writing. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> SetWallTop(long[] wall_ids, string top_level, double top_offset = 0, bool dry_run = false)
        {
            var blocked = ServerState.BlockIfReadOnly("set_wall_top");
            if (blocked != null) return blocked;
            return await ToolGateway.CallAsync("set_wall_top", new { wall_ids, top_level, top_offset, dry_run });
        }
    }
}
