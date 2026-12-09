using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// .NET Framework shells (Revit 2022-2024): Revit applies no binding redirects for the add-in's
    /// private dependencies, and an add-in's own .config is ignored. System.Memory 4.0.1.2 asks for
    /// System.Runtime.CompilerServices.Unsafe 4.0.4.1 while the add-in ships 6.0.0.0 (causing Roslyn's
    /// first span call to throw TypeInitializationException for PerTypeValues`1), and
    /// Microsoft.Data.Sqlite / SQLitePCLRaw ask for System.Memory 4.0.1.1 while the add-in ships 4.0.1.2.
    /// Revit 2024 ships both 4.0.4.1 and 4.0.1.1 in its install folder, masking the failure there;
    /// Revit 2022 and 2023 do not. When such a bind fails, load the add-in's own copy if it is the
    /// same assembly at the requested version or newer (same approach as dwg-mcp#37 and nwd-mcp).
    /// </summary>
    internal static class PrivateDependencyResolver
    {
        // Roslyn and Microsoft.Data.Sqlite net48 runtime dependency set shipped beside RvtMcp.Plugin.dll.
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System.Buffers", "System.Collections.Immutable", "System.Memory", "System.Numerics.Vectors",
            "System.Reflection.Metadata", "System.Runtime.CompilerServices.Unsafe",
            "System.Text.Encoding.CodePages", "System.Threading.Tasks.Extensions"
        };

        private static readonly object Gate = new object();
        private static string _directory;
        [ThreadStatic] private static bool _resolving;

        internal static void Register(string directory)
        {
            lock (Gate)
            {
                if (_directory != null || string.IsNullOrEmpty(directory)) return;
                _directory = directory;
                AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
            }
        }

        private static Assembly OnResolve(object sender, ResolveEventArgs args)
        {
            if (_resolving) return null;
            _resolving = true;
            try
            {
                var path = FindCopy(_directory, args.Name, AssemblyName.GetAssemblyName);
                return path == null ? null : Assembly.LoadFrom(path);
            }
            finally { _resolving = false; }
        }

        /// <summary>The add-in's copy that can satisfy <paramref name="requestedName"/>, or null.</summary>
        internal static string FindCopy(string directory, string requestedName, Func<string, AssemblyName> readName)
        {
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(requestedName)) return null;
            AssemblyName requested;
            try { requested = new AssemblyName(requestedName); }
            catch (Exception ex) when (ex is ArgumentException || ex is FileLoadException) { return null; }
            if (requested.Name == null || !Names.Contains(requested.Name)) return null;

            var path = Path.Combine(directory, requested.Name + ".dll");
            if (!File.Exists(path)) return null;
            AssemblyName candidate;
            try { candidate = readName(path); }
            catch (Exception ex) when (ex is BadImageFormatException || ex is FileLoadException || ex is IOException) { return null; }

            if (!string.Equals(candidate.Name, requested.Name, StringComparison.OrdinalIgnoreCase)) return null;
            if (!SameToken(requested.GetPublicKeyToken(), candidate.GetPublicKeyToken())) return null;
            if (requested.Version != null && candidate.Version != null && candidate.Version < requested.Version) return null;
            return path;
        }

        // A request without a token accepts any copy; a strong-named request needs the same token.
        private static bool SameToken(byte[] requested, byte[] candidate)
        {
            if (requested == null || requested.Length == 0) return true;
            if (candidate == null || candidate.Length != requested.Length) return false;
            for (var i = 0; i < requested.Length; i++)
                if (requested[i] != candidate[i]) return false;
            return true;
        }
    }
}
