using System;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Reads the report id of a successful report_task_result. The toast keeps it on that result's row, and a
    /// click on the row (expanded card only) opens the report; nothing else on the card opens anything.
    /// </summary>
    public static class ToastReportRoute
    {
        public const string ToolName = "report_task_result";

        /// <summary>The <c>report_id</c> of a successful report_task_result; null for anything else.</summary>
        public static string ReportIdFrom(string toolName, bool success, string resultJson)
        {
            if (!success || !string.Equals(toolName, ToolName, StringComparison.Ordinal) || string.IsNullOrEmpty(resultJson)) return null;
            try
            {
                var id = (JObject.Parse(resultJson)["report_id"] as JValue)?.Value as string;
                return id != null && Guid.TryParseExact(id, "N", out _) ? id : null;
            }
            catch (Exception) { return null; }
        }
    }
}
