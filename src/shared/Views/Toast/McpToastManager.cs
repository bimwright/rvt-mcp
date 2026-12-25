using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Reconciles the WPF toast surface with the pure <see cref="ActivityAggregator"/>
    /// state machine. There is deliberately one window slot: the aggregator owns the
    /// card lifetime and the manager owns only WPF objects and their dispatcher timer.
    /// </summary>
    internal sealed class McpToastManager
    {
        private const int TickMilliseconds = 100;
        // Live tool bursts coalesce to at most ~16 Hz (~60 ms) while single/idle calls render immediately (0 ms delay).
        private const int BurstRenderIntervalMs = 60;
        private static readonly long BurstRenderIntervalTicks = (long)(BurstRenderIntervalMs / 1000.0 * System.Diagnostics.Stopwatch.Frequency);

        private readonly Dispatcher _dispatcher;
        private readonly ActivityAggregator _aggregator;
        private readonly Func<bool> _isFrameUsable;
        private readonly Action<string> _onOpenReport;
        private readonly Action _onOpenSettings;
        private readonly Func<bool> _showBranding;
        private readonly Func<int> _glassOpacity;
        private readonly Func<bool> _darkTheme;
        private readonly Func<string> _instanceIdentity;
        private readonly Func<bool> _motionEnabled;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _burstTimer;
        private readonly Action<string> _log;
        private long _lastRenderTimestamp;
        private bool _burstRenderPending;
        private McpToastWindow _window;
        private IntPtr _ownerHandle;
        private readonly Func<ToastPositionOptions> _positionOptions;
        private readonly Action<ToastPositionOptions> _positionChanged;
        private readonly Func<Tuple<ToastBounds, ToastBounds>> _geometry;
        private readonly Func<IReadOnlyList<ToastBounds>> _workAreas;
        private readonly Func<Point> _cursorPosition;
        private readonly Func<bool> _isPaused;
        private readonly Func<bool, bool> _setPaused;
        private double _compactHeight;
        private bool _growUp;
        private bool _chooseSide;
        private IReadOnlyList<ToastBounds> _dragWorkAreas;
        private IReadOnlyList<ToastBounds> _dragMonitorsPx;
        private IReadOnlyList<ToastBounds> _cachedMonitorsPx;
        private bool _renderDeferredDuringDrag;
        private McpToastWindow _lastPosWindow;
        private ToastBounds _lastPosOwnerPx;
        private double _lastPosWidthPx;
        private double _lastPosHeightPx;
        private double _lastPosBasisPx;
        private double _lastPosDipPerPx;
        private bool _lastPosGrowUp;
        private bool _lastPosExpanded;
        private bool _updatingRoom;
        private bool _lastPosRight;
        private bool _lastPosBottom;
        private bool _lastPosDragEnabled;
        private double? _lastPosOffsetX;
        private double? _lastPosOffsetY;
        private int _lastTargetLeftPx;
        private int _lastTargetTopPx;

        /// <param name="isFrameUsable">
        /// Returns whether the owner frame can display an activity card. The callback is
        /// evaluated on the toast dispatcher by the timer; it must be cheap and must not
        /// call back into this manager. A missing callback means that the frame is usable.
        /// </param>
        /// <param name="instanceIdentity">
        /// Card title identifying this Revit instance so cards from parallel
        /// Revit processes can be told apart, plus the agent of the latest call.
        /// Evaluated when a card is created or updated; null/empty falls back to the product name.
        /// </param>
        /// <param name="isPaused">Whether toasts are paused for today; the expanded card then offers Resume.</param>
        /// <param name="setPaused">
        /// Pause (true) or resume (false) from the expanded card; returns the resulting state. Null hides the button.
        /// </param>
        /// <param name="motionEnabled">
        /// Passed to each card window; null follows the Windows animation setting.
        /// </param>
        /// <param name="log">Receives failures the manager contains itself; null drops them.</param>
        public McpToastManager(
            Dispatcher dispatcher,
            ActivityAggregator aggregator,
            Func<bool> isFrameUsable = null,
            Action<string> onOpenReport = null,
            Func<bool> showBranding = null,
            Func<string> instanceIdentity = null,
            Func<bool> motionEnabled = null,
            Func<ToastPositionOptions> positionOptions = null,
            Action<ToastPositionOptions> positionChanged = null,
            Func<Tuple<ToastBounds, ToastBounds>> geometry = null,
            Func<Point> cursorPosition = null,
            Func<bool> isPaused = null,
            Func<bool, bool> setPaused = null,
            Func<int> glassOpacity = null,
            Func<bool> darkTheme = null,
            Action onOpenSettings = null,
            Func<IReadOnlyList<ToastBounds>> workAreas = null,
            Action<string> log = null)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
            _isFrameUsable = isFrameUsable ?? (() => true);
            _onOpenReport = onOpenReport;
            _onOpenSettings = onOpenSettings;
            _showBranding = showBranding ?? (() => true);
            _glassOpacity = glassOpacity ?? (() => PreferenceValues.DefaultToastOpacityPercent);
            _darkTheme = darkTheme ?? (() => false);
            _instanceIdentity = instanceIdentity ?? (() => null);
            _motionEnabled = motionEnabled;
            _positionOptions = positionOptions ?? (() => new ToastPositionOptions());
            _positionChanged = positionChanged;
            _geometry = geometry;
            _workAreas = workAreas;
            _cursorPosition = cursorPosition;
            _isPaused = isPaused;
            _setPaused = setPaused;
            _log = log ?? (_ => { });

            _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(TickMilliseconds)
            };
            _timer.Tick += OnTimerTick;
            _burstTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(BurstRenderIntervalMs)
            };
            _burstTimer.Tick += OnBurstTimerTick;
            L.Changed += OnLanguageChanged;
            SubscribeDisplaySettings();
        }

        public void SetOwnerHandle(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero)
                _ownerHandle = hwnd;
        }

        /// <summary>Apply the current branding preference to the open card, if any.</summary>
        public void ApplyShowBranding()
        {
            EnsureDispatcher();
            _window?.SetShowBranding(_showBranding());
        }

        /// <summary>Apply the current glass background opacity to the open card, if any.</summary>
        public void ApplyGlassOpacity()
        {
            EnsureDispatcher();
            _window?.SetGlassOpacity(_glassOpacity());
        }

        /// <summary>Apply the resolved dark/light glass appearance to the open card, if any.</summary>
        public void ApplyDarkTheme()
        {
            EnsureDispatcher();
            _window?.SetDarkTheme(_darkTheme());
        }

        /// <summary>Re-anchor the open card after the corner, drag or offset preference changed.</summary>
        public void ApplyPosition()
        {
            EnsureDispatcher();
            if (_window == null)
                return;
            _window.CancelHeaderDrag();
            _chooseSide = true;
            PositionWindow(_window, animate: true);
        }

        /// <summary>
        /// Coalesces high-frequency live tool bursts to ~16 Hz (60 ms) so the card never repaints
        /// 50+ times/second during batch agent calls. Idle or first calls render immediately with 0 ms delay,
        /// and every burst's final state is guaranteed to render on the trailing edge.
        /// </summary>
        public void ScheduleRender()
        {
            EnsureDispatcher();
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_window == null || _lastRenderTimestamp == 0 || now - _lastRenderTimestamp >= BurstRenderIntervalTicks)
            {
                Render();
                return;
            }
            _burstRenderPending = true;
            if (!_burstTimer.IsEnabled)
                _burstTimer.Start();
        }

        private void OnBurstTimerTick(object sender, EventArgs e)
        {
            _burstTimer.Stop();
            if (!_burstRenderPending)
                return;
            _burstRenderPending = false;
            try { Render(); }
            catch (Exception ex)
            {
                // The host catches and logs a posted draw. This one runs from a timer.
                _log("McpToastManager burst render failed: " + ex);
            }
        }

        /// <summary>
        /// Reconciles the single WPF window to the aggregator's current render state.
        /// Call this after a mutator returns true. Calling it more often is safe because
        /// <see cref="ActivityAggregator.TakeRender"/> always reads current state.
        /// </summary>
        public void Render()
        {
            EnsureDispatcher();
            _burstRenderPending = false;
            if (_burstTimer.IsEnabled)
                _burstTimer.Stop();
            _lastRenderTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

            var render = _aggregator.TakeRender();
            if (_window != null && _window.IsDragging)
            {
                if (render.Phase == ActivityCardPhase.Visible && render.Card != null && _window.CardId == render.Card.CardId)
                {
                    ReconcileVisible(render.Card);
                    return;
                }
                // Never destroy or park the window while the user is dragging it; reconcile on drag end.
                _renderDeferredDuringDrag = true;
                return;
            }
            switch (render.Phase)
            {
                case ActivityCardPhase.Visible:
                    ReconcileVisible(render.Card);
                    return;

                case ActivityCardPhase.Closing:
                    ReconcileClosing(render.Card);
                    return;

                default:
                    ForceCloseWindow();
                    StopTimerIfNoWindow();
                    return;
            }
        }

        /// <summary>
        /// Allows the host/Idling path to supply an explicit frame usability result.
        /// The timer uses the configured callback and calls this overload internally.
        /// </summary>
        internal void Tick(bool frameUsable)
        {
            EnsureDispatcher();
            if (_window == null)
                return;

            if (_window != null && !_window.IsDragging)
                _window.ReconcilePointerOutside();
            if (_aggregator.Tick(frameUsable))
                Render();
            _window?.UpdateRimLight();
            // Follow the owner when it moves or resizes, except while the user is dragging.
            if (_window != null && !_window.IsDragging && !_window.IsPositionAnimating)
                PositionWindow(_window);
        }

        /// <summary>
        /// Closes the current window synchronously. This is used during Revit shutdown,
        /// before the dispatcher is torn down, and is also safe for a normal dismiss-all.
        /// </summary>
        public void DismissAllImmediate()
        {
            EnsureDispatcher();

            _timer.Stop();
            _burstTimer.Stop();
            _burstRenderPending = false;
            _dragWorkAreas = null;
            _dragMonitorsPx = null;
            _lastPosWindow = null;
            _renderDeferredDuringDrag = false;
            var window = _window;
            _window = null; // Ignore the close callback from this forced close.

            if (window != null)
            {
                window.SizeChanged -= OnWindowSizeChanged;
                try { window.CloseImmediate(); }
                catch { }
            }

            // A dismissed card must not be resurrected by a render that was posted
            // before DismissAllImmediate ran. Reset is idempotent and clears Pending too.
            _aggregator.Reset();
            // Reset claims a render request so a concurrent/late notifier cannot leave
            // the coalescing flag stuck with no posted render left to drain it.
            _aggregator.TakeRender();
        }

        /// <summary>Detach global localization and display subscriptions before the host dies.</summary>
        public void Dispose()
        {
            L.Changed -= OnLanguageChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (_dispatcher.CheckAccess())
            {
                _timer.Stop();
                _burstTimer.Stop();
            }
        }

        private void SubscribeDisplaySettings()
        {
            // .NET Framework makes the SystemEvents window of the whole process on the first subscriber's thread when
            // that is STA. The toast thread ends with the add-in, and those events would then stop for all of Revit.
            var subscriber = new Thread(() =>
            {
                // Best-effort: without this event the owner's work area and a drag still refresh the cached bounds.
                try { SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged; }
                catch (Exception ex) { _log("McpToastManager display subscription failed: " + ex.Message); }
            }) { IsBackground = true };
            subscriber.Start();
            subscriber.Join();
        }

        /// <summary>
        /// SystemEvents can raise this on another thread. The placement caches belong to the toast thread,
        /// so they are cleared there; the next timer tick then places the open card again.
        /// </summary>
        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
                return;

            if (_dispatcher.CheckAccess())
                ClearPlacementCache();
            else
                _dispatcher.BeginInvoke(new Action(ClearPlacementCache));
        }

        private void ClearPlacementCache()
        {
            _cachedMonitorsPx = null;
            _lastPosWindow = null;
        }

        private void ReconcileVisible(ActivitySnapshot card)
        {
            if (card == null)
            {
                ForceCloseWindow();
                StopTimerIfNoWindow();
                return;
            }

            if (_window != null && _window.CardId == card.CardId)
            {
                // Updating an existing card must not replay its enter/brand animation or
                // alter its measured height.
                _window.Update(card);
                // The latest call may come from another agent.
                _window.SetIdentityTitle(_instanceIdentity());
                EnsureTimer();
                return;
            }

            // A result arriving while the old card fades starts a new CardId. Force-close
            // the old HWND first so there can never be two topmost windows.
            ForceCloseWindow();
            CreateWindow(card);
        }

        private void ReconcileClosing(ActivitySnapshot card)
        {
            if (card == null)
            {
                StopTimerIfNoWindow();
                return;
            }

            if (_window != null && _window.CardId == card.CardId)
            {
                // BeginClose is idempotent in the window. Repeated stale renders cannot
                // restart or reverse the fade.
                _window.BeginClose();
                EnsureTimer();
                return;
            }

            // Pending render for a card whose window was already closed (or replaced).
            // Complete the aggregator transition immediately; a late callback from an
            // older window is ignored by OnWindowClosed's identity + CardId fence.
            ForceCloseWindow();
            _aggregator.CardClosed(card.CardId);
            StopTimerIfNoWindow();
        }

        private void CreateWindow(ActivitySnapshot card)
        {
            var window = new McpToastWindow(
                card,
                OnWindowClosed,
                OnDismissRequested,
                OnReportClicked,
                OnPointerEntered,
                OnPointerLeft,
                motionEnabled: _motionEnabled,
                cursorPosition: _cursorPosition,
                instanceIdentity: _instanceIdentity(),
                isPaused: _isPaused,
                setPaused: _setPaused,
                onOpenSettings: _onOpenSettings != null ? (Action)OnSettingsClicked : null,
                isDark: _darkTheme(),
                glassOpacity: _glassOpacity(),
                showBranding: _showBranding());

            _window = window;
            _lastPosWindow = null;
            if (window.CompactHeight > 0)
            {
                _compactHeight = window.CompactHeight;
            }
            else
            {
                var surface = (FrameworkElement)window.Content;
                surface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _compactHeight = surface.DesiredSize.Height;
            }
            _chooseSide = true;
            window.IdleProgress = _aggregator.IdleProgress;
            window.DragStarted = () => OnDragStarted(window);
            window.ConstrainDrag = point => ConstrainDrag(window, point);
            if (_geometry == null)
                window.ConstrainDragPixels = (pointPx, pointerPx) => ConstrainDragPixels(window, pointPx, pointerPx);
            window.DragCompleted = point => SaveDrag(window, point);
            window.DragEnded = () => OnDragEnded(window);
            window.SizeChanged += OnWindowSizeChanged;

            // WPF initializes Window.Top/Left to NaN. Set finite coordinates before Show
            // so an early Loaded/close callback cannot animate from an invalid value.
            PositionWindow(window);
            window.CapturePointerBaseline();
            window.Show();
            if (_geometry == null)
                PositionWindow(window);
            window.PlayEnterAnimation();
            EnsureTimer();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            if (_window == null)
            {
                _timer.Stop();
                return;
            }

            bool frameUsable;
            try { frameUsable = _isFrameUsable(); }
            catch { frameUsable = true; }
            Tick(frameUsable);
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
                return;

            void Refresh()
            {
                if (_window != null)
                    _window.RefreshLocalization();
            }

            try
            {
                if (_dispatcher.CheckAccess())
                    Refresh();
                else
                    _dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(Refresh));
            }
            catch
            {
                // The watcher can race Revit/WPF shutdown. A stale toast is safer
                // than surfacing an exception from a best-effort localization refresh.
            }
        }

        private void OnWindowClosed(McpToastWindow window, long cardId)
        {
            EnsureDispatcher();
            if (!ReferenceEquals(_window, window) || window.CardId != cardId)
                return;

            window.SizeChanged -= OnWindowSizeChanged;
            _dragWorkAreas = null;
            _dragMonitorsPx = null;
            _lastPosWindow = null;
            _renderDeferredDuringDrag = false;
            _window = null;
            _aggregator.CardClosed(cardId);
            StopTimerIfNoWindow();
        }

        private void OnDismissRequested(long cardId)
        {
            EnsureDispatcher();
            if (_window == null || _window.CardId != cardId)
                return;

            if (_aggregator.Dismiss(cardId))
                Render();
        }

        private void OnPointerEntered(long cardId)
        {
            EnsureDispatcher();
            if (_window != null && _window.CardId == cardId && _aggregator.PointerEntered(cardId))
                Render();
        }

        private void OnPointerLeft(long cardId)
        {
            EnsureDispatcher();
            if (_window != null && _window.CardId == cardId)
                _aggregator.PointerLeft(cardId);
        }

        private void ForceCloseWindow()
        {
            var window = _window;
            if (window == null)
                return;

            _window = null;
            _dragWorkAreas = null;
            _dragMonitorsPx = null;
            _lastPosWindow = null;
            _renderDeferredDuringDrag = false;
            window.SizeChanged -= OnWindowSizeChanged;
            try { window.CloseImmediate(); }
            catch { }
            StopTimerIfNoWindow();
        }

        /// <summary>A report row of the expanded card was clicked. The host opens that report; the card stays open.</summary>
        private void OnReportClicked(string reportId)
        {
            EnsureDispatcher();
            if (_window == null || string.IsNullOrEmpty(reportId))
                return;
            try { _onOpenReport?.Invoke(reportId); }
            catch { }
        }

        /// <summary>The Settings button of the expanded card was clicked. The host opens Settings on the Toast tab; the card stays open.</summary>
        private void OnSettingsClicked()
        {
            EnsureDispatcher();
            if (_window == null)
                return;
            try { _onOpenSettings?.Invoke(); }
            catch { }
        }

        private void EnsureTimer()
        {
            if (!_timer.IsEnabled && _window != null)
                _timer.Start();
        }

        private void StopTimerIfNoWindow()
        {
            if (_window == null)
                _timer.Stop();
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ReferenceEquals(sender, _window) && !_window.IsDragging && !_updatingRoom)
                PositionWindow(_window);
        }

        /// <summary>Owner rectangle and the work area of the monitor holding it, both in DIPs.</summary>
        private Tuple<ToastBounds, ToastBounds> GetGeometry()
        {
            if (_geometry != null)
                return _geometry();

            var owner = GetValidOwnerHandle();
            var work = SystemParameters.WorkArea;
            var ownerBounds = new ToastBounds(0, 0, work.Width, work.Height);
            var workBounds = new ToastBounds(work.Left, work.Top, work.Width, work.Height);
            if (owner != IntPtr.Zero && GetWindowRect(owner, out var rect))
            {
                GetOwnerDpiScale(owner, out var x, out var y);
                ownerBounds = new ToastBounds(rect.Left * x, rect.Top * y,
                    (rect.Right - rect.Left) * x, (rect.Bottom - rect.Top) * y);
                var monitor = MonitorFromWindow(owner, 2);
                var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                    workBounds = new ToastBounds(info.Work.Left * x, info.Work.Top * y,
                        (info.Work.Right - info.Work.Left) * x, (info.Work.Bottom - info.Work.Top) * y);
            }
            return Tuple.Create(ownerBounds, workBounds);
        }

        private static double WindowWidth(McpToastWindow window) =>
            window.ActualWidth > 0 ? window.ActualWidth : ((FrameworkElement)window.Content).DesiredSize.Width;

        private static double WindowHeight(McpToastWindow window) =>
            window.ActualHeight > 0 ? window.ActualHeight : ((FrameworkElement)window.Content).DesiredSize.Height;

        /// <summary>
        /// Height of the resting card's window in device pixels. Windows are whole pixels high, rounded up; a fraction
        /// here would move the header by a pixel each time a drop changes the side.
        /// </summary>
        private double RestingHeightPx(McpToastWindow window, double pxPerDip) =>
            Math.Ceiling((_compactHeight > 0 ? _compactHeight : WindowHeight(window)) * pxPerDip - 0.001);

        private void PositionWindow(McpToastWindow window, bool animate = false)
        {
            if (window.IsDragging)
                return;

            var options = _positionOptions();
            if (_geometry == null && TryGetOwnerGeometryPx(out var ownerPx, out var ownerWorkPx, out var ownerDipPerPx))
            {
                PositionWindowPixels(window, options, ownerPx, ownerWorkPx, ownerDipPerPx, animate);
                return;
            }

            var geometry = GetGeometry();
            var width = WindowWidth(window);
            var basis = _compactHeight > 0 ? _compactHeight : WindowHeight(window);
            var workAreas = GetWorkAreasDip(geometry.Item2);

            // Anchor with the compact height so the fixed edge stays put while the card
            // grows; growing upward then lifts the top by the extra height. Non-finite
            // owner/DPI data is replaced by the work-area corner inside Clamp.
            var rawAnchor = ToastPlacement.Anchor(geometry.Item1, width, basis, options);
            var targetWork = ToastPlacement.NearestWorkArea(rawAnchor, workAreas, geometry.Item2);
            var anchor = ToastPlacement.Clamp(rawAnchor, targetWork);
            UpdateRoom(window, options, anchor, targetWork, 1);
            var height = WindowHeight(window);
            var bounds = ToastPlacement.Clamp(new ToastBounds(anchor.Left,
                anchor.Top - (_growUp ? height - basis : 0), width, height), targetWork);

            // Height may still be animating when a corner changes. Retarget the move
            // from its current position instead of cancelling it with a jump.
            if (animate || window.IsPositionAnimating)
                window.MoveTo(bounds.Top, bounds.Left);
            else if (!IsFinite(window.Top) || !IsFinite(window.Left)
                || Math.Abs(window.Top - bounds.Top) > .1 || Math.Abs(window.Left - bounds.Left) > .1)
                window.SetPosition(bounds.Top, bounds.Left);
        }

        private void PositionWindowPixels(McpToastWindow window, ToastPositionOptions options,
            ToastBounds ownerPx, ToastBounds ownerWorkPx, double ownerDipPerPx, bool animate)
        {
            var ownerPxPerDip = ownerDipPerPx > 0 ? 1.0 / ownerDipPerPx : 1.0;
            var winPxPerDip = GetWindowPxPerDip(window, ownerPxPerDip);
            double widthPx, heightPx;
            if (window.TryGetWindowDeviceRect(out _, out var liveSizePx))
            {
                widthPx = liveSizePx.Width;
                heightPx = liveSizePx.Height;
            }
            else
            {
                widthPx = WindowWidth(window) * winPxPerDip;
                heightPx = WindowHeight(window) * winPxPerDip;
            }
            var basisPx = RestingHeightPx(window, winPxPerDip);

            // Resizing, hiding or docking a bar changes the work area without a display event. ownerWorkPx is read live.
            if (_cachedMonitorsPx != null && !ContainsBounds(_cachedMonitorsPx, ownerWorkPx))
                ClearPlacementCache();

            if (!animate && !window.IsPositionAnimating && window.IsVisible
                && ReferenceEquals(_lastPosWindow, window)
                && _lastPosOwnerPx.Left == ownerPx.Left && _lastPosOwnerPx.Top == ownerPx.Top
                && _lastPosOwnerPx.Width == ownerPx.Width && _lastPosOwnerPx.Height == ownerPx.Height
                && Math.Abs(_lastPosWidthPx - widthPx) < 0.5 && Math.Abs(_lastPosHeightPx - heightPx) < 0.5
                && Math.Abs(_lastPosBasisPx - basisPx) < 0.5 && Math.Abs(_lastPosDipPerPx - ownerDipPerPx) < 1e-6
                && _lastPosGrowUp == _growUp && _lastPosExpanded == window.HasExpandedRows
                && _lastPosRight == options.Right && _lastPosBottom == options.Bottom
                && _lastPosDragEnabled == options.DragEnabled
                && _lastPosOffsetX == options.OffsetX && _lastPosOffsetY == options.OffsetY)
            {
                window.SetPositionPixels(_lastTargetLeftPx, _lastTargetTopPx);
                return;
            }

            var rawAnchorPx = AnchorPx(ownerPx, widthPx, basisPx, ownerPxPerDip, options);
            var allMonitorsPx = GetCachedMonitorWorkAreasPx();
            var destWorkPx = ToastPlacement.NearestWorkArea(rawAnchorPx, allMonitorsPx, ownerWorkPx);
            var anchorPx = ToastPlacement.Clamp(rawAnchorPx, destWorkPx);
            UpdateRoom(window, options, anchorPx, destWorkPx, winPxPerDip);
            heightPx = window.TryGetWindowDeviceRect(out _, out liveSizePx) ? liveSizePx.Height : WindowHeight(window) * winPxPerDip;
            var boundsPx = ToastPlacement.Clamp(new ToastBounds(anchorPx.Left,
                anchorPx.Top - (_growUp ? heightPx - basisPx : 0), widthPx, heightPx), destWorkPx);

            if ((animate || window.IsPositionAnimating) && window.IsVisible)
            {
                _lastPosWindow = null;
                var source = PresentationSource.FromVisual(window);
                if (source?.CompositionTarget != null)
                {
                    var dip = source.CompositionTarget.TransformFromDevice.Transform(new Point(boundsPx.Left, boundsPx.Top));
                    window.MoveTo(dip.Y, dip.X);
                    return;
                }
            }

            if (window.IsVisible)
            {
                var targetLeftPx = (int)Math.Round(boundsPx.Left);
                var targetTopPx = (int)Math.Round(boundsPx.Top);
                _lastPosWindow = window;
                _lastPosOwnerPx = ownerPx;
                _lastPosWidthPx = widthPx;
                _lastPosHeightPx = heightPx;
                _lastPosBasisPx = basisPx;
                _lastPosDipPerPx = ownerDipPerPx;
                _lastPosGrowUp = _growUp;
                _lastPosExpanded = window.HasExpandedRows;
                _lastPosRight = options.Right;
                _lastPosBottom = options.Bottom;
                _lastPosDragEnabled = options.DragEnabled;
                _lastPosOffsetX = options.OffsetX;
                _lastPosOffsetY = options.OffsetY;
                _lastTargetLeftPx = targetLeftPx;
                _lastTargetTopPx = targetTopPx;
                window.SetPositionPixels(targetLeftPx, targetTopPx);
            }
            else
            {
                var targetLeft = boundsPx.Left * ownerDipPerPx;
                var targetTop = boundsPx.Top * ownerDipPerPx;
                if (!IsFinite(window.Top) || !IsFinite(window.Left)
                    || Math.Abs(window.Top - targetTop) > .1 || Math.Abs(window.Left - targetLeft) > .1)
                    window.SetPosition(targetTop, targetLeft);
            }
        }

        private static ToastBounds AnchorPx(ToastBounds ownerPx, double widthPx, double heightPx,
            double ownerPxPerDip, ToastPositionOptions options)
        {
            var marginPx = ToastPlacement.Margin * ownerPxPerDip;
            var clearancePx = ToastPlacement.RibbonClearance * ownerPxPerDip;
            var left = options.Right ? ownerPx.Right - marginPx - widthPx : ownerPx.Left + marginPx;
            var top = options.Bottom ? ownerPx.Bottom - marginPx - heightPx : ownerPx.Top + marginPx + clearancePx;
            if (options.DragEnabled && options.HasOffset)
            {
                left += options.OffsetX.Value * ownerPxPerDip;
                top += options.OffsetY.Value * ownerPxPerDip;
            }
            return new ToastBounds(left, top, widthPx, heightPx);
        }

        /// <summary>
        /// Decides which way the resting card will open, and gives a card that opens upward its free room above
        /// before it is needed. The tallest card counts (hover rows, capture and wordmark), so a capture that arrives
        /// later still fits. An open card keeps its side until it closes, is dropped somewhere else or gets a new corner.
        /// </summary>
        private void UpdateRoom(McpToastWindow window, ToastPositionOptions options, ToastBounds compact, ToastBounds work, double scale)
        {
            if (_chooseSide || !window.IsVisible || !window.HasExpandedRows)
                _growUp = ToastPlacement.GrowUp(compact, work, window.MaxExtraHeight * scale);
            _chooseSide = false;
            // One DIP less than there is, so rounding cannot push the card down from the edge of the work area.
            var room = _growUp ? Math.Max(0, Math.Min(window.MaxExtraHeight, Math.Floor((compact.Top - work.Top) / scale) - 1)) : 0;
            _updatingRoom = true;
            try { window.SetPositionPreferences(options.DragEnabled, options.Right, _growUp, room); }
            finally { _updatingRoom = false; }
        }

        private void OnDragStarted(McpToastWindow window)
        {
            if (!ReferenceEquals(window, _window))
                return;
            _lastPosWindow = null;
            if (_geometry == null)
            {
                // Refresh monitor bounds on drag start so plug/unplug mid-session is always seen.
                _cachedMonitorsPx = GetAllMonitorWorkAreasPx();
                _dragMonitorsPx = _cachedMonitorsPx;
            }
            else
                _dragWorkAreas = GetWorkAreasDip(GetGeometry().Item2);
        }

        private void OnDragEnded(McpToastWindow window)
        {
            _dragWorkAreas = null;
            _dragMonitorsPx = null;
            if (_renderDeferredDuringDrag && ReferenceEquals(_window, window))
            {
                _renderDeferredDuringDrag = false;
                Render();
            }
        }

        private Point ConstrainDrag(McpToastWindow window, Point point)
        {
            var workAreas = _dragWorkAreas ?? GetWorkAreasDip(GetGeometry().Item2);
            var fallback = workAreas.Count > 0 ? workAreas[0] : GetGeometry().Item2;
            var cardTop = window.CardTop;
            var bounds = ToastPlacement.ClampToMonitors(
                new ToastBounds(point.X, point.Y + cardTop, WindowWidth(window), WindowHeight(window) - cardTop),
                workAreas, fallback);
            return new Point(bounds.Left, bounds.Top - cardTop);
        }

        private Point ConstrainDragPixels(McpToastWindow window, Point pointPx, Point pointerPx)
        {
            var monitors = _dragMonitorsPx ?? GetCachedMonitorWorkAreasPx();
            var fallback = monitors.Count > 0 ? monitors[0] : PrimaryWorkAreaPx();
            double widthPx, heightPx;
            var scale = GetWindowPxPerDip(window, 1.0);
            if (window.TryGetWindowDeviceRect(out _, out var sizePx))
            {
                widthPx = sizePx.Width;
                heightPx = sizePx.Height;
            }
            else
            {
                widthPx = WindowWidth(window) * scale;
                heightPx = WindowHeight(window) * scale;
            }
            var cardTopPx = window.CardTop * scale;
            var bounds = ToastPlacement.ClampToMonitors(
                new ToastBounds(pointPx.X, pointPx.Y + cardTopPx, widthPx, heightPx - cardTopPx),
                monitors, fallback, pointerPx.X, pointerPx.Y);
            return new Point(bounds.Left, bounds.Top - cardTopPx);
        }

        private void SaveDrag(McpToastWindow window, Point point)
        {
            _dragWorkAreas = null;
            _dragMonitorsPx = null;
            if (!ReferenceEquals(window, _window))
                return;
            var options = _positionOptions();
            _chooseSide = true;

            // The offset is that of the resting card, which is the header: at the fixed edge the card opens from.
            if (_geometry == null && window.TryGetWindowDeviceRect(out var winTopLeftPx, out var winSizePx)
                && TryGetOwnerGeometryPx(out var ownerPx, out _, out var ownerDipPerPx))
            {
                var ownerPxPerDip = ownerDipPerPx > 0 ? 1.0 / ownerDipPerPx : 1.0;
                var winPxPerDip = GetWindowPxPerDip(window, ownerPxPerDip);
                var basisPx = RestingHeightPx(window, winPxPerDip);
                var anchorPx = AnchorPx(ownerPx, winSizePx.Width, basisPx, ownerPxPerDip,
                    new ToastPositionOptions(options.Right, options.Bottom));
                var offsetX = (winTopLeftPx.X - anchorPx.Left) * ownerDipPerPx;
                var offsetY = (winTopLeftPx.Y + (_growUp ? winSizePx.Height - basisPx : 0) - anchorPx.Top) * ownerDipPerPx;
                _positionChanged?.Invoke(options.WithOffset(offsetX, offsetY));
                PositionWindow(window);
                return;
            }

            var width = WindowWidth(window);
            var height = WindowHeight(window);
            var basis = _compactHeight > 0 ? _compactHeight : height;
            var anchor = ToastPlacement.Anchor(GetGeometry().Item1, width, basis,
                new ToastPositionOptions(options.Right, options.Bottom));
            var dy = point.Y + (_growUp ? height - basis : 0) - anchor.Top;
            _positionChanged?.Invoke(options.WithOffset(point.X - anchor.Left, dy));
            PositionWindow(window);
        }

        private IReadOnlyList<ToastBounds> GetWorkAreasDip(ToastBounds fallback)
        {
            var custom = _workAreas?.Invoke();
            if (custom != null && custom.Count > 0)
                return custom;
            if (_geometry != null)
                return new[] { fallback };

            var monitorsPx = GetCachedMonitorWorkAreasPx();
            if (monitorsPx.Count == 0)
                return new[] { fallback };
            var scale = 1.0;
            var owner = GetValidOwnerHandle();
            if (owner != IntPtr.Zero)
                GetOwnerDpiScale(owner, out scale, out _);
            else if (_window != null)
            {
                var pxPerDip = GetWindowPxPerDip(_window, 1.0);
                if (pxPerDip > 0) scale = 1.0 / pxPerDip;
            }
            var result = new List<ToastBounds>(monitorsPx.Count);
            for (var i = 0; i < monitorsPx.Count; i++)
            {
                var m = monitorsPx[i];
                result.Add(new ToastBounds(m.Left * scale, m.Top * scale, m.Width * scale, m.Height * scale));
            }
            return result;
        }

        private bool TryGetOwnerGeometryPx(out ToastBounds ownerPx, out ToastBounds ownerWorkPx, out double ownerDipPerPx)
        {
            ownerPx = default(ToastBounds);
            ownerWorkPx = default(ToastBounds);
            ownerDipPerPx = 1.0;
            var owner = GetValidOwnerHandle();
            if (owner == IntPtr.Zero || !GetWindowRect(owner, out var rect))
                return false;
            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;
            if (w <= 0 || h <= 0)
                return false;
            GetOwnerDpiScale(owner, out ownerDipPerPx, out _);
            ownerPx = new ToastBounds(rect.Left, rect.Top, w, h);
            var monitor = MonitorFromWindow(owner, 2);
            var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                ownerWorkPx = new ToastBounds(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
            else
                ownerWorkPx = PrimaryWorkAreaPx();
            return true;
        }

        private static double GetWindowPxPerDip(McpToastWindow window, double fallback)
        {
            try
            {
                var source = window != null ? PresentationSource.FromVisual(window) : null;
                if (source?.CompositionTarget != null && source.CompositionTarget.TransformToDevice.M11 > 0)
                    return source.CompositionTarget.TransformToDevice.M11;
            }
            catch { }
            return fallback > 0 ? fallback : 1.0;
        }

        private IReadOnlyList<ToastBounds> GetCachedMonitorWorkAreasPx()
        {
            return _cachedMonitorsPx ?? (_cachedMonitorsPx = GetAllMonitorWorkAreasPx());
        }

        private static bool ContainsBounds(IReadOnlyList<ToastBounds> areas, ToastBounds area)
        {
            for (var i = 0; i < areas.Count; i++)
            {
                if (areas[i].Left == area.Left && areas[i].Top == area.Top
                    && areas[i].Width == area.Width && areas[i].Height == area.Height)
                    return true;
            }
            return false;
        }

        private static IReadOnlyList<ToastBounds> GetAllMonitorWorkAreasPx()
        {
            var list = new List<ToastBounds>();
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT lprc, IntPtr data) =>
                {
                    var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
                    if (GetMonitorInfo(hMonitor, ref info))
                    {
                        var w = info.Work.Right - info.Work.Left;
                        var h = info.Work.Bottom - info.Work.Top;
                        if (w > 0 && h > 0)
                            list.Add(new ToastBounds(info.Work.Left, info.Work.Top, w, h));
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            if (list.Count == 0)
                list.Add(PrimaryWorkAreaPx());
            return list;
        }

        private static ToastBounds PrimaryWorkAreaPx()
        {
            var work = SystemParameters.WorkArea;
            return new ToastBounds(work.Left, work.Top, work.Width, work.Height);
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int Size;
            public RECT Monitor;
            public RECT Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        private IntPtr GetValidOwnerHandle()
        {
            if (_ownerHandle != IntPtr.Zero && IsWindow(_ownerHandle))
                return _ownerHandle;

            // Keep the last known good owner rather than guessing a process main window;
            // clear only when the native handle is truly invalid.
            if (_ownerHandle != IntPtr.Zero && !IsWindow(_ownerHandle))
                _ownerHandle = IntPtr.Zero;

            return _ownerHandle;
        }

        private void GetOwnerDpiScale(IntPtr hwnd, out double dpiX, out double dpiY)
        {
            dpiX = 1.0;
            dpiY = 1.0;

            try
            {
                var dpi = GetDpiForWindow(hwnd);
                if (dpi > 0)
                {
                    dpiX = 96.0 / dpi;
                    dpiY = dpiX;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Older Windows — retain the 96 DPI default.
            }
            catch
            {
                // DPI is a positioning hint; retain the safe default on failure.
            }
        }

        private void EnsureDispatcher()
        {
            if (!_dispatcher.CheckAccess())
                throw new InvalidOperationException("McpToastManager must run on the toast dispatcher thread.");
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }
    }
}
