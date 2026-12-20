using System.Collections.Generic;
using System.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using static H;

internal static class ReportWarmUpChecks
{
    /// <summary>The warm-up shares no style with the UI thread, even when the user opens the real window while it runs, and leaves no handler behind.</summary>
    public static void WarmUp()
    {
        foreach (var dark in new[] { false, true })
            foreach (var mode in new[] { ReportsWindowMode.Wide, ReportsWindowMode.Compact })
            {
                var when = mode + (dark ? ", dark" : ", light");
                var problems = new List<string>();
                var handlers = LanguageHandlers();
                var thread = ReportsWarmUp.Start(mode, dark, message => { lock (problems) problems.Add(message); });
                Expect(thread.IsBackground, when + ": the warm-up never keeps Revit open");
                using (var s = new Scenario(mode == ReportsWindowMode.Wide ? DisplayMode.Wide : DisplayMode.Compact).Show())
                {
                    s.Window.SetDarkTheme(!dark);
                    s.Window.SetDarkTheme(dark);
                    s.ViewModel.Filter = ReportFilter.All;
                    s.Select(DemoData.BulkReport);
                    Expect(thread.Join(20000), when + ": the warm-up ends by itself");
                    Pump();
                    s.Select(s.ViewModel.Reports.First().ReportId);
                }
                lock (problems) Expect(problems.Count == 0, when + ": " + string.Join("; ", problems));
                Expect(LanguageHandlers() == handlers, when + ": no language handler is left");
            }
    }
}
