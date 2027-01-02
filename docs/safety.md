# Safety, Permissions, Target Pinning, and Health

## Security Model

- **Local-only transport:** Loopback TCP (`127.0.0.1`) for Revit 2022-2024 and local Named Pipe for Revit 2025-2027, authenticated by a per-session random token stored in discovery files under `%LOCALAPPDATA%\Bimwright\rvt-mcp\`.
- **Schema validation and sanitized errors:** Tool arguments are checked before handlers run, and errors returned to the model are sanitized.
- **Controlled failures:** Unapproved Revit warnings and errors default to rollback and are recorded in the local SQLite failure ledger. See [controlled-failures.md](controlled-failures.md) and [dialog-answer-policy.md](dialog-answer-policy.md).
- **Privacy by default:** Adaptive bake, body cache, and `send_code` body journals are opt-in and stay under your user profile; defaults do not write raw `send_code` bodies to long-lived logs. See [PRIVACY.md](../PRIVACY.md), [SECURITY.md](../SECURITY.md), and [bake.md](bake.md).

## Permissions and Auto Mode

Every tool except `revit_send_code_to_revit` declares explicit MCP permission hints. Transient selection, active-view, and zoom changes count as read-only; tools that can write files are excluded from read-only mode even when their default output is inline (agent reports are allowed because they only write per-user report data).

- Full standard catalog (`--toolsets all`): **267 tools**, including the 3 bake suggestion tools; `--enable-adaptive-bake` adds no tools, it only turns on the opt-in usage recording behind suggestions.
- Bare default (`query,create,view,meta`): **69 tools** (**40** read-only).
- Full read-only mode (`--toolsets all --read-only`): **108 read-only tools** listed below.

`revit_send_code_to_revit`, `revit_run_baked_tool`, and `revit_report_task_result` must be called directly; `revit_batch_execute` rejects them. `revit_send_code_to_revit` carries no read-only annotations: keep it out of automatic approvals and confirm each arbitrary-code call.

Never approve the broad `mcp__rvt-mcp__*` wildcard because it permits model edits, file exports, and arbitrary C# execution. Copy only the exact read-only allowlist below (covering `--toolsets all`):

<!-- read-only-allowlist:start -->
```json
{
  "permissions": {
    "allow": [
      "mcp__rvt-mcp__revit_activate_view",
      "mcp__rvt-mcp__revit_ai_element_filter",
      "mcp__rvt-mcp__revit_analyze_geometry_complexity",
      "mcp__rvt-mcp__revit_analyze_mep_network",
      "mcp__rvt-mcp__revit_analyze_model_statistics",
      "mcp__rvt-mcp__revit_analyze_sheet_layout",
      "mcp__rvt-mcp__revit_analyze_structural_connections",
      "mcp__rvt-mcp__revit_analyze_usage_patterns",
      "mcp__rvt-mcp__revit_analyze_view_naming_patterns",
      "mcp__rvt-mcp__revit_audit_families",
      "mcp__rvt-mcp__revit_clash_detection",
      "mcp__rvt-mcp__revit_compute_element_area",
      "mcp__rvt-mcp__revit_compute_element_volume",
      "mcp__rvt-mcp__revit_describe_api",
      "mcp__rvt-mcp__revit_detect_firm_profile",
      "mcp__rvt-mcp__revit_detect_system_elements",
      "mcp__rvt-mcp__revit_find_elements_in_volume",
      "mcp__rvt-mcp__revit_find_mep_disconnects",
      "mcp__rvt-mcp__revit_find_overlapping_elements",
      "mcp__rvt-mcp__revit_find_schedule_elements",
      "mcp__rvt-mcp__revit_find_undimensioned_elements",
      "mcp__rvt-mcp__revit_find_untagged_elements",
      "mcp__rvt-mcp__revit_get_assembly_members",
      "mcp__rvt-mcp__revit_get_available_family_types",
      "mcp__rvt-mcp__revit_get_change_records",
      "mcp__rvt-mcp__revit_get_current_target",
      "mcp__rvt-mcp__revit_get_current_view_info",
      "mcp__rvt-mcp__revit_get_document_state",
      "mcp__rvt-mcp__revit_get_element_bounding_box",
      "mcp__rvt-mcp__revit_get_element_centroid",
      "mcp__rvt-mcp__revit_get_element_details",
      "mcp__rvt-mcp__revit_get_element_geometry",
      "mcp__rvt-mcp__revit_get_element_parameters",
      "mcp__rvt-mcp__revit_get_element_relationships",
      "mcp__rvt-mcp__revit_get_failure_records",
      "mcp__rvt-mcp__revit_get_family_instances",
      "mcp__rvt-mcp__revit_get_group_members",
      "mcp__rvt-mcp__revit_get_link_coordinate_system",
      "mcp__rvt-mcp__revit_get_link_elements",
      "mcp__rvt-mcp__revit_get_material_properties",
      "mcp__rvt-mcp__revit_get_material_quantities",
      "mcp__rvt-mcp__revit_get_mep_element_connectors",
      "mcp__rvt-mcp__revit_get_model_warnings_summary",
      "mcp__rvt-mcp__revit_get_operation_status",
      "mcp__rvt-mcp__revit_get_panel_schedule",
      "mcp__rvt-mcp__revit_get_print_settings",
      "mcp__rvt-mcp__revit_get_project_coordinate_system",
      "mcp__rvt-mcp__revit_get_report",
      "mcp__rvt-mcp__revit_get_report_activity",
      "mcp__rvt-mcp__revit_get_report_history",
      "mcp__rvt-mcp__revit_get_room_boundaries",
      "mcp__rvt-mcp__revit_get_room_openings",
      "mcp__rvt-mcp__revit_get_schedulable_fields",
      "mcp__rvt-mcp__revit_get_schedule_data",
      "mcp__rvt-mcp__revit_get_schedule_definition",
      "mcp__rvt-mcp__revit_get_schedule_formulas",
      "mcp__rvt-mcp__revit_get_selected_elements",
      "mcp__rvt-mcp__revit_get_structural_loads",
      "mcp__rvt-mcp__revit_get_system_inventory",
      "mcp__rvt-mcp__revit_get_titleblock_parameters",
      "mcp__rvt-mcp__revit_get_type_parameters",
      "mcp__rvt-mcp__revit_get_view_visibility",
      "mcp__rvt-mcp__revit_get_viewport_geometry",
      "mcp__rvt-mcp__revit_get_workflow",
      "mcp__rvt-mcp__revit_health",
      "mcp__rvt-mcp__revit_list_areas",
      "mcp__rvt-mcp__revit_list_assemblies",
      "mcp__rvt-mcp__revit_list_available_targets",
      "mcp__rvt-mcp__revit_list_baked_tools",
      "mcp__rvt-mcp__revit_list_code_modules",
      "mcp__rvt-mcp__revit_list_export_settings",
      "mcp__rvt-mcp__revit_list_family_types_in_family",
      "mcp__rvt-mcp__revit_list_groups",
      "mcp__rvt-mcp__revit_list_keynotes",
      "mcp__rvt-mcp__revit_list_linked_cad",
      "mcp__rvt-mcp__revit_list_linked_models",
      "mcp__rvt-mcp__revit_list_loaded_families",
      "mcp__rvt-mcp__revit_list_materials",
      "mcp__rvt-mcp__revit_list_mep_systems",
      "mcp__rvt-mcp__revit_list_phases",
      "mcp__rvt-mcp__revit_list_project_parameter_bindings",
      "mcp__rvt-mcp__revit_list_project_parameters",
      "mcp__rvt-mcp__revit_list_rebar",
      "mcp__rvt-mcp__revit_list_recent_models",
      "mcp__rvt-mcp__revit_list_revisions",
      "mcp__rvt-mcp__revit_list_rooms",
      "mcp__rvt-mcp__revit_list_saved_selections",
      "mcp__rvt-mcp__revit_list_schedules",
      "mcp__rvt-mcp__revit_list_shared_parameters",
      "mcp__rvt-mcp__revit_list_sheets",
      "mcp__rvt-mcp__revit_list_titleblocks",
      "mcp__rvt-mcp__revit_list_view_filters",
      "mcp__rvt-mcp__revit_list_view_templates",
      "mcp__rvt-mcp__revit_list_worksets",
      "mcp__rvt-mcp__revit_load_selection",
      "mcp__rvt-mcp__revit_lookup_message",
      "mcp__rvt-mcp__revit_measure_distance_between_elements",
      "mcp__rvt-mcp__revit_project_point_onto_face",
      "mcp__rvt-mcp__revit_raycast_from_point",
      "mcp__rvt-mcp__revit_report_task_result",
      "mcp__rvt-mcp__revit_select_elements",
      "mcp__rvt-mcp__revit_show_element_in_view",
      "mcp__rvt-mcp__revit_show_issue",
      "mcp__rvt-mcp__revit_show_message",
      "mcp__rvt-mcp__revit_show_report",
      "mcp__rvt-mcp__revit_suggest_view_name_corrections",
      "mcp__rvt-mcp__revit_survey_change_impact",
      "mcp__rvt-mcp__revit_workflow_model_audit"
    ]
  }
}
```
<!-- read-only-allowlist:end -->

Runtime security settings combine with the Revit add-in configuration: read-only applies if either side enables it, and `send_code` requires both sides to allow it.

## C# Scripting (`revit_send_code_to_revit`) and Code Modules

- `revit_send_code_to_revit` (on by default) compiles and executes full-trust C# inside the Revit process. It is not a sandbox. Use `--read-only` or `--disable-send-code` (`BIMWRIGHT_ENABLE_SEND_CODE=0`) to disable it.
- Supports structured JSON `data`, reusable helper `modules`, `compile_only=true` validation, and `result_contract="task_v1"` with `McpTaskResult.Pass/Fail`. See [send-code.md](send-code.md).
- `revit_save_code_module` validates on the selected Revit host before saving; `revit_list_code_modules` and `revit_delete_code_module` work without Revit. `--read-only` or `--disable-send-code` hides save/delete and script execution while keeping `revit_list_code_modules` available under `meta` or `toolbaker`.

## Multi-Instance Targeting and Document Pinning

The server binds to one Revit instance at a time, including when multiple instances of the same year run simultaneously. A query can bind automatically only when exactly one instance matches; multiple matches return `AMBIGUOUS_TARGET`. Model and file writes require a selected target, and model writes also require a verified active document. Selectors: `auto`, a 4-digit year (`2024`), `pid:<n>`, or `id:revit-<year>-<pid>` (legacy R-codes like `R24` are rejected).

### Writable Session Procedure

1. Call `revit_list_available_targets` to inspect every live instance (`target_id`, `pid`, `host_year`, `window_title`, `source`).
2. Pick the target by `pid` and `window_title`.
3. Select the process with `revit_switch_target(version="pid:<n>", verify=false)`, query its active view/document, then confirm with `revit_switch_target(version="pid:<n>", verify=true, expectedDocumentId="<document_id>")` (or omit `expectedDocumentId` on first confirmation to confirm the probed document).
4. Inspect `revit_get_current_target` for binding state, generation, `selection_confirmed`, and `confirmed_document_id`. Host responses stamp `_target` with actual PID, year, and document identity.

Once bound, `auto` or year selectors cannot move the binding to another instance. Switching away from a live confirmed instance requires an explicit `pid:`/`id:` selector plus `rebind=true`. After a Revit restart (even with a single Revit open), writable sessions return `TARGET_CHANGED` and wait for explicit confirmation. `revit_open_model` establishes a document (select with `verify=false`, open the model, then verify); it cannot run inside `revit_batch_execute`.

### Read-Only Session Procedure

`revit_switch_target` changes session routing and is excluded in `--read-only` mode (108 tools with all toolsets). Call `revit_list_available_targets`, start the gateway with `--read-only --target pid:<n>`, and restart the gateway with a new `--target` whenever the target changes.

### Target Error Codes

Every code except `TARGET_INTERRUPTED` means the command was **not** sent:

| Code | Meaning | Agent action |
|---|---|---|
| `NO_TARGET` | No live instance matches the selector | Call `revit_list_available_targets`; start Revit/add-in or fix selector |
| `CLIENT_SANDBOXED` | Gateway runs inside the MCP client's sandbox (Windows AppContainer hiding discovery/network, or Windows low-integrity process blocked from Revit 2025-2027 Named Pipes) | Report the sandbox block to the user so they can allow this server to run unsandboxed in the client settings; do not loosen pipe/file permissions or try to bypass the sandbox |
| `TARGET_UNAVAILABLE` | Bound instance is alive but the connection check failed; `target.reason` identifies the check (`pipe_not_found`, `pipe_access_denied`, `pipe_pid_mismatch`, `tcp_connect_failed`, `handshake_closed`, `token_rejected`, `descriptor_missing`, `connect_error`, `connection_closed`) | Follow `target.next_step` for that reason; inspect `[Gateway]` lines in `%LOCALAPPDATA%\Bimwright\rvt-mcp\rvt-mcp.log`; do not switch silently |
| `GATEWAY_RESTART_REQUIRED` | rvt-mcp was updated while this server process was running, so it can no longer load its own files | Ask the user to quit the MCP client completely, end any remaining `rvt-mcp.exe`, and start the client again; do not retry |
| `TARGET_BUSY` | Handshake timed out (5 s); another gateway holds the connection or Revit is busy | Retry later; do not run two gateways against one instance |
| `TARGET_LOST` | Explicitly pinned instance exited | Inspect `candidates`, confirm with the user, then switch to `pid:<n>` |
| `TARGET_CHANGED` | Implicitly bound instance exited or binding changed before send | Review proposed `window_title`, confirm with `revit_switch_target(version="pid:<n>")`, then retry |
| `AMBIGUOUS_TARGET` | Selection matches multiple instances | List targets, pick by `pid`/`window_title`, and use `pid:`/`id:` |
| `TARGET_UNCONFIRMED` | Target or document is not yet confirmed for writes | Verify PID and active document with `revit_switch_target` |
| `TARGET_REBIND_REQUIRED` | `auto`/year would replace an existing binding, or leaving a live confirmed target without `rebind=true` | Review binding and use explicit `pid:<n>` (plus `rebind=true` if leaving a live confirmed target) |
| `TARGET_INTERRUPTED` | Command was sent but connection closed before response (`sent:true`, `outcome:unknown`) | Inspect model state before repeating any write |
| `INVALID_TARGET_SELECTOR` | Malformed selector or legacy R-code | Use `auto`, a 4-digit year, `pid:<n>`, or `id:<target_id>` |
| `DOCUMENT_UNCONFIRMED` / `DOCUMENT_CHANGED` | Add-in refused write before execution because active document is unconfirmed or changed | Check `_target` and review the active document. First confirmation: `revit_switch_target(version="pid:<n>", verify=true)`. After a change, add `expectedDocumentId="<_target.document_id>"`; `verify=true` alone still checks the document confirmed before and is refused |
| `PAIRING_REQUIRED` | Gateway and add-in protocol versions do not match | Update gateway and add-ins from the same release, restart Revit, and reconnect client |

## Session Health (`revit_health`)

At session start, select the intended Revit instance if needed, then call `revit_health()` (offline by default; works with `--read-only` and no open model, and replies even while Revit is modal). Call `revit_health(check_updates=true)` once to compare the loaded gateway and add-in against one official stable release on `api.github.com`; missing evidence stays `unknown`. Follow `update_guidance`: only `prepare_update` with `bundle_update_proposal_allowed=true` permits an update proposal, and health never installs, closes models, or restarts processes. Document fields reflect the last UI observation (`document_observed_utc`) and do not authorize writes. After reconnect, compare fresh `initialize.serverInfo` and `tools/list` health runtime metadata with `client_verification`.

Separately, while MCP is ON in Revit, the add-in checks `api.github.com` at most once per 24 hours (and with a 4-hour cooldown when opening History or Reports) to show a non-blocking update card. To disable GitHub release checks in **both** the server and the add-in, set `"disableUpdateCheck": true` in `%LOCALAPPDATA%\Bimwright\rvt-mcp\rvtmcp.config.json` or `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` in your Windows user environment (or pass `--disable-update-check` for the server). When disabled, `revit_health(check_updates=true)` makes no network call and returns `update.reason = "disabled_by_config"` with `update_guidance.mode = "disabled"`. See [PRIVACY.md](../PRIVACY.md).
