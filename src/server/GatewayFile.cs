#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;

namespace RvtMcp.Server
{
    /// <summary>
    /// Tells when this process runs from a program file that has since been replaced (issue #160).
    /// The released gateway is a single-file exe that reads some libraries from its own file on first
    /// use. An update swaps that file while MCP clients keep the old process alive; loading a library
    /// then fails with an empty 80070002, which looks like Revit not answering.
    /// </summary>
    internal sealed class GatewayFile
    {
        internal const string Code = "GATEWAY_RESTART_REQUIRED";

        internal const string NextStep =
            "rvt-mcp was updated while this server was running, so this older server process can no longer load all of its own files. " +
            "Retrying will not help. Restart the MCP client: quit it completely (also from the system tray), " +
            "end any rvt-mcp.exe that is still running, then start the client again. Revit can stay open. Agents: tell the user.";

        internal const string Message = Code + ": " + NextStep;

        private static GatewayFile? _current;

        /// <summary>Test seam: when set, replaces the real result. null restores it.</summary>
        internal static bool? OverrideForTests;

        /// <summary>Remembers the file this process started from. Call once at startup.</summary>
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000",
            Justification = "An empty Assembly.Location is how a single-file program is recognized.")]
        internal static void Remember(string? startupSha256)
        {
            // Other builds load their libraries from separate files, not from the exe.
            if (typeof(GatewayFile).Assembly.Location.Length == 0 && Environment.ProcessPath is { } path)
                _current = new GatewayFile(path, startupSha256);
        }

        internal static bool Replaced => OverrideForTests ?? _current?.IsReplaced() ?? false;

        /// <summary>The message of <paramref name="ex"/>; a library this process can no longer load has none of its own.</summary>
        internal static string Describe(Exception ex) =>
            ex is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException or TypeInitializationException
                && Replaced
                ? Message : ex.Message;

        private readonly string _path;
        private readonly string? _sha256;
        private readonly long _length;
        private readonly DateTime _writtenUtc;

        internal GatewayFile(string path, string? startupSha256)
        {
            _path = path;
            _sha256 = startupSha256;
            var file = new FileInfo(path);
            _length = file.Exists ? file.Length : -1;
            _writtenUtc = file.Exists ? file.LastWriteTimeUtc : default;
        }

        /// <summary>The same build put back is not a replacement: every library still loads.</summary>
        internal bool IsReplaced()
        {
            if (_length < 0) return false;
            try
            {
                var file = new FileInfo(_path);
                if (!file.Exists || file.Length != _length) return true;
                if (file.LastWriteTimeUtc == _writtenUtc || _sha256 == null) return false;
                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sha = SHA256.Create();
                return !string.Equals(Convert.ToHexString(sha.ComputeHash(stream)), _sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }
    }
}
