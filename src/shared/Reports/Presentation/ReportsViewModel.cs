using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Presentation;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    public enum ReportFilter { ActiveModel, All }
    public enum DisplayMode { Wide, Compact }
    public enum ReportStatusTone { Neutral, Success, Warning, Error }

    public sealed class ReportListUpdateEventArgs : EventArgs
    {
        public ReportListUpdateEventArgs(bool fromRefresh) { FromRefresh = fromRefresh; }
        public bool FromRefresh { get; }
    }

    public sealed class ReportsViewModel : ObservableObject, IDisposable
    {
        private readonly IReportsRuntime _runtime;
        private readonly INavigationService _navigation;
        private readonly Action<ReportActivityEvent> _onActivity;
        private readonly object _gate = new object();
        private readonly List<ReportListItemViewModel> _all = new List<ReportListItemViewModel>();
        private readonly HashSet<TaskCompletionSource<bool>> _pendingPosts = new HashSet<TaskCompletionSource<bool>>();
        private bool _loading, _pending, _rebuildingVisible;
        private volatile bool _windowVisible = true;
        private bool _activeDirty, _dirty, _firstLoadDone;
        private volatile bool _disposed;
        private long _generation;
        private Task _refreshTask;
        private string _pendingReportId;
        private string _pendingAttachmentId;
        private bool _pendingOpenLightbox;
        private string _lastTriedLoadById;
        private long _pendingLoadByIdVersion;
        private AgentReport _pinnedByIdReport;
        private bool _isLightboxOpen;
        private int _lightboxIndex = -1;
        private ReportAttachmentViewModel _lightboxAttachment;
        private string _selectionTrigger;
        private ReportFilter _filter = ReportFilter.ActiveModel;
        private DisplayMode _mode;
        private ReportListItemViewModel _selectedReport;
        private ReportDetailViewModel _selectedDetail;
        private bool _deleteConfirmation, _compactChangesExpanded, _navigationPending, _statusOffersAgentPrompt, _revealKeepsStatus;
        private int _zoomPercent = ReportsZoomScale.Default;
        private string _activePreviewReportId;
        private string _statusText = "";
        private ReportStatusTone _statusTone;
        private int _statusSequence;
        private DateTime _calendarDate;
        private TimeZoneInfo _calendarZone;
        private int _calendarLanguageVersion;

        public ReportsViewModel(IReportsRuntime runtime, INavigationService navigation, DisplayMode initialMode,
            Action<ReportActivityEvent> onActivity = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _onActivity = onActivity;
            _mode = initialMode;
            Reports = new ObservableCollection<ReportListItemViewModel>();
            DeleteCommand = new RelayCommand(Delete, () => !_disposed && SelectedReport != null);
            QuickPreviewCommand = new RelayCommand(ToggleQuickPreview, () => CanQuickPreview);
            ShareCommand = new RelayCommand(() => ShareRequested?.Invoke(this, EventArgs.Empty), () => !_disposed && SelectedReport != null);
            CopyAgentPromptCommand = new RelayCommand(CopyAgentPrompt, () => CanOfferAgentRebind);
            ImportCommand = new RelayCommand(() => ImportRequested?.Invoke(this, EventArgs.Empty), () => !_disposed);
            LightboxPrevCommand = new RelayCommand(PrevLightbox, () => CanLightboxPrev);
            LightboxNextCommand = new RelayCommand(NextLightbox, () => CanLightboxNext);
            LightboxCloseCommand = new RelayCommand(() => CloseLightbox("user"), () => !_disposed && _isLightboxOpen);
            runtime.ReportsChanged += OnReportsChanged;
            runtime.ActiveDocumentChanged += OnActiveDocumentChanged;
            runtime.HostStatusChanged += OnHostStatusChanged;
            navigation.Started += OnNavigationStarted;
            navigation.Completed += OnNavigationCompleted;
            navigation.QuickPreviewChanged += OnQuickPreviewChanged;
        }

        public ObservableCollection<ReportListItemViewModel> Reports { get; }
        public event EventHandler<ReportListUpdateEventArgs> ListUpdating;
        public event EventHandler<ReportListUpdateEventArgs> ListUpdated;
        public event EventHandler RevealRequested;
        /// <summary>Raised when the window hides so retained WPF bitmap caches and image sources can be released immediately.</summary>
        public event EventHandler MediaCacheClearRequested;
        public RelayCommand DeleteCommand { get; }
        public RelayCommand QuickPreviewCommand { get; }
        public RelayCommand LightboxPrevCommand { get; }
        public RelayCommand LightboxNextCommand { get; }
        public RelayCommand LightboxCloseCommand { get; }
        /// <summary>Opens the Share dialog for the selected report (the window owns the dialog).</summary>
        public RelayCommand ShareCommand { get; }
        public event EventHandler ShareRequested;
        /// <summary>Opens the file picker for Import (the window owns the dialog); always available (RC-UI-02).</summary>
        public RelayCommand ImportCommand { get; }
        public event EventHandler ImportRequested;
        /// <summary>Copies the re-link prompt for the selected imported report (RC-AGT-01).</summary>
        public RelayCommand CopyAgentPromptCommand { get; }
        /// <summary>The bundled skill the copied prompt names (RC-AGT-02).</summary>
        public const string RebindSkillName = "revit-rebind-shared-report";
        /// <summary>Files read from one Import or drop; the rest are counted as skipped (RC-UI-02).</summary>
        public const int MaxImportFiles = 20;
        /// <summary>The import started last, or a completed task (tests await it).</summary>
        internal Task PendingImport { get; private set; } = Task.CompletedTask;
        /// <summary>The export started last, or a completed task (tests await it).</summary>
        internal Task PendingExport { get; private set; } = Task.CompletedTask;
        /// <summary>The "From" name the Share dialog starts with.</summary>
        public string SharedBy => _runtime.SharedBy ?? "";
        public string ShareFileName => _runtime.ShareFileName(SelectedReport?.Report);
        /// <summary>Default .bwreport file name for a specific report snapshot (RC-SHR-02).</summary>
        public string ShareFileNameFor(AgentReport report) => _runtime.ShareFileName(report);
        /// <summary>Banner for an imported report that matches no open model by name; null when there is nothing to say.</summary>
        public string RebindBannerText => _selectedDetail?.RebindBannerText(_runtime.ActiveDocument);
        /// <summary>The status line offers the Copy prompt button (an imported report's elements were not found).</summary>
        public bool StatusOffersAgentPrompt => _statusOffersAgentPrompt;
        private bool CanOfferAgentRebind => !_disposed && _selectedDetail != null && _selectedDetail.IsImported && _selectedDetail.Links.Count > 0;
        /// <summary>The background delete started by the last confirmed Delete, if any (tests await it).</summary>
        internal Task PendingDelete { get; private set; } = Task.CompletedTask;
        /// <summary>The background load-by-ID lookup started for a report outside the top 500, if any (tests await it).</summary>
        internal Task PendingLoadById { get; private set; } = Task.CompletedTask;
        /// <summary>The refresh running now, or a completed task (tests await it).</summary>
        internal Task PendingRefresh { get { lock (_gate) return _loading ? _refreshTask : Task.CompletedTask; } }

        public bool IsWindowVisible => _windowVisible;
        internal IReportMediaRuntime MediaRuntime => _runtime as IReportMediaRuntime;

        public bool IsLightboxOpen => _isLightboxOpen;
        public ReportAttachmentViewModel LightboxAttachment => _lightboxAttachment;
        public int LightboxIndex => _lightboxIndex;
        public int LightboxCount => _selectedDetail?.Attachments?.Count ?? 0;
        public bool CanLightboxPrev => !_disposed && _isLightboxOpen && _lightboxIndex > 0;
        public bool CanLightboxNext => !_disposed && _isLightboxOpen && _lightboxIndex >= 0 && _lightboxIndex < LightboxCount - 1;

        public void OpenLightbox(int index, string trigger = "user")
        {
            if (_disposed || !_windowVisible || _selectedDetail == null || _selectedDetail.Attachments == null) return;
            if (index < 0 || index >= _selectedDetail.Attachments.Count) return;
            var attachment = _selectedDetail.Attachments[index];
            _isLightboxOpen = true;
            _lightboxIndex = index;
            _lightboxAttachment = attachment;
            RaiseLightboxStateChanged();
            EmitActivity(new ReportActivityEvent
            {
                Action = "lightbox_opened",
                ReportId = _selectedDetail.Report.ReportId,
                AttachmentId = attachment.Id,
                IsImported = _selectedDetail.IsImported,
                Trigger = string.IsNullOrWhiteSpace(trigger) ? "user" : trigger
            });
        }

        public void OpenLightboxById(string attachmentId, string trigger = "user")
        {
            if (_disposed) return;
            if (_selectedDetail == null || _selectedDetail.Attachments == null || string.IsNullOrWhiteSpace(attachmentId))
            {
                CloseLightbox("attachment_not_found");
                return;
            }
            var targetId = attachmentId.Trim();
            for (var i = 0; i < _selectedDetail.Attachments.Count; i++)
            {
                if (string.Equals(_selectedDetail.Attachments[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    OpenLightbox(i, trigger);
                    return;
                }
            }
            CloseLightbox("attachment_not_found");
        }

        public void CloseLightbox(string trigger = "user")
        {
            if (!_isLightboxOpen) return;
            var reportId = _selectedDetail?.Report?.ReportId;
            var isImported = _selectedDetail?.IsImported == true;
            var attachmentId = _lightboxAttachment?.Id;
            _isLightboxOpen = false;
            _lightboxIndex = -1;
            _lightboxAttachment = null;
            RaiseLightboxStateChanged();
            if (!_disposed)
            {
                EmitActivity(new ReportActivityEvent
                {
                    Action = "lightbox_closed",
                    ReportId = reportId,
                    AttachmentId = attachmentId,
                    IsImported = isImported,
                    Trigger = string.IsNullOrWhiteSpace(trigger) ? "user" : trigger
                });
            }
        }

        public void PrevLightbox()
        {
            if (!CanLightboxPrev) return;
            OpenLightbox(_lightboxIndex - 1, "lightbox_nav");
        }

        public void NextLightbox()
        {
            if (!CanLightboxNext) return;
            OpenLightbox(_lightboxIndex + 1, "lightbox_nav");
        }

        private void RaiseLightboxStateChanged()
        {
            OnPropertyChanged(nameof(IsLightboxOpen));
            OnPropertyChanged(nameof(LightboxAttachment));
            OnPropertyChanged(nameof(LightboxIndex));
            OnPropertyChanged(nameof(LightboxCount));
            OnPropertyChanged(nameof(CanLightboxPrev));
            OnPropertyChanged(nameof(CanLightboxNext));
            LightboxPrevCommand.RaiseCanExecuteChanged();
            LightboxNextCommand.RaiseCanExecuteChanged();
            LightboxCloseCommand.RaiseCanExecuteChanged();
        }
        internal void InitializeZoomPercent(int percent)
        {
            SetProperty(ref _zoomPercent, ReportsZoomScale.Normalize(percent), nameof(ZoomPercent));
        }

        public int ZoomPercent
        {
            get => _zoomPercent;
            set
            {
                var normalized = ReportsZoomScale.Normalize(value);
                if (!SetProperty(ref _zoomPercent, normalized)) return;
                EmitActivity(new ReportActivityEvent { Action = "zoom_changed", ZoomPercent = normalized });
            }
        }
        public bool IsQuickPreviewActive =>
            _activePreviewReportId != null && string.Equals(_activePreviewReportId, SelectedReport?.ReportId, StringComparison.Ordinal);
        public bool CanQuickPreview =>
            !_disposed && SelectedDetail != null && (IsQuickPreviewActive || TryCollectLiveChanges(SelectedDetail, out _, out _));
        public string QuickPreviewTooltip
        {
            get
            {
                if (IsQuickPreviewActive) return L.T("reports.preview.restore");
                if (SelectedDetail == null || !SelectedDetail.Changes.HasData
                    || SelectedDetail.Changes.AddedCount + SelectedDetail.Changes.ModifiedCount == 0)
                    return L.T("reports.preview.noChanges");
                if (!TryCollectLiveChanges(SelectedDetail, out _, out _))
                    return L.T("reports.preview.otherModel");
                return L.T("reports.preview.isolate");
            }
        }
        public int StatusSequence => _statusSequence;
        internal ReportReadingPosition CompactReadingPosition { get; set; }
        internal ReportReadingPosition WideReadingPosition { get; set; }
        public ReportHostStatus HostStatus => _runtime.HostStatus;
        private void OnHostStatusChanged(object sender, EventArgs e) => _runtime.Post(() =>
        {
            if (!_disposed) OnPropertyChanged(nameof(HostStatus));
        });
        public ReportFilter Filter
        {
            get => _filter;
            set
            {
                if (!SetProperty(ref _filter, value)) return;
                CancelDelete();
                RebuildVisible();
                EmitActivity(new ReportActivityEvent { Action = "filter_changed", Filter = value.ToString() });
            }
        }
        public DisplayMode Mode
        {
            get => _mode;
            set
            {
                if (!SetProperty(ref _mode, value)) return;
                CancelDelete();
                if (_mode == DisplayMode.Wide && SelectedReport == null && Reports.Count > 0)
                    SetSelection(Reports[0]);
                EmitActivity(new ReportActivityEvent { Action = "mode_changed", Mode = value.ToString() });
            }
        }
        public ReportListItemViewModel SelectedReport
        {
            get => _selectedReport;
            set
            {
                if (_rebuildingVisible) return;
                if (value != null && !Reports.Contains(value)) return;
                if (value == null && Mode == DisplayMode.Wide && Reports.Count > 0) value = Reports[0];
                _revealKeepsStatus = false;
                _selectionTrigger = "user";
                try { SetSelection(value); }
                finally { _selectionTrigger = null; }
                CompactReadingPosition = WideReadingPosition = null;
                if (value != null) RevealRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        public ReportDetailViewModel SelectedDetail => _selectedDetail;
        internal Newtonsoft.Json.Linq.JObject LoadHistory(string reportId, int callOffset, int elementOffset)
        {
            var page = _runtime.LoadHistory(reportId, callOffset, elementOffset);
            EmitActivity(new ReportActivityEvent
            {
                Action = "history_loaded",
                ReportId = reportId,
                CallOffset = callOffset,
                ElementOffset = elementOffset,
                Status = page?.Value<string>("status")
            });
            return page;
        }
        public bool IsDeleteConfirmationPending => _deleteConfirmation;
        public string DeleteLabel => L.T(_deleteConfirmation ? "reports.delete.confirm" : "reports.delete.button");
        public bool CompactChangesExpanded
        {
            get => _compactChangesExpanded;
            set => SetProperty(ref _compactChangesExpanded, value);
        }
        public string StatusText => _statusText;
        public ReportStatusTone StatusTone => _statusTone;
        /// <summary>No list has been loaded yet, so an empty one says nothing about the reports.</summary>
        public bool IsLoading => !_firstLoadDone;
        public string EmptyText => Filter == ReportFilter.ActiveModel && _runtime.ActiveDocument == null
            ? L.T("reports.empty.noActiveDocument")
            : _all.Count == 0 ? L.T("reports.empty.noReports")
            : Filter == ReportFilter.ActiveModel ? L.T("reports.empty.noModelReports") : L.T("reports.empty.noReports");

        public Task RefreshAsync()
        {
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _generation++;
                if (_loading)
                {
                    _pending = true;
                    return _refreshTask;
                }
                _loading = true;
                _refreshTask = Task.Run(RefreshLoopAsync);
                return _refreshTask;
            }
        }

        private async Task RefreshLoopAsync()
        {
            while (true)
            {
                long generation;
                string pinnedId;
                lock (_gate)
                {
                    generation = _generation;
                    _pending = false;
                    pinnedId = _pinnedByIdReport?.ReportId;
                }
                IReadOnlyList<AgentReport> loaded = null;
                AgentReport refreshedPinned = null;
                var queriedPinned = false;
                Exception error = null;
                try
                {
                    loaded = _runtime.LoadReports();
                    if (!string.IsNullOrEmpty(pinnedId)
                        && _runtime is IReportMediaRuntime mediaRuntime
                        && (loaded == null || !loaded.Any(r => r != null && string.Equals(r.ReportId, pinnedId, StringComparison.OrdinalIgnoreCase))))
                    {
                        try
                        {
                            refreshedPinned = mediaRuntime.LoadReportById(pinnedId);
                            queriedPinned = true;
                        }
                        catch
                        {
                            // Transient read error: retain existing pinned snapshot until next refresh.
                        }
                    }
                }
                catch (Exception ex) { error = ex; }
                try
                {
                    await PostAsync(() =>
                    {
                        lock (_gate)
                        {
                            if (_disposed || generation != _generation) return;
                            if (!_windowVisible)
                            {
                                _dirty = true;
                                return;
                            }
                            if (!_firstLoadDone)
                            {
                                _firstLoadDone = true;
                                OnPropertyChanged(nameof(IsLoading));
                            }
                            if (error != null) { SetStatus(L.T("reports.status.loadFailed"), ReportStatusTone.Error); return; }
                            // An unchanged report keeps its view models, so a reload does not reset what the user is reading.
                            var previous = new Dictionary<string, ReportListItemViewModel>(StringComparer.Ordinal);
                            foreach (var item in _all)
                                if (item.ReportId != null && !previous.ContainsKey(item.ReportId)) previous.Add(item.ReportId, item);
                            _all.Clear();
                            foreach (var report in loaded ?? new AgentReport[0])
                            {
                                if (report == null) continue;
                                if (report.ReportId != null && previous.TryGetValue(report.ReportId, out var kept)
                                    && string.Equals(kept.Report.UpdatedUtc, report.UpdatedUtc, StringComparison.Ordinal)
                                    && string.Equals(kept.Report.Share?.ImportedUtc, report.Share?.ImportedUtc, StringComparison.Ordinal)
                                    && AttachmentsUnchanged(kept.Report.Attachments, report.Attachments))
                                {
                                    previous.Remove(report.ReportId);
                                    _all.Add(kept);
                                }
                                else _all.Add(new ReportListItemViewModel(report, () => _runtime.ActiveDocument, () => _runtime.Now));
                            }
                            if (queriedPinned && string.Equals(_pinnedByIdReport?.ReportId, pinnedId, StringComparison.OrdinalIgnoreCase))
                                _pinnedByIdReport = refreshedPinned;
                            if (_pinnedByIdReport != null
                                && _all.Any(r => string.Equals(r.ReportId, _pinnedByIdReport.ReportId, StringComparison.OrdinalIgnoreCase)))
                                _pinnedByIdReport = null;
                            if (_pinnedByIdReport != null
                                && (string.Equals(_selectedReport?.ReportId, _pinnedByIdReport.ReportId, StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(_pendingReportId, _pinnedByIdReport.ReportId, StringComparison.OrdinalIgnoreCase)))
                            {
                                if (_pinnedByIdReport.ReportId != null && previous.TryGetValue(_pinnedByIdReport.ReportId, out var keptPinned)
                                    && string.Equals(keptPinned.Report.UpdatedUtc, _pinnedByIdReport.UpdatedUtc, StringComparison.Ordinal)
                                    && string.Equals(keptPinned.Report.Share?.ImportedUtc, _pinnedByIdReport.Share?.ImportedUtc, StringComparison.Ordinal)
                                    && AttachmentsUnchanged(keptPinned.Report.Attachments, _pinnedByIdReport.Attachments))
                                    _all.Add(keptPinned);
                                else
                                    _all.Add(new ReportListItemViewModel(_pinnedByIdReport, () => _runtime.ActiveDocument, () => _runtime.Now));
                            }
                            RebuildVisible(true);
                        }
                    }).ConfigureAwait(false);
                }
                catch
                {
                    lock (_gate) { _loading = false; }
                    throw;
                }
                lock (_gate)
                {
                    if (!_disposed && _pending) continue;
                    _loading = false;
                    return;
                }
            }
        }

        /// <summary>
        /// Runs <paramref name="action"/> on the UI thread. The task also ends (without running the action) when the
        /// runtime refuses the post or the view model is disposed, so a refresh never waits on a dispatcher that has
        /// shut down (RC-PRF-06a).
        /// </summary>
        private Task PostAsync(Action action)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _pendingPosts.Add(completion);
            }
            bool queued;
            try
            {
                queued = _runtime.Post(() =>
                {
                    try { action(); completion.TrySetResult(true); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    finally { lock (_gate) _pendingPosts.Remove(completion); }
                });
            }
            catch
            {
                lock (_gate) _pendingPosts.Remove(completion);
                throw;
            }
            if (!queued)
            {
                lock (_gate) _pendingPosts.Remove(completion);
                completion.TrySetResult(false);
            }
            return completion.Task;
        }

        /// <summary>
        /// The window tells the view model when it is hidden or shown. While hidden, folder and active-model events
        /// only mark the list stale; showing the window applies them with one refresh (RC-PRF-02).
        /// </summary>
        public void SetWindowVisible(bool visible)
        {
            if (_disposed) return;
            _windowVisible = visible;
            if (!visible)
            {
                CloseLightbox("window_hidden");
                MediaCacheClearRequested?.Invoke(this, EventArgs.Empty);
                return;
            }
            if (_dirty)
            {
                _dirty = false;
                _lastTriedLoadById = null;
            }
            if (_activeDirty)
            {
                _activeDirty = false;
                foreach (var item in _all) item.UpdateActiveDocument();
                _selectedDetail?.UpdateActiveDocument();
                OnPropertyChanged(nameof(RebindBannerText));
                RaiseQuickPreviewStateChanged();
            }
            _ = RefreshAsync();
        }

        public void SelectReport(ReportListItemViewModel report)
        {
            if (Mode == DisplayMode.Compact && report != null && ReferenceEquals(report, SelectedReport)) SelectedReport = null;
            else SelectedReport = report;
        }

        public void ShowReport(string reportId, string attachmentId = null, bool openLightbox = false)
        {
            if (_disposed || string.IsNullOrEmpty(reportId)) return;
            var normalizedAttachmentId = string.IsNullOrWhiteSpace(attachmentId) ? null : attachmentId.Trim();
            var shouldOpenLightbox = openLightbox || !string.IsNullOrEmpty(normalizedAttachmentId);
            _pendingReportId = reportId;
            _pendingAttachmentId = normalizedAttachmentId;
            _pendingOpenLightbox = shouldOpenLightbox;
            _lastTriedLoadById = null;
            _revealKeepsStatus = false;

            if (!_windowVisible)
            {
                _dirty = true;
                return;
            }

            bool refreshInFlight;
            lock (_gate) refreshInFlight = _loading;
            var existing = _all.FirstOrDefault(r => string.Equals(r.ReportId, reportId, StringComparison.OrdinalIgnoreCase));
            var canTakeFastPath = existing != null && !refreshInFlight;
            if (canTakeFastPath && shouldOpenLightbox)
            {
                var existingAttachments = existing.Report?.Attachments;
                if (normalizedAttachmentId != null)
                {
                    canTakeFastPath = existingAttachments != null && existingAttachments.Any(
                        a => a != null && string.Equals(a.Id, normalizedAttachmentId, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    canTakeFastPath = existingAttachments != null && existingAttachments.Count > 0;
                }
            }

            if (canTakeFastPath) RebuildVisible();
            else _ = RefreshAsync();
        }

        public void RefreshDates()
        {
            if (_disposed) return;
            if (!_windowVisible) { _dirty = true; return; }
            var zone = _runtime.LocalTimeZone;
            if (_calendarDate == _runtime.Now.Date && Equals(_calendarZone, zone) && _calendarLanguageVersion == L.Version) return;
            RebuildVisible();
        }

        private void RebuildVisible(bool fromRefresh = false)
        {
            var update = new ReportListUpdateEventArgs(fromRefresh);
            ListUpdating?.Invoke(this, update);
            bool reveal;
            try { reveal = RebuildVisibleCore(fromRefresh); }
            finally { ListUpdated?.Invoke(this, update); }
            if (reveal)
            {
                CompactReadingPosition = WideReadingPosition = null;
                RevealRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        private bool RebuildVisibleCore(bool fromRefresh)
        {
            var reveal = false;
            var desiredId = _selectedReport?.ReportId;
            string applyAttachmentId = null;
            var applyOpenLightbox = false;
            if (_pendingReportId != null && _windowVisible)
            {
                var target = _all.FirstOrDefault(r => string.Equals(r.ReportId, _pendingReportId, StringComparison.OrdinalIgnoreCase));
                if (target != null)
                {
                    if (_filter == ReportFilter.ActiveModel && target.IsOtherModel)
                    {
                        _filter = ReportFilter.All;
                        OnPropertyChanged(nameof(Filter));
                        CancelDelete();
                    }
                    desiredId = target.ReportId;
                    applyAttachmentId = _pendingAttachmentId;
                    applyOpenLightbox = _pendingOpenLightbox;
                    _pendingReportId = null;
                    _pendingAttachmentId = null;
                    _pendingOpenLightbox = false;
                    _lastTriedLoadById = null;
                    reveal = true;
                }
                else if (fromRefresh
                    && _runtime is IReportMediaRuntime mediaRuntime
                    && !string.Equals(_lastTriedLoadById, _pendingReportId, StringComparison.OrdinalIgnoreCase))
                {
                    _lastTriedLoadById = _pendingReportId;
                    PendingLoadById = LoadPendingReportByIdAsync(_pendingReportId, mediaRuntime);
                }
            }
            var zone = _runtime.LocalTimeZone;
            var now = _runtime.Now;
            _calendarDate = now.Date;
            _calendarZone = zone;
            _calendarLanguageVersion = L.Version;
            foreach (var item in _all) item.RefreshCalendar(now, zone);
            var visible = (_filter == ReportFilter.All ? _all : _all.Where(r => !r.IsOtherModel))
                .OrderByDescending(r => r.LocalDay).ThenByDescending(r => r.CreatedInstant).ToList();
            foreach (var day in visible.GroupBy(r => r.LocalDay))
            {
                var first = true;
                foreach (var item in day)
                {
                    item.SetDayHeading(first ? ReportCalendar.Header(day.Key, day.Count(), now) : "");
                    first = false;
                }
            }
            _rebuildingVisible = true;
            try
            {
                // Insert and move in place instead of resetting, so a bound list keeps its scroll position.
                for (var i = 0; i < visible.Count; i++)
                {
                    var index = Reports.IndexOf(visible[i]);
                    if (index == i) continue;
                    if (index < 0) Reports.Insert(i, visible[i]);
                    else Reports.Move(index, i);
                }
                while (Reports.Count > visible.Count) Reports.RemoveAt(Reports.Count - 1);
            }
            finally { _rebuildingVisible = false; }
            var selected = Reports.FirstOrDefault(r => string.Equals(r.ReportId, desiredId, StringComparison.OrdinalIgnoreCase));
            if (selected == null && Mode == DisplayMode.Wide && Reports.Count > 0) selected = Reports[0];
            var retainedSelection = selected != null && ReferenceEquals(_selectedReport, selected);
            if (reveal) _selectionTrigger = "show_report";
            try { SetSelection(selected); }
            finally { if (reveal) _selectionTrigger = null; }
            if (reveal && applyOpenLightbox)
            {
                if (!string.IsNullOrEmpty(applyAttachmentId))
                    OpenLightboxById(applyAttachmentId, "show_report");
                else if (_selectedDetail?.Attachments?.Count > 0)
                    OpenLightbox(0, "show_report");
                else
                    CloseLightbox("attachment_not_found");
            }
            if (reveal || fromRefresh) _revealKeepsStatus = false;
            if (retainedSelection) OnPropertyChanged(nameof(SelectedReport));
            OnPropertyChanged(nameof(EmptyText));
            return reveal;
        }

        private async Task LoadPendingReportByIdAsync(string reportId, IReportMediaRuntime mediaRuntime)
        {
            long version;
            lock (_gate) version = ++_pendingLoadByIdVersion;
            AgentReport loaded = null;
            try { loaded = await Task.Run(() => mediaRuntime.LoadReportById(reportId)).ConfigureAwait(false); }
            catch { }
            if (_disposed) return;

            await PostAsync(() =>
            {
                lock (_gate)
                {
                    if (_disposed || version != _pendingLoadByIdVersion) return;
                    if (!string.Equals(_pendingReportId, reportId, StringComparison.OrdinalIgnoreCase)) return;
                    if (loaded == null)
                    {
                        _pendingReportId = null;
                        _pendingAttachmentId = null;
                        _pendingOpenLightbox = false;
                        _lastTriedLoadById = null;
                        return;
                    }
                    if (!_windowVisible)
                    {
                        _dirty = true;
                        _pinnedByIdReport = loaded;
                        return;
                    }
                    _pinnedByIdReport = loaded;
                    if (!_all.Any(r => string.Equals(r.ReportId, loaded.ReportId, StringComparison.OrdinalIgnoreCase)))
                        _all.Add(new ReportListItemViewModel(loaded, () => _runtime.ActiveDocument, () => _runtime.Now));
                    RebuildVisible(false);
                }
            }).ConfigureAwait(false);
        }

        private void SetSelection(ReportListItemViewModel selected)
        {
            var changedId = !string.Equals(_selectedReport?.ReportId, selected?.ReportId, StringComparison.OrdinalIgnoreCase);
            if (ReferenceEquals(_selectedReport, selected)) return;
            var previousDetail = _selectedDetail;
            var wasLightboxOpen = _isLightboxOpen;
            var openLightboxAttachmentId = _lightboxAttachment?.Id;
            var openLightboxIndex = _lightboxIndex;
            if (changedId && _isLightboxOpen) CloseLightbox("report_changed");
            if (changedId)
            {
                lock (_gate)
                {
                    if (_pinnedByIdReport != null
                        && !string.Equals(_pinnedByIdReport.ReportId, selected?.ReportId, StringComparison.OrdinalIgnoreCase))
                        _pinnedByIdReport = null;
                }
            }

            _selectedReport = selected;
            _selectedDetail = selected == null ? null : new ReportDetailViewModel(selected.Report, _navigation,
                () => _runtime.ActiveDocument, () => _runtime.Now, () => ReportsZoomScale.Factor(_zoomPercent),
                _runtime as IReportMediaRuntime, OpenLightbox, OpenAttachmentExternal);
            if (!changedId && previousDetail != null && _selectedDetail != null)
            {
                _selectedDetail.HistoryExpanded = previousDetail.HistoryExpanded;
                _selectedDetail.HistoryCallOffset = previousDetail.HistoryCallOffset;
                _selectedDetail.HistoryElementOffset = previousDetail.HistoryElementOffset;
            }
            if (!changedId && previousDetail != null && _selectedDetail != null
                && string.Equals(previousDetail.Report.Body, _selectedDetail.Report.Body, StringComparison.Ordinal))
            {
                foreach (var pair in previousDetail.ExpandedBodySections) _selectedDetail.ExpandedBodySections[pair.Key] = pair.Value;
                foreach (var pair in previousDetail.BodyTablePages) _selectedDetail.BodyTablePages[pair.Key] = pair.Value;
            }
            OnPropertyChanged(nameof(SelectedReport));
            OnPropertyChanged(nameof(SelectedDetail));
            OnPropertyChanged(nameof(RebindBannerText));
            if (!changedId && wasLightboxOpen)
            {
                // Live replacement safety (BW-REPORT-002 §7.1): re-bind open Lightbox to updated attachment without throwing.
                var nextAttachments = _selectedDetail?.Attachments;
                var nextIndex = -1;
                if (nextAttachments != null && nextAttachments.Count > 0)
                {
                    if (!string.IsNullOrEmpty(openLightboxAttachmentId))
                    {
                        for (var i = 0; i < nextAttachments.Count; i++)
                        {
                            if (string.Equals(nextAttachments[i].Id, openLightboxAttachmentId, StringComparison.OrdinalIgnoreCase))
                            {
                                nextIndex = i;
                                break;
                            }
                        }
                    }
                    if (nextIndex < 0 && openLightboxIndex >= 0 && openLightboxIndex < nextAttachments.Count)
                        nextIndex = openLightboxIndex;
                }
                if (nextIndex >= 0)
                {
                    _lightboxIndex = nextIndex;
                    _lightboxAttachment = nextAttachments[nextIndex];
                    RaiseLightboxStateChanged();
                }
                else
                {
                    CloseLightbox("report_updated");
                }
            }
            else
            {
                OnPropertyChanged(nameof(LightboxCount));
            }
            if (changedId)
            {
                CancelDelete();
                CompactChangesExpanded = false;
                // An import keeps its summary while it opens the imported report.
                if (!_revealKeepsStatus) SetStatus("", ReportStatusTone.Neutral);
                if (selected != null && _selectionTrigger != null)
                {
                    var isImported = selected.Report.Share != null;
                    EmitActivity(new ReportActivityEvent
                    {
                        Action = "report_selected",
                        ReportId = selected.ReportId,
                        IsImported = isImported,
                        Summary = isImported ? null : selected.Report.Summary,
                        Trigger = _selectionTrigger
                    });
                }
            }
            DeleteCommand.RaiseCanExecuteChanged();
            ShareCommand.RaiseCanExecuteChanged();
            CopyAgentPromptCommand.RaiseCanExecuteChanged();
            RaiseQuickPreviewStateChanged();
        }

        private static bool AttachmentsUnchanged(List<ReportAttachment> a, List<ReportAttachment> b)
        {
            var countA = a?.Count ?? 0;
            var countB = b?.Count ?? 0;
            if (countA != countB) return false;
            for (var i = 0; i < countA; i++)
            {
                var x = a[i];
                var y = b[i];
                if (ReferenceEquals(x, y)) continue;
                if (x == null || y == null) return false;
                if (!string.Equals(x.Id, y.Id, StringComparison.Ordinal)
                    || !string.Equals(x.File, y.File, StringComparison.Ordinal)
                    || !string.Equals(x.ThumbFile, y.ThumbFile, StringComparison.Ordinal)
                    || !string.Equals(x.Storage, y.Storage, StringComparison.Ordinal)
                    || !string.Equals(x.Sha256, y.Sha256, StringComparison.Ordinal)
                    || !string.Equals(x.Caption, y.Caption, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private void OpenAttachmentExternal(ReportAttachmentViewModel attachment)
        {
            if (_disposed || attachment == null) return;
            attachment.RefreshResolution();
            var mediaRuntime = _runtime as IReportMediaRuntime;
            var path = attachment.PreferredLightboxPath;
            if (mediaRuntime == null || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(attachment.TrustedRoot))
            {
                SetStatus(L.T("reports.media.openExternalFailed"), ReportStatusTone.Error);
                return;
            }
            if (!mediaRuntime.TryOpenAttachmentExternal(path, attachment.TrustedRoot, out _))
                SetStatus(L.T("reports.media.openExternalFailed"), ReportStatusTone.Error);
        }

        private void Delete()
        {
            if (!_deleteConfirmation)
            {
                _deleteConfirmation = true;
                OnPropertyChanged(nameof(IsDeleteConfirmationPending));
                OnPropertyChanged(nameof(DeleteLabel));
                return;
            }
            var reportId = SelectedReport.ReportId;
            var isImported = SelectedReport.Report?.Share != null;
            CancelDelete();
            PendingDelete = DeleteAsync(reportId, isImported);
        }

        /// <summary>Deletes the file off the UI thread, then updates the list on it (RC-PRF-03).</summary>
        private async Task DeleteAsync(string reportId, bool isImported)
        {
            Exception error = null;
            try { await Task.Run(() => _runtime.DeleteReport(reportId)).ConfigureAwait(false); }
            catch (Exception ex) { error = ex; }
            await PostAsync(() =>
            {
                if (_disposed) return;
                EmitActivity(new ReportActivityEvent
                {
                    Action = "report_deleted",
                    ReportId = reportId,
                    IsImported = isImported,
                    Success = error == null,
                    Error = error?.Message
                });
                if (error != null)
                {
                    SetStatus(L.T("reports.status.deleteFailed"), ReportStatusTone.Error);
                    return;
                }
                lock (_gate)
                {
                    if (_loading) { _generation++; _pending = true; }
                }
                _all.RemoveAll(r => string.Equals(r.ReportId, reportId, StringComparison.Ordinal));
                RebuildVisible();
                SetStatus(L.T("reports.status.deleted"), ReportStatusTone.Success);
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Imports up to <see cref="MaxImportFiles"/> .bwreport files off the UI thread, reports a summary on the status
        /// line and opens the last imported report, switching the filter to All when it belongs to another model (RC-UI-02).
        /// </summary>
        public Task ImportAsync(IReadOnlyList<string> paths)
        {
            var files = (paths ?? new string[0]).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (_disposed || files.Count == 0) return Task.CompletedTask;
            var extra = Math.Max(0, files.Count - MaxImportFiles);
            files = files.Take(MaxImportFiles).ToList();
            PendingImport = ImportCoreAsync(files, extra);
            return PendingImport;
        }

        private async Task ImportCoreAsync(List<string> files, int extra)
        {
            var outcomes = await Task.Run(() => files.Select(ImportOne).ToList()).ConfigureAwait(false);
            await PostAsync(() =>
            {
                if (_disposed) return;
                var done = outcomes.Where(o => o.Error == ReportShareError.None && !string.IsNullOrEmpty(o.ReportId)).ToList();
                var skipped = outcomes.Count - done.Count + extra;
                var failed = outcomes.Count - done.Count;
                EmitActivity(new ReportActivityEvent
                {
                    Action = "report_imported",
                    ImportedCount = done.Count,
                    ReplacedCount = done.Count(o => o.Replaced),
                    SkippedCount = skipped,
                    FailedCount = failed,
                    Outcome = failed > 0 ? outcomes.First(o => o.Error != ReportShareError.None || string.IsNullOrEmpty(o.ReportId)).Error.ToString() : "None"
                });
                if (outcomes.Count == 1 && extra == 0)
                {
                    if (done.Count == 1) SetStatus(L.T(done[0].Replaced ? "reports.status.importUpdated" : "reports.status.imported"), ReportStatusTone.Success);
                    else SetStatus(ImportErrorText(outcomes[0]), ReportStatusTone.Error);
                }
                else SetStatus(L.T("reports.status.importedMany", ("imported", done.Count), ("skipped", skipped)),
                    done.Count == 0 ? ReportStatusTone.Error : skipped > 0 ? ReportStatusTone.Warning : ReportStatusTone.Success);
                if (done.Count == 0) return;
                _pendingAttachmentId = null;
                _pendingOpenLightbox = false;
                _lastTriedLoadById = null;
                _pendingReportId = done[done.Count - 1].ReportId;
                _revealKeepsStatus = true;
                _ = RefreshAsync();
            }).ConfigureAwait(false);
        }

        private ReportImportOutcome ImportOne(string path)
        {
            try { return _runtime.ImportReport(path) ?? new ReportImportOutcome { Error = ReportShareError.ReadFailed }; }
            catch (Exception) { return new ReportImportOutcome { Error = ReportShareError.ReadFailed }; }
        }

        /// <summary>A refused file says why; none of these hand anything to the agent (RC-AGT-01).</summary>
        internal static string ImportErrorText(ReportImportOutcome outcome)
        {
            switch (outcome?.Error)
            {
                case ReportShareError.TooLarge: return L.T("reports.import.error.tooLarge");
                case ReportShareError.InvalidFormat: return L.T("reports.import.error.invalidFormat");
                case ReportShareError.WrongProduct: return L.T("reports.import.error.wrongProduct", ("host", outcome.SourceHost ?? ""));
                case ReportShareError.NewerVersion: return L.T("reports.import.error.newerVersion");
                case ReportShareError.Invalid: return L.T("reports.import.error.invalid");
                case ReportShareError.WriteFailed: return L.T("reports.import.error.writeFailed");
                default: return L.T("reports.import.error.readFailed");
            }
        }

        /// <summary>Writes the selected report to <paramref name="path"/> off the UI thread and remembers the "From" name (RC-UI-01, RC-UI-04).</summary>
        public Task ExportAsync(string path, string sharedBy, string note, bool includeChanges) =>
            ExportAsync(SelectedReport?.Report, path, sharedBy, note, includeChanges);

        /// <summary>Writes <paramref name="report"/> to <paramref name="path"/> off the UI thread (pinned when Share opened).</summary>
        public Task ExportAsync(AgentReport report, string path, string sharedBy, string note, bool includeChanges)
        {
            if (_disposed || report == null || string.IsNullOrEmpty(path)) return Task.CompletedTask;
            PendingExport = ExportCoreAsync(report, path, sharedBy, note, includeChanges);
            return PendingExport;
        }

        private async Task ExportCoreAsync(AgentReport report, string path, string sharedBy, string note, bool includeChanges)
        {
            var error = await Task.Run(() =>
            {
                ReportShareError result;
                try { result = _runtime.ExportReport(report, sharedBy, note, includeChanges, path); }
                catch (Exception) { return ReportShareError.WriteFailed; }
                if (result == ReportShareError.None)
                {
                    try { _runtime.RememberSharedBy(sharedBy); } catch (Exception) { } // A config write failure does not fail the export.
                }
                return result;
            }).ConfigureAwait(false);
            await PostAsync(() =>
            {
                if (_disposed) return;
                EmitActivity(new ReportActivityEvent
                {
                    Action = "report_exported",
                    ReportId = report.ReportId,
                    IsImported = report.Share != null,
                    IncludeChanges = includeChanges,
                    Outcome = error.ToString()
                });
                if (error == ReportShareError.None) SetStatus(L.T("reports.status.exported", ("file", Path.GetFileName(path))), ReportStatusTone.Success);
                else SetStatus(ExportErrorText(error, includeChanges), ReportStatusTone.Error);
            }).ConfigureAwait(false);
        }

        /// <summary>Explains why an export was refused, suggesting dropping changed elements when over 2 MB (RC-SHR-03).</summary>
        internal static string ExportErrorText(ReportShareError error, bool includeChanges)
        {
            switch (error)
            {
                case ReportShareError.TooLarge:
                    return L.T(includeChanges ? "reports.status.exportTooLargeWithChanges" : "reports.status.exportTooLarge");
                case ReportShareError.Invalid:
                    return L.T("reports.status.exportInvalid");
                default:
                    return L.T("reports.status.exportFailed");
            }
        }

        /// <summary>Copies the prompt with the skill name and the imported file's full path; neither is translated (RC-AGT-01).</summary>
        private void CopyAgentPrompt()
        {
            var report = SelectedReport?.Report;
            var path = report?.Share == null ? null : _runtime.ImportedReportPath(report.ReportId);
            if (path == null)
            {
                EmitActivity(new ReportActivityEvent { Action = "rebind_prompt_copied", ReportId = report?.ReportId, IsImported = report?.Share != null, Success = false });
                SetStatus(L.T("reports.agent.copyFailed"), ReportStatusTone.Error);
                return;
            }
            var copied = _runtime.CopyText(L.T("reports.agent.prompt", ("skill", RebindSkillName), ("path", path)));
            EmitActivity(new ReportActivityEvent { Action = "rebind_prompt_copied", ReportId = report.ReportId, IsImported = true, Success = copied });
            SetStatus(L.T(copied ? "reports.agent.promptCopied" : "reports.agent.copyFailed"), copied ? ReportStatusTone.Success : ReportStatusTone.Error);
        }

        internal void CancelDeleteConfirmation() => CancelDelete();

        private void CancelDelete()
        {
            if (!_deleteConfirmation) return;
            _deleteConfirmation = false;
            OnPropertyChanged(nameof(IsDeleteConfirmationPending));
            OnPropertyChanged(nameof(DeleteLabel));
        }

        private void ToggleQuickPreview()
        {
            if (_disposed || SelectedReport == null || SelectedDetail == null) return;
            if (IsQuickPreviewActive)
            {
                _navigation.ToggleQuickPreview(new ReportQuickPreviewRequest
                {
                    ReportId = SelectedReport.ReportId,
                    IsImported = SelectedDetail.IsImported,
                    RestoreOnly = true
                });
                return;
            }
            if (!TryCollectLiveChanges(SelectedDetail, out var document, out var elements)) return;
            _navigation.ToggleQuickPreview(new ReportQuickPreviewRequest
            {
                ReportId = SelectedReport.ReportId,
                IsImported = SelectedDetail.IsImported,
                Document = document,
                Elements = elements,
                ZoomFactor = ReportsZoomScale.Factor(_zoomPercent),
                RestoreOnly = false
            });
        }

        private static bool TryCollectLiveChanges(ReportDetailViewModel detail, out ReportDocument liveDoc, out List<ReportElement> elements)
        {
            liveDoc = null;
            elements = null;
            if (detail?.Changes == null || !detail.Changes.HasData) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var doc in detail.Changes.Documents)
            {
                if (doc == null || !doc.IsLive) continue;
                var list = new List<ReportElement>();
                void AddItems(IReadOnlyList<ChangeItemViewModel> items)
                {
                    foreach (var item in items ?? new ChangeItemViewModel[0])
                    {
                        if (item == null || item.IsDeleted || string.IsNullOrEmpty(item.UniqueId) || !seen.Add(item.UniqueId)) continue;
                        list.Add(new ReportElement { Id = item.Id, UniqueId = item.UniqueId, Category = item.Category, Kind = ReportElementKinds.Element });
                    }
                }
                AddItems(doc.Added);
                AddItems(doc.Modified);
                if (list.Count > 0)
                {
                    liveDoc = doc.Document;
                    elements = list;
                    return true;
                }
            }
            return false;
        }

        private void OnQuickPreviewChanged(object sender, ReportQuickPreviewResult result)
        {
            _runtime.Post(() =>
            {
                if (_disposed || result == null) return;
                _activePreviewReportId = result.IsActive ? result.ReportId : null;
                RaiseQuickPreviewStateChanged();
                if (result.Silent) return;
                switch (result.Outcome)
                {
                    case ReportQuickPreviewOutcome.Isolated:
                        SetStatus(L.T("reports.preview.isolated", ("count", result.IsolatedCount), ("view", result.ViewName ?? "")), ReportStatusTone.Success);
                        break;
                    case ReportQuickPreviewOutcome.Restored:
                        SetStatus(L.T("reports.preview.restored", ("view", result.ViewName ?? "")), ReportStatusTone.Neutral);
                        break;
                    case ReportQuickPreviewOutcome.NoVisibleElements:
                        SetStatus(L.T("reports.preview.noVisible", ("view", result.ViewName ?? "")), ReportStatusTone.Warning);
                        break;
                    case ReportQuickPreviewOutcome.UnsupportedView:
                        SetStatus(L.T("reports.preview.unsupportedView"), ReportStatusTone.Warning);
                        break;
                    case ReportQuickPreviewOutcome.Failed:
                        SetStatus(L.T("reports.preview.failed"), ReportStatusTone.Error);
                        break;
                }
            });
        }

        private void RaiseQuickPreviewStateChanged()
        {
            OnPropertyChanged(nameof(IsQuickPreviewActive));
            OnPropertyChanged(nameof(CanQuickPreview));
            OnPropertyChanged(nameof(QuickPreviewTooltip));
            QuickPreviewCommand.RaiseCanExecuteChanged();
        }

        // A hidden window skips the reload; SetWindowVisible(true) reloads once when it is shown again (RC-PRF-02).
        private void OnReportsChanged(object sender, EventArgs e) { if (!_disposed && _windowVisible) _ = RefreshAsync(); }
        private void OnActiveDocumentChanged(object sender, EventArgs e)
        {
            _runtime.Post(() =>
            {
                if (_disposed) return;
                if (!_windowVisible) { _activeDirty = true; return; }
                foreach (var item in _all) item.UpdateActiveDocument();
                _selectedDetail?.UpdateActiveDocument();
                OnPropertyChanged(nameof(RebindBannerText));
                RebuildVisible();
                RaiseQuickPreviewStateChanged();
            });
        }
        private void OnNavigationStarted(object sender, ReportNavigationRequest request)
        {
            _runtime.Post(() =>
            {
                if (_disposed) return;
                _navigationPending = true;
                SetStatus(L.T("reports.navigation.pending"), ReportStatusTone.Neutral);
            });
        }
        private void OnNavigationCompleted(object sender, ReportNavigationResult result)
        {
            _runtime.Post(() =>
            {
                if (_disposed || result == null) return;
                if (result.Outcome == ReportNavigationOutcome.NotMatched)
                {
                    if (_navigationPending) SetStatus("", ReportStatusTone.Neutral);
                    _navigationPending = false;
                    return;
                }
                _navigationPending = false;
                // An imported report's missing elements may only need re-linking to renamed or rebuilt ones (RC-AGT-01).
                var offerPrompt = CanOfferAgentRebind;
                switch (result.Outcome)
                {
                    case ReportNavigationOutcome.Selected:
                        if (result.MissingCount > 0)
                            SetStatus(L.T("reports.navigation.selectedSome", ("selected", result.SelectedCount), ("missing", result.MissingCount),
                                ("total", result.SelectedCount + result.MissingCount), ("view", result.ViewName ?? "")), ReportStatusTone.Warning, offerPrompt);
                        else SetStatus(L.T("reports.navigation.selected", ("selected", result.SelectedCount), ("view", result.ViewName ?? "")), ReportStatusTone.Success);
                        break;
                    case ReportNavigationOutcome.ViewActivated:
                        SetStatus(L.T("reports.navigation.viewActivated", ("view", result.ViewName ?? "")), ReportStatusTone.Success); break;
                    case ReportNavigationOutcome.ElementsGone: SetStatus(L.T("reports.navigation.elementsGone"), ReportStatusTone.Warning, offerPrompt); break;
                    case ReportNavigationOutcome.NoGraphics: SetStatus(L.T("reports.navigation.noGraphics"), ReportStatusTone.Warning); break;
                    case ReportNavigationOutcome.NoViewFound: SetStatus(L.T("reports.navigation.noViewFound"), ReportStatusTone.Warning); break;
                    case ReportNavigationOutcome.Failed: SetStatus(L.T("reports.navigation.failed"), ReportStatusTone.Error); break;
                }
            });
        }
        private void EmitActivity(ReportActivityEvent activity)
        {
            if (activity == null || _onActivity == null) return;
            try { _onActivity(activity); }
            catch { }
        }

        private void SetStatus(string text, ReportStatusTone tone, bool offersAgentPrompt = false)
        {
            _revealKeepsStatus = false;
            SetProperty(ref _statusText, text, nameof(StatusText));
            SetProperty(ref _statusTone, tone, nameof(StatusTone));
            SetProperty(ref _statusOffersAgentPrompt, offersAgentPrompt, nameof(StatusOffersAgentPrompt));
            _statusSequence++;
            OnPropertyChanged(nameof(StatusSequence));
        }
        public void Dispose()
        {
            List<TaskCompletionSource<bool>> pending;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _generation++;
                _pending = false;
                pending = _pendingPosts.ToList();
                _pendingPosts.Clear();
            }
            // A post the dispatcher dropped during shutdown would never run; end the waits here.
            foreach (var completion in pending) completion.TrySetResult(false);
            _runtime.ReportsChanged -= OnReportsChanged;
            _runtime.ActiveDocumentChanged -= OnActiveDocumentChanged;
            _runtime.HostStatusChanged -= OnHostStatusChanged;
            _navigation.Started -= OnNavigationStarted;
            _navigation.Completed -= OnNavigationCompleted;
            _navigation.QuickPreviewChanged -= OnQuickPreviewChanged;
            DeleteCommand.RaiseCanExecuteChanged();
            QuickPreviewCommand.RaiseCanExecuteChanged();
            ShareCommand.RaiseCanExecuteChanged();
            CopyAgentPromptCommand.RaiseCanExecuteChanged();
            ImportCommand.RaiseCanExecuteChanged();
            _isLightboxOpen = false;
            _lightboxIndex = -1;
            _lightboxAttachment = null;
            LightboxPrevCommand.RaiseCanExecuteChanged();
            LightboxNextCommand.RaiseCanExecuteChanged();
            LightboxCloseCommand.RaiseCanExecuteChanged();
        }
    }
}
