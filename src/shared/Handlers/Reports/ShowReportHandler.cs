using System;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Revit;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Opens the Reports window on one saved agent report, the same way a click on its toast does.
    /// It reads nothing from the model and changes nothing; the user reads the report and follows its links.
    /// </summary>
    public sealed class ShowReportHandler : IRevitCommand
    {
        public string Name => "show_report";
        public string Description => "Open the Reports window on one saved agent report; changes nothing.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""report_id"":{""type"":""string""},""attachment_id"":{""type"":""string""},""open_lightbox"":{""type"":""boolean""}},""required"":[""report_id""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            string reportId;
            string attachmentId;
            bool openLightbox;
            try
            {
                var request = JObject.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson);
                reportId = request.Value<string>("report_id");
                attachmentId = request.Value<string>("attachment_id");
                openLightbox = request.Value<bool?>("open_lightbox") == true;
            }
            catch (Exception ex) { return CommandResult.Fail("Invalid JSON parameters: " + ex.Message); }
            if (reportId?.Length != 32 || !Guid.TryParseExact(reportId, "N", out _))
                return CommandResult.Fail("INVALID_ARGUMENT: report_id must be the 32-character hexadecimal report_id returned by revit_report_task_result.");
            reportId = reportId.ToLowerInvariant(); // saved IDs are lowercase and the window matches them exactly

            if (!string.IsNullOrWhiteSpace(attachmentId))
            {
                attachmentId = attachmentId.Trim();
                if (!ReportAttachmentLimits.IsValidAttachmentId(attachmentId))
                    return CommandResult.Fail("INVALID_ARGUMENT: attachment_id must match ^[a-z0-9][a-z0-9_-]{0,31}$ and must not be a reserved Windows device name.");
            }
            else
            {
                attachmentId = null;
            }

            string targetError;
            try { targetError = ReportServices.Store.ValidateShowReportTarget(reportId, attachmentId, openLightbox); }
            catch (Exception ex) { return CommandResult.Fail("REPORT_STORAGE_FAILED: the local reports folder could not be read: " + ex.Message); }
            if (targetError != null) return CommandResult.Fail(targetError);
            if (!ReportsModule.ShowReport(reportId, "show_report", attachmentId, openLightbox)) return CommandResult.Fail("UI_UNAVAILABLE: the Reports window is not available in this Revit session.");

            var response = new JObject
            {
                ["shown"] = true,
                ["report_id"] = reportId,
                ["note"] = "The Reports window is open on this report. Nothing was changed."
            };
            if (attachmentId != null) response["attachment_id"] = attachmentId;
            if (openLightbox) response["open_lightbox"] = true;
            return CommandResult.Ok(response);
        }
    }
}
