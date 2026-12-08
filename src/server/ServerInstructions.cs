namespace RvtMcp.Server
{
    partial class Program
    {
        // INSTR-MAX-2KB (BW-MCP-UPGRADE-001): Claude Code truncates server instructions at 4,096 characters;
        // the family cap is stricter (<= 2,048 UTF-8 bytes) so four gateways open together stay small and
        // clients with lower limits still read them whole.
        // INSTR-ORDER: product keywords, session start (target -> health -> survey -> report), tool index,
        // feedback link (FB-GW-01), and closing Safety & permissions block (FC-SRV-06 / BW-PERM-001 R-C).
        // Product skips keywords the tool index already lists (sheets, families, parameters, materials, rooms).
        // Detail belonging to one tool lives in that tool's description (INSTR-MOVE-TO-TOOL).
        internal const string Product =
            "rvt-mcp - Autodesk Revit 2022-2027 MCP gateway (revit_*, mm): .rvt, BIM, walls, doors, windows, floors, ceilings, roofs, "
            + "levels, grids, schedules, views, templates, filters, MEP/HVAC, ducts, pipes, trays, conduits, lighting, plumbing, "
            + "columns, beams, foundations, rebar, dimensions, tags, keynotes, worksets, phases, links, coordinates, clash, IFC/DWG/NWC/PDF.";

        internal const string Session =
            "Use only registered tools. List targets with revit_list_available_targets if available. "
            + "Verify before writes with revit_switch_target(\"pid:<n>\"); if absent, start reads with --target pid:<n>. Subagents never switch. "
            + "Then, if available, call revit_health(check_updates=true) once. "
            + "Check revit_get_operation_status before retrying timed-out writes; if absent, don't retry. REVIT_BUSY means not started. "
            // INSTR-SURVEY-HINT
            + "Call revit_survey_change_impact before editing existing elements; read the result back. Enable meta to verify or query to survey if missing."
            + " Use revit_get_workflow (meta) for workflows.";

        internal const string Reporting =
            "If available, call revit_report_task_result once for model changes or items to check, not chat-only.";

        internal const string ToolIndex =
            "Toolsets (defaults query,create,view,meta; --toolsets all for rest):\n"
            + "- core: query (ai_element_filter), create, modify, delete, view, documents (save_document, save_checkpoint)\n"
            + "- model: sheets (get_viewport_geometry), schedule, families, annotation, graphics, organization, parameters, materials, rooms, links\n"
            + "- eng/meta: mep, structural, geometry, export, workflows, lint, toolbaker (run_baked_tool), meta (get_document_state, open_model, set_dialog_answers)";

        // FB-GW-01 (BW-FB-001): one neutral, descriptive pointer to the human feedback page; never an instruction
        // to send data. The server opens no network connection for feedback (FB-INV-01, FB-GW-03).
        internal const string Feedback = "Problems or feedback: https://bimwright.dev/feedback";

        // INSTR-SAFETY-BLOCK / FC-SRV-06 / BW-PERM-001 R-C: always the last block.
        internal const string SafetyAndPermissions =
            "Safety & permissions: prefer read tools and dryRun/dry_run previews. "
            + "Before deleting or overwriting anything not created in this session, name exact element IDs or paths, "
            + "get user confirmation, then pass those literal values. "
            + "If a permission check or auto mode refuses a call, do not repeat it via revit_batch_execute, a baked tool, or revit_send_code_to_revit; tell the user. "
            + "revit_send_code_to_revit is full-trust C#, not a sandbox. Work in the user's project folder; give full paths.";

        private const string ServerInstructionsText =
            Product + "\n\n" + Session + "\n\n" + Reporting + "\n\n" + ToolIndex + "\n\n" + Feedback + "\n\n" + SafetyAndPermissions;
    }
}
