using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using static H;

internal static class ReportHistoryChecks
{
    private static string Texts(System.Windows.DependencyObject root) => string.Join(" ", Visuals<TextBlock>(root).Select(t => t.Text));

    public static void History()
    {
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, c, e, limit) => throw new System.IO.IOException("synthetic unavailable");
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("unavailable")), "failed History reads have a visible, explicit status");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            // A real SQLite row always carries a boolean success; missing outcome only occurs on a
            // non-"available" status (legacy report whose ReportCallReference has no success field).
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                ["status"] = "pending_or_missing" }) };
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("outcome not recorded")), "an older History record never claims success without its outcome");
            Expect(!Texts(history).Contains("Succeeded"), "missing outcome is not rendered as success");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                ["status"] = "available", ["reason_status"] = "unknown", ["success"] = true,
                ["elements"] = new JArray(new JObject { ["id"] = 101, ["kind"] = "modified",
                    ["before"] = new JObject { ["parameter"] = "Comments", ["value"] = "Before", ["display"] = "Before" },
                    ["after"] = new JObject { ["parameter"] = "Comments", ["value"] = "After", ["display"] = "After" } }) }) };
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("unknown") && Texts(history).Contains("Before") && Texts(history).Contains("After")), "unknown reason is visible alongside parameter before/after values");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            // Out-of-range call page: references exist but this page is empty. The view must show the
            // empty-state text, never a raw key like "reports.history.status.references".
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray() };
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("no exact History references")), "an empty call page has a visible empty state");
            Expect(!Texts(history).Contains("reports.history.status"), "no raw localization key leaks on an empty page");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("no exact History references")), "empty provenance has a visible empty state");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["total_calls"] = 2, ["calls"] = new JArray() };
            s.ViewModel.SelectedDetail.HistoryCallOffset = 2;
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("No calls on this page")), "an out-of-range call page says so instead of claiming no provenance");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                ["status"] = "available", ["success"] = true, ["total_elements"] = 12, ["elements"] = new JArray() }) };
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("Exact call found")), "an empty element page still shows the call");
            Expect(!Texts(history).Contains("No element changes recorded"), "out-of-range element page never claims the call had zero changes");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                ["status"] = "available", ["success"] = true, ["total_elements"] = 1, ["elements"] = new JArray(new JObject {
                    ["id"] = 1, ["kind"] = "modified", ["before"] = new JObject { ["parameter"] = "Comments", ["value"] = "old", ["surveySnapshot"] = new JObject { ["impacted"] = 2 } },
                    ["after"] = new JObject { ["parameter"] = "Comments", ["value"] = new string('x', 4096), ["display"] = new string('x', 4096) } }) }) };
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("surveySnapshot")), "extra evidence is not dropped from a parameter row");
            Expect(Texts(history).Contains("Comments = old") && !Texts(history).Contains("Comments = \"old\""), "a scalar parameter value renders without JSON quotes");
            var longText = Visuals<TextBlock>(history).FirstOrDefault(t => t.Text.Contains("After:"));
            Expect(longText != null && longText.Text.Length <= 2200, "display values stay bounded by the same UI truncation cap");
        }

        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            var main = Thread.CurrentThread.ManagedThreadId;
            var calls = 0; var worker = 0; var offset = -1; var limit = -1;
            s.Runtime.HistoryReader = (id, callOffset, elementOffset, callLimit) =>
            {
                Interlocked.Increment(ref calls); worker = Thread.CurrentThread.ManagedThreadId; offset = elementOffset; limit = callLimit;
                return new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                    ["call_id"] = new string('a', 32), ["tool"] = "synthetic", ["status"] = "available", ["success"] = true,
                    ["record_id"] = "record-1", ["reason_status"] = "recorded", ["reason"] = new JObject { ["reason"] = "Synthetic request" },
                    ["elements"] = new JArray(new JObject { ["id"] = 1, ["kind"] = "modified",
                        ["before"] = new JObject { ["parameter"] = "Comments", ["value"] = "old" },
                        ["after"] = new JObject { ["parameter"] = "Comments", ["value"] = "new" } }),
                    ["next_element_offset"] = elementOffset == 0 ? (JToken)10 : JValue.CreateNull() }) };
            };
            Expect(calls == 0, "collapsed History performs no I/O");
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("Synthetic request")), "expanded History shows the exact reason");
            Expect(Visuals<TextBlock>(history).Count(t => t.Text.Contains("synthetic")) == 1, "one call is shown with its own element pagination");
            Expect(worker != main && calls == 1 && limit == 1, "History reads one exact call on a worker thread");
            Expect(Texts(history).Contains("record-1") && Texts(history).Contains("old") && Texts(history).Contains("new"), "record ID and before/after are visible");
            var more = Visuals<Button>(history).Single(b => (b.Content as string) == "More elements"); Click(more);
            Expect(WaitFor(() => offset == 10 && calls == 2), "History pages elements independently");
            Click(s.Window.CompactButton);
            var compact = Visuals<ReportHistoryView>(s.Compact).Single();
            Expect(compact.IsExpanded && WaitFor(() => Texts(compact).Contains("Synthetic request")), "History expansion and page survive a mode switch");
        }
    }

    public static void TaskCalls()
    {
        var mutating = CallsPanel(DisplayMode.Wide, FailedMutatingReport());
        Expect(mutating.Text.Contains("set_element_parameter_values") && mutating.Text.Contains("get_current_view_info"), "every call is listed");
        Expect(mutating.Text.Contains("Failed") && mutating.Text.Contains("Succeeded"), "both outcomes are rendered");
        Expect(mutating.Text.Contains("DEMO-A.rvt"), "document title is shown");
        Expect(mutating.Buttons == 0, "document title is plain text, not a dead navigation button");
        Expect(mutating.Text.Contains("some recorded changes may still have committed"), "failed mutating call warns about partial commits");
        Expect(!mutating.Text.Contains("reports.history."), "no raw localization keys leak");
        var readOnly = CallsPanel(DisplayMode.Wide, ReadOnlyFailureReport());
        Expect(readOnly.Text.Contains("Failed"), "failed query is marked failed");
        Expect(!readOnly.Text.Contains("some recorded changes may still have committed"), "read-only query failure has no partial-commit warning");
        var compact = CallsPanel(DisplayMode.Compact, ReadOnlyFailureReport());
        Expect(compact.PanelExists && compact.Text.Contains("get_rooms") && compact.Text.Contains("Failed") && compact.Text.Contains("Read-only"),
            "compact mode shows the same outcomes, read-only note and plain document title");
        Expect(compact.Buttons == 0, "compact document title is not a dead navigation button");
        var capped = CallsPanel(DisplayMode.Wide, ManyCallsReport());
        Expect(capped.Text.Contains("more calls"), "a truncated call list says how many calls are omitted");
        var multi = CallsPanel(DisplayMode.Wide, MultiModelFailureReport());
        Expect(multi.Text.Contains("Failed"), "a later failed model reference cannot be hidden by an earlier successful one");
        Expect(multi.Text.Contains("some recorded changes may still have committed"), "a failed multi-model call warns about partial commits");
        Expect(multi.Text.Split(new[] { "set_element_parameter_values" }, StringSplitOptions.None).Length == 2, "multi-model references render one row per call");
    }

    public static void RoundThreeEdges()
    {
        // P1-2 (round 3): a net-zero call is COMPLETE. The view must not show the incomplete warning.
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                ["status"] = "available", ["complete"] = true, ["success"] = true, ["total_elements"] = 0, ["elements"] = new JArray() }) };
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("No element changes recorded")), "a complete net-zero call shows its empty element state");
            Expect(!Texts(history).Contains("incomplete"), "a complete net-zero call never shows the incomplete warning");
        }
        // P3-2 (round 3): an out-of-range ELEMENT page guides the user back, like the call page does.
        // The back hint must appear only when a Previous-elements click can actually fix the page (round 4).
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                ["status"] = "available", ["success"] = true, ["complete"] = true, ["total_elements"] = 12, ["elements"] = new JArray() }) };
            s.ViewModel.SelectedDetail.HistoryElementOffset = 10;
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("No elements on this page")), "an out-of-range element page says so instead of rendering blank");
            Expect(!Texts(history).Contains("No element changes recorded"), "an out-of-range element page never claims the call had zero changes");
            Expect(Visuals<Button>(history).Single(b => (b.Content as string) == "Previous elements").IsEnabled, "the back button offered by the hint is actually enabled");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            // offset 0 with recorded-but-unread elements: there is no previous page, so no back hint.
            s.Runtime.HistoryReader = (id, c, e, limit) => new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                ["status"] = "available", ["success"] = true, ["complete"] = true, ["total_elements"] = 12, ["elements"] = new JArray() }) };
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("Refresh to retry")), "offset 0 with recorded-but-unread elements offers a refresh, not a disabled back button");
            Expect(!Texts(history).Contains("No elements on this page"), "no back-navigation hint when there is no previous element page");
            Expect(!Texts(history).Contains("No element changes recorded"), "recorded-but-unread elements never claim the call had zero changes");
        }
        // P2-1 (round 3): a read-only reference must not mask a failed mutating reference in the same call.
        var mixed = FailedMutatingReport();
        mixed.ReportId = "callsr6";
        var target = mixed.Changes.Calls.Single(c => c != null && c.Success == false);
        mixed.Changes.Calls.Insert(0, new ReportCallReference
        {
            CallId = target.CallId, Session = target.Session, Tool = target.Tool, At = target.At,
            ModelKey = "demo-key-z", HistoryRequested = true, Success = true, ReadOnly = true,
            DocumentTitle = target.DocumentTitle
        });
        var mixedPanel = CallsPanel(DisplayMode.Wide, mixed);
        Expect(mixedPanel.Text.Contains("Failed"), "a read-only sibling cannot hide the failed mutating reference");
        Expect(mixedPanel.Text.Contains("some recorded changes may still have committed"), "mixed read-only/mutating failure still warns about partial commits");
        Expect(mixedPanel.Text.Split(new[] { "Read-only" }, StringSplitOptions.None).Length == 2,
            "the failed mixed call shows no read-only badge; only the genuinely read-only row does");
        // Legacy empty CallId rows must not collapse into one group and vanish.
        var emptyIds = ReadOnlyFailureReport();
        emptyIds.ReportId = "callsr7";
        emptyIds.Changes.Calls = Enumerable.Range(0, 3).Select(_ => new ReportCallReference
        {
            CallId = "", Session = new string('b', 32), Tool = "get_rooms",
            At = DemoData.Local(0, 9, 0), ModelKey = "demo-key-a", HistoryRequested = true, Success = true, ReadOnly = true
        }).ToList();
        var emptyIdPanel = CallsPanel(DisplayMode.Wide, emptyIds);
        Expect(emptyIdPanel.Text.Split(new[] { "get_rooms" }, StringSplitOptions.None).Length == 4, "distinct calls without ids stay visible as separate rows");
        // P3 (round 4): whitespace-only legacy CallIds must not collapse into one group either.
        var whitespaceIds = ReadOnlyFailureReport();
        whitespaceIds.ReportId = "callsr8";
        whitespaceIds.Changes.Calls = new[] { " ", "  ", "\t" }.Select(id => new ReportCallReference
        {
            CallId = id, Session = new string('b', 32), Tool = "get_rooms",
            At = DemoData.Local(0, 9, 0), ModelKey = "demo-key-a", HistoryRequested = true, Success = true, ReadOnly = true
        }).ToList();
        var whitespaceIdPanel = CallsPanel(DisplayMode.Wide, whitespaceIds);
        Expect(whitespaceIdPanel.Text.Split(new[] { "get_rooms" }, StringSplitOptions.None).Length == 4, "whitespace-only legacy call ids stay visible as separate rows");
    }

    private static AgentReport ManyCallsReport()
    {
        var report = ReadOnlyFailureReport();
        report.ReportId = "callsr4";
        report.Changes.Calls = Enumerable.Range(0, 65).Select(i => new ReportCallReference
        {
            CallId = i.ToString("x32"), Session = new string('b', 32), Tool = "get_rooms",
            At = DemoData.Local(0, 9, 0), ModelKey = "demo-key-a", HistoryRequested = true, Success = true, ReadOnly = true
        }).ToList();
        return report;
    }

    private static AgentReport MultiModelFailureReport()
    {
        var report = FailedMutatingReport();
        report.ReportId = "callsr5";
        var first = report.Changes.Calls.First(c => c != null);
        first.Success = true;
        report.Changes.Calls.Insert(1, new ReportCallReference
        {
            CallId = first.CallId, Session = first.Session, Tool = first.Tool, At = first.At, ModelKey = "demo-key-b",
            HistoryRequested = true, Success = false, DocumentId = first.DocumentId, DocumentTitle = first.DocumentTitle
        });
        report.Changes.Calls.RemoveAt(report.Changes.Calls.Count - 1);
        return report;
    }

    private static (bool PanelExists, string Text, int Buttons) CallsPanel(DisplayMode mode, AgentReport report)
    {
        var s = new Scenario(mode, reports: new List<AgentReport> { report });
        try
        {
            s.Show();
            s.Select(report.ReportId);
            var root = mode == DisplayMode.Wide ? (System.Windows.DependencyObject)s.Wide : s.Compact;
            var calls = Visuals<Panel>(root).FirstOrDefault(p => (p.Tag as string) == "ReportCalls");
            return (calls != null, calls == null ? "" : string.Join(" ", Visuals<TextBlock>(calls).Select(t => t.Text)),
                calls == null ? -1 : Visuals<Button>(calls).Count());
        }
        finally { s.Dispose(); }
    }

    private static AgentReport FailedMutatingReport() => new AgentReport
    {
        ReportId = "callsr1", TaskId = "calls-task", Outcome = "failed", Summary = "failed call with a recorded change",
        CreatedUtc = DemoData.Local(0, 9, 0),
        Documents = new List<ReportDocument> { DemoData.DocA() },
        Changes = new ReportChanges
        {
            Complete = true,
            // null entry = legacy corrupt report row: it must be skipped, not crash the detail view.
            Calls = new List<ReportCallReference>
            {
                null,
                new ReportCallReference
                {
                    CallId = new string('a', 32), Session = new string('b', 32), Tool = "set_element_parameter_values",
                    At = DemoData.Local(0, 9, 0), ModelKey = "demo-key-a", HistoryRequested = true, Success = false,
                    DocumentId = DemoData.TokenA, DocumentTitle = "DEMO-A.rvt"
                },
                new ReportCallReference
                {
                    CallId = new string('c', 32), Session = new string('b', 32), Tool = "get_current_view_info",
                    At = DemoData.Local(0, 9, 1), ModelKey = "demo-key-a", HistoryRequested = true, Success = true, ReadOnly = true
                }
            },
            Documents = new List<ReportDocumentChanges> { DemoData.Group("d0", null, new[] { DemoData.Changed(1, "Walls") }, null) }
        }
    };

    private static AgentReport ReadOnlyFailureReport() => new AgentReport
    {
        ReportId = "callsr2", TaskId = "read-only-task", Outcome = "failed", Summary = "failed read-only query",
        CreatedUtc = DemoData.Local(0, 9, 0),
        Documents = new List<ReportDocument> { DemoData.DocA() },
        Changes = new ReportChanges
        {
            Complete = true,
            Calls = new List<ReportCallReference>
            {
                new ReportCallReference
                {
                    CallId = new string('d', 32), Session = new string('b', 32), Tool = "get_rooms",
                    At = DemoData.Local(0, 9, 0), ModelKey = "demo-key-a", HistoryRequested = true, Success = false,
                    ReadOnly = true, DocumentTitle = "DEMO-A.rvt"
                }
            }
        }
    };
}
