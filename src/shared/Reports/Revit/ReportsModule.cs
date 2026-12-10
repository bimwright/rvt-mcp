using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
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
        private static Func<bool> _hostDarkThemeProvider;
        private static string _themePreference = PreferenceValues.ToastThemeAuto;

        /// <summary>Add-in startup: a valid API context for the ExternalEvent. Old reports are removed in the background.</summary>
        internal static void Initialize(UIControlledApplication application, RvtMcpConfig config, Func<bool> hostDarkThemeProvider = null)
        {
            try
            {
                _application = application;
                _hostDarkThemeProvider = hostDarkThemeProvider;
                _themePreference = config?.ToastThemeOrDefault ?? PreferenceValues.ToastThemeAuto;
                _runtime = new RevitReportsRuntime(Dispatcher.CurrentDispatcher);
                _navigation = new NavigationEventHandler();
                _tracker = new ActiveDocumentTracker(application, _runtime.SetActiveDocument);
                if (application != null) application.ViewActivated += OnViewActivated;
                var retention = TimeSpan.FromDays(config?.ReportRetentionDaysOrDefault ?? RvtMcpConfig.DefaultReportRetentionDays);
                Task.Run(() => ReportRetention.Cleanup(ReportStore.DefaultDirectory, retention, DateTime.UtcNow, App.DebugLog));
            }
            catch (Exception ex)
            {
                App.DebugLog("Reports: module failed to start: " + ex.Message);
                Shutdown();
            }
        }

        /// <summary>Updates the shared Appearance preference ("auto" | "light" | "dark") and re-themes an open window immediately.</summary>
        internal static void SetTheme(string theme)
        {
            _themePreference = PreferenceValues.ToastTheme(theme);
            var window = _window;
            if (window == null) return;
            var isDark = ResolveIsDark();
            if (window.Dispatcher.CheckAccess()) window.SetDarkTheme(isDark);
            else window.Dispatcher.BeginInvoke(new Action(() => window.SetDarkTheme(isDark)));
        }

        internal static bool ResolveIsDark()
        {
            if (string.Equals(_themePreference, PreferenceValues.ToastThemeDark, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(_themePreference, PreferenceValues.ToastThemeLight, StringComparison.OrdinalIgnoreCase)) return false;
            try { return _hostDarkThemeProvider != null && _hostDarkThemeProvider(); }
            catch { return false; }
        }

        /// <summary>Create the window on first use, then show, restore and activate it.</summary>
        /// <param name="app">Given by the ribbon command, so the active document is re-read in a valid API context.</param>
        internal static void ShowOrFocus(UIApplication app = null)
        {
            if (_runtime == null) return;
            _runtime.RefreshHostStatus();
            if (app != null)
            {
                _tracker?.Refresh(app);
                _navigation?.SyncExternalViewState(app.ActiveUIDocument?.ActiveView);
            }
            var isDark = ResolveIsDark();
            if (_window == null)
            {
                var state = RvtMcpConfig.LoadReadOnly().ReportsWindowOrDefault;
                _viewModel = new ReportsViewModel(_runtime, _navigation,
                    state.Mode == ReportsWindowMode.Compact ? DisplayMode.Compact : DisplayMode.Wide);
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
        }

        /// <summary>Open the window on <paramref name="reportId"/>; the filter switches to all models when needed.</summary>
        /// <returns>False when the Reports module did not start, so no window can open.</returns>
        internal static bool ShowReport(string reportId)
        {
            if (_runtime == null) return false;
            ShowOrFocus();
            _viewModel?.ShowReport(reportId);
            return true;
        }

        internal static void RefreshHostStatus() => _runtime?.RefreshHostStatus();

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
            _hostDarkThemeProvider = null;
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

        private static void OnWindowClosed(object sender, EventArgs e) => ReleaseWindow();

        private static void ReleaseWindow()
        {
            if (_window != null) _window.Closed -= OnWindowClosed;
            _window = null;
            _viewModel?.Dispose();
            _viewModel = null;
        }
    }
}
