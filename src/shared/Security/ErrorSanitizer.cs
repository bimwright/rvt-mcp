using System;
using System.Text.RegularExpressions;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// S5 path-leak mask (aspect #5 §S5): strip absolute paths from error strings
    /// before they reach the MCP response, JSONL log, or session-log UI.
    /// L2 mask = keep filename + line number for debuggability; drop workspace / user-home / UNC prefixes,
    /// including directory and file segments that contain spaces (BW-REDACT-001 FC-RED-01).
    /// </summary>
    public static class ErrorSanitizer
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private const string PathFileName =
            @"(?:(?:[^\s\\/""'<>|?*:;,()\[\]{}.`]+ +){1,8}[^\s\\/""'<>|?*:;,()\[\]{}`]*\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9_])|[^\s\\/""'<>|?*:;,()\[\]{}`]+)";

        private const string BackslashDirSeg =
            @"(?:[^:\\/\r\n""'<>|?*;\[\]{}`]*[^:\\/\r\n""'<>|?*;\[\]{}`\s]\\(?!\\))";

        private const string ForwardSlashDirSeg =
            @"(?:[^:/\\\r\n""'<>|?*;\[\]{}`]*[^:/\\\r\n""'<>|?*;\[\]{}`\s]/(?!/))";

        // 0. Single- and double-quoted Windows/UNC paths (may contain spaces and apostrophes in folder names)
        private static readonly Regex SingleQuotedPath = new Regex(
            @"'(?:[A-Za-z]:\\|\\\\[^\\/:*?""<>|\r\n]+\\)(?:[^\\/:*?""<>|\r\n]+\\)*([^\\/:*?""<>|\r\n']+)'(?=[\s.,;:)\]]|$)",
            RegexOptions.Compiled,
            RegexTimeout);

        private static readonly Regex DoubleQuotedPath = new Regex(
            @"""(?:[A-Za-z]:\\|\\\\[^\\/:*?""<>|\r\n]+\\)(?:[^\\/:*?""<>|\r\n]+\\)*([^\\/:*?""<>|\r\n""]+)""",
            RegexOptions.Compiled,
            RegexTimeout);

        // 1. UNC paths: \\server\Shared Folder\Client\file.ext → keep final filename only
        private static readonly Regex Unc = new Regex(
            @"(?<!\\)\\\\[^\\/:*?""<>|\r\n\s]+\\(?:" + BackslashDirSeg + @"*(" + PathFileName + @")|(" + PathFileName + @"))",
            RegexOptions.Compiled,
            RegexTimeout);

        // 2. Windows absolute backslash paths: D:\Client Acme\Tower East.rvt → keep final filename only
        private static readonly Regex WindowsAbsolute = new Regex(
            @"(?<![A-Za-z0-9_])[A-Za-z]:\\(?:" + BackslashDirSeg + @"*(" + PathFileName + @")|(" + PathFileName + @"))",
            RegexOptions.Compiled,
            RegexTimeout);

        // 3. Windows forward-slash paths: D:/Client Acme/Tower East.rvt → keep final filename only
        private static readonly Regex WindowsForwardSlash = new Regex(
            @"(?<![A-Za-z0-9_])[A-Za-z]:/(?:" + ForwardSlashDirSeg + @"*(" + PathFileName + @")|(" + PathFileName + @"))",
            RegexOptions.Compiled,
            RegexTimeout);

        // 4. Unix paths (safety): /home/..., /Users/... → keep last filename only
        private static readonly Regex UnixHome = new Regex(
            @"/(?:home|Users)/[^/\s""']+/(?:[^/\s""']+/)*([^/\s""']+)",
            RegexOptions.Compiled,
            RegexTimeout);

        public static string Sanitize(string error)
        {
            if (string.IsNullOrEmpty(error)) return error;

            error = SingleQuotedPath.Replace(error, "'$1'");
            error = DoubleQuotedPath.Replace(error, "\"$1\"");
            // UNC must run before WindowsAbsolute so the leading `\\server\` isn't mis-matched.
            error = Unc.Replace(error, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            error = WindowsAbsolute.Replace(error, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            error = WindowsForwardSlash.Replace(error, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            error = UnixHome.Replace(error, "$1");
            return error;
        }
    }
}
