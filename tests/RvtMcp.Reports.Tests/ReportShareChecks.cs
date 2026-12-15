using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using static H;

/// <summary>BW-REPORT-001 RC-UI-01..04 and RC-AGT-01 on the real Reports window.</summary>
internal static class ReportShareChecks
{
    private const string ImportedId = "0123456789abcdef0123456789abcdef";
    private const string ImportedPath = @"C:\Synthetic\reports\imported\20261215T080000000Z-" + ImportedId + ".json";

    private static AgentReport Imported(string id, string matchName)
    {
        var report = DemoData.Report(id, "completed", "Shared clash review", DemoData.Local(0, 9, 0),
            new ReportDocument { Ref = "d0", Title = matchName + "_someone", MatchName = matchName },
            body: "Check [the ducts](revit:#0).", links: new[] { DemoData.Link("the ducts", "d0", DemoData.Element(301, "Ducts")) },
            changes: DemoData.Changes(true, false, DemoData.Group("d0", null, new[] { DemoData.Changed(301, "Ducts") }, null)));
        report.Source = new ReportSource { HostYear = 2024 };
        report.Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = "source-" + id, SharedBy = "Synthetic Sender",
            SharedNote = "Please check level 3.", ImportedUtc = "2026-12-15T08:00:00.0000000Z" };
        return report;
    }

    private static string Texts(DependencyObject root) => string.Join(" | ", Visuals<TextBlock>(root).Select(t => t.Text));

    private static void Wait(Task task, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            Pump();
            if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException(what + " did not finish");
            Thread.Sleep(2);
        }
        task.GetAwaiter().GetResult();
        Pump();
    }

    public static void Share()
    {
        var reports = DemoData.Reports();
        reports.Add(Imported(ImportedId, "Synthetic Tower"));
        using (var s = new Scenario(DisplayMode.Wide, reports: reports).Show())
        {
            s.Runtime.ImportedFiles[ImportedId] = ImportedPath;
            Expect(s.Window.AllowDrop, "the window accepts dropped files (RC-UI-02)");
            Expect(s.Window.ImportButton.IsVisible, "Import is visible in Wide mode");

            // A local report: Share first in the action bar, History shown, no shared chips or banner.
            s.ViewModel.Filter = ReportFilter.All;
            s.Select(s.ViewModel.Reports.First(r => r.Report.Share == null).ReportId);
            var actions = (Panel)s.Wide.ShareButton.Parent;
            Expect(actions.Children.IndexOf(s.Wide.ShareButton) == 0 && actions.Children.IndexOf(s.Wide.DeleteButton) == actions.Children.Count - 1,
                "action bar is [Share] [Quick Preview] [Delete] (RC-UI-01)");
            Expect(ReferenceEquals(s.Wide.ShareButton.Command, s.ViewModel.ShareCommand) && s.Wide.ShareButton.IsEnabled, "Share runs the view model's command");
            Expect(s.Wide.History.Visibility == Visibility.Visible, "a local report keeps History");
            Expect(s.Wide.RebindBanner.Visibility == Visibility.Collapsed, "a local report shows no re-link banner (RC-AGT-01)");
            Expect(!Texts(s.Wide.Meta).Contains(L.T("reports.shared.chip")), "a local report has no Shared chip");

            // The imported report: chips, note, created-on line, no History, banner with Copy prompt.
            s.Select(ImportedId);
            var meta = Texts(s.Wide.Meta);
            Expect(meta.Contains(L.T("reports.shared.chip")) && meta.Contains(L.T("reports.shared.from", ("name", "Synthetic Sender")))
                && meta.Contains(L.T("reports.shared.createdOn", ("year", 2024))), "Shared, From and Created on show (RC-UI-03): " + meta);
            Expect(s.Wide.SharedNoteHost.Child != null && Texts(s.Wide.SharedNoteHost).Contains("Please check level 3."), "the sender's note shows as plain text");
            Expect(s.Wide.History.Visibility == Visibility.Collapsed, "an imported report hides History (RC-UI-03)");
            Expect(s.Wide.RebindBanner.Visibility == Visibility.Visible && s.Wide.RebindBanner.Text.Text.Contains("Synthetic Tower"),
                "the banner names the report's model when no open model matches (RC-AGT-01)");
            Click(s.Wide.RebindBanner.CopyButton);
            var prompt = s.Runtime.Copied.LastOrDefault() ?? "";
            Expect(prompt.Contains(ReportsViewModel.RebindSkillName) && prompt.Contains(ImportedPath), "Copy prompt carries the skill name and the full file path: " + prompt);

            // The same name open: links live, banner gone.
            s.Runtime.SetActive(new ActiveDocumentIdentity { Token = "other-token", Title = "synthetic tower.rvt", MatchName = "Synthetic Tower" });
            Pump();
            Expect(s.Wide.RebindBanner.Visibility == Visibility.Collapsed, "the banner hides when the open model has the report's name");
            Expect(s.ViewModel.SelectedDetail.Links.All(l => l.IsLive), "links of an imported report go live by model name (RC-MAT-01)");

            // Elements not found: the status line offers the prompt, and auto-fade disables & collapses it.
            ReportsWindow.StatusAutoHideDelayForTests = TimeSpan.FromMilliseconds(30);
            try
            {
                s.Navigation.Next = new ReportNavigationResult { Outcome = ReportNavigationOutcome.ElementsGone };
                s.Navigation.Navigate(new ReportNavigationRequest());
                Pump();
                Expect(s.Window.StatusPromptButton.Visibility == Visibility.Visible && s.Window.StatusContent.IsHitTestVisible,
                    "missing elements of an imported report offer Copy prompt on the status line");
                Expect(WaitFor(() => s.Window.IsStatusMessageFaded && s.Window.StatusPromptButton.Visibility == Visibility.Collapsed
                    && !s.Window.StatusContent.IsHitTestVisible),
                    "auto-fade disables hit-testing and collapses the status prompt button");
                s.Navigation.Next = null;
            }
            finally { ReportsWindow.StatusAutoHideDelayForTests = null; }

            // Drag & drop directly over ReportBodyView (read-only RichTextBox) still reaches ReportsWindow via PreviewDragOver/PreviewDrop.
            var dropped = Imported("0123456789abcdef0123456789abcde0", "Synthetic Tower");
            dropped.Summary = "Dropped over reading pane";
            var dropPath = @"C:\Synthetic\in\dropped.bwreport";
            s.Runtime.ImportSources[dropPath] = dropped;
            var overArgs = NewDragEventArgs(DragDrop.PreviewDragOverEvent, s.Wide.Body, new[] { dropPath });
            s.Wide.Body.RaiseEvent(overArgs);
            Expect(overArgs.Handled && overArgs.Effects == DragDropEffects.Copy,
                "PreviewDragOver over ReportBodyView accepts .bwreport FileDrop");
            var textPreview = NewDataDragEventArgs(DragDrop.PreviewDragOverEvent, s.Wide.Body, new DataObject(DataFormats.UnicodeText, "note"));
            s.Wide.Body.RaiseEvent(textPreview);
            Expect(!textPreview.Handled, "PreviewDragOver leaves non-file drags unhandled for child controls");
            var textBubble = NewDataDragEventArgs(DragDrop.DragOverEvent, s.Wide.Body, new DataObject(DataFormats.UnicodeText, "note"));
            s.Wide.Body.RaiseEvent(textBubble);
            Expect(textBubble.Handled && textBubble.Effects == DragDropEffects.None,
                "Bubbling DragOver rejects unhandled non-file drags on the window");
            var dropArgs = NewDragEventArgs(DragDrop.PreviewDropEvent, s.Wide.Body, new[] { dropPath });
            s.Wide.Body.RaiseEvent(dropArgs);
            Expect(dropArgs.Handled, "PreviewDrop over ReportBodyView handles FileDrop");
            Wait(s.ViewModel.PendingImport, "drop import");
            Expect(WaitFor(() => s.ViewModel.SelectedReport?.ReportId == dropped.ReportId),
                "dropping over ReportBodyView imports and opens the report");
            s.Select(ImportedId);

            // Share dialog in Dark theme: TextBoxes adopt the dark palette instead of unthemed white Aero2.
            s.Window.SetDarkTheme(true);
            Pump();
            var darkDialog = s.Window.CreateShareDialog();
            Expect(ReferenceEquals(darkDialog.FromBox.Background, ReportsPalette.Dark.CardBackground)
                && ReferenceEquals(darkDialog.FromBox.Foreground, ReportsPalette.Dark.Text)
                && ReferenceEquals(darkDialog.NoteBox.Background, ReportsPalette.Dark.CardBackground)
                && ReferenceEquals(darkDialog.NoteBox.Foreground, ReportsPalette.Dark.Text),
                "Share dialog TextBoxes follow the Dark Smoked Glass palette");
            darkDialog.Close();
            s.Window.SetDarkTheme(false);
            Pump();

            // Share dialog: remembered From, changes option, export off the dialog.
            s.Runtime.SharedBy = "Remembered Name";
            var dialog = s.Window.CreateShareDialog();
            Expect(dialog.FromBox.Text == "Remembered Name" && dialog.NoteBox.MaxLength == 500, "Share starts with the remembered From and a 500-character note");
            Expect(dialog.IncludeChangesBox.Visibility == Visibility.Visible && dialog.IncludeChangesBox.IsChecked == true,
                "Include changed elements is shown and on for a report with changes");
            dialog.FromBox.Text = "New Sender";
            var export = dialog.Export(@"C:\Synthetic\out\shared.bwreport");
            Wait(export, "export");
            Expect(s.Runtime.ExportedPaths.Contains(@"C:\Synthetic\out\shared.bwreport") && s.Runtime.SharedBy == "New Sender", "Export writes the file and remembers From");
            Expect(s.Window.StatusText.Text == L.T("reports.status.exported", ("file", "shared.bwreport")), "the status line names the exported file");
            dialog.Close();

            // Compact: same pieces in the open card.
            Click(s.Window.CompactButton);
            s.Select(ImportedId);
            var card = Visuals<CompactCardBody>(s.Compact).Single();
            Expect(card.ShareButton != null && card.History.Visibility == Visibility.Collapsed, "Compact has Share and hides History for an imported report");
            Expect(Texts(card).Contains(L.T("reports.shared.chip")), "Compact shows the Shared chip");
            Expect(s.Window.ImportButton.IsVisible, "Import is visible in Compact mode");

            // Import: summary on the status line, the report opens.
            var second = Imported("fedcba9876543210fedcba9876543210", "Synthetic Tower");
            second.Summary = "Second shared review";
            s.Runtime.ImportSources[@"C:\Synthetic\in\second.bwreport"] = second;
            Wait(s.ViewModel.ImportAsync(new[] { @"C:\Synthetic\in\second.bwreport", @"C:\Synthetic\in\broken.bwreport" }), "import");
            Expect(WaitFor(() => s.ViewModel.SelectedReport?.ReportId == second.ReportId), "the imported report opens (RC-UI-02)");
            Expect(s.Window.StatusText.Text == L.T("reports.status.importedMany", ("imported", 1), ("skipped", 1)), "the status line sums up the import: " + s.Window.StatusText.Text);
        }

        // Empty list: Import still reachable, and a Share dialog with no selection disables Export.
        using (var s = new Scenario(DisplayMode.Wide, reports: new System.Collections.Generic.List<AgentReport>()).Show())
        {
            Expect(s.Window.ImportButton.IsVisible && s.Window.ImportButton.IsEnabled, "Import is visible with an empty list (RC-UI-02)");
            var emptyDialog = s.Window.CreateShareDialog();
            Expect(!emptyDialog.ExportButton.IsEnabled, "Share dialog disables Export when no report is selected");
            emptyDialog.Close();
        }
    }

    private static DragEventArgs NewDragEventArgs(RoutedEvent routedEvent, DependencyObject target, string[] files) =>
        NewDataDragEventArgs(routedEvent, target, new DataObject(DataFormats.FileDrop, files));

    private static DragEventArgs NewDataDragEventArgs(RoutedEvent routedEvent, DependencyObject target, IDataObject data)
    {
        var ctor = typeof(DragEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Length == 5);
        var args = (DragEventArgs)ctor.Invoke(new object[]
        {
            data,
            DragDropKeyStates.None,
            DragDropEffects.Copy,
            target,
            new Point(10, 10)
        });
        args.RoutedEvent = routedEvent;
        return args;
    }
}
