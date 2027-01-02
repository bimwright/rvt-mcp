using System;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RvtMcp.Plugin.Views;
using RvtMcp.Plugin.Views.Toast;
using RvtMcp.Plugin.Views.Settings;

namespace RvtMcp.Plugin
{
    public class App : IExternalApplication
    {
        public static App Instance { get; private set; }

        public ITransportServer Transport { get; private set; }
        public bool IsTransportRunning => Transport?.IsRunning == true;
        public McpSessionLog SessionLog { get; private set; }
        public CommandDispatcher CommandDispatcher => _dispatcher;
        public ToolBaker.BakedToolRegistry BakedToolRegistry { get; private set; }
        public ToolBaker.BakedToolRuntimeCache BakedToolRuntimeCache { get; private set; }
        public RvtMcpConfig Config { get; private set; }
        public McpEventHandler EventHandler => _handler;
        public ExternalEvent ExternalEvent => _externalEvent;
        private bool _toastEnabled;
        public event EventHandler ToastEnabledChanged;
        public bool ToastEnabled
        {
            get => _toastEnabled;
            set
            {
                if (_toastEnabled == value) return;
                _toastEnabled = value;
                ToastEnabledChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public McpToastNotifier ToastNotifier { get; private set; }

        private McpEventHandler _handler;
        private ExternalEvent _externalEvent;
        private CommandDispatcher _dispatcher;
        private IdlingUpdater _idlingUpdater;
        private HistoryWindow _historyWindow;
        private BakeInboxWindow _bakeInboxWindow;
        private SettingsWindow _settingsWindow;
        private UIControlledApplication _ribbonApplication;
        private bool _mainWindowCaptured;
        private System.Windows.Threading.Dispatcher _revitDispatcher;
        private Update.UpdateNoticeCoordinator _updateNotice;

        public Result OnStartup(UIControlledApplication application)
        {
            PrivateDependencyResolver.Register(System.IO.Path.GetDirectoryName(typeof(App).Assembly.Location));
            AuthToken.RevitVersion = "2023";
            AuthToken.RevitBuild = application.ControlledApplication.VersionBuild;
            AuthToken.RevitLanguage = application.ControlledApplication.Language.ToString();
            Instance = this;

            DebugLog("OnStartup: BEGIN");
            HostHealthSnapshot.Initialize(typeof(App).Assembly, 2023);

            McpLogger.Initialize();
            if (!LegacyDataMigration.TryMigrateOnce(DebugLog)) return Result.Failed;
            DiagnosticLog.MaintainLegacyLogs(AuthToken.RevitVersion);
            SessionLog = new McpSessionLog();
            Config = RvtMcpConfig.Load(args: null);
            if (Config.IsConfigCorrupt)
                DebugLog("OnStartup: " + Config.ConfigLoadError);
            Localization.LocalizationHost.InitializePlugin(
                application.ControlledApplication.Language.ToString(), Config.UiLanguage, DebugLog);
            ToastEnabled = Config.EnableToastOrDefault;
            _updateNotice = new Update.UpdateNoticeCoordinator(DebugLog);
            DebugLog("OnStartup: McpLogger + SessionLog OK");

            BakedToolRuntimeCache = new ToolBaker.BakedToolRuntimeCache();
            _dispatcher = new CommandDispatcher(BakedToolRuntimeCache);
            var loadBakedAtStartup = ToolBaker.BakedToolStartupPolicy.ShouldLoadAtPluginStartup(Config);
            BakedToolRegistry = new ToolBaker.BakedToolRegistry(loadLegacyJson: loadBakedAtStartup);
            if (_dispatcher.LoadBakedToolsIfAllowed(BakedToolRegistry, Config, DebugLog))
                DebugLog("OnStartup: BakedToolRegistry loaded");
            var toastHost = new McpToastHost(() => Config?.ToastIdleSecondsOrDefault ?? RvtMcpConfig.DefaultToastIdleSeconds);
            toastHost.SetShowBranding(Config.ShowBrandingOrDefault);
            toastHost.SetGlassOpacity(Config.ToastOpacityOrDefault);
            toastHost.SetToastTheme(Config.ToastThemeOrDefault);
            toastHost.SetPositionOptions(Config.ToastPositionOrDefault);
            ToastNotifier = new McpToastNotifier(toastHost, () => ToastEnabled);
            _handler = new McpEventHandler(_dispatcher, SessionLog, ToastNotifier);
            _externalEvent = ExternalEvent.Create(_handler);
            application.ControlledApplication.DocumentChanged += McpChangeTracker.OnDocumentChanged;
            Failures.FailureControl.Initialize(application);
            application.ViewActivated += Survey.SurveyHistoryBridge.Invalidate;
            application.ControlledApplication.DocumentClosing += Survey.SurveyHistoryBridge.Invalidate;
            application.ControlledApplication.DocumentSavedAs += Survey.SurveyHistoryBridge.Invalidate;
            DebugLog("OnStartup: Dispatcher + EventHandler + ExternalEvent OK");

            var otherMcps = McpAddinDiscovery.FindOtherMcpAddins(AuthToken.RevitVersion, DebugLog);
            if (Config.AutoStartTransportOrDefault && otherMcps.Count == 0)
            {
                try { CreateAndStartTransport(); DebugLog("OnStartup: Transport OK"); }
                catch (Exception ex) { DebugLog("OnStartup: MCP remains OFF: " + ex.Message); }
            }
            else
            {
                DebugLog(otherMcps.Count > 0 ? "OnStartup: MCP remains OFF because another third-party MCP add-in is installed" : "OnStartup: Transport stopped by startup preference");
            }

            _ribbonApplication = application;
            var ribbonResult = RibbonSetup.Create(application, Config, BakedToolRuntimeCache);
            DebugLog("OnStartup: RibbonSetup OK");
            Reports.Revit.ReportsModule.Initialize(application, Config);

            _idlingUpdater = new IdlingUpdater(ribbonResult, ToastNotifier);
            application.Idling += OnIdling;
            DebugLog("OnStartup: END");

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            Failures.FailureControl.Shutdown(application);
            application.ControlledApplication.DocumentChanged -= McpChangeTracker.OnDocumentChanged;
            application.ViewActivated -= Survey.SurveyHistoryBridge.Invalidate;
            application.ControlledApplication.DocumentClosing -= Survey.SurveyHistoryBridge.Invalidate;
            application.ControlledApplication.DocumentSavedAs -= Survey.SurveyHistoryBridge.Invalidate;
            application.Idling -= OnIdling;
            Localization.LocalizationHost.ShutdownPlugin();
            _historyWindow?.CloseForShutdown();
            _bakeInboxWindow?.Close();
            _settingsWindow?.CloseForShutdown();
            Reports.Revit.ReportsModule.Shutdown();
            _updateNotice?.Shutdown();

            try { StopTransport(); } catch (Exception ex) { DebugLog("Shutdown transport cleanup: " + ex.Message); }
            _handler?.CancelAll();
            ToastNotifier?.Shutdown();
            _externalEvent?.Dispose();

            Instance = null;
            return Result.Succeeded;
        }

        public void CreateAndStartTransport()
        {
            StopTransport();
            var tcp = new TcpTransportServer();
            tcp.ClientDisconnected += () => ToastNotifier?.OnClientDisconnected();
            tcp.Start((line, tcs) =>
            {
                // Parse JSON and enqueue to McpEventHandler
                Newtonsoft.Json.Linq.JObject request;
                try
                {
                    request = Newtonsoft.Json.Linq.JObject.Parse(line);
                }
                catch
                {
                    tcs.TrySetResult(Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        success = false,
                        error = "Invalid JSON request."
                    }));
                    return;
                }

                var pending = new PendingRequest
                {
                    Id = request.Value<string>("id"),
                    CommandName = request.Value<string>("command"),
                    ParamsJson = request["params"]?.ToString() ?? "{}",
                    ScriptMetadata = request["script"] as Newtonsoft.Json.Linq.JObject,
                    RuntimeOptions = request["runtime"]?.ToObject<RvtMcpConfig>(),
                    History = request["history"]?.ToObject<ChangeHistoryRequest>(),
                    ReportContext = request["report_context"]?.ToObject<ReportCallContext>(),
                    FromMcp = true,
                    ExpectedDocumentId = request.Value<string>("expected_document_id"),
                    DocumentProtocol = request.Value<int?>("document_protocol") >= 1,
                    DialogAnswerContext = request.Value<long?>("dialog_answer_context"),
                    DialogAnswers = request["dialog_answers"] as Newtonsoft.Json.Linq.JArray,
                    NativeApproval = request["native_approval"] as Newtonsoft.Json.Linq.JObject,
                    ElicitationCapable = request.Value<bool?>("elicitation_capable") == true,
                    Tcs = tcs
                };

                Reports.Revit.ReportMediaPreStager.StageIfNeeded(pending);
                _handler.Enqueue(pending);
                var raiseStatus = _externalEvent.Raise();
                if (raiseStatus != ExternalEventRequest.Accepted && raiseStatus != ExternalEventRequest.Pending)
                {
                    if (PendingRequestLifecycle.For(tcs).FailRaiseRejected(raiseStatus.ToString()))
                        Reports.Revit.ReportMediaPreStager.CleanupIfRejected(pending);
                }
            });
            Transport = tcp;
        }

        public void StopTransport()
        {
            if (Transport != null)
            {
                Transport.Stop();
                Transport.Dispose();
                Transport = null;
            }
        }

        public void ShowOrFocusHistoryWindow()
        {
            _updateNotice?.TriggerFromUi(IsTransportRunning);
            if (_historyWindow == null || !_historyWindow.IsLoaded)
            {
                _historyWindow?.Dispose();
                _historyWindow = new HistoryWindow(SessionLog, _dispatcher, _handler, _externalEvent);
                var hwnd = _ribbonApplication?.MainWindowHandle ?? IntPtr.Zero;
                if (hwnd != IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(_historyWindow).Owner = hwnd;
                _historyWindow.Show();
            }
            else if (!_historyWindow.IsVisible)
            {
                _historyWindow.Show();
            }
            else
            {
                _historyWindow.Activate();
            }
        }

        public void ShowIssues()
        {
            ShowOrFocusHistoryWindow();
            _historyWindow?.ShowIssues();
        }

        /// <summary>revit_show_issue: open History → Issues on one incident for the user to decide.</summary>
        public void FocusIssue(string incidentId, string action)
        {
            ShowOrFocusHistoryWindow();
            if (_historyWindow.WindowState == System.Windows.WindowState.Minimized)
                _historyWindow.WindowState = System.Windows.WindowState.Normal;
            _historyWindow.FocusIssue(incidentId, action);
        }

        public void ShowOrFocusSettingsWindow(SettingsTab initialTab = SettingsTab.General)
        {
            if (_settingsWindow == null || !_settingsWindow.IsLoaded)
            {
                _settingsWindow = new SettingsWindow(this, initialTab);
                var hwnd = _ribbonApplication?.MainWindowHandle ?? IntPtr.Zero;
                if (hwnd != IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(_settingsWindow).Owner = hwnd;
                _settingsWindow.Show();
            }
            else
            {
                _settingsWindow.SelectTab(initialTab);
                if (_settingsWindow.WindowState == System.Windows.WindowState.Minimized)
                    _settingsWindow.WindowState = System.Windows.WindowState.Normal;
                if (!_settingsWindow.IsVisible) _settingsWindow.Show();
                _settingsWindow.Activate();
            }
        }

        public void FocusSettingsLanguage()
        {
            _settingsWindow?.FocusLanguage();
        }

        public void ShowOrFocusBakeInboxWindow()
        {
            if (_bakeInboxWindow == null || !_bakeInboxWindow.IsLoaded)
                _bakeInboxWindow = new BakeInboxWindow(BakedToolRegistry, BakedToolRuntimeCache);
            _bakeInboxWindow.ShowOrFocus();
        }

        public void CaptureMainWindowHandle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;
            ToastNotifier?.SetOwnerHandle(hwnd);
            try
            {
                _revitDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            }
            catch { }
        }

        /// <summary>Ribbon command: <paramref name="app"/> lets the module re-read the active document first.</summary>
        public void ShowOrFocusReportsWindow(UIApplication app = null)
        {
            _updateNotice?.TriggerFromUi(IsTransportRunning);
            Reports.Revit.ReportsModule.ShowOrFocus(app);
        }

        /// <summary>Open a report on Revit's UI dispatcher when called by the toast window.</summary>
        public void ShowReportsFromToast(string reportId)
        {
            var dispatcher = _revitDispatcher;
            if (dispatcher == null)
            {
                DebugLog("Toast report click ignored: Revit dispatcher is not captured.");
                return;
            }

            if (dispatcher.CheckAccess())
                Reports.Revit.ReportsModule.ShowReport(reportId);
            else
                dispatcher.BeginInvoke(new Action(() => Reports.Revit.ReportsModule.ShowReport(reportId)),
                    System.Windows.Threading.DispatcherPriority.Normal);
        }

        /// <summary>Open Settings on Revit's UI dispatcher when called by the toast window.</summary>
        public void ShowSettingsFromToast(SettingsTab tab = SettingsTab.Toast)
        {
            var dispatcher = _revitDispatcher;
            if (dispatcher == null)
            {
                DebugLog("Toast settings click ignored: Revit dispatcher is not captured.");
                return;
            }

            if (dispatcher.CheckAccess())
                ShowOrFocusSettingsWindow(tab);
            else
                dispatcher.BeginInvoke(new Action(() => ShowOrFocusSettingsWindow(tab)),
                    System.Windows.Threading.DispatcherPriority.Normal);
        }
        public void RefreshBakedRibbonButtons()
        {
            if (Config?.EnableAdaptiveBakeOrDefault == true && _ribbonApplication != null)
                RibbonSetup.AddOrUpdateBakedToolButtons(_ribbonApplication, BakedToolRuntimeCache);
        }

        private void OnIdling(object sender, IdlingEventArgs e)
        {
            Failures.FailureControl.OnIdling(sender as UIApplication);
            HostHealthObserver.Observe(sender as UIApplication);
            // Capture the owner early so pre-command toasts (e.g. agent
            // connected) anchor to the Revit window instead of the screen.
            if (!_mainWindowCaptured)
            {
                var hwnd = _ribbonApplication?.MainWindowHandle ?? IntPtr.Zero;
                if (hwnd != IntPtr.Zero)
                {
                    CaptureMainWindowHandle(hwnd);
                    _mainWindowCaptured = true;
                }
            }
            _updateNotice?.OnIdling(_ribbonApplication?.MainWindowHandle ?? IntPtr.Zero, IsTransportRunning);
            _idlingUpdater?.Update(IsTransportRunning, Transport, SessionLog, ToastEnabled);
        }

        internal static void DebugLog(string message)
        {
            DiagnosticLog.Write("App", message, AuthToken.RevitVersion);
        }
    }
}
