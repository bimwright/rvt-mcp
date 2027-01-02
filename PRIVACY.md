# Privacy and Data Notice

`rvt-mcp` is a local-only, open-source Model Context Protocol (MCP) gateway for Autodesk Revit 2022-2027, maintained as an independent open-source project by BIMwright.

## Summary

- **No telemetry or analytics:** `rvt-mcp` does not collect usage metrics, crash reports, license pings, account identifiers, or model contents. BIMwright operates no cloud relay or backend server for `rvt-mcp`.
- **One outbound network destination (GitHub release checks, default ON, opt-out supported):** The only outbound HTTP requests `rvt-mcp` makes go to `https://api.github.com/repos/bimwright/rvt-mcp/...` to check whether a newer stable release is available.
- **Local storage only:** Configuration, session discovery files, local change history, failure ledgers, reports, logs, and optional journals stay under your own Windows user profile (`%LOCALAPPDATA%\Bimwright\rvt-mcp\`) and your Revit model folders (for opt-in checkpoints).
- **AI client boundary:** Any BIM model data read by `rvt-mcp` tools is returned to the MCP client (AI app) you connect. Transmission of that data to an LLM provider is controlled solely by your AI app and its provider terms.

## Outbound Network Activity

By default, `rvt-mcp` checks GitHub's public REST API for stable releases through two paths:

1. **Revit add-in (`RvtMcp.Plugin`):** While MCP is switched ON in Revit, sends `GET https://api.github.com/repos/bimwright/rvt-mcp/releases/latest` (`User-Agent: rvt-mcp-update-check`, no auth headers, no model or user identifiers) at most once every **24 hours** while idle, and with a **4-hour** cooldown when you open History or Reports. Failures are silent and cached in `update-check.json`.
2. **MCP server (`RvtMcp.Server`):** Offline by default. Sends `GET https://api.github.com/repos/bimwright/rvt-mcp/releases/latest` (plus tag metadata endpoints `/git/ref/tags/<tag>` and `/git/tags/<sha>`) with `User-Agent: rvt-mcp/<version>` only when an AI client calls `revit_health(check_updates=true)`.

GitHub receives the standard HTTPS connection metadata (your public IP address, request timestamp, and User-Agent header) under GitHub's own privacy statement.

### How to Disable All Update Checks

To disable GitHub release checks across **both** the MCP server and the Revit add-in at the same time:

- **Shared config file (recommended):** Add `"disableUpdateCheck": true` to `%LOCALAPPDATA%\Bimwright\rvt-mcp\rvtmcp.config.json`, then restart your MCP client (the add-in reads the setting automatically).
- **Windows environment variable:** Set `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` (also accepts `true` or `yes`) in your Windows user or system environment so both `Revit.exe` and `RvtMcp.Server.exe` inherit it.
- **Server-only CLI / client env:** Pass `--disable-update-check` to `RvtMcp.Server.exe`, or set `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` in your MCP client's server `env` block (note: MCP client `env` blocks reach the server process only, not `Revit.exe`).

Precedence follows standard `rvt-mcp` configuration rules: **CLI** (`--disable-update-check` / `--enable-update-check`) > **environment** (`BIMWRIGHT_DISABLE_UPDATE_CHECK`) > **JSON** (`disableUpdateCheck`). When disabled, `revit_health(check_updates=true)` makes no network request and reports `update.reason = "disabled_by_config"` and `update_guidance.mode = "disabled"`.

## Local Data Stored on Your PC

All runtime files live under `%LOCALAPPDATA%\Bimwright\rvt-mcp\` unless noted otherwise. None of these files are uploaded by `rvt-mcp`.

| Location | Default | What is stored | Retention and controls |
|---|---|---|---|
| `rvtmcp.config.json` | Always | User settings, UI language, optional `reportsShareFrom` display name if entered in Reports Share dialog | Kept until edited or purged |
| `revit-<year>-<pid>.json` (and legacy `revit-<year>.json`) | While Revit MCP is ON | Local PID, port or Named Pipe name, process start time, per-session random auth token (ACL-restricted to current Windows user) | Removed on clean shutdown; stale files cleaned up |
| `update-check.json` | When update check is ON | Last check timestamp, latest release tag/URL, skipped version | Overwritten in place |
| `projects\*.db` and identity catalog | ON (`enableChangeHistory`) | Per-model SQLite change history: Windows username (`Environment.UserName`), computer name (`Environment.MachineName`), local/central model paths, Windows file fingerprints, changed element IDs, user-recorded change reasons, and redacted parameter before/after values | Disable recording with `--disable-change-history`, `BIMWRIGHT_ENABLE_CHANGE_HISTORY=0`, or `"enableChangeHistory": false`; see [docs/change-tracking.md](docs/change-tracking.md) |
| `failures.db` and `failure-backups\` | ON | Local Revit warning/error/dialog ledger: Revit username (`Application.Username`), Windows username (`Environment.UserName`), model identity, redacted failure diagnostics | Manage or reset in Revit -> **Issues**; see [docs/controlled-failures.md](docs/controlled-failures.md) |
| `documents\sync-approvals.json` | Only after you choose an **Always allow** option for a sync | Standing permission for `revit_save_sync(action="sync")`, for one project (model title, central file name and Windows file fingerprint, no full path) or for all projects: grant time, MCP client name, Windows username (`Environment.UserName`) and Revit username (`Application.Username`) | Kept until you edit or delete the file, which revokes the permission; see [docs/document-lifecycle.md](docs/document-lifecycle.md) |
| `reports\` | When agent sends reports | Local clickable agent reports shown in Revit Reports window | Pruned after 30 days (`reportRetentionDays`) unless `BIMWRIGHT_KEEP_ALL_LOGS=1` |
| `report-media\` | When agent reports include images | Content-addressed PNG/JPEG report attachments and thumbnails (`report-media\<report_id>\`), temporary thumbnails (`report-media\temp\`), and transient upload staging (`report-media\staging\`) | Global FIFO quota 500 MiB (`reportMediaMaxMb`, 50-4096 MiB); temp thumbnails 7-day TTL / 50 MiB FIFO; orphans older than 5 minutes swept unless `BIMWRIGHT_KEEP_ALL_LOGS=1` |
| `rvt-mcp.log` and `rvt-mcp.log.1` | Always | Shared gateway/add-in diagnostics; secrets (`SecretMasker`) and absolute user/UNC paths (`ErrorSanitizer`) are redacted before writing | 10 MiB active + 10 MiB backup (unless `BIMWRIGHT_KEEP_ALL_LOGS=1`) |
| `mcp-calls.jsonl`, `journal\*.jsonl`, `send-code-journal.jsonl` | **OFF** | Opt-in tool-call parameters/results (`--enable-call-log`) and redacted C# script bodies (`--persist-send-code-bodies`, TTL 1h-14d) | 30 days / 100 MiB per group; body journal purged 7 days after expiry (unless `BIMWRIGHT_KEEP_ALL_LOGS=1`) |
| `usage.jsonl`, `bake-audit.jsonl`, `baked\` | **OFF** (adaptive bake) | Opt-in ToolBaker usage records (`--enable-adaptive-bake`) and user-approved personal baked tools | 30 days / 100 MiB for logs; baked tools stay until deleted |
| `spill\` | On oversized outputs | Temporary spill files for large read or script outputs | Auto-deleted after 36 hours (`--spill-retention-hours`) |
| `captures\` | On capture/preview | View images exported by `revit_capture_view_image` or `revit_preview_changes` | Pruned per retention policy unless `BIMWRIGHT_KEEP_ALL_LOGS=1` |
| `skills\`, `code-modules\` | When user saves them | Local user-created skills and C# helper modules | Kept until deleted |
| Model checkpoint folder (next to model) | Opt-in (`revit_save_checkpoint`) | Local `.rvt` checkpoint copy and metadata sidecar including Revit username (`Application.Username`) and Revit year | Managed by `revit_manage_checkpoints` |

### Deleting Local Data

To remove all local `rvt-mcp` data:

- **Windows Setup uninstaller:** Open **Windows Settings -> Apps -> Installed apps -> rvt-mcp -> Uninstall** and choose **Delete them as well** (or pass `/PURGE` silently).
- **PowerShell script:** Run `uninstall-all.ps1 -Purge`.
- **Manual cleanup:** Close Revit and your MCP clients, then delete `%LOCALAPPDATA%\Bimwright\rvt-mcp\`. Your Revit `.rvt` project files are never modified by uninstallation.

## Third-Party AI Clients and Legal Compliance Responsibility

`rvt-mcp` runs strictly on your local machine and acts as a bridge between Autodesk Revit and the MCP client you choose (such as Claude, Codex, Antigravity, or a local LLM client).

- **Outbound model data is controlled by your AI client:** When you ask an AI client to inspect views, schedules, parameters, rooms, or families, the tool results returned by `rvt-mcp` are sent by your AI client to your configured LLM provider, which may process data outside your country.
- **User and organizational compliance (including Vietnam regulations):** If you use `rvt-mcp` on projects containing personal data, proprietary/regulated building information, or public/critical infrastructure models, you are responsible for ensuring compliance with applicable laws and contractual obligations before connecting a cloud AI provider. For users in Vietnam, this includes evaluating:
  - Cross-border personal data transfer and data-controller obligations under the **Law on Personal Data Protection No. 91/2025/QH15** (and implementing decrees such as Decree 356/2025/ND-CP).
  - Core and important data classification and cross-border transfer controls under the **Law on Data No. 60/2024/QH15** (and Decision 20/2025/QD-TTg).
  - Human-in-the-loop oversight and professional engineering accountability for AI-assisted design/construction workflows under the **Law on Artificial Intelligence No. 134/2025/QH15** (and Decision 33/2026/QD-TTg).
- **Built-in risk-reduction controls:** Use `--read-only` to prevent model writes and exports, `--disable-send-code` to block arbitrary C# execution, `"disableUpdateCheck": true` for air-gapped environments, and consider a self-hosted/local LLM endpoint when project data must not leave your network.

## Related Documents

- [SECURITY.md](SECURITY.md): Threat model, token authentication, path policies, and secret masking.
- [docs/safety.md](docs/safety.md): Permissions, 108-tool read-only allowlist, target/document pinning, and `revit_health`.
- [docs/configuration.md](docs/configuration.md): Full CLI, environment variable, and `rvtmcp.config.json` reference.
- [docs/change-tracking.md](docs/change-tracking.md): Local change history and identity catalog details.
- Website privacy policy (for `bimwright.dev` and feedback submissions): https://bimwright.dev/privacy
