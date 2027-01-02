using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;

namespace RvtMcp.Plugin.Reports.Revit
{
    /// <summary>
    /// Runs report attachment validation, TOCTOU handle verification, SHA-256 hashing, thumbnail
    /// encoding, and staging on the transport worker thread BEFORE <c>ExternalEvent.Raise()</c>
    /// so Revit's UI thread never performs image decoding or file I/O (BW-REPORT-002 RV-SEC-02).
    /// </summary>
    internal static class ReportMediaPreStager
    {
        internal static void StageIfNeeded(PendingRequest pending)
        {
            if (pending == null || !string.Equals(pending.CommandName, "report_task_result", StringComparison.Ordinal))
                return;

            JObject requestParams;
            try
            {
                requestParams = string.IsNullOrWhiteSpace(pending.ParamsJson)
                    ? null
                    : JObject.Parse(pending.ParamsJson);
            }
            catch
            {
                // Let SchemaValidator / ReportTaskResultHandler report invalid JSON parameters cleanly.
                return;
            }

            if (requestParams == null)
                return;

            var attachmentsToken = requestParams["attachments"];
            if (attachmentsToken == null || attachmentsToken.Type == JTokenType.Null)
                return;

            try
            {
                var inputs = ReportAttachmentLimits.ParseAttachmentInputs(attachmentsToken);
                if (inputs == null)
                    return;

                if (inputs.Count == 0)
                {
                    pending.StagedAttachments = new StagedMediaBatch
                    {
                        OperationId = pending.LogId,
                        UpdateMode = ReportAttachmentUpdateMode.Clear
                    };
                    return;
                }

                pending.StagedAttachments = ReportServices.MediaStore.StageFromCaptures(
                    pending.LogId,
                    inputs,
                    PathAllowlist.CapturesDirectory,
                    ReportThumbnailEncoder.Encode);
            }
            catch (ArgumentException ex)
            {
                pending.StagedAttachmentsError = "INVALID_ARGUMENT: " + ex.Message;
            }
            catch (JsonException ex)
            {
                pending.StagedAttachmentsError = "INVALID_ARGUMENT: " + ex.Message;
            }
            catch (Exception ex)
            {
                pending.StagedAttachmentsError = "REPORT_MEDIA_STAGE_FAILED: " + ex.Message;
                CleanupIfRejected(pending);
            }
        }

        internal static void CleanupIfRejected(PendingRequest pending)
        {
            var staged = pending?.TakeStagedAttachments();
            if (staged == null)
                return;

            if (!string.IsNullOrWhiteSpace(staged.OperationId))
            {
                try
                {
                    ReportServices.MediaStore.CleanupStaged(staged.OperationId);
                }
                catch
                {
                }
            }
        }
    }
}
