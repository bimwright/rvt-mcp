using System;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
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
            var main = Thread.CurrentThread.ManagedThreadId;
            var calls = 0; var worker = 0; var offset = -1;
            s.Runtime.HistoryReader = (id, callOffset, elementOffset) =>
            {
                Interlocked.Increment(ref calls); worker = Thread.CurrentThread.ManagedThreadId; offset = elementOffset;
                return new JObject { ["status"] = "references", ["calls"] = new JArray(new JObject {
                    ["call_id"] = new string('a', 32), ["tool"] = "synthetic", ["status"] = "available",
                    ["record_id"] = "record-1", ["reason_status"] = "recorded", ["reason"] = new JObject { ["reason"] = "Synthetic request" },
                    ["elements"] = new JArray(new JObject { ["id"] = 1, ["kind"] = "modified", ["before"] = "old", ["after"] = "new" }),
                    ["next_element_offset"] = elementOffset == 0 ? (JToken)10 : JValue.CreateNull() }) };
            };
            Expect(calls == 0, "collapsed History performs no I/O");
            var history = Visuals<ReportHistoryView>(s.Wide).Single(); history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("Synthetic request")), "expanded History shows the exact reason");
            Expect(worker != main && calls == 1, "History reads once on a worker thread");
            Expect(Texts(history).Contains("record-1") && Texts(history).Contains("old") && Texts(history).Contains("new"), "record ID and before/after are visible");
            var more = Visuals<Button>(history).Single(b => (b.Content as string) == "More elements"); Click(more);
            Expect(WaitFor(() => offset == 10 && calls == 2), "History pages elements independently");
            Click(s.Window.CompactButton);
            var compact = Visuals<ReportHistoryView>(s.Compact).Single();
            Expect(compact.IsExpanded && WaitFor(() => Texts(compact).Contains("Synthetic request")), "History expansion and page survive a mode switch");
        }

        // Out-of-range call page shows localized back hint instead of raw reports.history.status.references key.
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, callOffset, elementOffset) => new JObject
            {
                ["status"] = "references",
                ["total_calls"] = 1,
                ["calls"] = new JArray()
            };
            s.ViewModel.SelectedDetail.HistoryCallOffset = 1;
            var history = Visuals<ReportHistoryView>(s.Wide).Single();
            history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("No calls on this page")), "out-of-range call page shows localized back hint");
            Expect(!Texts(history).Contains("reports.history.status.references"), "never leaks raw status key");
            Expect(Visuals<Button>(history).Single(b => (b.Content as string) == "Previous call").IsEnabled, "Previous call button is enabled");
        }

        // Zero-elements call shows explicit empty message.
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, callOffset, elementOffset) => new JObject
            {
                ["status"] = "references",
                ["total_calls"] = 1,
                ["calls"] = new JArray(new JObject
                {
                    ["call_id"] = new string('b', 32), ["tool"] = "synthetic", ["status"] = "available",
                    ["complete"] = true, ["success"] = true, ["total_elements"] = 0, ["elements"] = new JArray()
                })
            };
            var history = Visuals<ReportHistoryView>(s.Wide).Single();
            history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("No element changes recorded")), "zero-element call renders explicit empty state");
        }

        // Out-of-range element page vs offset-0 recorded-but-unread elements.
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, callOffset, elementOffset) => new JObject
            {
                ["status"] = "references",
                ["total_calls"] = 1,
                ["calls"] = new JArray(new JObject
                {
                    ["call_id"] = new string('c', 32), ["tool"] = "synthetic", ["status"] = "available",
                    ["complete"] = true, ["success"] = true, ["total_elements"] = 12, ["elements"] = new JArray()
                })
            };
            s.ViewModel.SelectedDetail.HistoryElementOffset = 10;
            var history = Visuals<ReportHistoryView>(s.Wide).Single();
            history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("No elements on this page")), "out-of-range element page guides user back");
            Expect(!Texts(history).Contains("No element changes recorded"), "out-of-range element page does not claim zero changes");
            Expect(Visuals<Button>(history).Single(b => (b.Content as string) == "Previous elements").IsEnabled, "Previous elements button is enabled");
        }
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, callOffset, elementOffset) => new JObject
            {
                ["status"] = "references",
                ["total_calls"] = 1,
                ["calls"] = new JArray(new JObject
                {
                    ["call_id"] = new string('d', 32), ["tool"] = "synthetic", ["status"] = "available",
                    ["complete"] = true, ["success"] = true, ["total_elements"] = 12, ["elements"] = new JArray()
                })
            };
            var history = Visuals<ReportHistoryView>(s.Wide).Single();
            history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("Refresh to retry")), "offset 0 with unread elements offers refresh");
            Expect(!Texts(history).Contains("No elements on this page"), "offset 0 does not point at disabled Previous elements");
        }

        // Deleted element without category omits trailing separator, and structured parameter row renders as Param = display.
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Runtime.HistoryReader = (id, callOffset, elementOffset) => new JObject
            {
                ["status"] = "references",
                ["total_calls"] = 1,
                ["calls"] = new JArray(new JObject
                {
                    ["call_id"] = new string('e', 32), ["tool"] = "set_element_parameter_values", ["status"] = "available",
                    ["complete"] = true, ["success"] = true, ["total_elements"] = 1,
                    ["elements"] = new JArray(new JObject
                    {
                        ["id"] = 7, ["kind"] = "deleted", ["category"] = JValue.CreateNull(),
                        ["before"] = new JObject { ["parameter"] = "Comments", ["value"] = "raw-old", ["display"] = "Room A" },
                        ["after"] = new JObject { ["parameter"] = "Comments", ["value"] = "raw-new", ["display"] = "Room B" }
                    })
                })
            };
            var history = Visuals<ReportHistoryView>(s.Wide).Single();
            history.IsExpanded = true;
            Expect(WaitFor(() => Texts(history).Contains("Comments = Room A") && Texts(history).Contains("Comments = Room B")),
                "structured parameter rows render as Param = display");
            Expect(Texts(history).Contains("deleted · #7") && !Texts(history).Contains("#7 ·"),
                "missing category omits trailing separator");
        }
    }
}
