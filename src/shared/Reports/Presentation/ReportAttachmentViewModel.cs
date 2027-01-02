using System;
using System.Collections.Generic;
using System.Globalization;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Presentation;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    /// <summary>
    /// Immutable attachment file resolution snapshot produced off the UI thread and applied atomically
    /// to <see cref="ReportAttachmentViewModel"/> (BW-REPORT-002 RV-PRF-01).
    /// </summary>
    public sealed class AttachmentResolutionSnapshot
    {
        public AttachmentResolutionSnapshot(
            ReportMediaState status,
            ReportMediaState fullState,
            ReportMediaState thumbState,
            string fullPath,
            string thumbPath,
            string trustedRoot)
        {
            Status = status;
            FullState = fullState;
            ThumbState = thumbState;
            FullPath = fullPath;
            ThumbPath = thumbPath;
            TrustedRoot = trustedRoot;
        }

        public ReportMediaState Status { get; }
        public ReportMediaState FullState { get; }
        public ReportMediaState ThumbState { get; }
        public string FullPath { get; }
        public string ThumbPath { get; }
        public string TrustedRoot { get; }

        public string PreferredThumbnailPath =>
            ThumbState == ReportMediaState.Available && !string.IsNullOrEmpty(ThumbPath) ? ThumbPath
            : FullState == ReportMediaState.Available && !string.IsNullOrEmpty(FullPath) ? FullPath
            : null;

        public string PreferredLightboxPath =>
            FullState == ReportMediaState.Available && !string.IsNullOrEmpty(FullPath) ? FullPath
            : ThumbState == ReportMediaState.Available && !string.IsNullOrEmpty(ThumbPath) ? ThumbPath
            : null;
    }

    /// <summary>
    /// View model for one local image attachment on a selected report (BW-REPORT-002 §3.3).
    /// Strictly WPF-free so <c>RvtMcp.Tests</c> (<c>net10.0</c>) compiles it directly.
    /// Initializes lightly without synchronous filesystem I/O; callers resolve paths off-thread
    /// via <see cref="ComputeResolution"/> and apply them on the UI thread via <see cref="ApplyResolution"/>.
    /// </summary>
    public sealed class ReportAttachmentViewModel : ObservableObject
    {
        private readonly string _reportId;
        private readonly ReportAttachment _attachment;
        private readonly IReportMediaRuntime _mediaRuntime;
        private volatile AttachmentResolutionSnapshot _snapshot;
        private volatile bool _resolved;

        public ReportAttachmentViewModel(
            int index,
            string reportId,
            ReportAttachment attachment,
            IReportMediaRuntime mediaRuntime,
            Action<int, string> openLightbox,
            Action<ReportAttachmentViewModel> openExternal)
        {
            Index = index;
            _reportId = reportId;
            _attachment = attachment ?? throw new ArgumentNullException(nameof(attachment));
            _mediaRuntime = mediaRuntime;

            InitializeLightState();

            OpenLightboxCommand = new RelayCommand(() => openLightbox?.Invoke(Index, "user"));
            OpenExternalCommand = new RelayCommand(
                () => openExternal?.Invoke(this),
                () => _mediaRuntime != null && !string.IsNullOrEmpty(PreferredLightboxPath) && !string.IsNullOrEmpty(_snapshot.TrustedRoot));
        }

        public int Index { get; }
        public string Id => _attachment.Id ?? "";
        public string Caption => _attachment.Caption;
        public string DisplayCaption => !string.IsNullOrWhiteSpace(_attachment.Caption) ? _attachment.Caption : Id;
        public string Kind => _attachment.Kind ?? "other";
        public string KindBadgeText => FormatKindBadge(Kind);
        public string ViewName => _attachment.ViewName;
        public int Width => _attachment.Width;
        public int Height => _attachment.Height;
        public string File => _attachment.File;
        public string ThumbFile => _attachment.ThumbFile;
        public string Storage => string.IsNullOrWhiteSpace(_attachment.Storage) ? ReportAttachmentStorage.Active : _attachment.Storage;

        /// <summary>Matches <see cref="ReportLinkViewModel.IsLive"/> so inline attachment hyperlinks share the live link and badge styles cleanly.</summary>
        public bool IsLive => true;

        /// <summary>True once disk resolution has run (or metadata alone proved the attachment unavailable/expired).</summary>
        public bool IsResolved => _resolved;

        public ReportMediaState Status => _snapshot.Status;
        public ReportMediaState FullState => _snapshot.FullState;
        public ReportMediaState ThumbState => _snapshot.ThumbState;
        public string FullPath => _snapshot.FullPath;
        public string ThumbPath => _snapshot.ThumbPath;
        public string TrustedRoot => _snapshot.TrustedRoot;

        /// <summary>Preferred image path for thumbnail rendering (mandatory thumb first, else full).</summary>
        public string PreferredThumbnailPath => _snapshot.PreferredThumbnailPath;

        /// <summary>Preferred image path for Lightbox rendering and external viewer (full first, else thumb).</summary>
        public string PreferredLightboxPath => _snapshot.PreferredLightboxPath;

        public RelayCommand OpenLightboxCommand { get; }
        public RelayCommand OpenExternalCommand { get; }

        public string StatusText => FormatStatusShort(_snapshot.Status);
        public string StatusDetailText => FormatStatusDetail(_snapshot.Status);

        public string TooltipText
        {
            get
            {
                var lines = new List<string>();
                var title = DisplayCaption;
                var badge = KindBadgeText;
                if (!string.IsNullOrEmpty(title))
                    lines.Add(string.IsNullOrEmpty(badge) ? title : title + " (" + badge + ")");
                else if (!string.IsNullOrEmpty(badge))
                    lines.Add(badge);

                var meta = new List<string>();
                if (!string.IsNullOrWhiteSpace(ViewName)) meta.Add(ViewName);
                if (Width > 0 && Height > 0)
                    meta.Add(Width.ToString(CultureInfo.InvariantCulture) + "x" + Height.ToString(CultureInfo.InvariantCulture));
                if (meta.Count > 0) lines.Add(string.Join(" - ", meta));

                var detail = StatusDetailText;
                lines.Add(!string.IsNullOrEmpty(detail) ? detail : L.T("reports.media.openHint"));
                return string.Join("\n", lines);
            }
        }

        /// <summary>Returns the current immutable resolution snapshot (safe to read from any thread).</summary>
        public AttachmentResolutionSnapshot CaptureCurrentSnapshot() => _snapshot;

        /// <summary>
        /// Resolves full and thumbnail paths against <see cref="IReportMediaRuntime"/> without mutating UI state.
        /// Safe to execute on a worker thread.
        /// </summary>
        public AttachmentResolutionSnapshot ComputeResolution()
        {
            var isTemp = string.Equals(Storage, ReportAttachmentStorage.Temp, StringComparison.OrdinalIgnoreCase);
            ReportMediaFileInfo fullInfo = null;
            ReportMediaFileInfo thumbInfo = null;

            if (_mediaRuntime != null)
            {
                try { fullInfo = _mediaRuntime.ResolveAttachmentFile(_reportId, _attachment, thumbnail: false); }
                catch { fullInfo = null; }
                try { thumbInfo = _mediaRuntime.ResolveAttachmentFile(_reportId, _attachment, thumbnail: true); }
                catch { thumbInfo = null; }
            }

            var defaultMissing = isTemp ? ReportMediaState.Expired : ReportMediaState.Missing;
            var nextFullState = fullInfo?.State ?? defaultMissing;
            var nextThumbState = thumbInfo?.State ?? defaultMissing;
            var nextFullPath = nextFullState == ReportMediaState.Available ? fullInfo?.Path : null;
            var nextThumbPath = nextThumbState == ReportMediaState.Available ? thumbInfo?.Path : null;
            var nextTrustedRoot = fullInfo?.TrustedRoot ?? thumbInfo?.TrustedRoot;

            ReportMediaState nextStatus;
            if ((nextFullState == ReportMediaState.Available && !string.IsNullOrEmpty(nextFullPath))
                || (nextThumbState == ReportMediaState.Available && !string.IsNullOrEmpty(nextThumbPath)))
            {
                nextStatus = ReportMediaState.Available;
            }
            else if (nextFullState == ReportMediaState.Expired || nextThumbState == ReportMediaState.Expired || isTemp)
            {
                nextStatus = ReportMediaState.Expired;
            }
            else if (nextFullState == ReportMediaState.Pruned || nextThumbState == ReportMediaState.Pruned)
            {
                nextStatus = ReportMediaState.Pruned;
            }
            else
            {
                nextStatus = ReportMediaState.Missing;
            }

            return new AttachmentResolutionSnapshot(
                nextStatus,
                nextFullState,
                nextThumbState,
                nextFullPath,
                nextThumbPath,
                nextTrustedRoot);
        }

        /// <summary>Applies a worker-computed resolution snapshot on the UI thread, notifying only when state changed.</summary>
        public void ApplyResolution(AttachmentResolutionSnapshot next)
        {
            if (next == null) return;
            var prev = _snapshot;
            var changed = prev.Status != next.Status
                || prev.FullState != next.FullState
                || prev.ThumbState != next.ThumbState
                || !string.Equals(prev.FullPath, next.FullPath, StringComparison.Ordinal)
                || !string.Equals(prev.ThumbPath, next.ThumbPath, StringComparison.Ordinal)
                || !string.Equals(prev.TrustedRoot, next.TrustedRoot, StringComparison.Ordinal);

            _snapshot = next;
            _resolved = true;

            if (changed)
            {
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(FullState));
                OnPropertyChanged(nameof(ThumbState));
                OnPropertyChanged(nameof(FullPath));
                OnPropertyChanged(nameof(ThumbPath));
                OnPropertyChanged(nameof(TrustedRoot));
                OnPropertyChanged(nameof(PreferredThumbnailPath));
                OnPropertyChanged(nameof(PreferredLightboxPath));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusDetailText));
                OnPropertyChanged(nameof(TooltipText));
                OpenExternalCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Synchronously resolves and applies current file state (used by explicit user actions such as Open External).</summary>
        public void RefreshResolution() => ApplyResolution(ComputeResolution());

        private void InitializeLightState()
        {
            var isTemp = string.Equals(Storage, ReportAttachmentStorage.Temp, StringComparison.OrdinalIgnoreCase);
            var defaultMissing = isTemp ? ReportMediaState.Expired : ReportMediaState.Missing;

            if (isTemp && !string.IsNullOrWhiteSpace(_attachment.ExpiresUtc)
                && DateTimeOffset.TryParse(
                    _attachment.ExpiresUtc,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var expires)
                && DateTimeOffset.UtcNow >= expires)
            {
                _snapshot = new AttachmentResolutionSnapshot(
                    ReportMediaState.Expired,
                    ReportMediaState.Expired,
                    ReportMediaState.Expired,
                    null,
                    null,
                    null);
                _resolved = true;
                return;
            }

            var hasFullName = !string.IsNullOrWhiteSpace(_attachment.File);
            var hasThumbName = !string.IsNullOrWhiteSpace(_attachment.ThumbFile);
            if (_mediaRuntime == null || (!hasFullName && !hasThumbName))
            {
                _snapshot = new AttachmentResolutionSnapshot(
                    defaultMissing,
                    defaultMissing,
                    defaultMissing,
                    null,
                    null,
                    null);
                _resolved = true;
                return;
            }

            // Optimistically mark ready-to-load so the UI thread performs zero filesystem syscalls on selection;
            // ReportImagesStrip / ReportLightboxOverlay resolve paths off-thread and apply terminal states if missing.
            _snapshot = new AttachmentResolutionSnapshot(
                ReportMediaState.Available,
                hasFullName ? ReportMediaState.Available : defaultMissing,
                hasThumbName ? ReportMediaState.Available : defaultMissing,
                null,
                null,
                null);
            _resolved = false;
        }

        private static string FormatKindBadge(string kind)
        {
            if (string.IsNullOrWhiteSpace(kind)) return null;
            switch (kind.Trim().ToLowerInvariant())
            {
                case "2d": return L.T("reports.media.kind.2d");
                case "3d": return L.T("reports.media.kind.3d");
                case "before": return L.T("reports.media.kind.before");
                case "after": return L.T("reports.media.kind.after");
                case "diff": return L.T("reports.media.kind.diff");
                case "sheet": return L.T("reports.media.kind.sheet");
                default: return null;
            }
        }

        private static string FormatStatusShort(ReportMediaState state)
        {
            switch (state)
            {
                case ReportMediaState.Pruned: return L.T("reports.media.status.pruned");
                case ReportMediaState.Expired: return L.T("reports.media.status.expired");
                case ReportMediaState.Missing: return L.T("reports.media.status.unavailable");
                default: return null;
            }
        }

        private static string FormatStatusDetail(ReportMediaState state)
        {
            switch (state)
            {
                case ReportMediaState.Pruned: return L.T("reports.media.status.prunedDetail");
                case ReportMediaState.Expired: return L.T("reports.media.status.expired");
                case ReportMediaState.Missing: return L.T("reports.media.status.unavailable");
                default: return null;
            }
        }
    }
}
