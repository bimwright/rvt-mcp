using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Binding;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Storage
{
    /// <summary>Why a .bwreport file was not exported or imported.</summary>
    public sealed class ReportExportResult
    {
        public byte[] Bytes { get; set; }
        public string FileName { get; set; }
        public ReportShareError Error { get; set; }
        /// <summary>For <see cref="ReportShareError.Invalid"/>: which limit failed (English, for the log and status).</summary>
        public string Detail { get; set; }
    }

    public sealed class ReportImportResult
    {
        /// <summary>The report to store, with <see cref="AgentReport.Share"/> set; null when the file is refused.</summary>
        public AgentReport Report { get; set; }
        public ReportShareError Error { get; set; }
        public string Detail { get; set; }
        /// <summary>For <see cref="ReportShareError.WrongProduct"/>: the host the file belongs to (Revit, AutoCAD…).</summary>
        public string SourceHost { get; set; }
    }

    /// <summary>
    /// The .bwreport file that carries one report to another machine (BW-REPORT-001 RC-SHR, RC-SEC). Host-free.
    /// Export removes what only this machine needs (session tokens, model keys, call references) and masks secrets;
    /// import treats the file as untrusted data and checks it with the same function the export runs.
    /// </summary>
    public static class ReportShareFile
    {
        public const string Format = "bimwright-report";
        public const int FormatVersion = 1;
        public const string Product = "rvt-mcp";
        public const string Extension = ".bwreport";
        public const long MaxBytes = 2L * 1024 * 1024;
        public const int SharedByLength = 80;
        public const int SharedNoteLength = 500;
        public const int MaxDocuments = 32;
        public const int MaxChangedElementsPerDocument = 5000;
        public const int MaxUniqueIdLength = 128;
        public const int MaxDepth = 32;

        private static readonly Dictionary<string, string> Hosts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["rvt-mcp"] = "Revit", ["dwg-mcp"] = "AutoCAD", ["nwd-mcp"] = "Navisworks", ["ipt-mcp"] = "Inventor"
        };

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        /// <summary>
        /// Builds the file for <paramref name="report"/>. Changed elements are kept only when
        /// <paramref name="includeChanges"/> is set. The result is checked by <see cref="Parse"/> before it is returned.
        /// </summary>
        public static ReportExportResult Export(AgentReport report, string sharedBy, string sharedNote, bool includeChanges, DateTime utcNow)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var copy = new AgentReport
            {
                SchemaVersion = ReportJson.SchemaVersion,
                ReportId = report.ReportId,
                TaskId = report.TaskId,
                Outcome = report.Outcome,
                Summary = SecretMasker.Mask(report.Summary),
                Body = report.Body == null ? null : ReportBuilder.MaskBody(report.Body),
                CreatedUtc = report.CreatedUtc,
                UpdatedUtc = report.UpdatedUtc,
                Documents = (report.Documents ?? new List<ReportDocument>()).Where(d => d != null).Select(d => new ReportDocument
                    { Ref = d.Ref, Title = d.Title, MatchName = d.MatchName ?? ReportMatchName.Normalize(d.Title), IsFamily = d.IsFamily, Kind = d.Kind }).ToList(),
                Links = report.Links ?? new List<ReportLink>(),
                // RV-SEC-03: .bwreport v1 never carries local attachments or executable options.
                Attachments = null,
                Changes = includeChanges && report.Changes != null ? new ReportChanges
                {
                    Scope = report.Changes.Scope, Complete = report.Changes.Complete, Truncated = report.Changes.Truncated,
                    Documents = report.Changes.Documents ?? new List<ReportDocumentChanges>()
                } : null
            };
            JObject json;
            // Timestamps stay text: a DateTime round trip would rewrite them.
            using (var reader = new JsonTextReader(new StringReader(ReportJson.Serialize(copy))) { DateParseHandling = DateParseHandling.None })
                json = JObject.Load(reader);
            json["source"] = report.Source == null || report.Source.HostYear <= 0 ? (JToken)JValue.CreateNull()
                : new JObject { ["host_year"] = report.Source.HostYear };
            json.Remove("attachments");
            json.Remove("options");
            foreach (var document in json["documents"].OfType<JObject>())
            {
                document.Remove("token");
                document.Remove("model_key");
            }
            var root = new JObject
            {
                ["format"] = Format,
                ["format_version"] = FormatVersion,
                ["product"] = Product,
                ["exported_utc"] = ReportJson.FormatUtc(utcNow),
                ["shared_by"] = Clean(SecretMasker.Mask(sharedBy)),
                ["shared_note"] = Clean(SecretMasker.Mask(sharedNote)),
                ["report"] = json
            };
            var bytes = new UTF8Encoding(false).GetBytes(root.ToString(Formatting.Indented));
            var check = Parse(bytes, utcNow);
            if (check.Report == null) return new ReportExportResult { Error = check.Error, Detail = check.Detail };
            return new ReportExportResult { Bytes = bytes, FileName = FileName(copy.Summary, utcNow.ToLocalTime()) };
        }

        /// <summary>Reads and checks a file. A file over <see cref="MaxBytes"/> is refused before it is read.</summary>
        public static ReportImportResult Read(string path, DateTime utcNow)
        {
            try
            {
                byte[] bytes;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (stream.Length > MaxBytes) return Fail(ReportShareError.TooLarge);
                    bytes = new byte[stream.Length];
                    var read = 0;
                    while (read < bytes.Length)
                    {
                        var n = stream.Read(bytes, read, bytes.Length - read);
                        if (n == 0) break;
                        read += n;
                    }
                    if (read != bytes.Length) return Fail(ReportShareError.ReadFailed);
                }
                return Parse(bytes, utcNow);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is ArgumentException || ex is NotSupportedException)
            {
                return Fail(ReportShareError.ReadFailed, ex.Message);
            }
        }

        /// <summary>Checks a file's bytes and returns the report to store (RC-SEC-01..03, RC-SHR-05).</summary>
        public static ReportImportResult Parse(byte[] bytes, DateTime utcNow)
        {
            if (bytes == null) return Fail(ReportShareError.InvalidFormat);
            if (bytes.LongLength > MaxBytes) return Fail(ReportShareError.TooLarge);
            JObject root;
            try
            {
                var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                var text = new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
                using (var reader = new JsonTextReader(new StringReader(text))
                    { DateParseHandling = DateParseHandling.None, MaxDepth = MaxDepth })
                {
                    if (!(JToken.ReadFrom(reader) is JObject obj)) return Fail(ReportShareError.InvalidFormat);
                    while (reader.Read())
                        if (reader.TokenType != JsonToken.Comment) return Fail(ReportShareError.InvalidFormat);
                    root = obj;
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is DecoderFallbackException || ex is ArgumentException)
            {
                return Fail(ReportShareError.InvalidFormat);
            }

            if (Str(root, "format") != Format) return Fail(ReportShareError.InvalidFormat);
            var version = Version(root["format_version"]);
            if (version == null || version < 1) return Fail(ReportShareError.InvalidFormat);
            if (version > FormatVersion) return Fail(ReportShareError.NewerVersion);
            var product = Str(root, "product");
            if (product == null || !Hosts.TryGetValue(product, out var host)) return Fail(ReportShareError.InvalidFormat);
            if (product != Product) return new ReportImportResult { Error = ReportShareError.WrongProduct, SourceHost = host };
            if (!(root["report"] is JObject reportJson)) return Fail(ReportShareError.InvalidFormat);
            var schema = Version(reportJson["schema_version"]);
            if (schema == null || schema < 1) return Fail(ReportShareError.InvalidFormat);
            if (schema > ReportJson.SchemaVersion) return Fail(ReportShareError.NewerVersion);
            if (!IsOptionalString(root["shared_by"]) || !IsOptionalString(root["shared_note"]) || !IsOptionalString(root["exported_utc"]))
                return Fail(ReportShareError.InvalidFormat);

            // RV-SEC-03: actively strip attachments, options, and plan* fields before deserialization
            // so an imported .bwreport can never accept local media or executable references.
            foreach (var prop in reportJson.Properties().ToList())
            {
                if (string.Equals(prop.Name, "attachments", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(prop.Name, "options", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.StartsWith("plan", StringComparison.OrdinalIgnoreCase))
                {
                    prop.Remove();
                }
            }

            AgentReport report;
            try
            {
                if (!ReportJson.TryDeserialize(reportJson.ToString(Formatting.None), out report, out _) || report == null)
                    return Fail(ReportShareError.InvalidFormat);
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException || ex is FormatException)
            {
                return Fail(ReportShareError.InvalidFormat);
            }

            var sharedBy = Str(root, "shared_by");
            var sharedNote = Str(root, "shared_note");
            var invalid = Validate(report, sharedBy, sharedNote);
            if (invalid != null) return Fail(ReportShareError.Invalid, invalid);

            report.Documents = report.Documents ?? new List<ReportDocument>();
            report.Links = report.Links ?? new List<ReportLink>();
            foreach (var link in report.Links) link.Elements = link.Elements ?? new List<ReportElement>();
            if (report.Changes != null)
            {
                report.Changes.Documents = report.Changes.Documents ?? new List<ReportDocumentChanges>();
                foreach (var changed in report.Changes.Documents)
                {
                    changed.Added = changed.Added ?? new List<ReportChangedElement>();
                    changed.Modified = changed.Modified ?? new List<ReportChangedElement>();
                    changed.Deleted = changed.Deleted ?? new List<ReportChangedElement>();
                }
            }
            // Whatever the file says, an imported report carries no session token, model key or call reference.
            foreach (var document in report.Documents)
            {
                document.Token = null;
                document.ModelKey = null;
                document.MatchName = document.MatchName ?? ReportMatchName.Normalize(document.Title);
            }
            if (report.Changes != null)
            {
                report.Changes.Calls = null;
                report.Changes.CaptureSequence = null;
            }
            report.Attachments = null;
            report.Source = report.Source == null || report.Source.HostYear <= 0 ? null : new ReportSource { HostYear = report.Source.HostYear };
            report.Share = new ReportShare
            {
                SourceProduct = product,
                SourceReportId = report.ReportId,
                SharedBy = Clean(sharedBy),
                SharedNote = Clean(sharedNote),
                ExportedUtc = Str(root, "exported_utc"),
                ImportedUtc = ReportJson.FormatUtc(utcNow)
            };
            return new ReportImportResult { Report = report };
        }

        /// <summary>
        /// The limits both export and import check (RC-SEC-03): the report tool's own limits, the sharing fields, and
        /// that every link and change points at a document of the report. Null when the report passes.
        /// </summary>
        public static string Validate(AgentReport report, string sharedBy, string sharedNote)
        {
            if (report == null) return "report is missing.";
            if (report.ReportId == null || report.ReportId.Length != 32 || !report.ReportId.All(Uri.IsHexDigit))
                return "report_id must be 32 hexadecimal characters.";
            var basic = ReportLimits.Validate(report.TaskId, report.Outcome, report.Summary, report.Body);
            if (basic != null) return basic;
            if (string.IsNullOrWhiteSpace(report.CreatedUtc)) return "created_utc is required.";
            if (sharedBy != null && (sharedBy.Length > SharedByLength || sharedBy.Any(c => char.IsControl(c) || c == '\u2028' || c == '\u2029')))
                return "shared_by must be one line of at most 80 characters.";
            if (sharedNote != null && sharedNote.Length > SharedNoteLength) return "shared_note must not exceed 500 characters.";

            var documents = report.Documents ?? new List<ReportDocument>();
            if (documents.Count > MaxDocuments) return "a report must not name more than 32 documents.";
            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var document in documents)
                if (document == null || string.IsNullOrEmpty(document.Ref) || !refs.Add(document.Ref))
                    return "every document needs a unique ref.";

            var links = report.Links ?? new List<ReportLink>();
            if (links.Count > ReportLimits.Links) return "a report must not have more than 300 links.";
            var total = 0;
            foreach (var link in links)
            {
                if (link == null || link.Doc == null || !refs.Contains(link.Doc)) return "every link must point at a document of the report.";
                var elements = link.Elements ?? new List<ReportElement>();
                if (elements.Count > ReportLimits.IdsPerLink) return "a link must not have more than 500 elements.";
                total += elements.Count;
                if (total > ReportLimits.TotalIds) return "a report must not link more than 2000 elements.";
                foreach (var element in elements)
                    if (element == null || !IsUniqueId(element.UniqueId)) return "every linked element needs a valid unique_id.";
                if (link.View != null && !IsUniqueId(link.View.UniqueId)) return "a link view needs a valid unique_id.";
            }

            var changedDocs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var changed in report.Changes?.Documents ?? new List<ReportDocumentChanges>())
            {
                if (changed == null || changed.Doc == null || !refs.Contains(changed.Doc)) return "changed elements must point at a document of the report.";
                if (!changedDocs.Add(changed.Doc)) return "changed elements must not repeat a document.";
                var lists = new[] { changed.Added, changed.Modified, changed.Deleted };
                if (lists.Sum(l => l?.Count ?? 0) > MaxChangedElementsPerDocument) return "a document must not list more than 5000 changed elements.";
                foreach (var element in new[] { changed.Added, changed.Modified }.Where(l => l != null).SelectMany(l => l))
                    if (element == null || !IsUniqueId(element.UniqueId)) return "every changed element needs a valid unique_id.";
                // Deleted elements no longer exist in Revit, so McpChangeTracker records only their Id (UniqueId is null).
                foreach (var element in changed.Deleted ?? Enumerable.Empty<ReportChangedElement>())
                    if (element == null || (element.UniqueId != null && !IsUniqueId(element.UniqueId)))
                        return "every deleted element must be non-null and have a valid unique_id when present.";
            }
            return null;
        }

        /// <summary><c>yyyy-MM-dd_&lt;slug&gt;.bwreport</c>, masked and safe as a Windows file name (RC-SHR-02, RC-SHR-03).</summary>
        public static string FileName(string summary, DateTime localDate)
        {
            var masked = SecretMasker.Mask(summary ?? "");
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var builder = new StringBuilder();
            foreach (var c in masked)
                builder.Append(invalid.Contains(c) || char.IsControl(c) ? ' ' : c);
            var slug = string.Join(" ", builder.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            if (slug.Length > 60) slug = slug.Substring(0, char.IsHighSurrogate(slug[59]) ? 59 : 60);
            slug = slug.Trim(' ', '.');
            var stem = slug.Split('.')[0].Trim();
            if (slug.Length == 0 || ReservedNames.Contains(stem)) slug = "agent-report";
            return localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "_" + slug + Extension;
        }

        private static bool IsUniqueId(string value) =>
            !string.IsNullOrEmpty(value) && value.Length <= MaxUniqueIdLength && value.All(c => c >= 0x21 && c <= 0x7E);

        private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string Str(JObject obj, string key) =>
            obj[key] is JValue value && value.Type == JTokenType.String ? (string)value : null;

        private static bool IsOptionalString(JToken token) =>
            token == null || token.Type == JTokenType.Null || token.Type == JTokenType.String;

        // Integer text compared as a number; a huge future version still reads as "newer".
        private static long? Version(JToken token)
        {
            if (token == null || token.Type != JTokenType.Integer) return null;
            var text = token.ToString(Formatting.None);
            if (text.StartsWith("-", StringComparison.Ordinal)) return -1;
            return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : long.MaxValue;
        }

        private static ReportImportResult Fail(ReportShareError error, string detail = null) =>
            new ReportImportResult { Error = error, Detail = detail };
    }
}
