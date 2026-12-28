using System;
using System.Collections.Generic;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Views.Toast;

namespace RvtMcp.Plugin.Presentation.Toast
{
    /// <summary>Presentation of one immutable aggregator snapshot. Owns no timing, images or windows.</summary>
    internal sealed class ToastCardViewModel : ObservableObject, IDisposable
    {
        private ActivitySnapshot _snapshot;
        private Action<long> _dismiss;
        private Action<string> _openReport;
        private bool _disposed;
        private string _title, _body;
        private string _successLabel, _failedLabel, _openImageLabel, _captureLabel, _reportLabel, _filterHint;
        private string _counterAutomationText, _toolTip;
        private int _lastAutoSucceeded = -1, _lastAutoFailed = -1, _lastAutoImages = -1, _lastAutoReports = -1;
        private static readonly IReadOnlyList<ToastActivityEntry> Empty = Array.AsReadOnly(new ToastActivityEntry[0]);

        internal ToastCardViewModel(ActivitySnapshot snapshot, string identityTitle, Action<long> dismiss, Action<string> openReport)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            CardId = snapshot.CardId;
            IdentityTitle = identityTitle;
            _dismiss = dismiss; _openReport = openReport;
            DismissCommand = new RelayCommand(() => _dismiss?.Invoke(CardId), () => !_disposed);
            CacheLocalizedLabels();
            Apply(snapshot);
        }
        public long CardId { get; }
        public string IdentityTitle { get; }
        public McpToastViewModel Payload { get; private set; }
        public RelayCommand DismissCommand { get; }
        public bool IsStatus => _snapshot?.IsStatus == true;
        public bool ShowCounters => !IsStatus;
        public string Title => _title;
        public string Body => _body;
        public bool HasFailure => _snapshot?.HasFailure == true;
        public ToastActivityOutcome LatestOutcome => _snapshot?.LatestOutcome ?? ToastActivityOutcome.Success;
        public bool LatestSuccess => _snapshot?.LatestSuccess != false;
        public string Icon => LatestOutcome == ToastActivityOutcome.Waiting ? "\uE823"
            : LatestOutcome == ToastActivityOutcome.Cancelled ? "\uE738"
            : LatestOutcome == ToastActivityOutcome.Error ? "\uE783" : "\uE73E";
        public int Succeeded => _snapshot?.Succeeded ?? 0;
        public int Failed => _snapshot?.Failed ?? 0;
        public int Images => _snapshot?.Images ?? 0;
        public int Reports => _snapshot?.Reports ?? 0;
        public string ThumbnailPath => IsStatus ? null : _snapshot?.ImagePath;
        public IReadOnlyList<ToastActivityEntry> RecentEntries => _snapshot?.RecentEntries ?? Empty;
        public string SuccessLabel => _successLabel;
        public string FailedLabel => _failedLabel;
        public string OpenImageLabel => _openImageLabel;
        public string CaptureLabel => _captureLabel;
        public string ReportLabel => _reportLabel;
        public string FilterHint => _filterHint;
        public string CounterAutomationText => _counterAutomationText;
        public string ToolTip => _toolTip;

        /// <summary>Opens one report of this card (its row in the expanded list was clicked); nothing once closed.</summary>
        public void OpenReport(string reportId)
        {
            if (!_disposed && !string.IsNullOrEmpty(reportId)) _openReport?.Invoke(reportId);
        }
        public bool CanOpenReport => !_disposed;

        public void Apply(ActivitySnapshot snapshot)
        {
            if (_disposed || snapshot == null || snapshot.CardId != CardId) return;
            _snapshot = snapshot;
            var payload = Payload ?? (Payload = new McpToastViewModel { Kind = ToolActivityKind.Read });
            payload.Title = snapshot.Title;
            payload.Summary = snapshot.Body;
            payload.Success = snapshot.LatestOutcome != ToastActivityOutcome.Error && !snapshot.HasFailure;
            UpdateSnapshotProjection(forceAutomation: false);
            OnPropertyChanged(string.Empty);
        }
        public void RefreshLocalization()
        {
            if (_disposed || _snapshot == null) return;
            CacheLocalizedLabels();
            UpdateSnapshotProjection(forceAutomation: true);
            // Publish only after the whole projection is ready, so bindings see a coherent card.
            OnPropertyChanged(string.Empty);
        }
        private void CacheLocalizedLabels()
        {
            _successLabel = LocalizedOrFallback("toast.activity.success", "Success");
            _failedLabel = LocalizedOrFallback("toast.activity.failed", "Failed");
            _openImageLabel = LocalizedOrFallback("toast.activity.open_image", "Open image");
            _captureLabel = LocalizedOrFallback("toast.activity.capture", "Capture");
            _reportLabel = LocalizedOrFallback("toast.activity.report", "Report");
            _filterHint = LocalizedOrFallback("toast.activity.filter", "Show only these calls. Click again to show all.");
        }
        private void UpdateSnapshotProjection(bool forceAutomation)
        {
            var text = IsStatus ? ResolveStatusText(_snapshot) : new ActivityStatusText(_snapshot.Title, _snapshot.Body);
            _title = text.Title ?? string.Empty;
            _body = text.Body ?? string.Empty;
            var s = Succeeded; var f = Failed; var i = Images; var r = Reports;
            if (forceAutomation || s != _lastAutoSucceeded || f != _lastAutoFailed || i != _lastAutoImages || r != _lastAutoReports)
            {
                _lastAutoSucceeded = s; _lastAutoFailed = f; _lastAutoImages = i; _lastAutoReports = r;
                _counterAutomationText = $"{s} {_successLabel}, {f} {_failedLabel}, {i} {_captureLabel}, {r} {_reportLabel}";
            }
            _toolTip = IsStatus ? _title + "\n" + _body : RecentEntries.Count > 0
                ? RecentEntries[RecentEntries.Count - 1].TooltipText
                : ToastActivityEntry.Compact(_snapshot?.Title, ToastActivityEntry.TitleLimit) + "\n"
                    + ToastActivityEntry.Compact(_snapshot?.Body, ToastActivityEntry.BodyLimit);
        }
        private static ActivityStatusText ResolveStatusText(ActivitySnapshot snapshot)
        {
            if (snapshot.StatusTextProvider != null)
            {
                try
                {
                    var localized = snapshot.StatusTextProvider();
                    if (localized != null) return localized;
                }
                catch { /* Keep the captured copy if localization fails. */ }
            }
            return new ActivityStatusText(snapshot.Title, snapshot.Body);
        }
        private static string LocalizedOrFallback(string key, string fallback)
        {
            var value = L.T(key);
            return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _snapshot = null;
            _dismiss = null;
            _openReport = null;
            DismissCommand.RaiseCanExecuteChanged();
        }
    }
}
