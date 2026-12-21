using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Activity;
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
            var failed = new ReportNavigationResult { Outcome = ReportNavigationOutcome.Failed, Error = "external_event_rejected" };
            RecordNavigation(request, failed, 0, 0);
            Completed?.Invoke(this, failed);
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
            var failed = new ReportQuickPreviewResult
            {
                Outcome = ReportQuickPreviewOutcome.Failed,
                IsActive = _activePreviewReportId != null,
                ReportId = _activePreviewReportId,
                Error = "external_event_rejected"
            };
            RecordQuickPreview(request, failed, 0);
            QuickPreviewChanged?.Invoke(this, failed);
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
                result = new ReportNavigationResult
                {
                    Outcome = ReportNavigationOutcome.Failed,
                    Error = ex.GetType().Name + ": " + ex.Message
                };
            }
            var executeMs = clock.Elapsed.TotalMilliseconds;
            App.DebugLog("Reports navigation " + request.TraceId
                + ": report=" + (request.ReportId ?? "-")
                + "; source=" + (request.Source ?? "-")
                + "; queue_ms=" + queueMs.ToString("F1", CultureInfo.InvariantCulture)
                + "; execute_ms=" + executeMs.ToString("F1", CultureInfo.InvariantCulture)
                + "; outcome=" + result.Outcome
                + "; selected=" + result.SelectedCount
                + "; missing=" + result.MissingCount
                + (string.IsNullOrEmpty(result.ViewName) ? "" : "; view=" + result.ViewName)
                + (string.IsNullOrEmpty(result.Error) ? "" : "; error=" + result.Error));
            RecordNavigation(request, result, queueMs, executeMs);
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
                result = new ReportQuickPreviewResult
                {
                    Outcome = ReportQuickPreviewOutcome.Failed,
                    IsActive = _activePreviewReportId != null,
                    ReportId = _activePreviewReportId,
                    Error = ex.GetType().Name + ": " + ex.Message
                };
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
            var executeMs = clock.Elapsed.TotalMilliseconds;
            App.DebugLog("Reports quick-preview " + request.TraceId
                + ": report=" + (request.ReportId ?? "-")
                + "; mode=" + (request.RestoreOnly ? "restore" : "isolate")
                + "; execute_ms=" + executeMs.ToString("F1", CultureInfo.InvariantCulture)
                + "; outcome=" + result.Outcome
                + "; isolated=" + result.IsolatedCount
                + "; active=" + result.IsActive
                + (string.IsNullOrEmpty(result.Error) ? "" : "; error=" + result.Error));
            RecordQuickPreview(request, result, executeMs);
            QuickPreviewChanged?.Invoke(this, result);
        }

        private static void RecordNavigation(ReportNavigationRequest request, ReportNavigationResult result, double queueMs, double executeMs)
        {
            var targets = request?.Elements;
            var obj = new JObject
            {
                ["action"] = "link_navigate",
                ["outcome"] = result.Outcome.ToString(),
                ["selected_count"] = result.SelectedCount,
                ["missing_count"] = result.MissingCount,
                ["queue_ms"] = Math.Round(queueMs, 1),
                ["elapsed_ms"] = Math.Round(executeMs, 1)
            };
            if (!string.IsNullOrEmpty(request?.ReportId)) obj["report_id"] = request.ReportId;
            if (!string.IsNullOrEmpty(request?.Source)) obj["source"] = request.Source;
            if (request?.IsImported == true) obj["is_imported"] = true;
            if (request?.IsImported != true && !string.IsNullOrEmpty(request?.Label)) obj["label"] = request.Label;
            if (!string.IsNullOrEmpty(result.DocumentTitle)) obj["document"] = result.DocumentTitle;
            if (targets != null && targets.Count > 0)
            {
                obj["target_count"] = targets.Count;
                obj["target_ids"] = new JArray(targets.Where(e => e != null).Take(ReportActivityLog.MaxTargetIds).Select(e => e.Id));
            }
            if (request?.ViewHint != null) obj["view_hint_id"] = request.ViewHint.Id;
            if (request != null && !double.IsNaN(request.ZoomFactor) && !double.IsInfinity(request.ZoomFactor) && request.ZoomFactor > 0)
                obj["zoom_percent"] = (int)Math.Round(request.ZoomFactor * 100.0);
            if (!string.IsNullOrEmpty(result.ActiveViewBefore)) obj["active_view_before"] = result.ActiveViewBefore;
            if (!string.IsNullOrEmpty(result.ViewName)) obj["chosen_view"] = result.ViewName;
            if (result.ExpandedFromTypeIds != null && result.ExpandedFromTypeIds.Count > 0)
                obj["expanded_from_type_ids"] = new JArray(result.ExpandedFromTypeIds.Take(ReportActivityLog.MaxTargetIds));
            if (result.TypeExpansionTruncated) obj["type_expansion_truncated"] = true;
            if (!string.IsNullOrEmpty(result.Error)) obj["error"] = result.Error;
            if (result.ElementDiagnostics != null && result.ElementDiagnostics.Count > 0)
            {
                var arr = new JArray();
                foreach (var diag in result.ElementDiagnostics.Take(ReportActivityLog.MaxDiagnosticElements))
                {
                    var item = new JObject { ["id"] = diag.Id, ["found"] = diag.Found };
                    if (!string.IsNullOrEmpty(diag.ClrType)) item["clr_type"] = diag.ClrType;
                    if (!string.IsNullOrEmpty(diag.Category)) item["category"] = diag.Category;
                    if (!string.IsNullOrEmpty(diag.CategoryType)) item["category_type"] = diag.CategoryType;
                    if (diag.GroupId.HasValue) item["group_id"] = diag.GroupId.Value;
                    if (diag.AssemblyId.HasValue) item["assembly_id"] = diag.AssemblyId.Value;
                    if (diag.ViewSpecific.HasValue) item["view_specific"] = diag.ViewSpecific.Value;
                    if (diag.Graphic.HasValue) item["graphic"] = diag.Graphic.Value;
                    if (diag.VisibleInActiveView.HasValue) item["visible_in_active_view"] = diag.VisibleInActiveView.Value;
                    if (diag.PlacedInstances.HasValue) item["placed_instances"] = diag.PlacedInstances.Value;
                    arr.Add(item);
                }
                obj["elements"] = arr;
            }
            ReportActivityLog.Record(obj, AuthToken.RevitVersion);
        }

        private static void RecordQuickPreview(ReportQuickPreviewRequest request, ReportQuickPreviewResult result, double executeMs)
        {
            var obj = new JObject
            {
                ["action"] = "quick_preview",
                ["mode"] = request?.RestoreOnly == true ? "restore" : "isolate",
                ["outcome"] = result.Outcome.ToString(),
                ["isolated_count"] = result.IsolatedCount,
                ["missing_count"] = result.MissingCount,
                ["is_active"] = result.IsActive,
                ["elapsed_ms"] = Math.Round(executeMs, 1)
            };
            if (!string.IsNullOrEmpty(request?.ReportId)) obj["report_id"] = request.ReportId;
            if (request?.IsImported == true) obj["is_imported"] = true;
            if (!string.IsNullOrEmpty(result.DocumentTitle)) obj["document"] = result.DocumentTitle;
            if (!string.IsNullOrEmpty(result.ViewName)) obj["active_view"] = result.ViewName;
            if (request != null && !request.RestoreOnly && !double.IsNaN(request.ZoomFactor) && !double.IsInfinity(request.ZoomFactor) && request.ZoomFactor > 0)
                obj["zoom_percent"] = (int)Math.Round(request.ZoomFactor * 100.0);
            if (result.TargetCount > 0) obj["target_count"] = result.TargetCount;
            if (result.ExpandedCount > 0) obj["expanded_count"] = result.ExpandedCount;
            if (!string.IsNullOrEmpty(result.Error)) obj["error"] = result.Error;
            ReportActivityLog.Record(obj, AuthToken.RevitVersion);
        }

        public string GetName() => "Bimwright Reports navigation";

        public void Dispose()
        {
            _event?.Dispose();
            _event = null;
        }
    }
}
