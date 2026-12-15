# Recommended Workflows and MCP Prompts

`rvt-mcp` includes seven built-in MCP prompts and a set of typed workflows for safe auditing, coordination, and modeling in Autodesk Revit 2022-2027.

## Built-in MCP Prompts

Select `/mcp__rvt-mcp__revit_<name>` in Claude Code or open the prompts menu in your MCP client. If a prompt's required toolsets are not enabled, it responds with the exact `--toolsets` flag needed instead of running half-configured. Prompts are structured instructions for the agent, not server-enforced workflow locks.

| Prompt | Required toolsets | What it does |
|---|---|---|
| `revit_getting_started` | Default (`query,create,view,meta`) | Read-only orientation in the currently open Revit model. |
| `revit_drawing_layout` | `query,sheets,view,meta` | Reads sheet-space viewport positions (`revit_get_viewport_geometry`), agrees alignment, previews with `revit_align_viewports`, writes only after confirmation, then reads back. |
| `revit_change` | `query,meta` | Runs a bounded change-impact survey, agrees the smallest scope, confirms the concrete proposal before writing, reads back, and records the reason. Works without `send_code`. |
| `revit_model_audit` | `workflows,families,lint,meta` | Health audit covering model warnings, family audits, and dry-run purge candidates. |
| `revit_pre_issue_check` | `sheets,view,annotation,lint,meta` | Checks resolved sheets (numbers/IDs, explicit filter, or `all`) before issue. Sampled warnings and incomplete checks remain explicitly marked `NOT VERIFIED`. |
| `revit_stairs` | `meta` (`send_code` enabled) | Guided stair creation through `revit_send_code_to_revit` with transaction, failure, and cleanup scaffolding. Writes only after user confirmation. See [stairs-workflow.md](stairs-workflow.md). |
| `revit_rebind_shared_report` | `query,meta` | Re-links an imported shared report whose links do not reach the open model: reads the imported file as data, finds the elements with read tools (`unique_id` first, then category and name), confirms the matches, and saves a new report with `revit_report_task_result`. Never changes the model. See [agent-reports.md](agent-reports.md#sharing-a-report). |

## Safe Edit Workflow

1. **Select and verify the target:** call `revit_list_available_targets`, bind the intended PID and active document with `revit_switch_target(version="pid:<n>", verify=true)`, and call `revit_health(check_updates=true)` once at session start.
2. **Survey impact before editing existing elements:** call `revit_survey_change_impact` (requires `scopeThreshold`; opt into view/schedule scans with `maxViews > 0`). See [change-survey.md](change-survey.md).
3. **Preview before mutating:** prefer dry-run/preview parameters (`dryRun` / `dry_run`) and confirm exact element IDs or file paths before deleting or overwriting.
4. **Apply and verify:** run typed tools or `revit_batch_execute` (up to 20 sub-commands inside one `TransactionGroup`), inspect `_changes` / `_failure` receipts, and read back updated elements.
5. **Record and report:** optionally attach a reason via `revit_record_change` ([change-tracking.md](change-tracking.md)) and send one finished summary via `revit_report_task_result` ([agent-reports.md](agent-reports.md)).

## Specialized Domain Guides

- **Schedules:** inspecting definitions, formulas, fields, and schedule data - [schedules.md](schedules.md).
- **Placement and MEP contracts:** hosted-family placement and pipe/duct connector rules - [placement-and-mep-contracts.md](placement-and-mep-contracts.md).
- **Document save and checkpoints:** opt-in saving and local checkpoints - [document-lifecycle.md](document-lifecycle.md).
- **C# scripting (`revit_send_code_to_revit`):** structured `data`, helper modules, `compile_only`, and `result_contract="task_v1"` - [send-code.md](send-code.md).
- **ToolBaker self-evolution:** turning repeated workflows into personal baked tools - [bake.md](bake.md).
- **Controlled failures and dialog answers:** warning policy and pre-declared TaskDialog choices - [controlled-failures.md](controlled-failures.md) | [dialog-answer-policy.md](dialog-answer-policy.md).

## Quick Smoke Checklist

1. Start Revit 2022-2027, open a disposable model, and confirm **Add-Ins -> RvtMcp** is **ON**.
2. Call `revit_list_available_targets` and confirm your Revit PID appears.
3. Call `revit_health()` and verify `host_connected: true` and aligned gateway/plugin versions.
4. Call `revit_get_current_view_info` and confirm the active view name and type match Revit.
5. For writable sessions, call `revit_switch_target(version="pid:<n>", verify=true)` before making any edits.
