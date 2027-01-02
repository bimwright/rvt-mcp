using System.Collections.Generic;
using Newtonsoft.Json;

namespace RvtMcp.Plugin.Reports.Model
{
    public sealed class AgentReport
    {
        [JsonProperty("schema_version")]
        public int SchemaVersion { get; set; } = 1;
        [JsonProperty("report_id")]
        public string ReportId { get; set; }
        [JsonProperty("task_id")]
        public string TaskId { get; set; }
        [JsonProperty("outcome")]
        public string Outcome { get; set; }
        [JsonProperty("summary")]
        public string Summary { get; set; }
        [JsonProperty("body")]
        public string Body { get; set; }
        [JsonProperty("created_utc")]
        public string CreatedUtc { get; set; }
        [JsonProperty("updated_utc")]
        public string UpdatedUtc { get; set; }
        [JsonProperty("source")]
        public ReportSource Source { get; set; }
        [JsonProperty("documents")]
        public List<ReportDocument> Documents { get; set; } = new List<ReportDocument>();
        [JsonProperty("links")]
        public List<ReportLink> Links { get; set; } = new List<ReportLink>();
        [JsonProperty("attachments", NullValueHandling = NullValueHandling.Ignore)]
        public List<ReportAttachment> Attachments { get; set; }
        [JsonProperty("changes")]
        public ReportChanges Changes { get; set; }
        /// <summary>Set only on a report imported from a .bwreport file (BW-REPORT-001 RC-SHR-04); a local report has none.</summary>
        [JsonProperty("share", NullValueHandling = NullValueHandling.Ignore)]
        public ReportShare Share { get; set; }
    }

    /// <summary>Where an imported report came from.</summary>
    public sealed class ReportShare
    {
        [JsonProperty("source_product")]
        public string SourceProduct { get; set; }
        [JsonProperty("source_report_id")]
        public string SourceReportId { get; set; }
        [JsonProperty("shared_by")]
        public string SharedBy { get; set; }
        [JsonProperty("shared_note")]
        public string SharedNote { get; set; }
        [JsonProperty("exported_utc")]
        public string ExportedUtc { get; set; }
        [JsonProperty("imported_utc")]
        public string ImportedUtc { get; set; }
    }

    public sealed class ReportSource
    {
        [JsonProperty("client_session", NullValueHandling = NullValueHandling.Ignore)]
        public string ClientSession { get; set; }
        [JsonProperty("capture_scope", NullValueHandling = NullValueHandling.Ignore)]
        public string CaptureScope { get; set; }
        public static string TaskKey(string taskId, string session) => session == null ? "process:" + taskId : "client:" + session + ":" + taskId;
        [JsonProperty("target_id")]
        public string TargetId { get; set; }
        [JsonProperty("pid")]
        public int Pid { get; set; }
        [JsonProperty("host_year")]
        public int HostYear { get; set; }
        [JsonProperty("process_start_utc")]
        public string ProcessStartUtc { get; set; }
    }
}
