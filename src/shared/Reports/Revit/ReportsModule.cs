using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Activity;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Storage;
using RvtMcp.Plugin.Reports.Views;

namespace RvtMcp.Plugin.Reports.Revit
{
    /// <summary>
    /// Owns the Reports window and what it needs inside Revit: the runtime over the shared store, the active
    /// document tracker, the navigation ExternalEvent, the view model and the window. Revit UI thread only.
    /// </summary>
    internal static class ReportsModule
    {
        private static UIControlledApplication _application;
        private static RevitReportsRuntime _runtime;
        private static NavigationEventHandler _navigation;
        private static ActiveDocumentTracker _tracker;
        private static ReportsViewModel _viewModel;
        private static ReportsWindow _window;
        private static string _themePreference = PreferenceValues.DefaultToastTheme;
        private static ReportsWindowMode _savedMode;
        private static bool _warmedUp;
        private static long _lastMediaCleanupUtcTicks;

        /// <summary>Add-in startup: a valid API context for the ExternalEvent. Old reports are removed in the background.</summary>
        internal static void Initialize(UIControlledApplication application, RvtMcpConfig config)
        {
            try
            {
                _application = application;
                _themePreference = config?.ToastThemeOrDefault ?? PreferenceValues.DefaultToastTheme;
                if (config != null) _savedMode = config.ReportsWindowOrDefault.Mode;
                _runtime = new RevitReportsRuntime(Dispatcher.CurrentDispatcher);
                _navigation = new NavigationEventHandler();
                _tracker = new ActiveDocumentTracker(application, OnActiveDocumentChanged);
                if (application != null) application.ViewActivated += OnViewActivated;
                var retention = TimeSpan.FromDays(config?.ReportRetentionDaysOrDefault ?? RvtMcpConfig.DefaultReportRetentionDays);
                var mediaQuotaBytes = (config?.ReportMediaMaxMbOrDefault ?? RvtMcpConfig.DefaultReportMediaMaxMb) * 1024L * 1024L;
                Task.Run(() => ReportRetention.Cleanup(ReportStore.DefaultDirectory, retention, DateTime.UtcNow, App.DebugLog, mediaQuotaBytes));
            }
            catch (Exception ex)
            {
                App.DebugLog("Reports: module failed to start: " + ex.Message);
                Shutdown();
            }
        }

        /// <summary>Updates the shared Appearance preference ("light" | "dark") and re-themes an open window immediately.</summary>
        internal static void SetTheme(string theme)
        {
            _themePreference = PreferenceValues.ToastTheme(theme);
            var window = _window;
            if (window == null) return;
            var isDark = ResolveIsDark();
            if (window.Dispatcher.CheckAccess()) window.SetDarkTheme(isDark);
            else window.Dispatcher.BeginInvoke(new Action(() => window.SetDarkTheme(isDark)));
        }

        internal static bool ResolveIsDark() => PreferenceValues.ResolveToastDark(_themePreference);

        /// <summary>Create the window on first use, then show, restore and activate it.</summary>
        /// <param name="app">Given by the ribbon command, so the active document is re-read in a valid API context.</param>
        /// <param name="trigger">Origin of the open action for the interaction log ("ribbon", "toast", "show_report", or "focus").</param>
        internal static void ShowOrFocus(UIApplication app = null, string trigger = null)
        {
            if (_runtime == null) return;
            _runtime.RefreshHostStatus();
            _warmedUp = true;
            if (app != null)
            {
                _tracker?.Refresh(app);
                _navigation?.SyncExternalViewState(app.ActiveUIDocument?.ActiveView);
            }
            var isDark = ResolveIsDark();
            var created = _window == null;
            if (_window == null)
            {
                var state = RvtMcpConfig.LoadReadOnly().ReportsWindowOrDefault;
                _viewModel = new ReportsViewModel(_runtime, _navigation,
                    state.Mode == ReportsWindowMode.Compact ? DisplayMode.Compact : DisplayMode.Wide,
                    RecordUiActivity);
                _window = new ReportsWindow(_viewModel, state, SaveState, isDarkTheme: isDark);
                var owner = _application?.MainWindowHandle ?? IntPtr.Zero;
                if (owner != IntPtr.Zero) new WindowInteropHelper(_window).Owner = owner;
                _window.Closed += OnWindowClosed;
                _window.Show();
            }
            else
            {
                _window.SetDarkTheme(isDark);
                if (!_window.IsVisible) _window.Show();
            }
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
            RecordWindowActivity("window_opened", trigger ?? (app != null ? "ribbon" : "focus"), created);
        }

        /// <summary>Open the window on <paramref name="reportId"/>; the filter switches to all models when needed.</summary>
        /// <returns>False when the Reports module did not start, so no window can open.</returns>
        internal static bool ShowReport(string reportId, string trigger = null, string attachmentId = null, bool openLightbox = false)
        {
            if (_runtime == null) return false;
            ShowOrFocus(null, trigger ?? "toast");
            _viewModel?.ShowReport(reportId, attachmentId, openLightbox);
            return true;
        }

        internal static void RefreshHostStatus() => _runtime?.RefreshHostStatus();

        /// <summary>
        /// Schedules a throttled background media-quota/retention sweep after committing report media
        /// so long-running Revit sessions enforce <c>--report-media-max-mb</c> / config quota without
        /// waiting for a Revit restart (BW-REPORT-002 P2-03).
        /// </summary>
        internal static void ScheduleMediaQuotaCleanup(RvtMcpConfig config)
        {
            var now = DateTime.UtcNow;
            if (!ReportRetention.ShouldRunThrottledCleanup(ref _lastMediaCleanupUtcTicks, now))
                return;

            var effective = config ?? RvtMcpConfig.LoadReadOnly();
            var retention = TimeSpan.FromDays(effective.ReportRetentionDaysOrDefault);
            var mediaQuotaBytes = effective.ReportMediaMaxMbOrDefault * 1024L * 1024L;
            Task.Run(() =>
            {
                try
                {
                    ReportRetention.Cleanup(ReportStore.DefaultDirectory, retention, now, App.DebugLog, mediaQuotaBytes);
                }
                catch (Exception ex)
                {
                    App.DebugLog("Reports: background media quota cleanup failed: " + ex.Message);
                }
            });
        }

        internal static void Shutdown()
        {
            if (_application != null) _application.ViewActivated -= OnViewActivated;
            _window?.CloseForShutdown();
            ReleaseWindow();
            _tracker?.Dispose();
            _navigation?.Dispose();
            _runtime?.Dispose();
            _tracker = null;
            _navigation = null;
            _runtime = null;
            _application = null;
            ReportActivityLog.Flush(500);
        }

        private static void OnActiveDocumentChanged(ActiveDocumentIdentity active)
        {
            _runtime?.SetActiveDocument(active);
            // With the first open model rather than at start-up, when Revit is still creating its own windows.
            if (active == null || _warmedUp) return;
            _warmedUp = true;
            ReportsWarmUp.Start(_savedMode, ResolveIsDark(), App.DebugLog);
        }

        private static void OnViewActivated(object sender, ViewActivatedEventArgs e)
        {
            _navigation?.SyncExternalViewState(e?.CurrentActiveView);
        }

        private static void SaveState(ReportsWindowState state)
        {
            if (!RvtMcpConfig.TrySaveReportsWindow(state, out var error))
                App.DebugLog("Reports: cannot save the window state: " + error);
        }

        private static void OnWindowClosed(object sender, EventArgs e)
        {
            RecordWindowActivity("window_closed", null, false);
            ReleaseWindow();
        }

        private static void RecordWindowActivity(string action, string trigger, bool created)
        {
            var obj = new JObject { ["action"] = action };
            if (!string.IsNullOrEmpty(trigger)) obj["trigger"] = trigger;
            if (action == "window_opened") obj["created"] = created;
            if (_viewModel != null)
            {
                obj["mode"] = _viewModel.Mode.ToString();
                obj["filter"] = _viewModel.Filter.ToString();
                obj["zoom_percent"] = _viewModel.ZoomPercent;
            }
            var docTitle = _runtime?.ActiveDocument?.Title;
            if (!string.IsNullOrEmpty(docTitle)) obj["document"] = docTitle;
            ReportActivityLog.Record(obj, AuthToken.RevitVersion);
        }

        private static void RecordUiActivity(ReportActivityEvent ev)
        {
            if (ev == null || string.IsNullOrEmpty(ev.Action)) return;
            var obj = new JObject { ["action"] = ev.Action };
            if (!string.IsNullOrEmpty(ev.ReportId)) obj["report_id"] = ev.ReportId;
            if (!string.IsNullOrEmpty(ev.AttachmentId)) obj["attachment_id"] = ev.AttachmentId;
            if (ev.IsImported) obj["is_imported"] = true;
            if (!ev.IsImported && !string.IsNullOrEmpty(ev.Summary)) obj["summary"] = ev.Summary;
            if (!string.IsNullOrEmpty(ev.Trigger)) obj["trigger"] = ev.Trigger;
            if (!string.IsNullOrEmpty(ev.Filter)) obj["filter"] = ev.Filter;
            if (!string.IsNullOrEmpty(ev.Mode)) obj["mode"] = ev.Mode;
            if (ev.ZoomPercent.HasValue) obj["zoom_percent"] = ev.ZoomPercent.Value;
            if (!string.IsNullOrEmpty(ev.Outcome)) obj["outcome"] = ev.Outcome;
            if (!string.IsNullOrEmpty(ev.Status)) obj["status"] = ev.Status;
            if (ev.Success.HasValue) obj["success"] = ev.Success.Value;
            if (ev.IncludeChanges.HasValue) obj["include_changes"] = ev.IncludeChanges.Value;
            if (ev.CallOffset.HasValue) obj["call_offset"] = ev.CallOffset.Value;
            if (ev.ElementOffset.HasValue) obj["element_offset"] = ev.ElementOffset.Value;
            if (ev.ImportedCount.HasValue) obj["imported_count"] = ev.ImportedCount.Value;
            if (ev.ReplacedCount.HasValue) obj["replaced_count"] = ev.ReplacedCount.Value;
            if (ev.SkippedCount.HasValue) obj["skipped_count"] = ev.SkippedCount.Value;
            if (ev.FailedCount.HasValue) obj["failed_count"] = ev.FailedCount.Value;
            if (!string.IsNullOrEmpty(ev.Error)) obj["error"] = ev.Error;
            var docTitle = _runtime?.ActiveDocument?.Title;
            if (!string.IsNullOrEmpty(docTitle)) obj["document"] = docTitle;
            ReportActivityLog.Record(obj, AuthToken.RevitVersion);
        }

        private static void ReleaseWindow()
        {
            if (_window != null) _window.Closed -= OnWindowClosed;
            _window = null;
            _viewModel?.Dispose();
            _viewModel = null;
        }
    }
}
