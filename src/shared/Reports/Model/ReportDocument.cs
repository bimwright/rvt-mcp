using Newtonsoft.Json;

namespace RvtMcp.Plugin.Reports.Model
{
    public static class ReportDocumentKinds
    {
        public const string Cloud = "cloud";
        public const string Central = "central";
        public const string File = "file";
        public const string Detached = "detached";
        public const string Unsaved = "unsaved";
    }

    public sealed class ReportDocument
    {
        [JsonProperty("ref")]
        public string Ref { get; set; }
        [JsonProperty("token")]
        public string Token { get; set; }
        [JsonProperty("model_key")]
        public string ModelKey { get; set; }
        [JsonProperty("title")]
        public string Title { get; set; }
        [JsonProperty("is_family")]
        public bool IsFamily { get; set; }
        [JsonProperty("kind")]
        public string Kind { get; set; }
        /// <summary>
        /// The model's name as another machine sees it (BW-REPORT-001 RC-MAT-01): the central file's name for a central
        /// model or its local copy, otherwise the title. Only an imported report is matched by it.
        /// </summary>
        [JsonProperty("match_name", NullValueHandling = NullValueHandling.Ignore)]
        public string MatchName { get; set; }
    }
}
