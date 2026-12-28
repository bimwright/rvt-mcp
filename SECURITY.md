# Security Policy

## Supported Versions

Security updates are provided for the latest stable release series only. Development builds must be identified by source commit and server/plugin build identity when reporting a problem.

## Threat Model

`rvt-mcp` runs locally only. The MCP server communicates with each in-process Revit plugin over an authenticated localhost transport — **TCP on `127.0.0.1` for Revit 2022–2024** and a **Named Pipe for Revit 2025–2027**. The attack surface is:

- Local processes that can read the discovery files (`%LOCALAPPDATA%\Bimwright\rvt-mcp\revit-<year>-<pid>.json` and legacy `revit-<year>.json`). The session token does not isolate other software running as the same Windows user.
- Local processes that can connect to the TCP port or Named Pipe. On a shared Windows machine (Switch User, Remote Desktop Services), the loopback ports and the `\\.\pipe\` namespace are machine-wide, so this includes processes of other signed-in users.
- Code executed via `revit_send_code_to_revit` (wire command `send_code_to_revit`) or materialized by the ToolBaker engine.
- Content that comes from a model or a file: parameter values exported to CSV, and CSV/JSON files imported by `revit_workflow_data_roundtrip`.

## Mitigations in place

### Per-session token authentication
- Each Revit session generates a 32-byte cryptographic random token.
- Token is persisted alongside port/pipe info in the discovery file.
- Every request must include the valid token — otherwise rejected.
- Constant-time string comparison prevents timing attacks.

### Discovery file ACL
- Discovery files are ACL-restricted to the current Windows user (best-effort).
- Disables inheritance, grants `FullControl` only to the current SID.
- Falls back to token-only defense if ACL fails (logged via Debug output).

### Input validation and transport limits
- `--target` validated: `auto`, a 4-digit calendar year (`2022`–`2027`), `pid:<n>`, or `id:revit-<year>-<pid>`. Legacy R-codes are rejected.
- Handler parameters validated via `SchemaValidator` before dispatch.
- Both TCP and Named Pipe enforce a 1 MiB line size limit per message, a rate limit of 20 requests per 10 seconds per connection, and idle connection timeouts (15s pre-auth, 120s idle when no request is in flight).
- Response size is capped via `--max-response-bytes` (default 1 MiB).
- `PathAllowlist` enforces directory-boundary checks for capture and toast file paths.

### File paths supplied by the caller
- Export, import, shared-parameter, family and workflow tools check every caller path with `ExportPathPolicy` before Revit touches it.
- Paths must be drive-rooted. UNC (`\\server\share`), device and extended (`\\?\`, `\\.\`), wildcard and alternate-data-stream paths are rejected, which also prevents outbound SMB/NTLM authentication from a path argument. Mapped drive letters stay allowed.
- Symbolic links and directory junctions anywhere on the path are rejected, including dangling ones. The path is resolved to its final form (subst drives, 8.3 short names) before it is checked.
- Writes into protected folders are rejected: `%LOCALAPPDATA%\Bimwright` (configuration, discovery files, logs), Revit add-in and Autodesk ApplicationPlugins folders, Startup folders, Windows and Program Files, MCP client configuration folders (`.claude`, `.cursor`, `.codex`, `.gemini`, Claude app data) and `.ssh`.
- Each tool accepts only its expected file extensions.

### Configuration file
- If `rvtmcp.config.json` exists but cannot be read or parsed, the server and the plug-in start **fail-closed**: read-only, with `send_code` and ToolBaker disabled. They do not fall back to defaults. `revit_health` reports `config.code = "CONFIG_CORRUPT"` until the file is repaired or removed.

### CSV export and import
- CSV files are written and read per RFC 4180. A line break inside a quoted value stays inside that value, so a multi-line parameter cannot add rows on import. Unterminated quotes, empty or duplicate headers, and rows whose column count differs from the header reject the whole file.
- `revit_workflow_data_roundtrip` import changes only instances of the requested category: element types, other categories and two rows targeting one element fail validation before any transaction starts. Import files are limited to 64 MiB.
- CSV written by `revit_export_elements_data`, `revit_workflow_data_roundtrip` and `revit_workflow_takeoff_report` prefixes `'` to cells that a spreadsheet would read as a formula (`=`, `@`, or `+`/`-` not followed by a valid number). Signed numbers such as `-3500` stay unchanged. `revit_export_schedule_csv` uses Revit's own schedule export and is not changed.

### Shared-machine isolation
- Discovery and log locks use per-session `Local\` mutex names, so another Windows session cannot hold or block them.

### Secret masking
- `SecretMasker` redacts API keys, Bearer tokens, PEM private key blocks (multiline, JSON-escaped, and truncated), passwords, the session `auth_token`/`token`, and `secret`/`access_token`/`refresh_token`/`client_secret` values in log output, reports, toast text, failure records and bake redaction.
- Patterns: `sk-*`, `AKIA*`/`ASIA*`, `gh[pousr]_*`/`github_pat_*`, `-----BEGIN ... PRIVATE KEY-----` blocks, `Bearer *`, `authorization:`, `api_key=`, `password=`.
- `ErrorSanitizer` strips Windows/UNC/Unix-home absolute paths from errors sent to the model and from shared diagnostic logs (`rvt-mcp.log`) — filenames preserved. See [PRIVACY.md](PRIVACY.md) for local storage and outbound update-check controls.

### Network binding
- TCP listener: `127.0.0.1` only (not `0.0.0.0`).
- Named Pipe: local machine scope, restricted to the current Windows user (`PipeOptions.CurrentUserOnly` + `FirstPipeInstance`), rejecting remote SMB clients and verifying the target server PID before sending the session token.
- The MCP server also opens the pipe with `PipeOptions.CurrentUserOnly` and identification-only impersonation, so it connects only to a pipe owned by its own user and elevation level, and the pipe server cannot impersonate it. An elevated process owns objects as `BUILTIN\Administrators`: run Revit and the MCP client at the same elevation (both normal, or both "Run as administrator"). A mismatch returns `TARGET_UNAVAILABLE` and nothing is sent.
- TCP (Revit 2022–2024): the server does not check which process owns the loopback port before sending the session token. The port is assigned by the OS and published only in the user's ACL-protected discovery file. On shared multi-user machines, prefer Revit 2025–2027 (Named Pipe).
- MCP client transport: **stdio only** (no HTTP server listener; `--http` has been removed and exits with an error).
- Any non-localhost plugin bind requires explicit `BIMWRIGHT_ALLOW_LAN_BIND=1` opt-in.

### Dynamic code paths (`revit_send_code_to_revit`, ToolBaker)
- `revit_send_code_to_revit` is on the default `meta` surface (hidden and blocked by `--read-only` or `--disable-send-code` / `BIMWRIGHT_ENABLE_SEND_CODE=0`) and executes through the same local authenticated MCP channel as the rest of the Revit tools.
- ToolBaker (`revit_run_baked_tool` and the bake suggestion tools) and adaptive bake (`apply_bake` and the opt-in usage recording behind suggestions) are gated independently via `--disable-toolbaker` and `--disable-adaptive-bake` (both are also disabled under `--read-only`). Adaptive bake is off by default; the suggestion tools stay registered with the `toolbaker` toolset either way, but bake nothing while it is off. `--disable-toolbaker` does **not** disable `revit_send_code_to_revit`; combine `--disable-send-code --disable-toolbaker` (or use `--read-only`) when a host profile must not expose any dynamic-code execution.
- `revit_batch_execute` checks every sub-command before anything is sent to Revit: it must belong to a tool that the session's `--toolsets`, `--read-only` and `--disable-*` settings expose, otherwise the whole batch is rejected (`TOOL_DISABLED`), even with `continueOnError`. It also blocks `send_code_to_revit`, `run_baked_tool`, `apply_bake`, `open_model`, save/checkpoint commands, code-module commands, `report_task_result` and baked tools; the plug-in repeats the session policy check for each sub-command. ToolBaker runtime presets/macros cannot target `send_code_to_revit` or other restricted commands.
- Baked tools are compiled only when ToolBaker is enabled and the session is not read-only or `CONFIG_CORRUPT`; at Revit startup the plug-in skips loading and compiling them otherwise. Baked tool names must match `[a-z][a-z0-9_]{2,63}` (no device names or path characters), and their files must stay inside the baked-tools folder.
- The ToolBaker compiler policy allows only LINQ-to-Objects (`System.Linq.Enumerable` and its result types) and rejects `System.Linq.Expressions`, `Queryable`/`IQueryProvider` and Parallel LINQ, which could otherwise reach blocked APIs.
- ToolBaker bakes require user approval per tool and operate under the host Revit process trust boundary. Treat `revit_send_code_to_revit` and baked tools as trusted-operator-only.
- CLI flags on `RvtMcp.Server.exe` (`--read-only`, `--disable-send-code`, `--disable-toolbaker`, `--disable-adaptive-bake`) are forwarded to the plugin per session and can tighten (never relax) the plugin's own configuration; to lock down the plugin host itself against direct local same-user connections, set the corresponding policy in `rvtmcp.config.json` or Revit's process environment.
- **Call logging & TTL `send_code` journal:** Call logging is off by default (`--enable-call-log`). When `persistSendCodeBodies` is explicitly enabled (requires call-log ON), redacted code bodies are written under `%LOCALAPPDATA%\Bimwright\rvt-mcp\send-code-journal.jsonl` for a configurable window of **1 hour to 14 days** (default 4 hours via `--persist-send-code-bodies-for`), and purged **7 days** after expiration or disablement unless `BIMWRIGHT_KEEP_ALL_LOGS=1` is set (which skips automatic log/journal/report deletion without changing the recording window). Protect local account access to prevent unauthorized reading of local log files.

## Reporting a vulnerability

**Please do not open a public GitHub issue for security-sensitive reports.**

Report vulnerabilities privately using [GitHub Private Vulnerability Reporting](https://github.com/bimwright/rvt-mcp/security/advisories/new) (Security tab → Report a vulnerability).

Include:
- Version and build identity (server + plugin) and Revit year.
- Reproduction steps.
- Impact assessment (local vs remote, auth required, user interaction).

Do not publish proof-of-concept exploits in public channels until a fix has shipped.

## Disclosure timeline

- Acknowledgement within 72 hours of report.
- Assessment + fix target within 14 days for high-severity issues (auth bypass, RCE).
- Coordinated disclosure via GitHub Security Advisory with CVE assignment where applicable.

Solo-maintained project — timelines are best-effort, not contractual.
