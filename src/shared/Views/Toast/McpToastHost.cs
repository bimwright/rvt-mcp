using System;
using System.Threading;
using System.Windows.Threading;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Runs the activity card on its own STA thread. Revit's UI thread stops for as long as Revit loads or
    /// regenerates a model, and a card drawn there freezes with it and turns black. For the same reason the card has
    /// no owner window: Windows joins the input queues of an owner and its window, also across threads.
    /// </summary>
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
        private IntPtr _ownerHandle;
        private bool _startFailed;
        private volatile bool _shutdownRequested;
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

        /// <summary>Test hook: runs on the toast thread before it can draw. An exception stands for a failed start.</summary>
        internal Action Starting { get; set; }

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
        /// Card title naming this instance (e.g. "Revit 2027"). Read when each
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
        public string CurrentAgentName => _agentName;

        public void SetAgentName(string agent)
        {
            _agentName = string.IsNullOrWhiteSpace(agent) ? null : agent;
        }

        /// <summary>"Revit 2027 · Claude"; null leaves the card's own app-name fallback.</summary>
        private string IdentityTitle()
        {
            var identity = _instanceIdentity;
            var agent = _agentName;
            if (agent == null) return identity;
            return (identity ?? Views.BrandAssets.HostName) + " · " + agent;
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

        /// <summary>Revit's main window: the card follows its place and state, but is not owned by it.</summary>
        public void SetOwnerHandle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;
            _ownerHandle = hwnd;
            PostToManager(manager => manager.SetOwnerHandle(hwnd));
        }

        /// <summary>
        /// Starts the toast thread before the first card. A thread that cannot start turns toasts off for the
        /// session: another try could hold Revit's UI thread again, and drawing there is what freezes the card.
        /// </summary>
        public void EnsureStarted()
        {
            lock (_lock)
            {
                if (_dispatcher != null || _startFailed || _shutdownRequested)
                    return;

                const int starting = 0, running = 1, abandoned = 2;
                var state = starting;
                Dispatcher dispatcher = null;
                McpToastManager manager = null;
                Exception error = null;
                // Not disposed: a thread that starts too late still sets it.
                var ready = new ManualResetEventSlim(false);
                var thread = new Thread(() =>
                {
                    try
                    {
                        dispatcher = Dispatcher.CurrentDispatcher;
                        // An error that leaves this thread would end Revit.
                        dispatcher.UnhandledException += (_, e) =>
                        {
                            App.DebugLog("McpToastHost toast thread error: " + e.Exception);
                            e.Handled = true;
                        };
                        Starting?.Invoke();
                        manager = CreateManager(dispatcher);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                        ready.Set();
                        return;
                    }

                    try
                    {
                        if (Interlocked.CompareExchange(ref state, running, starting) != starting)
                            return;
                        ready.Set();
                        Dispatcher.Run();
                    }
                    finally { manager.Dispose(); }
                })
                {
                    IsBackground = true,
                    Name = "RvtMcp.Toast"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();

                if (!ready.Wait(TimeSpan.FromSeconds(5)) && Interlocked.CompareExchange(ref state, abandoned, starting) == starting)
                    error = new TimeoutException("the toast thread did not start in time");
                if (error != null)
                {
                    _startFailed = true;
                    App.DebugLog("McpToastHost: toasts are off for this session: " + error.Message);
                    return;
                }

                _thread = thread;
                _manager = manager;
                _dispatcher = dispatcher;
            }
        }

        private McpToastManager CreateManager(Dispatcher dispatcher)
        {
            var manager = new McpToastManager(dispatcher, Aggregator, () => _frameUsable(), id => _openReport(id), () => _showBranding, IdentityTitle,
                positionOptions: () => _positionOptions, positionChanged: SaveDraggedPosition,
                isPaused: () => _isPaused?.Invoke() ?? false,
                setPaused: paused => _setPaused?.Invoke(paused) ?? false,
                glassOpacity: () => _glassOpacity,
                darkTheme: ResolveDarkTheme,
                onOpenSettings: () => _openSettings?.Invoke(),
                log: message => App.DebugLog(message));
            manager.SetOwnerHandle(_ownerHandle);
            return manager;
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
        /// Dismiss all toasts. Shutdown waits for it, so no topmost window is left behind.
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

        /// <summary>Closes the card and ends the toast thread. It holds the caller for at most about four seconds.</summary>
        public void Shutdown()
        {
            lock (_lock)
            {
                if (_shutdownRequested)
                    return;
                _shutdownRequested = true;
            }

            var dispatcher = _dispatcher;
            if (dispatcher == null)
                return;

            DismissAll(synchronous: true);
            try
            {
                // InvokeShutdown would wait for the toast thread without a limit.
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                if (!_thread.Join(TimeSpan.FromSeconds(2)))
                    App.DebugLog("McpToastHost: the toast thread did not end in time");
            }
            catch (Exception ex)
            {
                App.DebugLog("McpToastHost shutdown failed: " + ex.Message);
            }
        }

        private void PostToManager(Action<McpToastManager> action)
        {
            var dispatcher = _dispatcher;
            var manager = _manager;
            if (dispatcher == null || manager == null || dispatcher.HasShutdownStarted)
                return;

            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_shutdownRequested)
                    return;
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
