using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;

/// <summary>
/// Times what a user does in the Reports window, so one revision can be compared with another on the same machine.
/// Prints Markdown table rows and has no pass or fail: check 16 holds the limits. Run nothing else while it measures.
/// </summary>
internal static class Benchmark
{
    private static readonly string[] Categories = { "Pipes", "Pipe Fittings", "Ducts", "Walls", "Generic Models", "Floors" };
    private static double _cyclesPerMs;

    public static int Run(string part)
    {
        Calibrate();
        Console.WriteLine($"Runtime {Environment.Version}, render tier {System.Windows.Media.RenderCapability.Tier >> 16}, "
            + $"window animation {(SystemParameters.ClientAreaAnimation ? "on" : "off")}");
        Console.WriteLine("| Action | UI thread CPU, ms | Median, ms | Slowest, ms | Runs |");
        Console.WriteLine("|---|---:|---:|---:|---:|");
        switch (part)
        {
            case "open": FirstOpen("First open of the window"); return 0;
            case "open-warm": WarmUp(); FirstOpen("First open of the window after the warm-up"); return 0;
            case "use": Use(); return 0;
            default: throw new ArgumentException("Unknown benchmark: " + part + " (open | open-warm | use)");
        }
    }

    /// <summary>One measurement per process: only the first window of a process pays for loading code, fonts and templates.</summary>
    private static void FirstOpen(string name)
    {
        var reports = Feed();
        var clock = Stopwatch.StartNew();
        var cpu = Cpu();
        using (var s = new Scenario(DisplayMode.Wide, reports: reports).Show())
        {
            s.Window.UpdateLayout();
            H.Pump();
            Row(name, new List<double> { Cpu() - cpu }, new List<double> { clock.Elapsed.TotalMilliseconds });
        }
    }

    private static void WarmUp()
    {
        var clock = Stopwatch.StartNew();
        var cpu = Cpu();
        ReportsWarmUp.Start(RvtMcp.Plugin.ReportsWindowMode.Wide, false, Console.WriteLine).Join();
        Row("The warm-up, on its own thread", new List<double> { Cpu() - cpu }, new List<double> { clock.Elapsed.TotalMilliseconds });
    }

    private static void Use()
    {
        using (var s = new Scenario(DisplayMode.Wide, reports: Feed()).Show())
        {
            s.ViewModel.Filter = ReportFilter.All;
            H.Pump();
            foreach (var rows in new[] { 0, 50, 100, 200, 400 })
                Step($"Open a report that lists {rows} changes", 21, s, () => s.Select("empty"), () => Open(s, "rows-" + rows));
            Step("Leave a report that lists 400 changes", 21, s, () => s.Select("rows-400"), () => Open(s, "empty"));

            Button more = null;
            Step("Press \"Show 1000 more\"", 11, s, () =>
            {
                s.Select("empty");
                s.Select("bulk");
                more = H.Visuals<Button>(((Border)s.Wide.Changes.Content).Child).First();
                more.BringIntoView();
            }, () => H.Click(more));

            s.Select("rows-400");
            var offset = 0.0;
            Step("Scroll one wheel notch, 400 changes", 60, s, null, () =>
            {
                offset = offset + 31 > s.Wide.DetailScroll.ScrollableHeight ? 0 : offset + 31;
                s.Wide.DetailScroll.ScrollToVerticalOffset(offset);
            });
            // Scrolled to the middle, a narrower list moves different items into view: the dearest place to resize.
            foreach (var place in new[] { "top", "middle" })
                Step($"Drag the window edge, 12 steps, 400 changes, list {place} in view", 9, s, () =>
                {
                    s.Window.Width = 880;
                    s.Window.UpdateLayout();
                    s.Wide.DetailScroll.ScrollToVerticalOffset(place == "top" ? 0 : s.Wide.DetailScroll.ScrollableHeight / 2);
                }, () =>
                {
                    for (var step = 1; step <= 12; step++)
                    {
                        s.Window.Width = 880 + step * 10;
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    }
                });

            s.Select("bulk");
            Step("Another model becomes active, 5000 changes", 11, s, () => s.Runtime.SetActive(DemoData.ActiveB), () => s.Runtime.SetActive(DemoData.ActiveA));
            s.Select("empty");
            Step("Filter: this model to all models", 11, s, () => s.ViewModel.Filter = ReportFilter.ActiveModel, () => s.ViewModel.Filter = ReportFilter.All);
            Step("Wide to Compact", 11, s, () => s.ViewModel.Mode = DisplayMode.Wide, () => s.ViewModel.Mode = DisplayMode.Compact);
            Step("Compact: list 400 changes", 11, s, () =>
            {
                s.ViewModel.CompactChangesExpanded = false;
                s.Select("empty");
                s.Select("rows-400");
            }, () => s.ViewModel.CompactChangesExpanded = true);
        }
    }

    private static void Open(Scenario s, string id) => s.ViewModel.SelectedReport = s.Item(id);

    private static void Step(string name, int runs, Scenario s, Action prepare, Action act)
    {
        var cpu = new List<double>();
        var wall = new List<double>();
        // Two unmeasured runs first.
        for (var run = -2; run < runs; run++)
        {
            prepare?.Invoke();
            H.Pump();
            var clock = Stopwatch.StartNew();
            var start = Cpu();
            act();
            s.Window.UpdateLayout();
            H.Pump();
            if (run < 0) continue;
            cpu.Add(Cpu() - start);
            wall.Add(clock.Elapsed.TotalMilliseconds);
        }
        Row(name, cpu, wall);
    }

    private static void Row(string name, List<double> cpu, List<double> wall)
    {
        cpu.Sort();
        wall.Sort();
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "| {0} | {1:0.0} | {2:0.0} | {3:0.0} | {4} |",
            name, cpu[cpu.Count / 2], wall[wall.Count / 2], wall[wall.Count - 1], wall.Count));
    }

    /// <summary>400 reports: the ones the steps open, and others of mixed size from two models.</summary>
    private static List<AgentReport> Feed()
    {
        var reports = new List<AgentReport> { Report("empty", 0, 0), Report("bulk", 1, 5000) };
        foreach (var rows in new[] { 0, 50, 100, 200, 400 }) reports.Add(Report("rows-" + rows, reports.Count, rows));
        for (var i = reports.Count; i < 400; i++) reports.Add(Report("other-" + i, i, i % 10 == 3 ? 1000 : i % 4 == 0 ? 0 : 34, i % 5 == 1));
        return reports;
    }

    private static AgentReport Report(string id, int index, int changes, bool otherModel = false)
    {
        // Half added, half modified: 400 changes fill both groups to their first 200.
        var elements = Enumerable.Range(0, changes).Select(i => DemoData.Changed(100000 + i, Categories[i % Categories.Length])).ToList();
        var links = Enumerable.Range(0, 4).Select(i => DemoData.Link("Wall " + i, "d0", DemoData.Element(5000 + i, "Walls"))).ToArray();
        return DemoData.Report(id, index % 9 == 0 ? "failed" : "completed", "Updated elements on Level 2 and checked the offsets, report " + index,
            DemoData.Local(-index / 12, 8 + index % 12, index % 60), otherModel ? DemoData.DocB() : DemoData.DocA(),
            "## What changed\n\nUpdated **" + changes + "** elements. See [Wall 0](revit:#0) and [Wall 1](revit:#1).\n\n- Checked the offsets\n- Kept the types\n"
            + "- Left [Wall 2](revit:#2) alone, it is pinned\n\n## To check\n\n1. The duct near [Wall 3](revit:#3) touches the beam\n2. Two rooms have no number\n\n"
            + "Nothing was deleted. `Comments` holds the old value of every element.", links,
            changes == 0 ? null : DemoData.Changes(true, false, DemoData.Group("d0", elements.Take(changes / 2), elements.Skip(changes / 2), null)));
    }

    // Process CPU times advance in 15.6 ms ticks, too coarse here; the thread's cycle counter is exact.
    private static double Cpu()
    {
        QueryThreadCycleTime(new IntPtr(-2), out var cycles);
        return cycles / _cyclesPerMs;
    }

    private static void Calibrate()
    {
        _cyclesPerMs = 1;
        var best = 0.0;
        for (var i = 0; i < 25; i++)
        {
            var clock = Stopwatch.StartNew();
            var start = Cpu();
            while (clock.ElapsedMilliseconds < 15) { }
            best = Math.Max(best, (Cpu() - start) / clock.Elapsed.TotalMilliseconds);
        }
        _cyclesPerMs = best;
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
}
