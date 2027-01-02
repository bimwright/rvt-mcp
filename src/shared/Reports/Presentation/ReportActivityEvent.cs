namespace RvtMcp.Plugin.Reports.Presentation
{
    /// <summary>
    /// Host-free event describing a user interaction in the Reports window, passed to the add-in's
    /// structured activity log without coupling the view model or WPF tests to disk I/O.
    /// </summary>
    public sealed class ReportActivityEvent
    {
        public string Action { get; set; }
        public string ReportId { get; set; }
        public string AttachmentId { get; set; }
        public bool IsImported { get; set; }
        public string Summary { get; set; }
        public string Trigger { get; set; }
        public string Filter { get; set; }
        public string Mode { get; set; }
        public int? ZoomPercent { get; set; }
        public string Outcome { get; set; }
        public string Status { get; set; }
        public bool? Success { get; set; }
        public bool? IncludeChanges { get; set; }
        public int? CallOffset { get; set; }
        public int? ElementOffset { get; set; }
        public int? ImportedCount { get; set; }
        public int? ReplacedCount { get; set; }
        public int? SkippedCount { get; set; }
        public int? FailedCount { get; set; }
        public string Error { get; set; }
    }
}
