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
        /// <summary>Test seam: redirects <see cref="GetReport"/> and <see cref="RuntimeToolFilter.AttachReportImage"/> away from real %LOCALAPPDATA%.</summary>
        internal static string DataRootOverrideForTests;

        [McpServerTool(Name = "revit_get_report", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Read locally saved Agent Reports and their image attachments without connecting to Revit. " +
            "Omit report_id to list newest-first reports (offset >= 0, limit 1-50, default 20). " +
            "Pass report_id (32-char hex) to read one report's body, links, recorded changes, and attachment manifest. " +
            "Pass report_id and attachment_id to inspect one attachment; variant is full (default) or thumbnail, and include_image=true (default) attaches one inline image when within the MCP response cap " +
            "(if full exceeds the cap, re-query with variant=\"thumbnail\"). Read-only local data; imported .bwreport files are excluded.")]
        public static string GetReport(string report_id = null, int offset = 0, int limit = 20, string attachment_id = null, string variant = "full", bool include_image = true)
        {
            _ = include_image; // Handled server-side by RuntimeToolFilter.AttachReportImage.
            try
            {
                var normalizedReportId = string.IsNullOrWhiteSpace(report_id) ? null : report_id.Trim();
                var normalizedAttachmentId = string.IsNullOrWhiteSpace(attachment_id) ? null : attachment_id.Trim();
                var normalizedVariant = string.IsNullOrWhiteSpace(variant) ? "full" : variant.Trim().ToLowerInvariant();
                if (normalizedVariant != "full" && normalizedVariant != "thumbnail")
                    throw new ArgumentException("INVALID_ARGUMENT: variant must be 'full' or 'thumbnail'.");

                var lookup = new RvtMcp.Plugin.Reports.History.ReportLookup(DataRootOverrideForTests);
                if (normalizedReportId == null)
                {
                    if (normalizedAttachmentId != null)
                        throw new ArgumentException("INVALID_ARGUMENT: report_id is required when attachment_id is supplied.");
                    return lookup.ReadList(offset, limit).ToString(Newtonsoft.Json.Formatting.None);
                }

                if (normalizedAttachmentId != null)
                    return lookup.ReadAttachment(normalizedReportId, normalizedAttachmentId, normalizedVariant).ToString(Newtonsoft.Json.Formatting.None);

                if (offset < 0)
                    throw new ArgumentException("INVALID_ARGUMENT: offset must be nonnegative.");
                if (limit < 1 || limit > RvtMcp.Plugin.Reports.History.ReportLookup.MaxLimit)
                    throw new ArgumentException($"INVALID_ARGUMENT: limit must be between 1 and {RvtMcp.Plugin.Reports.History.ReportLookup.MaxLimit}.");

                return lookup.ReadReport(normalizedReportId).ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex) { return $"Error: {ErrorSanitizer.Sanitize(ex.Message)}"; }
        }

        [McpServerTool(Name = "revit_get_report_activity", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Read recent user interactions logged by the Revit Reports window (link clicks, navigation outcomes and element diagnostics, Quick Preview, report selection, filter/mode switches, history paging, share/import/delete, Lightbox). " +
            "Use when the user says they clicked or encountered an issue in the Reports window, or to see what report item they just inspected. Read-only local data; no Revit connection required. " +
            "limit is 1-100 (default 20, newest first); optional filters: report_id (32-char hex), action (link_navigate|quick_preview|report_selected|window_opened|window_closed|filter_changed|mode_changed|zoom_changed|history_loaded|report_deleted|report_exported|report_imported|rebind_prompt_copied|lightbox_opened|lightbox_closed), " +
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
            "Optional call_ids: JSON array of up to 256 _report_capture.call_id values to isolate interleaved jobs (resends keep scope). " +
            "Optional attachments: JSON array of up to 12 PNG/JPEG images from captures ({id, source_path, expected_sha256?, kind?, caption?, view_name?, option_id?}; max 4 MiB/file, 24 MiB total, <=4096 px/edge); reference in body with ![caption](attachment:<id>). " +
            "Agent-reported; does not change the model.")]
        public static async Task<string> ReportTaskResult(string task_id, string outcome, string summary, string body = null, string call_ids = null, string attachments = null)
            => await ToolGateway.CallWithParamsAsync("report_task_result", () =>
            {
                var error = ReportLimits.Validate(task_id, outcome, summary, body);
                if (error != null) throw new ArgumentException(error);
                var parsedCallIds = ReportCallContext.ParseCallIds(call_ids);
                var normalizedCallIds = parsedCallIds == null ? null : Newtonsoft.Json.JsonConvert.SerializeObject(parsedCallIds);
                var parsedAttachments = ReportAttachmentLimits.ParseAttachmentInputs(attachments);
                var normalizedAttachments = parsedAttachments == null ? null : Newtonsoft.Json.JsonConvert.SerializeObject(parsedAttachments);
                return new { task_id, outcome, summary, body, call_ids = normalizedCallIds, attachments = normalizedAttachments };
            });

        [McpServerTool(Name = "revit_show_report", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description(
            "Open the Reports window in Revit on one saved agent report, as a click on its toast does. Use it when the user asks to see a report, instead of telling them where to click; " +
            "do not call it after every revit_report_task_result, because the toast already offers the report. Does not change the model. " +
            "report_id is the 32-character hexadecimal report_id returned by revit_report_task_result. " +
            "Optional attachment_id targets one saved attachment (^[a-z0-9][a-z0-9_-]{0,31}$); open_lightbox=true opens the Lightbox overlay directly (on attachment_id if given, else the first attachment). " +
            "REPORT_NOT_FOUND means the user or retention deleted it. " +
            "Example: report_id=\"0123456789abcdef0123456789abcdef\".")]
        public static async Task<string> ShowReport(string report_id, string attachment_id = null, bool open_lightbox = false)
            => await ToolGateway.CallWithParamsAsync("show_report", () =>
            {
                if (report_id?.Length != 32 || !Guid.TryParseExact(report_id, "N", out _))
                    throw new ArgumentException("report_id must be the 32-character hexadecimal report_id returned by revit_report_task_result.");
                string normalizedAttachmentId = null;
                if (!string.IsNullOrWhiteSpace(attachment_id))
                {
                    normalizedAttachmentId = attachment_id.Trim();
                    if (!ReportAttachmentLimits.IsValidAttachmentId(normalizedAttachmentId))
                        throw new ArgumentException("INVALID_ARGUMENT: attachment_id must match ^[a-z0-9][a-z0-9_-]{0,31}$ and must not be a reserved Windows device name.");
                }
                return new { report_id = report_id.ToLowerInvariant(), attachment_id = normalizedAttachmentId, open_lightbox = open_lightbox ? (bool?)true : null };
            });
    }
}
