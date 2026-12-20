using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>
    /// Lays out a Reports window with one sample report on a thread of its own and throws it away; it is never shown.
    /// The code, fonts and templates it loads stay ready for the whole process, so the first window the user opens does
    /// not stop the Revit UI thread to load them. Styles belong to the thread that made them (<see cref="ReportsStyles"/>).
    /// </summary>
    internal static class ReportsWarmUp
    {
        internal static Thread Start(ReportsWindowMode mode, bool isDark, Action<string> log)
        {
            var thread = new Thread(() =>
            {
                try { LayOutSample(mode, isDark); }
                catch (Exception ex) { log?.Invoke("Reports: warm-up failed, the first window opens more slowly: " + ex.Message); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true, Name = "rvt-mcp Reports warm-up" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return thread;
        }

        private static void LayOutSample(ReportsWindowMode mode, bool isDark)
        {
            var host = new SampleHost();
            using (var viewModel = new ReportsViewModel(host, host, mode == ReportsWindowMode.Compact ? DisplayMode.Compact : DisplayMode.Wide))
            {
                var window = new ReportsWindow(viewModel, new ReportsWindowState(mode), null, isDarkTheme: isDark);
                try
                {
                    Wait(viewModel.RefreshAsync());
                    viewModel.SelectedReport = viewModel.Reports.FirstOrDefault();
                    viewModel.CompactChangesExpanded = true;
                    var content = (FrameworkElement)window.Content;
                    var size = new Size(window.Width, window.Height);
                    content.Measure(size);
                    content.Arrange(new Rect(size));
                    content.UpdateLayout();
                }
                finally
                {
                    window.CloseForShutdown();
                    window.Dispose();
                }
            }
        }

        /// <summary>Runs this thread's dispatcher until the task is done, because the view model posts its result there.</summary>
        private static void Wait(Task task)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }

        /// <summary>One report that uses every part of the report view; nothing here reads or writes the user's data.</summary>
        private sealed class SampleHost : IReportsRuntime, INavigationService
        {
            private const string Token = "warm-up";
            private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

            public ActiveDocumentIdentity ActiveDocument { get; } = new ActiveDocumentIdentity { Token = Token, Title = "Sample" };
            public DateTime Now => DateTime.Now;
            public TimeZoneInfo LocalTimeZone => TimeZoneInfo.Local;
            public ReportHostStatus HostStatus { get; } = new ReportHostStatus(0, false, "");
            public string SharedBy => "";

            public IReadOnlyList<AgentReport> LoadReports()
            {
                var wall = new ReportElement { Id = 1, UniqueId = "1", Kind = ReportElementKinds.Element, Category = "Walls", Name = "Wall" };
                var changed = new List<ReportChangedElement> { new ReportChangedElement { Id = 1, UniqueId = "1", Category = "Walls" } };
                var now = ReportJson.FormatUtc(DateTime.UtcNow);
                return new[]
                {
                    new AgentReport
                    {
                        ReportId = Token, TaskId = Token, Outcome = "completed", Summary = "Sample", CreatedUtc = now, UpdatedUtc = now,
                        Body = "## Sample\n\nText, **bold**, `code` and a [link](revit:#0).\n\n- Item\n\n1. Item\n\n| A | B |\n|---|---|\n| 1 | 2 |",
                        Documents = new List<ReportDocument> { new ReportDocument { Ref = "d0", Token = Token, Title = "Sample" } },
                        Links = new List<ReportLink> { new ReportLink { Label = "link", Doc = "d0", Elements = new List<ReportElement> { wall } } },
                        Changes = new ReportChanges { Complete = true, Documents = new List<ReportDocumentChanges> {
                            new ReportDocumentChanges { Doc = "d0", Added = changed, Deleted = changed } } },
                        Source = new ReportSource()
                    }
                };
            }

            public bool Post(Action action)
            {
                _dispatcher.BeginInvoke(action);
                return true;
            }

            public event EventHandler ReportsChanged { add { } remove { } }
            public event EventHandler ActiveDocumentChanged { add { } remove { } }
            public event EventHandler HostStatusChanged { add { } remove { } }
            public event EventHandler<ReportNavigationRequest> Started { add { } remove { } }
            public event EventHandler<ReportNavigationResult> Completed { add { } remove { } }
            public event EventHandler<ReportQuickPreviewResult> QuickPreviewChanged { add { } remove { } }

            // Only a user's click calls these, and nobody can click a window that is never shown.
            public void Navigate(ReportNavigationRequest request) { }
            public void ToggleQuickPreview(ReportQuickPreviewRequest request) { }
            public void DeleteReport(string reportId) { }
            public Newtonsoft.Json.Linq.JObject LoadHistory(string reportId, int callOffset, int elementOffset) => null;
            public bool CopyText(string text) => false;
            public ReportImportOutcome ImportReport(string path) => new ReportImportOutcome();
            public ReportShareError ExportReport(AgentReport report, string sharedBy, string note, bool includeChanges, string path) => ReportShareError.None;
            public string ShareFileName(AgentReport report) => "";
            public string ImportedReportPath(string reportId) => null;
            public void RememberSharedBy(string name) { }
        }
    }
}
