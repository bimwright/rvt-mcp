# Tool Catalog

Complete reference for all **267** built-in MCP tools registered by `rvt-mcp` across **24** toolsets, plus the experimental `revit_preview_changes`, which is off by default.

## Surface Modes

| Mode | Tools | Read-only | Notes |
|---|---:|---:|---|
| Bare `rvt-mcp.exe` | **69** | 40 | Default toolsets: `query`, `create`, `view`, `meta` |
| `--toolsets all` | **267** | 108 | Full standard catalog, including the 3 bake suggestion tools; seeded by `install.ps1` in `rvtmcp.config.json` |
| `all` + adaptive bake | **267** | 108 | Same tools; `--enable-adaptive-bake` only turns on the local usage recording that produces suggestions |
| `--toolsets all --read-only` | **108** | 108 | Strips all write, file-export, and code-execution tools |

Personal baked tools created with ToolBaker are additional to these built-in counts. Lengths are millimetres at the tool boundary. Pass `--toolsets <csv>` or configure `toolsets` in `rvtmcp.config.json` to narrow or expand the exposed surface. See [configuration.md](configuration.md) and [safety.md](safety.md).

## query (Default) - 17 tools (17 read-only)

Read-only inspection of views, selections, filters, statistics, parameters, relationships, worksets, groups, and assemblies.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_ai_element_filter` | Yes |  |
| `revit_analyze_model_statistics` | Yes |  |
| `revit_get_assembly_members` | Yes |  |
| `revit_get_available_family_types` | Yes |  |
| `revit_get_current_view_info` | Yes |  |
| `revit_get_element_details` | Yes |  |
| `revit_get_element_parameters` | Yes |  |
| `revit_get_element_relationships` | Yes |  |
| `revit_get_group_members` | Yes |  |
| `revit_get_material_quantities` | Yes |  |
| `revit_get_selected_elements` | Yes |  |
| `revit_get_type_parameters` | Yes |  |
| `revit_list_assemblies` | Yes |  |
| `revit_list_groups` | Yes |  |
| `revit_list_project_parameters` | Yes |  |
| `revit_list_worksets` | Yes |  |
| `revit_survey_change_impact` | Yes |  |

## create (Default) - 8 tools (0 read-only)

Create grids, levels, reference planes, rooms, line/point/surface-based elements, and groups.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_create_grid` | No |  |
| `revit_create_group_from_elements` | No |  |
| `revit_create_level` | No |  |
| `revit_create_line_based_element` | No |  |
| `revit_create_point_based_element` | No |  |
| `revit_create_reference_plane` | No |  |
| `revit_create_room` | No |  |
| `revit_create_surface_based_element` | No |  |

## view (Default) - 11 tools (3 read-only)

Create, crop, scale, style, orient, activate, and capture views and camera views.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_activate_view` | Yes |  |
| `revit_analyze_sheet_layout` | Yes |  |
| `revit_capture_view_image` | No |  |
| `revit_create_camera_view` | No |  |
| `revit_create_view` | No |  |
| `revit_place_view_on_sheet` | No |  |
| `revit_set_view_crop` | No |  |
| `revit_set_view_orientation` | No |  |
| `revit_set_view_scale` | No |  |
| `revit_set_view_style` | No |  |
| `revit_show_element_in_view` | Yes |  |

## meta (Default) - 33 tools (20 read-only)

Target routing, health, document state, atomic batch execution, change tracking, failure records, agent reports, C# scripting, and code modules.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_analyze_usage_patterns` | Yes |  |
| `revit_batch_execute` | No |  |
| `revit_delete_code_module` | No |  |
| `revit_delete_skill` | No |  |
| `revit_describe_api` | Yes |  |
| `revit_get_change_records` | Yes |  |
| `revit_get_current_target` | Yes |  |
| `revit_get_document_state` | Yes |  |
| `revit_get_failure_records` | Yes |  |
| `revit_get_operation_status` | Yes |  |
| `revit_get_report` | Yes |  |
| `revit_get_report_activity` | Yes |  |
| `revit_get_report_history` | Yes |  |
| `revit_get_workflow` | Yes |  |
| `revit_health` | Yes |  |
| `revit_list_available_targets` | Yes |  |
| `revit_list_code_modules` | Yes |  |
| `revit_list_recent_models` | Yes |  |
| `revit_lookup_message` | Yes |  |
| `revit_open_model` | No |  |
| `revit_purge_unused` | No |  |
| `revit_record_change` | No |  |
| `revit_report_task_result` | Yes |  |
| `revit_resolve_history_identity` | No |  |
| `revit_save_code_module` | No |  |
| `revit_save_skill` | No |  |
| `revit_send_code_to_revit` | No |  |
| `revit_set_dialog_answers` | No |  |
| `revit_set_project_info` | No |  |
| `revit_show_issue` | Yes |  |
| `revit_show_message` | Yes |  |
| `revit_show_report` | Yes |  |
| `revit_switch_target` | No |  |

## documents (Optional) - 3 tools (0 read-only)

Opt-in save, sync with central and checkpoint management; see [document-lifecycle.md](document-lifecycle.md).

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_manage_checkpoints` | No |  |
| `revit_save_checkpoint` | No |  |
| `revit_save_sync` | No |  |

## modify (Optional) - 9 tools (0 read-only)

Move, rotate, color, set parameters, change types, assign worksets, and set wall top constraints.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_assign_elements_to_workset` | No |  |
| `revit_change_element_type` | No |  |
| `revit_color_elements` | No |  |
| `revit_move_elements` | No |  |
| `revit_operate_element` | No |  |
| `revit_rotate_elements` | No |  |
| `revit_set_element_parameter_values` | No |  |
| `revit_set_type_parameter_values` | No |  |
| `revit_set_wall_top` | No |  |
| `revit_preview_changes` | No | Experimental, off by default (see below) |

Experimental and not counted in the section total: `revit_preview_changes` shows before, after and diff images of a `move_elements` batch, then rolls it back. It is listed only when you turn it on with `--enable-preview-changes`, `BIMWRIGHT_ENABLE_PREVIEW_CHANGES=1`, `"enablePreviewChanges": true` or Settings -> General -> Experimental, and restart the MCP client. Use it for small moves in one view; it does not preview new elements or design options and is not meant for large workshared models yet.

## delete (Optional) - 1 tools (0 read-only)

Delete elements by ID.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_delete_element` | No |  |

## schedule (Optional) - 11 tools (6 read-only)

List, inspect, create, configure, style, filter, sort, and query Revit schedules; see [schedules.md](schedules.md).

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_add_schedule_field` | No |  |
| `revit_apply_schedule_filter_sort` | No |  |
| `revit_create_schedule` | No |  |
| `revit_find_schedule_elements` | Yes |  |
| `revit_get_schedulable_fields` | Yes |  |
| `revit_get_schedule_data` | Yes |  |
| `revit_get_schedule_definition` | Yes |  |
| `revit_get_schedule_formulas` | Yes |  |
| `revit_list_schedules` | Yes |  |
| `revit_set_schedule_appearance` | No |  |
| `revit_update_schedule_field` | No |  |

## families (Optional) - 10 tools (4 read-only)

List, load, unload, duplicate, rename, audit, replace, and export project families and types.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_audit_families` | Yes |  |
| `revit_duplicate_family_type` | No |  |
| `revit_export_family_to_path` | No |  |
| `revit_get_family_instances` | Yes |  |
| `revit_list_family_types_in_family` | Yes |  |
| `revit_list_loaded_families` | Yes |  |
| `revit_load_family_from_path` | No |  |
| `revit_rename_family_type` | No |  |
| `revit_replace_family_type` | No |  |
| `revit_unload_family` | No |  |

## graphics (Optional) - 12 tools (3 read-only)

View filters, graphic overrides, category visibility, and phase assignment.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_apply_filter_to_view` | No |  |
| `revit_clear_element_overrides` | No |  |
| `revit_create_view_filter` | No |  |
| `revit_get_view_visibility` | Yes |  |
| `revit_list_phases` | Yes |  |
| `revit_list_view_filters` | Yes |  |
| `revit_override_element_graphics` | No |  |
| `revit_remove_filter_from_view` | No |  |
| `revit_set_category_visibility` | No |  |
| `revit_set_element_phase` | No |  |
| `revit_set_filter_overrides` | No |  |
| `revit_set_view_phase` | No |  |

## export (Optional) - 16 tools (2 read-only)

Export PDF, DWG, DGN, DWF, IFC, NWC, FBX, gbXML, images, schedules, and sheet batches.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_batch_export_sheets` | No |  |
| `revit_create_view_sheet_set` | No |  |
| `revit_export_dgn` | No |  |
| `revit_export_dwf` | No |  |
| `revit_export_dwg` | No |  |
| `revit_export_elements_data` | No |  |
| `revit_export_fbx` | No |  |
| `revit_export_gbxml` | No |  |
| `revit_export_ifc` | No |  |
| `revit_export_image` | No |  |
| `revit_export_nwc` | No |  |
| `revit_export_pdf` | No |  |
| `revit_export_room_data` | No |  |
| `revit_export_schedule_csv` | No |  |
| `revit_get_print_settings` | Yes |  |
| `revit_list_export_settings` | Yes |  |

## annotation (Optional) - 14 tools (3 read-only)

Tags, text notes, dimensions, filled regions, detail lines, callouts, keynotes, and annotation audits.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_apply_keynote_to_element` | No |  |
| `revit_create_callout_view` | No |  |
| `revit_create_detail_line` | No |  |
| `revit_create_dimensions` | No |  |
| `revit_create_filled_region` | No |  |
| `revit_create_text_note` | No |  |
| `revit_find_undimensioned_elements` | Yes |  |
| `revit_find_untagged_elements` | Yes |  |
| `revit_list_keynotes` | Yes |  |
| `revit_tag_all_by_category` | No |  |
| `revit_tag_all_rooms` | No |  |
| `revit_tag_all_walls` | No |  |
| `revit_tag_elements` | No |  |
| `revit_wipe_empty_tags` | No |  |

## mep (Optional) - 16 tools (7 read-only)

Ducts, pipes, cable trays, conduits, terminals, lighting, connectors, fittings, panels, and network analysis.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_analyze_mep_network` | Yes |  |
| `revit_connect_mep_elements` | No |  |
| `revit_create_air_terminal` | No |  |
| `revit_create_cable_tray` | No |  |
| `revit_create_conduit` | No |  |
| `revit_create_duct` | No |  |
| `revit_create_lighting_fixture` | No |  |
| `revit_create_mep_fitting` | No |  |
| `revit_create_pipe` | No |  |
| `revit_detect_system_elements` | Yes |  |
| `revit_find_mep_disconnects` | Yes |  |
| `revit_get_mep_element_connectors` | Yes |  |
| `revit_get_panel_schedule` | Yes |  |
| `revit_get_system_inventory` | Yes |  |
| `revit_list_mep_systems` | Yes |  |
| `revit_set_system_classification` | No |  |

## sheets (Optional) - 14 tools (5 read-only)

Create, duplicate, renumber, and manage sheets, titleblocks, revisions, schedules, and viewport alignment.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_align_viewports` | No |  |
| `revit_assign_revision_to_sheet` | No |  |
| `revit_create_placeholder_sheet` | No |  |
| `revit_create_revision` | No |  |
| `revit_create_sheet` | No |  |
| `revit_duplicate_sheet` | No |  |
| `revit_get_titleblock_parameters` | Yes |  |
| `revit_get_viewport_geometry` | Yes |  |
| `revit_list_revisions` | Yes |  |
| `revit_list_sheets` | Yes |  |
| `revit_list_titleblocks` | Yes |  |
| `revit_place_schedule_on_sheet` | No |  |
| `revit_renumber_sheets` | No |  |
| `revit_set_titleblock_parameters` | No |  |

## materials (Optional) - 10 tools (2 read-only)

List, inspect, create, duplicate, assign, and compute takeoff for materials and assets.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_assign_material_to_element` | No |  |
| `revit_create_material` | No |  |
| `revit_duplicate_material` | No |  |
| `revit_get_material_properties` | Yes |  |
| `revit_get_material_takeoff` | No |  |
| `revit_list_materials` | Yes |  |
| `revit_set_material_appearance` | No |  |
| `revit_set_material_identity` | No |  |
| `revit_set_material_structural_asset` | No |  |
| `revit_set_material_thermal_asset` | No |  |

## geometry (Optional) - 13 tools (12 read-only)

Bounding boxes, geometry extraction, distances, clash detection, raycasts, volumes, areas, overlaps, and DirectShape meshes.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_analyze_geometry_complexity` | Yes |  |
| `revit_clash_detection` | Yes |  |
| `revit_compute_element_area` | Yes |  |
| `revit_compute_element_volume` | Yes |  |
| `revit_create_mesh_shapes` | No |  |
| `revit_find_elements_in_volume` | Yes |  |
| `revit_find_overlapping_elements` | Yes |  |
| `revit_get_element_bounding_box` | Yes |  |
| `revit_get_element_centroid` | Yes |  |
| `revit_get_element_geometry` | Yes |  |
| `revit_measure_distance_between_elements` | Yes |  |
| `revit_project_point_onto_face` | Yes |  |
| `revit_raycast_from_point` | Yes |  |

## rooms (Optional) - 10 tools (4 read-only)

Rooms, areas, spaces, boundaries, openings, separators, finishes, and room auto-creation.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_auto_create_rooms_from_walls` | No |  |
| `revit_compute_room_finishes` | No |  |
| `revit_create_area` | No |  |
| `revit_create_room_separator` | No |  |
| `revit_create_space` | No |  |
| `revit_get_room_boundaries` | Yes |  |
| `revit_get_room_openings` | Yes |  |
| `revit_list_areas` | Yes |  |
| `revit_list_rooms` | Yes |  |
| `revit_tag_all_areas` | No |  |

## links (Optional) - 12 tools (5 read-only)

Revit and CAD links, coordinate systems, acquire/publish coordinates, and project base point.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_acquire_coordinates_from_link` | No |  |
| `revit_get_link_coordinate_system` | Yes |  |
| `revit_get_link_elements` | Yes |  |
| `revit_get_project_coordinate_system` | Yes |  |
| `revit_import_cad_to_view` | No |  |
| `revit_link_revit_model` | No |  |
| `revit_list_linked_cad` | Yes |  |
| `revit_list_linked_models` | Yes |  |
| `revit_publish_coordinates_to_link` | No |  |
| `revit_reload_link` | No |  |
| `revit_set_project_base_point` | No |  |
| `revit_unload_link` | No |  |

## parameters (Optional) - 8 tools (2 read-only)

Shared and project parameter creation, binding, export, and GUID-based value updates.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_bind_shared_parameter` | No |  |
| `revit_create_project_parameter` | No |  |
| `revit_create_shared_parameter` | No |  |
| `revit_export_shared_parameter_file` | No |  |
| `revit_list_project_parameter_bindings` | Yes |  |
| `revit_list_shared_parameters` | Yes |  |
| `revit_remove_parameter_binding` | No |  |
| `revit_set_parameter_value_by_guid` | No |  |

## organization (Optional) - 10 tools (4 read-only)

View templates and saved element selections.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_apply_view_template` | No |  |
| `revit_create_view_template_from_view` | No |  |
| `revit_delete_saved_selection` | No |  |
| `revit_delete_view_template` | No |  |
| `revit_duplicate_view_template` | No |  |
| `revit_list_saved_selections` | Yes |  |
| `revit_list_view_templates` | Yes |  |
| `revit_load_selection` | Yes |  |
| `revit_save_selection` | No |  |
| `revit_select_elements` | Yes |  |

## workflows (Optional) - 8 tools (1 read-only)

Composite multi-step workflows for clash review, audits, room docs, sheet sets, data roundtrip, view cleanup, naming, and takeoff.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_workflow_clash_review` | No |  |
| `revit_workflow_data_roundtrip` | No |  |
| `revit_workflow_model_audit` | Yes |  |
| `revit_workflow_naming_normalization` | No |  |
| `revit_workflow_room_documentation` | No |  |
| `revit_workflow_sheet_set` | No |  |
| `revit_workflow_takeoff_report` | No |  |
| `revit_workflow_view_cleanup` | No |  |

## lint (Optional) - 4 tools (4 read-only)

View naming pattern analysis, correction suggestions, firm profile detection, and model warnings summary.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_analyze_view_naming_patterns` | Yes |  |
| `revit_detect_firm_profile` | Yes |  |
| `revit_get_model_warnings_summary` | Yes |  |
| `revit_suggest_view_name_corrections` | Yes |  |

## structural (Optional) - 12 tools (3 read-only)

Structural columns, beams, walls, isolated/wall foundations, rebar sets/stirrups, loads, connections, and framing tags.

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_analyze_structural_connections` | Yes |  |
| `revit_create_foundation_isolated` | No |  |
| `revit_create_foundation_wall` | No |  |
| `revit_create_rebar_set` | No |  |
| `revit_create_rebar_stirrup` | No |  |
| `revit_create_structural_beam` | No |  |
| `revit_create_structural_column` | No |  |
| `revit_create_structural_wall` | No |  |
| `revit_get_structural_loads` | Yes |  |
| `revit_list_rebar` | Yes |  |
| `revit_set_structural_load` | No |  |
| `revit_tag_structural_framing` | No |  |

## toolbaker (Optional) - 5 tools (1 read-only)

Baked tool listing and execution, plus 3 adaptive bake suggestion tools. The suggestion list stays empty until adaptive bake is turned on with `--enable-adaptive-bake`; see [bake.md](bake.md).

| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_accept_bake_suggestion` | No | [Adaptive bake]  |
| `revit_dismiss_bake_suggestion` | No | [Adaptive bake]  |
| `revit_list_bake_suggestions` | No | [Adaptive bake]  |
| `revit_list_baked_tools` | Yes |  |
| `revit_run_baked_tool` | No |  |
