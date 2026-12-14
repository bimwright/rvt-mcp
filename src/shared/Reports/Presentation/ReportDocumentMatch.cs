using System;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    public sealed class ActiveDocumentIdentity
    {
        public string Token { get; set; }
        public string ModelKey { get; set; }
        public string Title { get; set; }
        /// <summary>See <see cref="ReportDocument.MatchName"/>.</summary>
        public string MatchName { get; set; }
    }

    public static class ReportDocumentMatch
    {
        /// <summary>
        /// A local report matches by session token or model key. An imported report carries neither (the export
        /// removes them), so it matches by model name instead (BW-REPORT-001 RC-MAT-01).
        /// </summary>
        public static bool Matches(ReportDocument doc, ActiveDocumentIdentity active)
        {
            if (doc == null || active == null) return false;
            if (doc.Token == null && doc.ModelKey == null) return ReportMatchName.Same(doc.MatchName, active.MatchName);
            return (doc.Token != null && string.Equals(doc.Token, active.Token, StringComparison.Ordinal))
                || (doc.ModelKey != null && string.Equals(doc.ModelKey, active.ModelKey, StringComparison.Ordinal));
        }
    }
}
