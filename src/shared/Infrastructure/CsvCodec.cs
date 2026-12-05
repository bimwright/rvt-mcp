using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Host-free RFC 4180 CSV parser and writer shared by export and workflow handlers.
    /// Preserves multi-line quoted fields on read, rejects malformed quoting/column overflow,
    /// and neutralizes spreadsheet formula prefixes on write without corrupting valid numbers.
    /// </summary>
    public static class CsvCodec
    {
        public const long MaxFileBytes = 64L * 1024 * 1024;
        private static readonly char[] CsvSpecialChars = { ',', '"', '\r', '\n' };

        /// <summary>
        /// Neutralizes text cells that spreadsheet software (Excel / LibreOffice Calc) could
        /// interpret as formulas when opened, while preserving valid finite signed numeric values
        /// such as <c>-3500</c>, <c>+3.600</c>, and <c>-0.05</c>.
        /// </summary>
        public static string NeutralizeFormula(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            var firstSignificant = 0;
            while (firstSignificant < value.Length &&
                   (char.IsWhiteSpace(value[firstSignificant]) ||
                    char.IsControl(value[firstSignificant]) ||
                    value[firstSignificant] == '\uFEFF'))
            {
                firstSignificant++;
            }

            if (firstSignificant >= value.Length)
                return value;

            var trigger = value[firstSignificant];
            if (trigger == '=' || trigger == '@')
                return "'" + value;

            if (trigger == '+' || trigger == '-')
            {
                // Preserve valid signed numbers (e.g. -3500, +3.6, -0.05), but neutralize
                // non-numeric signed expressions (-1+1, +CMD|..., -Infinity) and control/BOM-prefixed strings.
                var trimmed = value.Trim();
                if (HasControlOrBomChar(value) || !IsSafeFiniteNumber(trimmed))
                    return "'" + value;
            }

            return value;
        }

        /// <summary>
        /// Escapes a single CSV field according to RFC 4180 (quoting fields that contain
        /// commas, double quotes, CR, or LF and doubling embedded quotes), applying formula
        /// neutralization first by default.
        /// </summary>
        public static string EscapeCell(string value, bool neutralizeFormulas = true)
        {
            var text = value ?? string.Empty;
            if (neutralizeFormulas)
                text = NeutralizeFormula(text);

            if (text.IndexOfAny(CsvSpecialChars) < 0)
                return text;

            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>
        /// Serializes a <see cref="JArray"/> of row objects to RFC 4180 CSV (CRLF line endings).
        /// </summary>
        public static string Write(JArray rows, IEnumerable<string> columns, bool neutralizeFormulas = true)
        {
            var cols = (columns ?? Enumerable.Empty<string>()).ToArray();
            if (cols.Length == 0)
                return string.Empty;

            var sb = new StringBuilder();
            sb.Append(string.Join(",", cols.Select(c => EscapeCell(c, neutralizeFormulas))));
            sb.Append("\r\n");

            if (rows != null)
            {
                foreach (var rowToken in rows)
                {
                    if (!(rowToken is JObject obj))
                        continue;

                    var cells = new string[cols.Length];
                    for (var i = 0; i < cols.Length; i++)
                        cells[i] = EscapeCell(FormatToken(obj[cols[i]]), neutralizeFormulas);

                    sb.Append(string.Join(",", cells));
                    sb.Append("\r\n");
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Serializes dictionary-backed rows (such as <c>export_elements_data</c>) to RFC 4180 CSV.
        /// </summary>
        public static string Write(
            IReadOnlyList<string> columns,
            IEnumerable<IDictionary<string, object>> rows,
            bool neutralizeFormulas = true)
        {
            if (columns == null || columns.Count == 0)
                return string.Empty;

            var sb = new StringBuilder();
            sb.Append(string.Join(",", columns.Select(c => EscapeCell(c, neutralizeFormulas))));
            sb.Append("\r\n");

            if (rows != null)
            {
                foreach (var row in rows)
                {
                    if (row == null)
                        continue;

                    var cells = new string[columns.Count];
                    for (var i = 0; i < columns.Count; i++)
                    {
                        object value = null;
                        if (columns[i] != null)
                            row.TryGetValue(columns[i], out value);
                        cells[i] = EscapeCell(FormatValue(value), neutralizeFormulas);
                    }

                    sb.Append(string.Join(",", cells));
                    sb.Append("\r\n");
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Reads an RFC 4180 CSV file (stripping UTF-8 BOM if present) into a <see cref="JArray"/>
        /// of <see cref="JObject"/> rows keyed by header name. Enforces <see cref="MaxFileBytes"/>.
        /// </summary>
        public static JArray ReadRowsFromFile(string path, long maxFileBytes = MaxFileBytes)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("CSV path is required.", nameof(path));

            var info = new FileInfo(path);
            if (info.Exists && info.Length > maxFileBytes)
            {
                throw new InvalidOperationException(
                    "CSV file exceeds the maximum supported size (" +
                    maxFileBytes.ToString(CultureInfo.InvariantCulture) + " bytes).");
            }

            using (var reader = new StreamReader(path, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
                return ReadRows(reader);
        }

        /// <summary>
        /// Parses RFC 4180 CSV text into a <see cref="JArray"/> of <see cref="JObject"/> rows.
        /// </summary>
        public static JArray ReadRows(string csvText)
        {
            using (var reader = new StringReader(csvText ?? string.Empty))
                return ReadRows(reader);
        }

        /// <summary>
        /// Streaming RFC 4180 CSV reader returning a <see cref="JArray"/> of <see cref="JObject"/> rows.
        /// Preserves embedded newlines inside quoted fields and rejects unclosed quotes, stray
        /// characters around quotes, empty/duplicate headers, and rows whose column count differs from the header.
        /// </summary>
        public static JArray ReadRows(TextReader reader)
        {
            if (reader == null)
                throw new ArgumentNullException(nameof(reader));

            var rows = new JArray();
            List<string> headers = null;
            var dataRowIndex = 0;

            foreach (var record in ReadRecordsStream(reader))
            {
                if (headers == null)
                {
                    headers = record;
                    var seenHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (var c = 0; c < headers.Count; c++)
                    {
                        var header = headers[c];
                        if (string.IsNullOrWhiteSpace(header))
                            throw new FormatException("CSV header contains an empty column name at index " + c.ToString(CultureInfo.InvariantCulture) + ".");
                        if (!seenHeaders.Add(header))
                            throw new FormatException("Duplicate CSV header column: '" + header + "'.");
                    }
                    continue;
                }

                dataRowIndex++;
                if (record.Count > headers.Count)
                {
                    throw new FormatException(
                        "CSV row " + dataRowIndex.ToString(CultureInfo.InvariantCulture) +
                        " has " + record.Count.ToString(CultureInfo.InvariantCulture) +
                        " column(s), exceeding header count " + headers.Count.ToString(CultureInfo.InvariantCulture) + ".");
                }

                // A truncated row must not import as empty values: that would silently clear parameters.
                if (record.Count < headers.Count)
                {
                    throw new FormatException(
                        "CSV row " + dataRowIndex.ToString(CultureInfo.InvariantCulture) +
                        " has " + record.Count.ToString(CultureInfo.InvariantCulture) +
                        " column(s), fewer than header count " + headers.Count.ToString(CultureInfo.InvariantCulture) +
                        ". Every row needs one cell per header column; keep the commas of empty cells.");
                }

                var obj = new JObject();
                for (var c = 0; c < headers.Count; c++)
                    obj[headers[c]] = record[c];

                rows.Add(obj);
            }

            return rows;
        }

        /// <summary>
        /// Streaming RFC 4180 parser returning raw non-blank records.
        /// </summary>
        public static List<List<string>> ReadRecords(TextReader reader)
        {
            if (reader == null)
                throw new ArgumentNullException(nameof(reader));

            return ReadRecordsStream(reader).ToList();
        }

        /// <summary>
        /// Lazily streams parsed RFC 4180 records without double-buffering the whole file.
        /// </summary>
        public static IEnumerable<List<string>> ReadRecordsStream(TextReader reader)
        {
            if (reader == null)
                throw new ArgumentNullException(nameof(reader));

            return ReadRecordsIterator(reader);
        }

        private static IEnumerable<List<string>> ReadRecordsIterator(TextReader reader)
        {
            // Strip a single leading UTF-8 BOM if present in a StringReader or unstripped stream.
            if (reader.Peek() == '\uFEFF')
                reader.Read();

            var recordNumber = 0;
            while (reader.Peek() != -1)
            {
                recordNumber++;
                var fields = new List<string>();
                var field = new StringBuilder();
                var inQuotes = false;
                var fieldStarted = false;
                var anyQuoted = false;
                var justClosedQuote = false;

                while (true)
                {
                    var raw = reader.Read();
                    if (raw == -1)
                    {
                        if (inQuotes)
                            throw new FormatException("Unterminated quoted field in CSV at record " + recordNumber.ToString(CultureInfo.InvariantCulture) + ".");

                        fields.Add(field.ToString());
                        break;
                    }

                    var ch = (char)raw;
                    if (inQuotes)
                    {
                        if (ch == '"')
                        {
                            if (reader.Peek() == '"')
                            {
                                reader.Read();
                                field.Append('"');
                            }
                            else
                            {
                                inQuotes = false;
                                justClosedQuote = true;
                            }
                        }
                        else
                        {
                            field.Append(ch);
                        }
                    }
                    else if (justClosedQuote)
                    {
                        if (ch == ',')
                        {
                            fields.Add(field.ToString());
                            field.Clear();
                            fieldStarted = false;
                            justClosedQuote = false;
                        }
                        else if (ch == '\r')
                        {
                            if (reader.Peek() == '\n')
                                reader.Read();
                            fields.Add(field.ToString());
                            break;
                        }
                        else if (ch == '\n')
                        {
                            fields.Add(field.ToString());
                            break;
                        }
                        else
                        {
                            throw new FormatException("Unexpected character after closing quote in CSV at record " + recordNumber.ToString(CultureInfo.InvariantCulture) + ".");
                        }
                    }
                    else
                    {
                        if (ch == '"')
                        {
                            if (!fieldStarted)
                            {
                                inQuotes = true;
                                fieldStarted = true;
                                anyQuoted = true;
                            }
                            else
                            {
                                throw new FormatException("Unexpected quote in unquoted CSV field at record " + recordNumber.ToString(CultureInfo.InvariantCulture) + ".");
                            }
                        }
                        else if (ch == ',')
                        {
                            fields.Add(field.ToString());
                            field.Clear();
                            fieldStarted = false;
                        }
                        else if (ch == '\r')
                        {
                            if (reader.Peek() == '\n')
                                reader.Read();
                            fields.Add(field.ToString());
                            break;
                        }
                        else if (ch == '\n')
                        {
                            fields.Add(field.ToString());
                            break;
                        }
                        else
                        {
                            fieldStarted = true;
                            field.Append(ch);
                        }
                    }
                }

                // Skip unquoted blank separator lines while keeping explicit quoted empty values ("").
                if (fields.Count == 1 && !anyQuoted && string.IsNullOrWhiteSpace(fields[0]))
                    continue;

                yield return fields;
            }
        }

        public static string FormatValue(object value)
        {
            if (value == null)
                return string.Empty;

            switch (value)
            {
                case string s:
                    return s;
                case bool b:
                    return b ? "true" : "false";
                case double d:
                    return d.ToString("R", CultureInfo.InvariantCulture);
                case float f:
                    return f.ToString("R", CultureInfo.InvariantCulture);
                case int i:
                    return i.ToString(CultureInfo.InvariantCulture);
                case long l:
                    return l.ToString(CultureInfo.InvariantCulture);
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }

        private static string FormatToken(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                return string.Empty;

            if (token is JValue jv)
            {
                if (jv.Value is string s)
                    return s;
                if (jv.Value is IFormattable formattable)
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                return Convert.ToString(jv.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            return token.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static bool HasControlOrBomChar(string value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsControl(value[i]) || value[i] == '\uFEFF')
                    return true;
            }
            return false;
        }

        private static bool IsSafeFiniteNumber(string trimmed)
        {
            if (string.IsNullOrEmpty(trimmed))
                return false;

            const NumberStyles styles =
                NumberStyles.AllowLeadingSign |
                NumberStyles.AllowDecimalPoint |
                NumberStyles.AllowExponent;

            return double.TryParse(trimmed, styles, CultureInfo.InvariantCulture, out var parsed)
                && !double.IsNaN(parsed)
                && !double.IsInfinity(parsed);
        }
    }
}
