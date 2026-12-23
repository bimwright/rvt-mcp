using System;
using Autodesk.Revit.UI;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin
{
    public class IdlingUpdater
    {
        private readonly RibbonResult _ribbon;
        private readonly Views.Toast.McpToastNotifier _toastNotifier;
        private DateTime _lastUpdate = DateTime.MinValue;
        private bool _lastRunning;
        private bool _wasClientConnected;
        private int _lastCount;
        private bool _lastToastEnabled;
        private int _lastLocVersion = -1;

        public IdlingUpdater(RibbonResult ribbon, Views.Toast.McpToastNotifier toastNotifier = null)
        {
            _ribbon = ribbon;
            _toastNotifier = toastNotifier;
        }

        public void Update(bool isRunning, ITransportServer transport, McpSessionLog sessionLog, bool toastEnabled)
        {
            if (_ribbon == null) return;

            var now = DateTime.Now;
            if ((now - _lastUpdate).TotalMilliseconds < 1000) return;
            _lastUpdate = now;
            Reports.Revit.ReportsModule.RefreshHostStatus();
            RibbonSetup.EnsureReportsStackIcons();

            // Toasts held while the frame was minimized/modal flush here.
            _toastNotifier?.FlushPendingIfUsable();

            // Toast title ("Revit 2027") so parallel gateways and Revit processes
            // serving different agents are distinguishable.
            var year = AuthToken.RevitVersion;
            var host = string.IsNullOrEmpty(year)
                ? Views.BrandAssets.HostName
                : Views.BrandAssets.HostName + " " + year;
            _toastNotifier?.SetInstanceInfo(host);
            _toastNotifier?.ShowReadyOncePerDay(host, isRunning);

            // Rising edge: first client attach (and each re-attach) confirms
            // the agent↔plugin wire end-to-end.
            var connected = isRunning && transport != null && transport.IsClientConnected;
            if (connected && !_wasClientConnected)
                _toastNotifier?.OnClientConnected(transport.ConnectionInfo);
            _wasClientConnected = connected;

            var count = sessionLog?.Count ?? 0;

            // Language change (Settings command or override-file hot reload) forces a
            // full text refresh even when running/count/toast flags are unchanged.
            var locVersion = L.Version;
            var locChanged = locVersion != _lastLocVersion;
            if (locChanged) _lastLocVersion = locVersion;

            // Only update UI if state changed
            if (locChanged || isRunning != _lastRunning)
            {
                _lastRunning = isRunning;
                ApplyToggleState(isRunning, transport);
            }
            else if (isRunning)
            {
                // Update tooltip for client/lastCmd changes even if running state didn't change
                _ribbon.ToggleButton.ToolTip = RunningTooltip(transport);
            }

            if (locChanged || count != _lastCount)
            {
                _lastCount = count;
                _ribbon.HistoryButton.ItemText = L.T("ribbon.history.text", ("count", count));
                _ribbon.HistoryButton.ToolTip = L.T("ribbon.history.tooltip");
            }

            if (_ribbon.ToastButton != null && (locChanged || toastEnabled != _lastToastEnabled))
            {
                _lastToastEnabled = toastEnabled;
                _ribbon.ToastButton.ItemText = L.T("ribbon.toast.text");
                if (toastEnabled)
                {
                    _ribbon.ToastButton.LargeImage = IconGenerator.ToastOn32;
                    _ribbon.ToastButton.Image = IconGenerator.ToastOn16;
                    _ribbon.ToastButton.ToolTip = L.T("ribbon.toast.tooltip.enabled");
                }
                else
                {
                    _ribbon.ToastButton.LargeImage = IconGenerator.ToastOff32;
                    _ribbon.ToastButton.Image = IconGenerator.ToastOff16;
                    _ribbon.ToastButton.ToolTip = L.T("ribbon.toast.tooltip.disabled");
                }
            }

            if (locChanged)
            {
                if (_ribbon.ReportsButton != null)
                {
                    _ribbon.ReportsButton.ItemText = L.T("ribbon.reports.text");
                    _ribbon.ReportsButton.ToolTip = L.T("ribbon.reports.tooltip");
                }
                if (_ribbon.BakeInboxButton != null)
                {
                    _ribbon.BakeInboxButton.ItemText = L.T("ribbon.bakeInbox.text");
                    _ribbon.BakeInboxButton.ToolTip = L.T("ribbon.bakeInbox.tooltip");
                }
                if (_ribbon.SettingsButton != null)
                {
                    _ribbon.SettingsButton.ItemText = L.T("ribbon.settings.text");
                    _ribbon.SettingsButton.ToolTip = L.T("ribbon.settings.tooltip");
                }
                if (_ribbon.LanguageButton != null)
                {
                    _ribbon.LanguageButton.ItemText = Views.Settings.InvariantLanguageText.RibbonCaption;
                    _ribbon.LanguageButton.ToolTip = L.T("ribbon.language.tooltip");
                }
                // Baked-tool button labels are user-authored — verbatim, not localized.
            }
        }

        private void ApplyToggleState(bool isRunning, ITransportServer transport)
        {
            var btn = _ribbon.ToggleButton;
            if (isRunning)
            {
                btn.ItemText = L.T("ribbon.toggle.text.running");
                btn.LargeImage = IconGenerator.McpOn32;
                btn.Image = IconGenerator.McpOn16;
                btn.ToolTip = RunningTooltip(transport);
            }
            else
            {
                btn.ItemText = L.T("ribbon.toggle.text.stopped");
                btn.LargeImage = IconGenerator.McpOff32;
                btn.Image = IconGenerator.McpOff16;
                btn.ToolTip = L.T("ribbon.toggle.tooltip.stopped");
            }
        }

        private static string RunningTooltip(ITransportServer transport)
        {
            var client = transport.IsClientConnected
                ? L.T("ribbon.toggle.client.connected")
                : L.T("ribbon.toggle.client.waiting");
            var lastCmd = transport.LastCommandTime?.ToString("HH:mm:ss")
                ?? L.T("ribbon.toggle.lastCmd.none");
            return L.T("ribbon.toggle.tooltip.running",
                ("connectionInfo", transport.ConnectionInfo),
                ("client", client),
                ("lastCmd", lastCmd));
        }

    }
}
