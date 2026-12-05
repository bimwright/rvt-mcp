# Security hardening live check - 2026-12-05

Native check of the security, transport and reliability hardening merged in PR #92 and PR #93 (CHANGELOG *Unreleased*). This is a scoped live record, not a release certification.

## Tested build

- Source: `master` at `088900f` (includes PR #92 security hardening and PR #93 `--http` removal; earlier pass also checked `ae45544`).
- Gateway: `RvtMcp.Server` built from `088900f` (`2.5.2+088900f8e2ede7e93c7eedb4442c310f07ae5e43`), Release, framework-dependent build output. Not the self-contained Setup package and not an installer upgrade.
- Add-ins: Release builds of the matching TCP and Named Pipe add-in shells from the same commit, deployed by the project's build target. `revit_health` reported matching gateway and add-in build identities (`2.5.2+088900f8e2ede7e93c7eedb4442c310f07ae5e43`) on every tested host.
- Hosts: live Revit sessions covering both transport paths (TCP and Named Pipe), one Windows user (same elevation for baseline checks; elevated gateway vs. normal Revit for the Named Pipe elevation check).
- Models: standard Autodesk sample projects. Write/save checks ran on disposable scratch copies saved into `%TEMP%` so the sample models were not modified.
- Gateway flags: `--toolsets all`. Toolset and read-only gating was checked with short-lived gateways from the same build (see B and D).

## Results

| Area | Check | TCP | Named Pipe |
|---|---|---|---|
| HTTP removal (PR #93) | `RvtMcp.Server.exe --http 8200` | exit `1`, empty stdout, stderr points to `stdio` / proxy | same server |
| A - export paths | Export CSV to an ordinary local folder | written | written |
| A | Output path is the rvt-mcp `rvtmcp.config.json` (`.json` and `.csv`) | refused (protected folder / extension) | refused |
| A | Output path in the user Startup folder (`.csv`) | refused | refused |
| A | `.cmd` output for a CSV export | refused (extension) | refused |
| A | UNC output path (`\\host\share\...`) | refused | refused |
| A | Relative output path | refused | refused |
| A | `revit_list_shared_parameters` with a UNC file | refused | refused |
| A | `revit_workflow_data_roundtrip` with a UNC `import_path` | refused | refused |
| B - config fail-closed | Fresh gateway starts with corrupt `rvtmcp.config.json` | read-only (104 tools; writes/`send_code`/batch/ToolBaker hidden), `revit_health` reports `CONFIG_CORRUPT` | same |
| B | Existing writable gateway sends write after `rvtmcp.config.json` becomes corrupt | refused live by add-in (`CONFIG_CORRUPT`) | same |
| C - ToolBaker | `apply_bake` with traversal name (`../evil_tool`) or DOS reserved name (`con`) | refused (`invalid_payload`) | refused |
| C | `apply_bake` C# payload using `System.Linq.Expressions` + `Queryable.Provider.Execute` | refused (`compile_failed`, `SecurityViolation`) | same |
| C | `apply_bake` runtime preset targeting `send_code_to_revit` | refused (`compile_failed`) | same |
| C | `list_baked_tools` after refused bakes | `0` tools registered | same |
| D - batch | Batch of read subcommands | ran (`ok: true`) | ran (`ok: true`) |
| D | `send_code_to_revit` as a subcommand | refused | refused |
| D | `" apply_bake "` (padded) as a subcommand | refused | refused |
| D | `run_baked_tool` as a subcommand | refused | refused |
| D | Gateway with `--toolsets query,meta`, subcommand `delete_element` | `TOOL_DISABLED`, nothing sent | same |
| D | Gateway with `--read-only` | `revit_batch_execute` not registered | same |
| E - CSV & Save | Import row whose element is in another category (`dry_run: false`) | refused before transaction; other-category element untouched | same |
| E | Import row with fewer cells than the header (`dry_run: true`) | refused | refused |
| E | Live import (`dry_run: false`) with multi-line comma value, formula (`=` / `+`), and `-3500` | applied; read-back matched multi-line value | same |
| E | Re-export after live import | formulas prefixed with `'`, `-3500` kept, multi-line kept as one quoted cell | same |
| E | Re-import of the file just exported (`dry_run: true`) | succeeded, 0 changes | same |
| E | `revit_save_document` on disposable `%TEMP%` scratch copy after live import | `saved: true` (backup created); original sample untouched | same |
| F - IPC | Gateway connects to the add-in, same user and elevation | connected (TCP) | connected (pipe, `CurrentUserOnly`) |
| F | Elevated gateway ("Run as administrator") connects to normal Revit | n/a (TCP does not check owner) | refused (`TARGET_UNAVAILABLE`, `sent: false`, same-elevation guidance) |

After the refused writes and the temporary Group B config-corruption test, `rvtmcp.config.json` was restored and its SHA-256 hash matched the pre-test backup. No test file existed in the Startup folder, and the sample model files were untouched. The delete probe used a non-existent element ID, so it could not change the model even if it had been sent.

## Observations that are not regressions

- The add-in serves one client at a time on both transports. While a main gateway holds the connection, a second gateway's `revit_switch_target(verify=true)` returns `TARGET_BUSY`. Batch refusals happen in the gateway before any send.
- `revit_workflow_data_roundtrip` with `mode=export_then_import` requires `import_path` to exist before the export runs, so the same path cannot be used for both. `v2.5.2` behaves the same way.
- A first category check used a curtain wall hosted in a basic wall; it is category Walls, so the import was correctly accepted. The check was repeated with an element from another category.

## Not run

- ToolBaker startup gate on Revit restart with legacy `baked/registry.json` entries (covered by host-free tests).
- Cross-user Windows sessions (Switch User / RDS) for `Local\` mutex isolation and Named Pipe access across different Windows accounts (covered by host-free tests; same-user UAC elevation mismatch was verified live above).
