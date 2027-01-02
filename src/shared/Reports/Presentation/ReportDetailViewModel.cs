using System;
using System.Collections.Generic;
using System.Linq;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    public sealed class ReportDetailViewModel
    {
        private readonly Func<DateTime> _now;
        public ReportDetailViewModel(AgentReport report, INavigationService navigation,
            Func<ActiveDocumentIdentity> activeDocument, Func<DateTime> now, Func<double> zoomFactor = null,
            IReportMediaRuntime mediaRuntime = null, Action<int, string> openLightbox = null,
            Action<ReportAttachmentViewModel> openExternal = null)
        {
            Report = report ?? throw new ArgumentNullException(nameof(report));
            _now = now ?? throw new ArgumentNullException(nameof(now));
            var links = report.Links ?? new List<ReportLink>();
            var isImported = report.Share != null;
            var attachments = isImported
                ? new List<ReportAttachment>()
                : (report.Attachments ?? new List<ReportAttachment>()).Where(a => a != null).ToList();
            Body = MarkdownLiteParser.Parse(report.Body, ReportParseMode.Stored, links.Count, attachments.Count);
            Links = links.Select(link => new ReportLinkViewModel(
                report.Documents?.FirstOrDefault(d => d != null && d.Ref == link.Doc), link, navigation, activeDocument, zoomFactor,
                report.ReportId, "body_link", isImported)).ToList();
            Attachments = attachments.Select((att, index) => new ReportAttachmentViewModel(
                index, report.ReportId, att, mediaRuntime, openLightbox, openExternal)).ToList();
            Changes = new ChangeSectionViewModel(report.Changes, report.Documents, navigation, activeDocument, zoomFactor,
                report.ReportId, isImported);
        }
        public AgentReport Report { get; }
        public string Summary => Report.Summary;
        public string Outcome => Report.Outcome;
        public string OutcomeLabel => ReportPresentationText.Outcome(Outcome);
        public string TimeText => ReportPresentationText.Time(Report.CreatedUtc, _now());
        public string TaskId => Report.TaskId;
        public string ModelName => ReportPresentationText.ModelName(Report);
        /// <summary>Imported from a .bwreport file (RC-UI-03): no History on this machine, links match by model name.</summary>
        public bool IsImported => Report.Share != null;
        public string SharedBy => Report.Share?.SharedBy;
        public string SharedNote => Report.Share?.SharedNote;
        public string CreatedOnText => IsImported && Report.Source?.HostYear is int year
            ? L.T("reports.shared.createdOn", ("year", year)) : null;

        /// <summary>
        /// RC-AGT-01: for an imported report whose documents all have another name than the open model, the banner
        /// text that hands the re-link to the agent; null otherwise (local report, no open model, or a name matches).
        /// </summary>
        public string RebindBannerText(ActiveDocumentIdentity active)
        {
            if (!IsImported || active == null || Links.Count == 0) return null;
            var documents = (Report.Documents ?? new List<ReportDocument>()).Where(d => d != null).ToList();
            if (documents.Count == 0 || documents.Any(d => ReportDocumentMatch.Matches(d, active))) return null;
            var reportName = documents.Select(d => ReportMatchName.Normalize(d.MatchName ?? d.Title)).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
            var activeName = ReportMatchName.Normalize(active.MatchName ?? active.Title) ?? "";
            return L.T("reports.agent.banner", ("report", reportName), ("active", activeName));
        }
        public MarkdownParseResult Body { get; }
        public IReadOnlyList<ReportLinkViewModel> Links { get; }
        public IReadOnlyList<ReportAttachmentViewModel> Attachments { get; }
        public ChangeSectionViewModel Changes { get; }
        internal bool HistoryExpanded;
        internal int HistoryCallOffset, HistoryElementOffset;
        // Reading state belongs to the detail, not a disposable Compact/Wide visual tree.
        internal Dictionary<int, bool> ExpandedBodySections { get; } = new Dictionary<int, bool>();
        internal Dictionary<int, int> BodyTablePages { get; } = new Dictionary<int, int>();
        public void UpdateActiveDocument()
        {
            foreach (var link in Links) link.UpdateActiveDocument();
            Changes.UpdateActiveDocument();
        }
    }
}
