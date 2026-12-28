using System;
using System.Threading.Tasks;
using RvtMcp.Plugin.Views.Update;

namespace RvtMcp.Plugin.Update
{
    /// <summary>
    /// Plugin glue for the update check. Nothing happens while MCP is off, whatever the reason (switched off in
    /// Revit, another MCP add-in, a failed start): someone who does not use rvt-mcp is not asked to update it.
    /// <see cref="OnIdling"/> runs on Revit's UI thread, starts the (cached, at most daily) GitHub check on a
    /// thread-pool thread once MCP is on, and shows the modeless notice at most once per session;
    /// <see cref="TriggerFromUi"/> allows a shorter-cooldown check when the user opens History or Reports.
    /// </summary>
    public sealed class UpdateNoticeCoordinator
    {
        private readonly Action<string> _log;
        private readonly Func<TimeSpan, Task<UpdateInfo>> _runCheck;
        private readonly Func<bool> _isDisabled;
        private readonly object _gate = new object();
        private Task<UpdateInfo> _check;
        private bool _started;
        private bool _disabled;
        private bool _shown;
        private UpdateNoticeWindow _window;

        public UpdateNoticeCoordinator(Action<string> log)
            : this(log, interval =>
            {
                var current = UpdateChecker.VersionOf(typeof(UpdateNoticeCoordinator).Assembly);
                return Task.Run(() => UpdateChecker.CheckAsync(current, checkInterval: interval));
            }, UpdateChecker.IsDisabled)
        {
        }

        internal UpdateNoticeCoordinator(Action<string> log, Func<TimeSpan, Task<UpdateInfo>> runCheck, Func<bool> isDisabled = null)
        {
            _log = log ?? (_ => { });
            _runCheck = runCheck;
            _isDisabled = isDisabled ?? UpdateChecker.IsDisabled;
        }

        /// <summary>
        /// Triggers a non-blocking update check with a shorter cooldown (4 h)
        /// when the user opens History or Reports, unless MCP is off, a notice was
        /// already shown in this session or a check is already running.
        /// </summary>
        public void TriggerFromUi(bool mcpRunning)
        {
            if (!mcpRunning || !_started) return;
            StartCheck(UpdateChecker.InteractiveCheckInterval);
        }

        private void StartCheck(TimeSpan interval)
        {
            lock (_gate)
            {
                if (_disabled || _shown || (_check != null && !_check.IsCompleted)) return;
                if (_isDisabled())
                {
                    _disabled = true;
                    _log("UpdateCheck: disabled by configuration");
                    return;
                }
                _check = _runCheck(interval);
            }
        }

        public void OnIdling(IntPtr ownerHwnd, bool mcpRunning)
        {
            if (!mcpRunning || _disabled || _shown || ownerHwnd == IntPtr.Zero) return;
            if (!_started)
            {
                _started = true;
                _disabled = _isDisabled();
                if (_disabled) _log("UpdateCheck: disabled by configuration (" + UpdateChecker.DisableEnvVar + " or disableUpdateCheck)");
                else StartCheck(UpdateChecker.CheckInterval);
                return;
            }
            Task<UpdateInfo> completed;
            lock (_gate)
            {
                if (_check == null || !_check.IsCompleted) return;
                completed = _check;
                _check = null;
            }
            try
            {
                var info = completed.Status == TaskStatus.RanToCompletion ? completed.Result : null;
                if (info == null || info.IsSkipped) return;
                _shown = true;
                _log("UpdateCheck: " + info.LatestVersion + " available (running " + info.CurrentVersion + ")");
                _window = new UpdateNoticeWindow(info);
                new System.Windows.Interop.WindowInteropHelper(_window).Owner = ownerHwnd;
                _window.Closed += (_, __) => _window = null;
                _window.Show();
            }
            catch (Exception ex)
            {
                _log("UpdateCheck: notice failed: " + ex.Message);
            }
        }

        public void Shutdown()
        {
            try { _window?.Close(); } catch { }
            _window = null;
        }
    }
}
