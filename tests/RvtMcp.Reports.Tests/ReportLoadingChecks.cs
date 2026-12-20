using System;
using System.Linq;
using System.Threading;
using System.Windows;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using static H;

internal static class ReportLoadingChecks
{
    /// <summary>The cover stays over the view until the first load ends, well or badly, and never comes back for a reload.</summary>
    public static void Cover()
    {
        foreach (var mode in new[] { DisplayMode.Wide, DisplayMode.Compact })
            foreach (var motion in new[] { true, false })
            {
                var when = mode + (motion ? ", motion" : ", reduced motion");
                ReportMotion.EnabledForTests = motion;
                try
                {
                    using (var loaded = new ManualResetEventSlim())
                    using (var s = new Scenario(mode))
                    {
                        s.Runtime.BeforeLoad = loaded.Wait;
                        try
                        {
                            s.Window.Show();
                            Pump();
                            var cover = s.Window.LoadingCover;
                            Expect(cover != null && cover.IsVisible && cover.Text == L.T("reports.list.loading"), when + ": the cover names the load");
                            Expect(cover.ActualWidth >= s.Window.View.ActualWidth && cover.ActualHeight >= s.Window.View.ActualHeight, when + ": it covers the whole view");
                            Expect(cover.IsSpinning == motion, when + ": the ring turns only when motion is on");
                            Expect(WaitFor(() => cover.IsContentShown), when + ": a longer load shows the ring and text");

                            s.Window.SetDarkTheme(true);
                            Expect(ReferenceEquals(cover.Background, ReportsPalette.Dark.Surface), when + ": the cover follows the theme");
                            s.Window.SetDarkTheme(false);
                            L.SetLanguage("fr");
                            Pump();
                            var french = cover.Text;
                            L.SetLanguage("en");
                            Pump();
                            Expect(french != cover.Text && cover.Text == L.T("reports.list.loading"), when + ": the cover follows the language");
                            s.ViewModel.Mode = mode == DisplayMode.Wide ? DisplayMode.Compact : DisplayMode.Wide;
                            Pump();
                            Expect(ReferenceEquals(s.Window.LoadingCover, cover) && cover.IsVisible, when + ": a mode switch keeps the cover");
                            s.ViewModel.Mode = mode;
                            Pump();
                        }
                        finally { loaded.Set(); }
                        s.WaitForRefresh();
                        Expect(s.Window.LoadingCover == null && !Visuals<ReportsLoadingCover>(s.Window).Any() && s.ViewModel.Reports.Count > 0, when + ": the cover is gone when the list is ready");

                        loaded.Reset();
                        try
                        {
                            s.ViewModel.RefreshAsync();
                            Pump();
                            Expect(s.Window.LoadingCover == null && s.ViewModel.Reports.Count > 0, when + ": a reload keeps the list in view");
                        }
                        finally { loaded.Set(); }
                        s.WaitForRefresh();
                    }
                }
                finally { ReportMotion.EnabledForTests = null; }
            }

        using (var s = new Scenario(DisplayMode.Wide))
        {
            s.Runtime.BeforeLoad = () => throw new InvalidOperationException("synthetic");
            s.Show();
            Expect(s.Window.LoadingCover == null && s.ViewModel.StatusTone == ReportStatusTone.Error, "a failed load removes the cover and shows the error");
        }
    }
}
