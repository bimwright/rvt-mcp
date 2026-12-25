# Revit Host UI: Ribbon, Toasts, History, and Reports

`rvt-mcp` ships an in-process WPF interface inside Autodesk Revit 2022-2027 so engineers can see what an agent did, inspect issues, and jump straight to model elements without staring at the chat window.

## Ribbon Controls

Open **Add-Ins -> RvtMcp** in Revit:

- **MCP: ON / OFF** - start or stop the local transport listener (`autoStartTransport` remembers your choice across restarts).
- **History** - search past tool calls in the session and review **Issues** (recorded warnings, errors, and failure decisions).
- **Reports** - open agent-submitted task reports with clickable `revit:` links that select elements or open views.
- **Toast** - toggle live completion notifications (on by default).
- **Language** (in the ribbon slide-out) - opens **Settings -> General -> Language** to switch among 15 supported UI languages (`BIMWRIGHT_UI_LANGUAGE` overrides). Tool names and wire payloads always stay English. See [localization.md](localization.md).

## Activity Toasts

Activity toasts report completed tool calls without interrupting work with modal dialogs:

- **Free users from watching the chat:** see completed calls while focusing on Revit or another application.
- **Support multitasking:** every card names its app, year and agent (`Revit 2026 | Claude`), so toasts from several hosts are told apart at a glance; the owning Revit PID fades in on hover.
- **Ready for the day:** the first Revit session of each day shows `rvt-mcp is ready` for 20 seconds, once per computer and only while MCP is on.
- **Clear scope:** a toast reports a tool result, **not progress inside a running tool or completion of the entire task**. Notifications wait while Revit is minimized or blocked by a modal dialog, and do not replace reviewing the agent's work.

Each card shows the Revit year, latest agent name and latest tool. Hover over it for the `Success / Failed / Capture / Report` counts. A capture preview stays visible on the card for at least 5 seconds.

- **Agent reports on the card:** a report the agent sends with `revit_report_task_result` adds to the **Report** count (it also counts as a success) and sends a soft violet wave around the card. To read a report, hover the card and click its violet row in the timeline: the row opens that report in the **Reports** window.
- **Works while Revit is busy:** the card has its own thread, so it does not freeze while Revit loads or regenerates a model. **Settings** and report rows open their window as soon as Revit is free.
- **Latest result at a glance:** the mark on the left is a green tick for a success, a blue tick for a capture, a violet tick for an agent report and a red cross for anything that failed.
- **Coming and going:** a new card slides in from above and leaves the same way. A card that opens upward, because there is no room below it, comes from below instead. Later results update the same card without sliding it.
- **Time left:** a thin streak of light runs once around the card in the last 10 seconds of the idle time; the card closes when it is back at the middle of the left edge. A new result takes it away, because the card then stays longer. It is hidden while the pointer is on the card, and off when Windows animations are off or over Remote Desktop.
- **Opens where there is room:** the card opens downward. When the full card, with a capture, does not fit below it and there is more space above, it opens upward as a mirror image. The header stays under the pointer either way, and the direction is checked again after each drag.
- **Hover timeline:** deliberate hover opens an activity timeline showing the newest three results with local completion times (`HH:mm:ss`). Scroll up for earlier calls; incoming results glide in at the bottom while preserving your scroll position when reading older items. Click inside the timeline to read without closing it. Click a count (Success, Failed, Capture or Report) to list only those results, and click it again to list all of them; each hover starts with all results. The footer below the timeline holds **Pause for today** on the left and a **Settings** icon on the right that opens **Settings -> Toast**. Summaries are bounded, redacted, kept in memory only, and cleared when the card closes.
- **Settings -> Toast:** configure **Idle duration** (10 / 20 / 30 / 60 seconds; default 20), **Show branding** (off by default), **Pause for today** (snoozes across Revit instances until local midnight), **Horizontal alignment** (Left / Right), **Vertical alignment** (Top / Bottom; default top-left), **Allow dragging the card** (drag by the title row; a click without dragging does nothing), and **Reset position**. Positions are stored relative to the Revit window and kept within the monitor's work area; motion follows Windows animation settings.

## Agent Reports Window

`revit_report_task_result` (in `meta`) lets an agent submit one concise summary when a job finishes, fails, or is cancelled. Revit shows a summary toast and adds the report to the **Reports** window with clickable element and view links plus the changes `rvt-mcp` recorded. `revit_show_report` opens the window on a specific report when requested.

<img src="images/agent-reports-demo.gif" alt="Agent tagging doors in Revit through rvt-mcp and sending a clickable report to the Reports window" width="720" />

*Revit 2026 with Autodesk sample models. The agent run is sped up.*

Full link syntax, limits, retention, and storage details: [agent-reports.md](agent-reports.md).

## History, Issues, and Settings

- **History -> Activities:** lists calls grouped into bursts (5 minutes or one session). A `revit_batch_execute` row expands into its sub-commands. Each call shows WHAT (the tool's description), INPUT (highlighted C# for `send_code`, typed parameters, baked-tool and batch views), RUN (status, duration, estimated tokens, input and output sizes) and OUTPUT (highlighted JSON, a Table view for row arrays, the local spill receipt). **Re-run** runs a call again and shows what changed. Arguments and output are sanitized; History opens spill files only from the local spill folder.
- **History -> Issues:** displays incidents recorded in the local SQLite failure ledger (`%LOCALAPPDATA%\Bimwright\rvt-mcp\failures\ledger.db`), lets you review warnings/errors, and offers **Reset** (backs up to `failures\backups\` before clearing). See [controlled-failures.md](controlled-failures.md).
- **Settings:** configures warning policy (`rollback` vs `accept-and-log` with **Apply / Discard**), `send_code` journal retention (`1h` to `14d`), toast preferences (glass opacity 50-100%), and UI language. **Experimental -> Preview changes as images** turns on `revit_preview_changes`; restart the MCP client to apply. See [configuration.md](configuration.md).
