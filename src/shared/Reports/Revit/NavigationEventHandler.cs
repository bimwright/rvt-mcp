using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtMcp.Plugin.Reports.Navigation;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Revit
{
    /// <summary>
    /// Link clicks and Quick Preview toggles reach Revit through the module's own ExternalEvent, never the MCP
    /// command queue: no History entry, failure scope or change capture. Only the newest click waits; an older one is dropped.
    /// </summary>
    internal sealed class NavigationEventHandler : INavigationService, IExternalEventHandler, IDisposable
    {
        private readonly LatestRequestSlot<ReportNavigationRequest> _pendingNav = new LatestRequestSlot<ReportNavigationRequest>();
        private readonly LatestRequestSlot<ReportQuickPreviewRequest> _pendingPreview = new LatestRequestSlot<ReportQuickPreviewRequest>();
        private ExternalEvent _event;
        private long _nextTraceId;
        private string _activePreviewReportId;
        private ElementId _activePreviewViewId;

        /// <summary>Must run in a valid API context (add-in startup).</summary>
        public NavigationEventHandler()
        {
            _event = ExternalEvent.Create(this);
        }

        public event EventHandler<ReportNavigationRequest> Started;
        public event EventHandler<ReportNavigationResult> Completed;
        public event EventHandler<ReportQuickPreviewResult> QuickPreviewChanged;

        public void Navigate(ReportNavigationRequest request)
        {
            var externalEvent = _event;
            if (request == null || externalEvent == null) return;
            request.TraceId = Interlocked.Increment(ref _nextTraceId);
            request.QueuedTimestamp = Stopwatch.GetTimestamp();
            _pendingNav.Put(request);
            Started?.Invoke(this, request);
            if (TryRaise(externalEvent, request.TraceId, "navigation")) return;
            _pendingNav.Take();
            Completed?.Invoke(this, new ReportNavigationResult { Outcome = ReportNavigationOutcome.Failed });
        }

        public void ToggleQuickPreview(ReportQuickPreviewRequest request)
        {
            var externalEvent = _event;
            if (request == null || externalEvent == null) return;
            request.TraceId = Interlocked.Increment(ref _nextTraceId);
            request.QueuedTimestamp = Stopwatch.GetTimestamp();
            _pendingPreview.Put(request);
            if (TryRaise(externalEvent, request.TraceId, "quick-preview")) return;
            _pendingPreview.Take();
            QuickPreviewChanged?.Invoke(this, new ReportQuickPreviewResult { Outcome = ReportQuickPreviewOutcome.Failed, IsActive = _activePreviewReportId != null, ReportId = _activePreviewReportId });
        }

        /// <summary>Called on Revit UI thread when active view changes or window activates to keep toggle synced with Revit's real Temporary Hide/Isolate state.</summary>
        internal void SyncExternalViewState(View activeView)
        {
            if (_activePreviewReportId == null) return;
            var stillActive = false;
            try
            {
                stillActive = activeView != null && _activePreviewViewId != null
                    && activeView.Id == _activePreviewViewId && activeView.IsTemporaryHideIsolateActive();
            }
            catch { stillActive = false; }
            if (stillActive) return;
            _activePreviewReportId = null;
            _activePreviewViewId = null;
            QuickPreviewChanged?.Invoke(this, new ReportQuickPreviewResult
            {
                Outcome = ReportQuickPreviewOutcome.Restored,
                IsActive = false,
                Silent = true
            });
        }

        private static bool TryRaise(ExternalEvent externalEvent, long traceId, string kind)
        {
            try
            {
                var raised = externalEvent.Raise();
                if (raised == ExternalEventRequest.Accepted || raised == ExternalEventRequest.Pending) return true;
                App.DebugLog("Reports " + kind + " " + traceId + ": event request " + raised);
            }
            catch (Exception ex) { App.DebugLog("Reports: cannot request " + kind + ": " + ex.Message); }
            return false;
        }

        public void Execute(UIApplication app)
        {
            var preview = _pendingPreview.Take();
            if (preview != null) ExecutePreview(app, preview);

            var nav = _pendingNav.Take();
            if (nav != null) ExecuteNavigation(app, nav);
        }

        private void ExecuteNavigation(UIApplication app, ReportNavigationRequest request)
        {
            var queueMs = (Stopwatch.GetTimestamp() - request.QueuedTimestamp) * 1000.0 / Stopwatch.Frequency;
            var clock = Stopwatch.StartNew();
            ReportNavigationResult result;
            try { result = ElementNavigator.Navigate(app, request); }
            catch (Exception ex)
            {
                App.DebugLog("Reports: navigation failed: " + ex);
                result = new ReportNavigationResult { Outcome = ReportNavigationOutcome.Failed };
            }
            App.DebugLog("Reports navigation " + request.TraceId + ": queue_ms=" + queueMs.ToString("F1", CultureInfo.InvariantCulture)
                + "; execute_ms=" + clock.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture) + "; outcome=" + result.Outcome);
            Completed?.Invoke(this, result);
            SyncExternalViewState(app?.ActiveUIDocument?.ActiveView);
        }

        private void ExecutePreview(UIApplication app, ReportQuickPreviewRequest request)
        {
            var clock = Stopwatch.StartNew();
            ReportQuickPreviewResult result;
            try { result = ElementNavigator.ToggleQuickPreview(app, request); }
            catch (Exception ex)
            {
                App.DebugLog("Reports: quick preview failed: " + ex);
                result = new ReportQuickPreviewResult { Outcome = ReportQuickPreviewOutcome.Failed, IsActive = _activePreviewReportId != null, ReportId = _activePreviewReportId };
            }
            if (result.IsActive)
            {
                _activePreviewReportId = result.ReportId;
                _activePreviewViewId = app?.ActiveUIDocument?.ActiveView?.Id;
            }
            else if (result.Outcome == ReportQuickPreviewOutcome.Restored || result.Outcome == ReportQuickPreviewOutcome.NotMatched || !result.IsActive)
            {
                _activePreviewReportId = null;
                _activePreviewViewId = null;
            }
            App.DebugLog("Reports quick-preview " + request.TraceId + ": execute_ms=" + clock.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)
                + "; outcome=" + result.Outcome + "; active=" + result.IsActive);
            QuickPreviewChanged?.Invoke(this, result);
        }

        public string GetName() => "Bimwright Reports navigation";

        public void Dispose()
        {
            _event?.Dispose();
            _event = null;
        }
    }
}
