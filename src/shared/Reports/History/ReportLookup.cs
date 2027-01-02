using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Storage;

namespace RvtMcp.Plugin.Reports.History
{
    /// <summary>
    /// Host-free, read-only local report reader for <c>revit_get_report</c> (BW-REPORT-002 RV-SEC-04, RV-MCP).
    /// Reads ONLY top-level <c>&lt;dataRoot&gt;\reports\*-&lt;32hex&gt;.json</c>; never reads <c>reports\imported\</c>.
    /// </summary>
    public sealed class ReportLookup
    {
        public const int DefaultLimit = 20;
        public const int MaxLimit = 50;
        private const long MaxReadBytes = 8L * 1024 * 1024;
        private const int MaxSummaryCacheEntries = 500;

        private static readonly object SummaryCacheGate = new object();
        private static readonly Dictionary<string, CachedSummary> SummaryCache =
            new Dictionary<string, CachedSummary>(StringComparer.OrdinalIgnoreCase);
        private static long _summaryAccessCounter;
        private static int _parsedListFiles;

        /// <summary>Total files opened and parsed by <see cref="ReadList"/> across instances (test observability).</summary>
        internal static int ParsedListFileCount => Volatile.Read(ref _parsedListFiles);

        internal static void ClearSummaryCacheForTests()
        {
            lock (SummaryCacheGate)
                SummaryCache.Clear();
        }

        private readonly string _dataRoot;
        private readonly string _reportsDirectory;
        private readonly ReportMediaStore _mediaStore;

        public ReportLookup(string dataRoot = null)
        {
            _dataRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(dataRoot)
                ? ReportMediaStore.DefaultDataRoot
                : dataRoot);
            _reportsDirectory = Path.Combine(_dataRoot, "reports");
            _mediaStore = new ReportMediaStore(_dataRoot);
        }

        public string DataRoot => _dataRoot;
        public ReportMediaStore MediaStore => _mediaStore;

        /// <summary>Lists newest-first local report summaries (excluding imported reports).</summary>
        public JObject ReadList(int offset = 0, int limit = DefaultLimit)
        {
            if (offset < 0)
                throw new ArgumentException("INVALID_ARGUMENT: offset must be nonnegative.");
            if (limit < 1 || limit > MaxLimit)
                throw new ArgumentException($"INVALID_ARGUMENT: limit must be between 1 and {MaxLimit}.");

            var items = new JArray();
            var total = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (Directory.Exists(_reportsDirectory))
            {
                FileInfo[] files;
                try
                {
                    files = new DirectoryInfo(_reportsDirectory)
                        .GetFiles("*.json")
                        .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                        .ToArray();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    throw new IOException("Cannot list local reports directory: " + ex.Message, ex);
                }

                for (var i = 0; i < files.Length; i++)
                {
                    if (!TryExtractReportId(files[i].Name, out var expectedId))
                        continue;

                    seen.Add(files[i].FullName);
                    var summary = ReadSummaryCached(files[i], expectedId, cacheable: i < MaxSummaryCacheEntries);
                    if (summary == null)
                        continue;

                    if (total >= offset && items.Count < limit)
                    {
                        var docTitles = new JArray();
                        if (summary.DocumentTitles != null)
                        {
                            for (var d = 0; d < summary.DocumentTitles.Length; d++)
                                docTitles.Add(summary.DocumentTitles[d]);
                        }

                        items.Add(new JObject
                        {
                            ["report_id"] = summary.ReportId,
                            ["task_id"] = summary.TaskId,
                            ["outcome"] = summary.Outcome,
                            ["summary"] = summary.Summary,
                            ["created_utc"] = summary.CreatedUtc,
                            ["updated_utc"] = summary.UpdatedUtc,
                            ["attachment_count"] = summary.AttachmentCount,
                            ["document_titles"] = docTitles
                        });
                    }

                    total++;
                }
            }

            PruneStaleSummaryCacheEntries(seen);

            var nextOffset = offset + items.Count < total ? (JToken)(offset + items.Count) : JValue.CreateNull();
            return new JObject
            {
                ["offset"] = offset,
                ["limit"] = limit,
                ["count"] = items.Count,
                ["total"] = total,
                ["next_offset"] = nextOffset,
                ["reports"] = items
            };
        }

        /// <summary>Reads one full local report and live attachment availability manifest.</summary>
        public JObject ReadReport(string reportId, DateTime? utcNow = null)
        {
            var normalizedId = RequireReportId(reportId);
            var report = LoadLocalReportOrThrow(normalizedId);

            var documents = new JArray();
            if (report.Documents != null)
            {
                for (var i = 0; i < report.Documents.Count; i++)
                {
                    var doc = report.Documents[i];
                    if (doc == null) continue;
                    documents.Add(new JObject
                    {
                        ["ref"] = doc.Ref,
                        ["title"] = doc.Title,
                        ["is_family"] = doc.IsFamily,
                        ["kind"] = doc.Kind
                    });
                }
            }

            var links = new JArray();
            if (report.Links != null)
            {
                for (var i = 0; i < report.Links.Count; i++)
                {
                    var link = report.Links[i];
                    if (link == null) continue;
                    var elements = new JArray();
                    if (link.Elements != null)
                    {
                        for (var e = 0; e < link.Elements.Count; e++)
                        {
                            var el = link.Elements[e];
                            if (el == null) continue;
                            elements.Add(new JObject
                            {
                                ["id"] = el.Id,
                                ["unique_id"] = el.UniqueId,
                                ["kind"] = el.Kind,
                                ["category"] = el.Category,
                                ["name"] = el.Name
                            });
                        }
                    }

                    links.Add(new JObject
                    {
                        ["index"] = i,
                        ["label"] = link.Label,
                        ["doc"] = link.Doc,
                        ["view_id"] = link.View != null ? (JToken)link.View.Id : JValue.CreateNull(),
                        ["element_count"] = elements.Count,
                        ["elements"] = elements
                    });
                }
            }

            var attachments = new JArray();
            if (report.Attachments != null)
            {
                for (var i = 0; i < report.Attachments.Count; i++)
                {
                    var att = report.Attachments[i];
                    if (att == null) continue;
                    var full = _mediaStore.ResolveAttachmentFile(normalizedId, att, thumbnail: false, utcNow: utcNow);
                    var thumb = _mediaStore.ResolveAttachmentFile(normalizedId, att, thumbnail: true, utcNow: utcNow);
                    var isTemp = string.Equals(att.Storage, ReportAttachmentStorage.Temp, StringComparison.OrdinalIgnoreCase);
                    var fullStatus = FormatState(full.State);
                    var effectiveStatus = isTemp
                        && full.State != AttachmentFileState.Available
                        && thumb.State == AttachmentFileState.Available
                        ? "thumbnail_only"
                        : fullStatus;

                    attachments.Add(new JObject
                    {
                        ["index"] = i,
                        ["id"] = att.Id,
                        ["kind"] = att.Kind,
                        ["caption"] = att.Caption,
                        ["mime_type"] = att.MimeType,
                        ["storage"] = att.Storage ?? ReportAttachmentStorage.Active,
                        ["sha256"] = att.Sha256,
                        ["byte_size"] = att.ByteSize,
                        ["thumb_sha256"] = att.ThumbSha256,
                        ["thumb_byte_size"] = att.ThumbByteSize,
                        ["width"] = att.Width,
                        ["height"] = att.Height,
                        ["view_name"] = att.ViewName,
                        ["option_id"] = att.OptionId,
                        ["expires_utc"] = att.ExpiresUtc,
                        ["status"] = effectiveStatus,
                        ["full_status"] = fullStatus,
                        ["saved_path"] = full.Path,
                        ["thumb_path"] = thumb.Path,
                        ["thumbnail_available"] = thumb.State == AttachmentFileState.Available
                    });
                }
            }

            JToken changesToken = JValue.CreateNull();
            if (report.Changes != null)
            {
                var changeDocs = new JArray();
                var addedTotal = 0;
                var modifiedTotal = 0;
                var deletedTotal = 0;
                if (report.Changes.Documents != null)
                {
                    for (var i = 0; i < report.Changes.Documents.Count; i++)
                    {
                        var doc = report.Changes.Documents[i];
                        if (doc == null) continue;
                        var added = doc.Added?.Count ?? 0;
                        var modified = doc.Modified?.Count ?? 0;
                        var deleted = doc.Deleted?.Count ?? 0;
                        addedTotal += added;
                        modifiedTotal += modified;
                        deletedTotal += deleted;
                        changeDocs.Add(new JObject
                        {
                            ["doc"] = doc.Doc,
                            ["added"] = added,
                            ["modified"] = modified,
                            ["deleted"] = deleted
                        });
                    }
                }

                changesToken = new JObject
                {
                    ["scope"] = report.Changes.Scope,
                    ["complete"] = report.Changes.Complete,
                    ["truncated"] = report.Changes.Truncated,
                    ["added"] = addedTotal,
                    ["modified"] = modifiedTotal,
                    ["deleted"] = deletedTotal,
                    ["total_call_references"] = report.Changes.Calls?.Count ?? 0,
                    ["documents"] = changeDocs
                };
            }

            return new JObject
            {
                ["report_id"] = report.ReportId,
                ["task_id"] = report.TaskId,
                ["outcome"] = report.Outcome,
                ["summary"] = report.Summary,
                ["body"] = report.Body,
                ["created_utc"] = report.CreatedUtc,
                ["updated_utc"] = report.UpdatedUtc,
                ["documents"] = documents,
                ["links"] = links,
                ["attachments"] = attachments,
                ["changes"] = changesToken
            };
        }

        /// <summary>
        /// Resolves metadata and validated media paths for one attachment variant (<c>"full"</c> or <c>"thumbnail"</c>)
        /// for use by <c>revit_get_report</c> and <c>RuntimeToolFilter.AttachReportImage</c>.
        /// </summary>
        public JObject ReadAttachment(string reportId, string attachmentId, string variant = "full", DateTime? utcNow = null)
        {
            var normalizedId = RequireReportId(reportId);
            if (!ReportAttachmentLimits.IsValidAttachmentId(attachmentId))
                throw new ArgumentException("INVALID_ARGUMENT: attachment_id must match ^[a-z0-9][a-z0-9_-]{0,31}$ and must not be a reserved Windows device name.");

            var normalizedVariant = string.IsNullOrWhiteSpace(variant) ? "full" : variant.Trim().ToLowerInvariant();
            if (normalizedVariant != "full" && normalizedVariant != "thumbnail")
                throw new ArgumentException("INVALID_ARGUMENT: variant must be 'full' or 'thumbnail'.");

            var report = LoadLocalReportOrThrow(normalizedId);
            ReportAttachment att = null;
            if (report.Attachments != null)
            {
                for (var i = 0; i < report.Attachments.Count; i++)
                {
                    if (string.Equals(report.Attachments[i]?.Id, attachmentId, StringComparison.Ordinal))
                    {
                        att = report.Attachments[i];
                        break;
                    }
                }
            }

            if (att == null)
                throw new InvalidOperationException($"ATTACHMENT_NOT_FOUND: report '{normalizedId}' has no attachment '{attachmentId}'.");

            var full = _mediaStore.ResolveAttachmentFile(normalizedId, att, thumbnail: false, utcNow: utcNow);
            var thumb = _mediaStore.ResolveAttachmentFile(normalizedId, att, thumbnail: true, utcNow: utcNow);
            var wantsThumb = normalizedVariant == "thumbnail";

            var selected = wantsThumb ? thumb : full;
            var expectedSha = wantsThumb ? att.ThumbSha256 : att.Sha256;
            var mimeType = wantsThumb ? "image/jpeg" : att.MimeType;
            var byteSize = wantsThumb ? att.ThumbByteSize : att.ByteSize;

            int? width;
            int? height;
            if (wantsThumb)
            {
                width = att.ThumbWidth;
                height = att.ThumbHeight;
                if ((!width.HasValue || !height.HasValue)
                    && thumb.State == AttachmentFileState.Available
                    && !string.IsNullOrEmpty(thumb.Path)
                    && ReportMediaStore.TryReadBoundedBytes(thumb.Path, _mediaStore.MediaRoot, ReportAttachmentLimits.MaxThumbBytes, out var thumbBytes, out _)
                    && ReportAttachmentLimits.TryInspectImageHeader(thumbBytes, out _, out _, out var tw, out var th, out _))
                {
                    width = tw;
                    height = th;
                }
            }
            else
            {
                width = att.Width;
                height = att.Height;
            }

            return new JObject
            {
                ["report_id"] = normalizedId,
                ["attachment_id"] = att.Id,
                ["variant"] = normalizedVariant,
                ["status"] = FormatState(selected.State),
                ["storage"] = att.Storage ?? ReportAttachmentStorage.Active,
                ["kind"] = att.Kind,
                ["caption"] = att.Caption,
                ["view_name"] = att.ViewName,
                ["option_id"] = att.OptionId,
                ["width"] = width.HasValue ? (JToken)width.Value : JValue.CreateNull(),
                ["height"] = height.HasValue ? (JToken)height.Value : JValue.CreateNull(),
                ["mime_type"] = mimeType,
                ["byte_size"] = byteSize,
                ["sha256"] = expectedSha,
                ["expected_sha256"] = expectedSha,
                ["saved_path"] = selected.Path,
                ["thumb_path"] = thumb.Path,
                ["thumbnail_available"] = thumb.State == AttachmentFileState.Available,
                ["expires_utc"] = att.ExpiresUtc
            };
        }

        private AgentReport LoadLocalReportOrThrow(string normalizedId)
        {
            if (!Directory.Exists(_reportsDirectory))
                throw new InvalidOperationException("REPORT_NOT_FOUND: no local report has this report_id.");

            string[] paths;
            try
            {
                paths = Directory.GetFiles(_reportsDirectory, "*-" + normalizedId + ".json");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                throw new IOException("Cannot access local reports directory: " + ex.Message, ex);
            }

            if (paths.Length == 0)
                throw new InvalidOperationException("REPORT_NOT_FOUND: no local report has this report_id.");

            var selected = paths.OrderByDescending(Path.GetFileName, StringComparer.Ordinal).First();
            var report = TryLoadLocalFile(selected, normalizedId);
            if (report == null)
                throw new InvalidOperationException("REPORT_NOT_FOUND: local report is unreadable or excluded.");
            return report;
        }

        private ReportSummaryData ReadSummaryCached(FileInfo file, string expectedId, bool cacheable)
        {
            var path = file.FullName;
            FileStamp stamp;
            try
            {
                file.Refresh();
                if (!file.Exists)
                {
                    lock (SummaryCacheGate) SummaryCache.Remove(path);
                    return null;
                }
                stamp = new FileStamp(file.LastWriteTimeUtc, file.Length);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                lock (SummaryCacheGate) SummaryCache.Remove(path);
                return null;
            }

            lock (SummaryCacheGate)
            {
                if (SummaryCache.TryGetValue(path, out var cached) && cached.Stamp.Equals(stamp))
                {
                    cached.LastAccessSeq = Interlocked.Increment(ref _summaryAccessCounter);
                    return cached.Summary;
                }
            }

            ReportSummaryData summary = null;
            if (stamp.Length <= MaxReadBytes)
            {
                Interlocked.Increment(ref _parsedListFiles);
                var report = TryLoadLocalFile(path, expectedId);
                if (report != null)
                {
                    var titles = new List<string>();
                    if (report.Documents != null)
                    {
                        for (var d = 0; d < report.Documents.Count; d++)
                        {
                            var title = report.Documents[d]?.Title;
                            if (!string.IsNullOrWhiteSpace(title))
                                titles.Add(title);
                        }
                    }

                    summary = new ReportSummaryData
                    {
                        ReportId = report.ReportId,
                        TaskId = report.TaskId,
                        Outcome = report.Outcome,
                        Summary = report.Summary,
                        CreatedUtc = report.CreatedUtc,
                        UpdatedUtc = report.UpdatedUtc,
                        AttachmentCount = report.Attachments?.Count ?? 0,
                        DocumentTitles = titles.ToArray()
                    };
                }
            }

            if (cacheable)
            {
                var seq = Interlocked.Increment(ref _summaryAccessCounter);
                lock (SummaryCacheGate)
                {
                    if (!SummaryCache.ContainsKey(path) && SummaryCache.Count >= MaxSummaryCacheEntries)
                        EvictOldestSummaryEntryLocked();

                    SummaryCache[path] = new CachedSummary
                    {
                        Stamp = stamp,
                        Summary = summary,
                        LastAccessSeq = seq
                    };
                }
            }

            return summary;
        }

        private void PruneStaleSummaryCacheEntries(HashSet<string> seen)
        {
            var prefix = _reportsDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            lock (SummaryCacheGate)
            {
                List<string> stale = null;
                foreach (var key in SummaryCache.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !seen.Contains(key))
                    {
                        if (stale == null) stale = new List<string>();
                        stale.Add(key);
                    }
                }
                if (stale != null)
                {
                    for (var i = 0; i < stale.Count; i++)
                        SummaryCache.Remove(stale[i]);
                }
            }
        }

        private static void EvictOldestSummaryEntryLocked()
        {
            string oldestKey = null;
            var oldestSeq = long.MaxValue;
            foreach (var kv in SummaryCache)
            {
                if (kv.Value.LastAccessSeq < oldestSeq)
                {
                    oldestSeq = kv.Value.LastAccessSeq;
                    oldestKey = kv.Key;
                }
            }

            if (oldestKey != null)
                SummaryCache.Remove(oldestKey);
        }

        private AgentReport TryLoadLocalFile(string path, string expectedId)
        {
            try
            {
                if (ExportPathPolicy.ValidateNoAdsOrReparsePoint(path, "report") != null)
                    return null;

                var canonicalReportsDir = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(_reportsDirectory));
                var canonicalPath = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(path));
                if (!IsDirectChildOfDirectory(canonicalPath, canonicalReportsDir))
                    return null;

                string json;
                using (var stream = new FileStream(canonicalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var finalPath = ExportPathPolicy.TryGetFinalPathName(stream.SafeFileHandle);
                    if (!string.IsNullOrEmpty(finalPath))
                    {
                        if (!IsDirectChildOfDirectory(finalPath, canonicalReportsDir))
                            return null;
                    }
                    else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        return null;
                    }

                    if (!TryReadBoundedUtf8(stream, MaxReadBytes, out json))
                        return null;
                }

                if (!ReportJson.TryDeserialize(json, out var report, out _) || report == null)
                    return null;

                // RV-SEC-04 / RC-SEC-05: exclude imported reports even if somehow placed in top-level reports\.
                if (report.Share != null)
                    return null;

                if (!string.Equals(report.ReportId, expectedId, StringComparison.OrdinalIgnoreCase))
                    return null;

                return report;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is ArgumentException || ex is NotSupportedException)
            {
                return null;
            }
        }

        private static bool IsDirectChildOfDirectory(string filePath, string canonicalDir)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(canonicalDir))
                return false;
            if (!PathAllowlist.IsUnderRoot(filePath, canonicalDir))
                return false;
            var parent = Path.GetDirectoryName(filePath);
            if (string.IsNullOrWhiteSpace(parent))
                return false;
            return string.Equals(
                parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                canonicalDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }

        private struct FileStamp : IEquatable<FileStamp>
        {
            public FileStamp(DateTime writeUtc, long length)
            {
                WriteUtc = writeUtc;
                Length = length;
            }

            public readonly DateTime WriteUtc;
            public readonly long Length;
            public bool Equals(FileStamp other) => WriteUtc == other.WriteUtc && Length == other.Length;
        }

        private sealed class ReportSummaryData
        {
            public string ReportId;
            public string TaskId;
            public string Outcome;
            public string Summary;
            public string CreatedUtc;
            public string UpdatedUtc;
            public int AttachmentCount;
            public string[] DocumentTitles;
        }

        private sealed class CachedSummary
        {
            public FileStamp Stamp;
            public ReportSummaryData Summary;
            public long LastAccessSeq;
        }

        private static string RequireReportId(string reportId)
        {
            if (reportId == null || reportId.Length != 32 || !Guid.TryParseExact(reportId, "N", out _))
                throw new ArgumentException("INVALID_ARGUMENT: report_id must be a 32-character hexadecimal ID.");
            return reportId.ToLowerInvariant();
        }

        private static bool TryExtractReportId(string fileName, out string reportId)
        {
            reportId = null;
            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return false;
            var stem = fileName.Substring(0, fileName.Length - 5);
            var dash = stem.LastIndexOf('-');
            if (dash < 0 || stem.Length - dash - 1 != 32)
                return false;
            var candidate = stem.Substring(dash + 1);
            if (!ReportMediaStore.IsValidReportId(candidate))
                return false;
            reportId = candidate.ToLowerInvariant();
            return true;
        }

        private static string FormatState(AttachmentFileState state)
        {
            switch (state)
            {
                case AttachmentFileState.Available: return "available";
                case AttachmentFileState.Pruned: return "pruned";
                case AttachmentFileState.Expired: return "expired";
                default: return "missing";
            }
        }

        private static bool TryReadBoundedUtf8(FileStream stream, long maxBytes, out string text)
        {
            if (stream.CanSeek && stream.Length > maxBytes)
            {
                text = null;
                return false;
            }

            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[16384];
                long total = 0;
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                    {
                        text = null;
                        return false;
                    }
                    buffer.Write(chunk, 0, read);
                }
                buffer.Position = 0;
                using (var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    text = reader.ReadToEnd();
                return true;
            }
        }
    }
}
