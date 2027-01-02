using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Reports.Model
{
    public static class ReportAttachmentStorage
    {
        public const string Active = "active";
        public const string Temp = "temp";
    }

    /// <summary>
    /// Metadata for one locally stored report image attachment (BW-REPORT-002 RV-STO-02).
    /// Additive under schema_version 1; only relative filenames are stored, never full disk paths.
    /// </summary>
    public sealed class ReportAttachment
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("file")]
        public string File { get; set; }

        [JsonProperty("thumb_file")]
        public string ThumbFile { get; set; }

        [JsonProperty("thumb_sha256")]
        public string ThumbSha256 { get; set; }

        [JsonProperty("thumb_byte_size")]
        public long ThumbByteSize { get; set; }

        [JsonProperty("thumb_width", NullValueHandling = NullValueHandling.Ignore)]
        public int? ThumbWidth { get; set; }

        [JsonProperty("thumb_height", NullValueHandling = NullValueHandling.Ignore)]
        public int? ThumbHeight { get; set; }

        [JsonProperty("storage")]
        public string Storage { get; set; } = ReportAttachmentStorage.Active;

        [JsonProperty("kind")]
        public string Kind { get; set; } = "other";

        [JsonProperty("caption")]
        public string Caption { get; set; }

        [JsonProperty("mime_type")]
        public string MimeType { get; set; }

        [JsonProperty("sha256")]
        public string Sha256 { get; set; }

        [JsonProperty("byte_size")]
        public long ByteSize { get; set; }

        [JsonProperty("width")]
        public int Width { get; set; }

        [JsonProperty("height")]
        public int Height { get; set; }

        [JsonProperty("view_name")]
        public string ViewName { get; set; }

        [JsonProperty("option_id")]
        public string OptionId { get; set; }

        [JsonProperty("expires_utc")]
        public string ExpiresUtc { get; set; }
    }

    /// <summary>Caller-supplied attachment reference passed to report_task_result.</summary>
    public sealed class ReportAttachmentInput
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("source_path")]
        public string SourcePath { get; set; }

        [JsonProperty("expected_sha256")]
        public string ExpectedSha256 { get; set; }

        [JsonProperty("kind")]
        public string Kind { get; set; }

        [JsonProperty("caption")]
        public string Caption { get; set; }

        [JsonProperty("view_name")]
        public string ViewName { get; set; }

        [JsonProperty("option_id")]
        public string OptionId { get; set; }
    }

    public sealed class ReportUnresolvedAttachment
    {
        [JsonProperty("target")]
        public string Target { get; set; }

        [JsonProperty("attachment_id", NullValueHandling = NullValueHandling.Ignore)]
        public string AttachmentId { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; }
    }

    public sealed class ThumbnailEncoded
    {
        public byte[] Bytes { get; set; }
        public string Sha256 { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    /// <summary>
    /// Host-free validation limits, ID rules, input parsing, and PNG/JPEG header inspection
    /// for report attachments (BW-REPORT-002 RV-STO-01/02, RV-SEC-02).
    /// </summary>
    public static class ReportAttachmentLimits
    {
        public const int MaxAttachments = 12;
        public const long MaxBytesPerFile = 4L * 1024 * 1024;
        public const long MaxTotalBytes = 24L * 1024 * 1024;
        public const int MaxEdgePixels = 4096;
        public const long MaxTotalPixels = 16_777_216L;
        public const int MaxThumbEdgePixels = 320;
        public const int MaxThumbBytes = 32 * 1024;
        public const int MaxCaptionLength = 200;
        public const int MaxViewNameLength = 120;
        public const int MaxAttachmentIdLength = 32;

        public static readonly string[] AllowedKinds =
        {
            "2d", "3d", "before", "after", "diff", "sheet", "other"
        };

        private static readonly HashSet<string> AllowedKindSet =
            new HashSet<string>(AllowedKinds, StringComparer.Ordinal);

        private static readonly HashSet<string> ReservedDeviceNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            };

        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>
        /// Enforces ^[a-z0-9][a-z0-9_-]{0,31}$ and rejects Windows reserved device names
        /// (CON, PRN, AUX, NUL, COM1-9, LPT1-9).
        /// </summary>
        public static bool IsValidAttachmentId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxAttachmentIdLength)
                return false;

            var first = id[0];
            if (!((first >= 'a' && first <= 'z') || (first >= '0' && first <= '9')))
                return false;

            for (var i = 1; i < id.Length; i++)
            {
                var c = id[i];
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                    return false;
            }

            return !ReservedDeviceNames.Contains(id);
        }

        public static bool IsValidKind(string kind)
        {
            return !string.IsNullOrEmpty(kind) && AllowedKindSet.Contains(kind);
        }

        public static bool IsValidSha256(string sha256)
        {
            if (sha256 == null || sha256.Length != 64)
                return false;

            for (var i = 0; i < 64; i++)
            {
                var c = sha256[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Inspects raw image bytes and accepts ONLY valid PNG or JPEG headers whose natural
        /// dimensions satisfy 1..4096 px per edge and width * height &lt;= 16,777,216 px.
        /// Explicitly rejects WebP, GIF, BMP, TIFF, truncated, and corrupt headers.
        /// </summary>
        public static bool TryInspectImageHeader(
            byte[] bytes,
            out string ext,
            out string mimeType,
            out int width,
            out int height,
            out string error)
        {
            ext = null;
            mimeType = null;
            width = 0;
            height = 0;
            error = "invalid_format";

            if (bytes == null || bytes.Length < 12)
                return false;

            if (MatchesPngSignature(bytes))
                return TryInspectPng(bytes, out ext, out mimeType, out width, out height, out error);

            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
                return TryInspectJpeg(bytes, out ext, out mimeType, out width, out height, out error);

            return false;
        }

        private static bool MatchesPngSignature(byte[] bytes)
        {
            if (bytes.Length < PngSignature.Length)
                return false;
            for (var i = 0; i < PngSignature.Length; i++)
            {
                if (bytes[i] != PngSignature[i])
                    return false;
            }
            return true;
        }

        private static bool TryInspectPng(
            byte[] bytes,
            out string ext,
            out string mimeType,
            out int width,
            out int height,
            out string error)
        {
            ext = null;
            mimeType = null;
            width = 0;
            height = 0;
            error = "invalid_format";

            // 8-byte signature + 25-byte IHDR chunk (4 length + 4 "IHDR" + 13 data + 4 CRC).
            if (bytes.Length < 33)
                return false;

            uint chunkLength = ReadUInt32BigEndian(bytes, 8);
            if (chunkLength != 13)
                return false;

            if (bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
                return false;

            uint w = ReadUInt32BigEndian(bytes, 16);
            uint h = ReadUInt32BigEndian(bytes, 20);
            if (w == 0 || h == 0)
                return false;

            if (w > MaxEdgePixels || h > MaxEdgePixels || (long)w * h > MaxTotalPixels)
            {
                error = "dimensions_exceeded";
                return false;
            }

            ext = "png";
            mimeType = "image/png";
            width = (int)w;
            height = (int)h;
            error = null;
            return true;
        }

        private static bool TryInspectJpeg(
            byte[] bytes,
            out string ext,
            out string mimeType,
            out int width,
            out int height,
            out string error)
        {
            ext = null;
            mimeType = null;
            width = 0;
            height = 0;
            error = "invalid_format";

            int pos = 2;
            while (pos < bytes.Length)
            {
                if (bytes[pos] != 0xFF)
                    return false;

                while (pos < bytes.Length && bytes[pos] == 0xFF)
                    pos++;

                if (pos >= bytes.Length)
                    return false;

                byte marker = bytes[pos++];

                // Byte stuffing (0x00) is invalid outside entropy-coded data.
                if (marker == 0x00)
                    return false;

                // Standalone markers without a 2-byte length segment.
                if (marker == 0x01 || marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7))
                    continue;

                // End of image (EOI) or start of scan (SOS) reached before any SOF frame header.
                if (marker == 0xD9 || marker == 0xDA)
                    return false;

                if (pos + 2 > bytes.Length)
                    return false;

                int segLen = (bytes[pos] << 8) | bytes[pos + 1];
                if (segLen < 2 || pos + segLen > bytes.Length)
                    return false;

                // SOF0..SOF3, SOF5..SOF7, SOF9..SOF11, SOF13..SOF15 (excludes DHT=0xC4, JPG=0xC8, DAC=0xCC).
                if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                {
                    if (segLen < 7)
                        return false;

                    int h = (bytes[pos + 3] << 8) | bytes[pos + 4];
                    int w = (bytes[pos + 5] << 8) | bytes[pos + 6];
                    if (w <= 0 || h <= 0)
                        return false;

                    if (w > MaxEdgePixels || h > MaxEdgePixels || (long)w * h > MaxTotalPixels)
                    {
                        error = "dimensions_exceeded";
                        return false;
                    }

                    ext = "jpg";
                    mimeType = "image/jpeg";
                    width = w;
                    height = h;
                    error = null;
                    return true;
                }

                pos += segLen;
            }

            return false;
        }

        private static uint ReadUInt32BigEndian(byte[] bytes, int offset)
        {
            return ((uint)bytes[offset] << 24)
                | ((uint)bytes[offset + 1] << 16)
                | ((uint)bytes[offset + 2] << 8)
                | bytes[offset + 3];
        }

        /// <summary>
        /// Parses and validates a JSON array string of <see cref="ReportAttachmentInput"/> entries.
        /// Tolerates at most one layer of JSON string double-encoding.
        /// Returns null when <paramref name="json"/> is null.
        /// </summary>
        public static IReadOnlyList<ReportAttachmentInput> ParseAttachmentInputs(string json)
        {
            if (json == null)
                return null;

            JToken token;
            try
            {
                token = ReadJsonToken(json);
                // Tolerate at most one layer of JSON string double-encoding from weaker MCP clients.
                if (token != null && token.Type == JTokenType.String)
                    token = ReadJsonToken(token.Value<string>() ?? string.Empty);
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException)
            {
                throw new ArgumentException("attachments must be a JSON array of attachment objects.");
            }

            return ParseAttachmentArray(token);
        }

        /// <summary>
        /// Parses and validates either a JArray or a single JSON-encoded JValue string of attachment inputs.
        /// Returns null when <paramref name="token"/> is null or JTokenType.Null.
        /// </summary>
        public static IReadOnlyList<ReportAttachmentInput> ParseAttachmentInputs(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return null;

            if (token.Type == JTokenType.String)
            {
                JToken parsed;
                try
                {
                    parsed = ReadJsonToken(token.Value<string>() ?? string.Empty);
                }
                catch (Exception ex) when (ex is JsonException || ex is ArgumentException)
                {
                    throw new ArgumentException("attachments must be a JSON array of attachment objects.");
                }
                return ParseAttachmentArray(parsed);
            }

            return ParseAttachmentArray(token);
        }

        private static IReadOnlyList<ReportAttachmentInput> ParseAttachmentArray(JToken token)
        {
            var array = token as JArray;
            if (array == null)
                throw new ArgumentException("attachments must be a JSON array of attachment objects.");

            if (array.Count > MaxAttachments)
                throw new ArgumentException($"attachments must contain at most {MaxAttachments} items.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var inputs = new List<ReportAttachmentInput>(array.Count);

            for (var i = 0; i < array.Count; i++)
            {
                var obj = array[i] as JObject;
                if (obj == null)
                    throw new ArgumentException($"attachments[{i}] must be a JSON object.");

                var id = ReadRequiredString(obj, "id", i);
                if (!IsValidAttachmentId(id))
                    throw new ArgumentException($"attachments[{i}].id must match ^[a-z0-9][a-z0-9_-]{{0,31}}$ and must not be a reserved Windows device name.");
                if (!seen.Add(id))
                    throw new ArgumentException($"attachments[{i}].id '{id}' is duplicated.");

                var sourcePath = ReadRequiredString(obj, "source_path", i);
                if (string.IsNullOrWhiteSpace(sourcePath))
                    throw new ArgumentException($"attachments[{i}].source_path is required.");

                var rawKind = ReadOptionalString(obj, "kind", i);
                string kind;
                if (string.IsNullOrWhiteSpace(rawKind))
                {
                    kind = "other";
                }
                else
                {
                    kind = rawKind.Trim().ToLowerInvariant();
                    if (!IsValidKind(kind))
                        throw new ArgumentException($"attachments[{i}].kind must be one of: {string.Join(", ", AllowedKinds)}.");
                }

                var rawSha = ReadOptionalString(obj, "expected_sha256", i);
                string expectedSha = null;
                if (!string.IsNullOrWhiteSpace(rawSha))
                {
                    expectedSha = rawSha.Trim().ToLowerInvariant();
                    if (!IsValidSha256(expectedSha))
                        throw new ArgumentException($"attachments[{i}].expected_sha256 must be a 64-character hexadecimal SHA-256 digest.");
                }

                var caption = ReadOptionalString(obj, "caption", i);
                if (caption != null)
                {
                    caption = caption.Trim();
                    if (caption.Length == 0)
                    {
                        caption = null;
                    }
                    else
                    {
                        if (caption.Length > MaxCaptionLength)
                            throw new ArgumentException($"attachments[{i}].caption must not exceed {MaxCaptionLength} characters.");
                        if (caption.IndexOfAny(new[] { '\r', '\n', '\u0085', '\u2028', '\u2029' }) >= 0)
                            throw new ArgumentException($"attachments[{i}].caption must be one line.");
                    }
                }

                var viewName = ReadOptionalString(obj, "view_name", i);
                if (viewName != null)
                {
                    viewName = viewName.Trim();
                    if (viewName.Length == 0)
                    {
                        viewName = null;
                    }
                    else
                    {
                        if (viewName.Length > MaxViewNameLength)
                            throw new ArgumentException($"attachments[{i}].view_name must not exceed {MaxViewNameLength} characters.");
                        if (viewName.IndexOfAny(new[] { '\r', '\n', '\u0085', '\u2028', '\u2029' }) >= 0)
                            throw new ArgumentException($"attachments[{i}].view_name must be one line.");
                    }
                }

                var optionId = ReadOptionalString(obj, "option_id", i);
                if (optionId != null)
                {
                    optionId = optionId.Trim();
                    if (optionId.Length == 0)
                    {
                        optionId = null;
                    }
                    else if (!IsValidAttachmentId(optionId))
                    {
                        throw new ArgumentException($"attachments[{i}].option_id must match ^[a-z0-9][a-z0-9_-]{{0,31}}$ and must not be a reserved Windows device name.");
                    }
                }

                inputs.Add(new ReportAttachmentInput
                {
                    Id = id,
                    SourcePath = sourcePath,
                    ExpectedSha256 = expectedSha,
                    Kind = kind,
                    Caption = caption,
                    ViewName = viewName,
                    OptionId = optionId
                });
            }

            return inputs;
        }

        private static JToken ReadJsonToken(string json)
        {
            using (var textReader = new StringReader(json))
            using (var reader = new JsonTextReader(textReader)
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 16
            })
            {
                var token = JToken.ReadFrom(reader);
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException("Unexpected content after JSON value.");
                }
                return token;
            }
        }

        private static string ReadRequiredString(JObject obj, string field, int index)
        {
            var token = obj[field];
            if (token == null || token.Type != JTokenType.String)
                throw new ArgumentException($"attachments[{index}].{field} must be a non-empty string.");
            var value = token.Value<string>();
            if (string.IsNullOrEmpty(value))
                throw new ArgumentException($"attachments[{index}].{field} must be a non-empty string.");
            return value;
        }

        private static string ReadOptionalString(JObject obj, string field, int index)
        {
            var token = obj[field];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.String)
                throw new ArgumentException($"attachments[{index}].{field} must be a string.");
            return token.Value<string>();
        }
    }
}
