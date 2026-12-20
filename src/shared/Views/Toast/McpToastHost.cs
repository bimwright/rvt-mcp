using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace RvtMcp.Plugin.Views.Toast
{
    public sealed class McpToastHost
    {
        /// <summary>
        /// The state machine is owned by the host so the notifier and the WPF manager
        /// always reconcile the same card, even when a render is posted from another
        /// thread.  It is deliberately independent of WPF and uses its monotonic clock.
        /// </summary>
        internal ActivityAggregator Aggregator { get; }

        public McpToastHost(Func<int> idleSeconds = null)
        {
            // The provider is read when an activity card re-arms, so a Settings apply
            // takes effect on the next tool result without rebuilding the host.
            Aggregator = new ActivityAggregator(idleSeconds ?? (() => ActivityAggregator.DefaultIdleSeconds));
        }

        private readonly object _lock = new object();
        private readonly object _positionSaveLock = new object();
        private int _positionSaveGeneration;
        private Thread _thread;
        private volatile Dispatcher _dispatcher;
        private volatile McpToastManager _manager;
        private volatile Dispatcher _hostDispatcher;
        private IntPtr _ownerHandle;
        private bool _shutdownRequested;
        private bool _usesDedicatedThread;
        private Application _toastApplication;
        private Func<bool> _frameUsable = () => true;
        private Action<string> _openReport = _ => { };
        private volatile Action _openSettings;
        private volatile bool _showBranding;
        private volatile int _glassOpacity = PreferenceValues.DefaultToastOpacityPercent;
        private volatile string _toastTheme = PreferenceValues.DefaultToastTheme;
        private volatile ToastPositionOptions _positionOptions = new ToastPositionOptions();
        private volatile string _instanceIdentity;
        private volatile string _agentName;
        private volatile Func<bool> _isPaused;
        private volatile Func<bool, bool> _setPaused;

        /// <summary>Raised on the toast thread after a drag release was saved; the argument is the save result.</summary>
        public event Action<bool> PositionSaved;

        /// <summary>Corner, drag and offset preferences. App restores the saved ones at startup.</summary>
        public ToastPositionOptions PositionOptions => _positionOptions;

        public void SetPositionOptions(ToastPositionOptions options)
        {
            _positionOptions = options ?? new ToastPositionOptions();
            PostToManager(manager => manager.ApplyPosition());
        }

        private void SaveDraggedPosition(ToastPositionOptions options)
        {
            _positionOptions = options;
            var generation = Interlocked.Increment(ref _positionSaveGeneration);
            // Persist off the WPF dispatcher thread so dropping the card never stalls hover/glass animations.
            System.Threading.Tasks.Task.Run(() =>
            {
                lock (_positionSaveLock)
                {
                    if (generation != Volatile.Read(ref _positionSaveGeneration))
                        return;
                    string error;
                    var saved = RvtMcpConfig.TrySaveToastPosition(options, out error);
                    if (!saved)
                        App.DebugLog("Toast position save failed: " + error);
                    RaisePositionSaved(saved);
                }
            });
        }

        private void RaisePositionSaved(bool saved)
        {
            var handlers = PositionSaved;
            if (handlers == null)
                return;
            var dispatcher = _dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                try
                {
                    if (dispatcher.CheckAccess()) handlers(saved);
                    else dispatcher.BeginInvoke(new Action(() => PositionSaved?.Invoke(saved)));
                    return;
                }
                catch { }
            }
            handlers(saved);
        }

        /// <summary>
        /// Wordmark and product prefix on the activity card. Off by default.
        /// App restores the saved preference at startup; Settings applies and saves changes.
        /// </summary>
        public bool ShowBranding => _showBranding;

        public void SetShowBranding(bool show)
        {
            _showBranding = show;
            PostToManager(manager => manager.ApplyShowBranding());
        }

        /// <summary>Frosted glass background opacity percentage (50-100, step 2; default 80).</summary>
        public int GlassOpacity => _glassOpacity;

        public void SetGlassOpacity(int opacityPercent)
        {
            _glassOpacity = PreferenceValues.ToastOpacityPercent(opacityPercent);
            PostToManager(manager => manager.ApplyGlassOpacity());
        }

        /// <summary>Toast glass appearance: "light" (default) or "dark".</summary>
        public string ToastTheme => _toastTheme;

        public void SetToastTheme(string theme)
        {
            _toastTheme = PreferenceValues.ToastTheme(theme);
            PostToManager(manager => manager.ApplyDarkTheme());
        }

        private bool ResolveDarkTheme() => PreferenceValues.ResolveToastDark(_toastTheme);

        /// <summary>
        /// Card title naming this instance (e.g. "rvt-mcp 2027"). Read when each
        /// card is created, so a late or changed value applies to the next card.
        /// </summary>
        public void SetInstanceIdentity(string identity)
        {
            _instanceIdentity = string.IsNullOrWhiteSpace(identity) ? null : identity;
        }

        /// <summary>
        /// Agent of the latest MCP call ("Claude"), or null when the gateway did not name one. The open card's title
        /// follows it on the next render.
        /// </summary>
        public void SetAgentName(string agent)
        {
            _agentName = string.IsNullOrWhiteSpace(agent) ? null : agent;
        }

        /// <summary>"rvt-mcp 2027 · Claude"; null leaves the card's own product-name fallback.</summary>
        private string IdentityTitle()
        {
            var identity = _instanceIdentity;
            var agent = _agentName;
            if (agent == null) return identity;
            return (identity ?? Views.BrandAssets.ProductName) + " · " + agent;
        }

        internal void SetPauseHandlers(Func<bool> isPaused, Func<bool, bool> setPaused)
        {
            _isPaused = isPaused;
            _setPaused = setPaused;
        }

        internal void SetFrameUsableProvider(Func<bool> provider)
        {
            _frameUsable = provider ?? (() => true);
        }

        internal void SetReportOpenHandler(Action<string> handler)
        {
            _openReport = handler ?? (_ => { });
        }

        internal void SetSettingsOpenHandler(Action handler)
        {
            _openSettings = handler;
        }

        public void SetHostDispatcher(Dispatcher dispatcher)
        {
            if (dispatcher == null)
                return;
            _hostDispatcher = dispatcher;
        }

        public void SetOwnerHandle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;
            _ownerHandle = hwnd;
            PostToManager(manager => manager.SetOwnerHandle(hwnd));
        }

        public void EnsureStarted()
        {
            lock (_lock)
            {
                if (_dispatcher != null || _shutdownRequested)
                    return;

                // Revit (and most WPF hosts) already own Application.Current in this AppDomain.
                // Creating Window on a second STA thread in that case is unstable — use the host dispatcher.
                var hostDispatcher = _hostDispatcher ?? Application.Current?.Dispatcher;
                if (hostDispatcher != null)
                {
                    _dispatcher = hostDispatcher;
                    _manager = new McpToastManager(_dispatcher, Aggregator, () => _frameUsable(), id => _openReport(id), () => _showBranding, IdentityTitle,
                        positionOptions: () => _positionOptions, positionChanged: SaveDraggedPosition,
                        isPaused: () => _isPaused?.Invoke() ?? false,
                        setPaused: paused => _setPaused?.Invoke(paused) ?? false,
                        glassOpacity: () => _glassOpacity,
                        darkTheme: ResolveDarkTheme,
                        onOpenSettings: () => _openSettings?.Invoke(),
                        log: message => App.DebugLog(message));
                    if (_ownerHandle != IntPtr.Zero)
                        _manager.SetOwnerHandle(_ownerHandle);
                    _usesDedicatedThread = false;
                    App.DebugLog("McpToastHost: using host WPF dispatcher");
                    return;
                }

                var started = new ManualResetEventSlim(false);
                Exception startupError = null;

                _thread = new Thread(() =>
                {
                    try
                    {
                        if (Application.Current == null)
                        {
                            _toastApplication = new Application
                            {
                                ShutdownMode = ShutdownMode.OnExplicitShutdown
                            };
                        }

                        _dispatcher = Dispatcher.CurrentDispatcher;
                        _manager = new McpToastManager(_dispatcher, Aggregator, () => _frameUsable(), id => _openReport(id), () => _showBranding, IdentityTitle,
                        positionOptions: () => _positionOptions, positionChanged: SaveDraggedPosition,
                        isPaused: () => _isPaused?.Invoke() ?? false,
                        setPaused: paused => _setPaused?.Invoke(paused) ?? false,
                        glassOpacity: () => _glassOpacity,
                        darkTheme: ResolveDarkTheme,
                        onOpenSettings: () => _openSettings?.Invoke(),
                        log: message => App.DebugLog(message));
                        if (_ownerHandle != IntPtr.Zero)
                            _manager.SetOwnerHandle(_ownerHandle);
                    }
                    catch (Exception ex)
                    {
                        startupError = ex;
                        App.DebugLog("McpToastHost dedicated-thread startup failed: " + ex.Message);
                    }
                    finally
                    {
                        started.Set();
                    }

                    if (startupError != null)
                        return;

                    try
                    {
                        Dispatcher.Run();
                    }
                    finally
                    {
                        if (_toastApplication != null)
                        {
                            try { _toastApplication.Shutdown(); }
                            catch { }
                            _toastApplication = null;
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "RvtMcp.Toast"
                };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                started.Wait(TimeSpan.FromSeconds(5));
                _usesDedicatedThread = startupError == null && _dispatcher != null;

                if (startupError != null)
                    _dispatcher = null;
                else
                    App.DebugLog("McpToastHost: using dedicated STA thread");
            }
        }

        internal void Post(Action<McpToastManager> action)
        {
            if (_shutdownRequested || action == null)
                return;

            EnsureStarted();
            PostToManager(action);
        }

        public void Post(Action action)
        {
            if (_shutdownRequested || action == null)
                return;

            EnsureStarted();
            var dispatcher = _dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return;

            dispatcher.BeginInvoke(action);
        }

        /// <summary>
        /// Dismiss all toasts. Prefer synchronous invoke during shutdown so Topmost
        /// windows are closed before Revit tears down the dispatcher.
        /// </summary>
        public void DismissAll(bool synchronous = false)
        {
            if (_shutdownRequested && !synchronous)
                return;

            var dispatcher = _dispatcher;
            var manager = _manager;
            if (dispatcher == null || manager == null || dispatcher.HasShutdownStarted)
                return;

            void Run()
            {
                try { manager.DismissAllImmediate(); }
                catch (Exception ex) { App.DebugLog("McpToastHost dismiss failed: " + ex); }
            }

            if (synchronous)
            {
                try
                {
                    if (dispatcher.CheckAccess())
                        Run();
                    else
                        dispatcher.Invoke(Run, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
                }
                catch (Exception ex)
                {
                    App.DebugLog("McpToastHost sync dismiss failed: " + ex.Message);
                }
                return;
            }

            PostToManager(m => m.DismissAllImmediate());
        }

        public void Shutdown()
        {
            // Close windows before flipping the shutdown flag so DismissAll can still run.
            DismissAll(synchronous: true);

            var manager = _manager;
            if (manager != null)
            {
                try
                {
                    // Unsubscribing is thread-safe and must still happen if the
                    // dispatcher has already started shutting down. Dispose stops
                    // the timer only when called on its owning dispatcher.
                    manager.Dispose();
                }
                catch (Exception ex)
                {
                    App.DebugLog("McpToastHost localization cleanup failed: " + ex.Message);
                }
            }

            lock (_lock)
            {
                _shutdownRequested = true;
            }

            if (!_usesDedicatedThread)
                return;

            var dedicatedDispatcher = _dispatcher;
            if (dedicatedDispatcher == null || dedicatedDispatcher.HasShutdownStarted)
                return;

            try
            {
                dedicatedDispatcher.InvokeShutdown();
            }
            catch
            {
                // Best-effort shutdown during Revit exit.
            }

            var thread = _thread;
            if (thread != null && thread.IsAlive)
                thread.Join(TimeSpan.FromSeconds(2));
        }

        private void PostToManager(Action<McpToastManager> action)
        {
            var dispatcher = _dispatcher;
            var manager = _manager;
            if (dispatcher == null || manager == null || dispatcher.HasShutdownStarted)
                return;

            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                try
                {
                    action(manager);
                }
                catch (Exception ex)
                {
                    App.DebugLog("McpToastHost action failed: " + ex);
                }
            }));
        }
    }
}
