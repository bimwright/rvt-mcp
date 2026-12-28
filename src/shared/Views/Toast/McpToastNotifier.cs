using System;
using System.Runtime.InteropServices;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Adapts normalized MCP outcomes and lifecycle events to the pure activity
    /// state machine. The notifier never constructs a window and never owns a
    /// queue: ActivityAggregator is the single source of truth for the card.
    /// </summary>
    public sealed class McpToastNotifier
    {
        private readonly McpToastHost _host;
        private readonly ActivityAggregator _activity;
        private readonly Func<bool> _isEnabled;
        private readonly DailyReadyNotice _ready = new DailyReadyNotice();
        private IntPtr _ownerHwnd;

        public McpToastNotifier(McpToastHost host, Func<bool> isEnabled)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _activity = host.Aggregator;
            if (isEnabled == null) throw new ArgumentNullException(nameof(isEnabled));
            // "Pause for today" silences every card, errors included, until local midnight.
            _isEnabled = () => isEnabled() && !ToastSnooze.IsActive();
            // Thumbnails of captures saved in an owner-allowed folder (captureRoots) are shown too.
            ToastContentBuilder.CaptureRootsProvider = CaptureOutputPath.ConfiguredRoots;
            _host.SetFrameUsableProvider(IsOwnerFrameUsable);
            _host.SetPauseHandlers(ToastSnooze.IsActive, SetPausedFromCard);
            // Only a report row in the expanded card opens a report; the footer gear opens Settings -> Toast; History stays on the ribbon.
            _host.SetReportOpenHandler(reportId =>
            {
                try { App.Instance?.ShowReportsFromToast(reportId); }
                catch (Exception ex) { App.DebugLog("Toast report click failed: " + ex.Message); }
            });
            _host.SetSettingsOpenHandler(() =>
            {
                try { App.Instance?.ShowSettingsFromToast(Settings.SettingsTab.Toast); }
                catch (Exception ex) { App.DebugLog("Toast settings click failed: " + ex.Message); }
            });
        }

        public void SetOwnerHandle(IntPtr hwnd)
        {
            _ownerHwnd = hwnd;
            _host.SetOwnerHandle(hwnd);
        }

        /// <summary>Current wordmark preference. See <see cref="McpToastHost.ShowBranding"/>.</summary>
        public bool ShowBranding => _host.ShowBranding;

        public void SetShowBranding(bool show) => _host.SetShowBranding(show);

        /// <summary>Current frosted glass background opacity percentage (50-100, step 2).</summary>
        public int GlassOpacity => _host.GlassOpacity;

        /// <summary>
        /// Applies <paramref name="opacityPercent"/> immediately. When <paramref name="showPreview"/> is true,
        /// either updates an already-visible card in place (re-arming its timer) or opens a short preview toast
        /// so the user can judge the translucency live over Revit while adjusting the Settings slider.
        /// </summary>
        public void SetGlassOpacity(int opacityPercent, bool showPreview = false)
        {
            var normalized = PreferenceValues.ToastOpacityPercent(opacityPercent);
            _host.SetGlassOpacity(normalized);
            if (!showPreview)
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(
                StatusText("settings.toast.opacity", "Glass opacity"),
                _host.GlassOpacity + "%");

            if (_activity.IsShowingStatus)
            {
                var copy = localize();
                if (_activity.UpdateVisibleStatus(copy.Title, copy.Body, 4, localize))
                    _host.Post(manager => manager.Render());
                return;
            }
            if (_activity.HasVisibleCard)
            {
                _activity.RearmVisible();
                return;
            }
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, 4, allowWhenDisabled: true, statusTextProvider: localize);
        }

        /// <summary>Current toast glass theme preference ("light" or "dark").</summary>
        public string ToastTheme => _host.ToastTheme;

        /// <summary>
        /// Applies <paramref name="theme"/> immediately. When <paramref name="showPreview"/> is true,
        /// updates an open card in place or opens a short preview capsule so the user sees Dark Smoked vs
        /// Sculpted Light directly over Revit.
        /// </summary>
        public void SetToastTheme(string theme, bool showPreview = false)
        {
            var normalized = PreferenceValues.ToastTheme(theme);
            _host.SetToastTheme(normalized);
            if (!showPreview)
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(
                StatusText("settings.toast.theme", "Appearance"),
                ToastThemeLabel(_host.ToastTheme));

            if (_activity.IsShowingStatus)
            {
                var copy = localize();
                if (_activity.UpdateVisibleStatus(copy.Title, copy.Body, 4, localize))
                    _host.Post(manager => manager.Render());
                return;
            }
            if (_activity.HasVisibleCard)
            {
                _activity.RearmVisible();
                return;
            }
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, 4, allowWhenDisabled: true, statusTextProvider: localize);
        }

        private static string ToastThemeLabel(string theme)
        {
            return PreferenceValues.ResolveToastDark(theme)
                ? StatusText("settings.toast.theme.dark", "Dark")
                : StatusText("settings.toast.theme.light", "Light");
        }

        /// <summary>Current corner, drag and offset preferences. See <see cref="McpToastHost.PositionOptions"/>.</summary>
        public ToastPositionOptions PositionOptions => _host.PositionOptions;

        public void SetPositionOptions(ToastPositionOptions options) => _host.SetPositionOptions(options);

        /// <summary>Raised after a drag release was saved (true) or the save failed (false).</summary>
        public event Action<bool> PositionSaved
        {
            add { _host.PositionSaved += value; }
            remove { _host.PositionSaved -= value; }
        }

        /// <summary>
        /// Card title shown on every card regardless of the branding flag —
        /// distinguishes toasts when several Revit processes serve different agents.
        /// </summary>
        public void SetInstanceInfo(string info) => _host.SetInstanceIdentity(info);

        /// <summary>
        /// Agent of the MCP call about to run, from the gateway's clientInfo.name ("claude-code" -> "Claude").
        /// A gateway that sends no name clears it, so the title never shows a stale agent.
        /// </summary>
        public void SetAgent(string clientName) => _host.SetAgentName(AgentDisplayName.For(clientName));

        /// <summary>
        /// Settings' "Pause for today": saved for every Revit on this machine; the open card closes now.
        /// </summary>
        public bool PauseForToday()
        {
            string error;
            var saved = ToastSnooze.PauseForToday(out error);
            if (!saved) App.DebugLog("Toast pause could not be saved: " + error);
            if (_activity.Reset())
                _host.Post(manager => manager.Render());
            return saved;
        }

        /// <summary>
        /// The expanded card's Pause / Resume: saved for every Revit on this machine. The open card stays, so a
        /// mis-click can be undone with Resume; while paused, new results do not reach it. Returns the resulting state.
        /// </summary>
        private bool SetPausedFromCard(bool paused)
        {
            string error;
            var saved = paused ? ToastSnooze.PauseForToday(out error) : ToastSnooze.Resume(out error);
            if (!saved) App.DebugLog("Toast pause could not be saved: " + error);
            return ToastSnooze.IsActive();
        }

        /// <summary>Ends a pause early (Settings, or the ribbon toggle while paused).</summary>
        public bool ResumeFromPause()
        {
            string error;
            var saved = ToastSnooze.Resume(out error);
            if (!saved) App.DebugLog("Toast resume could not be saved: " + error);
            OnToastEnabledChanged(true, saved);
            return saved;
        }

        public void OnCompleted(
            string toolName,
            string paramsJson,
            string resultJson,
            bool success,
            string errorMessage,
            long durationMs,
            string toolDescription)
        {
            if (!_isEnabled())
                return;

            var vm = ToastContentBuilder.BuildCompleted(
                toolName,
                paramsJson,
                resultJson,
                success,
                errorMessage,
                durationMs,
                toolDescription);

            // Keep Revit's normalized outcome and measured duration; a report keeps its id for its row.
            Record(vm.Title, vm.Body, vm.Success, vm.ThumbnailPath, vm.DurationMs,
                ToastReportRoute.ReportIdFrom(toolName, success, resultJson));
        }

        /// <summary>
        /// Shows a calm amber waiting notice (spinning orb + floating dots) while waiting for user
        /// approval in the MCP client or in Revit History -> Issues. Never increments Failed or sets HasFailure.
        /// </summary>
        public void OnApprovalWaiting(string toolName, bool fromClient, long durationMs = 0)
        {
            if (!_isEnabled())
                return;

            string title;
            string body;
            if (fromClient)
            {
                var agent = _host.CurrentAgentName;
                title = StatusText("toast.approval.waiting.title", "Waiting for sync approval");
                body = !string.IsNullOrWhiteSpace(agent)
                    ? L.T("toast.approval.waiting.client", ("client", agent))
                    : StatusText("toast.approval.waiting.clientFallback", "Respond in MCP client to continue");
            }
            else
            {
                var isSync = string.Equals(toolName, "save_sync", StringComparison.Ordinal);
                title = isSync
                    ? StatusText("toast.approval.issues.syncTitle", "Sync approval required")
                    : StatusText("toast.approval.issues.title", "Approval required");
                body = StatusText("toast.approval.issues.body", "Open History → Issues in Revit to allow or deny");
            }

            if (_activity.RecordNotice(title, body, ToastActivityOutcome.Waiting, IsOwnerFrameUsable(),
                durationMs, ActivityAggregator.WaitingApprovalSeconds))
                _host.Post(manager => manager.Render());
        }

        /// <summary>
        /// Settles a pending approval into a neutral non-error state when the user declines, the model
        /// changes while waiting, or the 10-minute approval window expires. Never increments Failed.
        /// </summary>
        public void OnApprovalCancelled(string toolName, bool stale, bool timedOut = false, long durationMs = 0)
        {
            if (!_isEnabled())
                return;

            string title;
            string body;
            if (timedOut)
            {
                title = StatusText("toast.approval.timedOut.title", "Sync approval timed out");
                body = StatusText("toast.approval.timedOut.body", "No response after 10 min — treated as declined");
            }
            else if (stale)
            {
                title = StatusText("toast.approval.expired.title", "Sync approval expired");
                body = StatusText("toast.approval.expired.body", "Model changed before sync — retry if needed");
            }
            else
            {
                title = StatusText("toast.approval.declined.title", "Sync declined");
                body = StatusText("toast.approval.declined.body", "No changes synced to central");
            }

            if (_activity.RecordNotice(title, body, ToastActivityOutcome.Cancelled, IsOwnerFrameUsable(), durationMs))
                _host.Post(manager => manager.Render());
        }

        /// <summary>Closes any active Waiting approval spinner when the MCP client disconnects.</summary>
        public void OnClientDisconnected()
        {
            if (_activity.CancelWaitingIfActive())
                _host.Post(manager => manager.Render());
        }

        /// <summary>"rvt-mcp is ready" in the first Revit session of the day; see <see cref="DailyReadyNotice"/>.</summary>
        public void ShowReadyOncePerDay(string host, bool mcpRunning)
        {
            if (!_ready.ShouldShow(mcpRunning, IsOwnerFrameUsable(), _isEnabled))
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(L.T("toast.connected.summary"), host);
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, DailyReadyNotice.Seconds, statusTextProvider: localize);
        }

        /// <summary>One-shot connection confirmation, independent of activity counters.</summary>
        public void OnClientConnected(string connectionInfo)
        {
            if (!_isEnabled())
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(
                L.T("toast.connected.title"),
                string.IsNullOrWhiteSpace(connectionInfo)
                    ? L.T("toast.connected.summary")
                    : L.T("toast.connected.summary") + " · " + connectionInfo);
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, 6, statusTextProvider: localize);
        }

        /// <summary>
        /// Shared Ribbon/Settings transition. Turning off clears activity first and
        /// then permits exactly one status card explaining the new state.
        /// </summary>
        public void OnToastEnabledChanged(bool enabled, bool persisted = true)
        {
            var resetRequestedRender = _activity.Reset();
            if (enabled)
            {
                Func<ActivityStatusText> localize = () => new ActivityStatusText(
                    StatusText("toast.status.enabled", "Toast notifications enabled"),
                    StatusSummary("toast.status.enabled.summary", "New activity will appear here.", persisted));
                var initial = localize();
                ShowStatus(initial.Title, initial.Body, 3, allowWhenDisabled: true, statusTextProvider: localize);
            }
            else
            {
                Func<ActivityStatusText> localize = () => new ActivityStatusText(
                    StatusText("toast.status.disabled", "Toast notifications disabled"),
                    StatusSummary("toast.status.disabled.summary", "New activity is hidden until toast notifications are enabled.", persisted));
                var initial = localize();
                ShowStatus(initial.Title, initial.Body, 3, allowWhenDisabled: true, statusTextProvider: localize);
            }
            // Reset may have claimed the coalescing slot before ShowStatus ran. A
            // single posted render still reads the post-toggle state via TakeRender.
            if (resetRequestedRender)
                _host.Post(manager => manager.Render());
        }

        /// <summary>
        /// Idling bridge for results parked while Revit is minimized or modal. The
        /// manager owns its timer; this method only flushes the pending phase.
        /// </summary>
        public void FlushPendingIfUsable()
        {
            if (_activity.FlushIfUsable(IsOwnerFrameUsable()))
                _host.Post(manager => manager.Render());
        }

        public void Shutdown()
        {
            _activity.Reset();
            _host.Shutdown();
        }

        private void Record(string title, string body, bool success, string imagePath, long durationMs, string reportId = null)
        {
            if (_activity.RecordResult(title, body, success, imagePath, IsOwnerFrameUsable(), durationMs, reportId))
                _host.Post(manager => manager.ScheduleRender());
        }

        private void ShowStatus(string title, string body, int seconds, bool allowWhenDisabled = false,
            Func<ActivityStatusText> statusTextProvider = null)
        {
            if (!allowWhenDisabled && !_isEnabled())
                return;
            if (_activity.ShowStatus(title, body, seconds, statusTextProvider))
                _host.Post(manager => manager.Render());
        }

        private static string StatusText(string key, string fallback)
        {
            var value = L.T(key);
            return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal)
                ? fallback
                : value;
        }

        private static string StatusSummary(string key, string fallback, bool persisted)
        {
            var summary = StatusText(key, fallback);
            if (persisted)
                return summary;

            var warning = StatusText(
                "toast.status.saveFailed",
                "Preference could not be saved; this session is still using the new state.");
            return summary + " · " + warning;
        }

        private bool IsOwnerFrameUsable()
        {
            var hwnd = _ownerHwnd;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return true;
            return IsWindowVisible(hwnd) && !IsIconic(hwnd) && IsWindowEnabled(hwnd);
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
    }
}
