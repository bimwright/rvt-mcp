using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RvtMcp.Plugin.Reports.Model
{
    public static class ReportBodyCanonicalizer
    {
        public static string Canonicalize(string body, IReadOnlyList<MarkdownLinkOccurrence> links,
            IReadOnlyDictionary<int, int> resolvedIndices)
        {
            return Canonicalize(body, links, resolvedIndices, attachments: null, resolvedAttachmentIndices: null, out _);
        }

        public static string Canonicalize(
            string body,
            IReadOnlyList<MarkdownLinkOccurrence> links,
            IReadOnlyDictionary<int, int> resolvedLinkIndices,
            IReadOnlyList<MarkdownAttachmentOccurrence> attachments,
            IReadOnlyDictionary<string, int> resolvedAttachmentIndices,
            out List<ReportUnresolvedAttachment> unresolvedAttachments)
        {
            unresolvedAttachments = new List<ReportUnresolvedAttachment>();
            if (body == null) return null;

            var hasLinks = links != null && links.Count > 0;
            var hasAttachments = attachments != null && attachments.Count > 0;
            if (!hasLinks && !hasAttachments) return body;

            var edits = new List<TargetEdit>((links?.Count ?? 0) + (attachments?.Count ?? 0));
            if (hasLinks)
            {
                for (var i = 0; i < links.Count; i++)
                {
                    var link = links[i];
                    if (link == null || link.TargetLength < 6
                        || link.TargetStart < 0 || link.TargetStart > body.Length - link.TargetLength)
                        continue;

                    string replacement;
                    if (link.Reason == null && resolvedLinkIndices != null
                        && resolvedLinkIndices.TryGetValue(i, out var index) && index >= 0)
                    {
                        replacement = "revit:#" + index.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        // Preserve the suffix so invalid targets cannot change Markdown structure.
                        replacement = "revit-" + body.Substring(link.TargetStart + 6, link.TargetLength - 6);
                    }

                    edits.Add(new TargetEdit(link.TargetStart, link.TargetLength, replacement));
                }
            }

            if (hasAttachments)
            {
                for (var i = 0; i < attachments.Count; i++)
                {
                    var att = attachments[i];
                    if (att == null || att.TargetLength < 11
                        || att.TargetStart < 0 || att.TargetStart > body.Length - att.TargetLength)
                        continue;

                    string replacement;
                    if (att.Reason == null && att.AttachmentId != null && resolvedAttachmentIndices != null
                        && resolvedAttachmentIndices.TryGetValue(att.AttachmentId, out var attIndex) && attIndex >= 0)
                    {
                        replacement = "attachment:#" + attIndex.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        // Rewrite unknown/invalid attachment references to an inert prefix without breaking Markdown structure.
                        replacement = "attachment-" + body.Substring(att.TargetStart + 11, att.TargetLength - 11);
                        unresolvedAttachments.Add(new ReportUnresolvedAttachment
                        {
                            Target = att.Target,
                            AttachmentId = att.AttachmentId,
                            Reason = att.Reason ?? "attachment_not_found"
                        });
                    }

                    edits.Add(new TargetEdit(att.TargetStart, att.TargetLength, replacement));
                }
            }

            if (edits.Count == 0) return body;
            edits.Sort((a, b) => a.Start.CompareTo(b.Start));

            var result = new StringBuilder(body.Length);
            var position = 0;
            for (var i = 0; i < edits.Count; i++)
            {
                var edit = edits[i];
                if (edit.Start < position) continue;
                result.Append(body, position, edit.Start - position);
                result.Append(edit.Replacement);
                position = edit.Start + edit.Length;
            }
            result.Append(body, position, body.Length - position);
            return result.ToString();
        }

        private struct TargetEdit
        {
            public TargetEdit(int start, int length, string replacement)
            {
                Start = start;
                Length = length;
                Replacement = replacement;
            }

            public readonly int Start;
            public readonly int Length;
            public readonly string Replacement;
        }
    }
}
