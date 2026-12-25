# WPF toast regression

Windows-only STA executable using the production toast window/manager and real WPF,
with no Revit dependency. Requires the .NET 10 SDK and an interactive Windows session.
It briefly shows test notifications and closes them on completion.

```powershell
dotnet run --project tests/RvtMcp.Toast.Tests -c Release
```

Exit code 0 requires all checks to pass:

- Deliberate hover reveals a three-row activity timeline; a stationary pointer or quick pass does not. The first real movement pauses idle. Verify live-tail updates, older fractional scroll positions, interrupted collapse, one-to-three-row growth and reset/close cleanup.
- Timeline rails have correct endpoints after appending to a reused row. Success/failure have different node shapes and localized automation labels. Chrome hot reload preserves the historical text and reader position. A 5,001-call card realizes only a bounded viewport.
- Merge outcome and context into one body, preserving errors/capture hints and omitting blank or duplicate context.
- Verify the five-row optical glass activity card (`r16` outer / `r14.5` inner frosted surface, neutral white/silver optical rim, no coloured card gradient) with its collapsed details row: the header combines the circular status orb, app line (`Revit 2027 · Claude`, with ` · PID 12345` added on hover), latest tool line, and close control; the unified recessed counter dock (`Success`, `Failed`, `Capture`) lines up with the tool title with a sliding frosted lens; and the brand row is right-aligned. The card keeps its height for any result text.
- The resting card is 300 DIP wide and shows only the app line and the full tool name. The open card names every count, without dots, at a readable size in every language, also after a burst. No tooltip covers the counts.
- Odometer counters: only the digits that change roll, a new value continues the roll from where it is, a number that gains a digit widens gradually, a burst settles on the last value without resizing the card, and unchanged counters do not animate.
- Optical glass interactions: pointer hover illuminates the cursor-tracking specular rim and caustic reflection and fades cleanly on leave; incrementing Failed/Capture/Success slides the counter dock lens to the active column; errors never shake or shift the card; and closing cancels every animation clock.
- Thumbnail: the capture sits centred on both axes in one fixed frame whatever its shape. The frame opens with the card growing around it, cross-fades to the next capture and fades out before the card closes. An interrupted close still ends fully open, and nothing animates when Windows animation effects are off. A path outside the allowlist never renders.
- Show a frosted glass pill highlight on × hover (restoring transparent on leave), and crossfade the two wordmark layers only inside the moving hover band without dimming the whole logo.
- Status mark: green tick, blue for a capture, violet for a report, red cross for any failure. The mark is written over time, after a new card has faded in. The tick stays while only the light passes, a burst or reduced motion shows the finished mark at once, and a resting mark has no clock.
- Rim light: one lap of the rim in the last 10 seconds before the card closes, clockwise from the middle of the left edge. A new result takes it away and moves it to the new last 10 seconds. It hides while the pointer holds the card, never changes the card's size, stays off with reduced motion and stops its frame callback when the card closes.
- Honor Windows reduced-motion preferences and release counter/brand/thumbnail animation clocks on close.
- Create the first card through `ActivityAggregator → McpToastManager`, proving the manager sets finite coordinates before `Show` and never animates from WPF's default `NaN` position.
- The card opens downward unless the tallest card (hover rows, capture and wordmark) does not fit below it and there is more space above. A drop chooses the side again, also while a capture is open. The header stays where it is: a card that opens upward is the mirror image of one that opens downward.
- A card that opens upward never resizes or moves its window: the free room above it is there from the start, lets clicks through, stays inside the work area and is ignored by drags. Resizing a transparent window made such a card flash in the wrong place each time it closed.
- Ready card: `rvt-mcp is ready` and the Revit year fit in every language, also when the language changes while the card is open.
- Entrance and closing: a card that opens downward comes from above and leaves upward; a card that opens upward comes from below and leaves downward. The side at closing counts, and the slide stays within the shadow margin, so the window edge never cuts the card.
- Moving: the mark is finished before the card glides to another corner or is dragged, and a result that arrives during a drag shows its finished mark at once.
- A slide to a new position ends exactly on its target even when its last frames are dropped (WPF writes each frame's rounded window position back into `Top`/`Left`).
- Filter a stationary pointer baseline, deliver 100 results into one card, update it without replaying the enter animation, replace a card during its fade, and close it synchronously.
- Park the card while the owner frame is unusable, restore it when usable, and turn it off during a fade without leaving a topmost window behind.
- Follow the owner window, and a work area that changes without a display event (a taskbar resized, hidden or docked). A display event from another thread clears the remembered positions on the toast thread only.
- Log a redraw that fails at the end of a burst instead of passing it to the dispatcher, and keep drawing the next result.
- Own thread, with the real notifier and host: while the thread that stands in for Revit's UI thread is blocked, results update the card, a new card opens, clicks reach the add-in and the card closes on time. The card is not owned by the host window, hides while that window is minimized or blocked by a dialog, neither creates nor replaces the process's WPF `Application`, logs its own errors, and ends with its thread at shutdown. On .NET Framework it does not own the `SystemEvents` window of the process.
- Render a status card in the shared slot, exercise the × control, route a card click to the host callback, and dismiss the card after the callback.

## Interactive preview

Synthetic captures from the production renderer and focused checks:

```powershell
dotnet run --project tests/RvtMcp.Toast.Tests -c Release -- --capture C:\Temp\rvt-toast-captures
dotnet run --project tests/RvtMcp.Toast.Tests -c Release -- --activity
dotnet run --project tests/RvtMcp.Toast.Tests -c Release -- --hover-regression
dotnet run --project tests/RvtMcp.Toast.Tests -c Release -- --thumbnail-motion
dotnet run --project tests/RvtMcp.Toast.Tests -c Release -- --live-motion
dotnet run --project tests/RvtMcp.Toast.Tests -c Release -- --own-thread
```

The full run requires an unlocked interactive Windows desktop for native mouse capture. `--position-layout` runs the positioning geometry and motion checks separately when input is unavailable; it does not exercise drag/click and does not replace the full run. Add `-p:HarnessFramework=net48` to run the same harness on .NET Framework 4.8, as Revit 2022-2024 do. CI runs the `--own-thread` group there too.

The checks raise their own mouse events and pass in the pointer position. The real pointer is kept out of every run except `--demo`, so it does not matter where it rests.

Motion assertions sample `CompositionTarget.Rendering`, retaining intermediate-frame, endpoint and monotonicity checks. `--live-motion` repeats the incoming-result/collapse-reversal scenario 20 times and observes actual animation phases before injecting results. These are WPF checks, not live Revit or GPU/RDP cadence certification.

```powershell
dotnet run --project tests/RvtMcp.Toast.Tests -c Release -- --demo
```

Opens the production window/manager with simulated results (no Revit tool calls or model edits).
Motion is forced on, whatever Windows' animation setting says. Ten successes play automatically; two are
also counted as captures, one wide and one tall, to show the centring and the cross-fade. Controls replay
the sequence, produce a burst, add an error, show a status card, switch between simulated apps, or reset.
Hover to inspect the brand sweep and pause the 60-second preview idle timer. Closing the controller
closes its toast.

Before the fix, the placement check terminated with `AnimationException` / `DoubleAnimation cannot use default origin value of NaN`, matching the Revit 2027 crash dump. This harness now exercises the single-card WPF path; it is separate from the cross-platform xUnit suite and does not establish live Revit acceptance.
