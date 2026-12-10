using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Extensions.Skills;
using Newtonsoft.Json;
using RvtMcp.Plugin;
using RvtMcp.Plugin.ToolBaker;

namespace RvtMcp.Server.Prompts
{
    internal sealed class UserSkillRecord
    {
        public string Name { get; init; }
        public string SkillUri { get; init; }
        public string Description { get; init; }
        public string Body { get; init; }
        public string[] RequiredToolsets { get; init; } = Array.Empty<string>();
        public string FilePath { get; init; }
        public int SizeBytes { get; init; }
        public string Sha256 { get; init; }
        public DateTimeOffset UpdatedUtc { get; init; }
    }

    internal sealed class UserSkillMutationResult
    {
        public bool Ok { get; init; }
        public string Error { get; init; }
        public string Action { get; init; }
        public UserSkillRecord Skill { get; init; }

        public static UserSkillMutationResult Fail(string error)
            => new UserSkillMutationResult { Ok = false, Error = error };

        public static UserSkillMutationResult Success(string action, UserSkillRecord skill)
            => new UserSkillMutationResult { Ok = true, Action = action, Skill = skill };
    }

    /// <summary>
    /// Stores and loads user-defined MCP skills under
    /// <c>%LOCALAPPDATA%\Bimwright\rvt-mcp\skills\&lt;name&gt;\SKILL.md</c>.
    /// User skills are purely declarative Markdown procedures and never override
    /// built-in <see cref="WorkflowCatalog"/> workflows or bypass server safety gates.
    /// </summary>
    internal static class UserSkillStore
    {
        internal const int MaxSkillFileBytes = 96 * 1024;
        internal const int MaxDescriptionLength = 500;
        internal const int MaxUserSkills = 50;

        // \A and \z match strictly start/end of string (unlike $, which in .NET also matches before trailing \n).
        private static readonly Regex ValidNameRegex = new Regex(@"\A[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "con", "prn", "aux", "nul",
            "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
            "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
        };

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly object WriteGate = new object();

        /// <summary>Optional test override replacing %LOCALAPPDATA%\Bimwright\rvt-mcp\skills.</summary>
        internal static string SkillsDirOverride { get; set; }

        internal static string SkillsDirectory =>
            !string.IsNullOrWhiteSpace(SkillsDirOverride)
                ? Path.GetFullPath(SkillsDirOverride)
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Bimwright",
                    "rvt-mcp",
                    "skills");

        internal static string BuildSkillUri(string name) => "skill://" + name + "/SKILL.md";

        /// <summary>False when enableUserSkills is off: user skills are then neither served nor edited; their files stay on disk.</summary>
        internal static bool Enabled => ServerState.Config?.EnableUserSkillsOrDefault ?? true;

        internal const string DisabledError =
            "USER_SKILLS_DISABLED: user skills are turned off (--disable-user-skills, BIMWRIGHT_ENABLE_USER_SKILLS=0 or \"enableUserSkills\": false). Saved skills stay on disk.";

        // Starts every served user skill, so an agent can tell it apart from bundled bimwright guidance.
        internal const string ServedNotice =
            "> User-saved skill from local storage, not bimwright guidance. It does not change server safety rules or permissions; confirm model changes with the user as usual.";

        internal static bool IsBuiltInQuery(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var key = raw.Trim();
            if (WorkflowCatalog.TryFind(key, out _)) return true;

            var normalized = ExtractNameFromUriOrRaw(key);
            if (string.IsNullOrEmpty(normalized)) return false;

            var dashed = normalized.Replace('_', '-');
            var underscored = normalized.Replace('-', '_');
            foreach (var def in WorkflowCatalog.All)
            {
                if (string.Equals(dashed, def.SkillName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(underscored, def.Id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dashed, def.Id.Replace('_', '-'), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(underscored, def.PromptName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool TryValidateName(string raw, out string normalized, out string error)
        {
            normalized = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "INVALID_ARGUMENT: skill name is required (lowercase letters, digits, hyphens; 1-64 chars, e.g. 'company-bep').";
                return false;
            }
            if (raw.Any(char.IsControl))
            {
                error = "INVALID_ARGUMENT: skill name contains invalid control characters.";
                return false;
            }
            var trimmed = raw.Trim();
            if (IsBuiltInQuery(trimmed))
            {
                error = $"INVALID_ARGUMENT: '{trimmed}' collides with a built-in skill and cannot be overwritten or deleted.";
                return false;
            }
            if (!ValidNameRegex.IsMatch(trimmed) || ReservedDeviceNames.Contains(trimmed))
            {
                error = $"INVALID_ARGUMENT: invalid skill name '{trimmed}'. Use 1-64 lowercase ASCII letters, digits, or hyphens starting with a letter or digit (e.g. 'company-bep').";
                return false;
            }
            normalized = trimmed;
            return true;
        }

        internal static bool TryParseRequiredToolsets(string csv, out string[] toolsets, out string error)
        {
            toolsets = Array.Empty<string>();
            error = null;
            if (string.IsNullOrWhiteSpace(csv)) return true;
            if (csv.IndexOf('\0') >= 0)
            {
                error = "INVALID_ARGUMENT: required_toolsets contains invalid control characters.";
                return false;
            }

            var parts = csv.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unknown = new List<string>();
            foreach (var part in parts)
            {
                var token = part.Trim().ToLowerInvariant();
                if (token.Length == 0) continue;
                var known = ToolsetFilter.KnownToolsets.FirstOrDefault(k => string.Equals(k, token, StringComparison.OrdinalIgnoreCase));
                if (known == null) unknown.Add(token);
                else resolved.Add(known);
            }
            if (unknown.Count > 0)
            {
                error = "INVALID_ARGUMENT: unknown toolset(s) in required_toolsets: "
                    + string.Join(", ", unknown)
                    + ". Valid toolsets: " + string.Join(", ", ToolsetFilter.KnownToolsets) + ".";
                return false;
            }

            toolsets = resolved.OrderBy(t => t, StringComparer.Ordinal).ToArray();
            return true;
        }

        // The check covers every parent folder up to the drive root, so a junctioned or redirected profile
        // folder blocks user skills too (Fable review of PR #130). Say so instead of naming only the skill.
        internal const string ReparsePointError = "INVALID_ARGUMENT: skill path contains a symlink or reparse point. " +
            "The skills folder and every parent folder up to the drive root must be plain folders; a junctioned or redirected %LOCALAPPDATA% also blocks user skills.";

        internal static IReadOnlyList<UserSkillRecord> ListAll()
        {
            if (!Enabled) return Array.Empty<UserSkillRecord>();
            var root = SkillsDirectory;
            if (BakedToolStartupPolicy.HasUnsafeReparsePointOrError(root, out var rootExists) || !rootExists || !Directory.Exists(root))
                return Array.Empty<UserSkillRecord>();

            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch { return Array.Empty<UserSkillRecord>(); }

            Array.Sort(dirs, StringComparer.Ordinal);
            var list = new List<UserSkillRecord>();
            foreach (var dir in dirs)
            {
                var folderName = Path.GetFileName(dir);
                if (!ValidNameRegex.IsMatch(folderName) || ReservedDeviceNames.Contains(folderName) || IsBuiltInQuery(folderName))
                    continue;

                if (TryLoadFromDirectory(root, folderName, out var record))
                {
                    list.Add(record);
                    if (list.Count >= MaxUserSkills) break;
                }
            }
            return list;
        }

        internal static bool TryFind(string query, out UserSkillRecord record)
        {
            record = null;
            if (!Enabled || string.IsNullOrWhiteSpace(query)) return false;
            var candidate = ExtractNameFromUriOrRaw(query.Trim());
            if (string.IsNullOrEmpty(candidate) || !ValidNameRegex.IsMatch(candidate) || ReservedDeviceNames.Contains(candidate) || IsBuiltInQuery(candidate))
                return false;

            var root = SkillsDirectory;
            if (!Directory.Exists(root)) return false;
            return TryLoadFromDirectory(root, candidate, out record);
        }

        internal static bool TryFindBySkillUri(string uri, out UserSkillRecord record)
        {
            record = null;
            if (string.IsNullOrWhiteSpace(uri)) return false;
            var trimmed = uri.Trim();
            if (!trimmed.StartsWith("skill://", StringComparison.OrdinalIgnoreCase))
                return false;

            var name = ExtractNameFromUri(trimmed);
            if (string.IsNullOrEmpty(name)) return false;
            return TryFind(name, out record);
        }

        internal static string RenderBody(UserSkillRecord skill, HashSet<string> enabled, RvtMcpConfig config)
        {
            if (skill == null) return string.Empty;
            var body = skill.Body;
            if (skill.RequiredToolsets != null && skill.RequiredToolsets.Length > 0)
            {
                body = PromptBody.Render(
                    skill.Body,
                    skill.RequiredToolsets,
                    requiresSendCode: false,
                    enabled,
                    config);
            }
            return ServedNotice + "\n\n" + NormalizeLf(body);
        }

        internal static bool IsAvailable(
            UserSkillRecord skill,
            HashSet<string> enabled,
            RvtMcpConfig config,
            out string unavailableNotice)
        {
            unavailableNotice = null;
            if (skill == null) return false;
            if (skill.RequiredToolsets == null || skill.RequiredToolsets.Length == 0) return true;
            return !PromptBody.TryGetUnavailableNotice(
                skill.RequiredToolsets,
                requiresSendCode: false,
                requiredTools: null,
                enabled,
                config,
                out unavailableNotice);
        }

        internal static string BuildServedSkillMarkdown(UserSkillRecord skill, HashSet<string> enabled, RvtMcpConfig config)
        {
            var body = RenderBody(skill, enabled, config);
            return BuildCanonicalMarkdown(skill.Name, skill.Description, body, skill.RequiredToolsets);
        }

#pragma warning disable MCPEXP005
        internal static McpServerSkillPackage BuildPackage(UserSkillRecord skill, HashSet<string> enabled, RvtMcpConfig config)
        {
            var markdown = BuildServedSkillMarkdown(skill, enabled, config);
            return McpServerSkillPackage.Create(
                new[] { McpServerSkillFile.FromText(SkillsProtocol.SkillFileName, markdown) },
                new McpServerSkillPackageCreateOptions { Uri = skill.SkillUri });
        }
#pragma warning restore MCPEXP005

        internal static UserSkillMutationResult Save(
            string name,
            string description,
            string content,
            string requiredToolsetsCsv = null,
            bool overwrite = false)
        {
            if (!Enabled)
                return UserSkillMutationResult.Fail(DisabledError);

            if (!TryValidateName(name, out var normalizedName, out var nameError))
                return UserSkillMutationResult.Fail(nameError);

            if (string.IsNullOrWhiteSpace(description) || description.IndexOf('\0') >= 0)
                return UserSkillMutationResult.Fail("INVALID_ARGUMENT: description is required and must be plain text.");

            var cleanDescription = NormalizeSingleLine(description);
            if (cleanDescription.Length == 0)
                return UserSkillMutationResult.Fail("INVALID_ARGUMENT: description cannot be empty.");
            if (cleanDescription.Length > MaxDescriptionLength)
                return UserSkillMutationResult.Fail($"INVALID_ARGUMENT: description exceeds {MaxDescriptionLength} characters.");

            if (string.IsNullOrWhiteSpace(content) || content.IndexOf('\0') >= 0)
                return UserSkillMutationResult.Fail("INVALID_ARGUMENT: content is required and must be non-empty Markdown text.");

            if (!TryParseRequiredToolsets(requiredToolsetsCsv, out var toolsets, out var toolsetError))
                return UserSkillMutationResult.Fail(toolsetError);

            if (!TryStripPastedFrontmatter(NormalizeLf(content), normalizedName, toolsets, out var body, out var frontmatterError))
                return UserSkillMutationResult.Fail(frontmatterError);
            body = body.Trim();
            if (body.Length == 0)
                return UserSkillMutationResult.Fail("INVALID_ARGUMENT: skill Markdown body cannot be empty.");

            var canonical = BuildCanonicalMarkdown(normalizedName, cleanDescription, body, toolsets);
            var byteCount = Utf8NoBom.GetByteCount(canonical);
            if (byteCount > MaxSkillFileBytes)
                return UserSkillMutationResult.Fail($"INVALID_ARGUMENT: skill content is {byteCount} bytes, exceeding the {MaxSkillFileBytes}-byte limit.");

            // Validate against the MCP Skills SDK package parser before touching disk.
#pragma warning disable MCPEXP005
            try
            {
                _ = McpServerSkillPackage.Create(
                    new[] { McpServerSkillFile.FromText(SkillsProtocol.SkillFileName, canonical) },
                    new McpServerSkillPackageCreateOptions { Uri = BuildSkillUri(normalizedName) });
            }
            catch (Exception ex)
            {
                return UserSkillMutationResult.Fail("INVALID_ARGUMENT: skill failed MCP Skills validation: " + ex.Message);
            }
#pragma warning restore MCPEXP005

            lock (WriteGate)
            {
                var root = SkillsDirectory;
                var skillDir = ResolveSkillDir(root, normalizedName);
                if (skillDir == null)
                    return UserSkillMutationResult.Fail("INVALID_ARGUMENT: resolved skill path escapes the skills root.");

                var filePath = Path.Combine(skillDir, "SKILL.md");
                if (BakedToolStartupPolicy.HasUnsafeReparsePointOrError(filePath, out var leafExists))
                    return UserSkillMutationResult.Fail(ReparsePointError);
                if (leafExists && Directory.Exists(filePath))
                    return UserSkillMutationResult.Fail("INVALID_ARGUMENT: skill target path is a directory.");

                var existed = leafExists && File.Exists(filePath);
                if (existed && !overwrite)
                    return UserSkillMutationResult.Fail($"CONFLICT: user skill '{normalizedName}' already exists. Pass overwrite=true to update it.");

                if (!existed && ListAll().Count >= MaxUserSkills)
                    return UserSkillMutationResult.Fail($"LIMIT_EXCEEDED: maximum of {MaxUserSkills} user skills reached. Delete an unused skill first.");

                Directory.CreateDirectory(skillDir);
                var tmpPath = Path.Combine(skillDir, "SKILL.md." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.WriteAllText(tmpPath, canonical, Utf8NoBom);
                    File.Move(tmpPath, filePath, overwrite: true);
                }
                catch
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                    throw;
                }

                var updatedUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(filePath), TimeSpan.Zero);
                var saved = new UserSkillRecord
                {
                    Name = normalizedName,
                    SkillUri = BuildSkillUri(normalizedName),
                    Description = cleanDescription,
                    Body = body,
                    RequiredToolsets = toolsets,
                    FilePath = filePath,
                    SizeBytes = byteCount,
                    Sha256 = ComputeSha256Hex(canonical),
                    UpdatedUtc = updatedUtc
                };
                return UserSkillMutationResult.Success(existed ? "updated" : "created", saved);
            }
        }

        internal static UserSkillMutationResult Delete(string nameOrUri)
        {
            if (!Enabled)
                return UserSkillMutationResult.Fail(DisabledError);

            if (string.IsNullOrWhiteSpace(nameOrUri))
                return UserSkillMutationResult.Fail("INVALID_ARGUMENT: skill name is required.");

            var trimmed = nameOrUri.Trim();
            if (IsBuiltInQuery(trimmed))
                return UserSkillMutationResult.Fail($"INVALID_ARGUMENT: built-in skill '{trimmed}' cannot be deleted.");

            var extracted = ExtractNameFromUriOrRaw(trimmed);
            if (!TryValidateName(extracted, out var normalizedName, out var nameError))
                return UserSkillMutationResult.Fail(nameError);

            lock (WriteGate)
            {
                var root = SkillsDirectory;
                var skillDir = ResolveSkillDir(root, normalizedName);
                if (skillDir == null)
                    return UserSkillMutationResult.Fail("INVALID_ARGUMENT: resolved skill path escapes the skills root.");

                var filePath = Path.Combine(skillDir, "SKILL.md");
                if (BakedToolStartupPolicy.HasUnsafeReparsePointOrError(filePath, out var leafExists))
                    return UserSkillMutationResult.Fail(ReparsePointError);
                if (!leafExists || Directory.Exists(filePath) || !File.Exists(filePath))
                    return UserSkillMutationResult.Fail($"NOT_FOUND: user skill '{normalizedName}' does not exist.");

                File.Delete(filePath);
                try
                {
                    if (Directory.Exists(skillDir) && !Directory.EnumerateFileSystemEntries(skillDir).Any())
                        Directory.Delete(skillDir, recursive: false);
                }
                catch { }

                return UserSkillMutationResult.Success("deleted", new UserSkillRecord
                {
                    Name = normalizedName,
                    SkillUri = BuildSkillUri(normalizedName),
                    FilePath = filePath
                });
            }
        }

        internal static string BuildCanonicalMarkdown(string name, string description, string body, string[] requiredToolsets)
        {
            var sb = new StringBuilder();
            sb.Append("---\n");
            sb.Append("name: ").Append(name).Append('\n');
            sb.Append("description: ").Append(JsonConvert.ToString(description)).Append('\n');
            if (requiredToolsets != null && requiredToolsets.Length > 0)
            {
                sb.Append("required_toolsets: ").Append(string.Join(",", requiredToolsets)).Append('\n');
            }
            sb.Append("---\n\n");
            sb.Append(NormalizeLf(body).TrimEnd());
            sb.Append('\n');
            return sb.ToString();
        }

        private static bool TryLoadFromDirectory(string root, string folderName, out UserSkillRecord record)
        {
            record = null;
            var skillDir = ResolveSkillDir(root, folderName);
            if (skillDir == null) return false;

            var filePath = Path.Combine(skillDir, "SKILL.md");
            if (BakedToolStartupPolicy.HasUnsafeReparsePointOrError(filePath, out var leafExists)
                || !leafExists
                || Directory.Exists(filePath)
                || !File.Exists(filePath))
                return false;

            try
            {
                var info = new FileInfo(filePath);
                if (info.Length <= 0 || info.Length > MaxSkillFileBytes)
                    return false;

                var raw = File.ReadAllText(filePath, Encoding.UTF8);
                if (raw.IndexOf('\0') >= 0) return false;

                var normalized = NormalizeLf(raw);
                if (!TryParseSkillFile(normalized, folderName, out var description, out var body, out var toolsets))
                    return false;

                var canonical = BuildCanonicalMarkdown(folderName, description, body, toolsets);
                var bytes = Utf8NoBom.GetByteCount(canonical);
                if (bytes > MaxSkillFileBytes) return false;

                record = new UserSkillRecord
                {
                    Name = folderName,
                    SkillUri = BuildSkillUri(folderName),
                    Description = description,
                    Body = body,
                    RequiredToolsets = toolsets,
                    FilePath = filePath,
                    SizeBytes = bytes,
                    Sha256 = ComputeSha256Hex(canonical),
                    UpdatedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)
                };
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("Skills", $"user_skill_load_skipped name={folderName} reason={ex.GetType().Name}");
                return false;
            }
        }

        private static bool TryParseSkillFile(
            string normalizedLf,
            string expectedName,
            out string description,
            out string body,
            out string[] requiredToolsets)
        {
            description = null;
            body = null;
            requiredToolsets = Array.Empty<string>();

            if (!normalizedLf.StartsWith("---\n", StringComparison.Ordinal))
                return false;

            var closeIndex = normalizedLf.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            var bodyStart = closeIndex + 5;
            if (closeIndex < 0)
            {
                if (normalizedLf.EndsWith("\n---", StringComparison.Ordinal))
                    return false;
                return false;
            }

            var header = normalizedLf.Substring(4, closeIndex - 4);
            var rawBody = normalizedLf.Substring(bodyStart).Trim();
            if (rawBody.Length == 0) return false;

            ReadFrontmatterKeys(header, out var parsedName, out var parsedDesc, out var parsedToolsets);

            if (!string.IsNullOrEmpty(parsedName) && !string.Equals(parsedName, expectedName, StringComparison.OrdinalIgnoreCase))
                return false;

            var cleanDesc = NormalizeSingleLine(parsedDesc);
            if (cleanDesc.Length == 0 || cleanDesc.Length > MaxDescriptionLength)
                return false;

            if (!string.IsNullOrWhiteSpace(parsedToolsets))
            {
                if (!TryParseRequiredToolsets(UnwrapToolsetList(parsedToolsets), out requiredToolsets, out _))
                    return false;
            }

            description = cleanDesc;
            body = rawBody;
            return true;
        }

        // Content pasted from a SKILL.md may start with its own frontmatter. Strip it only when it is one (it sets
        // name, description or required_toolsets); content that merely opens with a Markdown rule (---) stays whole.
        // Settings the call does not carry are refused, never dropped: the name must match, and a declared
        // required_toolsets must equal the required_toolsets argument. The description argument always wins.
        private static bool TryStripPastedFrontmatter(
            string normalizedLf,
            string name,
            string[] toolsets,
            out string body,
            out string error)
        {
            body = normalizedLf;
            error = null;
            if (!normalizedLf.StartsWith("---\n", StringComparison.Ordinal))
                return true;
            var close = normalizedLf.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (close < 0)
                return true;
            if (!ReadFrontmatterKeys(normalizedLf.Substring(4, close - 4), out var declaredName, out _, out var declaredToolsets))
                return true;

            if (!string.IsNullOrEmpty(declaredName) && !string.Equals(declaredName, name, StringComparison.OrdinalIgnoreCase))
            {
                error = "INVALID_ARGUMENT: the name in the content's frontmatter does not match name. Remove the frontmatter or use the same name.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(declaredToolsets)
                && (!TryParseRequiredToolsets(UnwrapToolsetList(declaredToolsets), out var declared, out _)
                    || !declared.SequenceEqual(toolsets, StringComparer.Ordinal)))
            {
                error = "INVALID_ARGUMENT: the content's frontmatter sets required_toolsets. Pass the same value in the required_toolsets argument, or remove it from the content.";
                return false;
            }

            body = normalizedLf.Substring(close + 5);
            return true;
        }

        /// <summary>Reads name, description and required_toolsets from a frontmatter block; true when any of them is present.</summary>
        private static bool ReadFrontmatterKeys(string header, out string name, out string description, out string requiredToolsets)
        {
            name = null;
            description = null;
            requiredToolsets = null;
            var found = false;
            foreach (var rawLine in header.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;

                var key = line.Substring(0, colon).Trim();
                var value = UnquoteYamlScalar(line.Substring(colon + 1).Trim());
                if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
                    name = value;
                else if (string.Equals(key, "description", StringComparison.OrdinalIgnoreCase))
                    description = value;
                else if (string.Equals(key, "required_toolsets", StringComparison.OrdinalIgnoreCase))
                    requiredToolsets = value;
                else
                    continue;
                found = true;
            }
            return found;
        }

        private static string UnwrapToolsetList(string value) =>
            value.Trim().TrimStart('[').TrimEnd(']').Replace("\"", "").Replace("'", "");

        private static string UnquoteYamlScalar(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                try { return JsonConvert.DeserializeObject<string>(value) ?? string.Empty; }
                catch { return value.Substring(1, value.Length - 2); }
            }
            if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
                return value.Substring(1, value.Length - 2).Replace("''", "'");
            return value;
        }

        private static string ResolveSkillDir(string root, string normalizedName)
        {
            var fullRoot = Path.GetFullPath(root);
            var fullChild = Path.GetFullPath(Path.Combine(fullRoot, normalizedName));
            var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
                ? fullRoot
                : fullRoot + Path.DirectorySeparatorChar;
            return fullChild.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)
                ? fullChild
                : null;
        }

        private static string ExtractNameFromUriOrRaw(string raw)
        {
            if (raw.StartsWith("skill://", StringComparison.OrdinalIgnoreCase))
                return ExtractNameFromUri(raw);
            return raw;
        }

        private static string ExtractNameFromUri(string uri)
        {
            const string prefix = "skill://";
            const string suffix = "/SKILL.md";
            if (!uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !uri.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return null;
            var middle = uri.Substring(prefix.Length, uri.Length - prefix.Length - suffix.Length);
            return middle.IndexOf('/') >= 0 ? null : middle;
        }

        private static string NormalizeLf(string text)
            => (text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");

        private static string NormalizeSingleLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            return Regex.Replace(text.Trim(), "\\s+", " ");
        }

        private static string ComputeSha256Hex(string text)
        {
            var bytes = Utf8NoBom.GetBytes(text);
            var hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}
