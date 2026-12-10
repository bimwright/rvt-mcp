using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using RvtMcp.Plugin.Views;
using static H;

internal static class ReportFinishChecks
{
    public static void HostTitle()
    {
        // Motion on: the hover reveal must animate, independent of the machine's animation setting.
        ReportMotion.EnabledForTests = true;
        try { HostTitleScenario(); }
        finally { ReportMotion.EnabledForTests = null; }
    }

    private static void HostTitleScenario()
    {
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            var w = s.Window;
            Expect(w.Title == "BIMwright - Agent report" && Caption(w) == w.Title, "idle caption and taskbar title are short");
            Expect(w.CaptionArea.ToolTip == null && w.TitleText.ToolTip == null, "title details do not use a tooltip");
            Expect(System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(w.CaptionArea), "caption receives real hover input through WindowChrome");
            var runs = w.TitleText.Inlines.OfType<Run>().ToList();
            Expect(runs[0].Text == "BIM" && ReferenceEquals(runs[0].Foreground, ReportAssets.Navy)
                && runs[1].Text == "wright" && ReferenceEquals(runs[1].Foreground, ReportAssets.Green), "wordmark keeps brand colours");
            s.Select("r02");
            Expect(w.HostDetailsText.Contains("Process: 12345 - Pipe: synthetic-revit-12345"), "details identify the owning Revit, independent of report selection");
            s.Select(DemoData.LongReport);
            s.Wide.DetailScroll.ScrollToVerticalOffset(120); Pump();
            var viewTop = w.View.TranslatePoint(new Point(), w).Y;
            var offset = s.Wide.DetailScroll.VerticalOffset;
            Expect(offset > 20, "hover check starts partway through a long report");
            var focus = System.Windows.Input.Keyboard.FocusedElement;
            var host = w.TitleHostText;
            var suffix = w.TitleSuffixText;
            Expect(host.Opacity == 0 && suffix.Opacity == 1, "idle caption hides the host details layer");
            Hover(w, true);
            Expect(Caption(w).Contains("Agent report - PID 12345 - Pipe: synthetic-revit-12345"), "hover reveals host details on the title itself");
            Expect(host.HasAnimatedProperties, "Wide hover fades the host details in instead of switching at once");
            Expect(WaitFor(() => host.Opacity > 0.99 && Math.Abs(SlideX(host)) < 0.01) && suffix.Opacity == 1,
                "Wide details settle fully visible while the feature name stays");
            Expect(w.Title == "BIMwright - Agent report" && Near(w.View.TranslatePoint(new Point(), w).Y, viewTop)
                && Near(s.Wide.DetailScroll.VerticalOffset, offset) && ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, focus),
                "inline hover changes neither header height, reading position nor focus");
            s.Runtime.SetHost(new ReportHostStatus(12345, true, "TCP:12390")); Pump();
            Expect(Caption(w).Contains("PID 12345 - TCP: 12390") && !Caption(w).Contains("synthetic-revit"), "hovered title updates to the actual transport");
            Hover(w, false);
            Expect(Caption(w) == "BIMwright - Agent report", "mouse leave restores the short title");
            Expect(host.HasAnimatedProperties && WaitFor(() => host.Opacity < 0.01), "Wide mouse leave fades the host details out");
            s.Runtime.SetHost(new ReportHostStatus(12345, true, "TCP:9999")); Pump();
            Expect(Caption(w) == w.Title && host.Opacity < 0.01, "host updates while idle do not expand the title");
            Click(w.CompactButton); w.Width = w.MinWidth;
            s.Runtime.SetHost(new ReportHostStatus(12345, true, "Pipe:" + new string('p', 160))); Pump();
            var brandSize = w.TitleText.FontSize;
            var brandWidth = w.TitleText.ActualWidth;
            var brandX = w.TitleText.TranslatePoint(new Point(), w).X;
            Hover(w, true);
            Expect(Caption(w).StartsWith("BIMwright - PID 12345 - Pipe:") && Near(w.CaptionArea.ActualHeight, 32), "Compact prioritizes host information on the same row");
            Expect(WaitFor(() => host.Opacity > 0.99 && suffix.Opacity < 0.01), "Compact hover crossfades the feature name into the host details");
            Pump();
            Expect(w.TitleText.FontSize == brandSize && Near(w.TitleText.ActualWidth, brandWidth)
                && Near(w.TitleText.TranslatePoint(new Point(), w).X, brandX), "Compact hover keeps the wordmark size and position (no shrink)");
            var prefix = new FormattedText(" - PID 12345 - Pipe:", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(host.FontFamily, host.FontStyle, host.FontWeight, host.FontStretch), host.FontSize,
                host.Foreground, VisualTreeHelper.GetDpi(host).PixelsPerDip);
            Expect(prefix.Width <= host.ActualWidth, "PID and transport fit visibly at minimum Compact width");
            Expect(w.CloseButton.IsVisible && w.CloseButton.TranslatePoint(new Point(), w).X + w.CloseButton.ActualWidth <= w.ActualWidth,
                "long endpoint does not push controls outside Compact");
            Expect(host.TextTrimming == TextTrimming.CharacterEllipsis && Caption(w).Contains(new string('p', 160))
                && AutomationProperties.GetHelpText(w).Contains(new string('p', 160)), "long inline details trim visually and remain available to accessibility");
            s.Runtime.SetHost(new ReportHostStatus(12345, false, "Pipe:stale")); Pump();
            Expect(Caption(w).Contains("PID 12345 - Stopped") && !Caption(w).Contains("stale"), "stopped state clears the old endpoint in the hovered title");
            Hover(w, false);
            Expect(WaitFor(() => host.Opacity < 0.01 && suffix.Opacity > 0.99), "Compact mouse leave crossfades back to the feature name");
            Hover(w, true);
            w.Hide(); Pump();
            Expect(Caption(w) == "BIMwright - Agent report" && host.Opacity == 0 && suffix.Opacity == 1, "hiding the window resets the hover title");
        }
    }
    private static double SlideX(UIElement element) => (element.RenderTransform as TranslateTransform)?.X ?? 0;
    internal static void Hover(ReportsWindow window, bool entered)
    {
        window.CaptionArea.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
        { RoutedEvent = entered ? System.Windows.Input.Mouse.MouseEnterEvent : System.Windows.Input.Mouse.MouseLeaveEvent });
        Pump();
    }
    private static string Caption(ReportsWindow window) => window.CaptionText;

    public static void QuickPreviewFeedback()
    {
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Select("r01");
            Expect(s.Wide.QuickPreviewButton.IsEnabled && s.Wide.QuickPreviewButton.IsChecked == false, "QuickPreview starts enabled and OFF for live report with changes");
            Click(s.Wide.QuickPreviewButton);
            Expect(s.Wide.QuickPreviewButton.IsChecked == true && s.ViewModel.IsQuickPreviewActive, "QuickPreview activates and highlights toggle");
            Expect((s.Wide.QuickPreviewButton.ToolTip as string) == L.T("reports.preview.restore"), "active toggle tooltip offers restore");
            Click(s.Window.CompactButton);
            Expect(s.Compact.OpenBody.QuickPreviewButton.IsChecked == true, "Compact view inherits real active quick preview state");
            // External reset in Revit (e.g. user clicked sunglasses reset or switched view) syncs silently.
            s.Navigation.RaiseQuickPreviewChanged(new ReportQuickPreviewResult { Outcome = ReportQuickPreviewOutcome.Restored, IsActive = false, Silent = true });
            Pump();
            Expect(s.Compact.OpenBody.QuickPreviewButton.IsChecked == false && !s.ViewModel.IsQuickPreviewActive, "silent external reset clears toggle");
            // Report without changes disables QuickPreview with noChanges tooltip.
            Click(s.Window.WideButton);
            Click(s.Wide.AllFilterButton);
            s.Select("r03");
            Expect(!s.Wide.QuickPreviewButton.IsEnabled && (s.Wide.QuickPreviewButton.ToolTip as string) == L.T("reports.preview.noChanges"),
                "report with no changes disables QuickPreview with noChanges tooltip");
            // Report with changes in another model disables QuickPreview with otherModel tooltip.
            s.Select("r01");
            s.Runtime.SetActive(DemoData.ActiveB);
            Pump();
            Expect(!s.Wide.QuickPreviewButton.IsEnabled && (s.Wide.QuickPreviewButton.ToolTip as string) == L.T("reports.preview.otherModel"),
                "other-model report with changes disables QuickPreview with otherModel tooltip");
        }
    }

    public static void Motion()
    {
        try
        {
            using (var s = new Scenario(DisplayMode.Compact).Show())
            {
                var card = Visuals<ReportCard>(s.Compact).First(c => c.IsVisible);
                var height = card.ActualHeight;
                ReportMotion.EnabledForTests = true;
                ReportMotion.FadeIn(card);
                Expect(WaitFor(() => card.Opacity < 0.999, 600), "light effects animate opacity on a visible card");
                ReportMotion.EnabledForTests = false;
                ReportMotion.FadeIn(card);
                Expect(!DependencyPropertyHelper.GetValueSource(card, UIElement.OpacityProperty).IsAnimated && card.Opacity == 1 && Near(card.ActualHeight, height),
                    "reduced motion cancels effects without changing layout height");
            }
        }
        finally { ReportMotion.EnabledForTests = null; }
    }

    public static void ModeReading()
    {
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.Select(DemoData.LongReport);
            s.Wide.DetailScroll.ScrollToVerticalOffset(300);
            Pump();
            Click(s.Window.CompactButton);
            var compactScroll = InnerScroll(s.Compact.Feed);
            compactScroll.ScrollToVerticalOffset(compactScroll.VerticalOffset + 180);
            Pump();
            var compactTop = s.Compact.OpenBody.Body.TranslatePoint(new Point(), compactScroll).Y;
            Click(s.Window.WideButton);
            Expect(Near(s.Wide.DetailScroll.VerticalOffset, 300), "Wide restores its own reading offset");
            Click(s.Window.CompactButton);
            var restoredTop = s.Compact.OpenBody.Body.TranslatePoint(new Point(), InnerScroll(s.Compact.Feed)).Y;
            Expect(Near(restoredTop, compactTop), $"Compact restores its reading body position ({compactTop:0.##} -> {restoredTop:0.##})");
            Expect(s.ViewModel.SelectedReport.ReportId == DemoData.LongReport, "mode bookmarks preserve the selected report");
        }
    }
}
