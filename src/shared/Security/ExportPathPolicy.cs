using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Centralized, host-free filesystem path policy for export, workflow, and caller-supplied
    /// file-path handlers. Enforces drive-rooted paths (rejecting literal UNC, extended/device,
    /// wildcard, and ADS paths; mapped project drives remain allowed for exports unless a caller
    /// such as SaveAsPathPolicy or MeshShapeFile enforces stricter rules), blocks symlink/junction
    /// traversal (including dangling links), resolves canonical paths via GetFinalPathNameByHandleW
    /// (expanding subst drives and Windows 8.3 short names) before checking protected
    /// Bimwright/Revit/Windows/MCP-client directories, and enforces expected file extensions.
    /// </summary>
    public static class ExportPathPolicy
    {
        private const uint FileAttributeReparsePoint = 0x00000400;
        private const uint IoReparseTagMountPoint = 0xA0000003;
        private const uint IoReparseTagSymlink = 0xA000000C;
        private const uint IoReparseTagCloud = 0x9000001A;
        private const uint IoReparseTagCloudSubtypeMask = 0x0000F000;
        private const int ErrorFileNotFound = 2;
        private const int ErrorPathNotFound = 3;

        private const uint FileShareRead = 0x00000001;
        private const uint FileShareWrite = 0x00000002;
        private const uint FileShareDelete = 0x00000004;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const uint VolumeNameDos = 0x0;

        private static readonly char[] DisallowedPathChars = { '*', '?', '"', '<', '>', '|' };

        /// <summary>
        /// Validates a caller-supplied destination file path for writing.
        /// Returns null when allowed, or a concise error message when rejected.
        /// </summary>
        public static string ValidateWriteFilePath(
            string path,
            string parameterName,
            IReadOnlyList<string> allowedExtensions,
            bool requireParentExists = true,
            IReadOnlyList<string> allowedExactPaths = null)
            => ValidateWriteFilePath(path, parameterName, allowedExtensions, requireParentExists, DefaultBlockedWriteRoots(), allowedExactPaths);

        internal static string ValidateWriteFilePath(
            string path,
            string parameterName,
            IReadOnlyList<string> allowedExtensions,
            bool requireParentExists,
            IReadOnlyList<string> blockedRoots,
            IReadOnlyList<string> allowedExactPaths = null)
        {
            var baseError = ValidateBasePath(path, parameterName, isFile: true, out var canonical);
            if (baseError != null)
                return baseError;

            var extError = ValidateExtension(canonical, parameterName, allowedExtensions);
            if (extError != null)
                return extError;

            var blockedError = ValidateNotInBlockedRoots(canonical, parameterName, blockedRoots, allowedExactPaths);
            if (blockedError != null)
                return blockedError;

            var parentDir = Path.GetDirectoryName(canonical);
            if (string.IsNullOrEmpty(parentDir))
                return $"{parameterName} must include a parent directory.";

            if (requireParentExists && !Directory.Exists(parentDir))
                return $"{parameterName} parent directory does not exist.";

            if (Directory.Exists(canonical))
                return $"{parameterName} points to an existing directory, not a file.";

            return null;
        }

        /// <summary>
        /// Validates a caller-supplied destination folder path for exporting files.
        /// Returns null when allowed, or a concise error message when rejected.
        /// </summary>
        public static string ValidateWriteFolderPath(
            string folderPath,
            string parameterName,
            bool requireExists = true)
            => ValidateWriteFolderPath(folderPath, parameterName, requireExists, DefaultBlockedWriteRoots());

        internal static string ValidateWriteFolderPath(
            string folderPath,
            string parameterName,
            bool requireExists,
            IReadOnlyList<string> blockedRoots)
        {
            var baseError = ValidateBasePath(folderPath, parameterName, isFile: false, out var canonical);
            if (baseError != null)
                return baseError;

            var blockedError = ValidateNotInBlockedRoots(canonical, parameterName, blockedRoots, allowedExactPaths: null);
            if (blockedError != null)
                return blockedError;

            if (File.Exists(canonical))
                return $"{parameterName} points to an existing file, not a directory.";

            if (requireExists && !Directory.Exists(canonical))
                return $"{parameterName} directory does not exist.";

            return null;
        }

        /// <summary>
        /// Validates a caller-supplied file path for reading (e.g. shared parameters, CSV/JSON
        /// import, DGN seed). Rejects UNC/device/wildcard/ADS paths and symlink/junction traversal,
        /// and enforces expected file extensions.
        /// </summary>
        public static string ValidateReadFilePath(
            string path,
            string parameterName,
            IReadOnlyList<string> allowedExtensions,
            bool requireExists = false)
        {
            var baseError = ValidateBasePath(path, parameterName, isFile: true, out var canonical);
            if (baseError != null)
                return baseError;

            var extError = ValidateExtension(canonical, parameterName, allowedExtensions);
            if (extError != null)
                return extError;

            if (requireExists && !File.Exists(canonical))
                return $"{parameterName} file does not exist.";

            return null;
        }

        /// <summary>
        /// Checks that an already drive-rooted path does not target a blocked sensitive directory
        /// or traverse a symbolic link / directory junction. Used by SaveAsPathPolicy.
        /// </summary>
        public static string ValidateNotBlockedWriteTarget(string path, string parameterName)
            => ValidateNotBlockedWriteTarget(path, parameterName, DefaultBlockedWriteRoots());

        internal static string ValidateNotBlockedWriteTarget(
            string path,
            string parameterName,
            IReadOnlyList<string> blockedRoots)
        {
            var baseError = ValidateBasePath(path, parameterName, isFile: true, out var canonical);
            if (baseError != null)
                return baseError;

            return ValidateNotInBlockedRoots(canonical, parameterName, blockedRoots, allowedExactPaths: null);
        }

        /// <summary>
        /// Checks wildcard/invalid chars, ADS syntax, and symlink/junction traversal for callers
        /// that enforce their own root/allowlist policy (e.g. CaptureOutputPath, MeshShapeFile).
        /// </summary>
        public static string ValidateNoAdsOrReparsePoint(string path, string parameterName)
        {
            var name = string.IsNullOrWhiteSpace(parameterName) ? "path" : parameterName;
            if (string.IsNullOrWhiteSpace(path))
                return $"{name} is required.";
            if (ContainsDisallowedPathChars(path))
                return $"{name} contains invalid path characters.";
            if (path.Length > 2 && path.IndexOf(':', 2) >= 0)
                return $"{name} cannot contain alternate data stream syntax (':').";
            string canonical;
            try { canonical = Path.GetFullPath(path); }
            catch { return $"{name} is not a valid file system path."; }
            return CheckReparsePoints(canonical, name);
        }

        /// <summary>
        /// Returns true only for Windows Cloud Files placeholder tags (IO_REPARSE_TAG_CLOUD..CLOUD_F:
        /// 0x9000001A..0x9000F01A), excluding other 0x9000xxxx tags such as WCI or ProjFS.
        /// </summary>
        internal static bool IsCloudPlaceholderReparseTag(uint tag)
            => (tag & ~IoReparseTagCloudSubtypeMask) == IoReparseTagCloud;

        /// <summary>
        /// Returns canonicalized sensitive directories that export/write tools must never write into.
        /// </summary>
        public static IReadOnlyList<string> DefaultBlockedWriteRoots()
        {
            var roots = new List<string>();
            var localAppData = SafeFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var appData = SafeFolderPath(Environment.SpecialFolder.ApplicationData);
            var commonAppData = SafeFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var userProfile = SafeFolderPath(Environment.SpecialFolder.UserProfile);

            if (!string.IsNullOrEmpty(localAppData))
            {
                AddRoot(roots, Path.Combine(localAppData, "Bimwright"));
                AddRoot(roots, Path.Combine(localAppData, "Claude-Data"));
                AddRoot(roots, Path.Combine(localAppData, "RvtMcp"));
            }

            if (!string.IsNullOrEmpty(appData))
            {
                AddRoot(roots, Path.Combine(appData, "Autodesk", "Revit", "Addins"));
                AddRoot(roots, Path.Combine(appData, "Autodesk", "ApplicationPlugins"));
                AddRoot(roots, Path.Combine(appData, "Claude"));
            }

            if (!string.IsNullOrEmpty(commonAppData))
            {
                AddRoot(roots, Path.Combine(commonAppData, "Autodesk", "Revit", "Addins"));
                AddRoot(roots, Path.Combine(commonAppData, "Autodesk", "ApplicationPlugins"));
            }

            if (!string.IsNullOrEmpty(userProfile))
            {
                AddRoot(roots, Path.Combine(userProfile, ".claude"));
                AddRoot(roots, Path.Combine(userProfile, ".cursor"));
                AddRoot(roots, Path.Combine(userProfile, ".codex"));
                AddRoot(roots, Path.Combine(userProfile, ".gemini"));
                AddRoot(roots, Path.Combine(userProfile, ".ssh"));
            }

            AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.Startup));
            AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.CommonStartup));
            AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.Windows));
            AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.ProgramFiles));
            AddRoot(roots, SafeFolderPath(Environment.SpecialFolder.ProgramFilesX86));

            return roots;
        }

        private static string ValidateBasePath(string path, string parameterName, bool isFile, out string canonical)
        {
            canonical = null;
            var name = string.IsNullOrWhiteSpace(parameterName) ? "path" : parameterName;

            if (string.IsNullOrWhiteSpace(path))
                return $"{name} is required.";

            if (path.IndexOf('\0') >= 0)
                return $"{name} contains invalid path characters.";

            // Reject leading/trailing whitespace so the validated path matches what handlers pass to OS APIs.
            if (char.IsWhiteSpace(path[0]) || char.IsWhiteSpace(path[path.Length - 1]))
                return $"{name} must not have leading or trailing whitespace.";

            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                return $"{name} must be on a local drive; network (UNC) and device paths are not allowed.";

            if (ContainsDisallowedPathChars(path))
                return $"{name} contains invalid path characters.";

            if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
                return $"{name} must be an absolute drive-rooted local path.";

            if (path.Length > 2 && path.IndexOf(':', 2) >= 0)
                return $"{name} cannot contain alternate data stream syntax (':').";

            if (isFile && (path.EndsWith(".", StringComparison.Ordinal)
                || path.EndsWith("\\", StringComparison.Ordinal)
                || path.EndsWith("/", StringComparison.Ordinal)))
            {
                return $"{name} must name a valid file (cannot end with a dot or path separator).";
            }

            try
            {
                canonical = Path.GetFullPath(path);
            }
            catch (Exception)
            {
                return $"{name} is not a valid file system path.";
            }

            if (canonical.Length < 3 || !char.IsLetter(canonical[0]) || canonical[1] != ':' || canonical[2] != '\\')
                return $"{name} must resolve to an absolute local drive path.";

            if (isFile)
            {
                var fileName = Path.GetFileName(canonical);
                if (string.IsNullOrWhiteSpace(fileName) || fileName == "." || fileName == "..")
                    return $"{name} must include a valid file name.";
            }

            var reparseError = CheckReparsePoints(canonical, name);
            if (reparseError != null)
                return reparseError;

            // Resolve subst drives, loopback admin shares, and Windows 8.3 short names on the
            // longest existing ancestor before comparing against protected directories.
            canonical = ResolveCanonicalPathBestEffort(canonical);

            return null;
        }

        private static bool ContainsDisallowedPathChars(string path)
        {
            for (int i = 0; i < path.Length; i++)
            {
                var ch = path[i];
                if (ch < 0x20)
                    return true;
                for (int j = 0; j < DisallowedPathChars.Length; j++)
                {
                    if (ch == DisallowedPathChars[j])
                        return true;
                }
            }
            return false;
        }

        private static string ValidateExtension(string canonical, string parameterName, IReadOnlyList<string> allowedExtensions)
        {
            if (allowedExtensions == null || allowedExtensions.Count == 0)
                return null;

            var name = string.IsNullOrWhiteSpace(parameterName) ? "path" : parameterName;
            var ext = Path.GetExtension(canonical) ?? string.Empty;
            if (string.IsNullOrEmpty(ext))
                return $"{name} must include a valid file extension ({FormatExtensionsForMessage(allowedExtensions)}).";

            for (int i = 0; i < allowedExtensions.Count; i++)
            {
                if (string.Equals(ext, allowedExtensions[i], StringComparison.OrdinalIgnoreCase))
                    return null;
            }

            return $"{name} must have {FormatExtensionsForMessage(allowedExtensions)} extension.";
        }

        /// <summary>
        /// Formats extensions without a leading dot (e.g. "rfa", "json or csv") so BakeRedactor
        /// does not mistake ".rfa"/".rvt" in refusal messages for a Revit file name.
        /// </summary>
        private static string FormatExtensionsForMessage(IReadOnlyList<string> allowedExtensions)
        {
            var labels = new string[allowedExtensions.Count];
            for (int i = 0; i < allowedExtensions.Count; i++)
                labels[i] = (allowedExtensions[i] ?? string.Empty).TrimStart('.');
            return string.Join(" or ", labels);
        }

        private static string ValidateNotInBlockedRoots(
            string canonical,
            string parameterName,
            IReadOnlyList<string> blockedRoots,
            IReadOnlyList<string> allowedExactPaths)
        {
            if (blockedRoots == null || blockedRoots.Count == 0)
                return null;

            var name = string.IsNullOrWhiteSpace(parameterName) ? "path" : parameterName;
            var normalizedTarget = TrimTrailingSeparators(canonical);

            if (allowedExactPaths != null)
            {
                for (int i = 0; i < allowedExactPaths.Count; i++)
                {
                    var allowed = allowedExactPaths[i];
                    if (string.IsNullOrWhiteSpace(allowed))
                        continue;
                    try
                    {
                        var normalizedAllowed = TrimTrailingSeparators(ResolveCanonicalPathBestEffort(Path.GetFullPath(allowed)));
                        if (string.Equals(normalizedTarget, normalizedAllowed, StringComparison.OrdinalIgnoreCase))
                            return null;
                    }
                    catch { }
                }
            }

            for (int i = 0; i < blockedRoots.Count; i++)
            {
                var root = blockedRoots[i];
                if (string.IsNullOrWhiteSpace(root))
                    continue;

                string normalizedRoot;
                try
                {
                    normalizedRoot = TrimTrailingSeparators(ResolveCanonicalPathBestEffort(Path.GetFullPath(root)));
                }
                catch
                {
                    continue;
                }

                if (string.Equals(normalizedTarget, normalizedRoot, StringComparison.OrdinalIgnoreCase)
                    || PathAllowlist.IsUnderRoot(canonical, normalizedRoot))
                {
                    return $"{name} cannot write inside a protected system, Revit add-in, Startup, MCP client, or Bimwright configuration directory.";
                }
            }

            return null;
        }

        private static string TrimTrailingSeparators(string fullPath)
        {
            var root = Path.GetPathRoot(fullPath) ?? string.Empty;
            var trimmed = fullPath.TrimEnd('\\', '/');
            if (trimmed.Length < root.Length)
                return root;
            return trimmed;
        }

        /// <summary>
        /// Walks every segment from <paramref name="canonical"/> up to (excluding) the drive root
        /// using FindFirstFileW directly. Calling FindFirstFileW without File.Exists/Directory.Exists
        /// catches dangling symlinks/junctions and fails closed on access-denied segments.
        /// </summary>
        private static string CheckReparsePoints(string canonical, string name)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return null;

            var driveRoot = TrimTrailingSeparators(Path.GetPathRoot(canonical) ?? string.Empty);
            var current = TrimTrailingSeparators(canonical);

            while (!string.IsNullOrEmpty(current)
                && !string.Equals(current, driveRoot, StringComparison.OrdinalIgnoreCase)
                && current.Length > driveRoot.Length)
            {
                var handle = FindFirstFileW(current, out var data);
                if (handle == InvalidHandleValue)
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != ErrorFileNotFound && err != ErrorPathNotFound)
                        return $"{name} could not be verified because access to a parent directory was denied or failed.";
                }
                else
                {
                    FindClose(handle);
                    if ((data.dwFileAttributes & FileAttributeReparsePoint) != 0)
                    {
                        var tag = data.dwReserved0;
                        if (tag == IoReparseTagSymlink || tag == IoReparseTagMountPoint)
                            return $"{name} cannot target or traverse a symbolic link or directory junction.";

                        if (!IsCloudPlaceholderReparseTag(tag))
                            return $"{name} cannot target or traverse an unsupported reparse point.";
                    }
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = TrimTrailingSeparators(parent);
            }

            return null;
        }

        /// <summary>
        /// Resolves subst drives, Windows 8.3 short names, and loopback admin shares on the
        /// longest existing prefix of <paramref name="fullPath"/> using GetFinalPathNameByHandleW
        /// (with GetLongPathNameW as fallback), then re-appends any non-existing trailing segments.
        /// </summary>
        internal static string ResolveCanonicalPathBestEffort(string fullPath)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || string.IsNullOrWhiteSpace(fullPath))
                return fullPath;

            var driveRoot = TrimTrailingSeparators(Path.GetPathRoot(fullPath) ?? string.Empty);
            var current = TrimTrailingSeparators(fullPath);
            var tail = new Stack<string>();

            while (!string.IsNullOrEmpty(current))
            {
                var resolved = TryGetFinalPathName(current) ?? TryGetLongPathName(current);
                if (resolved != null)
                {
                    var result = resolved;
                    while (tail.Count > 0)
                        result = Path.Combine(result, tail.Pop());
                    return result;
                }

                if (string.Equals(current, driveRoot, StringComparison.OrdinalIgnoreCase) || current.Length <= driveRoot.Length)
                    break;

                tail.Push(Path.GetFileName(current));
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = TrimTrailingSeparators(parent);
            }

            return fullPath;
        }

        /// <summary>
        /// Resolves the canonical final path of an already-opened file handle via
        /// GetFinalPathNameByHandleW and normalizes DOS/loopback-UNC prefixes so callers can
        /// close the TOCTOU window after opening a FileStream. Returns null on non-Windows or
        /// when the handle is invalid or cannot be queried.
        /// </summary>
        public static string TryGetFinalPathName(SafeFileHandle handle)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || handle == null || handle.IsInvalid || handle.IsClosed)
                return null;

            bool addedRef = false;
            try
            {
                handle.DangerousAddRef(ref addedRef);
                return TryGetFinalPathNameFromRawHandle(handle.DangerousGetHandle(), 260);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (addedRef)
                    handle.DangerousRelease();
            }
        }

        private static string TryGetFinalPathName(string existingPath)
        {
            // Ensure drive roots like "X:" have a trailing backslash for CreateFileW.
            var openPath = existingPath.Length == 2 && existingPath[1] == ':' ? existingPath + "\\" : existingPath;
            var handle = CreateFileW(
                openPath,
                0,
                FileShareRead | FileShareWrite | FileShareDelete,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics,
                IntPtr.Zero);

            if (handle == InvalidHandleValue)
                return null;

            try
            {
                return TryGetFinalPathNameFromRawHandle(handle, openPath.Length + 64);
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        private static string TryGetFinalPathNameFromRawHandle(IntPtr handle, int initialCapacity)
        {
            var sb = new StringBuilder(Math.Max(260, initialCapacity));
            var len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, VolumeNameDos);
            if (len == 0)
                return null;

            if (len >= sb.Capacity)
            {
                sb.EnsureCapacity((int)len + 1);
                len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, VolumeNameDos);
                if (len == 0 || len >= sb.Capacity)
                    return null;
            }

            return NormalizeFinalPathPrefix(sb.ToString());
        }

        internal static string NormalizeFinalPathPrefix(string finalPath)
        {
            if (string.IsNullOrEmpty(finalPath))
                return finalPath;

            // Translate loopback administrative shares (e.g. \\?\UNC\localhost\C$\...) back to local C:\...
            // so a drive mapped to \\localhost\C$ cannot bypass protected-directory checks.
            if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                var uncRest = finalPath.Substring(8); // "<host>\<share>\..."
                var firstSlash = uncRest.IndexOf('\\');
                if (firstSlash > 0)
                {
                    var host = uncRest.Substring(0, firstSlash);
                    var afterHost = uncRest.Substring(firstSlash + 1);
                    if ((string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
                        && afterHost.Length >= 2
                        && char.IsLetter(afterHost[0])
                        && afterHost[1] == '$'
                        && (afterHost.Length == 2 || afterHost[2] == '\\'))
                    {
                        var drive = char.ToUpperInvariant(afterHost[0]);
                        var remainder = afterHost.Length > 2 ? afterHost.Substring(2) : "\\";
                        return drive + ":" + remainder;
                    }
                }
                return @"\\" + uncRest;
            }

            if (finalPath.StartsWith(@"\\?\", StringComparison.Ordinal))
                return finalPath.Substring(4);

            return finalPath;
        }

        private static string TryGetLongPathName(string existingPath)
        {
            var sb = new StringBuilder(Math.Max(260, existingPath.Length + 64));
            var len = GetLongPathNameW(existingPath, sb, (uint)sb.Capacity);
            if (len == 0)
                return null;

            if (len >= sb.Capacity)
            {
                sb.EnsureCapacity((int)len + 1);
                len = GetLongPathNameW(existingPath, sb, (uint)sb.Capacity);
                if (len == 0 || len >= sb.Capacity)
                    return null;
            }

            return sb.ToString();
        }

        private static string SafeFolderPath(Environment.SpecialFolder folder)
        {
            try
            {
                var p = Environment.GetFolderPath(folder);
                return string.IsNullOrWhiteSpace(p) ? null : p;
            }
            catch
            {
                return null;
            }
        }

        private static void AddRoot(List<string> roots, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                var full = ResolveCanonicalPathBestEffort(Path.GetFullPath(path));
                for (int i = 0; i < roots.Count; i++)
                {
                    if (string.Equals(roots[i], full, StringComparison.OrdinalIgnoreCase))
                        return;
                }
                roots.Add(full);
            }
            catch { }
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            IntPtr hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathNameW(string lpszShortPath, StringBuilder lpszLongPath, uint cchBuffer);
    }
}
