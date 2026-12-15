using System;
using System.IO;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Resolves the shared parameter file path consistently across create/bind/list/export:
    /// explicit sharedParameterFilePath -> Revit Application.SharedParametersFilename ->
    /// canonical %LOCALAPPDATA%\Bimwright\rvt-mcp\shared-parameters.txt fallback, validating
    /// caller and fallback paths through ExportPathPolicy.
    /// </summary>
    internal static class SharedParameterFilePath
    {
        internal static string DefaultPath() => DefaultPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        internal static string DefaultPath(string localAppDataRoot) =>
            string.IsNullOrWhiteSpace(localAppDataRoot)
                ? string.Empty
                : Path.Combine(localAppDataRoot, "Bimwright", "rvt-mcp", "shared-parameters.txt");

        internal static bool TryResolveForRead(
            string customPath,
            string appSharedParametersFilename,
            out string resolvedPath,
            out bool usedDefaultFallback,
            out string error)
            => TryResolveForRead(customPath, appSharedParametersFilename, DefaultPath(), out resolvedPath, out usedDefaultFallback, out error);

        internal static bool TryResolveForRead(
            string customPath,
            string appSharedParametersFilename,
            string defaultFallbackPath,
            out string resolvedPath,
            out bool usedDefaultFallback,
            out string error)
        {
            resolvedPath = null;
            usedDefaultFallback = false;
            error = null;

            if (!string.IsNullOrWhiteSpace(customPath))
            {
                var pathError = ExportPathPolicy.ValidateReadFilePath(
                    customPath, "sharedParameterFilePath", new[] { ".txt" }, requireExists: false);
                if (pathError != null)
                {
                    error = pathError;
                    return false;
                }
                resolvedPath = customPath;
                return true;
            }

            if (!string.IsNullOrWhiteSpace(appSharedParametersFilename))
            {
                resolvedPath = appSharedParametersFilename;
                return true;
            }

            if (string.IsNullOrWhiteSpace(defaultFallbackPath))
                return true;

            var fallbackError = ExportPathPolicy.ValidateReadFilePath(
                defaultFallbackPath, "sharedParameterFilePath", new[] { ".txt" }, requireExists: false);
            if (fallbackError != null)
            {
                error = fallbackError;
                return false;
            }

            resolvedPath = defaultFallbackPath;
            usedDefaultFallback = true;
            return true;
        }
    }
}
