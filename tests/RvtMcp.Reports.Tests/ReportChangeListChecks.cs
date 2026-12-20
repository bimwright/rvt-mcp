using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using static H;

internal static class ReportChangeListChecks
{
    private const int MostRows = 200;

    /// <summary>Only rows near the visible part exist, every visible one does, and each sits where a WrapPanel puts it.</summary>
    public static void VisibleRows()
    {
        Placement();
        using (var s = new Scenario(DisplayMode.Wide).Show())
        {
            s.ViewModel.Filter = ReportFilter.All;
            s.Select(DemoData.BulkReport);
            var panel = Visuals<ReportChangeItemsPanel>(s.Wide).Single();
            var scroll = s.Wide.DetailScroll;
            Covered(panel, scroll, "first group");
            while (Visuals<Button>(s.Wide.Changes).Any()) Click(Visuals<Button>(s.Wide.Changes).Single());
            Expect(panel.Shown == DemoData.BulkCount, "every item is listed: " + panel.Shown);
            for (var offset = 0.0; offset < scroll.ScrollableHeight; offset += scroll.ViewportHeight * 2.7)
            {
                scroll.ScrollToVerticalOffset(offset);
                Pump();
                Covered(panel, scroll, "offset " + offset);
            }
            scroll.ScrollToEnd();
            Pump();
            Expect(panel.IsBuilt(DemoData.BulkCount - 1), "the last item is built at the end");
            s.Window.Width -= 170;
            Pump();
            Covered(panel, scroll, "narrower window");

            scroll.ScrollToTop();
            Pump();
            panel.BringIntoView(new Rect(0, 0, 10, 10));
            Pump();
            var link = Visuals<TextBlock>(panel).First().Inlines.OfType<Hyperlink>().Single();
            Keyboard.Focus(link);
            Expect(link.IsKeyboardFocused, "a change link takes the keyboard focus");
            scroll.ScrollToEnd();
            Pump();
            Expect(link.IsKeyboardFocused && panel.IsBuilt(0) && !panel.IsBuilt(MostRows), "the focused row stays when it scrolls out of view");
            Covered(panel, scroll, "end with a focused row above");

            s.Wide.Changes.IsExpanded = false;
            Pump();
            scroll.ScrollToTop();
            Pump();
            s.Wide.Changes.IsExpanded = true;
            Pump();
            Covered(panel, scroll, "collapsed and expanded");
        }
        using (var s = new Scenario(DisplayMode.Compact).Show())
        {
            s.ViewModel.Filter = ReportFilter.All;
            s.Select(DemoData.BulkReport);
            Click(s.Compact.OpenBody.Chip);
            var scroll = InnerScroll(s.Compact.Feed);
            var panel = Visuals<ReportChangeItemsPanel>(s.Compact).Single();
            Covered(panel, scroll, "compact");
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 600);
            Pump();
            Covered(panel, scroll, "compact, scrolled");
            s.Window.Hide();
            Pump();
            s.Window.Show();
            s.WaitForRefresh();
            Covered(Visuals<ReportChangeItemsPanel>(s.Compact).Single(), scroll, "compact, hidden and shown");
        }
    }

    private static void Placement()
    {
        // Different widths and, with the larger "Floors" rows, different heights in one line.
        var names = new[] { "Pipes", "壁", "Structural Framing Connections", null, "構造フレーム", "Floors" };
        var elements = Enumerable.Range(0, 240).Select(i => DemoData.Changed(i % 7 == 0 ? i : 1000000L * (i % 11 + 1), names[i % names.Length])).ToList();
        var changes = new ChangeSectionViewModel(DemoData.Changes(true, false, DemoData.Group("d0", elements, null, elements.Take(40))),
            new List<ReportDocument> { DemoData.DocA() }, new FakeNavigation(), () => DemoData.ActiveA);
        foreach (var items in new[] { changes.Documents[0].Added, changes.Documents[0].Deleted })
        {
            var scale = new DpiScale(1, 1);
            TextBlock Row(ChangeItemViewModel item)
            {
                var row = ReportChangesView.CreateRow(item, "tip", ReportsPalette.Light);
                // WPF hands a new child the DPI of its window only in a per-monitor DPI aware process; this one is not.
                VisualTreeHelper.SetRootDpi(row, scale);
                if (item.Category == "Floors") row.FontSize = 21;
                return row;
            }
            var expected = new WrapPanel();
            foreach (var item in items) expected.Children.Add(Row(item));
            var panel = new ReportChangeItemsPanel(items, items.Count, Row);
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            stack.Children.Add(panel);
            stack.Children.Add(expected);
            var window = new Window { Width = 900, Height = 300, ShowActivated = false, UseLayoutRounding = true,
                FontFamily = ReportsStyles.Ui, FontSize = 12.5, Content = new ScrollViewer { Content = stack } };
            window.Show();
            try
            {
                foreach (var dpi in new[] { 1.0, 1.25, 1.75 })
                {
                    scale = new DpiScale(dpi, dpi);
                    VisualTreeHelper.SetRootDpi(window, scale);
                    foreach (var width in new[] { 180.0, 517.3, 803 })
                    {
                        stack.Width = width;
                        Pump();
                        for (var i = 0; i < items.Count; i++)
                        {
                            var want = VisualTreeHelper.GetOffset(expected.Children[i]);
                            Expect(Near(want.X, panel.PlaceOf(i).X) && Near(want.Y, panel.PlaceOf(i).Y),
                                $"item {i} at width {width}, DPI {dpi}: {panel.PlaceOf(i)} instead of {want}");
                        }
                        Expect(Near(panel.ActualHeight, expected.ActualHeight), $"height at width {width}, DPI {dpi}: {panel.ActualHeight} instead of {expected.ActualHeight}");
                    }
                }
            }
            finally { window.Close(); }
        }
    }

    private static void Covered(ReportChangeItemsPanel panel, ScrollViewer scroll, string when)
    {
        Expect(panel.Children.Count <= MostRows, $"{when}: {panel.Children.Count} rows built of {panel.Shown}");
        var top = panel.TransformToAncestor(scroll).Transform(new Point()).Y;
        for (var i = 0; i < panel.Shown; i++)
        {
            var y = top + panel.PlaceOf(i).Y;
            if (y > -15 && y < scroll.ViewportHeight) Expect(panel.IsBuilt(i), $"{when}: item {i} is in view but not built");
        }
        foreach (TextBlock row in panel.Children)
            Expect(row.IsVisible && row.ActualWidth > 0, when + ": a built row has no size");
    }
}
