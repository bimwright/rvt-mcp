# Security Policy

## Supported Versions

Security updates are provided for the latest stable release series only. Development builds must be identified by source commit and server/plugin build identity when reporting a problem.

## Threat Model

`rvt-mcp` runs locally only. The MCP server communicates with each in-process Revit plugin over an authenticated localhost transport — **TCP on `127.0.0.1` for Revit 2022–2024** and a **Named Pipe for Revit 2025–2027**. The attack surface is:

- Local processes that can read the discovery files (`%LOCALAPPDATA%\Bimwright\rvt-mcp\revit-<year>-<pid>.json` and legacy `revit-<year>.json`). The session token does not isolate other software running as the same Windows user.
- Local processes that can connect to the TCP port or Named Pipe.
- Code executed via `revit_send_code_to_revit` (wire command `send_code_to_revit`) or materialized by the ToolBaker engine.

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
- `--http` port validated: 1–65535, numeric only.
- `--target` validated: `auto`, a 4-digit calendar year (`2022`–`2027`), `pid:<n>`, or `id:revit-<year>-<pid>`. Legacy R-codes are rejected.
- Handler parameters validated via `SchemaValidator` before dispatch.
- Both TCP and Named Pipe enforce a 1 MiB line size limit per message, a rate limit of 20 requests per 10 seconds per connection, and idle connection timeouts (15s pre-auth, 120s idle when no request is in flight).
- Response size is capped via `--max-response-bytes` (default 1 MiB).
- `PathAllowlist` enforces directory-boundary checks for capture and toast file paths.

### Secret masking
- `SecretMasker` redacts API keys, Bearer tokens, and passwords in log output.
- Patterns: `sk-*`, `Bearer *`, `authorization:`, `api_key=`, `password=`.
- `ErrorSanitizer` strips Windows/UNC/Unix-home absolute paths from errors sent to the model — filenames preserved.

### Network binding
- TCP listener: `127.0.0.1` only (not `0.0.0.0`).
- Named Pipe: local machine scope, restricted to the current Windows user (`PipeOptions.CurrentUserOnly` + `FirstPipeInstance`), rejecting remote SMB clients and verifying the target server PID before sending the session token.
- HTTP SSE path: `127.0.0.1` only, middleware rejects non-localhost `Host` headers.
- Any non-localhost plugin bind requires explicit `BIMWRIGHT_ALLOW_LAN_BIND=1` opt-in.

### Dynamic code paths (`revit_send_code_to_revit`, ToolBaker)
- `revit_send_code_to_revit` is on the default `meta` surface (hidden and blocked by `--read-only` or `--disable-send-code` / `BIMWRIGHT_ENABLE_SEND_CODE=0`) and executes through the same local authenticated MCP channel as the rest of the Revit tools.
- ToolBaker (`revit_run_baked_tool`) and adaptive bake (`apply_bake`, suggestion tools) are gated independently via `--disable-toolbaker` and `--disable-adaptive-bake` (both are also disabled under `--read-only`). `--disable-toolbaker` does **not** disable `revit_send_code_to_revit`; combine `--disable-send-code --disable-toolbaker` (or use `--read-only`) when a host profile must not expose any dynamic-code execution.
- `revit_batch_execute` blocks `send_code_to_revit`, `run_baked_tool`, `apply_bake`, and baked tools; ToolBaker runtime presets/macros cannot target `send_code_to_revit` or other restricted commands.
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
