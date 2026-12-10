using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using static H;

internal static class ReportThemeChecks
{
    /// <summary>31. Report settings popover: Element zoom steps 50–200 %, persists, and propagates ZoomFactor to navigation &amp; preview.</summary>
    public static void ZoomSettings()
    {
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            var w = s.Window;
            Expect(w.State.ZoomPercent == 100 && w.ZoomValue.Text == L.T("reports.zoom.value", ("percent", 100)) && !w.ResetZoomButton.IsEnabled,
                "zoom starts at 100% with Reset disabled");

            Click(w.SettingsButton);
            Expect(WaitFor(() => w.SettingsPopup.IsOpen), "Settings popover opens");
            Click(w.ZoomWiderButton);
            Expect(w.State.ZoomPercent == 75 && s.Saved.Last().ZoomPercent == 75 && w.ResetZoomButton.IsEnabled, "Wider step saves 75%");
            Click(w.ZoomWiderButton);
            Expect(w.State.ZoomPercent == 50 && !w.ZoomWiderButton.IsEnabled, "Wider stops at 50%");

            // Clicking an element link passes ZoomFactor = 0.50
            Click(s.Wide.Body.Document.Blocks.SelectMany(InlinesOf).OfType<Hyperlink>().First());
            Expect(Math.Abs(s.Navigation.Requests.Last().ZoomFactor - 0.5) < 0.001, "navigation request carries 0.50 ZoomFactor");

            // Clicking QuickPreview passes ZoomFactor = 0.50
            Click(s.Wide.QuickPreviewButton);
            Expect(Math.Abs(s.Navigation.PreviewRequests.Last().ZoomFactor - 0.5) < 0.001, "quick preview carries 0.50 ZoomFactor");

            Click(w.ZoomTighterButton);
            Click(w.ZoomTighterButton);
            Click(w.ZoomTighterButton);
            Click(w.ZoomTighterButton);
            Expect(w.State.ZoomPercent == 200 && !w.ZoomTighterButton.IsEnabled, "Tighter stops at 200%");
            Click(s.Wide.Body.Document.Blocks.SelectMany(InlinesOf).OfType<Hyperlink>().First());
            Expect(Math.Abs(s.Navigation.Requests.Last().ZoomFactor - 2.0) < 0.001, "navigation request carries 2.00 ZoomFactor");

            Click(w.ResetZoomButton);
            Expect(w.State.ZoomPercent == 100 && s.Saved.Last().ZoomPercent == 100 && !w.ResetZoomButton.IsEnabled, "Reset returns zoom to 100%");
            w.SettingsPopup.IsOpen = false;
        }
    }

    /// <summary>32. Status message auto-hides with fade after 10 s (accelerated in test), cancels &amp; re-shows on new action.</summary>
    public static void StatusAutoFade()
    {
        try
        {
            ReportsWindow.StatusAutoHideDelayForTests = TimeSpan.FromMilliseconds(90);
            ReportMotion.EnabledForTests = false;
            using (var s = new Scenario(DisplayMode.Wide).Show())
            {
                var w = s.Window;
                Expect(!w.IsStatusMessageFaded && w.StatusContent.Opacity == 1, "idle hint stays visible");

                Click(s.Wide.QuickPreviewButton);
                Expect(!w.IsStatusMessageFaded && w.StatusContent.Opacity == 1 && !string.IsNullOrEmpty(s.ViewModel.StatusText),
                    "action shows status immediately at full opacity");

                Expect(WaitFor(() => w.IsStatusMessageFaded && w.StatusContent.Opacity < 0.05, 1500),
                    "status message fades out after timeout");
                Expect(Near(w.StatusBar.ActualHeight, 26), "fading status keeps bar height at 26 DIP without shifting layout");

                // Next action cancels fade and brings message back cleanly.
                Click(s.Wide.QuickPreviewButton);
                Expect(!w.IsStatusMessageFaded && w.StatusContent.Opacity == 1, "subsequent action restores status visibility");
            }
        }
        finally
        {
            ReportsWindow.StatusAutoHideDelayForTests = null;
            ReportMotion.EnabledForTests = null;
        }
    }

    /// <summary>33. Optical Glass Light &amp; Dark themes: live switch preserves selection/scroll, Dark wordmark/cards/links, GlassLens bounds.</summary>
    public static void OpticalGlassThemes()
    {
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            var w = s.Window;
            s.Select(DemoData.LongReport);
            s.Wide.DetailScroll.ScrollToVerticalOffset(180);
            Pump();

            Expect(!w.IsDarkTheme && ColorOf(w.Background) == Hex(0xFFFFFF), "starts in Sculpted Light Glass");
            // Verify Wide GlassLens aligns with Active filter button
            var lensX = (s.Wide.FilterLens.RenderTransform as TranslateTransform)?.X ?? -1;
            Expect(Math.Abs(lensX) < 1.5 && Math.Abs(s.Wide.FilterLens.Width - s.Wide.ActiveFilterButton.ActualWidth) < 1.5,
                "Wide GlassLens tracks Active filter button bounds");

            // Switch live to Dark Smoked Glass
            w.SetDarkTheme(true);
            Pump();
            Expect(w.IsDarkTheme && ColorOf(w.Background) == Hex(0x101725), "live switch applies Dark Smoked Glass surface");
            var runs = w.TitleText.Inlines.OfType<Run>().ToList();
            Expect(ColorOf(runs[0].Foreground) == Hex(0xCBD5E1) && ColorOf(runs[1].Foreground) == Hex(0x34D399),
                "Dark Smoked Glass uses high-contrast BIMwright wordmark");
            Expect(s.ViewModel.SelectedReport?.ReportId == DemoData.LongReport && Near(s.Wide.DetailScroll.VerticalOffset, 180),
                "live theme switch preserves selection and reading scroll position");

            // Switch to All filter and verify GlassLens settles accurately on All button width after slide animation
            Click(s.Wide.AllFilterButton);
            var allX = s.Wide.AllFilterButton.TranslatePoint(new Point(0, 0), (UIElement)s.Wide.FilterLens.Parent).X;
            Expect(WaitFor(() =>
            {
                var x = (s.Wide.FilterLens.RenderTransform as TranslateTransform)?.X ?? -1;
                return Math.Abs(x - allX) < 1.5 && Math.Abs(s.Wide.FilterLens.Width - s.Wide.AllFilterButton.ActualWidth) < 1.5;
            }, 600), "GlassLens tracks All filter button accurately");

            // Compact mode in Dark theme
            Click(w.CompactButton);
            Pump();
            Expect(w.IsDarkTheme && ColorOf(s.Compact.Feed.Background) == Hex(0x090E18), "Compact feed uses Dark Smoked canvas");

            // Switch back live to Sculpted Light Glass
            w.SetDarkTheme(false);
            Pump();
            Expect(!w.IsDarkTheme && ColorOf(w.Background) == Hex(0xFFFFFF), "switching back restores Sculpted Light Glass");
        }
    }

    /// <summary>34. Clicking Delete enters confirmation and automatically reverts to X after 5 s (accelerated in test) if not confirmed.</summary>
    public static void DeleteConfirmAutoCancel()
    {
        try
        {
            ReportsWindow.DeleteConfirmTimeoutForTests = TimeSpan.FromMilliseconds(90);
            using (var s = new Scenario(DisplayMode.Wide).Show())
            {
                s.Select("r04");
                Click(s.Wide.DeleteButton);
                Pump();
                Expect(s.ViewModel.IsDeleteConfirmationPending && (s.Wide.DeleteButton.Content as string) == L.T("reports.delete.confirm"),
                    "first click enters delete confirmation");
                Expect(WaitFor(() => !s.ViewModel.IsDeleteConfirmationPending && (s.Wide.DeleteButton.Content as string) == "\uE711", 1500),
                    "delete confirmation auto-cancels back to X after timeout");
                Expect(s.Runtime.Deleted.Count == 0, "auto-cancel does not delete the report");
            }
            using (var s = new Scenario(DisplayMode.Compact).Show())
            {
                s.Select("r05");
                Click(s.Compact.OpenBody.DeleteButton);
                Pump();
                Expect(s.ViewModel.IsDeleteConfirmationPending, "compact: first click enters delete confirmation");
                Expect(WaitFor(() => !s.ViewModel.IsDeleteConfirmationPending && (s.Compact.OpenBody.DeleteButton.Content as string) == "\uE711", 1500),
                    "compact: delete confirmation auto-cancels back to X");
            }
        }
        finally
        {
            ReportsWindow.DeleteConfirmTimeoutForTests = null;
        }
    }

    private static System.Collections.Generic.IEnumerable<Inline> InlinesOf(Block block)
    {
        if (block is Paragraph p)
            foreach (var inline in p.Inlines) yield return inline;
        else if (block is Section sec)
            foreach (var child in sec.Blocks)
                foreach (var inline in InlinesOf(child)) yield return inline;
        else if (block is List list)
            foreach (var item in list.ListItems)
                foreach (var child in item.Blocks)
                    foreach (var inline in InlinesOf(child)) yield return inline;
    }
}
