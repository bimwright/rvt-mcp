using System;
using System.Collections.Generic;

namespace RvtMcp.Plugin
{
    /// <summary>File/document read policy shared with the plugin. Kept equal to MCP annotations by tests.</summary>
    public static class ToolReadPolicy
    {
        public const string AddinPairingRequired = "PAIRING_REQUIRED: the selected Revit add-in does not support the gateway's required safety protocols. "
            + "Update the gateway and Revit add-in together from the same rvt-mcp Setup release, restart Revit, and reconnect/restart the MCP client. No model mutation was started.";
        public const string GatewayPairingRequired = "PAIRING_REQUIRED: the command was not started. The connected rvt-mcp gateway does not support the safety protocols required by this Revit add-in. "
            + "Update the gateway and Revit add-in together from the same rvt-mcp Setup release, restart Revit, and reconnect/restart the MCP client.";

        public static readonly ISet<string> ReadOnlyCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "list_code_modules",
            "analyze_usage_patterns",
            "activate_view",
            "ai_element_filter",
            "analyze_geometry_complexity",
            "analyze_mep_network",
            "analyze_model_statistics",
            "analyze_sheet_layout",
            "analyze_structural_connections",
            "analyze_view_naming_patterns",
            "audit_families",
            "clash_detection",
            "compute_element_area",
            "compute_element_volume",
            "detect_firm_profile",
            "detect_system_elements",
            "find_elements_in_volume",
            "find_mep_disconnects",
            "find_overlapping_elements",
            "find_schedule_elements",
            "find_undimensioned_elements",
            "find_untagged_elements",
            "get_assembly_members",
            "get_available_family_types",
            "get_current_target",
            "health",
            "get_current_view_info",
            "get_document_state",
            "get_change_records",
            "get_failure_records",
            "get_operation_status",
            "lookup_message",
            "get_element_bounding_box",
            "get_element_centroid",
            "get_element_details",
            "get_element_geometry",
            "get_element_parameters",
            "get_element_relationships",
            "get_family_instances",
            "get_group_members",
            "get_link_coordinate_system",
            "get_link_elements",
            "get_material_properties",
            "get_material_quantities",
            "get_mep_element_connectors",
            "get_model_warnings_summary",
            "get_panel_schedule",
            "get_print_settings",
            "get_project_coordinate_system",
            "get_room_boundaries",
            "get_room_openings",
            "get_schedulable_fields",
            "get_schedule_data",
            "get_schedule_definition",
            "get_schedule_formulas",
            "get_selected_elements",
            "get_structural_loads",
            "get_system_inventory",
            "get_titleblock_parameters",
            "get_type_parameters",
            "get_view_visibility",
            "get_viewport_geometry",
            "get_workflow",
            "list_areas",
            "list_assemblies",
            "list_available_targets",
            "list_baked_tools",
            "list_export_settings",
            "list_family_types_in_family",
            "list_groups",
            "list_keynotes",
            "list_linked_cad",
            "list_linked_models",
            "list_loaded_families",
            "list_materials",
            "list_mep_systems",
            "list_phases",
            "list_project_parameter_bindings",
            "list_project_parameters",
            "list_rebar",
            "list_recent_models",
            "list_revisions",
            "list_rooms",
            "list_saved_selections",
            "list_schedules",
            "list_shared_parameters",
            "list_sheets",
            "list_titleblocks",
            "list_view_filters",
            "list_view_templates",
            "list_worksets",
            "load_selection",
            "measure_distance_between_elements",
            "project_point_onto_face",
            "raycast_from_point",
            "report_task_result",
            "get_report",
            "get_report_activity",
            "get_report_history",
            "select_elements",
            "show_element_in_view",
            "show_issue",
            "show_message",
            "show_report",
            "describe_api",
            "suggest_view_name_corrections",
            "survey_change_impact",
            "workflow_model_audit",
        };

        public static bool IsReadOnly(string command) => command != null && ReadOnlyCommands.Contains(command);

        // Opening a model establishes the active document; it does not mutate the previous document.
        public static bool RequiresDocumentConfirmation(string command) => !IsReadOnly(command)
            && !string.Equals(command, "open_model", StringComparison.OrdinalIgnoreCase);

        public static string DocumentRejection(string command, string expectedDocumentId, string activeDocumentId,
            bool gatewayConfirmsDocuments = true)
        {
            if (!RequiresDocumentConfirmation(command)) return null;
            if (string.IsNullOrWhiteSpace(expectedDocumentId) && !gatewayConfirmsDocuments)
                return GatewayPairingRequired;
            // An explicitly selected Home process has no document to confirm. A queued
            // script must still be rejected if a document opens before it executes.
            if (string.IsNullOrWhiteSpace(expectedDocumentId) && string.IsNullOrEmpty(activeDocumentId)
                && string.Equals(command, "send_code_to_revit", StringComparison.OrdinalIgnoreCase))
                return null;
            if (string.IsNullOrWhiteSpace(expectedDocumentId))
                return "DOCUMENT_UNCONFIRMED: the command was not started. Confirm the active document with revit_switch_target(verify=true) before writing.";
            // verify=true alone checks the document confirmed before, so it is refused here too: name the one to confirm.
            if (string.IsNullOrEmpty(activeDocumentId))
                return "DOCUMENT_CHANGED: no document is active, so the confirmed document cannot be written to. The command was not started. " +
                    "Open the model, then confirm it with revit_switch_target(version=\"pid:<n>\", verify=true, expectedDocumentId=<_target.document_id from the open result>).";
            if (!string.Equals(expectedDocumentId, activeDocumentId, StringComparison.Ordinal))
                return "DOCUMENT_CHANGED: the active document (" + activeDocumentId + ") differs from the confirmed document (" + expectedDocumentId + "). The command was not started. " +
                    "Review the active document; if it is the one to write to, confirm it with revit_switch_target(version=\"pid:<n>\", verify=true, expectedDocumentId=\"" + activeDocumentId + "\"). " +
                    "Otherwise make the confirmed document active again.";
            return null;
        }

        public static string Rejection(string command, bool readOnly, bool enableSendCode,
            bool enableToolbaker = true, bool enableAdaptiveBake = true, bool configCorrupt = false)
        {
            // Feature-flag denylist checks normalize whitespace (fail-closed against padded bypasses),
            // while IsReadOnly(command) stays exact-match (fail-closed so padded names are never treated as read-only).
            var normalized = command?.Trim();
            if (configCorrupt && (!IsReadOnly(command)
                || string.Equals(normalized, "list_baked_tools", StringComparison.OrdinalIgnoreCase)))
                return "CONFIG_CORRUPT: rvtmcp.config.json is unreadable or invalid JSON. Writes, send_code, and ToolBaker are disabled until the configuration file is repaired or removed.";
            if (string.Equals(normalized, "send_code_to_revit", StringComparison.OrdinalIgnoreCase)
                && !enableSendCode)
                return "SEND_CODE_DISABLED: send_code is disabled for this session.";
            if ((string.Equals(normalized, "run_baked_tool", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "list_baked_tools", StringComparison.OrdinalIgnoreCase))
                && !enableToolbaker)
                return "TOOLBAKER_DISABLED: ToolBaker is disabled for this session.";
            if (string.Equals(normalized, "apply_bake", StringComparison.OrdinalIgnoreCase)
                && (!enableToolbaker || !enableAdaptiveBake))
                return "ADAPTIVE_BAKE_DISABLED: adaptive bake is disabled for this session.";
            if (readOnly && !IsReadOnly(command))
                return "READ_ONLY: this tool can change documents or files and is disabled for this session.";
            return null;
        }
    }
}
