using System;
using System.Collections.Generic;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    public interface INavigationService
    {
        void Navigate(ReportNavigationRequest request);
        event EventHandler<ReportNavigationRequest> Started;
        event EventHandler<ReportNavigationResult> Completed;
        void ToggleQuickPreview(ReportQuickPreviewRequest request);
        event EventHandler<ReportQuickPreviewResult> QuickPreviewChanged;
    }

    public sealed class ReportNavigationRequest : EventArgs
    {
        internal long TraceId { get; set; }
        internal long QueuedTimestamp { get; set; }
        public string ReportId { get; set; }
        /// <summary>"body_link" or "actual_change".</summary>
        public string Source { get; set; }
        public string Label { get; set; }
        public bool IsImported { get; set; }
        public ReportDocument Document { get; set; }
        public IReadOnlyList<ReportElement> Elements { get; set; }
        public ReportView ViewHint { get; set; }
        public double ZoomFactor { get; set; } = 1.0;
    }

    public enum ReportNavigationOutcome
    {
        Selected, ViewActivated, ElementsGone, NoGraphics, NoViewFound, NotMatched, Failed
    }

    public sealed class ReportElementDiagnostic
    {
        public long Id { get; set; }
        public bool Found { get; set; }
        public string ClrType { get; set; }
        public string Category { get; set; }
        public string CategoryType { get; set; }
        public long? GroupId { get; set; }
        public long? AssemblyId { get; set; }
        public bool? ViewSpecific { get; set; }
        public bool? Graphic { get; set; }
        public bool? VisibleInActiveView { get; set; }
        public int? PlacedInstances { get; set; }
    }

    public sealed class ReportNavigationResult : EventArgs
    {
        public ReportNavigationOutcome Outcome { get; set; }
        public int SelectedCount { get; set; }
        public int MissingCount { get; set; }
        public string ViewName { get; set; }
        public string ActiveViewBefore { get; set; }
        public string DocumentTitle { get; set; }
        public IReadOnlyList<long> ExpandedFromTypeIds { get; set; }
        public bool TypeExpansionTruncated { get; set; }
        public IReadOnlyList<ReportElementDiagnostic> ElementDiagnostics { get; set; }
        public string Error { get; set; }
    }

    public sealed class ReportQuickPreviewRequest : EventArgs
    {
        internal long TraceId { get; set; }
        internal long QueuedTimestamp { get; set; }
        public string ReportId { get; set; }
        public bool IsImported { get; set; }
        public ReportDocument Document { get; set; }
        public IReadOnlyList<ReportElement> Elements { get; set; }
        public double ZoomFactor { get; set; } = 1.0;
        public bool RestoreOnly { get; set; }
    }

    public enum ReportQuickPreviewOutcome
    {
        Isolated, Restored, NoVisibleElements, UnsupportedView, NotMatched, Failed
    }

    public sealed class ReportQuickPreviewResult : EventArgs
    {
        public ReportQuickPreviewOutcome Outcome { get; set; }
        public string ReportId { get; set; }
        public int IsolatedCount { get; set; }
        public int MissingCount { get; set; }
        public int TargetCount { get; set; }
        public int ExpandedCount { get; set; }
        public string ViewName { get; set; }
        public string DocumentTitle { get; set; }
        public bool IsActive { get; set; }
        public bool Silent { get; set; }
        public string Error { get; set; }
    }
}
