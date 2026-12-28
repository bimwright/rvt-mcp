using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtMcp.Plugin.Documents;
using RvtMcp.Plugin.Failures;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Synchronize with Central for revit_save_sync(action=sync). The user's one-time permission is enforced
    /// by the native-action guard (FailureNativeEvents), not here.
    /// </summary>
    internal static class CentralSynchronizer
    {
        // Without a callback Revit waits for a locked central forever, on its UI thread.
        private sealed class GiveUpWhenLocked : ICentralLockedCallback
        {
            public bool ShouldWaitForLockAvailability() => false;
        }

        internal static CommandResult Synchronize(UIApplication app, Document doc, string comment, bool relinquishUserWorksets)
        {
            if (doc == null) return CommandResult.Fail("NO_ACTIVE_DOCUMENT");
            var context = DocumentLifecycleSupport.Capture(doc);
            var error = context.ModeError ?? SaveSyncPolicy.CheckSyncMode(context.Mode);
            if (error != null) return CommandResult.Fail(error);

            var exists = File.Exists(context.Path);
            var isReadOnly = exists && (File.GetAttributes(context.Path) & FileAttributes.ReadOnly) != 0;
            var versions = exists ? DocumentLifecycleSupport.ReadVersions(doc, context.Path, DocumentLifecycleSupport.HostYear(app)) : null;
            error = SaveSyncPolicy.CheckSyncFiles(exists, isReadOnly, versions?.Status, versions?.UpgradeOnSave, File.Exists(context.CentralPath));
            if (error != null) return CommandResult.Fail(error);

            // Left unset, Revit relinquishes everything, including worksets the user checked out on purpose.
            using (var relinquish = new RelinquishOptions(true) { UserWorksets = relinquishUserWorksets })
            using (var transact = new TransactWithCentralOptions())
            using (var options = new SynchronizeWithCentralOptions
                { Comment = comment, Compact = false, SaveLocalBefore = true, SaveLocalAfter = true })
            {
                transact.SetLockCallback(new GiveUpWhenLocked());
                options.SetRelinquishOptions(relinquish);
                var permit = FailureControl.Active?.SyncPermit;
                permit?.BeginSync();
                try { doc.SynchronizeWithCentral(transact, options); }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    // When the guard denied the sync, the operation keeps REVIT_OPERATION_REQUIRES_USER.
                    error = SaveSyncPolicy.AfterStart(Explain(ex));
                    FailureControl.ExplainNativeFailure(error);
                    return CommandResult.Fail(error);
                }
                finally { permit?.EndSync(); }
            }
            // Native pre-events may cancel even if the API returns normally.
            FailureControl.ThrowIfStopped();

            var warnings = new List<string>();
            if (!string.IsNullOrEmpty(FailureControl.ActiveSyncApprovalWarning))
                warnings.Add(FailureControl.ActiveSyncApprovalWarning);
            bool? inCentral = null;
            try { using (var header = BasicFileInfo.Extract(context.Path)) inCentral = header.AllLocalChangesSavedToCentral; }
            catch { warnings.Add("SYNC_STATE_UNAVAILABLE"); }
            int? numberOfSaves = null;
            try { numberOfSaves = Document.GetDocumentVersion(doc).NumberOfSaves; }
            catch { warnings.Add("SAVED_VERSION_UNAVAILABLE"); }

            return CommandResult.Ok(new
            {
                action = SaveSyncPolicy.Sync,
                synced = true,
                approval_source = FailureControl.ActiveSyncApprovalSource,
                mode = context.Mode,
                path = context.Path,
                central_path = context.CentralPath,
                comment,
                // Requested, not confirmed: the API does not report what was relinquished.
                relinquish_requested = new
                {
                    borrowed_elements = true,
                    view_worksets = true,
                    family_worksets = true,
                    standard_worksets = true,
                    user_worksets = relinquishUserWorksets
                },
                all_local_changes_in_central = inCentral,
                number_of_saves = numberOfSaves,
                warnings
            });
        }

        // The first three derive from CentralModelException, so they come before it.
        private static string Explain(Exception ex)
        {
            if (ex is Autodesk.Revit.Exceptions.CentralModelContentionException) return SaveSyncPolicy.CentralLocked;
            if (ex is Autodesk.Revit.Exceptions.CentralFileCommunicationException) return SaveSyncPolicy.CentralUnreachable;
            if (ex is Autodesk.Revit.Exceptions.CentralModelAccessDeniedException) return SaveSyncPolicy.CentralAccessDenied;
            return SaveSyncPolicy.SyncRefused(ex.Message);
        }
    }
}
