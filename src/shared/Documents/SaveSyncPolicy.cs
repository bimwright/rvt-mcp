using System;

namespace RvtMcp.Plugin.Documents
{
    /// <summary>
    /// Rules for revit_save_sync that need no Revit types: which argument belongs to which action,
    /// which document may synchronize with central, and what the sync comment is.
    /// Messages never quote a path, because error text is redacted before it reaches the client.
    /// </summary>
    public static class SaveSyncPolicy
    {
        public const string Save = "save";
        public const string SaveAs = "save_as";
        public const string Sync = "sync";

        public const string DefaultComment = "sync with agents";
        public const int MaxCommentLength = 1000;

        public const string CentralOpenDirectly =
            "CENTRAL_OPEN_DIRECTLY: This is the central model itself, opened directly. Working in it is not recommended: " +
            "it is the main project file the whole team depends on, and a mistake here affects everyone. " +
            "Nothing was saved or synchronized. Open it with revit_open_model, which creates a local copy, then save and sync from that copy.";

        public const string SyncNotWorkshared =
            "SYNC_NOT_WORKSHARED: This document has no central model, so there is nothing to synchronize. Use action=save instead.";

        public const string WorksharedUpgrade =
            "WORKSHARED_UPGRADE_NEEDS_USER: The local copy was saved in an older Revit version. Synchronizing would upgrade the model " +
            "for everyone who works on it, so nothing was synchronized. Ask the user to handle the upgrade in Revit.";

        public const string CentralLocked =
            "CENTRAL_LOCKED: Another user is using the central model right now, so the sync gave up instead of waiting.";

        public const string CentralUnreachable =
            "CENTRAL_UNREACHABLE: The central model file cannot be reached. The network or drive may be offline, or the central " +
            "is on Revit Server, which is not supported.";

        public const string CentralAccessDenied =
            "CENTRAL_ACCESS_DENIED: Access to the central model was denied.";

        public static string SyncRefused(string revitMessage) =>
            "SYNC_REFUSED: Revit did not synchronize: " + (revitMessage ?? "").Trim();

        /// <summary>
        /// The error of a sync that had started: it may already have saved the local file or loaded other
        /// users' changes, so the caller must look before trying again.
        /// </summary>
        public static string AfterStart(string error) =>
            error + " The local file may already have been saved or updated from central. Call revit_get_document_state and tell the user before trying again.";

        /// <summary>Null when the arguments fit the action. An argument of another action is refused, never ignored.</summary>
        public static string CheckArguments(string action, string saveAsPath, string comment,
            bool relinquishUserWorksets, bool allowFormatUpgrade)
        {
            if (action != Save && action != SaveAs && action != Sync)
                return "INVALID_ARGUMENT: action must be save, save_as or sync.";
            if (action == SaveAs && string.IsNullOrWhiteSpace(saveAsPath))
                return "INVALID_ARGUMENT: action=save_as needs save_as_path, a new full local path the user gave.";
            if (action != SaveAs && !string.IsNullOrWhiteSpace(saveAsPath))
                return "INVALID_ARGUMENT: save_as_path is only for action=save_as.";
            if (action != Sync && !string.IsNullOrWhiteSpace(comment))
                return "INVALID_ARGUMENT: comment is only for action=sync.";
            if (action != Sync && relinquishUserWorksets)
                return "INVALID_ARGUMENT: relinquish_user_worksets is only for action=sync.";
            if (action != Save && allowFormatUpgrade)
                return "INVALID_ARGUMENT: allow_format_upgrade is only for action=save.";
            if (SyncComment(comment).Length > MaxCommentLength)
                return "INVALID_ARGUMENT: comment is longer than " + MaxCommentLength + " characters.";
            return null;
        }

        public static string SyncComment(string comment) =>
            string.IsNullOrWhiteSpace(comment) ? DefaultComment : comment.Trim();

        /// <summary>Null only for a local copy of a central model.</summary>
        public static string CheckSyncMode(string mode)
        {
            switch (mode)
            {
                case null: return "WORKSHARED_CENTRAL_UNKNOWN";
                case "workshared_local": return null;
                case "workshared_central": return CentralOpenDirectly;
                case "cloud": return "CLOUD_MODEL_UNSUPPORTED";
                case "local_file":
                case "family":
                case "unsaved":
                case "template": return SyncNotWorkshared;
                default: throw new ArgumentException("Unknown document mode.", nameof(mode));
            }
        }

        /// <summary>
        /// File checks before a sync. There is no "no_changes" result: a local copy that is saved can still
        /// hold changes that never reached central.
        /// </summary>
        public static string CheckSyncFiles(bool fileExists, bool isReadOnly, string versionStatus, bool? upgradeOnSave, bool centralExists)
        {
            if (!fileExists) return "FILE_MISSING_ON_DISK";
            if (isReadOnly) return "FILE_READ_ONLY";
            if (versionStatus == "changed_on_disk") return "FILE_CHANGED_ON_DISK";
            if (!upgradeOnSave.HasValue) return "FILE_FORMAT_UNKNOWN";
            if (upgradeOnSave.Value) return WorksharedUpgrade;
            if (!centralExists) return CentralUnreachable;
            return null;
        }

        /// <summary>
        /// Note returned by action=save / save_as. A workshared local copy only claims "not synchronized to central"
        /// when a save actually wrote local changes, or when no_changes still has unsynced local saves on disk.
        /// </summary>
        public static string SaveNote(string mode, bool saved, bool? allLocalChangesInCentral, string previousPath)
        {
            if (previousPath != null)
                return "The document is now the new file. The previous file keeps its last saved state; changes made after that are only in the new file.";
            if (mode != "workshared_local")
                return null;
            if (saved)
                return "Saved locally; changes have not been synchronized to central.";
            if (allLocalChangesInCentral == true)
                return "No unsaved changes; local copy is already synchronized with central.";
            if (allLocalChangesInCentral == false)
                return "No unsaved changes in memory; earlier local saves have not been synchronized to central.";
            return null;
        }
    }
}
