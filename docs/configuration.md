# Configuration, Response Budgets, and Logging

All per-user configuration, discovery files, logs, spill artifacts, and ToolBaker data live under:

`%LOCALAPPDATA%\Bimwright\rvt-mcp\`

Precedence (highest wins): **CLI flags** > **environment variables (`BIMWRIGHT_*`)** > **`%LOCALAPPDATA%\Bimwright\rvt-mcp\rvtmcp.config.json`**.

After changing server flags or `rvtmcp.config.json`, restart the MCP client connection so it picks up the updated tool list.

## Settings Reference

| Setting | CLI | Env | JSON |
|---|---|---|---|
| Target selector | `--target 2024` / `--target pid:12345` | `BIMWRIGHT_TARGET` | `target` |
| Toolsets | `--toolsets query,create` | `BIMWRIGHT_TOOLSETS` | `toolsets` |
| Read-only | `--read-only` | `BIMWRIGHT_READ_ONLY=1` | `readOnly` |
| `send_code` | `--enable-send-code` / `--disable-send-code` | `BIMWRIGHT_ENABLE_SEND_CODE` | `enableSendCode` |
| User-saved skills (default on; off stops serving and editing them, files stay on disk) | `--enable-user-skills` / `--disable-user-skills` | `BIMWRIGHT_ENABLE_USER_SKILLS` | `enableUserSkills` |
| Call log | `--enable-call-log` / `--disable-call-log` | `BIMWRIGHT_ENABLE_CALL_LOG` | `enableCallLog` |
| Warning policy (default `rollback`) | `--warning-policy rollback\|accept-and-log` | `BIMWRIGHT_WARNING_POLICY` | `warningPolicy` |
| Failure element index limit (default `200000`, `1`-`5000000`) | `--failure-element-index-limit <n>` | `BIMWRIGHT_FAILURE_ELEMENT_INDEX_LIMIT` | `failureElementIndexLimit` |
| Change history (default ON) | `--enable-change-history` / `--disable-change-history` | `BIMWRIGHT_ENABLE_CHANGE_HISTORY` | `enableChangeHistory` |
| Response guard | `--enable-response-guard` / `--disable-response-guard` | `BIMWRIGHT_ENABLE_RESPONSE_GUARD` | `enableResponseGuard` |
| Warn bytes | `--response-warn-bytes` | `BIMWRIGHT_RESPONSE_WARN_BYTES` | `responseWarnBytes` |
| Strong warn bytes | `--response-strong-warn-bytes` | `BIMWRIGHT_RESPONSE_STRONG_WARN_BYTES` | `responseStrongWarnBytes` |
| Budget bytes | `--response-budget-bytes` | `BIMWRIGHT_RESPONSE_BUDGET_BYTES` | `responseBudgetBytes` |
| Transport cap | `--max-response-bytes` | `BIMWRIGHT_MAX_RESPONSE_BYTES` | `maxResponseBytes` |
| Spill retention (default 36 h) | `--spill-retention-hours <n>` | `BIMWRIGHT_SPILL_RETENTION_HOURS` | `spillRetentionHours` |
| Agent report retention (default 30 days) | - | - | `reportRetentionDays` |
| Agent report active media quota (default 500 MiB, `50`-`4096`) | `--report-media-max-mb <n>` | `BIMWRIGHT_REPORT_MEDIA_MAX_MB` | `reportMediaMaxMb` |
| Keep all logs (default off; gateway and Revit process) | - | `BIMWRIGHT_KEEP_ALL_LOGS=1` | - |
| Disable GitHub release update checks (server and plugin; default off) | `--disable-update-check` / `--enable-update-check` | `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` | `disableUpdateCheck` |
| Disable Revit modal-dialog Win32 window probe (plugin; default on) | - | `BIMWRIGHT_RVT_WINDOW_PROBE=0` | - |
| LAN bind (plugin) | - | `BIMWRIGHT_ALLOW_LAN_BIND=1` | `allowLanBind` |
| Extra folders for `revit_capture_view_image` (plugin; default none) | - | `BIMWRIGHT_CAPTURE_ROOTS=D:\Out;E:\Shots` | `captureRoots` |
| Remember MCP On/Off at startup (plugin; default on) | ribbon **MCP: ON / OFF** | `BIMWRIGHT_AUTO_START_TRANSPORT=0/1` | `autoStartTransport` |
| ToolBaker surface | `--enable-toolbaker` / `--disable-toolbaker` | `BIMWRIGHT_ENABLE_TOOLBAKER` | `enableToolbaker` |
| Adaptive bake (default off; records local usage for bake suggestions; the suggestion tools register with `toolbaker` either way, see [bake.md](bake.md)) | `--enable-adaptive-bake` / `--disable-adaptive-bake` | `BIMWRIGHT_ENABLE_ADAPTIVE_BAKE=1` | `enableAdaptiveBake` |
| Cache `send_code` bodies (bake clusters) | `--cache-send-code-bodies` / `--no-cache-send-code-bodies` | `BIMWRIGHT_CACHE_SEND_CODE_BODIES=1` | `cacheSendCodeBodies` |
| Experimental `revit_preview_changes` (default off; listed only when on, even with `--toolsets all`; Settings -> General -> **Preview changes as images**; restart the MCP client to apply) | `--enable-preview-changes` / `--disable-preview-changes` | `BIMWRIGHT_ENABLE_PREVIEW_CHANGES=1` | `enablePreviewChanges` |
| Persist `send_code` journal | `--persist-send-code-bodies` / `--no-persist-send-code-bodies` | `BIMWRIGHT_PERSIST_SEND_CODE_BODIES=1` | `persistSendCodeBodies` |
| Journal TTL (1h-14d) | `--persist-send-code-bodies-for 4h` | `BIMWRIGHT_PERSIST_SEND_CODE_BODIES_TTL` | `persistSendCodeBodiesUntil` |
| Completion toast (default on) | ribbon **Toast** | `BIMWRIGHT_ENABLE_TOAST=0` | `enableToast` |
| Toast branding (default off, saved) | Settings -> Toast -> **Show branding** | - | `showBranding` |
| Pause toasts for today (every Revit, until local midnight) | toast card / Settings -> Toast -> **Pause for today** | - | `toastSnoozedDate` |
| Toast idle duration (default 20 s) | Settings -> Toast -> **Idle duration** | - | `toastIdleSeconds` |
| Toast position (default top-left, no drag; saved) | Settings -> Toast -> alignment, drag, **Reset position** | - | `toastHorizontalAlign`, `toastVerticalAlign`, `toastDragEnabled`, `toastDragOffset` |
| UI language (add-in) | ribbon **Language** | `BIMWRIGHT_UI_LANGUAGE` | `uiLanguage` |

## Response Guard and Spill Artifacts

The response guard defaults **on**:

- UTF-8 warning at **65,536 bytes** (64 KiB)
- Strong warning above **262,144 bytes** (256 KiB)
- Enforcement budget at **716,800 bytes** (~700 KiB)
- Transport ceiling at **1,048,576 bytes** (1 MiB)

JSON escaping and MCP content/metadata are measured at the server. Oversized reads return `RESPONSE_TOO_LARGE` with command-specific narrowing guidance; completed writes return a compact summary.

Eight approved bulk tools support `output=inline|file` into `%LOCALAPPDATA%\Bimwright\rvt-mcp\spill\`. Oversized `revit_send_code_to_revit` and `revit_run_baked_tool` output auto-spills to a local file with `mutation_applied: null` - inspect the file instead of rerunning the command.

Spill files are kept **36 hours** by default (`--spill-retention-hours`, 1-8760; an invalid value falls back to 36). Age is the only reason to delete a spill file; no file-count cap removes a younger file. Turning the guard off leaves the transport cap active. Byte limits must be integers >= 1024 ordered `warn <= strong <= budget <= max`.

## Argument Validation

A call missing a required parameter does not run. It returns `INVALID_ARGUMENT` with `invalid_arguments` (`missing`, `unknown` with `did_you_mean`, `received`, `expected`). Parameter names are case-sensitive; some tools use `snake_case` while others use `camelCase`.

Unknown keys on non-read-only tools - and unknown keys targeting safety or scope parameters (`dryRun`, `confirm`, `scope`, `viewId`, etc.) on any tool, including inside `revit_batch_execute` sub-commands - are rejected with `INVALID_ARGUMENT` before execution so a misspelled preview or scope flag can never trigger an unintended mutation. Ordinary unknown keys on read-only tools still run and are listed under `_ignored_arguments`.

## Warning Policy, Change History, and Logs

- **Warning policy:** Current transaction warnings default to `rollback`. An explicit `accept-and-log` policy is available in **Settings -> General -> Safety**, JSON, environment, or CLI. Settings changes use **Apply / Discard** and apply to the next MCP call without retrying earlier calls. Only an explicit client CLI or environment policy overrides the host's per-call setting. See [controlled-failures.md](controlled-failures.md).
- **Change history:** Reports `_changes` and local per-model `_history` by default independently of call logs. Use `--disable-change-history` to disable recording. See [change-tracking.md](change-tracking.md).
- **Call logs and journals:** `send_code` defaults **on** independently of ToolBaker; call-log defaults **off**. Call-log off suppresses the server journal, plugin `mcp-calls.jsonl`, and `send_code` body journal; in-memory History remains available. Body journaling requires both call-log on and its separate TTL opt-in (1h, 4h, 8h, 12h, 24h, 2d, 7d, 14d in Settings; default 4h; saved as `persistSendCodeBodiesHours`, 1-336). ToolBaker `usage.jsonl` follows adaptive-bake settings.
- **Diagnostics and retention:** Gateway and Revit add-ins share `%LOCALAPPDATA%\Bimwright\rvt-mcp\rvt-mcp.log` (10 MiB plus one 10 MiB backup, bounded background queue; secrets and absolute paths are masked before writing). Call logs, daily journals, `send_code` journals, usage, and bake audit records each retain at most **30 days / 100 MiB per group** and rotate before 5 MiB or at UTC day rollover. Usage analysis covers at most 21 days and 5,000 recent records. Legacy `revit-mcp.log`, `debug.log`, and `baked/compile-refs.log` retain only a 64 KiB tail. See [PRIVACY.md](../PRIVACY.md) for the full local data inventory and update-check opt-out details.
- **`BIMWRIGHT_KEEP_ALL_LOGS=1`** (also `true`, `yes`, or `on`): Set in both gateway and Revit process environments to skip automatic deletion of logs, journals, diagnostics, agent reports, generated captures, and Issues -> Reset backups beyond the newest five. Files still rotate to timestamped archives and disk use becomes unbounded. Spill files, checkpoints, discovery files, and explicit deletions are unchanged.

## Add-in Startup and Third-Party MCP Detection

- The ribbon **MCP: ON / OFF** toggle saves its last successful state as `autoStartTransport` in `rvtmcp.config.json` (shared across Revit versions for the current Windows user; unset defaults to On). `BIMWRIGHT_AUTO_START_TRANSPORT` in the Revit process environment overrides the saved value on launch.
- If another third-party MCP add-in is detected for that Revit version, `rvt-mcp` starts **Off** even when the saved state or environment requests On (Autodesk's official Revit MCP is exempt). Clicking the ribbon toggle to start manually shows a localized modal notice with the count of third-party MCP add-ins; acknowledging it allows startup.
