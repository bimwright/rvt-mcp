using System;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Presentation;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    /// <summary>An executed call in the report, including calls which made no model changes.</summary>
    public sealed class ReportCallViewModel
    {
        public ReportCallViewModel(ReportCallReference call)
        {
            Call = call ?? throw new ArgumentNullException(nameof(call));
        }
        public ReportCallReference Call { get; }
        public string Tool => Call.Tool;
        public string TimeText => DateTime.TryParse(Call.At, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
            ? ReportPresentationText.Time(ReportJson.FormatUtc(at), DateTime.Now) : "";
        public string OutcomeText => Call.Success == false ? L.T("reports.history.callFailed")
            : Call.Success == true ? L.T("reports.history.callSucceeded") : L.T("reports.history.callUnknown");
        public string ReadOnlyText => Call.ReadOnly == true ? L.T("reports.history.readOnly") : "";
        public string DocumentTitle => Call.DocumentTitle;
        public bool ShowDocument => !string.IsNullOrEmpty(DocumentTitle);
    }
}
