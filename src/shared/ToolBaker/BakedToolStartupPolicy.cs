using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace RvtMcp.Plugin.ToolBaker
{
    /// <summary>
    /// Host-free startup policy and name/path confinement rules for ToolBaker.
    /// Shared by RvtMcp.Server (legacy importer startup gate) and all plugin shells
    /// (OnStartup compilation/loading gate and BakedToolRegistry source lookup).
    /// </summary>
    public static class BakedToolStartupPolicy
    {
        private const uint FileAttributeReparsePoint = 0x00000400;
        private const uint IoReparseTagCloud = 0x9000001A;
        private const uint IoReparseTagCloudSubtypeMask = 0x0000F000;
        private const int ErrorFileNotFound = 2;
        private const int ErrorPathNotFound = 3;

        // \A and \z match strictly start/end of string (unlike $, which in .NET also matches before trailing \n).
        private static readonly Regex ToolNamePattern = new Regex(
            @"\A[a-z][a-z0-9_]{2,63}\z",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            TimeSpan.FromMilliseconds(100));

        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "con", "prn", "aux", "nul",
            "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
            "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
        };

        /// <summary>
        /// True only when the Revit plugin may load/compile baked tools at startup.
        /// Disabled whenever ToolBaker is off, read-only mode is active, or config is corrupt.
        /// </summary>
        public static bool ShouldLoadAtPluginStartup(RvtMcpConfig config)
        {
            return config != null
                && !config.IsConfigCorrupt
                && !config.ReadOnlyOrDefault
                && config.EnableToolbakerOrDefault;
        }

        /// <summary>
        /// True only when the MCP server may import legacy baked/registry.json into bake.db
        /// at startup. Disabled whenever ToolBaker is off, read-only mode is active, or config is corrupt.
        /// </summary>
        public static bool ShouldImportLegacyAtServerStartup(RvtMcpConfig config)
        {
            return config != null
                && !config.IsConfigCorrupt
                && !config.ReadOnlyOrDefault
                && config.EnableToolbakerOrDefault;
        }

        /// <summary>
        /// Validates that a baked tool name is strict lowercase snake_case (3-64 chars, starting
        /// with a letter) and not a Windows reserved DOS device name.
        /// </summary>
        public static bool IsValidToolName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            if (!ToolNamePattern.IsMatch(name))
                return false;
            if (ReservedDeviceNames.Contains(name))
                return false;
            return true;
        }

        /// <summary>
        /// Safely resolves <c>&lt;bakedDir&gt;\registry.json</c> with ancestor and leaf
        /// reparse-point / access verification. Returns false with <c>missing-registry</c>
        /// when absent, or <c>unsafe-registry-path</c> when a symlink/junction/access error is detected.
        /// </summary>
        public static bool TryResolveLegacyRegistryPath(
            string bakedDir,
            out string fullPath,
            out string reason)
        {
            fullPath = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(bakedDir))
            {
                reason = "missing-baked-dir";
                return false;
            }

            string canonicalDir;
            string candidate;
            try
            {
                canonicalDir = NormalizeDir(Path.GetFullPath(bakedDir));
                candidate = Path.GetFullPath(Path.Combine(canonicalDir, "registry.json"));
            }
            catch
            {
                reason = "unsafe-registry-path";
                return false;
            }

            if (HasUnsafeReparsePointOrError(candidate, out var exists))
            {
                reason = "unsafe-registry-path";
                return false;
            }

            if (!exists)
            {
                reason = "missing-registry";
                return false;
            }

            fullPath = candidate;
            return true;
        }

        /// <summary>
        /// Safely resolves <c>&lt;bakedDir&gt;\&lt;toolName&gt;.cs</c> with strict tool-name validation,
        /// canonical directory confinement, and ancestor + leaf symlink/reparse-point rejection.
        /// </summary>
        public static bool TryResolveLegacySourcePath(
            string bakedDir,
            string toolName,
            out string fullPath,
            out string reason)
        {
            fullPath = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(toolName))
            {
                reason = "missing-name";
                return false;
            }

            if (!IsValidToolName(toolName))
            {
                reason = "invalid-name";
                return false;
            }

            if (string.IsNullOrWhiteSpace(bakedDir))
            {
                reason = "missing-baked-dir";
                return false;
            }

            string canonicalDir;
            string candidate;
            try
            {
                canonicalDir = NormalizeDir(Path.GetFullPath(bakedDir));
                candidate = Path.GetFullPath(Path.Combine(canonicalDir, toolName + ".cs"));
            }
            catch
            {
                reason = "unsafe-source-path";
                return false;
            }

            var candidateParent = NormalizeDir(Path.GetDirectoryName(candidate) ?? string.Empty);
            var expectedPrefix = canonicalDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? canonicalDir
                : canonicalDir + Path.DirectorySeparatorChar;
            if (!string.Equals(candidateParent, canonicalDir, StringComparison.OrdinalIgnoreCase)
                || !candidate.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                reason = "unsafe-source-path";
                return false;
            }

            if (HasUnsafeReparsePointOrError(candidate, out var exists))
            {
                reason = "unsafe-source-path";
                return false;
            }

            if (!exists || Directory.Exists(candidate))
            {
                reason = "missing-source";
                return false;
            }

            fullPath = candidate;
            return true;
        }

        private static string NormalizeDir(string fullPath)
        {
            var root = Path.GetPathRoot(fullPath) ?? string.Empty;
            var trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }

        /// <summary>
        /// Walks <paramref name="canonical"/> and every ancestor up to (excluding) the drive root
        /// using FindFirstFileW directly. Catches symlinks, junctions, dangling links, and fails
        /// closed on access-denied segments. Sets <paramref name="leafExists"/> when the leaf exists.
        /// </summary>
        internal static bool HasUnsafeReparsePointOrError(string canonical, out bool leafExists)
        {
            leafExists = false;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                leafExists = File.Exists(canonical);
                return false;
            }

            var driveRoot = NormalizeDir(Path.GetPathRoot(canonical) ?? string.Empty);
            var current = NormalizeDir(canonical);
            var isLeaf = true;

            while (!string.IsNullOrEmpty(current)
                && !string.Equals(current, driveRoot, StringComparison.OrdinalIgnoreCase)
                && current.Length > driveRoot.Length)
            {
                var handle = FindFirstFileW(current, out var data);
                if (handle == InvalidHandleValue)
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != ErrorFileNotFound && err != ErrorPathNotFound)
                        return true; // Fail-closed on access denied or unexpected Win32 error.
                }
                else
                {
                    FindClose(handle);
                    if (isLeaf)
                        leafExists = true;
                    if ((data.dwFileAttributes & FileAttributeReparsePoint) != 0)
                    {
                        var tag = data.dwReserved0;
                        if ((tag & ~IoReparseTagCloudSubtypeMask) != IoReparseTagCloud)
                            return true;
                    }
                }

                isLeaf = false;
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = NormalizeDir(parent);
            }

            return false;
        }

        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATAW lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr hFindFile);
    }
}
