using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>Compact execution trace: a query or failure is not shown as a change to the model.</summary>
    internal static class ReportCallsView
    {
        // The region sits directly in the detail panel, which is not virtualized: render a bounded window.
        internal const int VisibleCallLimit = 60;
        internal static UIElement Create(ReportDetailViewModel detail, Thickness margin)
        {
            var panel = new StackPanel { Margin = margin, Tag = "ReportCalls" };
            AutomationProperties.SetName(panel, L.T("reports.calls.title"));
            panel.Children.Add(new TextBlock { Text = L.T("reports.calls.title"), FontWeight = FontWeights.SemiBold, FontSize = 12 });
            if (detail.Calls.Count == 0)
            {
                panel.Children.Add(Text(L.T("reports.history.status.no_provenance"), ReportsStyles.TextSecondary));
                return panel;
            }
            // One call touching several models stores one reference per model: identical visible columns, so render once.
            var groups = detail.Calls.GroupBy(call => string.IsNullOrWhiteSpace(call.Call.CallId) ? Guid.NewGuid().ToString("N") : call.Call.CallId, StringComparer.Ordinal).ToList();
            var shown = 0;
            foreach (var group in groups)
            {
                if (shown >= VisibleCallLimit) break;
                shown++;
                var call = group.First();
                var failed = group.Any(item => item.Call.Success == false);
                var unknown = !failed && group.Any(item => item.Call.Success == null);
                // Mixed references must not hide a mutating failure behind a read-only sibling.
                var readOnly = group.All(item => item.Call.ReadOnly == true);
                var line = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                line.Children.Add(Text(call.Tool, ReportsStyles.Text));
                if (!string.IsNullOrEmpty(call.TimeText)) line.Children.Add(Text(" · " + call.TimeText, ReportsStyles.TextSecondary));
                line.Children.Add(Text(" · " + (failed ? L.T("reports.history.callFailed")
                    : unknown ? L.T("reports.history.callUnknown") : L.T("reports.history.callSucceeded")), failed ? ReportsStyles.WarningText : ReportsStyles.TextSecondary));
                if (readOnly) line.Children.Add(Text(" · " + call.ReadOnlyText, ReportsStyles.TextSecondary));
                if (call.ShowDocument)
                    line.Children.Add(Text(" · " + call.DocumentTitle, ReportsStyles.TextSecondary));
                panel.Children.Add(line);
                // The per-call buffer only keeps an outcome, not a per-call change count: a failed mutating
                // call therefore always warns that recorded work may already have committed.
                if (failed && !readOnly)
                    panel.Children.Add(new TextBlock { Text = L.T("reports.history.callFailedChanges"), Foreground = ReportsStyles.WarningText,
                        FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            }
            if (groups.Count > shown)
                panel.Children.Add(Text(L.T("reports.calls.more", ("count", groups.Count - shown)), ReportsStyles.TextSecondary));
            return panel;
        }
        private static TextBlock Text(string value, System.Windows.Media.Brush color)
            => new TextBlock { Text = value, Foreground = color, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    }
}
