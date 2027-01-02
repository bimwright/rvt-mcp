using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Changes;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;

namespace RvtMcp.Plugin.Reports.Binding
{
    public sealed class ReportBuildResult
    {
        public AgentReport Report { get; set; }
        public ReportLinkCheck LinkCheck { get; set; }
        public ReportAttachmentCheck AttachmentCheck { get; set; }
        public ReportSaveResult Saved { get; set; }
    }

    public sealed class ReportAttachmentCheck
    {
        [JsonProperty("saved")]
        public List<ReportSavedAttachmentSummary> Saved { get; set; } = new List<ReportSavedAttachmentSummary>();
        [JsonProperty("rejected")]
        public List<RejectedAttachment> Rejected { get; set; } = new List<RejectedAttachment>();
        [JsonProperty("unresolved")]
        public List<ReportUnresolvedAttachment> Unresolved { get; set; } = new List<ReportUnresolvedAttachment>();
    }

    public sealed class ReportSavedAttachmentSummary
    {
        [JsonProperty("id")]
        public string Id { get; set; }
        [JsonProperty("file")]
        public string File { get; set; }
        [JsonProperty("thumb_file")]
        public string ThumbFile { get; set; }
        [JsonProperty("kind")]
        public string Kind { get; set; }
        [JsonProperty("mime_type")]
        public string MimeType { get; set; }
        [JsonProperty("byte_size")]
        public long ByteSize { get; set; }
        [JsonProperty("thumb_byte_size")]
        public long ThumbByteSize { get; set; }
        [JsonProperty("width")]
        public int Width { get; set; }
        [JsonProperty("height")]
        public int Height { get; set; }
        [JsonProperty("sha256")]
        public string Sha256 { get; set; }
    }

    public sealed class ReportLinkCheck
    {
        [JsonProperty("total")]
        public int Total { get; set; }
        [JsonProperty("resolved")]
        public int Resolved { get; set; }
        [JsonProperty("unresolved")]
        public List<ReportUnresolvedLink> Unresolved { get; set; } = new List<ReportUnresolvedLink>();
        [JsonProperty("warnings")]
        public List<ReportLinkWarning> Warnings { get; set; } = new List<ReportLinkWarning>();
    }

    public sealed class ReportUnresolvedLink
    {
        [JsonProperty("label")]
        public string Label { get; set; }
        [JsonProperty("target")]
        public string Target { get; set; }
        [JsonProperty("reason")]
        public string Reason { get; set; }
        [JsonProperty("ids", NullValueHandling = NullValueHandling.Ignore)]
        public List<long> Ids { get; set; }
    }

    public sealed class ReportLinkWarning
    {
        [JsonProperty("target")]
        public string Target { get; set; }
        [JsonProperty("reason")]
        public string Reason { get; set; }
    }

    public static class ReportBuilder
    {
        public static bool ResolvePreStagedAttachments(
            JToken attachmentsToken,
            StagedMediaBatch stagedAttachments,
            string stagedError,
            out StagedMediaBatch resolvedBatch,
            out string error)
        {
            resolvedBatch = null;
            error = null;

            if (!string.IsNullOrEmpty(stagedError))
            {
                error = stagedError;
                return false;
            }

            if (stagedAttachments != null)
            {
                resolvedBatch = stagedAttachments;
                return true;
            }

            if (attachmentsToken == null || attachmentsToken.Type == JTokenType.Null)
                return true;

            IReadOnlyList<ReportAttachmentInput> inputs;
            try
            {
                inputs = ReportAttachmentLimits.ParseAttachmentInputs(attachmentsToken);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is JsonException)
            {
                error = "INVALID_ARGUMENT: " + ex.Message;
                return false;
            }

            if (inputs == null)
                return true;

            if (inputs.Count == 0)
            {
                resolvedBatch = new StagedMediaBatch
                {
                    OperationId = Guid.NewGuid().ToString("N"),
                    UpdateMode = ReportAttachmentUpdateMode.Clear
                };
                return true;
            }

            error = "REPORT_MEDIA_NOT_PRE_STAGED: Report attachments must be pre-staged on the transport worker thread before entering Revit's UI thread.";
            return false;
        }

        public static ReportBuildResult BuildAndSave(string taskId, string outcome, string summary, string body,
            IReportResolver resolver, ReportSource source, ReportChangeBuffer buffer, ReportStore store,
            ReportSubmissionScope scope = null, StagedMediaBatch stagedMedia = null, ReportMediaStore mediaStore = null)
        {
            scope = scope ?? new ReportSubmissionScope { Session = source?.ClientSession };
            AgentReport prior = null;
            var priorLoaded = false;
            AgentReport LoadPriorOnce()
            {
                if (!priorLoaded)
                {
                    prior = store.LoadForTask(taskId, scope.Session);
                    priorLoaded = true;
                }
                return prior;
            }

            var changes = buffer.TakeForReport(taskId, LoadPriorOnce, scope);
            if (!priorLoaded)
                LoadPriorOnce();

            if (scope.Session != null)
            {
                source = source ?? new ReportSource();
                source.ClientSession = scope.Session;
                source.CaptureScope = buffer.ScopeFor(taskId, scope.Session, scope.Kind);
            }

            var priorAttachments = prior?.Attachments;
            var result = Build(taskId, outcome, summary, body, resolver, changes, source, stagedMedia, priorAttachments);
            var effectiveMediaStore = mediaStore ?? store.MediaStore;
            var hasMediaToCommit = stagedMedia != null
                && stagedMedia.UpdateMode == ReportAttachmentUpdateMode.Replace
                && stagedMedia.Staged.Count > 0;
            CommitMediaResult commit = null;
            List<string> oldFilesToDelete = null;
            var stagedHandled = false;

            try
            {
                Action<string> commitAction = null;
                Action<string> rollbackAction = null;
                Action<string> cleanupAction = null;

                if (hasMediaToCommit)
                {
                    var stagedIds = new HashSet<string>(StringComparer.Ordinal);
                    for (var i = 0; i < stagedMedia.Staged.Count; i++)
                    {
                        var id = stagedMedia.Staged[i]?.Metadata?.Id;
                        if (!string.IsNullOrEmpty(id)) stagedIds.Add(id);
                    }

                    List<ReportAttachment> preserved = null;
                    if (result.Report.Attachments != null)
                    {
                        for (var i = 0; i < result.Report.Attachments.Count; i++)
                        {
                            var att = result.Report.Attachments[i];
                            if (att != null && !string.IsNullOrEmpty(att.Id) && !stagedIds.Contains(att.Id))
                            {
                                if (preserved == null) preserved = new List<ReportAttachment>();
                                preserved.Add(att);
                            }
                        }
                    }

                    commitAction = finalReportId =>
                    {
                        commit = effectiveMediaStore.CommitStaged(
                            stagedMedia.OperationId, finalReportId, stagedMedia, priorAttachments, preserved);
                        stagedHandled = true;
                        SyncSavedAttachmentFileNames(result.AttachmentCheck, result.Report.Attachments);
                        oldFilesToDelete = CollectUnreferencedActiveFileNames(priorAttachments, result.Report.Attachments);
                    };
                    rollbackAction = finalReportId =>
                    {
                        if (commit == null) return;
                        if (prior == null)
                            effectiveMediaStore.DeleteReportArtifacts(finalReportId);
                        else
                            effectiveMediaStore.DeleteFilesBestEffort(finalReportId, commit.NewlyMovedFiles);
                    };
                    cleanupAction = finalReportId =>
                    {
                        if (oldFilesToDelete != null && oldFilesToDelete.Count > 0)
                            effectiveMediaStore.DeleteFilesBestEffort(finalReportId, oldFilesToDelete);
                    };
                }
                else
                {
                    oldFilesToDelete = CollectUnreferencedActiveFileNames(priorAttachments, result.Report.Attachments);
                    if (oldFilesToDelete.Count > 0)
                    {
                        cleanupAction = finalReportId =>
                            effectiveMediaStore.DeleteFilesBestEffort(finalReportId, oldFilesToDelete);
                    }
                }

                result.Saved = store.SaveWithMedia(
                    result.Report,
                    expectedExistingReportId: prior?.ReportId,
                    commitMedia: commitAction,
                    rollbackMedia: rollbackAction,
                    cleanupOldMedia: cleanupAction);
                buffer.ConfirmSaved(taskId, scope.Session);
                return result;
            }
            finally
            {
                if (!stagedHandled && stagedMedia != null && !string.IsNullOrWhiteSpace(stagedMedia.OperationId))
                    effectiveMediaStore.CleanupStaged(stagedMedia.OperationId);
            }
        }

        public static ReportBuildResult Build(string taskId, string outcome, string summary, string body,
            IReportResolver resolver, ReportChangeSet changes, ReportSource source,
            StagedMediaBatch stagedMedia = null, IReadOnlyList<ReportAttachment> priorAttachments = null)
        {
            var report = new AgentReport
            {
                TaskId = taskId,
                Outcome = outcome,
                Summary = SecretMasker.Mask(summary),
                Source = source
            };
            var check = new ReportLinkCheck();
            var references = new Dictionary<string, string>();
            var active = resolver?.ActiveDocument;
            AddDocument(report, references, active);

            Dictionary<string, int> attachmentIndices = null;
            var mergedAttachments = MergeAttachments(stagedMedia, priorAttachments);
            if (mergedAttachments != null && mergedAttachments.Count > 0)
            {
                report.Attachments = mergedAttachments;
                attachmentIndices = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var i = 0; i < report.Attachments.Count; i++)
                {
                    var meta = report.Attachments[i];
                    if (meta == null || string.IsNullOrEmpty(meta.Id)) continue;
                    attachmentIndices[meta.Id] = i;
                }
            }

            List<ReportUnresolvedAttachment> unresolvedAttachments = null;
            if (body != null)
            {
                var parsed = MarkdownLiteParser.Parse(MaskBody(body), ReportParseMode.Raw);
                var indices = new Dictionary<int, int>();
                for (var i = 0; i < parsed.Links.Count; i++)
                {
                    var occurrence = parsed.Links[i];
                    check.Total++;
                    if (occurrence.Reason != null)
                    {
                        AddUnresolved(check, occurrence, occurrence.Reason);
                        continue;
                    }

                    var syntax = occurrence.Syntax;
                    var document = syntax.DocumentToken == null ? active : resolver?.FindDocument(syntax.DocumentToken);
                    if (document == null || document.Token == null)
                    {
                        AddUnresolved(check, occurrence, syntax.DocumentToken == null ? "no_document" : "document_not_open");
                        continue;
                    }

                    var link = new ReportLink { Label = occurrence.Label };
                    var missing = new List<long>();
                    foreach (var id in syntax.Ids)
                    {
                        var element = resolver?.FindElement(document.Token, id);
                        if (element == null) missing.Add(id);
                        else link.Elements.Add(element);
                    }
                    if (syntax.ViewId.HasValue)
                    {
                        link.View = resolver?.FindView(document.Token, syntax.ViewId.Value);
                        if (link.View == null)
                            check.Warnings.Add(new ReportLinkWarning { Target = occurrence.Target, Reason = "view_hint_invalid" });
                    }
                    if (link.Elements.Count == 0)
                    {
                        AddUnresolved(check, occurrence, "element_not_found");
                        continue;
                    }
                    if (missing.Count > 0) AddUnresolved(check, occurrence, "element_not_found", missing);
                    link.Doc = AddDocument(report, references, document);
                    indices.Add(i, report.Links.Count);
                    report.Links.Add(link);
                    check.Resolved++;
                }
                report.Body = ReportBodyCanonicalizer.Canonicalize(
                    parsed.Body, parsed.Links, indices,
                    parsed.Attachments, attachmentIndices, out unresolvedAttachments);
            }

            ReportAttachmentCheck attachmentCheck = null;
            if (stagedMedia != null || (unresolvedAttachments != null && unresolvedAttachments.Count > 0))
            {
                attachmentCheck = new ReportAttachmentCheck();
                if (report.Attachments != null)
                {
                    for (var i = 0; i < report.Attachments.Count; i++)
                    {
                        var att = report.Attachments[i];
                        attachmentCheck.Saved.Add(new ReportSavedAttachmentSummary
                        {
                            Id = att.Id,
                            File = att.File,
                            ThumbFile = att.ThumbFile,
                            Kind = att.Kind,
                            MimeType = att.MimeType,
                            ByteSize = att.ByteSize,
                            ThumbByteSize = att.ThumbByteSize,
                            Width = att.Width,
                            Height = att.Height,
                            Sha256 = att.Sha256
                        });
                    }
                }
                if (stagedMedia?.Rejected != null)
                    attachmentCheck.Rejected.AddRange(stagedMedia.Rejected);
                if (unresolvedAttachments != null)
                    attachmentCheck.Unresolved.AddRange(unresolvedAttachments);
            }

            if (changes?.Changes != null)
            {
                foreach (var document in changes.Documents ?? new List<ReportDocument>())
                    AddDocument(report, references, document);
                report.Changes = new ReportChanges { Complete = changes.Changes.Complete, Truncated = changes.Changes.Truncated,
                    Scope = changes.Changes.Scope, Calls = changes.Changes.Calls?.ToList(), CaptureSequence = changes.Changes.CaptureSequence };
                foreach (var item in changes.Changes.Documents ?? new List<ReportDocumentChanges>())
                {
                    if (item == null || item.Doc == null || !references.TryGetValue(item.Doc, out var reference)) continue;
                    report.Changes.Documents.Add(new ReportDocumentChanges
                    {
                        Doc = reference,
                        Added = new List<ReportChangedElement>(item.Added ?? new List<ReportChangedElement>()),
                        Modified = new List<ReportChangedElement>(item.Modified ?? new List<ReportChangedElement>()),
                        Deleted = new List<ReportChangedElement>(item.Deleted ?? new List<ReportChangedElement>())
                    });
                }
            }
            return new ReportBuildResult { Report = report, LinkCheck = check, AttachmentCheck = attachmentCheck };
        }

        public static object CreateResponse(ReportBuildResult result, ReportSaveResult save, bool toastEnabled)
        {
            var changes = result.Report.Changes;
            object attached = null;
            if (changes != null)
            {
                var added = 0;
                var modified = 0;
                var deleted = 0;
                foreach (var document in changes.Documents)
                {
                    added += document.Added.Count;
                    modified += document.Modified.Count;
                    deleted += document.Deleted.Count;
                }
                attached = new { documents = changes.Documents.Count, added, modified, deleted, complete = changes.Complete,
                    truncated = changes.Truncated, scope = changes.Scope };
            }
            var response = new JObject
            {
                ["report_id"] = save.ReportId,
                ["replaced"] = save.Replaced,
                ["links"] = JToken.FromObject(result.LinkCheck),
                ["changes_attached"] = attached == null ? (JToken)JValue.CreateNull() : JToken.FromObject(attached),
                ["provenance"] = JToken.FromObject(new
                {
                    scope = result.Report.Source?.CaptureScope ?? changes?.Scope ?? "process",
                    client_session = result.Report.Source?.ClientSession,
                    total_call_references = changes?.Calls?.Count ?? 0,
                    calls = changes?.Calls?.Take(10).ToList(),
                    calls_truncated = (changes?.Calls?.Count ?? 0) > 10
                }),
                ["toast"] = toastEnabled ? "shown" : "disabled"
            };
            if (result.AttachmentCheck != null)
                response["attachments"] = JToken.FromObject(result.AttachmentCheck);
            return response;
        }

        // SecretMasker writes "[REDACTED]"; followed by "(" it would read as link markup the agent never wrote.
        // The .bwreport export masks the body the same way (BW-REPORT-001 RC-SHR-03).
        internal static string MaskBody(string body)
        {
            return SecretMasker.Mask(body).Replace("[REDACTED](", @"\[REDACTED\](");
        }

        private static void SyncSavedAttachmentFileNames(ReportAttachmentCheck check, IReadOnlyList<ReportAttachment> attachments)
        {
            if (check?.Saved == null || attachments == null)
                return;

            var byId = new Dictionary<string, ReportAttachment>(StringComparer.Ordinal);
            for (var i = 0; i < attachments.Count; i++)
            {
                var att = attachments[i];
                if (att != null && !string.IsNullOrEmpty(att.Id))
                    byId[att.Id] = att;
            }

            for (var i = 0; i < check.Saved.Count; i++)
            {
                var saved = check.Saved[i];
                if (saved != null && !string.IsNullOrEmpty(saved.Id) && byId.TryGetValue(saved.Id, out var att))
                {
                    saved.File = att.File;
                    saved.ThumbFile = att.ThumbFile;
                }
            }
        }

        private static List<ReportAttachment> MergeAttachments(
            StagedMediaBatch stagedMedia,
            IReadOnlyList<ReportAttachment> priorAttachments)
        {
            var mode = stagedMedia == null ? ReportAttachmentUpdateMode.Preserve : stagedMedia.UpdateMode;
            if (mode == ReportAttachmentUpdateMode.Preserve)
                return CloneValidAttachments(priorAttachments);

            if (mode == ReportAttachmentUpdateMode.Clear)
                return null;

            // Replace mode:
            // If ALL supplied items were rejected (0 staged, >0 rejected), preserve ALL prior valid attachments.
            if (stagedMedia.Staged.Count == 0 && stagedMedia.Rejected.Count > 0)
                return CloneValidAttachments(priorAttachments);

            if (stagedMedia.Staged.Count == 0)
                return null;

            var priorById = new Dictionary<string, ReportAttachment>(StringComparer.Ordinal);
            if (priorAttachments != null)
            {
                for (var i = 0; i < priorAttachments.Count; i++)
                {
                    var prev = priorAttachments[i];
                    if (prev != null && !string.IsNullOrEmpty(prev.Id) && !priorById.ContainsKey(prev.Id))
                        priorById[prev.Id] = prev;
                }
            }

            var merged = new List<ReportAttachment>(stagedMedia.Staged.Count + stagedMedia.Rejected.Count);
            var addedIds = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < stagedMedia.Staged.Count; i++)
            {
                var meta = stagedMedia.Staged[i]?.Metadata;
                if (meta == null || string.IsNullOrEmpty(meta.Id)) continue;
                if (addedIds.Add(meta.Id))
                    merged.Add(meta);
            }

            // Preserve any prior valid attachment whose replacement attempt in this resend was rejected.
            for (var i = 0; i < stagedMedia.Rejected.Count; i++)
            {
                var rejectedId = stagedMedia.Rejected[i]?.Id;
                if (!string.IsNullOrEmpty(rejectedId)
                    && !addedIds.Contains(rejectedId)
                    && priorById.TryGetValue(rejectedId, out var priorAtt))
                {
                    merged.Add(CloneAttachment(priorAtt));
                    addedIds.Add(rejectedId);
                }
            }

            return merged.Count > 0 ? merged : null;
        }

        private static List<ReportAttachment> CloneValidAttachments(IReadOnlyList<ReportAttachment> attachments)
        {
            if (attachments == null || attachments.Count == 0)
                return null;

            var list = new List<ReportAttachment>(attachments.Count);
            for (var i = 0; i < attachments.Count; i++)
            {
                var att = attachments[i];
                if (att != null && !string.IsNullOrEmpty(att.Id))
                    list.Add(CloneAttachment(att));
            }
            return list.Count > 0 ? list : null;
        }

        private static ReportAttachment CloneAttachment(ReportAttachment src)
        {
            return new ReportAttachment
            {
                Id = src.Id,
                File = src.File,
                ThumbFile = src.ThumbFile,
                ThumbSha256 = src.ThumbSha256,
                ThumbByteSize = src.ThumbByteSize,
                ThumbWidth = src.ThumbWidth,
                ThumbHeight = src.ThumbHeight,
                Storage = src.Storage,
                Kind = src.Kind,
                Caption = src.Caption,
                MimeType = src.MimeType,
                Sha256 = src.Sha256,
                ByteSize = src.ByteSize,
                Width = src.Width,
                Height = src.Height,
                ViewName = src.ViewName,
                OptionId = src.OptionId,
                ExpiresUtc = src.ExpiresUtc
            };
        }

        private static List<string> CollectUnreferencedActiveFileNames(
            IReadOnlyList<ReportAttachment> priorAttachments,
            IReadOnlyList<ReportAttachment> finalAttachments)
        {
            var names = new List<string>();
            if (priorAttachments == null || priorAttachments.Count == 0) return names;

            var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (finalAttachments != null)
            {
                for (var i = 0; i < finalAttachments.Count; i++)
                {
                    var att = finalAttachments[i];
                    if (att == null) continue;
                    if (!string.Equals(att.Storage ?? ReportAttachmentStorage.Active, ReportAttachmentStorage.Active, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrEmpty(att.File)) kept.Add(att.File);
                    if (!string.IsNullOrEmpty(att.ThumbFile)) kept.Add(att.ThumbFile);
                }
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < priorAttachments.Count; i++)
            {
                var att = priorAttachments[i];
                if (att == null) continue;
                if (!string.Equals(att.Storage ?? ReportAttachmentStorage.Active, ReportAttachmentStorage.Active, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrEmpty(att.File) && !kept.Contains(att.File) && seen.Add(att.File))
                    names.Add(att.File);
                if (!string.IsNullOrEmpty(att.ThumbFile) && !kept.Contains(att.ThumbFile) && seen.Add(att.ThumbFile))
                    names.Add(att.ThumbFile);
            }
            return names;
        }

        private static void AddUnresolved(ReportLinkCheck check, MarkdownLinkOccurrence occurrence, string reason, List<long> ids = null)
        {
            check.Unresolved.Add(new ReportUnresolvedLink { Label = occurrence.Label, Target = occurrence.Target, Reason = reason, Ids = ids });
        }

        private static string AddDocument(AgentReport report, Dictionary<string, string> references, ReportDocument document)
        {
            if (document?.Token == null) return null;
            if (references.TryGetValue(document.Token, out var reference)) return reference;
            reference = "d" + report.Documents.Count.ToString(CultureInfo.InvariantCulture);
            references.Add(document.Token, reference);
            report.Documents.Add(new ReportDocument
            {
                Ref = reference,
                Token = document.Token,
                ModelKey = document.ModelKey,
                Title = document.Title,
                IsFamily = document.IsFamily,
                Kind = document.Kind,
                MatchName = document.MatchName
            });
            return reference;
        }
    }
}
