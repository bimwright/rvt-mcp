# Reports window benchmark - 2026-12-21

This times what a user does in the Reports window before and after two changes: the change list builds only the rows near the visible part, and a sample window that is never shown loads the window's code, fonts and templates in the background. It runs the production window in the test harness on synthetic reports. **No Revit was running**, so it does not show the share of time Revit itself needs.

| Setup | Value |
|---|---|
| Before | `fdb3aecabb9ff3299cc91b88a77b326292407d16`, the product code of `master` at `ca82fe4e` plus this benchmark |
| After | `41be0e63a154419541d7372c52f2a6f6d0b1f538` |
| Machine | Intel Core i7-12700K, Windows 11, Remote Desktop session: WPF render tier 0 (no GPU), window animation off |
| Data | 400 synthetic reports; the opened ones list 0 to 400 changes, the largest holds 5,000 |
| Runs | Both revisions alternately, nothing else running: 3 processes for the actions (9 to 60 runs each after 2 unmeasured ones), 9 for the first open |

## Time until the window is ready again

Median in milliseconds, before → after.

| Action | Revit 2022–2024 (.NET Framework 4.8) | Revit 2025–2026 (.NET 8) | Revit 2027 (.NET 10) |
|---|---:|---:|---:|
| Open a report that lists 0 changes | 7.2 → 6.1 | 10 → 9.4 | 8.8 → 9.2 |
| Open a report that lists 50 changes | 19 → 16 | 24 → 25 | 23 → 22 |
| Open a report that lists 100 changes | 28 → 18 | 46 → 29 | 47 → 27 |
| Open a report that lists 200 changes | 48 → 20 | 74 → 29 | 76 → 29 |
| Open a report that lists 400 changes | 100 → 19 | 92 → 28 | 108 → 28 |
| Leave a report that lists 400 changes | 16 → 8.1 | 12 → 9.8 | 12 → 12 |
| Press "Show 1000 more" | 232 → 9.3 | 164 → 9.4 | 176 → 14 |
| Scroll one wheel notch, 400 changes | 0.2 → 1.9 | 0.2 → 2.0 | 0.1 → 2.6 |
| Drag the window edge, 12 steps, 400 changes, list top in view | 622 → 371 | 647 → 372 | 620 → 373 |
| Drag the window edge, 12 steps, 400 changes, list middle in view | 749 → 417 | 685 → 391 | 533 → 392 |
| Another model becomes active, 5000 changes | 57 → 16 | 40 → 11 | 41 → 12 |
| Filter: this model to all models | 7.3 → 6.8 | 5.1 → 4.8 | 4.0 → 4.4 |
| Wide to Compact | 66 → 63 | 71 → 65 | 71 → 63 |
| Compact: list 400 changes | 86 → 9.4 | 70 → 6.8 | 66 → 6.4 |
| First open of the window in a session | 295 → 140 | 417 → 184 | 489 → 186 |

## UI thread time

The part of it that keeps the Revit UI thread busy, median in milliseconds, before → after.

| Action | Revit 2022–2024 (.NET Framework 4.8) | Revit 2025–2026 (.NET 8) | Revit 2027 (.NET 10) |
|---|---:|---:|---:|
| Open a report that lists 0 changes | 7.1 → 6.1 | 10 → 9.2 | 8.5 → 9.2 |
| Open a report that lists 50 changes | 19 → 16 | 24 → 25 | 22 → 22 |
| Open a report that lists 100 changes | 28 → 17 | 44 → 28 | 46 → 27 |
| Open a report that lists 200 changes | 48 → 19 | 70 → 29 | 73 → 29 |
| Open a report that lists 400 changes | 93 → 19 | 85 → 27 | 107 → 27 |
| Leave a report that lists 400 changes | 16 → 8.0 | 12 → 9.6 | 12 → 12 |
| Press "Show 1000 more" | 217 → 8.9 | 153 → 8.7 | 157 → 14 |
| Scroll one wheel notch, 400 changes | 0.2 → 1.9 | 0.2 → 2.0 | 0.1 → 2.6 |
| Drag the window edge, 12 steps, 400 changes, list top in view | 470 → 96 | 314 → 88 | 299 → 93 |
| Drag the window edge, 12 steps, 400 changes, list middle in view | 466 → 107 | 315 → 93 | 309 → 93 |
| Another model becomes active, 5000 changes | 56 → 16 | 40 → 11 | 40 → 12 |
| Filter: this model to all models | 7.3 → 6.8 | 5.1 → 4.7 | 4.0 → 4.4 |
| Wide to Compact | 56 → 51 | 55 → 45 | 50 → 44 |
| Compact: list 400 changes | 84 → 9.3 | 67 → 6.5 | 64 → 6.3 |
| First open of the window in a session | 267 → 111 | 375 → 150 | 463 → 158 |

## Reading the numbers

- A report with up to 50 changes opens as before: all its rows are in or near the visible part.
- Scrolling a change list now builds rows on the way, 2 to 3 ms per wheel notch.
- Dragging the window edge is 12 steps, each waiting for a frame. The UI thread time shows the difference better there.
- The warm-up takes 221 / 288 / 385 ms (Revit 2022–2024 / 2025–2026 / 2027) on a background thread, once per Revit session, when the first model opens. A window opened before that takes as long as it did: 305 / 408 / 512 ms.
- Reading the report files from disk runs in the background and is not part of this benchmark.

## Reproduce

Check out either revision, restore for the runtime and run with nothing else busy:

```powershell
dotnet restore tests/RvtMcp.Reports.Tests -p:TargetFramework=net48 -p:LangVersion=latest
dotnet run --project tests/RvtMcp.Reports.Tests -c Release --no-restore -p:TargetFramework=net48 -p:LangVersion=latest -- --bench use
dotnet run --project tests/RvtMcp.Reports.Tests -c Release --no-restore -p:TargetFramework=net48 -p:LangVersion=latest -- --bench open
dotnet run --project tests/RvtMcp.Reports.Tests -c Release --no-restore -p:TargetFramework=net48 -p:LangVersion=latest -- --bench open-warm
```

Use `net8.0-windows` or `net10.0-windows` for the other Revit versions. `open-warm` exists only in the revision after the change. Compare medians from the same machine only. Implementation: [Benchmark.cs](../../tests/RvtMcp.Reports.Tests/Benchmark.cs).
