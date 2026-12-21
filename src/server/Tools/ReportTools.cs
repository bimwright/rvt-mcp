using System;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("meta")]
    public class ReportTools
    {
        [McpServerTool(Name = "revit_get_report_activity", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Read recent user interactions logged by the Revit Reports window (link clicks, navigation outcomes and element diagnostics, Quick Preview, report selection, filter/mode switches, history paging, share/import/delete). " +
            "Use when the user says they clicked or encountered an issue in the Reports window, or to see what report item they just inspected. Read-only local data; no Revit connection required. " +
            "limit is 1-100 (default 20, newest first); optional filters: report_id (32-char hex), action (link_navigate|quick_preview|report_selected|window_opened|window_closed|filter_changed|mode_changed|zoom_changed|history_loaded|report_deleted|report_exported|report_imported|rebind_prompt_copied), " +
            "only_errors (true to keep failures/warnings only), since_minutes (1-10080), revit_year (2022-2027). Untrusted text from imported reports is omitted. " +
            "Example: limit=15, only_errors=true, since_minutes=30.")]
        public static string GetReportActivity(int limit = 20, string report_id = null, string action = null, bool only_errors = false, int? since_minutes = null, string revit_year = null)
        {
            try
            {
                return new RvtMcp.Plugin.Reports.Activity.ReportActivityLookup()
                    .Read(limit, report_id, action, only_errors, since_minutes, revit_year)
                    .ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex) { return $"Error: {ErrorSanitizer.Sanitize(ex.Message)}"; }
        }

        [McpServerTool(Name = "revit_get_report_history", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Read exact SQLite History for a saved Agent Report: capture call IDs, record IDs, reasons and before/after. Disabled, pending, missing and legacy evidence are explicit. Read-only local data; no Revit connection required. Paginate calls and elements separately; element_offset applies to each call on the page. report_id is a 32-character hexadecimal report ID; offsets must be nonnegative, call_limit is 1-10 (default 5), element_limit is 1-25 (default 10). Example: report_id=\"0123456789abcdef0123456789abcdef\", call_offset=0, element_offset=0, call_limit=5, element_limit=10.")]
        public static string GetReportHistory(string report_id, int call_offset = 0, int element_offset = 0, int call_limit = 5, int element_limit = 10)
        {
            try
            {
                return new RvtMcp.Plugin.Reports.History.ReportHistoryLookup().Read(report_id, call_offset, element_offset, call_limit, element_limit).ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex) { return $"Error: {ErrorSanitizer.Sanitize(ex.Message)}"; }
        }

        [McpServerTool(Name = "revit_report_task_result", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Report a finished Revit task in the Reports window. Call once after verifying completion/failure/cancellation when elements changed or need review; never per tool or for chat-only answers. " +
            "task_id (1-80; resending in the same session/Revit replaces it), outcome (completed|failed|cancelled), summary (1 line, 1-120), body (optional Markdown: headings/lists/**bold**/*italic*/`code`/blocks/tables/---; literal underscores; max 32 KiB UTF-8). " +
            "Link elements: [label](revit:<id>[,<id>...][?view=<viewId>][&doc=<document_id>]) (?doc= without view; doc=<_target.document_id> for other open docs). Fix unresolved links and resend. " +
            "Optional call_ids: JSON array of up to 256 _report_capture.call_id values to isolate interleaved jobs (resends keep scope). Agent-reported; does not change the model.")]
        public static async Task<string> ReportTaskResult(string task_id, string outcome, string summary, string body = null, string call_ids = null)
            => await ToolGateway.CallWithParamsAsync("report_task_result", () =>
            {
                var error = ReportLimits.Validate(task_id, outcome, summary, body);
                if (error != null) throw new ArgumentException(error);
                var parsedCallIds = ReportCallContext.ParseCallIds(call_ids);
                var normalizedCallIds = parsedCallIds == null ? null : Newtonsoft.Json.JsonConvert.SerializeObject(parsedCallIds);
                return new { task_id, outcome, summary, body, call_ids = normalizedCallIds };
            });

        [McpServerTool(Name = "revit_show_report", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Open the Reports window in Revit on one saved agent report, as a click on its toast does. Use it when the user asks to see a report, instead of telling them where to click; " +
            "do not call it after every revit_report_task_result, because the toast already offers the report. Does not change the model. " +
            "report_id is the 32-character hexadecimal report_id returned by revit_report_task_result. REPORT_NOT_FOUND means the user or retention deleted it. " +
            "Example: report_id=\"0123456789abcdef0123456789abcdef\".")]
        public static async Task<string> ShowReport(string report_id)
            => await ToolGateway.CallWithParamsAsync("show_report", () =>
            {
                if (report_id?.Length != 32 || !Guid.TryParseExact(report_id, "N", out _))
                    throw new ArgumentException("report_id must be the 32-character hexadecimal report_id returned by revit_report_task_result.");
                return new { report_id = report_id.ToLowerInvariant() };
            });
    }
}
