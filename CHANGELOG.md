# Changelog

## Release history

| Version | Date | Available as |
|---|---|---|
| v2.6.2 | 2026-12-28 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v2.6.2): Setup ZIP, Windows Setup (.exe), Claude Desktop MCPB and server-only NuGet package, each with a checksum |
| v2.6.1 | 2026-12-19 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v2.6.1): Setup ZIP, Windows Setup (.exe), Claude Desktop MCPB and server-only NuGet package, each with a checksum |
| v2.6.0 | 2026-12-17 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v2.6.0): Setup, Claude Desktop MCPB and server-only NuGet package, each with a checksum |
| v2.5.3 | 2026-12-06 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v2.5.3): Setup, Claude Desktop MCPB and server-only NuGet package, each with a checksum |
| v2.5.2 | 2026-11-26 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v2.5.2): Setup, Claude Desktop MCPB and server-only NuGet package, each with a checksum |
| v2.5.1 | 2026-11-23 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v2.5.1): Setup, Claude Desktop MCPB and server-only NuGet package, each with a checksum |
| v1.2.2 | 2026-11-02 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.2.2): Setup, Claude Desktop MCPB and server-only NuGet package, each with a checksum |
| v1.2.1 | 2026-10-20 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.2.1) |
| v1.2.0 | 2026-10-19 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.2.0); [NuGet `RvtMcp.Server` 1.2.0](https://www.nuget.org/packages/RvtMcp.Server/1.2.0); [MCP Registry](https://registry.modelcontextprotocol.io/v0.1/servers/io.github.bimwright%2Frvt-mcp/versions/1.2.0) |
| v1.1.0 | 2026-10-07 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.1.0) |
| v1.0.1 | 2026-10-04 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.0.1) |
| v1.0.0 | 2026-10-03 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.0.0); NuGet `RvtMcp.Server` 1.0.0 |
| v0.8.1 | 2026-09-27 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v0.8.1) |
| v0.6.3 | 2026-09-25 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v0.6.3) |
| v0.6.2 | 2026-09-22 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v0.6.2); NuGet `RvtMcp.Server` 0.6.2 |
| v0.6.1 | 2026-08-28 | [GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v0.6.1); NuGet `RvtMcp.Server` 0.6.1 |
| v0.6.0 | — | Not published on its own; shipped inside v0.6.1 |
| v0.5.0 | 2026-05-22 | Git tag |
| v0.4.0 | 2026-05-21 | Git tag |
| v0.3.1 | 2026-05-18 | Git tag |
| v0.3.0 | 2026-04-27 | Git tag |
| v0.2.1 | 2026-04-24 | Git tag |
| v0.2.0 | 2026-04-21 | Git tag |
| v0.1.2 | 2026-04-19 | Git tag |
| v0.1.1 | 2026-04-19 | Git tag |
| v0.1.0 | 2026-04-17 | Git tag (public launch) |

Install only the [latest GitHub Release](https://github.com/bimwright/rvt-mcp/releases/latest). v0.1.0–v0.5.0 are kept as git tags for history; any GitHub Releases for them are no longer published, and the legacy NuGet package `Bimwright.Rvt.Server` (0.1–0.3) is obsolete.

## Unreleased

- Harden batch and preview rollback safety, workshared ownership checks, and add `$step[i]` step-output binding in `revit_batch_execute`:
  - Fix partial-failure rollback gaps in `BatchExecutor`: non-read-only subcommands returning `failedCount > 0`, `failed_count > 0`, integer `failed > 0`, non-empty `failed` array, or non-empty `failed_viewports` array (including `delete_element`, `purge_unused`, `align_viewports`, `replace_family_type`, `set_element_phase`, `override_element_graphics`, `clear_element_overrides`, `set_system_classification`, `set_category_visibility`, `apply_keynote_to_element`, `wipe_empty_tags`, `batch_export_sheets`, and `export_pdf`) now consistently trigger batch failure and rollback when `continueOnError=false`, while read-only query handlers and `dry_report=true` calls are preserved.
  - Add `$step[i].field` whole-token replacement (preserving JSON types before `SchemaValidator`) and `${step[i].field}` string interpolation across `BatchExecutor` with static pre-validation before any `TransactionGroup` starts (rejecting malformed syntax, negative/self/forward/out-of-range references upfront and listing available top-level output keys on lookup misses).
  - Harden `preview_changes` and `FailureControl` rollback accounting: check `DeletedDespiteRollback` and `CheckedOutDespiteRollback` after every preview `TransactionGroup.RollBack()` (`MODEL_MAY_HAVE_CHANGED`, `group_rolled_back=false`), report unconfirmed rollbacks cleanly via `FailureControl.NotifyBatchRollbackUnconfirmed()`, prevent `McpEventHandler` from marking unconfirmed or leaked rollbacks clean, restore or invalidate `FailureElementIndex` on `TransactionGroup` rollback (scoped strictly to the rolled-back `Document`), skip consuming `ReportChangeBuffer` (512-entry) slots on clean no-change `preview_changes` rollbacks (`_report_capture.status="no_changes"` without `call_id`), and refuse deleting `RevitLinkType` / `CADLinkType` inside preview (`PREVIEW_DELETE_LINK_REFUSED`).
  - Optimize workshared `PreviewOwnership` from two full-document `FilteredElementCollector` scans (`2xO(N)`) to `O(k + W + m)` pre-check (`FilteredWorksetCollector` + direct target and 1-hop host/insert/join checks) plus scoped `DocumentChanged` post-rollback evaluation separating `confirmed_borrowed_ids` and `indirect_owned_touched_ids`.
  - Normalize workflow envelope (`WorkflowSupport.Envelope`) outcome classification in `BatchExecutor` (`AssessSuccessPayload`): mutating workflows returning `status="failed"` (including `dry_run=true` read/validation failures) or non-dry-run `status="partial"` now fail the batch step and trigger rollback when `continueOnError=false`, while read-only workflows (`workflow_model_audit`) and dry-run `status="partial"` previews remain non-failing.
  - Add `batch_step_binding_v1` capability negotiation (`DiscoveryPublisher`, `BatchStepBinding.ContainsBinding`, and `ToolGateway`): older add-ins without `batch_step_binding_v1` are rejected fail-closed with `PAIRING_REQUIRED` (`_operation.outcome="not_started"`, zero wire writes) whenever `batch_execute` or `preview_changes` contains `$step[i]` or `${step[i]}` bindings, while plain batches remain backward-compatible.
  - Tighten `PreviewOwnershipTracker.EvaluatePostRollback` to true `O(m)` post-check by filtering pre-owned and added IDs before querying `GetCheckoutStatus` (`isOwnedAfter`) and sorting only the small output lists instead of all touched IDs.
  - Update `revit_batch_execute` and `revit_preview_changes` descriptions to document `$step[i]` / `${step[i]}` bindings, rollback failure diagnostics (`MODEL_MAY_HAVE_CHANGED`, `group_rolled_back=false`), and `confirmed_borrowed_ids` / `indirect_owned_touched_ids` reporting.
- Add local image attachments, offline report reading, and Lightbox viewing for Agent Reports (`report_media_v1` capability):
  - `revit_report_task_result` accepts an optional `attachments` JSON array (up to 12 PNG/JPEG files from `captures\`, <= 4 MiB per file, <= 24 MiB total, <= 4096 px per edge and <= 16,777,216 pixels) with `![caption](attachment:<id>)` body references. Ingest, TOCTOU handle verification (`ExportPathPolicy.TryGetFinalPathName(SafeFileHandle)`), SHA-256 hashing, and mandatory <= 320 px / <= 32 KiB JPEG thumbnail generation run on the transport worker thread before `ExternalEvent`, storing content-addressed files under `%LOCALAPPDATA%\Bimwright\rvt-mcp\report-media\<report_id>\`.
  - Add offline read-only `revit_get_report` (`meta`) to list local reports, read a report's body/links/attachments manifest, or inspect one attachment (`variant="full"|"thumbnail"`, `include_image=true`). The server attaches one verified inline `ImageContentBlock` within the MCP transport cap and reports `image_delivery.reason="exceeds_response_cap"` with `thumbnail_available` when oversized; imported `.bwreport` files are excluded.
  - Extend `revit_show_report` with optional `attachment_id` and `open_lightbox=true`, add load-by-ID support for local reports older than the newest 500, and log `lightbox_opened` / `lightbox_closed` events to `report-activity.jsonl` (`revit_get_report_activity`).
  - Add a global active media quota (`reportMediaMaxMb`, 50-4096 MiB, default 500 MiB; `--report-media-max-mb`, `BIMWRIGHT_REPORT_MEDIA_MAX_MB`), FIFO pruning that preserves JSON reports, 7-day / 50 MiB temp-media cleanup, 5-minute orphan cleanup, and strict stripping of `attachments`, `options`, and `plan*` fields on `.bwreport` export and import.
- Catalog counts: `--toolsets all` **267**, adaptive bake **267**, bare defaults **69** (`--read-only` **108**).
- Fix Windows low-integrity MCP client sandboxes being reported as a Windows user or elevation mismatch on Revit 2025–2027 Named Pipes ([#202](https://github.com/bimwright/rvt-mcp/issues/202)). When `rvt-mcp` runs below Medium integrity and Windows refuses the Named Pipe with `UnauthorizedAccessException`, tool calls, `revit_switch_target(verify=true)`, and `revit_health` now return `CLIENT_SANDBOXED` (`sandbox.kind: "low_integrity"`) with client-sandbox guidance instead of advising a user/elevation change; Revit 2022–2024 TCP connections remain unaffected.
- Report the specific connection failure reason (`target.reason` and matching `next_step`) on `TARGET_UNAVAILABLE` instead of one generic message ([#203](https://github.com/bimwright/rvt-mcp/issues/203)): `pipe_not_found`, `pipe_access_denied`, `pipe_pid_mismatch`, `tcp_connect_failed`, `handshake_closed`, `token_rejected`, `descriptor_missing`, `connect_error`, and `connection_closed`, with every branch logged under `[Gateway]` in `%LOCALAPPDATA%\Bimwright\rvt-mcp\rvt-mcp.log`. Named Pipe existence now uses `WaitNamedPipeW` (only `ERROR_FILE_NOT_FOUND` means no listener) instead of enumerating `\\.\pipe\`, and `docs/safety.md` documents each reason and the log location.
- Fix a Revit crash when a `send_code` script creates a document from a template file (`NewFamilyDocument`, `NewProjectDocument` with a template path) after a warning was rolled back in the same call. rvt-mcp also rolled back the internal transaction Revit uses to load the template, and Revit closed with unsaved work lost. The creation is now cancelled before it starts, as opening a document already was.
- Fix large answers that are written to a file still sending a preview of up to about 100 KB. The preview was cut to 48 KB of text, but quotes and non-Latin letters are escaped inside the JSON answer, which could more than double it. It is now at most 16 KB of text and 24 KB once escaped. The file still holds everything.
- Fix transport idle-close and startup diagnostic log noise: `TcpTransportServer` and `PipeTransportServer` now distinguish intentional idle disconnects and clean `Stop()` shutdowns from unexpected client disconnects (eliminating spurious `Client read timeout or broken pipe` lines on idle release and shutdown while logging neutral `Client read ended` on real peer drops); `DiagnosticLog.MaintainLegacyLogs` now uses a non-blocking cross-process single-flight lock with a 6-hour maintenance cooldown (immediately invalidated if `BIMWRIGHT_KEEP_ALL_LOGS` turns off), stays quiet on clean no-op scans, stops repeatedly dumping `Retained tail` for already-compacted legacy logs, and deduplicates `BIMWRIGHT_KEEP_ALL_LOGS` notices per role (`server` vs Revit year).
- Fix failure ledger `physical_alias` poison-pill recovery failures when saving unsaved, detached, cloud, or post-reset models: `OnDocumentSaving`/`OnDocumentSaved` now track transient identity and reset generation, skip physical alias recording for transient/reset documents and refresh document identity on save; permanent `physical_alias` invariant rejections stay fail-closed in-session without writing unreplayable files to `failures\pending\`; `RecoverPending` now isolates per-file errors so healthy pending files still recover, quarantines proven-unreplayable transient/missing-model `physical_alias` pending files to `failures\quarantine\` (archived/restored alongside `pending\` on ledger Reset), and keeps corrupt files and physical-key collisions fail-closed.
- Fix false `FAILURE_CAPTURE_INCOMPLETE` rollbacks when `revit_send_code_to_revit` edits background, secondary, or newly opened/created documents (including from Revit Home or after a mid-call `SaveAs`) or when a model has many pre-existing baseline warnings: `SendCodeDocumentRewriter` now wraps `Transaction`, `TransactionGroup`, `EditScope` (`StairsEditScope`/`SketchEditScope`), and `Document.LoadFamily`/`LoadFamilySymbol` targets with `McpDocument.PrepareForMutation(doc)` to index and snapshot warnings lazily before the transaction begins (zero overhead on read-only opens), keys before-edit indexes and warning baselines by stable live document ID, decouples baseline warning recording from per-operation capture counters, subscribes `DocumentCreated`, and reports `elementIndex.notIndexedBeforeEdit: true` with `PrepareForMutation` guidance when a document was mutated without prior preparation (for example via reflection or a delegate).
- Fix `history_identity` `InternalException` and `history_file_identity` `FileNotFoundException` log noise: guard `Document.IsValidObject`, null/empty worksharing central and cloud `ModelPath`s, and optional `ProjectInformation` reads so optional metadata errors never discard a valid model identity; skip local file-handle probing on cloud, relative, and URI (`RSN://`) paths; treat missing files/directories quietly without an extra `File.Exists` round-trip while still logging unexpected I/O and permission errors.
- Fix elements on the default workset showing no workset. Revit can give "Workset1" id 0, which `revit_get_element_details`, `revit_get_assembly_members` and the old workset in `revit_assign_elements_to_workset` took for "none". Assigning such an element to the workset it is already on is now reported as `changed: false` and writes nothing. A model without worksharing still shows no workset. `revit_list_worksets` no longer reports the default workset as active when Revit gives no active workset: `activeWorksetId` is then `null`.
- Fix `revit_batch_execute` answering `rolledBack: true` on a workshared model while views or families that an earlier step deleted stayed deleted. Revit does not undo a delete that had to borrow a view, view template or family from the central model (a level takes its plan views with it), although it reports the group rollback as done. Inside a batch on a workshared model, `delete_element`, `delete_view_template`, `unload_family` and `workflow_view_cleanup` now refuse such a delete before it commits (`WORKSHARED_DELETE_IN_BATCH`): run it on its own, also when `continueOnError` is true. Edits that check out a view or family from the central model, such as renaming a view or a sheet, are not undone either, and neither is what the batch changed before them. After every group rollback the deleted elements are looked up again, and the view and family worksets are compared with those that were editable before the group; if elements are missing or worksets were checked out, the operation needs review and the batch answers `MODEL_MAY_HAVE_CHANGED` with `still_deleted_ids` and `checked_out_worksets`.

## v2.6.2 - 2026-12-28

Document save/sync with MCP elicitation approval (`revit_save_sync` replacing `revit_save_document`), privacy documentation and unified update-check opt-out, Reports window performance and activity logging (`revit_get_report_activity`), own-thread compact activity toast, parameter write verification and dry runs, culture-invariant number handling, structural column and PDF export fixes, and non-blocking workset queries.

- Add [PRIVACY.md](PRIVACY.md) documenting local data storage, redaction and outbound requests, linked from all READMEs, `SECURITY.md`, `docs/safety.md`, `docs/configuration.md` and `docs/change-tracking.md`, and add a privacy notice to the Windows Setup wizard.
- Unify update-check opt-out across the server and Revit add-in via `--disable-update-check` / `--enable-update-check`, `disableUpdateCheck` in `rvtmcp.config.json`, or `BIMWRIGHT_DISABLE_UPDATE_CHECK=1`, and raise the interactive update-check interval to 4 hours.
- Harden secret and path redaction in `SecretMasker` and `DiagnosticLog` to redact complete or truncated PEM private key blocks, escaped and unquoted `password` values, and local file paths in log lines.
- **Tool renamed:** `revit_save_document` is now `revit_save_sync`, for projects and families. The old name is gone: update prompts, saved skills and client permission lists that use it. `save_as_path` now needs `action="save_as"`.
  - `action="save"` (default) works as before.
  - `action="save_as"` also continues an ordinary project or a family as a new file, and saves a new family (`.rfa`) for the first time. It never overwrites a file, and refuses workshared models.
  - `action="sync"` synchronizes a workshared local copy with its central model. The `comment` is optional (default `sync with agents`). Borrowed elements and view, family and standards worksets are relinquished; user-created worksets only with `relinquish_user_worksets=true`. On MCP clients that support form elicitation (Claude Code, Codex, Antigravity), the add-in preflights in memory (without creating an `open` Issues entry) and asks the user directly in the client with four choices and no pre-selected default (**Allow this sync once**, **Always allow for this project**, **Always allow for all**, or **Do not sync**) with freshness verification (`APPROVAL_STALE` / `SYNC_DECLINED`); unanswered requests time out after 10 minutes and are treated as declined. Persistent sync approvals live in `%LOCALAPPDATA%\Bimwright\rvt-mcp\documents\sync-approvals.json` and apply only to `revit_save_sync(action="sync")` (never `send_code`). While waiting for approval (client or Revit Issues), the activity toast shows a spinning amber waiting indicator with floating dots instead of a red failure and never increments Failed, transitioning to green on sync or neutral slate on decline/timeout. Clients without elicitation or dismissed prompts fall back to Revit History → Issues, where clean blocked sync requests now survive view switches, supersede duplicates, and auto-expire when a Revit session ends. A locked central returns `CENTRAL_LOCKED` instead of waiting. Cloud models and Revit Server are not supported.
  - A central model opened directly is refused for all three actions, with the advice to work in a local copy.
- Fix `revit_get_available_family_types` widening an exact category name to every category containing it: `category: "Columns"` also listed Structural Columns, `Furniture` also Furniture Systems. A category whose name equals the filter (ignoring case) is now taken alone; only when none does is the filter a substring, so `Column` still finds both. The result adds `categoryMatchedBy` (`exact`, `contains` or `none`).
- Fix `revit_set_schedule_appearance` declaring a parameters schema that is not valid JSON (the `{"Mark":74}` example in `columnWidths` was not escaped). The validator fails open on a schema it cannot parse, so the tool ran with no required-field or unknown-key checks. A new test parses every literal `ParametersSchema` under `src/shared`.
- Fix error messages that lost words around a bare `.rvt` or `.rfa`. The privacy redactor took the file type for a file name and replaced it together with the words before it: opening a `.txt` with `revit_open_model` answered `'.txt' is not a Revit file. <project_file> (project), .rte (template) <family_file> (family).` An extension without a name in front (`a .rvt file`, `(.rvt)`, `*.rvt`, `` `.rvt` ``, or JSON strings ending in a bare `.rvt`/`.rfa`) is now left alone. File names are still redacted, and `ErrorSanitizer` + `McpResponsePrivacy` now strip spaced Windows, UNC and forward-slash directory prefixes cleanly without leaking folder names or space-before-dot file names inside paths.
- Fix clicking a link to a Revit **Group**, **Assembly**, or **Analytical Model** element in the Reports window failing with `"The elements have no graphics to display."` (`CategoryType.Internal` / `CategoryType.AnalyticalModel`), fix closed-view lookup for `AssemblyInstance` / `Grid` elements with null model bounding boxes, expand **ElementType** links (except `ViewFamilyType`) to all placed graphic instances in the model, expand both type instances and nested group/assembly member IDs during **Quick Preview** temporary isolation, and replace relative `UIView.Zoom(factor)` after `ShowElements` with idempotent absolute bounding-box framing (`ZoomAndCenterRectangle`) so Element zoom (`50%`–`200%`) no longer drifts exponentially across clicks or stays stuck after resetting to `100%`.
- Log user interactions in the Reports window (link clicks with `zoom_percent` and per-element navigation diagnostics including `group_id`/`assembly_id`, Quick Preview, report selection, filter/mode/zoom changes, history paging, delete/share/import) asynchronously to `report-activity.jsonl`, and add the read-only local `revit_get_report_activity` tool (`meta`) so an agent can inspect recent report interactions and errors directly (untrusted text from imported reports is omitted).
- Catalog counts: `--toolsets all` **266**, adaptive bake **266**, bare defaults **68** (`--read-only` **107**).
- Show "Loading reports…" while the Reports window reads its list for the first time. Until now the window said there were no reports during that time.
- Open reports with many changes faster. **Actual changes** now builds only the rows near the visible part: a report that lists 400 changes opens 3 to 5 times faster, and **Show more** no longer stops Revit for a moment. Reports with up to 50 changes open as before. See the [benchmark](docs/benchmarks/2026-12-21-reports-window.md).
- Open the Reports window for the first time in a session in less than half the time. What it needs is now loaded in the background when the first model opens.
- Fix the activity toast freezing, and its transparent part turning into a black box, while Revit is busy, for example while it loads a model. The toast now has its own thread: it keeps its animations, opens under the pointer and closes on time. A click on **Settings** or on a report row still needs Revit's own thread, so that window opens when Revit is free again.
- Fix the activity toast keeping its old place after the taskbar was resized, hidden or docked: the card now follows the new work area within a moment. A taskbar change on another monitor is picked up at the next drag.
- Fix the activity toast opening and closing late under the pointer when the computer is busy. The short hover delay waited until Revit's UI thread was idle, which could take seconds; it now runs on time.
- Always name the app and the agent on the activity toast (`Revit 2026 · Claude`), above the tool name. Until now a resting card showed `rvt-mcp 2026` for about a second and then only the tool, so toasts from several Autodesk apps were easy to mix up. The tool name now shows at once.
- Make the resting activity toast simpler and narrower (300 instead of 324 DIP). The four coloured dots with numbers are gone: nothing said what they meant, and they took the room of the tool name, which was often cut off. The card now shows the app, the agent and the tool; the mark on the left still tells the latest result. Hover over the card for the Success, Failed, Capture and Report counts, which now show only their words, without dots. The tooltip of the tool name is gone, because it covered these counts; the rows of the activity list keep theirs.
- Keep the rounded top of the activity toast when it opens under the pointer. All four corners used to become smaller; now only the bottom two do.
- The activity toast now opens downward unless the full card, with a capture, does not fit between the resting card and the bottom of the screen; only then, and if there is more space above, does it open upward. The place of the card decides, not the corner set in Settings, and it is checked again after each drag.
- A toast that opens upward is now the mirror image of one that opens downward: the header stays under the pointer and the counts, results, footer and capture open above it.
- Fix the activity toast flashing about 200 pixels too high each time it closed when it had opened upward (a bottom corner, or dragged near the bottom). It could also flicker while opening.
- The tick on the activity toast now has the colour of the latest result, like its row in the list: green for a success, blue for a capture and violet for a report. Anything that failed, also a capture or a report, is a red cross.
- Give the tick and cross on the activity toast a pale disc and ring in their colour, and write them stroke by stroke: the ring closes, the mark is drawn, and a short light passes over a tick. The old drawing effect was over within one frame, while the card was still fading in, so the mark just appeared. When the next result is a success of the same kind only the light passes, and results that come fast show the finished mark at once.
- Slide the first activity toast in from above and out the same way, or from below when it opens upward. It used to slide in from the side.
- Show when the activity toast will close: a thin streak of light runs once around its edge in the last 10 seconds. A new result takes it away, because the card then stays longer. It is hidden while the pointer is on the card, and off when Windows animations are off or over Remote Desktop.
- Hold Revit's UI thread for less time when the activity toast shows a large result. The result was parsed twice to build one line of text; it is now parsed once.
- Make the update card in Revit much smaller. It no longer lists the release notes: **What's new** opens the release page. The prompt for your AI agent is now four lines: what to update, the installed and latest version, and the release page.
- Do not check for updates or show the update card while MCP is off in Revit, whatever the reason: you switched it off, another MCP add-in is installed, or it could not start. The check starts when you switch MCP on.
- Fix an open update card keeping its old language after the interface language changed.
- Show **rvt-mcp is ready** as a toast in the first Revit session of each day, on the computer's own clock. It names the Revit year and closes after 20 seconds. It does not appear while MCP is off, or when toasts are off or paused.
- Fix an error while drawing the last result of a burst reaching Revit's UI thread. It is now written to the log, and the next result draws normally. The toast also still works when Windows display events are unavailable.
- Fix numbers sent as text being read with the Windows regional format. With a Vietnamese, German or Spanish (Spain) format, `"2.5"` was read as 25; with a Russian or French format it was not understood. This affected `revit_ai_element_filter`, schedule filters in `revit_create_schedule` and `revit_set_titleblock_parameters`. `revit_workflow_sheet_set` also failed to write a JSON number such as `2.5` to a number parameter on those machines.
- Refuse a decimal comma or thousands separator (`"2,5"`, `"1,234.5"`) in those tools, in `revit_create_view_filter` rules on numeric parameters and in the material `cost`, with a message that says to use a dot. View filters and material cost read `"2,5"` as 25 on every machine. `revit_ai_element_filter` returned an empty result for a value it could not read; it now returns an error.
- Write numbers in results, labels and messages for the agent with a dot on every machine. Element counts in the model overview no longer have a thousands separator (`1234`, not `1,234`).
- Fix tools that reported a parameter as written when Revit had refused the value. They now check what Revit stored, and most of them return it in the units of the read tools (mm, m2, m3, deg).
  - `revit_set_material_identity`: a `cost` such as `abc`, `N/A` or `100 USD` was reported as set while the old cost stayed. Such a value now cancels the whole call. `"$1,234"` is refused too, because a project with a decimal comma stored it as 1.234.
  - `revit_assign_material_to_element`: `parameterName` accepted any parameter that holds an element id, such as **Type** or **Phase Created**. Only material parameters are accepted now.
  - `revit_set_structural_load`: a component that Revit refuses, or that the load does not have, now cancels the call instead of being counted or skipped.
  - `revit_set_project_info` and `revit_apply_keynote_to_element` list a refused value as skipped or failed. `revit_create_line_based_element`, `revit_create_structural_wall` and `revit_create_structural_column` create nothing when the height cannot be set. `revit_set_element_phase` returns `updated: false` when no element changed.
- `revit_create_duct` also returns the stored `width_mm`, `height_mm` and `diameter_mm`.
- Fix `revit_duplicate_family_type` writing pipe, duct and cable tray sizes in feet instead of millimetres (100 became 30480 mm).
- Add `dryRun` / `dry_run` to the 12 tools that edit parameters of existing elements. It checks the elements and values without a transaction, so nothing changes and no element is borrowed from a central model. The three `revit_set_*_parameter_value*` tools also return the old and planned values. The default is still to write. With an older Revit add-in the gateway refuses the dry run, also inside `revit_batch_execute` and `revit_run_baked_tool`, because that add-in would write.
- The `change` workflow now asks the agent to use the dry run first, to try an edit on one element before many, and to compare stored values with the intended ones.
- A dry run no longer uses up the impact survey or the one-time dialog answers meant for the write that follows it.
- Fix `revit_create_structural_column` treating `height_mm` as an offset above the next level: 3500 on a 3000 mm story made a 6500 mm column. It is now the height from the base of the column, must be greater than 0, and the stored `height_mm` is returned. `base_point_mm.z` is now the real base elevation. A call that passed an offset on purpose now gets a shorter column.
- `z_mm` of `revit_create_structural_column` now moves the base up or down from its level. Revit ignored it before. It is an offset, so a call that passes the elevation of the level itself now raises the column.
- Report a successful dry run as `outcome=not_started` with `mutationApplied=false`, also for a batch that holds only dry runs. It was reported as `committed`.
- Return the planned value (`planned_value`, `planned_display`) beside the current one in a dry run of `revit_set_material_identity`, `revit_set_structural_load` and `revit_set_titleblock_parameters`.
- Fix `revit_export_pdf` (separate PDFs) and `revit_batch_export_sheets` (PDF) overwriting files: Revit's default name leaves out the sheet number, so sheets that share a name wrote one file and the reply still said `exported: true`. Each view is now exported under its own name (`A101 - Plan`, `FloorPlan - Level 1`, the id added if two would still match), checked on disk, and listed in `failed` with the reason when it was not written; when an older file of that name is still there, the error says so and whether it is open in another program or read-only. `file_name` also works for separate PDFs (in front of each name). Both tools take `timeout_seconds` (1-900, default 600), as `revit_export_ifc` does: a set of 55 sheets ran past the 60 s wait.
- Fix the `DOCUMENT_CHANGED` write refusal advising a call that is refused too. After another model became active it said to confirm with `revit_switch_target(verify=true)`, which still checks the document confirmed before, so an agent following it went in a circle. The error now names both documents and the call that confirms the active one (`expectedDocumentId="<active document_id>"`), or says to open the model when none is active. What is refused has not changed.
- Fix `revit_list_worksets` blocking Revit while it asked the central model who owns each workset, two minutes on one cloud model. The owner now comes from the open model, so it is as recent as the last synchronize or reload. It is also returned for view, family and standards worksets, and when the central model is out of reach. `includeElementCounts=true` counts all worksets in one pass over the model instead of one search per workset.

## v2.6.1 - 2026-12-19

Installer improvements (Windows Setup `.exe`, per-year selection, Claude Desktop 19 support, PowerShell 5.1 ZIP extraction), lightweight zero-shader activity toast performance overhaul, stale-gateway restart guidance ([#160](https://github.com/bimwright/rvt-mcp/issues/160)), and schedule/workplane/history additions and fixes.

- Add a Windows Setup: `RvtMcp.Setup-v<version>-win-x64.exe` with a `.sha256`, next to the Setup ZIP. The wizard shows the Revit versions and AI apps it finds, connects only the apps you tick, and changes nothing before **Install**. rvt-mcp then appears in Windows **Installed apps**, where it can be removed without the downloaded file; your settings and history are kept unless you choose to delete them. It runs the same `install.ps1` and `uninstall-all.ps1` as the ZIP. The file is not code-signed yet.
- `install.ps1 -Years` and the Windows Setup now change only the Revit versions you choose. Until now every version that already had rvt-mcp was updated as well. A version you leave out keeps its add-in and is reported as `unchanged`, with the warning `MANAGED_YEAR_KEPT` when it does not match the new server. Without `-Years`, all of them are updated as before.
- `uninstall-all.ps1` also removes the Windows Setup's `setup\` folder and Installed apps entry once everything else is gone (an incomplete removal keeps both, so it can be repeated from there), and `install.ps1` keeps the version shown there up to date. `-Inspect` now gives the reason when a detected client cannot be configured (for example `codex CLI not on PATH`).
- Fix `install.ps1` failing under Windows PowerShell 5.1 when launched from a parent process that inherits PowerShell 7's `PSModulePath`: plugin ZIPs are now extracted with `.NET`'s `ZipFile.ExtractToDirectory` instead of `Expand-Archive`.
- Find the Claude Desktop config where version 19 keeps it on Windows: `%LOCALAPPDATA%\Claude-Data\<package>\`. Only app folders count (`README.txt` next to them is ignored), and when several folders exist the most recently written config wins. Export tools also refuse to write into `%LOCALAPPDATA%\Claude-Data`, as they already did for `%APPDATA%\Claude`. `install.ps1` also unblocks the entire staged copy (add-ins and server) before moving files into place.
- Fix a misleading error after an update ([#160](https://github.com/bimwright/rvt-mcp/issues/160)). An rvt-mcp server that was still running when the update replaced its program file reported `TARGET_UNAVAILABLE`, or a bare `An error occurred invoking 'revit_health'`, as if Revit did not answer. It now returns `GATEWAY_RESTART_REQUIRED` and asks for the MCP client to be restarted; `revit_list_available_targets` and `revit_get_current_target` carry the same message in `gateway_restart_required`.
- Catalog counts: `--toolsets all` **265**, adaptive bake **265**, and bare defaults **67** (`--read-only` stays **106**).
- Add `revit_create_reference_plane` and extend `revit_create_point_based_element` with `WorkPlaneBased` reference-plane hosting (`reference_plane_id`, unambiguous `reference_plane_name`, `reference_direction_x/y/z`) and optional `rotation_degrees` applied and verified in the same transaction across Revit 2022-2027 (adapted from `@xiuchuan666`, `#83`).
- Add `revit_set_schedule_appearance` (body `rowHeightMm` on Revit 2024+, style-matched body/header/title text sizes in mm, per-field `columnWidths` with readback) and add `segmentIndex` + idempotent existing-placement readback to `revit_place_schedule_on_sheet` with Revit 2022.0 fallback (adapted from `@xiuchuan666`, `#83`).
- Preserve `net_zero` committed transactions (where add/delete events cancel to zero net diff) in local change history snapshots (`DocumentChangeAccumulator.HasObservedActivity`, adapted from `@xiuchuan666`, `#83`).
- Overhaul the Revit activity toast for lightweight, low-latency rendering on Revit's main UI thread: remove all WPF `ShaderEffect` passes (`DropShadowEffect`, `BlurEffect`, cursor-tracking radial spotlights, and `OpacityMask` sweeps), lock the layered HWND height during smooth open/close morph animations (`<= 2` resizes per expand/collapse instead of per-frame `SizeToContent` relayouts), switch the activity timeline to a zero-binding recycled row control with incremental `INotifyCollectionChanged` appends, collapse and defer hidden dock updates while resting, decode capture thumbnails off the UI thread, cache XAML/palette/monitor resources, pace rapid live tool bursts (`ScheduleRender`) at background priority, and automatically switch to crisp instant updates inside Remote Desktop sessions (`SM_REMOTESESSION`).

## v2.6.0 - 2026-12-17

MCP 2026-07-28 (SDK 2.4.1, Tasks, Skills), Optical Glass activity toast, `.bwreport` report sharing, the family installer contract (BW-INSTALL-001), controlled failure & element-creation fixes, and always-load tool metadata budget hardening.

- Catalog counts: `--toolsets all` **263**, adaptive bake **263**, and bare defaults **66**.
- **Behaviour change:** `revit_list_bake_suggestions`, `revit_accept_bake_suggestion` and `revit_dismiss_bake_suggestion` now register whenever the `toolbaker` toolset is on, so `--toolsets all` (seeded by `install.ps1`) lists them, as in dwg-mcp, ipt-mcp and nwd-mcp. Adaptive bake stays off by default and still only decides whether local usage is recorded for suggestions; `--disable-adaptive-bake`, `BIMWRIGHT_ENABLE_ADAPTIVE_BAKE=0` and `"enableAdaptiveBake": false` behave like the default and no longer hide the tools. While it is off, `revit_list_bake_suggestions` returns an empty list with `adaptive_bake_enabled: false` and a `message` on how to turn it on, without reading `bake.db`; accept and dismiss still answer `not_found` for an unknown id, and an accept cannot bake while it is off (`ADAPTIVE_BAKE_DISABLED`). To hide the tools, leave `toolbaker` out of `--toolsets`, or use `--disable-toolbaker` or `--read-only`.
- **Behaviour change:** `revit_create_mep_fitting` now advertises `destructiveHint=true`: it connects the existing pipes or ducts it joins and may trim or extend them. Tools that delete or overwrite existing data are marked destructive even when Revit Undo can restore them; `revit_send_code_to_revit` still carries no annotations, which MCP clients treat as destructive. MCP clients may ask for confirmation more often.
- **Behaviour change:** a `revit_batch_execute` with a failed command is now a failed call, as in dwg-mcp. When any entry in `results` has `ok: false` or `rolledBack` is `true`, the result has `success: false` and MCP `isError: true`, with `BATCH_ROLLED_BACK` (the first failure stopped the batch and the TransactionGroup was rolled back) or `BATCH_STEP_FAILED` (`continueOnError=true`: the other commands' changes were kept). `results`, `rolledBack` and the receipts stay in the result, and the batch is never sent again. Before, such a batch was reported as a success. A batch stopped by the failure policy keeps its `REVIT_FAILURE_ROLLED_BACK` error. With `output=file` the per-command results are only in the file, so check each command's `ok` there. `revit_batch_execute` stays synchronous, also for clients that ask for an MCP task.

### Toast & Appearance

- Redesign the activity toast with Pure WPF Optical Glass and a 1-row Dynamic Island resting capsule that expands on deliberate hover to reveal identity, 4-column counter dock (success, failed, capture, report with click-to-filter), recent activity timeline, Pause for today, and a footer Settings shortcut opening `Settings -> Toast`. Remove the automatic +30s idle hold extension after agent reports and surface report rows directly on the card.
- Show a brief compact host-identity intro (`rvt-mcp <year>`, without agent or PID) on the resting 1-row capsule whenever a new activity card opens, then roll it upward into the latest tool name (skipped on status cards and reduced motion, cancelled immediately on hover or drag); update the left status orb to reflect the latest call's outcome (`✓` emerald vs `✕` crimson) while the red failed counter keeps the card's total failure count.
- Harden `ToastContentBuilder` with type-checked JSON field reads and defensive fallback so tools returning structured objects in fields such as `summary` or `message` never throw `InvalidCastException` during toast rendering.

### Fixed

- Fix the add-in on Revit 2022–2024 ([#125](https://github.com/bimwright/rvt-mcp/pull/125)): the add-in now loads its own copies of the Roslyn and SQLite runtime dependencies, which Revit 2022 and 2023 do not redirect, so `revit_send_code_to_revit` and the local SQLite stores no longer fail there; and all six plug-ins pin Newtonsoft.Json 13.0.3, because 13.0.4 calls a method that the older Newtonsoft.Json loaded by Revit lacks and stopped the add-in at startup. CI checks the pin and the compiled references.
- The server instructions and the READMEs point to the feedback page (https://bimwright.dev/feedback). It is a link for people; the server sends nothing.
- Fix schedule field inspection and editing across Revit 2022–2027 (thanks to `@xiuchuan666`, `#83`): `revit_add_schedule_field` and `revit_update_schedule_field` now persist and read back `columnWidth` via `SheetColumnWidth`/`GridColumnWidth`, reject fake combined-field truncation keys cleanly, verify `MoveFieldToIndex` and `isTotal` via `CanTotal()` + `DisplayType`, report `isCalculated` via `IsCalculatedField` and `FieldType`, report `formulaTextAvailable: false` and percentage fields (`isPercentage`, `percentageOfFieldName`, `percentageByFieldName`) in `revit_get_schedule_formulas`, and resolve localized parameter display names via `LabelUtils`.
- Fix electrical, structural, MEP, shared-parameter, phase, script-hint, and SQLite deployment bugs (thanks to `@xiuchuan666`, `#83`): convert `revit_get_panel_schedule` `Rating`/`ApparentLoad`/`Voltage` from Revit internal units to A/VA/V; resolve `LoadBase.HostElementId` and `LineLoad`/`AreaLoad` force/moment parameters in `revit_get_structural_loads`; diagnose missing `RoutingPreferenceManager` rules across all `MEPCurve` connectors in `revit_create_mep_fitting`; fix `revit_set_system_classification` connector-truth membership checks and `ConnectorSet` mutation with readback; unify shared-parameter fallback path (`%LOCALAPPDATA%\Bimwright\rvt-mcp\shared-parameters.txt`) with `ExportPathPolicy` validation and strictly read-only `list`/`export`; match bad arguments by AST `SourceSpan` and `RefKind` in `ScriptCompileHints` across all locales; treat blank phase strings as omitted in `revit_set_element_phase`; and deploy native `e_sqlite3.dll` with explicit MSBuild `<Copy>` across all 6 plugin shells (R22–R27).
- Fix Report History lookup, Reports UI/localization, durable outcome-flip history sync, and `ReportStore.Delete` (thanks to `@xiuchuan666`, `#83`): guard null/non-object `changes`/`source` and reset partial SQLite reads cleanly in `ReportHistoryLookup`; fix empty/out-of-range History pages, missing-category element formatting, readable parameter rows, and localized History paging buttons/hints across all 15 catalogs; replace pending history transfers atomically on storage/telemetry outcome flips (`ChangeHistoryTransfer.Write` + `McpEventHandler.RepublishFlippedOutcome` + `FailureControl.PersistFinal`); share one timestamp across multi-model call references and validate call references on save; and evict `_cache` and `_tasks` in `ReportStore.Delete`.
- Reject raw prefixed provider tokens (`AKIA`/`ASIA` AWS access keys, `gh[pousr]_`/`github_pat_` GitHub tokens, and PEM private key headers) in `SecretMasker` and code-module persistence checks without triggering false positives on long C#/Revit identifiers.
- Speed up `revit_list_sheets` on large models by pre-indexing `ScheduleSheetInstance` and `OST_TitleBlocks` with two document-wide collectors (plus caching title block symbols and revisions) instead of running two per-sheet `FilteredElementCollector(doc, sheet.Id)` view collectors per sheet.
- Exclude In-Place `FamilySymbol`s (`Family.IsInPlace`) from `revit_get_available_family_types`, fix its `category` parameter example to list loadable categories, and include a guidance `note` pointing to `revit_list_loaded_families(kindFilter="system")` and `revit_list_family_types_in_family` when the filter matches system family categories.
- Report `interrupted_in_flight_calls` and an explicit parallel-call warning from `revit_switch_target` whenever switching interrupts active in-flight requests on the previous Revit instance, include `document_title` on `revit_export_ifc` receipts, add `workshared`/`workshared_note` on `revit_create_revision` receipts, and document sequential target switching + revision sheet blast radius in bundled `getting_started` / `change` workflows.
- Fix expanded toast collapse when leaving the card: never swallow `MouseLeave` on same-pixel `GetCursorPos()` reads after the final `MouseMove`, keep the 24 DIP drop-shadow margin non-hit-testable so hover matches the visible glass rim, and reconcile pointer-outside state on manager ticks if Windows misses `WM_MOUSELEAVE`.
- Add live glass opacity control (`toastOpacity`, 50–100% in 2% steps, default `80%`) and shared Light/Dark glass appearance (`toastTheme`: default `"light"`, optional `"dark"`) applying to both the toast and the Reports window without polling Revit's host theme; legacy `"toastTheme": "auto"` configs fall back cleanly to `"light"`.
- Enable capsule drag-move by default (`toastDragEnabled = true`, unchanged cursor) and fix mid-drag stability: commit dragged positions cleanly on capture loss or missed mouse-up after crossing the drag threshold, defer window replacement/parking/thumbnail resize and suppress animations while dragging, cancel all hover timers on drag start, fix bottom-anchored hover-then-drag downward jump, and keep `_compactHeight` accurate when dropping with an open thumbnail.
- Support multi-monitor and mixed-DPI dragging via Win32 physical-pixel positioning and per-monitor work-area clamping (`EnumDisplayMonitors`), keeping the toast on secondary or negative-coordinate monitors across ticks and clamping safely back onscreen if a secondary monitor is disconnected.
- Upgrade capture thumbnail framing to a taller `156` DIP transparent slot with centered hairline-bordered rounded frames (`DecodePixelWidth = 480`), eliminating dark side bars on 16:9, 4:3, and portrait captures without cropping or shifting card width.
- Add `RvtMcp.Toast.Tests` and `RvtMcp.Settings.Tests` WPF harnesses to CI (`toast-wpf` job).

### Installer

- **Behaviour change:** `install.ps1` no longer configures detected MCP clients by default. Without `-Client` it changes no client config and reports `mcp_entry` and `CONFIGURE_CLIENT` instead; pass `-Client <names>` or `-Client all` (`auto` alias) to configure clients (`-WireClient` stays as a deprecated alias). A named client that cannot be configured stops with exit 2 (`CLIENT_UNAVAILABLE`) before anything changes, while `-Client all` skips and reports it.
- **Behaviour change:** `-Client claude-desktop` is refused with exit 2 (`CLIENT_USE_MCPB`); configure Claude Desktop with the release `.mcpb` extension instead. `-Inspect` and uninstall still recognize and remove an existing `claude_desktop_config.json` entry.
- **Behaviour change:** `uninstall.ps1` / `uninstall-all.ps1` never prompt and require `-Yes`; without `-Yes` (including with `-Purge`) they change nothing, report the plan in the result (`dry_run: true`, `CONFIRMATION_REQUIRED`) and exit 2. With `-Yes` they now also remove the `rvt-mcp` entry from every MCP client that has one (via CLI when present, then reading the file back and cutting remaining JSON or TOML entries with `.bak`; entries that still remain report `UNCONFIGURE_CLIENT` with exit 40). When Revit is running, both `install.ps1 -Uninstall` and `uninstall-all.ps1` stop with exit 10 (`CLOSE_HOST`) before removing anything.
- **Behaviour change:** `uninstall-all.ps1` reports an MCP client whose config file it cannot read (not valid JSON or not a JSON object) as `failed` with the reason and `UNCONFIGURE_CLIENT`, and exits 40, because it cannot confirm the `rvt-mcp` entry is gone; it no longer reports that client as skipped or without an entry. The file is left unchanged, and the add-ins, the server and the other clients' entries are still removed. `install.ps1 -Uninstall -Client <name>` reports such a client the same way, and so do `-WhatIf` (still exit 0) and the plan without `-Yes` (still exit 2), which write nothing. An `rvt-mcp` entry in a config that is not valid JSON as a whole no longer counts as known: `-Inspect` and `-PruneOldServers` warn `CLIENT_REFERENCE_UNKNOWN` and keep every old server copy.
- Add `-Inspect` to `install.ps1` (read-only machine state and install plan), and `-ResultPath <file>` to `install.ps1` and `uninstall-all.ps1` (ASCII JSON, schema `bimwright.install/v1`, refused inside the Setup folder with exit 2), with shared exit codes (`0` ok, `1` error, `2` invalid arguments, `10` Revit running, `11` blocked, `20` package invalid, `30` no compatible Revit year, `40` partial, `50` failed and rolled back, `60` needs repair). `-Years` and `-Client` accept comma lists cleanly through `powershell -File` on Windows PowerShell 5.1.
- A server running from `server\current` no longer blocks an update: when the folder cannot be renamed (for example because a client starts `rvt-mcp.exe` with `server\current` as its working directory), the installer swaps the files in place, keeps the running copy until it exits, and swaps back on rollback. The installer and `uninstall-all.ps1` build their running-server lookup in memory instead of compiling it with `Add-Type`, so it also works on Windows PowerShell 5.1 when `%TEMP%` holds letters the ANSI code page cannot write (for example a Vietnamese user name on an English Windows); where even that is blocked, they fall back to the path Windows reports for the process. Moving a legacy `%LOCALAPPDATA%\RvtMcp\` root while a server still runs from it stops with exit 11 (`LEGACY_ROOT_IN_USE`), and conflicting roots stop with exit 11 (`LEGACY_ROOT_CONFLICT`).
- Updating an existing Codex entry repoints only `command` in `config.toml` in place (with `.bak`), preserving `env`, `args` and comments instead of overwriting via `codex mcp add`. Claude Code and Grok are configured in user scope only: `install.ps1` no longer removes a local-scope Claude Code entry and instead warns `PROJECT_ENTRY_SHADOWS`.
- Setup ZIP packaging now ships `install-contract.ps1` and the `uninstall.ps1` wrapper in the ZIP root, adds `packedYears` and `supportedYears` to `manifest.json`, validates missing, extra and changed payload files before changing anything (exit 20), and copies `manifest.json` to `server\current\manifest.json` as an install receipt. Updates refresh every managed Revit year and drop managed years the new package lacks (`MANAGED_YEAR_DROPPED`); `-PruneOldServers` runs after client wiring and keeps copies that are running or still referenced by a client.
- `-PruneOldServers` keeps a server copy that a client still starts, however its entry is written (`env` order, `/` separators, JSONC, TOML, array or object command, launcher arguments). When an entry cannot be read, it keeps every copy and warns.
- Repointing a client keeps an existing `.bak` and writes the new backup beside it.
- The installer recognises a running server after its folder was moved.
- Add the shared installer contract test suite (`tests/installer/InstallerContract.Tests.ps1`) to CI on both Windows PowerShell 5.1 and PowerShell 7.

### Security

- `SecretMasker` now masks session `auth_token`/`token` and `secret`/`access_token`/`client_secret`/`refresh_token` values in JSON (including escaped JSON strings) and unquoted snake_case `key=value`/`key: value` pairs (`auth_token`, `access_token`, `refresh_token`, `client_secret`, `api_key`) with `[REDACTED]` while keeping keys intact, protecting diagnostics logs, reports, toast text, failure records, and bake redaction without rejecting ordinary C# code such as `var token = cancellationToken;`.

### Fixes

- Saving settings (`rvtmcp.config.json`), agent task reports, checkpoint indexes, and the Revit message catalog now retries the temp-file swap up to five times on `IOException` or `UnauthorizedAccessException` (as the discovery file already does), so saves are no longer lost when another reader briefly holds the destination file open.
- Diagnostic log compaction (`BoundedLogFile.CompactDiagnostics`) now retries the temp-file swap up to five times on `IOException` or `UnauthorizedAccessException` when the log is briefly held open by another process, so log lines are no longer dropped and legacy cleanup no longer waits 30 seconds on a transient antivirus or indexer handle.
- Diagnostic log compaction now moves the kept tail into place when the log is gone during a retry (Windows had already removed it in a failed swap, or another process deleted it). Before, every later attempt failed and the tail was deleted with the temp file, so both the log and its tail were lost.
- Saving the backup-limit registry (`BackupLimitRegistry.Write`) now retries the temp-file swap up to five times on `IOException` or `UnauthorizedAccessException`, so recording a model is no longer lost when another reader briefly holds the registry open.
- A `revit_switch_target` whose verification fails now leaves the previous binding exactly as it was, generation included: `revit_get_current_target` reports the same instance, confirmed document and `generation` as before the call. The instance and document were already restored, but the generation moved on by two. No later binding reuses the generation of the failed attempt, so a call that arrived during it is still refused.
- Reports window: a reload reads only report files that are new or changed since the last reload and skips files over 8 MiB, file reads no longer hold the store lock, the file delete runs off the Revit UI thread, and a hidden window no longer reloads on every report change (it reloads once when shown again). A reload no longer waits forever when Revit's dispatcher is shutting down. The unused Copy button code is removed.
- Change capture stops reading elements once a call passes the 50,000-element tracking limit, since those changes are discarded anyway. A report with many element links looks up each document once.
- **Behaviour change:** when nothing was selected, a `revit_switch_target(verify=true)` whose verification fails now selects nothing, as in ipt-mcp and nwd-mcp. Before, the instance that failed verification stayed selected but unconfirmed, and reads went to it. Now `revit_get_current_target` reports no binding and the start-up selector (`auto` or `--target`), so the next call binds as it would have before the switch. The refusal keeps its error code, reports `restored_previous: true`, and its `verifyError` ends with "The selection is unchanged".

### History: Activities tab

- Redesign the History **Activities** tab ([#147](https://github.com/bimwright/rvt-mcp/pull/147)): commands are grouped into bursts (5 minutes or one session), `revit_batch_execute` rows expand into their sub-commands, and each call shows WHAT (the tool's full description), INPUT (highlighted C# for `send_code`, typed parameters, baked-tool and batch views), RUN (status, duration, estimated tokens, input and output sizes) and OUTPUT (highlighted JSON, a Table view for row arrays, the local spill receipt and Re-run differences).
- History opens only spill files inside the local spill folder (no UNC, relative, out-of-root or reparse paths), and Re-run results are redacted like other stored output.
- A Re-run that fails after an earlier successful Re-run no longer leaves the old green result on screen, and switching rows while a Re-run is running no longer shows its result on the wrong row ([#148](https://github.com/bimwright/rvt-mcp/pull/148), [#149](https://github.com/bimwright/rvt-mcp/pull/149)).

### Experimental: preview changes as images

- New experimental tool `revit_preview_changes` (thanks to [@yarinsa](https://github.com/yarinsa), [#138](https://github.com/bimwright/rvt-mcp/issues/138), [#139](https://github.com/bimwright/rvt-mcp/pull/139)). It takes the `commands` list of `revit_batch_execute`, runs it, exports one view before and after, rolls everything back and returns before, after and diff images, so a user can approve a change from the chat without screen access. After approval the agent sends the same list to `revit_batch_execute`. Only `move_elements` can be previewed. On a workshared model, elements the user does not own are refused, and any element left borrowed is listed.
- **Off by default.** The tool is listed only when the user turns it on with `--enable-preview-changes`, `BIMWRIGHT_ENABLE_PREVIEW_CHANGES=1`, `"enablePreviewChanges": true` or the new Settings -> General -> Experimental switch, even with `--toolsets all`; restart the MCP client after changing it. `--read-only` still hides it. Catalog counts above do not include it.
- Its description tells the agent to use it only for small moves in one view, not for creating elements, comparing design options or large workshared models.
- `revit_batch_execute` and `revit_capture_view_image` now share their command loop and outside-crop mark detection with the preview; their results are unchanged.

### Report sharing

- The Reports window can **Share** a report as a `.bwreport` file (sender, optional note, recorded changes optional) and **Import** such files, by button or drag and drop: up to 20 files at a time, 2 MiB each. Shared files leave out session tokens, model keys, call IDs and History, and summary, body, sender and note are masked again. A file from another bimwright product, a newer format, or one that fails the report limits is refused and changes nothing. Imported reports live under `reports\imported\` (at most 200), show who shared them, open elements by `unique_id`, and are never read by the agent's report tools. See [docs/agent-reports.md](docs/agent-reports.md#sharing-a-report).
- New bundled skill `revit-rebind-shared-report` (prompt `revit_rebind_shared_report`, workflow `rebind_shared_report`, toolsets `query,meta`). It re-links an imported report whose links do not reach the open model: it reads the file as data, finds the elements with read tools, confirms the matches and saves a new report, without changing the model. The window's **Copy prompt for agent** hands it the file. `skills/list` and `revit_get_workflow` now list seven workflows.

### MCP 2026-07-28, Tasks, and Skills

- Upgrade `ModelContextProtocol` to `2.4.1` (MCP `2026-07-28` while staying compatible with `2025-11-25` clients) on the `stdio`-only server, adding `ModelContextProtocol.Extensions.Tasks` and `ModelContextProtocol.Extensions.Skills`.
- Add opt-in MCP Tasks (SEP-2663) backed by the local operation ledger for `revit_clash_detection`, `revit_batch_export_sheets`, `revit_export_ifc`, and `revit_export_nwc`, with fast completion wakeup (`TerminalSignal`), honest post-dispatch cancellation reporting, and completion-based TTL retention.
- Add bundled MCP Skills (7 workflows, with `revit-rebind-shared-report` above, led by `skill://revit-change/SKILL.md`), read-only `revit_get_workflow` fallback in `meta`, and user-defined Markdown skills stored under `%LOCALAPPDATA%\Bimwright\rvt-mcp\skills\<name>\SKILL.md` (`revit_save_skill`, `revit_delete_skill`) with reparse-point/junction rejection, control-character name validation, and `CONFIG_CORRUPT` / `--read-only` fail-closed guards.
- Mark every served user skill as user-saved, not bimwright guidance, and add `--disable-user-skills` / `BIMWRIGHT_ENABLE_USER_SKILLS=0` / `"enableUserSkills": false` to stop serving and editing user skills.
- `revit_save_skill` strips pasted SKILL.md frontmatter only when it is frontmatter: content that opens with a Markdown rule (`---`) is kept whole, and a frontmatter `name` or `required_toolsets` that the call does not carry is refused instead of dropped.
- Add Layer 1 passive adoption logging (`[McpSession]`, `[Skills]`, `[Workflows]`, `[Tasks]`) in `DiagnosticLog`.
- Tighten eager startup tool descriptions (`revit_list_available_targets`, `revit_switch_target`, `revit_health`) and move `revit_report_task_result` to lazy loading (`alwaysLoad` off) with automated byte-budget tests (`<= 1,200 B` per eager tool, `<= 2,800 B` total eager metadata) so multi-gateway clients with tight startup budgets never evict startup tools.
- Fix `revit_purge_unused` candidate accounting before `limit` truncation, expose bounding-box overlap and outside-titleblock diagnostics in `revit_analyze_sheet_layout`, document `maxPairs`/`maxResults` caps on clash/overlap tools, and tolerate one layer of double-encoded `call_ids` JSON in `revit_report_task_result`.

### Views

- `revit_set_view_crop` no longer reads bounds it cannot use as zeros. A missing, misspelled or non-numeric `bounds_json` key used to become 0, so the call set a zero-size crop and still reported `bounds_updated: true` (for example `{"min":[0,0,0],"max":[1,1,1]}`). Unknown keys, missing values, only one of `min_z_mm`/`max_z_mm`, an empty box, and `bounds_json` together with `fit_element_ids` are now refused before anything changes. The new box keeps the crop's own frame and, without z, its depth: on plan views the bounds are model XY, and `fit_element_ids` maps the elements' model boxes into the crop frame (rotated plans and sections were cropped in the wrong frame). `fit_element_ids` with no bounding box in the view fails instead of reporting success. The result adds the applied `crop_box_model_mm`. Fixes [#105](https://github.com/bimwright/rvt-mcp/issues/105).
- Follow-up hardening for view crop and creation: `revit_set_view_crop` now refuses crop-bounds changes on views locked by a Scope Box or a non-rectangular edited crop shape (while still allowing `enabled`/`visible` toggles), rejects negative/non-finite `padding_mm`, preserves section Z clip depth on `fit_element_ids`, and returns full 3D `min`/`max` (`x`, `y`, `z`) in `crop_box_model_mm`; `revit_create_view` now refuses unknown level names before starting a transaction instead of falling back to the lowest level.
- `revit_capture_view_image` no longer returns an image it did not write. Revit saves the export as `<name> - <view type> - <view name>.png` beside the requested path and leaves earlier files in place: an existing file with the exact requested name used to win over the new export, and an export that wrote nothing returned the newest older file. Only a file this call created or rewrote is returned now; otherwise the call fails. Fixes [#120](https://github.com/bimwright/rvt-mcp/issues/120).
- `revit_capture_view_image` no longer widens the image of a cropped view to reach far section, elevation and callout marks. `FitToPage` frames the crop plus every mark the view draws, so one stray section line turned a portrait plan into a mostly empty landscape image. Marks wholly outside the crop are now hidden for the export only, in a transaction group that is rolled back, and `hide_markers_outside_crop=false` keeps them. The result reports `markers_hidden`, `markers_hidden_ids` and `group_rolled_back`. Nothing is hidden on a read-only document, inside an open transaction, or on a workshared view the user does not own (`markers_skipped`). Fixes [#121](https://github.com/bimwright/rvt-mcp/issues/121).
- Follow-up hardening for view image capture: `CaptureViewImageHandler` now wraps its temporary mark-hiding `TransactionGroup` in `FailureControl.BeginBatch()` / `NotifyBatchRolledBack()`, guards throwing `RollBack()`/`Dispose()` without leaking groups or swallowing rollback failures, skips hiding on `ViewSheet`/`TableView`/`View3D` and inside `batch_execute` (`markers_skipped="in_batch"`), falls back cleanly when hiding fails (`markers_skipped="hide_failed"`), and preserves clean change-tracking rollback accounting when `ExportImage` fails; `CaptureOutputResolver` tolerates unreadable legacy files, invalid paths, and case-insensitive formats without throwing.

### Element creation

- `revit_create_surface_based_element` and `revit_create_line_based_element` no longer put the element on the first level when the named `level` does not exist; the call fails with the list of level names. An omitted `level` still uses the first level. `revit_create_surface_based_element` also refuses a `typeId` that is not a floor type (for a floor) or a ceiling type (for a ceiling), as `revit_create_line_based_element` does for walls since [#44](https://github.com/bimwright/rvt-mcp/issues/44), instead of using the first type in the project. Fixes [#106](https://github.com/bimwright/rvt-mcp/issues/106).
- Follow-up hardening for element creation: `revit_create_surface_based_element` now restricts default `FloorType` selection to `OST_Floors` (so omitting `typeId` no longer picks a `Structural Foundations` slab) and refuses unsupported `elementType` before starting a transaction; `revit_create_structural_wall` now refuses unknown or wrong-class `wall_type_id`, `wall_type_name`, `level_id`, and `level_name` before creating a wall.
- `revit_create_room` no longer requires a floor plan view of the level (`NewRoom` needs none). When `level` matches no level it names the levels, as the other creation tools do. It reports `name` as the room's name: it used to report `Room.Name`, which Revit reads back as name and number (`Office 101`). Fixes [#112](https://github.com/bimwright/rvt-mcp/issues/112).
- Follow-up hardening for spatial element names: `revit_list_rooms`, `revit_list_areas`, `revit_create_space`, `revit_create_area`, `revit_compute_room_finishes`, `revit_get_room_boundaries`, `revit_get_room_openings`, and `revit_workflow_room_documentation` now read `BuiltInParameter.ROOM_NAME` instead of `SpatialElement.Name` so names no longer duplicate the element number (and room documentation callout names no longer repeat the room number twice).

### Send code and baked tools

- The ToolBaker 30-day usage score no longer drops recent runs on a day-first locale (he-IL, en-GB). Run timestamps were parsed into a `DateTime`, written back month-first and read again with the current culture, so a run from today counted as months old or was skipped, and `revit_list_baked_tools` listed baked tools in the wrong order. Timestamps are now kept as stored and parsed with the invariant culture. Fixes [#110](https://github.com/bimwright/rvt-mcp/issues/110).
- Follow-up hardening for JSON timestamp handling: `BakeDb`, `BakedToolRegistry` (`compat_map`), `AcceptBakeSuggestionHandler`, `SuggestionProposer`, `CreateBakeIssueDraftHandler`, and `SessionLogHistoryLoader` now keep stored ISO 8601 strings verbatim via `DateParseHandling.None` and parse timestamps with `CultureInfo.InvariantCulture`.

### Controlled failures

- A warning that already existed in the model no longer rolls back a valid write. When a write touches an element of an existing warning (a duplicate Mark shared with other elements, for example), Revit posts that warning again at commit, and the default `rollback` policy undid the write for it: the baseline of existing warnings was recorded but never compared. Each write now reads the model's warnings first; a posted warning with the same definition and the same elements, or a subset of them, is recorded as `pre_existing_warnings` and listed in `_operation.preExistingWarnings` instead of being decided by the policy. New warnings, errors and incomplete captures are unchanged. Fixes [#118](https://github.com/bimwright/rvt-mcp/issues/118).
- Follow-up hardening for controlled failures: `FailureControl.SnapshotWarnings` now isolates per-warning and `GetWarnings()` errors instead of triggering a false `FAILURE_STORAGE_FAILED`, `CaptureIds` marks element-truncated messages incomplete so they are never treated as pre-existing, `_failure` receipts exclude pre-existing warnings from `messageCount` and recorded `pre_existing_warnings` incident IDs from `incidentIds` (while preserving storage-failed incidents), and Issues UI rule creation excludes pre-existing warnings inside mixed incidents.

### Fixes from a live test of every tool (Revit 2022 and 2027)

- A tool that cannot create or export what was asked now fails (`success: false`) and keeps its details in the data: `revit_create_air_terminal`, `revit_create_lighting_fixture`, `revit_create_mep_fitting`, `revit_create_view_filter`, `revit_batch_export_sheets`, `revit_export_family_to_path` and the DGN, DWG, FBX, gbXML, IFC, image, NWC and PDF exports. Before, `created: false` or `exported: false` with an `error` came back as success. `revit_set_element_parameter_values` and `revit_set_type_parameter_values` fail and roll back when no element or type was updated.
- `revit_show_element_in_view` refuses a `viewId` that is not a view, zooms only to elements the view shows, and reports `zoomed` and `not_visible_in_view_ids`. It no longer opens Revit's modal "no open view shows the elements" dialog, which left the call waiting for the user and every later call busy.
- `revit_create_duct` checks the size against the duct type: `diameter` needs a round type, `width`/`height` a rectangular one, and without `ductTypeId` the first type of the matching shape is used. Before, `diameter` on a rectangular type made a 304.8 x 304.8 mm rectangular duct. A size the type does not accept is now refused and nothing is created.
- `revit_detect_system_elements` stays in the seed's system, sorts flex pipes and ducts, accessories, terminals and equipment into their own lists, and no longer counts the system element as a fitting. `revit_find_mep_disconnects` returns `connector_id` (`Connector.Id`) beside `index`; `revit_get_mep_element_connectors` no longer lists the system as a connected element.
- `revit_create_view_filter` resolves a rule parameter such as "Comments" to the built-in parameter the filter's categories can use, so a Walls filter on Comments works.
- `revit_set_element_phase` with only `phaseCreatedName` no longer sends an empty demolished phase.
- `revit_set_material_structural_asset` can set Young's modulus, Poisson ratio and shear modulus on an isotropic asset; it failed with "the behavior is isotropic".
- `revit_add_schedule_field` refuses `type: formula` with an explanation (the Revit API cannot set a schedule formula) and documents the `field` shape. Combined fields work in `revit_add_schedule_field`, `revit_create_schedule` and `revit_update_schedule_field` (`combinedParameters`); they always failed with "CombinedParameterData.Create failed". A combined field needs at least two parameters, as in Revit; one parameter is refused with that reason instead of "Parameter name: data". `revit_create_schedule` refuses `type: formula` too, and `revit_update_schedule_field` skips a `formula` change with the reason. `revit_update_schedule_field` fails and rolls back when none of the requested changes applies; it reported success. A tool argument that takes JSON text but gets something else (a plain name, for example) now fails with `INVALID_ARGUMENT` and points to the parameter description, instead of the bare parser message.
- `revit_workflow_model_audit` counts every element by category; it reported only the first `limit_per_section` elements as the model's counts. `revit_workflow_sheet_set` documents its `sheets` items and refuses `renumber_strategy` values it never applied.
- `revit_auto_create_rooms_from_walls` in dry run lists the first `limit` circuits and reports how many a real run needs, instead of refusing.
- `revit_set_project_base_point` warns in the preview when a move exceeds 16 km, the distance at which Revit asks the user to confirm.
- `revit_export_fbx` takes `timeout_seconds` (1-900, default 600); a full-model FBX can take several minutes.
- `revit_project_point_onto_face` without `faceIndex` projects onto the face nearest to the point. It used face 0, an arbitrary face, so a point beside an element was often not projected.
- `revit_export_image` writes the image to the requested `outputPath`. Revit added " - <view type> - <view name>" to the file name, and the tool returned that name.
- `revit_analyze_sheet_layout` lists at most 200 overlapping viewport pairs and adds `box_overlap_count` and `box_overlaps_truncated`.
- `revit_get_element_relationships` no longer lists the element as its own dependent. `revit_get_type_parameters` and `revit_set_type_parameter_values` return the family name of system types, and `dataType` is null for a parameter without a data type.
- `revit_assign_material_to_element` refuses `allowTypeMutation=true` together with `duplicateTypeName`, which changed the shared type and ignored the name. `revit_link_revit_model` says when the file is already linked and how to reuse that link, also for a relative link, which stores only the file name. `revit_list_linked_models` fills `absolute_path` for relative links; it was empty.
- Clearer errors: `revit_save_document` explains `SAVE_AS_NOT_ALLOWED`; `revit_create_project_parameter` and `revit_set_structural_load` name Revit years, not R-codes; air terminal, lighting fixture, panel schedule and viewport alignment errors use the MCP parameter names. `REPORT_CAPTURE_UNAVAILABLE` says whether a call ran in another Revit or belongs to another client session, and a user-skill path with a junction names the parent folders as a possible cause.
- Write receipts list how many earlier models match the lineage (`candidateCount`) instead of every candidate.
- `revit_get_type_parameters` returns `builtInParameter` and `builtInParameterId` for each parameter, as `revit_get_element_parameters` does, so two parameters with the same label (a wall type lists "Category" twice) can be told apart.
- Create tools also return the new element's id as `elementId` (`elementIds` for `revit_create_room_separator`), next to their own key (`duct_id`, `sheet_id`, `created_id`, `instance_id`, ...), which stays. 28 tools, also inside `revit_batch_execute`.
- The toast activity heading reads "1 call" in the singular, in all 15 languages.

## v2.5.3 - 2026-12-06

Security hardening, parameter unit conversion fixes, inline view-image capture, startup crash fixes, and public docs standardization.

- Catalog counts: `--toolsets all` **257**, adaptive bake **260**, and bare defaults **63**.

### Parameter units and project unit inspection

- Fix [#80](https://github.com/bimwright/rvt-mcp/issues/80): `revit_set_element_parameter_values`, `revit_set_type_parameter_values`, and `revit_set_parameter_value_by_guid` now classify Revit parameter `ForgeTypeId` specs via a shared resolver (`ParameterSpecResolver` + `UnitUtils.GetValidUnits` fallback) into six canonical kinds (`length`, `area`, `volume`, `angle`, `dimensionless`, `unmapped_physical`). Length-family MEP and structural specs (`PipeSize`, `DuctSize`, `PipeInsulationThickness`, `DuctInsulationThickness`, `CableTraySize`, `ConduitSize`, `BarDiameter`, `WireDiameter`, `SectionDimension`, `Roughness`, `Displacement`, etc.) now default to millimeters on plain double inputs instead of falling back to Revit internal feet.
- Unify plain double defaults across all parameter writers (`mm` for length-family, `m2` for area, `m3` for volume, `deg` for angle), extend inline unit overrides to both Metric and Imperial tokens (`mm`, `cm`, `m`, `in`/`"`, `ft`/`'`, `mm2`, `cm2`, `m2`, `in2`, `ft2`/`sf`, `mm3`, `m3`, `in3`, `ft3`/`cf`, `deg`/`°`, `rad`, `internal`), and add clear guidance for compound feet-inches strings and decimal commas.
- Support explicit `valueType="display"` (Revit native `Parameter.SetValueString` using project units/locale) and `valueType="internal"` (raw Revit internal double, no conversion) across all three generic parameter setters; reject plain doubles on unmapped physical specs (`Slope`, `Flow`, `Pressure`, etc.) instead of silently writing raw internal values, and reject conflicting `unit` overrides when `valueType` is `display` or `internal`.
- Add canonical metric readback (`canonicalValue` / `canonicalUnit` in `mm`/`m2`/`m3`/`deg`) alongside `rawValue` and `displayValue` in `revit_get_element_parameters` and `revit_get_type_parameters`, and return `specId`/`specKind` on parameter-write results.
- Route `revit_create_view_filter`, `revit_workflow_data_roundtrip`, `revit_get_titleblock_parameters`, `revit_set_titleblock_parameters`, `revit_list_family_types_in_family`, `revit_get_schedule_definition`, `revit_apply_schedule_filter_sort`, and `revit_create_schedule` through the shared `ParameterSpecResolver` so length-family MEP/structural specs (`PipeSize`, `DuctSize`, `SheetLength`, etc.) convert consistently in millimeters across both reads and writes instead of falling back to raw feet.
- Migration note for `revit_workflow_data_roundtrip`: CSV/JSON files exported by `v2.5.2` stored MEP length columns (`PipeSize`, `DuctSize`, etc.) in raw Revit feet without unit metadata. Re-export data before importing after this change (or run with `dryRun: true` first) so feet values are not imported as millimeters.
- Expose project display units on inspection: `revit_health` now reports `display_unit_system` (`Metric`/`Imperial`), and `revit_get_document_state` adds a `units` block with `display_unit_system` and per-spec `FormatOptions` (`length`, `pipe_size`, `duct_size`, `pipe_insulation_thickness`, `area`, `volume`, `angle`, `slope`, `piping_slope`).

### Query, filtering, and UI

- Return `revit_capture_view_image` inline as an MCP `ImageContentBlock` alongside the JSON metadata when `include_image=true` (default) and the encoded payload fits the transport cap, with `CaptureOutputPath` allowlist/symlink validation, bounded streaming reads, SHA-256 verification, and `ImageFileType.JPEGMedium` for JPEG captures. From [#85](https://github.com/bimwright/rvt-mcp/pull/85); thanks [@loranasaad](https://github.com/loranasaad).
- Fix [#77](https://github.com/bimwright/rvt-mcp/issues/77) ([#79](https://github.com/bimwright/rvt-mcp/pull/79)): `revit_ai_element_filter` resolves category names against top-level categories first (so `"Lines"` no longer resolves to an empty subcategory), fixes empty-value and unknown-parameter bypasses, and adds `viewSpecific`.
- Improve update-notice layout and trigger a 30-minute cooldown update check when opening History or Reports ([#76](https://github.com/bimwright/rvt-mcp/pull/76)).

### Security, transport, and reliability hardening

- Enforce ToolBaker enablement policy (`enableToolbaker` / `enableAdaptiveBake`) across `run_baked_tool`, `apply_bake`, `revit_batch_execute`, and baked-tool runtime command presets.
- Reject unknown arguments on write and safety-scoped tool calls before dispatch (`ToolArgumentGuard` / `SchemaValidator`), fix `dryRun`/`dry_run` scope validation, surface `CreateArea`/`CreateSheet`/`CreatePlaceholderSheet`/`CreateRevision` failures cleanly, and resolve `Family` targets in `SurveyEngine`.
- Cancel queued requests cleanly on client disconnect, harden Named Pipe/TCP peer authentication, and bound NDJSON wire line reads (`BoundedLineReader`).
- Check every caller-supplied file or folder path in export, import, shared-parameter, family and workflow tools with one policy (`ExportPathPolicy`): UNC, device, wildcard and alternate-data-stream paths, symbolic links and junctions are rejected, and writes into protected folders (`%LOCALAPPDATA%\Bimwright`, Revit add-in folders, Startup, Windows, Program Files, MCP client configuration folders, `.ssh`) are refused.
- A `rvtmcp.config.json` that exists but cannot be read or parsed now starts the server and the plug-in read-only with `send_code` and ToolBaker disabled, instead of falling back to defaults. `revit_health` reports `CONFIG_CORRUPT` until the file is repaired or removed.
- ToolBaker: the plug-in loads and compiles baked tools at startup only when ToolBaker is enabled and the session is not read-only or `CONFIG_CORRUPT`. Baked tool names must match `[a-z][a-z0-9_]{2,63}`, their files must stay inside the baked-tools folder, and the compiler policy allows only LINQ-to-Objects (`System.Linq.Expressions`, `Queryable` and Parallel LINQ are rejected).
- `revit_batch_execute` rejects the whole batch before sending it to Revit when any sub-command belongs to a tool the session does not expose (`--toolsets`, `--read-only`, `--disable-*`), returning `TOOL_DISABLED`. Sub-command names are trimmed and must be strings, `params` must be an object, and code-module, `get_change_records` and save/checkpoint commands are also blocked inside a batch. With ToolBaker off, the server and the plug-in also reject the `list_baked_tools` wire command (`TOOLBAKER_DISABLED`).
- CSV: `revit_workflow_data_roundtrip` reads CSV per RFC 4180, so a multi-line parameter value no longer splits into extra rows. Malformed quoting and rows with more or fewer cells than the header reject the file. Import changes only instances of the requested category (element types, other categories and duplicate targets fail validation), and import files are limited to 64 MiB.
- CSV written by `revit_export_elements_data`, `revit_workflow_data_roundtrip` and `revit_workflow_takeoff_report` prefixes `'` to cells that a spreadsheet would read as a formula; signed numbers such as `-3500` stay unchanged, and numbers use the invariant culture. An unedited roundtrip proposes no changes. `revit_export_schedule_csv` is unchanged.
- Revit 2025-2027: the gateway connects only to a Named Pipe owned by its own Windows user and elevation level (`CurrentUserOnly`, identification-only impersonation). An MCP client started with "Run as administrator" no longer connects to a Revit started normally (or the reverse): run both at the same elevation. The refusal returns `TARGET_UNAVAILABLE` with that next step, and nothing is sent.
- Discovery and log locks use per-session `Local\` mutex names instead of machine-wide `Global\` names, so another Windows session cannot hold or block them.
- Remove the `--http` transport mode so `rvt-mcp` runs over `stdio` only, matching the other bimwright gateways (`dwg-mcp`, `nwd-mcp`, `ipt-mcp`). Drops `Microsoft.NET.Sdk.Web` and `ModelContextProtocol.AspNetCore` from `RvtMcp.Server`; passing `--http` now exits with a message pointing to `stdio` (or an external stdio-to-HTTP proxy such as `mcpo`).
- Unload `revit_send_code_to_revit` dynamic assemblies via collectible `AssemblyLoadContext` with bounded return-graph detachment (`SendCodeAssemblyLoader`) and cache metadata references (`ScriptReferences`).
- Fix [#90](https://github.com/bimwright/rvt-mcp/issues/90) ([#91](https://github.com/bimwright/rvt-mcp/pull/91)): skip bulk failure text formatting at startup and scope the Revit failure message catalog cache by build and language to prevent add-in startup crashes.
- Add configurable `failureElementIndexLimit` (`--failure-element-index-limit` / `BIMWRIGHT_FAILURE_ELEMENT_INDEX_LIMIT`) with receipt truncation diagnostics for large failure element sets ([#89](https://github.com/bimwright/rvt-mcp/pull/89)).
- Standardize multilingual READMEs and public docs to `BW-DOC-001` ([#82](https://github.com/bimwright/rvt-mcp/pull/82)), update `SECURITY.md` for Private Vulnerability Reporting ([#87](https://github.com/bimwright/rvt-mcp/pull/87)), and publish the live security hardening verification record in `docs/testing/2026-12-05-security-hardening-live.md` ([#94](https://github.com/bimwright/rvt-mcp/pull/94)).

### Credits

- Code contribution: [@loranasaad](https://github.com/loranasaad) for inline `revit_capture_view_image` support in [#85](https://github.com/bimwright/rvt-mcp/pull/85).
- Issue reports and verification: [@tompilzys-hue](https://github.com/tompilzys-hue) ([#80](https://github.com/bimwright/rvt-mcp/issues/80)), [@TFoteinop](https://github.com/TFoteinop) ([#77](https://github.com/bimwright/rvt-mcp/issues/77)), [@autocadr](https://github.com/autocadr) ([#90](https://github.com/bimwright/rvt-mcp/issues/90)), and [@jsaunders91](https://github.com/jsaunders91) ([#25](https://github.com/bimwright/rvt-mcp/issues/25)).
- Security audit: [@hakun96](https://github.com/hakun96) for the private security report that informed the hardening in this release.

## v2.5.2 — 2026-11-26

This release begins an ongoing MCP gateway upgrade focused on cleaner server instructions, tool discovery, and client compatibility.

- Catalog counts: `--toolsets all` **257**, adaptive bake **260**, and bare defaults **63**.

### Server instructions and tool discovery

- Keep `ServerInstructions` under 2,048 UTF-8 bytes, with product keywords first, target and health guidance that accounts for filtered toolsets, survey before edits and read-back after, reporting when available, a corrected 24-toolset index, and a closing `Safety & permissions:` block.
- Mark startup and reporting tools (`revit_health`, `revit_list_available_targets`, `revit_switch_target`, `revit_report_task_result`) with `_meta["anthropic/alwaysLoad"]: true` and `_meta["antigravity/alwaysLoad"]: true` across both stdio and HTTP transports (preserving `bimwright/rvt-mcp/runtime` on `revit_health`, omitting `revit_switch_target` under `--read-only`, and never setting them on `revit_send_code_to_revit` or `revit_get_report_history`).
- Add survey and read-back guidance to 65 tools that can modify existing elements, including `revit_set_project_info`. Move subagent, document and timeout details into the relevant tool descriptions. Keep the `revit_send_code_to_revit` description within its 599-byte budget; document script shapes, globals, imports and rollback scope on `code`.

### Targeting

- Fix [#71](https://github.com/bimwright/rvt-mcp/issues/71): when an MCP client runs rvt-mcp inside its Windows AppContainer sandbox (for example Codex Desktop), the gateway cannot see or reach Revit, and it used to report only `count: 0` or `NO_TARGET`. It now detects the sandbox and, when no Revit is discovered, returns the new error code `CLIENT_SANDBOXED` instead of `NO_TARGET` (the command is not sent). `revit_list_available_targets` keeps its normal result and adds a `sandbox` block with guidance, and `revit_health` reports the `sandbox` block whenever the sandbox is detected. The message explains that the sandbox protects the user's computer, that only a person can let this one server run outside it (a per-server exception first), and that agents must not try to bypass it. Outside a sandbox nothing changes.

### Send code and baked tools

- Fix [#68](https://github.com/bimwright/rvt-mcp/issues/68): `revit_send_code_to_revit` and baked-tool compiles failed with `Could not load file or assembly 'Microsoft.CodeAnalysis, Version=4.13.0.0'` when another add-in, such as pyRevit 7, had already loaded an older Roslyn. In Revit 2025–2027 the add-in now compiles in its own .NET load context with the Roslyn it ships. Revit 2022–2024 still compile as before.
- A compiler that cannot be loaded is reported as `SCRIPT_COMPILER_UNAVAILABLE`, naming the other add-in folder that loaded `Microsoft.CodeAnalysis` by its last three folders, for example `pyRevit-Master/bin/netcore`, without the drive or user name. Before this fix it was reported as `SCRIPT_INPUT_INVALID`, which suggested the script was wrong.
- The pyRevit loader is exempt from the third-party MCP check, as Autodesk's MCP already is. pyRevit's own MCP server (`pyrevit mcp`) is a separate process, and the two gateways can run side by side.

## v2.5.1 — 2026-11-23

This release was developed as 3.0.1 and ships as 2.5.1, the shared release number of the four bimwright gateways (rvt-mcp, dwg-mcp, nwd-mcp, ipt-mcp). The number does not mark breaking changes; the entries below list what changed since v1.2.2.

- Catalog counts: `--toolsets all` **257**, adaptive bake **260**, and bare defaults **63**.

### Controlled failures and Issues

Install the 2.5.1 gateway and add-ins together. TaskDialog declarations require the matching gateway and add-in protocol, and expire even if you switch away from a document and back. If the document changes before a queued command starts, Revit rejects the command before it runs.

- Advance TaskDialog answers: `revit_set_dialog_answers` validates exact permitted pairs, scopes declarations to the next write or gateway session (a target or active-document change drops them and reports `_dialogAnswers` once), requires `dialog_answers_v2`, and records authorization/native outcome in Issues. User choices retain priority; denied pairs and native failure guards remain enforced.
- Open an issue for the user: `revit_show_issue` opens History → Issues in Revit on one recorded incident, with all states shown, its model and incident selected and an optional suggested action highlighted. It records nothing; the user still reviews, ticks the review box and clicks the action.
- History → Issues opens on **All states** every time, so models whose only incidents are observed (user-answered dialogs) stay listed.
- When a user rule or grant answers a dialog the agent had declared, `_failure.groups[]` now says so with `agentDeclarationNotUsed`, and the `nextStep` for a rule-answered dialog no longer talks about warnings.
- **Windows without a Revit dialog event** (an add-in's MessageBox, a file dialog): a read-only background probe in the add-in now notices a window that blocks Revit and waits for the user. During an MCP call the pending receipt says `REVIT_OPERATION_REQUIRES_USER` after about 2 seconds with `_operation.dialog.kind=window` (title, text and button labels), instead of waiting for the timeout; `revit_get_operation_status` reports the same window while it is open, and the final `_failure.groups[]` lists it with `answeredBy=user` (a window whose model is not certain goes to `_operation.windowDialogsWithoutModel` instead; past 20 per operation, `omittedWindowDialogs` counts the rest). A window left open outside MCP refuses new calls at once with `REVIT_BUSY` and `_operation.window` (its title only), queued calls return `REVIT_REQUEST_NOT_STARTED` at once, and `revit_health` reports `waiting_for_user`. The probe never clicks or closes anything; `BIMWRIGHT_RVT_WINDOW_PROBE=0` turns it off. See [controlled failures](docs/controlled-failures.md#windows-without-a-revit-dialog-event).
- Advance dialog answers and the window probe are part of [#16](https://github.com/bimwright/rvt-mcp/issues/16) (Revit dialogs that hold up MCP calls), from [#39](https://github.com/bimwright/rvt-mcp/pull/39).
- Issues → Reset keeps the newest five ledger backups in `failures\backups\`: after a reset, older `ledger-<date>-<time>.db` backups and their `.pending` folders are deleted. Other files in that folder are never touched, and `BIMWRIGHT_KEEP_ALL_LOGS=1` keeps every backup.

### Capture output folders

- `revit_capture_view_image` can write into folders you allow beside `%TEMP%` and the captures folder: list them in `captureRoots` in `rvtmcp.config.json` (an array, or one string separated by `;`) or in `BIMWRIGHT_CAPTURE_ROOTS` in the Revit process environment. Only absolute local folders count; nothing is added by default.
- The captures folder is now bounded: after a capture is saved there, captures with a generated name (`capture-<date>-<time>-<id>…`) older than 30 days are deleted, then the oldest until the rest fits 200 MB. A file you named yourself, a subfolder, `%TEMP%` and your `captureRoots` folders are never cleaned. `BIMWRIGHT_KEEP_ALL_LOGS=1` keeps every capture.
- `revit_capture_view_image` accepts an `output_path` in the user's own `%TEMP%` folder. Revit runs with `TEMP` set to a per-session subfolder, so such a path was refused although the message named `%TEMP%`.
- A refused `output_path` returns the allowed folders as `allowed_roots` (the paths in the error text are masked) and the next step: omit `output_path` and copy the saved file, or ask the user to allow the folder.

### Toast

Update the gateway and add-ins together to see the agent name; an older gateway leaves it out.

- A card that slides to another corner now always stops in its place. When the last frames of the slide were not drawn (for example while Revit was busy), the card stayed where the last drawn frame left it until the next update moved it.
- The card title names the agent of the latest call from its MCP client name: `rvt-mcp 2027 · Claude` (Claude, Codex, Cline, Cursor, Windsurf, Antigravity, Gemini, Copilot, VS Code; any other client shows its own name, cleaned and capped at 20 characters). The gateway sends the name with each call; it is display text only.
- The Revit process ID (`· PID 30476`) fades in when you point at the card and fades out when you leave, with or without branding. It no longer shows all the time.
- **Pause for today**: a button at the foot of the expanded card, and a switch in Settings → Toast, hide every card (errors included) in every Revit on this computer until local midnight. Pressed on the card, the card stays open and the button turns into **Resume**, so a mis-click is undone at once. The choice is saved as the local date in `toastSnoozedDate`. Turn the switch off, or press the ribbon **Toast** button, to show cards again now; turning toasts on from the ribbon or Settings also ends the pause. While paused, `revit_report_task_result` reports `toast: "disabled"`.

### Build/deployment dependencies

- Move the standalone MCP server and its unit tests to .NET 10; require SDK 10.0.404 or a later patch in the same feature band. Revit 2022–2024 plugins retain .NET Framework 4.8.
- Update ModelContextProtocol and AspNetCore 1.1.0 → 1.4.2, Microsoft.Data.Sqlite 8.0.11 → 8.0.34, native SQLite package 2.1.13 → 2.1.14 (SQLite 3.54.0), Roslyn 4.8.0 → 4.13.0, System.Drawing.Common 8.0.0 → 8.0.34, xUnit 2.9.0 → 2.9.3, and Test.Sdk 17.10.0 → 17.14.2. Hosting and Windows principal APIs now come from the .NET 10 framework instead of redundant package references.
- Retain Newtonsoft.Json 13.0.3 and the existing Revit API references; Roslyn remains below 4.14 for the .NET 8 plugin dependency layout.
- The server-only NuGet tool package `RvtMcp.Server` targets .NET 10, so `dotnet tool install` needs the .NET 10 runtime. The Setup ZIP still bundles a self-contained server.

### Document lifecycle

- Add `revit_get_document_state` to `meta` and the opt-in `documents` toolset with `revit_save_document`, `revit_save_checkpoint` and `revit_manage_checkpoints`. State reads exclude loaded links and report an unavailable or busy document index without losing other document results.
- Save checks mode, external file changes and format-upgrade consent. Local models and families use a per-user record of a minimum 20-backup limit; workshared local save does not sync central. Checkpoints are verified copies; pruning requires an approved dry-run hash, and restore creates a separate file. A checkpoint failure can follow a successful save. Save, checkpoint and checkpoint management take `timeout_seconds` (1–900, default 600). See [document lifecycle](docs/document-lifecycle.md).
- A `.rte` opened for editing is a `template` and is never saved in place. An unsaved document or a template is saved once with `revit_save_document(save_as_path)` to a new local `.rvt` the user names, which starts a project from a template; an existing file is never overwritten. Path rules and the template guard come from `revit_save_model` in [#29](https://github.com/bimwright/rvt-mcp/pull/29); thanks [@gbwzzy218](https://github.com/gbwzzy218).
- `revit_open_model`:
  - Expands environment variables such as `%USERPROFILE%` in the Revit.ini `ProjectPath`.
  - Stops when `ProjectPath` is empty or is still not a full folder path, and names File > Options > File Locations > *Default path for user files*.
  - Refuses a workshared model saved in an older Revit before any local copy is created (`WORKSHARED_UPGRADE_NEEDS_USER`).
- The native open/save guard identifies a central by its stored central path rather than the header flag. Opening a newly created local and saving it the first time no longer need a grant; opening or saving a central still does.
- `FILE_CHANGED_ON_DISK` can follow Reload Latest in Revit's UI on a workshared local, which advances the save count in memory but not on disk. The [document lifecycle](docs/document-lifecycle.md) guide says what to do: ask the user to review the local and save it in Revit (not Synchronize with Central), read `revit_get_document_state` again, then retry. Without a known UI Reload, check for an external file replacement first; the file is never overwritten to clear the error.

### Wall top constraints

- **`revit_set_wall_top`** in `modify`: attaches walls' top constraint to a level with an optional offset, checking every wall first so a top at or below a wall's base changes nothing. From [#29](https://github.com/bimwright/rvt-mcp/pull/29); thanks [@gbwzzy218](https://github.com/gbwzzy218).

### View style, orientation and camera views

- **`revit_set_view_style`, `revit_set_view_orientation` and `revit_create_camera_view`** in `view`: set display style and detail level, aim a 3D view from eye and target points, and create or re-aim perspective camera views, so an agent can frame and capture its own result with `revit_capture_view_image`. From [#28](https://github.com/bimwright/rvt-mcp/pull/28); thanks [@gbwzzy218](https://github.com/gbwzzy218).
- Named 3D views and cameras save the new orientation, which Revit Undo restores. The default 3D view (`{3D}`, or `{3D - user}` when workshared) is a viewing view: only its temporary camera moves, nothing is saved, and the result reports `orientation_saved: false`. A failed call leaves the camera where it was. New cameras turn off Far Clip Active and report `far_clip_active`.
- `revit_set_view_orientation` without `fit` turns off the crop box only on the default 3D view. A named view keeps its crop box, since it may be placed on a sheet, unless `fit=true`; `fit=false` changes neither crop nor zoom.
- The `revit_set_view_orientation` description tells the agent to pass the returned `view.view_id` to `revit_capture_view_image`, which otherwise exports the active view.

### Mesh import

- **`revit_create_mesh_shapes`** in `geometry`: builds DirectShape elements with materials from a local JSON mesh file (vertices in mm, triangle or quad faces), for freeform massing without arbitrary code. One transaction per file; closed, consistently wound meshes are built as solids, and other meshes as open shells that fall back to mesh geometry when Revit cannot make a solid. Existing materials are reused unchanged unless `update_materials=true`; each call is capped at 64 MB and 500,000 faces, and network paths are refused. It is opt-in with the `geometry` toolset, which installed setups enable through `all`. From [#30](https://github.com/bimwright/rvt-mcp/pull/30) for [#26](https://github.com/bimwright/rvt-mcp/issues/26); thanks [@gbwzzy218](https://github.com/gbwzzy218).

### Move and rotate

- Add typed `revit_move_elements` and `revit_rotate_elements` commands with explicit model-space units, atomic selection validation, placement checks and native Undo. Rotation has no default pivot: pass one explicit pivot for the whole selection, or `pivot_mode="each_location"` to turn each element in place about its insertion point or location-line midpoint. See [usage and verification](docs/placement-and-mep-contracts.md#moving-and-rotating-existing-elements-unreleased). From [#27](https://github.com/bimwright/rvt-mcp/pull/27); thanks [@kiselas](https://github.com/kiselas).
- Rooms and model groups move and rotate too. Their location point has no readable rotation, so only their position is checked and `rotation_degrees` is `null`. `pivot_z_mm` is optional and defaults to 0, since it does not change a turn about a vertical axis; without `pivot_x_mm` or `pivot_y_mm` the error names both choices (one pivot, or `pivot_mode="each_location"`). When Revit holds back a transform, the error names the element, and all changes are rolled back.

### Send code and baked tools

- `revit_send_code_to_revit` compile errors carry a `hint` computed from the Revit API the script was compiled against (in the error text and in `diagnostics[].hint`):
  - A missing member (`CS1061`, `CS0117`) names where it really is: a subtype to check and cast to, a property that leads to it (`x.Application.FamilyTemplatePath`), the types that have it, or that no API type has it. The closest members of the type follow.
  - A wrong call (`CS1503`, `CS1501`, `CS7036`, `CS1620`, `CS1615`, `CS1729`) shows the real signatures, the overload that accepts the named argument first. A type with no public constructor lists its static factories (`Plane.Create…`).
  - An unknown type or name (`CS0246`, `CS0103`) names the `using` to add: a Revit namespace, or the namespace of another referenced assembly (`Regex` → `System.Text.RegularExpressions`).
  - A hint is given once per compile. The first one builds a name index of the loaded Revit API (about 0.3 s, 4 MB, once per Revit session).
- New read-only tool `revit_describe_api` (in `meta`; also with `--read-only` and `--disable-send-code`) lists one Revit API type as loaded in the running Revit: constructors and static factories, properties with get/set, methods with parameter types, operators, enum values, obsolete marks with their replacement text, base types and direct subtypes. Inherited members are grouped by the API type that declares them; `member` narrows the list, which is capped at 200 lines. It reads no document. The add-in advertises `describe_api_v1`; with an older add-in the gateway refuses the call with `CAPABILITY_REQUIRED` before sending it.
- `revit_send_code_to_revit` accepts more of the script shapes agents write:
  - A body that declares its own `app`, `uidoc` or `doc` at the top level keeps its own; the generated one of that name is left out instead of failing with `CS0128` / `CS0136`.
  - A full `McpDynamicScript` source without any `using` gets the default imports. A source with its own usings is compiled as written.
  - A body that closes `Run` itself and leaves its last helper type or method open is repaired before compiling: the stray `}` is dropped in place (line and column numbers stay yours) and the missing one is added at the end. The response says so in `script_repair`. Only that exact shape is repaired; any other stray `}` (`CS1022`) is refused with a hint on the expected shape.
- A DLL loaded in Revit whose metadata the C# compiler cannot read (for example a protected assembly from another add-in) no longer makes every `revit_send_code_to_revit` and baked-tool compile fail with `CS0009`. The file is left out of the compile references and written to the diagnostic log. Send-code results then include `skipped_references` (`name`, `reason`), and compile errors list the skipped names. Fixes [#38](https://github.com/bimwright/rvt-mcp/issues/38).

### Server memory

- The MCP server runs Workstation GC instead of the Server GC that `Sdk.Web` turns on, matching the other bimwright gateways. Each MCP client starts its own server, and Server GC kept one heap and GC thread per core. On a 20-core machine, an idle server drops from about 160 MB to about 70 MB private memory and from about 40 to 21 threads; after a burst of large `revit_send_code_to_revit` results it keeps about 135 MB instead of about 750 MB. Call latency and CPU time are unchanged. Set `DOTNET_gcServer=1` to bring back Server GC. From [#36](https://github.com/bimwright/rvt-mcp/pull/36); thanks [@PhanCongVuDuc](https://github.com/PhanCongVuDuc).

### Logs

- Local logs rotate once per day instead of on every write. Daily rotation compared the log's creation time, which Windows gives back to a file re-created right after a rename, so each call left a one-line archive and every later write scanned them all; tens of thousands of archives made a large `revit_send_code_to_revit` call take about 10 s. Rotation now uses the last write time, and log maintenance reads file sizes and times in one directory pass. Archives already created are removed by the existing 30-day retention.
- `BIMWRIGHT_KEEP_ALL_LOGS=1` (also `true`, `yes` or `on`) keeps every record. Set it in the gateway's and the Revit process's environment; each reads its own. Automatic deletion of call logs, daily journals, send-code journals, usage and bake audit records, diagnostics, agent reports, generated captures and Issues → Reset backups beyond the newest five is skipped. Files still rotate to timestamped archives, the diagnostic log rolls to a timestamped archive instead of overwriting its one backup, and nothing is trimmed. It turns no log on and changes neither what is recorded nor the send-code body TTL. Keeping the send-code journal past its 7-day purge after disabling is the one deliberate exception to that journal's time limit. Spill files, checkpoints, discovery files and explicit deletions are unchanged; unset, retention is unchanged.

### Agent reports

- **`revit_show_report`** in `meta`: opens the Reports window on one saved report by its `report_id`, as a click on the report toast does, so the agent can show a report the user asks for instead of describing where to click. It does not change the model and stays available with `--read-only`. A deleted or expired report returns `REPORT_NOT_FOUND`. See [agent reports](docs/agent-reports.md#opening-a-report).

### Tags, dimensions and sheets

- `revit_tag_all_walls` skips walls that already have a tag, as its description said; a second call no longer tags every wall again. Wall tags and multi-category tags count, so a keynote or material tag does not hide a wall. Existing tags are read as the elements the view owns: on a large plan the view-scoped read missed about half of them, and a second call tagged 42 walls again. A tag hidden in the view still counts as a tag. It returns the new tag ids, `alreadyTagged`, walls without a location curve under `skippedNoLocationCurve`, and walls that could not be tagged by id with `failedCount`. When no wall can be tagged the call fails and changes nothing. Fixes [#40](https://github.com/bimwright/rvt-mcp/issues/40).
- The tag tools read existing tags the same way, with room tags collected by category. `revit_find_untagged_elements` no longer reports tagged rooms as untagged, and `revit_tag_all_rooms` and `revit_tag_all_areas` read existing tags the same way. A scan of existing or visible elements that cannot finish is now an error, instead of answering as if the view had no tags or the element were hidden; a tag's hosts are used only after a complete read. Fixes [#41](https://github.com/bimwright/rvt-mcp/issues/41).
- `revit_tag_elements`, `revit_tag_all_by_category`, `revit_tag_all_walls`, `revit_find_untagged_elements` and `revit_tag_structural_framing` refuse a sheet and name the views placed on it that can hold tags (not renderings, legends or drafting views) with their ids; `revit_tag_all_walls`, which works on the active view, says to activate one of them with `revit_activate_view`. Text notes on sheets are unchanged. Fixes [#42](https://github.com/bimwright/rvt-mcp/issues/42).
- `revit_create_dimensions` describes its references (`mode`, `element_id`, and `stable_reference` for `explicit_reference_stable`) with an example. When no dimension is created (fewer than two references resolve, no line can be inferred, or Revit refuses the line) it fails with `created: false` and `failed_references` in the data, instead of returning success. Parameter validation checks each reference's required fields and `mode`, and its hint lists the allowed values instead of pointing to an Example section. Fixes [#43](https://github.com/bimwright/rvt-mcp/issues/43).
- `revit_create_dimensions` with `mode: wall_centerline` works: the reference now comes from the wall's location line in its geometry (the line set by the wall's Location Line, which may be a face), and only a referenced line within 1 mm of the location line is used; otherwise that reference fails. Before, it failed for every wall. Without `line`, parallel references in a plan view are dimensioned across, perpendicular to them; the old inference from bounding-box centres was refused by Revit for walls of different heights, so in a plan view it now keeps the line at one elevation, while sections and elevations keep a vertical dimension. Curved walls are refused per reference.
- `revit_batch_execute` rolls back when a tag or dimension step partly fails: `revit_tag_elements`, `revit_tag_all_by_category`, `revit_tag_all_rooms`, `revit_tag_all_areas` and `revit_create_dimensions` now report `failedCount`. A failed step keeps its data in the batch result, for example `failed_references`. Fixes [#45](https://github.com/bimwright/rvt-mcp/issues/45).
- `revit_create_line_based_element` refuses a `typeId` that is not a wall type, instead of creating the wall with the default type; wall is its only `elementType`. `revit_get_available_family_types` no longer suggests system categories such as Walls or Pipes, and tool descriptions that pointed to other tools now use their `revit_` names. `revit_list_family_types_in_family` takes the `system:<typeId>` id `revit_list_loaded_families` returns and lists the id of every type in that system family, including wall types with no instance. Fixes [#44](https://github.com/bimwright/rvt-mcp/issues/44).
- `revit_ai_element_filter` without a parameter filter reads only `limit` elements and counts the category natively. With a filter it still tests every element so `totalFound` stays exact; the description says so. Fixes [#46](https://github.com/bimwright/rvt-mcp/issues/46).
- `revit_place_view_on_sheet` takes optional `xMm`/`yMm` (both or neither) in sheet paper millimetres, like `revit_place_schedule_on_sheet`. Without them the viewport stays at the fixed default point (304.8, 228.6) mm as before; `revit_align_viewports` with `center_on_sheet` centres it on the title block afterwards. The response returns the placed `center` {`u`, `v`} in mm and `placement` (`requested` or `default_point`). Fixes [#47](https://github.com/bimwright/rvt-mcp/issues/47).
- Parameter validation in every tool also checks objects inside an array parameter, one level deep: required fields, property types and allowed values. The hint describes what the schema allows for the failing field instead of pointing to the description's Example section, and the gateway now passes the add-in's `Suggestion:` and `Hint:` lines on in the error text; before, only the error line reached the agent.
- The tool summaries in Settings now match the changed descriptions of the nine tools these fixes touched (for example `revit_create_dimensions`, which Settings still showed as an array of element-reference objects), in every UI language.

### Rooms and areas

- `revit_list_areas` reports each area's `area_scheme` and filters by `area_scheme_name` again. Areas are model elements with no owner view, so the scheme read from the owner view was null for every area and the scheme filter matched nothing; the scheme now comes from the area itself, with the owner view as a fallback. Fixes [#55](https://github.com/bimwright/rvt-mcp/issues/55); from [#56](https://github.com/bimwright/rvt-mcp/pull/56), thanks [@tal-sm](https://github.com/tal-sm).

## v1.2.2 — 2026-11-02

Release assets include the Setup ZIP, optional Claude Desktop MCPB and server-only NuGet package, each with a SHA-256 sidecar. NuGet.org and MCP Registry publication are separate.

### Agent reports

- Keep capture selection atomic during checkpoint read failures, including saved call ownership, sequence and reference limits; return local Report History errors as tool error text.
- Include the owning Revit process PID in every toast title, including cards shown before instance metadata is available and with branding hidden.
- Add exact capture/client isolation and `revit_get_report_history` for record reasons and before/after, a live Reports caption, original Reports/Settings ribbon stack, Copy feedback, reduced motion and per-mode reading bookmarks.
- Add `revit_report_task_result` for validated, replaceable agent reports without changing the model. Catalog: `--toolsets all` **242**, adaptive bake **245**, bare defaults **55**.
- Add a **Reports** ribbon button and window (Wide and Compact modes, adjustable text size). It lists each report with the changes rvt-mcp recorded. Links select elements or open views without transactions or Revit dialogs, and the report toast opens the report. Reports are kept for 30 days (`reportRetentionDays`). See [docs/agent-reports.md](docs/agent-reports.md).

### Script inputs and helper modules

- Add JSON inputs, reusable helper modules, compile-only validation and opt-in `McpTaskResult` task outcomes to send-code. Enhanced requests require `send_code_v2` on the selected gateway/add-in pair; default calls retain the legacy wire format.
- Expose save/list/delete module tools with compile-before-save, revision conflict checks, source privacy and read-only filtering. The final v1.2.2 catalog counts are listed above under Agent reports.
- Show localized compile/script/native-outcome labels in History/toast. Enhanced History records require fresh inputs through MCP instead of replaying cached data or module snapshots.
- Body scripts also import the discipline namespaces `Autodesk.Revit.DB.Architecture`, `.Electrical`, `.Mechanical`, `.Plumbing` and `.Structure`, so `Stairs`, `Room`, `CableTray`, `Duct`, `Pipe`, `StructuralType` and similar types compile without a `using`. On Revit 2022–2027 no public type in these namespaces shares a name with another default import or with each other. Complete compilation units keep their own imports.

### Target binding (#19)

- Once a session has a binding, `auto`/year selectors no longer move it to another instance, including after the previous instance exited or stopped its listener. Select the new instance with `pid:`/`id:`; leaving a live confirmed instance still requires `rebind=true`. The first selection in a new session still accepts `auto`/year when exactly one instance matches.
- Same-process re-selection keeps the confirmed document, including through `verify=false`. Confirming a different document (another project, Edit Family) requires `expectedDocumentId` or `rebind=true`.
- `TARGET_CHANGED`, `TARGET_LOST`, `TARGET_REBIND_REQUIRED` and `TARGET_UNCONFIRMED` name the exact `pid:<n>` or pending document to confirm. `revit_get_current_target` reports `expected_document_id`, and `DOCUMENT_CHANGED` from verification names the active and expected documents.
- Server instructions tell subagents not to switch targets.

### Packaging and test reliability

- Verify the Setup gateway against the current 55-tool default catalog and 242-tool full catalog.
- Crash-recovery tests register and await the actual SQLite writer process before reading the recovered database or deleting the fixture; rollback assertions remain unchanged.

## v1.2.1 — 2026-10-20

### Critical fixes in History → Issues

- Historical incidents, uncertain outcomes and stale pending captures no longer lock later MCP writes or reject an identical request. Issues remain available for review; a currently running operation, a current storage failure, native dialogs and current transaction failures retain their own checks.
- Rework, Abandon, Accept once, Add rule and Allow native action no longer require the issue's model to be the active project. Decisions remain bound to the selected incident's model/year/revision; incomplete captures, review acknowledgments, grant expiry and execution-time matching are still enforced.
- Closing a document no longer hashes its invalid native wrapper while cleaning failure-state caches. Dead entries are pruned before document lookup, preserving identity across equivalent live wrappers and preventing later family operations/target verification from failing because an earlier document closed.
- Internal capture failures report their stage, exception type and bounded description in the incident and `_failure.captureErrors`, with a stack trace in the local log. A zero-message capture failure is no longer presented only as an empty warning list.
- A synchronous send-code script can explicitly discard a modified document it opened/created during that call with `Close(false)`, including cleanup after a failed transaction. Existing documents and `Close(true)` retain native checks. Null-conditional source keeps its original syntax and short-circuit behavior rather than being detached by the rewriter. See [supported calls and limits](docs/send-code.md#discarding-documents-opened-by-a-script).
- Reset backs up the ledger and pending records before clearing them, including malformed or unfinished captures. Confirmation requires acknowledgment that all agents have finished; cancellation leaves records unchanged.
- Rebar creation on Revit 2026 uses the supported `BarTerminationsData` overload, preserving its intended termination orientations.

### Issues model picker

- Search is integrated into the Model combobox, retaining accent-insensitive approximate name matching, state-specific counts, Revit year and Project/Family/Unknown labels.
- Mouse and keyboard share one preview highlight; Enter commits, Escape cancels, and opening callbacks cannot reset rapid navigation. The row template uses the actual dependency property so the highlight is visibly painted.
- Open-model emphasis updates with the native context and matches the Revit year. The active-model dot has been removed.
- Project/Family labels follow the UI language, including live language changes without changing the selected review.

### Warning policy and Settings

- Add opt-in `accept-and-log` in **Settings → General → Safety → Warning policy**, JSON `warningPolicy`, `BIMWRIGHT_WARNING_POLICY` and `--warning-policy`. The default stays `rollback`. Only complete warnings can be accepted, after durable recording; Error, corruption, incomplete capture and current storage failures still require rollback.
- Snapshot the resolved policy per call and record `accepted_by_policy` with policy metadata in the ledger and receipts. Settings uses Apply/Discard and affects the next call without retrying earlier operations; explicit client CLI/environment choices override the host default.
- Settings displays ASCII hyphens instead of long dash variants. Journal retention offers exactly **1h, 4h, 8h, 12h, 24h, 2d, 7d, 14d**; the backend maximum increases to 14d while the default remains 4h.

### History input text

- Code and SQL input views wrap through WPF layout without inserting invisible characters into copied text.
- Rename Activity to **Activities**; share an italic placeholder style between Activities search and the Issues reason field. Issues Copy/Expand use compact, accessible icon buttons. Model picker and search widths remain fixed while opening, filtering or showing long model names.

### Validation

Release preparation is local. The [1.2.1 source validation summary](docs/testing/2026-10-20-v1.2.1-validation.md) separates offline regressions, scoped native policy checks on Revit 2026 and remaining coverage. Builds and development-runtime checks do not certify final packages or every supported year. The previously reported family-load/recovery-dialog crash is not claimed fixed.

## Release asset maintenance — 2026-10-16

The [existing GitHub Release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.1.0) now has six uploaded assets: Setup ZIP, Claude Desktop MCPB and server-only NuGet package, each with its own `.sha256` file. GitHub also displays its two source archives. The package bytes, hashes, versions and download URLs are unchanged; this maintenance did not publish a new product build.

- Move verification evidence, the original release manifest and MCP Registry metadata into collapsible sections of the release description. The manifest retains its original packaging checkpoint and file inventory.
- Remove the duplicate release-notes attachment, standalone metadata/evidence attachments, their checksum sidecars and redundant `SHA256SUMS.txt`. Keep the three package checksum sidecars used by installation guidance.
- Remove the standalone doctor download after retaining a verified maintainer backup. The existing v1.1.0 Setup does not contain that script; bundling diagnostics into Setup remains a separate packaging change for a later release.

## v1.2.0 — 2026-10-19

### Fixed

- History → Issues decisions accept an optional reason, recording `No reason provided` when it is blank. The reason field has a localized placeholder; model-review and acceptance requirements are unchanged.
- gbXML export on Revit 2026/2027 uses the required transaction and rolls it back after export, preserving the model; Revit-reported export failure is returned explicitly.
- DGN export accepts an optional absolute `seedFile` path and reports failure when Revit rejects export or no new/updated DGN files are detected.
- View-template deletion retains the template name before deletion, avoiding an error while building the successful deletion response.
- Empty-tag cleanup finds tags owned by the requested view, including hidden/cropped tags, and retains their IDs safely in deletion results.
- Base-point updates report actual coordinates and per-field application results. Partially applied requests return failure while preserving committed effects and readback in operation status.
- Automatic room creation calculates topology inside a transaction, rolls back previews, and reads reported area/location after commit.
- Send-code on Revit Home works after explicit process selection when no document is active; execution-time checks still reject an unconfirmed or changed document.
- Operation receipts remain incomplete while execution is unfinished and report active-document changes separately from model mutations, including status and delayed summaries.
- Shared-parameter `string`/`text` definitions use Revit's native Text spec; binding listings resolve shared GUIDs and parameter-element identities correctly. Tagging returns the final tag-head position after applying the requested tag type.
- First writes and target verification against an older add-in report `PAIRING_REQUIRED` before asking for document confirmation. Both pairing directions explain matching Setup versions and the required Revit/client restart; no mutation is sent. An open-model verification problem remains separate from a version mismatch.
- Legacy diagnostic cleanup retries transient lock/I/O failures up to three times in the background, without repeating completed items. Bounded summaries report pending, skipped or exhausted work; oversized legacy logs retain a 64 KiB tail.
- Rejected tool calls retain complete, bounded key-only argument diagnostics in the journal, including send-code rejections and long key lists. Valid send-code calls continue to store only the code hash and length.
- Category tagging uses the native room-tag API for Rooms and skips existing room tags. A fully failed tagging call reports failure; dry runs report zero created tags and a separate proposed count. Schedule-field update inputs include JSON examples.
- Operation status retains bounded user-handled dialog reports from the sending gateway session even when the operation also has a durable ledger record.
- Failure receipts identify the model of captured incidents and the target of `open_model` instead of the previously active model, including a native pre-open guard refusal before the target document exists. Manual warnings aggregate by definition code, retain warnings after duplicate runs, and report bounded scan/omission details with accurate occurrence counts.
- Room tags use the native room-tag API; unsuccessful tagging reports individual errors instead of an empty success. `tag_all_rooms` skips rooms already tagged in the current view. Room openings use the room's phase, and sheet schedule counts exclude title-block revision schedules.
- Schedule Level/reference filters resolve names and element IDs. Sort directions accept `ascending`, `order` and `sortOrder` consistently and reject conflicts. Phase-aware schedule creation uses the active view phase or an explicit `phase`; see [schedule inputs](docs/schedules.md).
- Schedule data returns rendered text with parallel `rowKinds` metadata for header, blank, text and data rows. `create_view` accepts the documented lowercase `floorplan` and `3d` values.
- An add-in that requires document confirmation now answers a gateway that predates it with `PAIRING_REQUIRED` and asks for a server update, instead of `DOCUMENT_UNCONFIRMED`, which pointed to a `revit_switch_target` verification that gateway cannot complete. Gateways send `document_protocol` with each request.
- `send_code` group rollback removes reverted transactions from the observed commits when Revit's transaction names can be matched, avoiding a false `committed` result for that case. An assimilated inner group whose names cannot be matched remains a limitation: the final receipt can still report `partial`, `mutationApplied: true` and incomplete observation, blocking further writes even when the model is unchanged.
- A failed target switch restores the binding captured under the connection lock, preserving a concurrent successful switch instead of rolling back to an earlier snapshot.

### Changed

- Spill retention runs on gateway startup in the background and every five minutes while the gateway is running, even when no new spill is produced. Cleanup keeps the configured age limit, refuses linked paths, and retries later after transient maintenance failures.
- Read-only registration follows tool annotations without session-navigation exceptions: `revit_switch_target` remains non-read-only and is omitted/blocked under `--read-only`. Select `--target pid:<n>` at startup and restart the gateway to change the read-only binding.
- **Tool descriptions and instructions.** Core tool descriptions are shorter while retaining pre-call safety guidance. The send-code description includes both supported C# entry forms, available imports and operation-status guidance. Full-mode instructions no longer require loading the change prompt before every model change; the prompt remains available.
- **Tool arguments are checked before a tool runs.** A call missing a required parameter now returns `INVALID_ARGUMENT` instead of the SDK's generic `An error occurred invoking '<tool>'.`, and the tool does not run. The error names the missing parameters, the keys received and the expected parameters, with `did_you_mean` for near-misses such as `Elevation` or `element_id`. Keys that are not parameters of the tool are no longer dropped silently: the call still runs, and the result lists them under the new `_ignored_arguments` field. A rejected call is journaled with key names only, never values. A value that cannot be converted (for example `"elevation": "abc"`) still returns the generic SDK error, with the cause in the server's stderr.
- **Verified write targets and documents.** Model writes require an explicitly selected target and confirmed active document. `revit_switch_target(verify=true)` confirms the document; a changed document requires verification again.
- **Bounded diagnostics and transport lifecycle.** Diagnostic logs use bounded background writes, rotation and repeat summaries; legacy logs are compacted. TCP/named-pipe Stop/Start, authentication, pending responses and idle connection cleanup no longer leave the previous listener or connection active.
- **MCP startup preference and coexistence.** Manual On/Off persists across Revit sessions. Detection of another third-party MCP add-in suppresses automatic startup, and manual enable shows a localized warning. The recognized Autodesk MCP registration is exempt from that detection.
- **Warnings during MCP edits now default to rollback.** The shared helper and native failure event capture the reason before changing failure state. A matching decision or model-specific rule saved in Revit's Issues UI is required to accept supported warnings; Error, Corruption and incomplete capture are not accepted by warning rules. Batch policy stops override `continueOnError=true`. Calls with earlier committed transactions can report partial or unknown outcomes instead of promising whole-call rollback.
- **Unresolved model issues block further MCP writes.** Local failure records and model gates are independent of call logs and change-history recording, and saved-model state is retained across reconnects/restarts. Rules start empty and are not automatically inherited by copied/Save As models. Storage failures retain uncertainty and do not claim a durable record when none could be written.
- **History window layout.** Activity and Issues use side-by-side list and detail panels with eased scrolling (about three rows per wheel notch). Issues lists the newest incidents first (up to 500, with a status note when older ones are left out) and shows each warning as a card with its own copy button; the record facts, decision and rules sit beside the list.
- **Connection checks use `revit_health`.** Server instructions now name a user's connection check, not only session start, as the moment to select a target and call `revit_health`.
- **Pending execution is separate from caller timeout.** Matching gateway/add-in capability negotiation is required before non-read dispatch. Native dialogs remain with the user unless an exact supported dialog rule applies; busy-host responses direct the agent to local queries. Do not retry unchanged after timeout, pending, interrupted or unknown outcomes. Dirty-document close remains manual when the native event cannot distinguish saving from discarding.

### Added

- **Prompt request diagnostics.** Bounded diagnostics record each `prompts/get` request's prompt name, UTC time and session, including failed lookups, without recording prompt argument text.
- `revit_health` provides offline-by-default startup diagnostics with loaded gateway/add-in identities, semantic-version and revision alignment, optional bounded stable-release checks, and state-gated update guidance. It replies from the authenticated listener while Revit is modal; document fields are explicitly dated UI snapshots. The MCP handshake retains the build revision and the health catalog entry carries runtime metadata for client-side reconnect verification.

- **History → Issues** for reviewing local incidents, Rework, Abandon, constrained Accept once, model rules/revocation and supported one-use native-operation grants. Decisions are recorded in Revit with an optional reason; no MCP approval or rule-mutation tool is exposed. Closing an issue never automatically retries, saves, discards or undoes earlier commits.
- **`revit_get_failure_records` and `revit_get_operation_status`** in `meta`: bounded read-only local queries that work while Revit is modal and with send-code/history disabled. They use issued identifiers, preserve missing/incomplete evidence, and do not create a missing ledger. Development source counts: `--toolsets all` **237**, adaptive bake **240**, and bare defaults **50**.
- **Structured `_failure` and `_operation` receipts**, with incident/operation IDs, actual outcome, persistence, model gate and observation coverage. Arbitrary code and custom preprocessors retain explicit coverage limits. See [controlled failures](docs/controlled-failures.md) for the behavior change, UI workflow and API limitations.
- **Revit dialog information for the agent.** While an MCP call waits on a Revit dialog, the pending receipt carries `_operation.dialog` (code, kind, live text, title and buttons), and calls refused with `REVIT_BUSY` carry `_operation.blockedBy`. Final receipts say whether a rule, agent, user or a mixture (`mixed`) closed each dialog, `revit_get_operation_status` keeps the command's bounded result, and the next response carries a finished pending operation once as `_previousOperation`. Dialogs and failures the user handles outside MCP are unchanged in Revit and reported once to the next MCP call on that model as `_userDialogs`; they create no incident or gate. `revit_open_model` adds `upgraded_from`.
- **Waiting for an operation.** `revit_get_operation_status` takes `waitSeconds` (0–90): it waits on the server, without holding Revit, until an unfinished operation finishes, and otherwise returns with `stillWaiting`. A read that returned a pending receipt now has a status from the gateway session, since reads have no ledger record. A call that times out without a reported dialog returns `REVIT_OPERATION_TIMED_OUT` instead of `REVIT_OPERATION_REQUIRES_USER`; `REVIT_REQUEST_NOT_STARTED` says Revit was busy and nothing ran. Tools that send their own call to Revit (history tools, bake acceptance, target switch) pass on its `_userDialogs`. `_previousOperation` reaches the next structured response of any tool, including tools that do not call Revit.
- **`revit_lookup_message`** in `meta`: explains a dialog code or failure GUID from the catalogue of the bound Revit year without dispatching Revit, so it works while a dialog is open. The add-in builds the catalogue at run time from the Revit installed on the machine and caches it under `%LOCALAPPDATA%\Bimwright\rvt-mcp\catalog\`; no Autodesk text is packaged.

### Validation status

The [validation record](docs/testing/2026-10-18-v1.2.0-validation.md) identifies tested sources, affected regressions and retained native evidence. The [v1.2.0 release](https://github.com/bimwright/rvt-mcp/releases/tag/v1.2.0) records the final source, CI run and package checksums. Final-candidate native/client acceptance remains pending, including Revit 2023/2025/2026. Six SDK builds do not establish native behavior on every year. Native Save As/Closing, delayed reminders, provider/storage fault recovery and the remaining acceptance clauses must be evaluated separately. Issue #21 awaits reporter feedback and is not claimed fixed.

The 2026-10-16 health follow-up retained offline/protocol coverage and passed targeted Revit 2027 Home/no-document and open-model/basic-health checks on binaries built before the health commit. Revit 2022/2024 were build-only for that follow-up. Native health during modal dialogs, legacy/mismatched pairing, update guidance and actual-client reconnect/cache verification remain pending; the raw MCP handshake/catalog checks do not close those client gaps. Earlier passing native evidence remains scoped to its recorded build and is not rerun merely for release preparation.

## v1.1.0 - Per-instance Revit target binding

Reported and analysed by [@BenniOST](https://github.com/BenniOST) in [#19](https://github.com/bimwright/rvt-mcp/issues/19): when several Revit instances run at once — including several of the same year — v1.0.1 could silently route commands to a different instance than the one the agent believes it is bound to, or stall for ~70 s behind a busy single-client listener.

### Added

- **Per-instance discovery** — each plugin instance now publishes `revit-<year>-<pid>.json` (schema 3) alongside the legacy `revit-<year>.json`, carrying `target_id`, `process_start_utc`, `host_app`/`host_year`, transport, `auth_token` and capabilities. The server resolves `window_title` live from the process, not from the file. Multiple instances of the same year are independently discoverable and addressable.
- **Explicit instance selectors** — `--target`, `BIMWRIGHT_TARGET` and `revit_switch_target` accept `pid:<n>` and `id:revit-<year>-<pid>` in addition to `auto` and the 4-digit year. `revit_list_available_targets` returns `target_id`, `pid`, `window_title`, `process_start_utc`, `identity_verified` and `source` per instance; `revit_get_current_target` reports the §6.9 binding block (selector, binding state, generation, bound identity, `confirmation_required`, `last_switch`).
- **Structured target errors** — target failures return `{success:false, error:"<CODE>: …", target:{…}}` with codes `NO_TARGET`, `TARGET_UNAVAILABLE`, `TARGET_BUSY`, `TARGET_LOST`, `AMBIGUOUS_TARGET`, `TARGET_CHANGED`, `TARGET_INTERRUPTED` and `INVALID_TARGET_SELECTOR`, each carrying `sent`, `outcome`, candidate list and `recommended_next_tool` so the agent can recover deterministically.
- **Generation-pinned calls** — each tool call pins the binding generation at entry; a mid-call `switch_target` can never slide a command onto the new instance, and pending requests on a closed connection end immediately as `TARGET_INTERRUPTED` instead of waiting out the command timeout.

### Changed

- **No silent fall-through** — after the bound instance dies or is replaced, calls fail with `TARGET_LOST`/`TARGET_CHANGED`/`AMBIGUOUS_TARGET` and `confirmation_required` stays true until an explicit `revit_switch_target` confirms a candidate; they never execute on a different instance. Reconnecting probes the bound pid and reads only that instance's descriptor (no pipe→TCP fallback across instances).
- **Busy detection** — a plugin that accepts the socket but never answers the `set_tool_catalog` handshake reports `TARGET_BUSY` within ~5 s (pipe busy via connect timeout, TCP via handshake timeout) instead of stalling until the command timeout.
- **`revit_switch_target`** — annotation is now `ReadOnly=false` (session navigation, Destructive=false); it remains available under `--read-only` so the agent can always recover the binding.
- **Listener ownership** — each transport owns its discovery publisher and tool-catalog slot, so a late `Stop()` from an old listener can no longer delete the new listener's descriptor or clobber its catalog. `Stop()` is idempotent and closes the held client promptly.
- **Listener back-off** — when a named-pipe listener keeps failing to create its pipe (the "All pipe instances are busy" loop reported in [#19](https://github.com/bimwright/rvt-mcp/issues/19)), retries now back off from 100 ms up to 2 s instead of spinning in a tight log loop.

### Fixed

- **Discovery cleanup on uninstall** — remove both legacy `revit-<year>.json` and per-instance `revit-<year>-<pid>.json` descriptors, including leftovers from older installations in either product data root. Default uninstall still keeps settings, ToolBaker data, logs, captures and unrecognized files; `-WhatIf` changes nothing.
- **NuGet artifact selection and checksums** — pack/hash the exact server version instead of whichever leftover package has the newest timestamp. Write a `.nupkg.sha256` sidecar for release-asset verification; publishing still requires explicit `-Push`.

### Upgrade note

Update **both** the server and the Revit add-ins from the same release. Mixed deployments remain compatible in both directions, with legacy limits: a v1.1.0 server still reads an older plugin's `revit-<year>.json` file, while a v1.0.1 server reads **only** the legacy file published by the newer plugin — it sees at most one instance per year (the last one to publish it, with handover when that instance stops). Discovering every instance of the same year requires the new per-instance discovery files. The legacy shared file may be dropped in v1.2.0.

Behaviour change for single-Revit users: v1.0.1 reconnected silently after Revit was restarted. v1.1.0 returns `TARGET_CHANGED` instead, and waits for one `revit_switch_target` call, because the restarted Revit may have a different model open.

Upgrade in place without uninstalling first. Close Revit and gateway clients and
back up the product data folder; settings and ToolBaker data are retained. MCPB
users run Setup with `-Client none`, update the matching extension and review
Desktop settings/permissions before reconnecting. See the [upgrade sequence](docs/install.md#upgrade).

### Tests

- New coverage for the descriptor scanner (per-instance/legacy dedup, dead-pid deletion, malformed files), the binding state machine (selector forms, generation pinning, switch semantics), and the gateway against in-process fake listeners (busy vs unavailable, token rotation, descriptor retry window, mid-command interruption, switch-vs-send atomicity, pipe transport).
- Uninstaller fixtures cover both descriptor formats across years/instances and both data roots, `-WhatIf`, in-use servers, and preservation of personal data, lookalike filenames/directories and sibling products.
- Add host-free publication-path, NuGet packaging and ZIP checksum/path guard tests. CI verifies the built Setup's checksum, manifest and MCP server in a disposable profile, without installing into or contacting a live Revit.

## v1.0.1 - Export, parameter binding and placement fixes

### Fixed

- **IFC, DWF and DWFx exports** — open the transaction required by Revit when the caller does not already have one, then roll it back after export to avoid leaving exporter changes in the model. IFC now distinguishes a read-only document from a writable document with no active transaction.
- **Shared-parameter groups** — use Revit's built-in Data group when `parameterGroupId` is omitted or empty, and reject invalid built-in group IDs with a clear error. Remove the invalid default group ID from the parameter tool contracts.
- **Shared-parameter GUID lookup** — find existing document bindings through their `SharedParameterElement`, so duplicate detection, rebinding and removal by GUID work with Revit's internal definitions. Removal results retain the parameter GUID.
- **Point-based family placement** — correct the level elevation added by some unhosted families inside the original creation transaction. Read back the final coordinates, level and host before committing; unexpected placement still rolls back. Creation and correction remain one Undo step, with requested and actual coordinates included in mismatch errors.

### Changed

- **IFC wait budget** — `revit_export_ifc` accepts optional `timeout_seconds` from 1 to 900, defaulting to 600 seconds instead of the fixed 60-second wait. Invalid values are rejected before dispatch. After a timeout, check whether the export completed before retrying. Tool summaries and client-timeout guidance now describe this budget; the Codex example allows a 960-second client deadline.
- **Setup release notes** — include this changelog alongside the installer, uninstaller and agent installation guide in the Setup ZIP.

### Tests

- Add regression coverage for placement correction and rollback, IFC timeout defaults and bounds, parameter-group defaults, and tool catalog/summary consistency.
- Update Toast position test expectations to include the existing ribbon clearance; runtime Toast placement is unchanged.
- Verify Setup tools in a disposable profile, including the IFC timeout contract, and support testing package upgrades from both legacy and current installation layouts.

## Post-v1.0.0 documentation updates

Documentation-only follow-up to installation feedback. These changes update the repository guides, not the already published v1.0.0 Setup ZIP/MCPB or their bundled instructions. For the current install protocol, use [AGENTS.md](AGENTS.md) on the default branch.

- **Agent-assisted installer guidance** — the four READMEs now provide a Claude Desktop-specific prompt and distinguish the installer agent from the requested target client. `claude` selects Claude Code; `claude-desktop` selects Desktop. Explicit target selection, preview/approval, checksum verification and UI/restart handoff are documented in [AGENTS.md](AGENTS.md).
- **Claude Desktop registration routes** — direct config is the default for agent-assisted installs; MCPB remains an optional extension/settings-UI route. Documented classic/MSIX config detection, existing registrations, duplicate prevention and the same-release executable-hash requirement. See [Desktop install routes](docs/install.md#claude-desktop-choose-one-registration-route) and [per-client wiring](docs/mcp-client-wiring.md#claude-desktop-file).
- **Old-to-new upgrade failures and recovery** — documented v0.8.1/v0.6.x → v1.0.0 migration problems: `Both … exist`, `Could not move …`, runtime `MIGRATION_REQUIRED`, stale server paths and MCPB mismatch/duplicate registration. Recovery preserves settings and ToolBaker data, checks rollback reports, and avoids blind deletion or uninstall. See [upgrade troubleshooting](docs/install.md#troubleshooting-upgrades-from-v081-or-v06x-to-v100).
- **Verification reporting** — installation, target-client connection and Revit handshake are separate checks; outstanding user actions stay pending. Revit is not required for `tools/list`. See [verification and handoff](docs/install.md#verify-and-hand-off).

## v1.0.0 - Change tracking, runtime controls, and viewport layout

Follows v0.8.1. Tool counts: default **46**, `--toolsets all` **233**, adaptive bake **236**, `--read-only` **95** (without personal baked tools). Server and add-ins must come from the same release.

### Added

- **`revit_change` prompt** — surveys existing relationships, agrees a scope for each request, asks for confirmation of a concrete proposal before writing, then reads back the targets and records the user's reason in the conversation. Requires `query,meta`, not `send_code`; read-only sessions stop at survey/proposal. Missing or incomplete checks remain explicit, and readback does not claim exhaustive changed-element tracking. Adds a server-instructions pointer. v1.0.0 offers six prompts in total; there is no persistent change database or server-enforced workflow lock.

- **Typed change-impact survey** — `revit_survey_change_impact` in `query` reports ten bounded relationship groups with explicit incomplete coverage, exact/lower-bound counts and discussion flags. Works with read-only and send-code disabled. Each request needs `scopeThreshold`; view/schedule iteration defaults to off and requires `maxViews > 0`. Native calls cannot be preempted by the soft time budget. No persistent survey/history snapshot is created. `revit_change` now uses this tool.

- **MCP-scoped element changes** — `DocumentChanged` capture adds `_changes` for committed additions, modifications and deletions, including indirect/internal elements. Responses group IDs by document and cap each list at 200 while retaining counts. Ordinary reads remain unchanged. Known batch rollback returns no changes; arbitrary group rollback reports incomplete coverage rather than guessing. Paths are not collected, and the optional call journal stores `Changes` separately from truncated result text. No persistent reason database is introduced.

- **Local change history** — per-model SQLite stores captured MCP calls and all tracked IDs separately from the public 200-ID cap. `revit_record_change` binds the user's reason to explicit server-issued call IDs; `revit_get_change_records` queries IDs, UniqueIds and dates with unknown/unassigned reasons visible. History defaults on independently of call logs and has JSON/env/CLI off switches. Private model identities stay local; pending captures support idempotent recovery after server/storage failures. Capture bounds, unavailable identities and storage failures remain explicit. No Save/Sync or later manual Undo tracking is claimed.

- **History identity continuity** — proven Windows file aliases and renames can follow the same history. Revit lineage only suggests a choice for copies/Save As; `revit_resolve_history_identity` records the owner's explicit continuation or independent history. Existing databases and reason ownership stay intact, links are reversible, and legacy keys can be listed with `revit_get_change_records(listModels=true)`. Ordinary reads remain unchanged.

- **Survey-to-history observations** — an enabled typed survey retains only a bounded, session/document-bound RAM selection for five minutes and one write. UI changes/Undo, view/document transitions and Save As invalidate it. The plugin remeasures four selected built-ins at execution and stores observations only for captured modified elements with matching UniqueIds. Existing typed-setter values remain intact. Stale/missing coverage is explicit; public survey JSON cannot supply measured before-values. Read calls still create no history/pending file. Legacy databases remain readable without a write-time migration on reads.

- **Viewport layout in sheet space** — `revit_get_viewport_geometry` reports each viewport's visible crop rectangle, view outline, box centre, scale, rotation, pinned and crop flags in sheet millimetres, with `coordinate_frame` stating that these are paper coordinates, not project coordinates; annotation hanging past the crop is flagged. `revit_align_viewports` aligns viewports to a reference viewport (`left`, `right`, `top`, `bottom`, `center_x`, `center_y`, `center`) or centres a group on the title block extent (`center_on_sheet`); `dryRun` defaults to true, pinned or rotated viewports are refused before anything moves, and the result reads back the applied positions. One Revit Undo step. On Revit 2026 and later a viewport bound to a saved position is refused as well (Revit puts it back at regeneration, so a committed move would not hold); `revit_get_viewport_geometry` reports it as `saved_position`. The result carries a `status` of `applied`, `partially_applied` or `not_applied` judged on the read-back, with `failed_viewports` for moves Revit did not keep; when none held the call fails instead of reporting `applied`. The new `revit_drawing_layout` prompt walks through reading, agreeing the alignment, a dry-run plan, confirmation and read-back. Both tools live in the `sheets` toolset.

- **Runtime switches** — `--enable-send-code` / `--disable-send-code` control send_code independently of ToolBaker (default on). `--enable-call-log` / `--disable-call-log` control server and plugin call persistence (default off); send-code body journaling additionally requires its TTL opt-in. Authenticated server settings apply per request without changing the plugin's saved configuration.

- **Per-tool read-only permissions** — all typed tools explicitly declare the four MCP hints; send_code carries no annotations. `--read-only` exposes the 95 read-only tools within the selected toolsets, excluding document/file writes while retaining transient UI operations. The four README allow lists are checked against the annotations. Arbitrary code and baked tools must be invoked directly, outside `batch_execute`.

- **Configurable response guard** — on by default, with CLI/environment/JSON controls for warning, strong-warning and response budgets. A server filter measures UTF-8 MCP result bytes including escaping and metadata; the transport cap remains active when the optional guard is off. Oversized reads fail with narrowing guidance, completed writes return compact outcomes, and arbitrary output spills once to a local file with an unknown mutation outcome. Rechecking an existing Unicode spill preview preserves the original artifact. Spill files are kept 36 hours by default (v0.8.1: 24 hours and at most 50 files); `--spill-retention-hours`, `BIMWRIGHT_SPILL_RETENTION_HOURS` or `spillRetentionHours` change it, an invalid value uses 36, and no file-count cap deletes a file younger than the retention time.

- **`revit_list_recent_models`** — lists this Revit's recent files when no document is open. The agent asks which one to open, then calls `revit_open_model`. A no-document failure now says Revit is running and names that tool.

- **Tool search** — Settings → Tools has a search box that matches the tool name or its description. Each row tooltip shows the name and the full description.

- **Toast position and richer tooltips** — Settings → Toast has independent horizontal (Left/Right) and vertical (Top/Bottom) alignment for the four corners, an opt-in **Allow dragging the card** switch that moves the card by its title row, and **Reset position**. Changes apply to the open card and are saved immediately; changing a corner clears the saved drag offset, turning drag off keeps it, and a plain click still opens History. Offsets are stored relative to the Revit window in DIPs and clamped to the work area of its monitor. A bottom-anchored card grows upward, with an opposite-side fallback when there is no room; the card enters and leaves from its own side, and corner changes glide. Motion follows the Windows animation setting, and a failed save is shown under the setting while the choice stays active for the session. A new result in an open timeline now glides in: the rows rise by the distance the list scrolled, the new row fades in and its outcome dot pops, without changing the card size or the scroll offset. A reader who has scrolled up keeps their place with no effect (the scroll bar only hints that the list grew), and reduced motion shows the row directly. The latest-tool line and timeline rows now show the sanitized result, Success/Failed, completion time and measured duration on hover. Strings for all 15 languages. The default is still top-left with no drag, but a top-corner card now sits 56 DIPs lower so it clears Revit's title bar and ribbon tabs (bottom corners are unchanged); coordination between toasts of several Autodesk applications is not included.

- **Toast activity timeline** — deliberate hover reveals the latest three compact outcomes with completion times and distinct success/failure nodes; scroll to older calls within the same card. New results follow the tail while keeping an older reading position stable. Entries stay in RAM with bounded, redacted summaries; script objects/arrays show field/item counts and surveys disclose incomplete coverage. First movement over a card that appeared under a stationary cursor now pauses idle, and late hover drains its closing render. History clicks, localization, capture hold, branding and reduced motion remain supported.

- **Toast card layout** — the title names the gateway and Revit year (`rvt-mcp 2022`), replacing the small footer label and the `RVT-MCP` prefix. The next line names the latest tool, and the Success · Failed · Capture counts spread evenly across the card, each number sized and aligned with its label.

- **Capture thumbnail stays at least 5 seconds** — a later result without an image clears the preview only after that. Back-to-back captures switch to the newest one every 5 seconds. The preview does not change while the pointer is on the card.

- **Toast motion** — counters roll like an odometer: only the digits that change move, a new value continues the roll instead of restarting it, and a number that gains a digit widens gradually. The capture sits in one fixed frame with the image centred on both axes, so the card keeps its size between captures of different shapes. The frame opens with the card growing around it, cross-fades to the next capture, and fades out before the card closes up. All of it follows Windows' animation setting: with **Animation effects** off, everything changes at once.

- **Persistent branding switch** — Settings → Toast → **Show branding** (off by default). The wordmark stays hidden until the pointer moves onto the card, wipes in, and fades out when the pointer leaves. While branding is on, the card keeps that bottom row so the height does not change on hover. The card is narrower. A stationary cursor under a card that just opened does not count. The choice applies immediately and is saved as `showBranding` in the user config, including when turned off. A save failure is reported beneath the switch; the new state still applies to the current session.

- **Update notice** — the Revit add-in asks `https://api.github.com/repos/bimwright/rvt-mcp/releases/latest` in the background at startup, at most once every 24 h (5 s timeout, errors ignored, prereleases ignored), and caches the answer in `%LOCALAPPDATA%\Bimwright\rvt-mcp\update-check.json`. This is the only outbound request the add-in makes by itself. When a newer stable release exists, a small card without focus steal appears at the bottom right with **Copy prompt** (a ready-to-paste prompt for your AI agent with the installed version, the latest version and the release URL), **Open release page**, **Skip this version** (remembered) and **Close**. Set `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` to turn the check off. The server never calls the network for this: when the cached check knows a newer, not-skipped release, the first line of the `initialize` instructions says so (the 2 KB cap still holds) and `revit_list_available_targets` / `revit_get_current_target` carry an `update_available` object (`null` when up to date). Strings for all 15 languages.

### Changed

- **Data folder moved to `%LOCALAPPDATA%\Bimwright\rvt-mcp\`** — all per-user state (config, discovery, logs, captures, ToolBaker data, locales) and the server (`server\current\rvt-mcp.exe`) now live under the shared bimwright family root. The installer moves an existing `%LOCALAPPDATA%\RvtMcp\` once, byte-identical (Revit and MCP clients using rvt-mcp must be closed), repoints known client entries to the new `server\current` path, restores the old folder if the install fails, and stops when both folders exist. Server and add-ins must come from the same release.

- **Destructive hints and response outcomes** — tools that replace or delete existing data now advertise `Destructive=true` with recovery guidance, including rebindings and takeoff-file overwrites. Repeated plugin/server response compaction preserves dry-run, rollback and unknown mutation outcomes. Takeoff exports through `output_path` retain successful completion when response detail is oversized; failed exports remain errors. Regression tests cover permission semantics, the two-stage guard and shared-config test isolation.

### Fixed

- **Untyped JSON arguments** — preserve JSON values bound by the MCP SDK inside arrays and nested objects, including dimension references, filled-region and room-separator points, sheet renumber items, volumes, titleblock values, workflow sheet items and baked-tool arguments.

- **Room and area failure handling** — capture Revit warnings in the tool result and silently roll back unresolved errors instead of opening failure dialogs. A rolled-back room transaction returns an error.

- **MEP disconnect filter description** — advertise `mechanical`, matching the handler validation.

- **SQLite spill initialization in Revit** — initialize the referenced SQLite bundle explicitly when writing a database, so another add-in's loaded bundle cannot leave this gateway's provider unset.

- **Structured send-code toast results** — object and array results now produce compact JSON summaries instead of failing toast completion. Scalar/null handling and the 100-character summary limit are preserved.

- **Closed-document change capture** — capture summaries use metadata collected during transactions, so a command that closes its temporary project or EditFamily document before returning does not dereference an invalid Revit document.

- **History review fixes** — ordinary reads no longer publish pending captures or add `_history`. Unsaved/unresolved documents are skipped before writing; legacy invalid captures are quarantined and bounded recovery runs in the background. `revit_get_change_records` can resolve the active saved model without a receipt from a read. Server options cannot relax plugin read-only/send-code policy. Runtime data migration now covers old product folders, resumes partial copies, preserves SQLite WAL data and reports conflicts before loading fallback settings. History failures emit redacted diagnostics; Toast tests use isolated temporary folders.

- **ToolBaker on Revit 2027** — compiler policy now respects type accessibility, matching normal C# compilation. Internal global Revit types no longer shadow public API names such as `UIApplication` and `Transaction`; the API allowlist and blocked operations are unchanged.

- **Installer wires Claude Code on Windows PowerShell 5.1** — client CLI calls (`claude`, `codex`, `grok`) no longer run under `$ErrorActionPreference = 'Stop'`, so a harmless stderr line such as `No MCP server named "rvt-mcp" in local scope` on a fresh machine no longer fails the wiring (it was reported as `claude: failed` while the install exited 0). Regression test added.

### Documentation

- **Why activity toasts exist** — the English and Vietnamese READMEs explain tool-result feedback, freedom from watching the chat, multitasking and a more modern, non-modal experience.

## v0.8.1 - Two-sided installer, revit_open_model, and a Settings window

Follows v0.6.3; there are no v0.6.4–v0.8.0 releases.

- **One installer run sets up both sides** — the add-in for every installed Revit 2022–2027 and the `rvt-mcp` entry in every MCP client it detects.
- **New tool `revit_open_model`** and four **MCP prompts**.
- **Part of community PR [#15](https://github.com/bimwright/rvt-mcp/pull/15) merged** — its `send_code` and `switch_target` fixes are cherry-picked, and its `revit_open_model` proposal was reworked to follow the workshared-model policy. Thanks [@PhanCongVuDuc](https://github.com/PhanCongVuDuc).
- Tool counts: default **41**, `--toolsets all` **226**, adaptive bake **229**.

### Installer

- **`-Client` installer wiring** — every install wires each detected client (`-Client <names>` limits it, `-Client none` skips it; `-Uninstall` only unwires clients named with `-Client`) and applies the `docs/mcp-client-wiring.md` procedure for 19 supported clients: Claude Code/Desktop, Codex, Grok CLIs, and file-config clients (Cursor, VS Code, Cline/Roo, Zed, Gemini, Antigravity, Devin, LM Studio, kun, Kiro, Qwen, Windsurf, OpenCode, Kilo). File edits are minimal text surgery — JSONC comments and sibling entries survive, a `.bak` backup is written first, and a failed write restores it. Versioned-path entries are repointed to `current` with args/env kept; custom launchers and legacy `bimwright-rvt*` entries are reported, never replaced. A config whose keys differ only in case (Claude Code's per-project Windows paths) is still wired instead of being reported as invalid JSON. Cherry Studio gets a `cherrystudio://` deeplink. `-Uninstall -Client <names>` removes just the `rvt-mcp` entry, and `-WireClient` remains as a deprecated alias.
- **Full tool surface on install** — the installer seeds `%LOCALAPPDATA%\RvtMcp\rvtmcp.config.json` with `"toolsets": ["all"]` when the file doesn't already set `toolsets`, so fresh installs expose all 226 tools. An explicit `toolsets` choice is preserved on upgrade; `--toolsets`, `BIMWRIGHT_TOOLSETS` and `--read-only` still outrank the file, and a bare `rvt-mcp.exe` without it still defaults to `query,create,view,meta`.
- **Claude Desktop on MSIX installs** — `-Client` probes `Packages\*\LocalCache\Roaming\Claude` for any package family name (not just `Claude_*`) and prefers a package that actually contains the Claude cache over a stray `%APPDATA%\Claude` dir, which an MSIX install never reads. Wiring while `claude.exe` is running emits a warning that the app rewrites the config from memory on quit; `cowork*` keys and other app state are preserved.
- **Self-wiring guidance** — `docs/mcp-client-wiring.md` now covers the agent that configures the client it runs inside: wire last (restart ends the session), the running app can overwrite the config on exit, and `tools/list` verification happens in the next session.

### Added

- **`revit_open_model`** (`meta` toolset) — opens a `.rvt`, `.rte` or `.rfa` and makes it active, or opens it in the background. A file whose header cannot be read is never opened, because its worksharing state is unknown. A workshared `.rvt` is never opened directly: a new local copy is always created from its central model (same as Revit's Open → "Create New Local") under the Revit.ini `ProjectPath` folder as `<central>_<username>.rvt` — missing `ProjectPath` stops the call rather than picking a folder. An existing local at that path is renamed with a timestamp — never deleted or overwritten — unless it is open in the session, has changes not yet saved to central, or its header cannot be read, in which case the call stops and asks the user. `worksets` (all|none|lastViewed) applies to workshared models; `audit` is opt-in because it is slow; there is no `detach` option — detaching or opening a central directly goes through `revit_send_code_to_revit`. A model Revit already has open is reported back (and activated when `activate=true`) instead of reopened. `saved_in_version` shows when an older file is being upgraded in memory. If `CreateNewLocal` refuses after the existing local was renamed aside (e.g. a central saved in an older Revit version), the error names the timestamped file it was kept as. A file currently loaded as a link in an open document is refused with a message to close the host or unload the link first.
- **Long-run `timeout_seconds`** on `revit_open_model`, `revit_link_revit_model`, `revit_reload_link` and `revit_load_family_from_path` — the request envelope carries the caller's plugin wait (1–900 s, default 600 s; out-of-range values are refused rather than clamped) because opening a model that pulls in many links commonly exceeds the 60 s default. Other tools keep the fixed 60 s wait.
- **MCP prompts** — `revit_getting_started`, `revit_model_audit`, `revit_pre_issue_check`, `revit_stairs`: user-invoked markdown workflows, always listed; a prompt whose toolsets aren't enabled returns the exact `--toolsets` line instead of its steps. `revit_stairs` is the one write-capable prompt (via `send_code`) and asks for confirmation before writing. Prompts never advise turning off `--read-only`; `revit_pre_issue_check` needs explicit member sheets for a named sheet set and reports unresolved or incomplete checks as `NOT VERIFIED`; `revit_stairs` carries its own transaction, failure-reporting and scope-cleanup template.
- **Settings window** — the ribbon slide-out gains **Settings** and **Language** buttons (replacing the language combo; Language opens Settings → General → Language). General shows the live connection state, Toast sets the card idle duration (10/20/30/60 s), Tools lists the connected server's tools with their timeout policy, and About carries version plus an offline license view. Each setting is one row (label and short explanation left, control right) inside flat tabs and white cards under a `BIMwright | RVT-MCP Settings` header. Connection fits two rows: a coloured state badge with listener restart (new port/pipe and token) and On/Off — the same actions as the ribbon MCP toggle — then `Transport type: TCP | Port: …` with Copy, disabled when there is no TCP port. Save errors appear under the setting they belong to; scrollbars match History. **Apply** and **Discard changes** (formerly Cancel) are enabled only while changes are unsaved; Toast On/Off and Language still apply immediately. Styles are scoped to the Settings window.

### Fixed

- **`revit_send_code_to_revit` with no document open** — the wrapper read `app.ActiveUIDocument.Document` before the snippet ran, so every call threw a bare null reference when Revit had no document, including a snippet calling `app.OpenAndActivateDocument`. `doc` and `uidoc` are now `null` in that case and the snippet decides what to do. The same null reference in the `run_baked_tool` wrapper (`ToolCompiler.cs`) is fixed as well.
- **`revit_list_available_targets` hint** — it told callers to pass a `year` to `revit_switch_target`, whose parameter is named `version`; following it produced an invocation error that read as a dead server.
- **Toast and History showed some failures as successes** — a `revit_batch_execute` that rolled back or had failed sub-commands, and a response rejected as too large (which the agent already received as `success=false`), showed green in the toast and History and were logged as successes in `mcp-calls.jsonl`. They now show as failures with the reason. The response to the agent is unchanged.
- **`dotnet build src/RvtMcp.sln` on a clean tree** — the test project's server reference now compiles into its own `obj`, so parallel builds no longer collide with the solution's server build (`MSB3371`/`CS2012`).

### Changed

- **Activity toasts use one shared card** — successive results update a single card (20-second default idle lifetime, configurable in Settings and paused while hovered) instead of stacking per-result windows. Its three rows show `RVT-MCP - {tool name}`, vertically rolling Success / Failed / Capture counts, and the right-aligned BIMwright wordmark. Success keeps the light-blue gradient, errors keep red; capture thumbnails are no longer embedded. The × button stays transparent on hover, and the brand's two letter layers crossfade within a moving highlight without dimming the whole logo. Animations respect Windows reduced-motion preferences.
- **Activity card clicks open History** — clicking the card routes to the host History window, while the close button dismisses the card. Capture paths are never opened from the toast.
- **Settings config persistence** — Settings reads a side-effect-free snapshot, applies staged keys with per-key results, and writes through a flushed same-directory temp file replacement. Toast idle duration accepts 10/20/30/60 seconds; send-code journal retention accepts 1–48 hours and preserves the selected duration when Off.

## v0.6.3 - Localized UI and a Revit-only installer

### Added

- **Plugin UI in 15 languages** — ribbon, tooltips, toasts, History window, dialogs and Bake Inbox follow Revit's UI language, or the **Language** combo in the ribbon slide-out (saved as `uiLanguage`; the `BIMWRIGHT_UI_LANGUAGE` environment variable takes precedence). Translations are machine-generated; fix one without a rebuild in `%LOCALAPPDATA%\RvtMcp\locales\strings.<locale>.json` — overrides are validated (known keys, matching placeholders, locked `security.*` warnings) and hot-reloaded. Tool names, schemas and wire payloads stay English. See [docs/localization.md](docs/localization.md).
- **History window search and past sessions** — search matches summary, params and error text, with a Read/Write kind filter. **Load past sessions** reads archived `mcp-calls-*.jsonl` logs as read-only rows; **Open logs** opens `%LOCALAPPDATA%\RvtMcp`.
- **`send_code` re-run from the journal** — redacted `send_code` entries can re-run by matching `code_hash` in `send-code-journal.jsonl`, including rotated archives, after an extra confirmation that the body is bake-redacted. Entries with no recoverable body show why Re-run is disabled.
- **"Agent connected" toast** when an MCP client attaches to the plugin transport.

### Changed

- **Toasts** — BIMwright wordmark in the footer with a brand sweep reveal (matching ipt-mcp). Toasts are held while the Revit window is minimized, hidden or blocked by a modal dialog, then shown once it is usable again. Toasts no longer take keyboard focus from Revit.
- **Ribbon and History window** — the ribbon keeps Toggle + History only (Status button removed); the toast toggle shows a dot (yellow on, gray off). The History window gets BIMwright styling, centered columns, a collapsible detail pane, a glyph status column, and **New Session** (was Clear Session) behind a confirmation.
- **Session log bounds** — in-memory live-session history caps at 1,000 entries (evicted rows reload from the log as history); params over 64 KB are truncated and cannot re-run; file-log field caps raised to params 8 KB, result 10 KB, error 4 KB.
- **Brand strings** centralized in `src/shared/Views/BrandAssets.cs` for forks that rebrand.
- **Installer no longer edits MCP client configs** — it installs the Revit add-ins and the server only; connect clients with their own tools (the agent procedure is in `AGENTS.md`). `-Client`/`-WireClient` are deprecated and only warn. The uninstaller no longer edits client configs either.
- **Fixed server path** — the server installs to `%LOCALAPPDATA%\RvtMcp\rvt\server\current\rvt-mcp.exe` for every version, so clients keep working across updates and only need a restart. A previous copy that a running client still uses is kept and removed at the next install; older versioned folders are listed and removed with `-PruneOldServers`.
- **Installer verifies the Revit side** — Revit years count only when `Revit.exe` exists (leftover registry keys are ignored); plugin ZIP manifests must carry RvtMcp's AddInId; per-user add-ins with the same AddInId (Bimwright-era copies) are removed inside the rollback-able transaction; a machine-wide copy under `%ProgramData%` blocks the install; installed add-ins are compared byte for byte with the package; the server is unblocked (Mark-of-the-Web) and started once with `--help`. Any failure restores the previous add-ins and server.
- **Add-in uninstall covers every year** — `install.ps1 -Uninstall` removes RvtMcp add-ins (and same-AddInId legacy copies) for 2022–2027 regardless of which Revit is still installed.
- **Setup packages must match a commit** — `package-client-setup.ps1` refuses an uncommitted working tree unless `-AllowDirty` (recorded as `dirty` in the manifest), and ships `AGENTS.md`.
- **Full uninstall keeps personal data by default** — step 4 removes only server copies, discovery files and the spill cache; settings, locales, ToolBaker data, firm profiles, shared parameters, logs and captures stay. `-Purge` deletes the whole folder, `-Purge -KeepLogs` keeps logs.
- **Plugin DLLs are version-stamped** — all six shells now carry `FileVersion`/`ProductVersion` from `<Version>` (previously `0.0.0.0` because `GenerateAssemblyInfo` was off with no manual AssemblyInfo). The manual `SupportedOSPlatform` attribute stays via `GenerateTargetPlatformAttribute=false`.

### Fixed

- **History privacy** — redact the grid Summary as well as detail fields, including raw output returned by successful `send_code` re-runs.
- **History count and cap** — past-session rows stay pinned and no longer count toward the 1,000 live-row cap or ribbon badge; New Session leaves the live count at zero.
- **Cached `send_code` re-runs** — recover missing code snippets from executed parameters when body caching is enabled, preserving the numbered code view and subsequent re-runs without retaining bodies when caching is off.
- **Concurrent log writes** — coordinate call-log and send-code-journal append, rotation, maintenance and file reads with per-path cross-process mutexes. Lock timeouts never fall back to unlocked writes; logging remains best-effort on timeout or I/O failure.
- `send_code` compilation no longer fails when a stale add-in DLL is still loaded in the AppDomain but its file is gone.
- The startup "Agent connected" toast shows immediately instead of waiting for a project to open.
- **Uninstall no longer half-deletes a running server** — a server copy still used by an MCP client is kept whole and reported; close the client and run again.
- **Reported `serverInfo.version` no longer drifts** — it was hardcoded (`"0.6.2"`) and now derives from `AssemblyInformationalVersion` (semver without the git-hash suffix).

### Docs

- README credits community bug reports and proposals; the License section adds a note on forks and optional credit.
- **[docs/mcp-client-wiring.md](docs/mcp-client-wiring.md)** — verified per-client procedures for wiring `rvt-mcp` (CLI commands, config paths, entry shapes, scope-shadow gotchas) across the MCP clients an agent may meet; `AGENTS.md` Step 3 and the READMEs link to it, and the three `docs/mcp-config-*.md` files were refreshed to the `current` path and point back to it.

## v0.6.2 - Safer upgrades and placement/MEP fixes

### Added

- **Send-code source forms and failure handling (#14)** — accept C# bodies with helper type declarations and provide the opt-in `SafeFailuresPreprocessor` for inspectable warnings and error rollback. Warning suppression does not establish design compliance. See [source forms and failure handling](docs/send-code.md).

### Fixed

- **Installer upgrades** — preserve existing MCP options and unrelated Codex TOML sections, keep `-WhatIf` free of file writes, reject running Revit and invalid packages before replacement, and restore plugin/server/config changes after caught installation errors. Add Windows PowerShell 5.1 and PowerShell 7 upgrade/rollback regression coverage.
- **MEP membership (#11)** — use piping/HVAC network collections, deduplicate inventory with terminals/base equipment, and count open physical connectors only in the system's domain. Failed reads no longer imply an empty system.
- **Pipe system inheritance (#12)** — omitted system type inherits from a unique open piping connector at the start and connects during creation. Ambiguity and diameter conflicts are rejected; fallback reports the actual type. MEP connections reject different assigned piping/HVAC system types before mutation.
- **Connections through fittings (#12 follow-up)** — recognize connections through one shared pipe/duct fitting before choosing unused ports and after `ConnectTo`. Repeated calls no longer connect the opposite free ends of already joined curves. Correct public pipe selector names in the behavior guide.
- **Hosted family placement (#13)** — optional `host_id`, placement-type validation, explicit hosts for hosted families, and actual host/position checks before commit. Unsupported face/work-plane placement and mismatches fail without leaving an instance behind.
- **Toast crash** — initialize window coordinates before showing/reflowing; avoid WPF animations from `NaN` and clear stale position animation clocks. Includes a real WPF regression executable.
- **Build/deployment dependencies** — pin patched native SQLite, include net48 runtime dependencies, and fail deployment/package staging if native SQLite is missing. Restore modern plugin Windows platform annotations without suppressing analyzer rules.

### Changed

- Placement and MEP contracts are documented in [the behavior guide](docs/placement-and-mep-contracts.md). These schema changes require updating the server and plugin together and restarting Revit and the MCP connection.
- **Stairs (#14)** — documented conversation/send-code workflow, tested examples and execution safeguards; a dedicated stair tool remains deferred. See [coverage and limits](docs/stairs-workflow.md).
- **Completion toast now defaults ON** — fresh installs show result-only toasts out of the box. Disable via ribbon **Toast** (persisted), `enableToast: false`, or `BIMWRIGHT_ENABLE_TOAST=0`. Existing explicit `enableToast` config values are untouched.
- Optional developer path: NuGet global tool **`RvtMcp.Server` 0.6.1** (MCP server only; Revit plugins still come from the GitHub Release ZIP). Legacy **`Bimwright.Rvt.Server` 0.1–0.3** is obsolete.

## v0.6.1 - Project and link coordinate inspection

First GitHub Release after v0.5.0 was unpublished. The client setup ZIP is `RvtMcp.Setup-v0.6.1-win-x64.zip` (includes the v0.6.0 guardrail surface plus the tools below).

### Added

- **Project/link coordinate inspection** — `revit_get_project_coordinate_system` reports Internal Origin, Project Base Point, Survey Point, named Project Locations, True North, and site coordinates. `revit_get_link_coordinate_system` adds Revit/CAD link transforms, maps linked origins into host coordinates, and exposes linked Project Location ids for publish workflows.

### Changed

- **Coordinate workflow descriptions** now document Revit/CAD acquire support, publish preflight, confirmation requirements, and CAD publish limitations.
- Tool counts: default **40**, `--toolsets all` **229**, adaptive bake **232**.

## v0.6.0 - Agent guardrails, oversized-response spill, and toast/privacy

Not published on its own — this surface first shipped in v0.6.1.

### Added

- **MCP activity toast (plugin)** — result-only completion notifications (no in-progress toast). Default **off** (`enableToast` / `BIMWRIGHT_ENABLE_TOAST` / ribbon **Toast**). Capture success can show a path-allowlisted thumbnail; `send_code` results redacted on the toast surface.
- **Opt-in `send_code` body journal (TTL)** — `persistSendCodeBodies` + `persistSendCodeBodiesUntil` (CLI/env/JSON); plugin writes redacted journal under `%LOCALAPPDATA%\RvtMcp\`.
- **Capture path UX** — clearer allowlist errors; optional default output under captures.
- **Status dialog privacy/bake flags** — ribbon **Status** lists toast, ToolBaker, adaptive bake, body cache, and persist journal (read-only snapshot for operators). Unit-tested via `StatusPrivacySection`.
- **Local oversized-response spill** — eight approved bulk tools accept `output=inline|file` and write SQLite, NDJSON, JSON, or text artifacts under `%LOCALAPPDATA%\RvtMcp\spill\`. Responses include an absolute local path, format/schema, true byte count, and a bounded preview. `revit_send_code_to_revit` and oversized `revit_run_baked_tool` output auto-spill. Files older than 24 hours are removed and the directory is capped at 50 artifacts.

### Changed

- **Default toolsets narrowed** to `query`, `create`, `view`, `meta` (**40** tools) so weak models are not flooded with the full catalog. Clash, export, MEP, structural, ToolBaker, and the rest stay available via `--toolsets all` or an explicit CSV.
- **`batch_execute` capped at 20** sub-commands (plugin + server fail-fast).
- **Oversized responses use a layered policy** — agent-visible warning from 64 KiB, strong warning above 256 KiB, and a ~700 KiB compact-response enforcement budget that leaves headroom below the 1 MiB delivered ceiling. Scoped reads receive command-specific narrowing guidance; completed mutations retain truthful `success=true` summaries instead of inviting unsafe retries.
- **Bulk response scope hardened** — all 97 surveyed scoped-risk tools have command-specific recovery hints; 23 previously unscoped tools now expose bounded filters/paging or compact response controls.
- **60s request timeout completes the plugin TCS** so a late handler result cannot ride the next UI tick. Clash/export tool descriptions tell agents not to retry after timeout.

### Operational notes

- SQLite spill is opt-in bulk work and is written synchronously on Revit's UI thread through the `ExternalEvent` execution boundary. Very large exports (tens of thousands of rows) may briefly make the Revit UI feel unresponsive while the artifact is written.
- Spill paths are local same-machine paths. Remote MCP clients can inspect the bounded preview and schema but cannot open the artifact directly.

### Docs

- English README rewritten (human tone); vi / zh-CN / ja ports aligned. Tool counts: default **40** (`query,create,view,meta`), `--toolsets all` **227**, adaptive **230**.
- Clarified product scope: send_code for out-of-scope work; no Python host / Viewer / Family Editor suite this cycle.
- `docs/roadmap.md` non-goals updated.

### Product posture

- Out-of-typed-tool workflows → **`revit_send_code_to_revit` (C# only)**.
- **Will not do this cycle:** Python send_code host, Revit Viewer support, Family Editor authoring tool suite (#7).

### Acknowledgements

- Thanks to [@Thestreetarckitect](https://github.com/Thestreetarckitect) for the detailed Family Authoring Tool Suite proposal in #7, which helped clarify the roadmap and this release's scope.

## v0.5.0 - Tool Search discoverability + multi-Revit routing (BREAKING)

Two pains addressed in one release:

1. **Agents couldn't find any rvt-mcp tools** even though 224 were exposed (Tool Search returned nothing because `instructions` field was empty + tool names carried no "revit" semantic signal). Failure mode warned about in `docs/mcp-config-claude-clients.md` §5.3.
2. **Multi-Revit routing was opaque to agents** — when two Revits were open and the user said "check Revit 2024 ...", agents kept guessing `R24`/`R25` style codes, hitting the wrong instance, or routing to whichever auto-detect happened to pick first. No way to discover what was running, no clear contract on the year string format.

### Breaking changes

- **All 226 MCP tool names now prefixed with `revit_`.** `create_grid` → `revit_create_grid`, `analyze_structural_connections` → `revit_analyze_structural_connections`, etc. Wire-protocol command names (server↔plugin) are unchanged — only the MCP-facing names that clients/agents see. Any user scripts, slash commands, or saved permission rules that reference old tool names by literal string need updating.
- **Discovery file format and naming changed.** Old: `portR22.txt`, `pipeR25.txt`, etc. (one file per version, multi-line text). New: `revit-2022.json` through `revit-2027.json`, one file per Revit, self-describing JSON. Plugin and server BOTH need to be on v0.5+ for connection to work — mixing v0.4 plugin with v0.5 server (or vice versa) breaks discovery. Old `port*.txt`/`pipe*.txt` files are auto-deleted by the v0.5 server on first startup.
- **Version strings unified to 4-digit calendar years.** `--target 2024` (not `--target R24`), `revit_switch_target("2024")` (not `"R24"`). Legacy R-codes are rejected with an educational error pointing at `revit_list_available_targets`. Affects `--target` CLI flag, `BIMWRIGHT_TARGET` env var, JSON config `target` field, `revit_switch_target` tool param, plus the version string used by ToolBaker compatibility tracking.
- `--toolsets structural` is now enabled by default. The 12 structural tools (`revit_create_structural_column`, `revit_create_rebar_set`, etc.) appear in the default surface. Use `--toolsets query,view` etc. to opt out of write-capable structural tools, or `--read-only` to strip all write toolsets including structural.

### Added

- **Server `instructions` field** populated at server startup (`Program.cs::ConfigureMcpServerOptions`). ~2 KB of keyword-dense text leading with "rvt-mcp — MCP gateway for Autodesk Revit 2022-2027" followed by every domain term (wall, door, MEP, duct, pipe, structural, IFC, DWG, NWC, etc.) and a per-toolset tool-name index. Includes explicit multi-Revit hint: "if >1 Revit may be open, call revit_list_available_targets THEN revit_switch_target". This is the primary signal Tool Search ranks on.
- **Server `ServerInfo`** metadata (name, title, version, description, websiteUrl) populated for richer client UIs.
- **2 new meta tools** for multi-Revit routing:
  - `revit_list_available_targets` — reads `%LOCALAPPDATA%\RvtMcp\revit-*.json`, returns every running Revit with `{year, transport, port|pipe_name, pid, discovery_file, is_currently_connected}`. Agent calls this FIRST when uncertain which version is available.
  - `revit_get_current_target` — returns `{pinned_target, currently_connected_year, discovery_dir}` so an agent can verify which Revit will receive the next command.
- **Hard validation on `revit_switch_target`**: passing an R-code like `"R24"` returns a structured error with `recommended_next_tool: "revit_list_available_targets"` and a translation table (R22=2022 .. R27=2027). Forces the agent to read the available-targets output rather than guess.
- **`Add-KiloEntry`** in `scripts/install.ps1` — Kilo Code CLI users are now wired automatically via `~/.config/kilo/kilo.json` (writes `type=local`, array-form `command`, `timeout=30000`, optional `environment` block).
- **`environment` block support** in `Add-OpencodeEntry` and `Add-KiloEntry` — when a target object includes an `Env` hashtable, it is emitted under the `environment` key (closes the gap documented in `docs/mcp-config-opencode-kilo.md` §5).
- **`env` block support** in `Add-ClaudeEntry` and `Add-CodexEntry` (Claude: `env` field per `mcp-config-claude-clients.md` §4.3; Codex: `[mcp_servers.X.env]` sub-table per `mcp-config-codex.md` §2). Parity with the JSON variants.
- **`-Client kilo`** option in `install.ps1`. Auto mode now wires kilo alongside opencode, codex, and claude.

### Fixed

- `docs/mcp-config-opencode-kilo.md` §3.6 tool count corrected from 248 to 224 (the 248 figure conflated method-level `[McpServerTool]` attributes with 24 class-level `[McpServerToolType]` attributes).
- **Claude Code `tools fetch failed`** — 4 tools (`revit_create_dimensions`, `revit_create_filled_region`, `revit_create_room_separator`, `revit_set_titleblock_parameters`) had required `object` parameters which the C# MCP SDK emitted as JSON Schema boolean shorthand `true`. Anthropic's Zod validator rejects boolean shorthand even though it is spec-compliant. Param types changed to `object[]` (arrays) and `IDictionary<string, object>` (parameters map) so the SDK emits proper `{"type":"array","items":{}}` / `{"type":"object"}` schemas. No agent-visible API change.
- **`revit_send_code_to_revit` returned `<result_1>` placeholder instead of real data.** The plugin previously routed live wire responses through `BakeRedactor.RedactForBake(..., redactResultFields:true)` so any string in the `result` field was replaced by a generated token. The five persistence paths (`McpLogger`, `McpSessionLog`, `JournalEntry`, `AcceptBakeSuggestionHandler`, `UsageEventLogger`) each call `BakeRedactor` independently at write time, so logs/journals/bake suggestions stay redacted regardless of what the wire returns. The wire now returns the raw `output` from the user's `Run(UIApplication)` body — anonymous objects serialize as structured JSON, strings as strings, numbers as numbers, collections as arrays. Agents no longer need to dump to disk + re-read.

### Migration

User data (`%LOCALAPPDATA%\RvtMcp\baked\`, `journal\`, `firm-profiles\`) is unaffected.

**Required steps when upgrading from v0.4:**

1. Close all running Revit instances.
2. Install v0.5 plugin into `%APPDATA%\Autodesk\Revit\Addins\<year>\RvtMcp\` (server writes `revit-YYYY.json`; v0.4 server reading `portR22.txt` won't work).
3. Install v0.5 server via the bundled installer ZIP from the GitHub Release (`pwsh install.ps1`). A NuGet `dotnet tool` package will follow in a later patch.
4. Restart Revit. Old `portR*.txt`/`pipeR*.txt` discovery files are deleted automatically by the v0.5 server on first startup.

**Config-side changes for hand-edited setups:**

| Old | New |
|---|---|
| `send_code_to_revit` | `revit_send_code_to_revit` |
| `batch_execute` | `revit_batch_execute` |
| `rvt-mcp_create_grid` (OpenCode/Kilo permission glob) | `rvt-mcp_revit_create_grid` |
| `mcp_servers.rvt-mcp.tools.batch_execute` (Codex per-tool) | `mcp_servers.rvt-mcp.tools.revit_batch_execute` |
| `--target R24` | `--target 2024` |
| `BIMWRIGHT_TARGET=R24` | `BIMWRIGHT_TARGET=2024` |
| `revit_switch_target("R24")` | `revit_switch_target("2024")` |
| Discovery file `portR24.txt` / `pipeR26.txt` | `revit-2024.json` / `revit-2026.json` |

## v0.4.0 - Full Revit tool surface

Tool surface grew from 32 → **249 tools** (default) / **254 tools** (adaptive bake), plus a new opt-in **structural** toolset (12 tools) gated behind `--toolsets structural`. Default tool count badge: 249. Adaptive bake badge: 254.

### Added — Wave 14 (structural, opt-in)

- Added new opt-in `structural` toolset (12 write-capable tools, NOT in `DefaultOn` — enable with `--toolsets structural`):
  - **Structural elements (5)**: `create_structural_column`, `create_structural_beam`, `create_structural_wall`, `create_foundation_isolated`, `create_foundation_wall`.
  - **Rebar (3)**: `list_rebar`, `create_rebar_set` (Single / FixedNumber / MaximumSpacing layouts), `create_rebar_stirrup` (shape-driven).
  - **Loads & analysis (3)**: `get_structural_loads`, `set_structural_load` (update only; create deferred), `analyze_structural_connections`.
  - **Tagging (1)**: `tag_structural_framing`.

### Added — Wave 15 (final fill: meta / lint / view)

- Added 8 high-value handlers extending existing toolsets:
  - **Meta (2)**: `set_project_info` (typed fields: name/number/client_name/address/status/issue_date), `purge_unused` (families-only MVP, `dry_run` defaults to true, skips in-place families and instance-referenced symbols).
  - **Lint (1)**: `get_model_warnings_summary` (groups `doc.GetWarnings()` by description, includes example failing element ids).
  - **View (5)**: `capture_view_image` (sandboxed to `%TEMP%` or `%LOCALAPPDATA%\RvtMcp\captures\`), `set_view_crop` (explicit bounds or fit-to-elements with padding), `set_view_scale`, `activate_view`, `show_element_in_view`.

### Changed — Wave 15 (read-only guard)

- Added `ServerState.BlockIfReadOnly` per-tool guard helper. View-write tools (`capture_view_image`, `set_view_crop`, `set_view_scale`, `activate_view`, `show_element_in_view`) plus `set_project_info`, `purge_unused` (when `!dry_run`), and `set_structural_load` (when `action='update'`) now refuse with a structured `read_only_mode` payload under `--read-only`. The `view` toolset stays in `DefaultOn` (read-only operations like `analyze_sheet_layout` remain available in read-only mode).

### Added — Wave 16 (rebar follow-up)

- Implemented the 2 rebar handlers deferred from Wave 14 with `#if REVIT2027_OR_GREATER` guard for the `Rebar.CreateFromCurves` signature change in R27 (legacy `RebarHookType`/`RebarHookOrientation` overload removed; new `BarTerminationsData` overload required).

### Added — Earlier in this release (Waves 1-13)

- Added 34 new MCP handlers across 3 new toolsets (increasing the total non-adaptive surface to 143 tools across 17 toolsets):
  - **Sheets (12 tools)**: `create_sheet`, `duplicate_sheet`, `create_placeholder_sheet`, `list_sheets`, `set_titleblock_parameters`, `get_titleblock_parameters`, `list_titleblocks`, `place_schedule_on_sheet`, `create_revision`, `assign_revision_to_sheet`, `list_revisions`, `renumber_sheets`.
  - **Materials (10 tools)**: `list_materials`, `get_material_properties`, `create_material`, `duplicate_material`, `set_material_appearance`, `set_material_identity`, `set_material_structural_asset`, `set_material_thermal_asset`, `assign_material_to_element`, `get_material_takeoff`.
  - **Geometry Analysis (12 tools)**: `get_element_bounding_box`, `get_element_geometry`, `measure_distance_between_elements`, `clash_detection`, `raycast_from_point`, `find_elements_in_volume`, `compute_element_volume`, `compute_element_area`, `project_point_onto_face`, `find_overlapping_elements`, `get_element_centroid`, `analyze_geometry_complexity`.
- Added 32 MCP handlers across annotation, rooms, and links (increasing the total non-adaptive surface to 175 tools across 19 toolsets):
  - **Annotation / Detail (12 tools)**: `tag_elements`, `tag_all_by_category`, `create_text_note`, `create_dimensions`, `create_filled_region`, `create_detail_line`, `create_callout_view`, `list_keynotes`, `apply_keynote_to_element`, `find_untagged_elements`, `find_undimensioned_elements`, `wipe_empty_tags`.
  - **Rooms / Areas / Spaces (10 tools)**: `list_rooms`, `get_room_boundaries`, `get_room_openings`, `create_room_separator`, `create_area`, `create_space`, `list_areas`, `compute_room_finishes`, `auto_create_rooms_from_walls`, `tag_all_areas`.
  - **Links / CAD / Coordinates (10 tools)**: `list_linked_models`, `list_linked_cad`, `import_cad_to_view`, `link_revit_model`, `unload_link`, `reload_link`, `get_link_elements`, `acquire_coordinates_from_link`, `publish_coordinates_to_link`, `set_project_base_point`.

### Changed

- Hardened new annotation, rooms, and links handlers around dry-run semantics, ElementId compatibility checks, destructive link scope validation, and transaction commit-status reporting.
- Made `send_code_to_revit` part of the default ToolBaker surface, without adaptive-bake gating or per-call Revit confirmation.
- Changed installer client wiring to a single auto-detect `rvt-mcp` MCP entry while still deploying plugins for every detected Revit year.
- Added 15 non-schedule Revit data tools: 10 read tools for elements, parameters, groups, assemblies, and worksets, plus 5 write tools for parameters, type changes, worksets, and group creation.
- Added 10 Revit schedule tools in a new default-on `schedule` toolset: `list_schedules`, `get_schedule_definition`, `get_schedule_data`, `get_schedule_formulas`, `get_schedulable_fields`, `find_schedule_elements`, `create_schedule`, `add_schedule_field`, `update_schedule_field`, `apply_schedule_filter_sort`.

## v0.3.1 - Client setup installer

### Added

- **Client setup ZIP** — self-contained Windows setup flow for Revit client machines: installer wiring, uninstall support, no-deploy plugin builds, and CI artifact upload.

### Changed

- README narrative rewrite (personal-automation positioning); translated READMEs and install guides synced (#3, #4, #5).
- Post-v0.3.0 cleanup: docs sync, dependency bumps, install fixes.

## v0.3.0 - ToolBaker redesign

### Breaking

- Removed `bake_tool`. It is no longer available as an MCP tool. Create new baked tools through the adaptive-bake suggestion flow and `accept_bake_suggestion` instead.

### Added

- Added adaptive-bake suggestion lifecycle tools: `list_bake_suggestions`, `accept_bake_suggestion`, and `dismiss_bake_suggestion`.
- Added accepted-tool indirection through `list_baked_tools` and `run_baked_tool`, including parameter validation and archived-tool guidance.
- Added Revit ribbon/runtime support for accepted baked tools, backed by a plugin runtime cache.
- Added local SQLite-backed bake storage (`bake.db`) plus local audit/usage records under `%LOCALAPPDATA%\RvtMcp\`.
- Added compiler policy, privacy, registry, runtime cache, usage clustering, and ToolBaker handler tests.

### Changed

- Adaptive bake is opt-in and default off via `BIMWRIGHT_ENABLE_ADAPTIVE_BAKE=1` or `"enableAdaptiveBake": true`.
- Usage data for adaptive bake is stored locally under `%LOCALAPPDATA%\RvtMcp\`.
- Accepted baked tools are discovered with `list_baked_tools` and executed with `run_baked_tool name=<tool_name>`.
- The Revit plugin reads `bake.db` and owns runtime/ribbon loading only; the server is the sole SQLite writer.
- `send_code_to_revit` is gated behind adaptive bake and continues to require per-call Revit confirmation.
- Baked tools no longer appear as promoted native MCP tools in v0.3.x; agents use the stable accepted-tool index instead.
- README and docs now reflect the current 32-tool default surface, 35-tool adaptive surface, supported MCP clients, and R22/R26/R27 accepted-tool smoke evidence.

### Fixed

- Fixed baked-tool dispatch bypasses by preventing `run_baked_tool` execution through `batch_execute` and isolating baked commands from core command lookup.
- Fixed stale cross-version compatibility metadata by refreshing baked-tool registry reads from `bake.db` before list/meta reads.
- Fixed Revit 2026/2027 accepted-tool startup failures by copying native `e_sqlite3.dll` beside `RvtMcp.Plugin.dll` during deploy and release staging.
- Fixed suggestion refresh hardening: bounded usage replay, capped/deduped suggestions, and guarded adaptive usage capture.

### Security

- Hardened durable logs, journals, prompts, markdown, and live responses so send-code outputs and sensitive literals are redacted or hashed before persistence.
- Added redaction boundary fixes for paths, filenames, escaped outputs, and legacy orphan call archives.
- Added compiler denylist coverage and plugin allow-list narrowing for baked C# execution.

## v0.2.1 - Lint toolset + switch_target

### Added

- **`lint` toolset (default on)** — `analyze_view_naming_patterns`, `suggest_view_name_corrections`, `detect_firm_profile`: view-name pattern extraction, outlier detection with edit-distance suggestions, and firm-profile detection with an empty-folder fallback. Firm-profile schema documented under `docs/firm-profiles/`.
- **`switch_target`** — MCP tool to choose which running Revit version receives commands (#2).
- MCP `ToolAnnotations` on tools, with tightened tool descriptions.

### Changed

- Ribbon: BIMwright moved into the Add-Ins tab, with a Status button.
- README: full tools table, Project Structure section (EN / vi / zh-CN), corrected Revit 2025–2026 transport.

## v0.2.0 - Tool-logic review backlog closed

### Fixed

- **ToolBaker** — atomic registry writes, thread-safe access and quarantine of corrupt registry files; `run_baked_tool` counts only successful calls; assembly-version conflicts during compilation are logged.
- **`delete_element`** returns `deletedIds` / `failedIds` / `errors` so callers can act on partial failures.
- **Large models** — `analyze_model_statistics` and `get_model_overview` stop at 100,000 elements and report truncation, so Revit no longer freezes on big federated/IFC models.
- **`get_selected_elements`** returns `staleIds` for elements deleted between selection and retrieval.
- The bake confirmation dialog shows the full code behind **Show details** instead of truncating at 300 characters.

### Docs

- README rewritten in an engineer voice; added the zh-CN mirror; new rvt-mcp product logo and bimwright footer.

## v0.1.2 - Critical tool-logic fixes

### Fixed

- **`operate_element`** — schema enum now matches the handler (`select`, `hide`, `unhide`, `isolate`, `setcolor`); it previously advertised a non-overlapping set.
- **`create_room`** — uses `NewRoom(level, point)` on Revit 2022–2027; the 2023+ path threw a NullReferenceException.
- **`create_surface_based_element`** — returns a clean "No floor/ceiling type loaded" error on empty projects instead of crashing.

Plugin DLLs changed; no breaking changes.

## v0.1.1 - Client wiring, uninstall-all, agent-led install

### Added

- `install.ps1 -WireClient opencode|codex` for scripted MCP client config; `uninstall-all.ps1` for one-pass removal (tool, plugin, client configs, discovery files, cache).
- `AGENTS.md` — agent-readable install guide for 9 MCP clients, with preview / approval / rollback rules.
- Golden snapshot tests for the MCP tool list; response-size observability (`ResponseSizeGuard`).
- Listed on the MCP Registry as `io.github.bimwright/rvt-mcp`; `smithery.yaml` for Smithery.

### Changed

- Repo renamed `bimwright/bimwright` → `bimwright/rvt-mcp`; namespaces `Bimwright.*` → `Bimwright.Rvt.*`.
- README rewrite, Vietnamese mirror `README.vi.md`, plus `SECURITY.md` and `CODE_OF_CONDUCT.md`.

## v0.1.0 - Public launch

- MCP gateway for Autodesk Revit 2022–2027: 28 tools across 10 toolsets.
- Progressive disclosure with `--toolsets` and `--read-only`.
- `batch_execute` with Revit `TransactionGroup` semantics.
- ToolBaker self-evolution (Debug builds only).
- Security: loopback by default, token auth, strict schema validation, path-leak masking.
- Packaging: .NET global tool, per-year plugin ZIPs and `install.ps1`; CI matrix for Revit 2022–2027.
