using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Presentation.History
{
    public enum CodeTokenKind
    {
        Plain,
        Keyword,
        TypeName,
        FunctionName,
        ParamName,
        String,
        Number,
        Comment,
        Punctuation,
        Muted,
        MutedParam,
        RequiredMark,
        ExtraMark
    }

    public readonly struct CodeSpan
    {
        public string Text { get; }
        public CodeTokenKind Kind { get; }
        public bool Bold { get; }

        public CodeSpan(string text, CodeTokenKind kind, bool bold = false)
        {
            Text = text ?? string.Empty;
            Kind = kind;
            Bold = bold;
        }
    }

    public sealed class CodeLine
    {
        public IReadOnlyList<CodeSpan> Spans { get; }
        public CodeLine(IReadOnlyList<CodeSpan> spans) { Spans = spans ?? Array.Empty<CodeSpan>(); }
        public string PlainText => string.Concat(Spans.Select(s => s.Text));
    }

    public sealed class FormattedCodeDocument
    {
        public string LanguageBadge { get; }
        public bool ShowLineNumbers { get; }
        public bool AllowWrap { get; }
        public ActivityInputModel EffectiveModel { get; }
        public IReadOnlyList<CodeLine> Lines { get; }
        public string PlainText { get; }

        public FormattedCodeDocument(
            string languageBadge,
            bool showLineNumbers,
            IReadOnlyList<CodeLine> lines,
            bool allowWrap = false,
            ActivityInputModel effectiveModel = null)
        {
            LanguageBadge = languageBadge ?? string.Empty;
            ShowLineNumbers = showLineNumbers;
            AllowWrap = allowWrap;
            EffectiveModel = effectiveModel;
            Lines = lines ?? Array.Empty<CodeLine>();
            var sb = new StringBuilder();
            for (var i = 0; i < Lines.Count; i++)
            {
                if (i > 0) sb.Append(Environment.NewLine);
                sb.Append(Lines[i].PlainText);
            }
            PlainText = sb.ToString();
        }
    }

    /// <summary>
    /// Host-free code formatter and syntax highlighter for the History INPUT card.
    /// Produces uniform token spans for C# (<c>send_code_to_revit</c>), SQL (kept ready for future
    /// SQL/SQLite tools), typed tool calls (schema + payload), <c>run_baked_tool</c>, and <c>batch_execute</c>.
    /// </summary>
    public static class ActivityCodeFormatter
    {
        private static readonly HashSet<string> CSharpKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch", "char",
            "checked", "class", "const", "continue", "decimal", "default", "delegate", "do", "double",
            "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
            "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
            "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
            "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
            "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
            "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "var", "virtual",
            "void", "volatile", "where", "while", "yield", "select", "from", "orderby", "let", "nameof"
        };

        private static readonly HashSet<string> SqlKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "DISTINCT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "IS", "NULL", "AS", "ON",
            "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "GROUP", "BY", "HAVING",
            "ORDER", "ASC", "DESC", "LIMIT", "OFFSET", "UNION", "ALL", "CASE", "WHEN", "THEN", "ELSE",
            "END", "LIKE", "BETWEEN", "EXISTS", "COUNT", "SUM", "AVG", "MIN", "MAX", "CAST", "COALESCE",
            "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "TABLE", "INDEX", "WITH", "PRAGMA"
        };

        public static FormattedCodeDocument FormatCSharp(string code, string extraParamsJson = null)
        {
            var lines = new List<CodeLine>();

            // Optional header comment for extra options (compile_only, data_hash, modules...) alongside code.
            if (!string.IsNullOrWhiteSpace(extraParamsJson))
            {
                try
                {
                    var obj = JObject.Parse(extraParamsJson);
                    var extras = new List<string>();
                    foreach (var prop in obj.Properties())
                    {
                        if (string.Equals(prop.Name, "code", StringComparison.Ordinal)) continue;
                        extras.Add(prop.Name + " = " + JsonConvert.SerializeObject(prop.Value, Formatting.None));
                    }
                    if (extras.Count > 0)
                    {
                        lines.Add(new CodeLine(new[]
                        {
                            new CodeSpan("// options: " + string.Join(", ", extras), CodeTokenKind.Comment)
                        }));
                    }
                }
                catch { }
            }

            var normalized = (code ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            var rawLines = normalized.Split('\n');
            var inBlockComment = false;
            for (var i = 0; i < rawLines.Length; i++)
                lines.Add(new CodeLine(TokenizeCSharpLine(rawLines[i], ref inBlockComment)));

            return new FormattedCodeDocument("C#", showLineNumbers: true, lines);
        }

        // Retained for future SQL / SQLite tools (revisit when a SQL-backed tool ships).
        public static FormattedCodeDocument FormatSql(string paramsJson)
        {
            var lines = new List<CodeLine>();
            try
            {
                var obj = JObject.Parse(paramsJson ?? "{}");
                foreach (var prop in obj.Properties())
                {
                    if (string.Equals(prop.Name, "sql", StringComparison.Ordinal))
                    {
                        var formatted = FormatSqlClauses(prop.Value.Value<string>() ?? string.Empty);
                        var rawLines = formatted.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
                        for (var i = 0; i < rawLines.Length; i++)
                            lines.Add(new CodeLine(TokenizeSqlLine(rawLines[i])));
                    }
                    else
                    {
                        lines.Add(new CodeLine(new[]
                        {
                            new CodeSpan("-- " + prop.Name + " = " + JsonConvert.SerializeObject(prop.Value, Formatting.None), CodeTokenKind.Comment)
                        }));
                    }
                }
            }
            catch
            {
                lines.Add(new CodeLine(new[] { new CodeSpan(paramsJson ?? string.Empty, CodeTokenKind.Plain) }));
            }

            return new FormattedCodeDocument("SQL", showLineNumbers: true, lines);
        }

        private static readonly string[] SqlClauseKeywords =
        {
            "FULL OUTER JOIN", "LEFT JOIN", "RIGHT JOIN", "INNER JOIN", "CROSS JOIN",
            "GROUP BY", "ORDER BY", "UNION ALL",
            "SELECT", "FROM", "JOIN", "WHERE", "HAVING", "LIMIT", "UNION"
        };

        public static string FormatSqlClauses(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return string.Empty;
            var sb = new StringBuilder(sql.Length + 16);
            var i = 0;
            while (i < sql.Length)
            {
                var c = sql[i];
                // Preserve single-quoted SQL string literals verbatim (including '' escapes).
                if (c == '\'')
                {
                    sb.Append(c);
                    i++;
                    while (i < sql.Length)
                    {
                        sb.Append(sql[i]);
                        if (sql[i] == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            sb.Append(sql[i + 1]);
                            i += 2;
                            continue;
                        }
                        if (sql[i] == '\'') { i++; break; }
                        i++;
                    }
                    continue;
                }
                // Preserve SQL line comments verbatim.
                if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    while (i < sql.Length && sql[i] != '\n')
                        sb.Append(sql[i++]);
                    continue;
                }
                // Collapse preceding horizontal whitespace into a single newline before a clause keyword.
                if (c == ' ' || c == '\t')
                {
                    var wsStart = i;
                    while (i < sql.Length && (sql[i] == ' ' || sql[i] == '\t')) i++;
                    if (sb.Length > 0 && sb[sb.Length - 1] != '\n' && TryMatchSqlClause(sql, i, out var matchedLen))
                    {
                        sb.Append('\n');
                        sb.Append(sql, i, matchedLen);
                        i += matchedLen;
                        continue;
                    }
                    sb.Append(sql, wsStart, i - wsStart);
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString().TrimStart('\n');
        }

        private static bool TryMatchSqlClause(string sql, int index, out int matchedLength)
        {
            for (var k = 0; k < SqlClauseKeywords.Length; k++)
            {
                var clause = SqlClauseKeywords[k];
                if (index + clause.Length > sql.Length) continue;
                if (string.Compare(sql, index, clause, 0, clause.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
                var after = index + clause.Length;
                if (after < sql.Length && (char.IsLetterOrDigit(sql[after]) || sql[after] == '_')) continue;
                matchedLength = clause.Length;
                return true;
            }
            matchedLength = 0;
            return false;
        }

        public static FormattedCodeDocument FormatToolCall(
            string toolName,
            ActivityInputModel model,
            string noInputComment,
            string defaultsDividerComment,
            string bakedToolSchema = null)
        {
            var name = string.IsNullOrWhiteSpace(toolName) ? "tool" : toolName;
            var lines = new List<CodeLine>();

            // Special presentation for run_baked_tool when the baked tool's own schema/params are present.
            if (string.Equals(name, "run_baked_tool", StringComparison.OrdinalIgnoreCase) && !model.ParseFailed)
            {
                var bakedNameParam = model.Parameters.FirstOrDefault(p => p.Name == "name" && p.State == ActivityInputValueState.Passed);
                var bakedParamsParam = model.Parameters.FirstOrDefault(p => p.Name == "params" && p.State == ActivityInputValueState.Passed);
                if (bakedNameParam != null)
                {
                    var bakedName = bakedNameParam.ValueDisplay?.Trim('"');
                    if (!string.IsNullOrWhiteSpace(bakedName))
                    {
                        var outputParam = model.Parameters.FirstOrDefault(p => p.Name == "output");
                        var headerComment = "// baked tool via run_baked_tool"
                            + (outputParam != null && outputParam.State == ActivityInputValueState.Passed
                                ? " (output = " + outputParam.ValueDisplay + ")"
                                : string.Empty);
                        lines.Add(new CodeLine(new[] { new CodeSpan(headerComment, CodeTokenKind.Comment) }));

                        var innerParamsJson = bakedParamsParam != null ? ExtractRawJsonObject(bakedParamsParam.ValueDisplay) : "{}";
                        var innerModel = ActivityInputInspector.Inspect(bakedToolSchema, innerParamsJson);
                        var innerNoInput = innerModel.TakesNoInput ? noInputComment : "(no parameters)";
                        AppendFunctionCallLines(lines, bakedName, innerModel, innerNoInput, defaultsDividerComment);
                        return new FormattedCodeDocument("Baked", showLineNumbers: false, lines, allowWrap: innerModel.ParseFailed, effectiveModel: innerModel);
                    }
                }
            }

            AppendFunctionCallLines(lines, name, model, noInputComment, defaultsDividerComment);
            return new FormattedCodeDocument("Input", showLineNumbers: false, lines, allowWrap: model.ParseFailed, effectiveModel: model);
        }

        public static FormattedCodeDocument FormatBatchCall(ActivityBatchSummary batch)
        {
            var lines = new List<CodeLine>();
            var header = new List<CodeSpan>
            {
                new CodeSpan("batch_execute", CodeTokenKind.FunctionName, bold: true),
                new CodeSpan("(", CodeTokenKind.Punctuation),
                new CodeSpan("  // " + batch.TotalCommands + " commands", CodeTokenKind.Comment)
            };
            if (batch.RolledBack)
                header.Add(new CodeSpan(" · rolled back", CodeTokenKind.RequiredMark));
            lines.Add(new CodeLine(header));

            lines.Add(new CodeLine(new[]
            {
                new CodeSpan("    ", CodeTokenKind.Plain),
                new CodeSpan("continueOnError", CodeTokenKind.ParamName),
                new CodeSpan(": ", CodeTokenKind.Punctuation),
                new CodeSpan("bool", CodeTokenKind.TypeName),
                new CodeSpan(" = ", CodeTokenKind.Punctuation),
                new CodeSpan(batch.ContinueOnError ? "true" : "false", CodeTokenKind.Keyword),
                new CodeSpan(",", CodeTokenKind.Punctuation)
            }));

            lines.Add(new CodeLine(new[]
            {
                new CodeSpan("    ", CodeTokenKind.Plain),
                new CodeSpan("commands", CodeTokenKind.ParamName, bold: true),
                new CodeSpan(": ", CodeTokenKind.Punctuation),
                new CodeSpan("list<command>", CodeTokenKind.TypeName),
                new CodeSpan(" = [", CodeTokenKind.Punctuation)
            }));

            for (var i = 0; i < batch.Children.Count; i++)
            {
                var child = batch.Children[i];
                var compactArgs = FormatCompactCallArgs(child.ParamsJson);
                var statusMark = child.BatchOutcomeUnknown ? "? unknown" : child.BatchSkipped ? "skipped" : child.Success ? "✓ OK" : "✗ FAIL";
                var statusKind = child.BatchOutcomeUnknown ? CodeTokenKind.ExtraMark : child.BatchSkipped ? CodeTokenKind.Muted : child.Success ? CodeTokenKind.Comment : CodeTokenKind.RequiredMark;

                var spans = new List<CodeSpan>
                {
                    new CodeSpan("        ", CodeTokenKind.Plain),
                    new CodeSpan($"[{child.BatchChildIndex}] ", CodeTokenKind.Muted),
                    new CodeSpan(child.ToolName, CodeTokenKind.FunctionName, bold: true),
                    new CodeSpan("(", CodeTokenKind.Punctuation)
                };
                if (!string.IsNullOrEmpty(compactArgs))
                    spans.Add(new CodeSpan(compactArgs, CodeTokenKind.Plain));
                spans.Add(new CodeSpan(")" + (i < batch.Children.Count - 1 ? "," : ""), CodeTokenKind.Punctuation));
                spans.Add(new CodeSpan("  // " + statusMark, statusKind));
                lines.Add(new CodeLine(spans));
            }

            lines.Add(new CodeLine(new[] { new CodeSpan("    ]", CodeTokenKind.Punctuation) }));
            lines.Add(new CodeLine(new[] { new CodeSpan(")", CodeTokenKind.Punctuation) }));
            return new FormattedCodeDocument("Batch", showLineNumbers: false, lines);
        }

        public sealed class SpillReceiptInfo
        {
            public string DisplayPath { get; }
            /// <summary>Non-null only when verified as a non-UNC, non-reparse path strictly inside the local spill directory.</summary>
            public string TrustedPath { get; }
            public string Format { get; }
            public int? OriginalBytes { get; }
            public bool Automatic { get; }

            public SpillReceiptInfo(string displayPath, string trustedPath, string format, int? originalBytes, bool automatic)
            {
                DisplayPath = displayPath;
                TrustedPath = trustedPath;
                Format = format;
                OriginalBytes = originalBytes;
                Automatic = automatic;
            }
        }

        public sealed class TabularOutputInfo
        {
            public string ArrayKey { get; }
            public JArray Rows { get; }
            public IReadOnlyList<(string Key, string Value)> Metadata { get; }

            public TabularOutputInfo(string arrayKey, JArray rows, IReadOnlyList<(string Key, string Value)> metadata)
            {
                ArrayKey = arrayKey;
                Rows = rows;
                Metadata = metadata ?? Array.Empty<(string, string)>();
            }
        }

        /// <summary>
        /// Validates that <paramref name="candidatePath"/> is a canonical local path strictly inside
        /// the rvt-mcp spill directory, rejecting UNC/forward-slash network paths and reparse points.
        /// Never probes network shares.
        /// </summary>
        public static string TryResolveSafeSpillPath(string candidatePath, string spillRootOverride = null)
        {
            if (string.IsNullOrWhiteSpace(candidatePath)) return null;
            var trimmed = candidatePath.Trim();
            // Reject UNC paths (\\host\share, //host/share) and device paths (\\?\...) before touching the filesystem.
            if (trimmed.StartsWith("\\\\", StringComparison.Ordinal)
                || trimmed.StartsWith("//", StringComparison.Ordinal)
                || !Path.IsPathRooted(trimmed))
                return null;

            try
            {
                var root = string.IsNullOrWhiteSpace(spillRootOverride)
                    ? Path.Combine(
                        McpLogger.LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Bimwright", "rvt-mcp", "spill")
                    : spillRootOverride;
                var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var fullCandidate = Path.GetFullPath(trimmed);
                if (!fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return null;

                // Reject reparse points (symlinks/junctions) along the spill path.
                var dir = Path.GetDirectoryName(fullCandidate);
                if (File.Exists(fullCandidate) && (File.GetAttributes(fullCandidate) & FileAttributes.ReparsePoint) != 0)
                    return null;
                var cursor = dir;
                while (!string.IsNullOrEmpty(cursor))
                {
                    if (Directory.Exists(cursor) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                        return null;
                    if (string.Equals(cursor.TrimEnd(Path.DirectorySeparatorChar), fullRoot, StringComparison.OrdinalIgnoreCase))
                        break;
                    var parent = Path.GetDirectoryName(cursor);
                    if (string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase)) break;
                    cursor = parent;
                }

                return fullCandidate;
            }
            catch
            {
                return null;
            }
        }

        public static SpillReceiptInfo TryParseSpillReceipt(
            string resultJson,
            bool outputSpilled,
            string trustedSpillPath = null,
            string spillRootOverride = null)
        {
            // Never treat arbitrary unspilled JSON output as a local spill receipt.
            if (!outputSpilled) return null;

            var safeTrusted = TryResolveSafeSpillPath(trustedSpillPath, spillRootOverride);
            string displayPath = safeTrusted;
            string format = null;
            int? origBytes = null;
            var auto = false;

            if (!string.IsNullOrWhiteSpace(resultJson))
            {
                try
                {
                    var obj = JObject.Parse(resultJson);
                    var pathToken = obj["path"];
                    if (string.IsNullOrWhiteSpace(displayPath) && pathToken != null && pathToken.Type == JTokenType.String)
                        displayPath = pathToken.Value<string>();
                    var origToken = obj["original_response_byte_count"];
                    if (origToken != null && origToken.Type == JTokenType.Integer)
                    {
                        var raw = origToken.Value<long>();
                        origBytes = raw < 0 ? 0 : raw > int.MaxValue ? int.MaxValue : (int)raw;
                    }
                    var fmtToken = obj["format"];
                    if (fmtToken != null && fmtToken.Type == JTokenType.String)
                        format = fmtToken.Value<string>();
                    var autoToken = obj["automatic"];
                    if (autoToken != null && autoToken.Type == JTokenType.Boolean)
                        auto = autoToken.Value<bool>();
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(displayPath)) return null;
            return new SpillReceiptInfo(displayPath, safeTrusted, format, origBytes, auto);
        }

        private static readonly string[] PreferredTableKeys =
        {
            "rows", "elements", "results", "items", "levels", "views", "sheets", "rooms", "families", "warnings", "materials"
        };

        private static bool HasNonEmptyObjectRows(JArray arr)
        {
            if (arr == null || arr.Count == 0 || !(arr[0] is JObject)) return false;
            var limit = Math.Min(arr.Count, 12);
            for (var i = 0; i < limit; i++)
            {
                if (arr[i] is JObject row && row.Count > 0)
                    return true;
            }
            return false;
        }

        public static TabularOutputInfo TryFindTabularArray(string resultJson)
        {
            if (string.IsNullOrWhiteSpace(resultJson)) return null;
            try
            {
                var obj = JObject.Parse(resultJson);
                string pickedKey = null;
                JArray pickedArray = null;

                for (var i = 0; i < PreferredTableKeys.Length; i++)
                {
                    var key = PreferredTableKeys[i];
                    if (obj[key] is JArray arr && HasNonEmptyObjectRows(arr))
                    {
                        pickedKey = key;
                        pickedArray = arr;
                        break;
                    }
                }

                if (pickedArray == null)
                {
                    foreach (var prop in obj.Properties())
                    {
                        if (prop.Value is JArray arr && HasNonEmptyObjectRows(arr))
                        {
                            pickedKey = prop.Name;
                            pickedArray = arr;
                            break;
                        }
                    }
                }

                if (pickedArray == null) return null;

                var metadata = new List<(string, string)>();
                foreach (var prop in obj.Properties())
                {
                    if (string.Equals(prop.Name, pickedKey, StringComparison.Ordinal)) continue;
                    if (prop.Value.Type == JTokenType.Object || prop.Value.Type == JTokenType.Array) continue;
                    var val = prop.Value.Type == JTokenType.Null ? "null" : prop.Value.ToString();
                    if (val.Length > 48) val = val.Substring(0, 45) + "...";
                    metadata.Add((prop.Name, val));
                }

                return new TabularOutputInfo(pickedKey, pickedArray, metadata);
            }
            catch
            {
                return null;
            }
        }

        public static FormattedCodeDocument FormatJsonOutput(string rawJson, bool outputTruncated = false, string truncatedComment = null)
        {
            var lines = new List<CodeLine>();
            if (outputTruncated && !string.IsNullOrWhiteSpace(truncatedComment))
                lines.Add(new CodeLine(new[] { new CodeSpan("// " + truncatedComment, CodeTokenKind.ExtraMark) }));

            if (string.IsNullOrWhiteSpace(rawJson))
                return new FormattedCodeDocument("JSON", showLineNumbers: false, lines);

            try
            {
                var token = JToken.Parse(rawJson);
                var pretty = JsonConvert.SerializeObject(token, Formatting.Indented)
                    .Replace("\r\n", "\n").Replace("\r", "\n");
                foreach (var rawLine in pretty.Split('\n'))
                {
                    var spans = new List<CodeSpan>();
                    AppendJsonLikeLineSpans(spans, rawLine);
                    lines.Add(new CodeLine(spans));
                }
                return new FormattedCodeDocument("JSON", showLineNumbers: false, lines);
            }
            catch
            {
                var normalized = rawJson.Replace("\r\n", "\n").Replace("\r", "\n");
                foreach (var rawLine in normalized.Split('\n'))
                    lines.Add(new CodeLine(new[] { new CodeSpan(rawLine, CodeTokenKind.Plain) }));
                return new FormattedCodeDocument("Text", showLineNumbers: false, lines, allowWrap: true);
            }
        }

        public static FormattedCodeDocument FormatErrorDocument(string errorMessage)
        {
            var lines = new List<CodeLine>();
            var normalized = (errorMessage ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            foreach (var rawLine in normalized.Split('\n'))
                lines.Add(new CodeLine(new[] { new CodeSpan(rawLine, CodeTokenKind.RequiredMark) }));
            return new FormattedCodeDocument("Error", showLineNumbers: false, lines);
        }

        private static void AppendFunctionCallLines(
            List<CodeLine> lines,
            string funcName,
            ActivityInputModel model,
            string noInputComment,
            string defaultsDividerComment)
        {
            if ((model.TakesNoInput || !model.HasSchema) && model.Parameters.Count == 0 && !model.ParseFailed)
            {
                lines.Add(new CodeLine(new[]
                {
                    new CodeSpan(funcName, CodeTokenKind.FunctionName, bold: true),
                    new CodeSpan("()", CodeTokenKind.Punctuation),
                    new CodeSpan("  // " + noInputComment, CodeTokenKind.Comment)
                }));
                return;
            }

            if (model.ParseFailed)
            {
                lines.Add(new CodeLine(new[]
                {
                    new CodeSpan(funcName, CodeTokenKind.FunctionName, bold: true),
                    new CodeSpan("(", CodeTokenKind.Punctuation),
                    new CodeSpan("  // raw payload truncated / unparsed", CodeTokenKind.RequiredMark)
                }));
                var raw = (model.RawParamsFallback ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
                foreach (var rawLine in raw.Split('\n'))
                    lines.Add(new CodeLine(new[] { new CodeSpan("    " + rawLine, CodeTokenKind.Plain) }));
                if (model.Parameters.Count > 0)
                {
                    lines.Add(new CodeLine(new[] { new CodeSpan("    // schema signature", CodeTokenKind.Comment) }));
                    for (var i = 0; i < model.Parameters.Count; i++)
                        AppendParameterLines(lines, model.Parameters[i], namePad: 0, typePad: 0, isLast: i == model.Parameters.Count - 1);
                }
                lines.Add(new CodeLine(new[] { new CodeSpan(")", CodeTokenKind.Punctuation) }));
                return;
            }

            lines.Add(new CodeLine(new[]
            {
                new CodeSpan(funcName, CodeTokenKind.FunctionName, bold: true),
                new CodeSpan("(", CodeTokenKind.Punctuation)
            }));

            var passed = model.Parameters.Where(p => p.State == ActivityInputValueState.Passed).ToList();
            var inactive = model.Parameters.Where(p => p.State != ActivityInputValueState.Passed).ToList();

            var maxNameLen = Math.Min(22, model.Parameters.Max(p => p.Name.Length));
            var maxTypeLen = Math.Min(20, model.Parameters.Max(p => ShortTypeLabel(p.TypeDisplay).Length));

            for (var i = 0; i < passed.Count; i++)
            {
                var isLast = i == passed.Count - 1 && inactive.Count == 0;
                AppendParameterLines(lines, passed[i], maxNameLen, maxTypeLen, isLast);
            }

            if (inactive.Count > 0)
            {
                if (passed.Count > 0)
                    lines.Add(new CodeLine(new[] { new CodeSpan(string.Empty, CodeTokenKind.Plain) }));
                lines.Add(new CodeLine(new[]
                {
                    new CodeSpan("    // " + defaultsDividerComment, CodeTokenKind.Comment)
                }));
                for (var i = 0; i < inactive.Count; i++)
                    AppendParameterLines(lines, inactive[i], maxNameLen, maxTypeLen, isLast: i == inactive.Count - 1);
            }

            lines.Add(new CodeLine(new[] { new CodeSpan(")", CodeTokenKind.Punctuation) }));
        }

        private static void AppendParameterLines(
            List<CodeLine> lines,
            ActivityInputParameter param,
            int namePad,
            int typePad,
            bool isLast)
        {
            var isPassed = param.State == ActivityInputValueState.Passed;
            var shortType = ShortTypeLabel(param.TypeDisplay);
            var enumCommentDetail = shortType == "enum" && param.TypeDisplay.StartsWith("enum(", StringComparison.Ordinal)
                ? param.TypeDisplay
                : null;
            var comma = isLast ? string.Empty : ",";

            var nameGap = namePad > param.Name.Length ? new string(' ', namePad - param.Name.Length) : string.Empty;
            var typeGap = typePad > shortType.Length ? new string(' ', typePad - shortType.Length) : string.Empty;

            var spans = new List<CodeSpan>
            {
                new CodeSpan("    ", CodeTokenKind.Plain),
                new CodeSpan(param.Name, isPassed ? CodeTokenKind.ParamName : CodeTokenKind.MutedParam, bold: isPassed),
                new CodeSpan(":" + nameGap + " ", isPassed ? CodeTokenKind.Punctuation : CodeTokenKind.Muted),
                new CodeSpan(shortType, isPassed ? CodeTokenKind.TypeName : CodeTokenKind.Muted)
            };

            var commentParts = new List<string>();
            if (param.IsRequired) commentParts.Add("required");
            if (param.IsExtra) commentParts.Add("extra");

            if (isPassed)
            {
                if (param.HasDefault) commentParts.Add("default: " + param.DefaultDisplay);
                if (enumCommentDetail != null) commentParts.Add(enumCommentDetail);

                spans.Add(new CodeSpan(typeGap + " = ", CodeTokenKind.Punctuation));

                var rawVal = param.ValueDisplay ?? "null";
                if (!param.IsMultiline)
                {
                    AppendValueSpans(spans, rawVal);
                    if (!string.IsNullOrEmpty(comma))
                        spans.Add(new CodeSpan(comma, CodeTokenKind.Punctuation));
                    if (commentParts.Count > 0)
                        spans.Add(new CodeSpan("  // " + string.Join(" · ", commentParts), CodeTokenKind.Comment));
                    lines.Add(new CodeLine(spans));
                }
                else if (param.IsStringValue)
                {
                    var valLines = rawVal.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
                    spans.Add(new CodeSpan("\"\"\"", CodeTokenKind.String));
                    if (commentParts.Count > 0)
                        spans.Add(new CodeSpan("  // " + string.Join(" · ", commentParts), CodeTokenKind.Comment));
                    lines.Add(new CodeLine(spans));

                    for (var li = 0; li < valLines.Length; li++)
                    {
                        lines.Add(new CodeLine(new[]
                        {
                            new CodeSpan("        ", CodeTokenKind.Plain),
                            new CodeSpan(valLines[li], CodeTokenKind.String)
                        }));
                    }

                    var closeSpans = new List<CodeSpan>
                    {
                        new CodeSpan("        ", CodeTokenKind.Plain),
                        new CodeSpan("\"\"\"", CodeTokenKind.String)
                    };
                    if (!string.IsNullOrEmpty(comma))
                        closeSpans.Add(new CodeSpan(comma, CodeTokenKind.Punctuation));
                    lines.Add(new CodeLine(closeSpans));
                }
                else
                {
                    var valLines = rawVal.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
                    AppendJsonLikeLineSpans(spans, valLines[0]);
                    if (commentParts.Count > 0)
                        spans.Add(new CodeSpan("  // " + string.Join(" · ", commentParts), CodeTokenKind.Comment));
                    lines.Add(new CodeLine(spans));

                    for (var li = 1; li < valLines.Length; li++)
                    {
                        var cont = new List<CodeSpan> { new CodeSpan("        ", CodeTokenKind.Plain) };
                        AppendJsonLikeLineSpans(cont, valLines[li]);
                        if (li == valLines.Length - 1 && !string.IsNullOrEmpty(comma))
                            cont.Add(new CodeSpan(comma, CodeTokenKind.Punctuation));
                        lines.Add(new CodeLine(cont));
                    }
                }
            }
            else if (param.State == ActivityInputValueState.Default)
            {
                commentParts.Add("default");
                if (enumCommentDetail != null) commentParts.Add(enumCommentDetail);

                spans.Add(new CodeSpan(typeGap + " = ", CodeTokenKind.Muted));
                spans.Add(new CodeSpan(param.DefaultDisplay ?? "null", CodeTokenKind.Muted));
                if (!string.IsNullOrEmpty(comma))
                    spans.Add(new CodeSpan(comma, CodeTokenKind.Muted));
                spans.Add(new CodeSpan("  // " + string.Join(" · ", commentParts), CodeTokenKind.Comment));
                lines.Add(new CodeLine(spans));
            }
            else if (param.State == ActivityInputValueState.Unknown)
            {
                if (param.HasDefault)
                {
                    spans.Add(new CodeSpan(" = " + param.DefaultDisplay, CodeTokenKind.Muted));
                    commentParts.Add("default");
                }
                if (enumCommentDetail != null) commentParts.Add(enumCommentDetail);
                if (!string.IsNullOrEmpty(comma))
                    spans.Add(new CodeSpan(comma, CodeTokenKind.Muted));
                if (commentParts.Count > 0)
                    spans.Add(new CodeSpan("  // " + string.Join(" · ", commentParts), CodeTokenKind.Comment));
                lines.Add(new CodeLine(spans));
            }
            else
            {
                commentParts.Add("optional · not passed");
                if (enumCommentDetail != null) commentParts.Add(enumCommentDetail);
                if (!string.IsNullOrEmpty(comma))
                    spans.Add(new CodeSpan(comma, CodeTokenKind.Muted));
                spans.Add(new CodeSpan("  // " + string.Join(" · ", commentParts), CodeTokenKind.Comment));
                lines.Add(new CodeLine(spans));
            }
        }

        private static string ShortTypeLabel(string typeDisplay)
        {
            if (string.IsNullOrEmpty(typeDisplay)) return "any";
            if (typeDisplay.StartsWith("enum(", StringComparison.Ordinal) && typeDisplay.Length > 22)
                return "enum";
            return typeDisplay
                .Replace("integer", "int")
                .Replace("boolean", "bool");
        }

        private static string FormatCompactCallArgs(string paramsJson)
        {
            if (string.IsNullOrWhiteSpace(paramsJson)) return string.Empty;
            try
            {
                var obj = JObject.Parse(paramsJson);
                if (obj.Count == 0) return string.Empty;
                var parts = new List<string>();
                foreach (var prop in obj.Properties())
                {
                    var val = JsonConvert.SerializeObject(prop.Value, Formatting.None);
                    if (val.Length > 28) val = val.Substring(0, 25) + "...";
                    parts.Add(prop.Name + ": " + val);
                    if (parts.Count >= 3 && obj.Count > 3)
                    {
                        parts.Add($"… (+{obj.Count - 3})");
                        break;
                    }
                }
                return string.Join(", ", parts);
            }
            catch
            {
                return "...";
            }
        }

        private static string ExtractRawJsonObject(string valueDisplay)
        {
            if (string.IsNullOrWhiteSpace(valueDisplay)) return "{}";
            var trimmed = valueDisplay.Trim();
            return trimmed.StartsWith("{", StringComparison.Ordinal) ? trimmed : "{}";
        }

        private static void AppendValueSpans(List<CodeSpan> spans, string literal)
        {
            if (string.IsNullOrEmpty(literal))
            {
                spans.Add(new CodeSpan("null", CodeTokenKind.Keyword));
                return;
            }
            if (literal.StartsWith("\"", StringComparison.Ordinal) && literal.EndsWith("\"", StringComparison.Ordinal))
            {
                spans.Add(new CodeSpan(literal, CodeTokenKind.String));
                return;
            }
            if (literal == "true" || literal == "false" || literal == "null")
            {
                spans.Add(new CodeSpan(literal, CodeTokenKind.Keyword));
                return;
            }
            if (char.IsDigit(literal[0]) || (literal[0] == '-' && literal.Length > 1 && char.IsDigit(literal[1])))
            {
                spans.Add(new CodeSpan(literal, CodeTokenKind.Number));
                return;
            }
            AppendJsonLikeLineSpans(spans, literal);
        }

        private static void AppendJsonLikeLineSpans(List<CodeSpan> spans, string line)
        {
            var i = 0;
            while (i < line.Length)
            {
                var c = line[i];
                if (c == '"')
                {
                    var start = i++;
                    while (i < line.Length)
                    {
                        if (line[i] == '\\' && i + 1 < line.Length) { i += 2; continue; }
                        if (line[i] == '"') { i++; break; }
                        i++;
                    }
                    var token = line.Substring(start, i - start);
                    // Peek ahead for ':' to distinguish JSON key from string value.
                    var j = i;
                    while (j < line.Length && line[j] == ' ') j++;
                    var isKey = j < line.Length && line[j] == ':';
                    spans.Add(new CodeSpan(token, isKey ? CodeTokenKind.ParamName : CodeTokenKind.String));
                    continue;
                }
                if (char.IsDigit(c) || (c == '-' && i + 1 < line.Length && char.IsDigit(line[i + 1])))
                {
                    var start = i++;
                    while (i < line.Length && (char.IsDigit(line[i]) || line[i] == '.' || line[i] == 'e' || line[i] == 'E' || line[i] == '+' || line[i] == '-')) i++;
                    spans.Add(new CodeSpan(line.Substring(start, i - start), CodeTokenKind.Number));
                    continue;
                }
                if (char.IsLetter(c))
                {
                    var start = i++;
                    while (i < line.Length && char.IsLetterOrDigit(line[i])) i++;
                    var word = line.Substring(start, i - start);
                    var kind = word == "true" || word == "false" || word == "null" ? CodeTokenKind.Keyword : CodeTokenKind.Plain;
                    spans.Add(new CodeSpan(word, kind));
                    continue;
                }
                if ("{}[]:,".IndexOf(c) >= 0)
                {
                    spans.Add(new CodeSpan(c.ToString(), CodeTokenKind.Punctuation));
                    i++;
                    continue;
                }
                var plainStart = i++;
                while (i < line.Length && line[i] != '"' && !char.IsLetterOrDigit(line[i]) && "{}[]:,-".IndexOf(line[i]) < 0) i++;
                spans.Add(new CodeSpan(line.Substring(plainStart, i - plainStart), CodeTokenKind.Plain));
            }
        }

        private static IReadOnlyList<CodeSpan> TokenizeCSharpLine(string line, ref bool inBlockComment)
        {
            var spans = new List<CodeSpan>();
            var i = 0;
            while (i < line.Length)
            {
                if (inBlockComment)
                {
                    var end = line.IndexOf("*/", i, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        spans.Add(new CodeSpan(line.Substring(i), CodeTokenKind.Comment));
                        break;
                    }
                    spans.Add(new CodeSpan(line.Substring(i, end + 2 - i), CodeTokenKind.Comment));
                    i = end + 2;
                    inBlockComment = false;
                    continue;
                }

                var c = line[i];
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    spans.Add(new CodeSpan(line.Substring(i), CodeTokenKind.Comment));
                    break;
                }
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '*')
                {
                    var end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        spans.Add(new CodeSpan(line.Substring(i), CodeTokenKind.Comment));
                        inBlockComment = true;
                        break;
                    }
                    spans.Add(new CodeSpan(line.Substring(i, end + 2 - i), CodeTokenKind.Comment));
                    i = end + 2;
                    continue;
                }
                if ((c == '@' || c == '$') && i + 1 < line.Length && line[i + 1] == '"')
                {
                    var verbatim = c == '@';
                    var start = i;
                    i += 2;
                    while (i < line.Length)
                    {
                        if (verbatim && line[i] == '"' && i + 1 < line.Length && line[i + 1] == '"') { i += 2; continue; }
                        if (!verbatim && line[i] == '\\' && i + 1 < line.Length) { i += 2; continue; }
                        if (line[i] == '"') { i++; break; }
                        i++;
                    }
                    spans.Add(new CodeSpan(line.Substring(start, i - start), CodeTokenKind.String));
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    var quote = c;
                    var start = i++;
                    while (i < line.Length)
                    {
                        if (line[i] == '\\' && i + 1 < line.Length) { i += 2; continue; }
                        if (line[i] == quote) { i++; break; }
                        i++;
                    }
                    spans.Add(new CodeSpan(line.Substring(start, i - start), CodeTokenKind.String));
                    continue;
                }
                if (char.IsDigit(c))
                {
                    var start = i++;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '.' || line[i] == '_')) i++;
                    spans.Add(new CodeSpan(line.Substring(start, i - start), CodeTokenKind.Number));
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    var start = i++;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                    var word = line.Substring(start, i - start);
                    if (CSharpKeywords.Contains(word))
                        spans.Add(new CodeSpan(word, CodeTokenKind.Keyword));
                    else if (char.IsUpper(word[0]) && word.Length > 1 && word.Any(char.IsLower))
                        spans.Add(new CodeSpan(word, CodeTokenKind.TypeName));
                    else
                        spans.Add(new CodeSpan(word, CodeTokenKind.Plain));
                    continue;
                }

                var plainStart = i++;
                while (i < line.Length && !char.IsLetterOrDigit(line[i]) && line[i] != '_' && line[i] != '"' && line[i] != '\'' && line[i] != '/' && line[i] != '@' && line[i] != '$') i++;
                spans.Add(new CodeSpan(line.Substring(plainStart, i - plainStart), CodeTokenKind.Plain));
            }
            return spans;
        }

        private static IReadOnlyList<CodeSpan> TokenizeSqlLine(string line)
        {
            var spans = new List<CodeSpan>();
            var i = 0;
            while (i < line.Length)
            {
                var c = line[i];
                if (c == '-' && i + 1 < line.Length && line[i + 1] == '-')
                {
                    spans.Add(new CodeSpan(line.Substring(i), CodeTokenKind.Comment));
                    break;
                }
                if (c == '\'')
                {
                    var start = i++;
                    while (i < line.Length)
                    {
                        if (line[i] == '\'' && i + 1 < line.Length && line[i + 1] == '\'') { i += 2; continue; }
                        if (line[i] == '\'') { i++; break; }
                        i++;
                    }
                    spans.Add(new CodeSpan(line.Substring(start, i - start), CodeTokenKind.String));
                    continue;
                }
                if (char.IsDigit(c))
                {
                    var start = i++;
                    while (i < line.Length && (char.IsDigit(line[i]) || line[i] == '.')) i++;
                    spans.Add(new CodeSpan(line.Substring(start, i - start), CodeTokenKind.Number));
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    var start = i++;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                    var word = line.Substring(start, i - start);
                    if (SqlKeywords.Contains(word))
                        spans.Add(new CodeSpan(word, CodeTokenKind.Keyword, bold: true));
                    else
                        spans.Add(new CodeSpan(word, CodeTokenKind.Plain));
                    continue;
                }
                var plainStart = i++;
                while (i < line.Length && !char.IsLetterOrDigit(line[i]) && line[i] != '_' && line[i] != '\'' && line[i] != '-') i++;
                spans.Add(new CodeSpan(line.Substring(plainStart, i - plainStart), CodeTokenKind.Plain));
            }
            return spans;
        }
    }
}
