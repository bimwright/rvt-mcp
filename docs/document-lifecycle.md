# Document lifecycle: save, sync and checkpoints

This guide describes the current development source. `revit_save_sync` replaces `revit_save_document`, which releases up to v2.6.1 have; that tool could not synchronize.

Use `revit_get_document_state` before saving and follow the returned `policy`. A save overwrites the working file; create a checkpoint only before risky work, with the user's approval, or at handover. Ask the user before pruning or restoring a checkpoint. At the end of the work, report any changes that remain unsaved or, for a workshared local file, unsynchronized.

## Tools and availability

| Tool | Toolset | Effect |
| --- | --- | --- |
| `revit_get_document_state` | `meta` | Read the active document or all open documents and the active document's policy. |
| `revit_save_sync` | `documents` | `action="save"`: save the active document, overwriting its working file. `action="save_as"`: save it to a new file. `action="sync"`: synchronize a workshared local copy with its central model. |
| `revit_save_checkpoint` | `documents` | Save the active document if modified, then make a verified file copy and add it to the checkpoint index. |
| `revit_manage_checkpoints` | `documents` | List, prune or restore checkpoints of the active document. |

The `documents` toolset is off in bare server defaults. Enable `--toolsets all`, or include both `meta` and `documents` in an explicit toolset list; selecting `documents` alone does not include the state tool. An installed configuration may already select `all`. `--read-only` keeps the state tool when `meta` is enabled, but removes all three `documents` tools, including the list action. The three `documents` commands must be called directly: `revit_batch_execute` refuses them, including `manage_checkpoints` with `action="list"`.

`revit_save_sync` and `revit_save_checkpoint` take `allow_format_upgrade` (default `false`) and `timeout_seconds` (1-900, default 600). `revit_save_sync` also takes `action` (default `save`), `save_as_path`, `comment` and `relinquish_user_worksets`; an argument that does not belong to the chosen action is refused with `INVALID_ARGUMENT`. `revit_manage_checkpoints` takes the same `timeout_seconds`, because a restore copies the whole model file. A caller timeout can occur while Revit is still processing the operation. Inspect its operation receipt and `revit_get_operation_status` before deciding what to do; do not blindly retry a save.

## Inspecting a document

`scope="active"` is the default. `scope="all"` lists the documents open in the selected Revit instance, excluding documents loaded only as links. At Revit Home, an empty `documents` array is a valid result. The top-level `policy`, when available, applies to the active document.

Each document normally includes its title, path, `document_id`, active/family/modified flags, mode, saved format, host year, upgrade and read-only state, file size and free space. `file_version` compares the in-memory and on-disk `number_of_saves`. Both `version_guid` values are returned for reference only: Revit changes the in-memory GUID on every edit and when it opens an older file format, so a GUID difference is normal.

| Status | Meaning |
| --- | --- |
| `in_sync` | The save counts match, whether or not the GUIDs do. |
| `changed_on_disk` | The disk save count differs from memory in **either direction**, including replacement by an older file. Save and checkpoint are blocked. |
| `missing_on_disk` | The file with a local path is no longer present. |

Unavailable observations remain unknown rather than being guessed. Check the document's `warnings`, `mode_error` and checkpoint status. If the checkpoint index mutex is busy, that document has `checkpoints.index_status="busy"`, with unknown summary values; other documents still appear. Other per-document read failures are returned as an item with `error="DOCUMENT_STATE_UNAVAILABLE"` and best-effort `title`, `path` and `is_active`; these fields can be `null` when they could not be established. Inspect that item rather than assuming its state. An unreadable index has `index_status="unreadable"`; an index not yet created has `index_status="not_created"`.

## Modes and save policy

| Mode | `save` and `save_as` | `sync` | Checkpoint / manage |
| --- | --- | --- | --- |
| `local_file` | Save a non-workshared `.rvt` at its existing path, or continue as a new `.rvt` with `save_as`. | No central model. | Supported. |
| `template` | A `.rte` opened for editing. Saving in place is refused so the template is never overwritten; save it as a new `.rvt` with `save_as`. Saving the template itself is left to the user in Revit. | No central model. | Not supported. |
| `family` | Save a family at its existing path, or continue as a new `.rfa` with `save_as`. | No central model. | Supported. |
| `workshared_local` | Save only the local file; tell the user about unsynchronized changes. `save_as` is refused. | Supported, with the user's permission. | Not supported. |
| `workshared_central` | Refused with `CENTRAL_OPEN_DIRECTLY`: the central is the main project file of the whole team. Ask the user to reopen a local copy; `revit_open_model` creates a local for a workshared input. | Refused, for the same reason. | Not supported. |
| `cloud` | Not supported; ask the user to save in Revit. | Not supported. | Not supported. |
| `unsaved` | No path has been chosen. Use `save_as` only with a path the user gave; otherwise ask the user to use Save As in Revit. A model detached from central with its worksets kept also has this mode, but `save_as` refuses it. | No central model. | Not supported. |

If a workshared document's central path cannot be read, the state returns `mode=null` and `mode_error="WORKSHARED_CENTRAL_UNKNOWN"`; save and checkpoint refuse rather than guessing the mode.

For `action="save"`, checks stop in this order: an active document and an allowed mode; file exists; disk save count has not changed; if unmodified, return `saved=false, reason="no_changes"`; then check format upgrade and file ReadOnly. An unmodified file therefore returns `no_changes` before the upgrade and ReadOnly checks. A modified file in an older format requires the user's explicit approval and `allow_format_upgrade=true`; a modified file whose format cannot be determined is refused. The tool never clears ReadOnly on the user's working file.

### Save As

`revit_save_sync(action="save_as", save_as_path=...)` saves the document to a new file, and **the document then continues as that file**. The path is an absolute local path that **the user gave**; the agent never chooses it. This is also how a new project is started from a template, and how a new family is saved for the first time. Workshared models are refused (`SAVE_AS_NOT_ALLOWED`), because Save As would create another local copy or a new central. To keep a copy and go on working in the same file, use a checkpoint instead.

The path must start with a drive letter, end in `.rfa` for a family and `.rvt` for anything else, and be on a local drive (UNC paths and mapped network drives are refused). Its folder must exist, it must not be the file of another open document, and an existing file is **never overwritten**. The new file is created with `MaximumBackups=20` and recorded with `ensured_by="raised"`. The response has `saved_as=true`, `source_mode`, `previous_path` (`null` for a document that had no file) and the new `path`; the document's mode is then `local_file` or `family`, and later saves follow the rules above. The previous file, or the template, is not changed: it keeps its last saved state, and changes made after that are only in the new file. The change history treats the new file as another model, so rules and permissions given to the previous one do not carry over.

Revit's existing native-action guard still applies. If a save requires a user decision, inspect `_failure` and the Issues record; a user can grant the native action once in History → Issues, after which the agent retries the **same** command. Saving a workshared local, including the first save of a newly created local, needs no such grant unless the save would upgrade the file format; saving a central opened directly still does. This is separate from approval to upgrade a file format. See [controlled failures](controlled-failures.md).

Reload Latest from Revit's UI can advance a workshared local's memory save count while its saved file remains unchanged. Save then returns `FILE_CHANGED_ON_DISK`. If this followed a UI Reload, ask the user to review the open local and **Save it in Revit**, without Synchronize with Central. Then call `revit_get_document_state(scope="active")` again and confirm the intended document and file version before retrying. The agent must not bypass this check with direct API Save, overwrite the local, or repeat Reload/Sync to try to clear the error. If a UI Reload is not established, first investigate a possible external replacement of the file; the same error does not prove UI Reload occurred. Automatic recognition of UI Reload is not implemented.

## Sync with central

`revit_save_sync(action="sync")` runs Revit's Synchronize with Central on a workshared local copy: it saves the local file, loads the changes of other users, writes yours to central, relinquishes ownership and saves the local file again. **It changes the central model for the whole team and cannot be undone.**

1. Ask the user first. Say which central model, which comment, and what will be relinquished.
2. Unless the user already granted persistent sync approval for this project or all projects, the first call pauses before central is touched:
   - **On MCP clients that support form elicitation** (such as Claude Code, Codex, and Antigravity), the add-in runs an in-memory preflight check (creating no `open` Issues entry) and the client shows an approval prompt explaining the permission request, model name, central file name, comment, and ownership release, with four choices and no pre-selected default:
     - **Allow this sync once** — runs only this sync right away (verifying that the pinned Revit target, model content revision, arguments, and central file have not changed in between; switching Revit views does not invalidate approval, while model edits or another user's sync return `APPROVAL_STALE`).
     - **Always allow for this project** — runs this sync and remembers permission for this central project (`%LOCALAPPDATA%\Bimwright\rvt-mcp\documents\sync-approvals.json`, never applies to `revit_send_code_to_revit`).
     - **Always allow for all** — runs this sync and remembers permission for `revit_save_sync(action="sync")` across all workshared projects in the same file.
     - **Do not sync** — cancels cleanly and returns `SYNC_DECLINED` without touching central or leaving an `open` issue.
     - Approval prompts expire after **10 minutes** with no response and are treated as declined (`SYNC_DECLINED`, `timed_out=true`). Dismissing or cancelling the prompt falls back to Revit's History → Issues (`REVIT_OPERATION_REQUIRES_USER`).
   - **On clients without form elicitation** (or older add-ins), the call falls back to Revit's native-action guard and returns `REVIT_OPERATION_REQUIRES_USER`. The user allows it once in Revit, in History → Issues, and within 5 minutes repeats **exactly the same call**.

While awaiting approval (in an MCP client or in History → Issues), the Revit activity toast shows an amber waiting indicator rather than a failure and does not increment the Failed counter; declining or timing out settles to a neutral cancelled state.

History → Issues acts as the final safety net (fallback approvals, unauthorized `send_code` sync attempts, and real Revit errors/uncertain outcomes). Clean blocked sync approval requests do not stay stuck across sessions: older duplicates on the same model are superseded automatically, successful syncs clear prior open requests on that model, and requests from ended Revit sessions are closed automatically on startup. Persistent approvals (`allow_project` / `allow_all`) are surfaced in `revit_get_document_state` (`policy.sync_approval`) and can be revoked by editing or deleting `%LOCALAPPDATA%\Bimwright\rvt-mcp\documents\sync-approvals.json`.

- `comment` is shown in Revit's Show History, up to 1,000 characters. Without it the comment is `sync with agents`.
- Borrowed elements and the view, family and project-standards worksets are always relinquished. User-created worksets stay with the user, as in Revit's own dialog; `relinquish_user_worksets=true` relinquishes them too. `relinquish_requested` in the response is what was asked for: Revit does not report what it relinquished.
- `all_local_changes_in_central` is read back from the local file after the sync, or `null` with the warning `SYNC_STATE_UNAVAILABLE`. `approval_source` reports which permission allowed the sync (`allow_once`, `allow_project`, `allow_all`, or `revit_ui`). If persisting a chosen `allow_project` or `allow_all` rule fails, the explicitly approved sync still runs once with `approval_source="allow_once"` and the warning `SYNC_APPROVAL_PERSIST_FAILED`.
- There is no `no_changes` result: a local file that is saved can still hold changes that never reached central. A sync writes to central even when there is nothing new.
- When another user has central locked, the sync returns `CENTRAL_LOCKED` instead of waiting.
- The local file must match the disk (`FILE_CHANGED_ON_DISK`), must not be ReadOnly, and must be in the format of the running Revit (`WORKSHARED_UPGRADE_NEEDS_USER`). After Reload Latest in Revit's UI, the user saves the local file in Revit first, as described above.
- A sync that failed after it started may already have saved the local file or loaded other users' changes. Read the document state and tell the user before trying again.
- Cloud models and Revit Server are not supported.

## Revit backup limit

For a local file or family, the target is **at least 20** Revit backups, not a maximum of 20. `backups.min_backups_ensured` is `20` when recorded, otherwise `null`; it is a minimum known at the time of the record, not a reading of the file's actual backup setting. `ensured_by` is `raised`, `observed`, or `null`; `count_on_disk` is the current count of matching `<model>.NNNN.<ext>` files.

- An existing registry record uses normal `Document.Save()`.
- Without a record, at least 20 matching backups demonstrate a limit of at least 20: use normal Save, retain the existing setting, and record `ensured_by="observed"` with `raised_now=false`.
- Without a record and with fewer than 20 matching backups, SaveAs to the **same path** with `MaximumBackups=20`; after the save, record `ensured_by="raised"` and return `raised_now=true`.

The per-user registry is `%LOCALAPPDATA%\Bimwright\rvt-mcp\documents\backup-limits.json`, keyed by normalized full path. An unreadable or invalid registry is treated as empty; a successful save can proceed even if a later registry write fails or times out, with a warning. A later save may raise the limit again. The registry cannot detect a subsequent manual change of the Revit setting. Since Revit's current limit cannot be read, an unregistered file configured above 20 but with fewer than 20 backups will be set to 20; an unrelated file matching the backup naming pattern can also be counted. A workshared local save does not use this local-file backup policy and does not sync central.

## Creating a checkpoint

Call `revit_save_checkpoint` on an active local model or family with a nonblank `label` of at most 80 characters. Optional `reason` is at most 500 characters, and `milestone` defaults to `false`. The same active-mode, file existence and disk-version checks apply. Format upgrade and ReadOnly checks apply when the document is modified and must be saved first. The tool also checks the index and requires free space of at least 1.1 times the model file's size.

If modified, Revit first saves the working file using the backup rules above. The tool then copies it without overwriting into `<model-folder>\<Model>.checkpoints\<yyyyMMdd-HHmmss>[-n].<rvt|rfa|rte>`, clears ReadOnly on its new copy, verifies size and the disk `NumberOfSaves`/`VersionGUID`, and atomically updates `index.json`. The ID uses local clock time; stored `created_utc` values determine newest-first ordering. Duplicate names gain `-2`, `-3`, and so on. A successful response includes `checkpoint`, `saved_first`, totals and, when there are more than five non-milestones, a `prune_hint`. The hint never deletes anything automatically.

**A failed checkpoint does not mean the working file was left unsaved.** If the failure happened after the initial Save, its `data` reports `saved_first=true`; the working file has already been overwritten. `checkpoint_path` identifies the attempted copy when known, and `checkpoint_copy_removed` reports cleanup when attempted (`true`, `false`, or `null` when not reported/attempted). Inspect these fields and the working document before choosing a next action; a failed verification or index write attempts to remove the copy, but cleanup itself can fail.

## List, prune and restore

`revit_manage_checkpoints(action="list")` returns indexed entries newest first, each with `exists` and current `bytes`, plus `untracked_files`. Files not listed in the index are reported but never automatically deleted.

For pruning, first call with `action="prune"` and `dry_run=true` (the default). `keep_last` is 1-100, default 5. All milestones are kept, as are the newest `keep_last` non-milestones; missing indexed files are candidates for removal from the index only. The plan includes the files to delete, bytes to free and `plan_hash`. Show the plan to the user: **deletion cannot be undone**. After approval, apply that exact plan with `dry_run=false` and its `plan_hash`. The tool recalculates and refuses a changed plan, and only deletes indexed files within the checkpoints directory. Review `deleted`, `missing_removed` and `failed`. If index replacement fails after some deletions, the response can report deleted files while the old index still contains their entries; do not assume the operation was all-or-nothing.

For restore, use `action="restore"` with an indexed `checkpoint_id`. A new file `<Model>-restored-<id>.<ext>` is created next to the working model; an existing target is never overwritten, and ReadOnly is cleared on the new file. The tool neither opens the copy nor modifies the working file. The user can open the copy with `revit_open_model`. Before writing, verify it with `revit_switch_target(verify=true, expectedDocumentId=...)`, using `_target.document_id` from the open result; without `expectedDocumentId` the same session receives `DOCUMENT_CHANGED`. To replace the original, the user must close it in Revit and rename files manually. The restored file has a new model scope and does not inherit the original's rules, grants or history.

The checkpoints folder and `index.json` are created only for the first checkpoint. Index reads and read-modify-write updates use a path-specific `Local\` named mutex with a wait of about 10 seconds. It coordinates processes in the **same Windows session only**; two machines writing the same checkpoint index on a network share are not protected by this mutex.

## Errors and warnings

The following errors are in addition to ordinary argument validation and the shared gateway/failure receipts. Inspect the response as a whole, especially after an operation that may already have saved or deleted files.

| Error | Meaning |
| --- | --- |
| `NO_ACTIVE_DOCUMENT` | Save, checkpoint or manage was requested with no active document. |
| `DOCUMENT_STATE_UNAVAILABLE` | A state-read item could not be described; other document items remain available. |
| `WORKSHARED_CENTRAL_UNKNOWN` | The central path could not be read; no mode is guessed. |
| `CENTRAL_OPEN_DIRECTLY` | The active document is the central model itself. Saving and synchronizing are refused; work in a local copy. |
| `CLOUD_MODEL_UNSUPPORTED` | The requested write is not supported for a cloud model. |
| `DOCUMENT_NEVER_SAVED` | The document has no path. Use `action="save_as"` with a path the user gave, or Save As in Revit. |
| `TEMPLATE_SAVE_AS_REQUIRED` | The active document is a `.rte` template; it is not saved in place. Use `action="save_as"` for a new `.rvt`. |
| `SAVE_AS_NOT_ALLOWED` | `action="save_as"` was used on a workshared model, including one detached from central. |
| `SAVE_AS_PATH_INVALID` | `save_as_path` is not an absolute local path with the extension of the document; the message gives the reason. |
| `SAVE_AS_PATH_IN_USE` | `save_as_path` is the file of another open document. |
| `SAVE_AS_FOLDER_MISSING` | The folder of `save_as_path` does not exist on the Revit machine. |
| `SAVE_AS_TARGET_EXISTS` | A file already exists at `save_as_path`; it is never overwritten. |
| `SYNC_NOT_WORKSHARED` | `action="sync"` was used on a document without a central model: an ordinary project, a family, a template or an unsaved document. |
| `WORKSHARED_UPGRADE_NEEDS_USER` | The local copy is in an older Revit format; synchronizing would upgrade the central for everyone. |
| `CENTRAL_LOCKED` | Another user is using the central model; the sync did not wait. |
| `CENTRAL_UNREACHABLE` | The central file cannot be reached, or it is on Revit Server. |
| `CENTRAL_ACCESS_DENIED` | Access to the central model was denied. |
| `SYNC_DECLINED` | The user chose **Do not sync** in the client approval prompt, or the 10-minute approval window expired with no response (`timed_out=true`). Central was not changed (and any fallback incident was closed); do not retry unless the user asks again. |
| `APPROVAL_STALE` | The approval token was already used, or the pinned Revit target, model, content revision, arguments, or central file changed before the sync ran. Call `revit_save_sync(action="sync")` again to ask again. |
| `SYNC_REFUSED` | Revit did not synchronize for another reason, which the message gives. |
| `FILE_MISSING_ON_DISK` | The working file is no longer present. |
| `FILE_CHANGED_ON_DISK` | Disk and memory save counts differ. If this followed UI Reload on a workshared local, ask the user to review and Save local in Revit, then re-read state before retrying. Otherwise inspect possible external replacement; do not overwrite automatically. |
| `FORMAT_UPGRADE_NEEDS_USER` | The file is older and explicit upgrade approval was not supplied. |
| `FILE_FORMAT_UNKNOWN` | A modified document's file format could not be determined; the tool does not assume an upgrade is unnecessary. |
| `FILE_READ_ONLY` | The working file is ReadOnly and must not be changed by the tool. |
| `CHECKPOINT_WORKSHARED_UNSUPPORTED` | Checkpoint operations do not support workshared local or central models. |
| `CHECKPOINT_UNSUPPORTED` | The active document is not a supported checkpoint mode. |
| `INSUFFICIENT_DISK_SPACE` | Available space is less than 1.1 times the source size. |
| `FREE_SPACE_UNAVAILABLE` | Checkpoint could not determine free space. |
| `DOCUMENT_CHANGED` | The active document changed between Save and copying a checkpoint. Check `saved_first`. |
| `FILE_VERSION_UNAVAILABLE` | Checkpoint could not read the source file version after Save. Check `saved_first`. |
| `CHECKPOINT_INDEX_UNREADABLE` | The checkpoint index or its directory cannot be read or is invalid; it is not overwritten. |
| `CHECKPOINT_INDEX_BUSY` | A checkpoint operation could not acquire the index mutex in time. State reads instead report `index_status="busy"` for that document. |
| `CHECKPOINT_COPY_FAILED` | The checkpoint directory or copy could not be created, or no free name was found. |
| `CHECKPOINT_VERIFY_FAILED` | The copied file did not verify against the source; cleanup is attempted. |
| `CHECKPOINT_INDEX_WRITE_FAILED` | Index update failed; for checkpoint creation cleanup of the new copy is attempted. A prune can already have deleted files. |
| `PLAN_HASH_REQUIRED` | Applying a prune requires the hash of the approved dry-run plan. |
| `PLAN_CHANGED` | The current prune plan no longer matches the approved hash; obtain and review a new plan. |
| `CHECKPOINT_ID_REQUIRED` | Restore requires a checkpoint ID. |
| `CHECKPOINT_NOT_FOUND` | The requested ID is not in the index. |
| `CHECKPOINT_FILE_MISSING` | The indexed snapshot file is missing. |
| `RESTORE_TARGET_EXISTS` | The restore target already exists and was not overwritten. |
| `CHECKPOINT_IO_FAILED` | Another checkpoint file read/write failed during management. |
| `REVIT_OPERATION_REQUIRES_USER` | A native Revit action needs a user decision; inspect `_failure` and Issues. |

Warnings do not themselves mean that a successfully reported operation failed:

| Warning | Meaning |
| --- | --- |
| `FILE_FORMAT_UNKNOWN` | State read could not determine whether the file format needs an upgrade. |
| `FILE_VERSION_UNAVAILABLE` | State read could not obtain file version details. |
| `MEMORY_VERSION_UNAVAILABLE` | State read could not obtain the in-memory version. |
| `FILE_ATTRIBUTES_UNAVAILABLE` | State read could not obtain file attributes. |
| `FILE_SIZE_UNAVAILABLE` | State read could not obtain file size. |
| `FREE_SPACE_UNAVAILABLE` | State read could not obtain available space. |
| `BACKUP_COUNT_UNAVAILABLE` | The matching backup count could not be read. |
| `BACKUP_REGISTRY_BUSY` | Save completed, but the backup registry mutex timed out; a later save may raise the limit again. |
| `BACKUP_REGISTRY_WRITE_FAILED` | Save completed, but the backup registry could not be written. |
| `SYNC_STATE_UNAVAILABLE` | Sync completed, but whether all local changes are in central could not be read back. |
| `SAVED_VERSION_UNAVAILABLE` | Save completed, but the resulting save count could not be read. |
| `ACTIVE_DOCUMENT_CHANGED` | The active document changed after the save; verify the intended target before further work. |
