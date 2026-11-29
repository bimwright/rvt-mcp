using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using RvtMcp.Plugin.Localization;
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
            var seen = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
            var shown = 0;
            foreach (var call in detail.Calls)
            {
                if (shown >= VisibleCallLimit) break;
                if (!string.IsNullOrEmpty(call.Call.CallId) && !seen.Add(call.Call.CallId)) continue;
                shown++;
                var line = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                line.Children.Add(Text(call.Tool, ReportsStyles.Text));
                if (!string.IsNullOrEmpty(call.TimeText)) line.Children.Add(Text(" · " + call.TimeText, ReportsStyles.TextSecondary));
                line.Children.Add(Text(" · " + call.OutcomeText, call.Call.Success == false ? ReportsStyles.WarningText : ReportsStyles.TextSecondary));
                if (call.Call.ReadOnly == true) line.Children.Add(Text(" · " + call.ReadOnlyText, ReportsStyles.TextSecondary));
                if (call.ShowDocument)
                    line.Children.Add(Text(" · " + call.DocumentTitle, ReportsStyles.TextSecondary));
                panel.Children.Add(line);
                // Failed call with recorded model changes: earlier partial work may have committed.
                if (call.Call.Success == false && call.Call.ReadOnly != true && HasRecordedChanges(detail))
                    panel.Children.Add(new TextBlock { Text = L.T("reports.history.callFailedChanges"), Foreground = ReportsStyles.WarningText,
                        FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            }
            return panel;
        }
        private static bool HasRecordedChanges(ReportDetailViewModel detail) =>
            detail.Report.Changes?.Documents?.Any(d => d != null && (d.Added?.Count > 0 || d.Modified?.Count > 0 || d.Deleted?.Count > 0)) == true;
        private static TextBlock Text(string value, System.Windows.Media.Brush color)
            => new TextBlock { Text = value, Foreground = color, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    }
}
