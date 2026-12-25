using System;
using RvtMcp.Plugin.Handlers;

namespace RvtMcp.Plugin.Documents
{
    /// <summary>
    /// Rules for revit_save_sync(action=save_as): a project or family saved to a new file. No Revit
    /// types, so they are unit-tested without Revit. Path rules from PR #29.
    /// </summary>
    public static class SaveAsPathPolicy
    {
        public const string SaveAsNotAllowed =
            "SAVE_AS_NOT_ALLOWED: action=save_as is not available for a workshared model, including one detached from central: " +
            "it would create another local copy or a new central. Save or sync the local copy instead, or ask the user to use Save As in Revit.";

        /// <summary>
        /// Null when the document may continue as a new file. A model detached with its worksets kept has
        /// no path, so its mode is "unsaved"; <paramref name="isWorkshared"/> tells it apart.
        /// </summary>
        public static string CheckMode(string mode, bool isWorkshared)
        {
            switch (mode)
            {
                case null: return "WORKSHARED_CENTRAL_UNKNOWN";
                case "cloud": return "CLOUD_MODEL_UNSUPPORTED";
                case "workshared_central": return SaveSyncPolicy.CentralOpenDirectly;
                case "workshared_local": return SaveAsNotAllowed;
                case "local_file":
                case "family":
                case "unsaved":
                case "template": return isWorkshared ? SaveAsNotAllowed : null;
                default: throw new ArgumentException("Unknown document mode.", nameof(mode));
            }
        }

        /// <summary>
        /// Null when <paramref name="target"/> is an absolute path on a local drive with the extension of
        /// the document (.rfa for a family, .rvt otherwise); otherwise the reason it is refused. Network paths are refused, including a mapped drive letter. Reasons
        /// never quote the path, because error text is redacted before it reaches the client.
        /// </summary>
        public static string CheckPath(string target, bool isFamily)
        {
            if (string.IsNullOrWhiteSpace(target))
                return "save_as_path is empty.";
            if (target.StartsWith(@"\\", StringComparison.Ordinal) || target.StartsWith("//", StringComparison.Ordinal))
                return "save_as_path must be on a local drive; network (UNC) paths are not written.";
            // Path.IsPathRooted also accepts "\file.rvt" and "C:file.rvt", which resolve against the
            // Revit process's current drive or folder.
            if (target.Length < 3 || !char.IsLetter(target[0]) || target[1] != ':' || (target[2] != '\\' && target[2] != '/'))
                return "save_as_path must be a full local path that starts with a drive letter.";
            if (isFamily && !target.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                return "save_as_path must name a Revit family file (rfa extension), because the active document is a family.";
            if (!isFamily && !target.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase))
                return "save_as_path must name a Revit project file (rvt extension).";
            if (OpenModelLocalPolicy.NormalizePath(target).StartsWith(@"\\", StringComparison.Ordinal))
                return "save_as_path is on a mapped network drive; network paths are not written.";
            var writeTargetError = ExportPathPolicy.ValidateNotBlockedWriteTarget(target, "save_as_path");
            if (writeTargetError != null)
                return writeTargetError;
            return null;
        }
    }
}
