using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtMcp.Plugin.Documents;
using RvtMcp.Plugin.Failures;

namespace RvtMcp.Plugin.Handlers
{
    internal static class DocumentLifecycleSupport
    {
        internal sealed class Context
        {
            internal Document Document;
            internal string Path;
            internal string Mode;
            internal string CentralPath;
            internal string ModeError;
        }

        internal sealed class Versions
        {
            internal int MemorySaves;
            internal Guid MemoryGuid;
            internal int DiskSaves;
            internal Guid DiskGuid;
            internal string Status;
            internal string SavedInVersion;
            internal bool? UpgradeOnSave;
            internal bool? AllLocalChangesInCentral;
        }

        internal sealed class Preparation
        {
            internal Context Context;
            internal Versions Versions;
            internal string Error;
        }

        internal sealed class SaveOutcome
        {
            internal bool Saved;
            internal string Reason;
            internal string Path;
            internal string Mode;
            internal int? NumberOfSaves;
            internal int? BackupCount;
            internal int? MinBackupsEnsured;
            internal string EnsuredBy;
            internal bool RaisedNow;
            internal bool SavedAs;
            internal string SourceMode;
            internal string PreviousPath;
            internal bool? AllLocalChangesInCentral;
            internal List<string> Warnings = new List<string>();

            internal object ToDto() => new
            {
                action = SavedAs ? SaveSyncPolicy.SaveAs : SaveSyncPolicy.Save,
                saved = Saved,
                reason = Reason,
                path = Path,
                mode = Mode,
                saved_as = SavedAs,
                source_mode = SourceMode,
                previous_path = PreviousPath,
                number_of_saves = NumberOfSaves,
                backups = new { count_on_disk = BackupCount, min_backups_ensured = MinBackupsEnsured, ensured_by = EnsuredBy, raised_now = RaisedNow },
                warnings = Warnings,
                note = SaveSyncPolicy.SaveNote(Mode, Saved, AllLocalChangesInCentral, PreviousPath)
            };
        }

        internal static int HostYear(UIApplication app) => int.Parse(app.Application.VersionNumber, CultureInfo.InvariantCulture);

        internal static Context Capture(Document doc)
        {
            var result = new Context { Document = doc, Path = doc.PathName };
            var cloud = doc.IsModelInCloud;
            if (!cloud && doc.IsWorkshared && !string.IsNullOrWhiteSpace(result.Path))
            {
                try
                {
                    var central = doc.GetWorksharingCentralModelPath();
                    if (central != null && !central.Empty)
                        result.CentralPath = ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                }
                catch { result.CentralPath = null; }
            }
            try
            {
                result.Mode = DocumentModeClassifier.Classify(cloud, doc.IsFamilyDocument, doc.IsWorkshared, result.Path, result.CentralPath);
            }
            catch (ArgumentException) when (doc.IsWorkshared && string.IsNullOrWhiteSpace(result.CentralPath))
            {
                result.ModeError = "WORKSHARED_CENTRAL_UNKNOWN";
            }
            return result;
        }

        internal static Versions ReadVersions(Document doc, string path, int hostYear)
        {
            var memory = Document.GetDocumentVersion(doc);
            using (var header = BasicFileInfo.Extract(path))
            {
                var disk = header.GetDocumentVersion();
                var format = header.Format;
                bool? inCentral = null;
                if (doc.IsWorkshared)
                {
                    try { inCentral = header.AllLocalChangesSavedToCentral; }
                    catch { inCentral = null; }
                }
                return new Versions
                {
                    MemorySaves = memory.NumberOfSaves,
                    MemoryGuid = memory.VersionGUID,
                    DiskSaves = disk.NumberOfSaves,
                    DiskGuid = disk.VersionGUID,
                    Status = FileVersionStatus.Compare(memory.NumberOfSaves, memory.VersionGUID, disk.NumberOfSaves, disk.VersionGUID),
                    SavedInVersion = format,
                    UpgradeOnSave = DocumentFormatPolicy.RequiresUpgrade(format, hostYear),
                    AllLocalChangesInCentral = inCentral
                };
            }
        }

        internal static Preparation Prepare(UIApplication app, Document doc, bool allowUpgrade, bool checkpoint)
        {
            if (doc == null) return new Preparation { Error = "NO_ACTIVE_DOCUMENT" };
            var context = Capture(doc);
            var modeError = DocumentSavePolicy.Check(context.Mode, true, "in_sync", true, false, true, false, checkpoint);
            if (modeError != null) return new Preparation { Context = context, Error = modeError };
            if (!File.Exists(context.Path)) return new Preparation { Context = context, Error = "FILE_MISSING_ON_DISK" };

            var versions = ReadVersions(doc, context.Path, HostYear(app));
            var modified = doc.IsModified;
            if (modified && versions.Status != "changed_on_disk" && !versions.UpgradeOnSave.HasValue)
                return new Preparation { Context = context, Versions = versions, Error = "FILE_FORMAT_UNKNOWN" };
            var upgrade = versions.UpgradeOnSave.GetValueOrDefault();
            var readOnly = modified && versions.Status != "changed_on_disk"
                && (!upgrade || allowUpgrade)
                && (File.GetAttributes(context.Path) & FileAttributes.ReadOnly) != 0;
            var error = DocumentSavePolicy.Check(context.Mode, true, versions.Status, modified,
                upgrade, allowUpgrade, readOnly, checkpoint);
            return new Preparation { Context = context, Versions = versions, Error = error };
        }

        internal static SaveOutcome Save(UIApplication app, Preparation prep)
        {
            var context = prep.Context;
            var result = new SaveOutcome
            {
                Path = context.Path,
                Mode = context.Mode,
                NumberOfSaves = prep.Versions.MemorySaves,
                AllLocalChangesInCentral = prep.Versions.AllLocalChangesInCentral
            };
            if (prep.Error == "no_changes")
            {
                result.Reason = "no_changes";
                if (context.Mode == "local_file" || context.Mode == "family")
                {
                    try { result.BackupCount = BackupFileCounter.Count(context.Path); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        result.Warnings.Add("BACKUP_COUNT_UNAVAILABLE");
                    }
                    var known = new BackupLimitRegistry().Get(context.Path);
                    if (known != null) { result.MinBackupsEnsured = known.MinBackups; result.EnsuredBy = known.EnsuredBy; }
                }
                return result;
            }
            if (prep.Error != null) throw new InvalidOperationException(prep.Error);

            BackupSaveDecision decision = null;
            BackupLimitRegistry registry = null;
            if (context.Mode == "local_file" || context.Mode == "family")
            {
                registry = new BackupLimitRegistry();
                decision = registry.Decide(context.Path, () => BackupFileCounter.Count(context.Path));
                if (decision.UseSaveAs)
                {
                    using (var options = new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = BackupLimitRegistry.MinimumBackups })
                        context.Document.SaveAs(context.Path, options);
                }
                else context.Document.Save();
            }
            else context.Document.Save();

            // Native pre-events may cancel even if the API returns normally.
            FailureControl.ThrowIfStopped();
            result.Saved = true;
            result.RaisedNow = decision?.UseSaveAs == true;
            if (decision != null)
            {
                result.MinBackupsEnsured = BackupLimitRegistry.MinimumBackups;
                result.EnsuredBy = decision.EnsuredBy;
                if (decision.MustRecord)
                {
                    try
                    {
                        if (!registry.Record(context.Path, decision.EnsuredBy, DateTimeOffset.UtcNow, HostYear(app)))
                            result.Warnings.Add("BACKUP_REGISTRY_BUSY");
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        result.Warnings.Add("BACKUP_REGISTRY_WRITE_FAILED");
                    }
                }
                try { result.BackupCount = BackupFileCounter.Count(context.Path); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    result.Warnings.Add("BACKUP_COUNT_UNAVAILABLE");
                }
            }
            try
            {
                var active = app.ActiveUIDocument?.Document;
                var current = active != null && active.Equals(context.Document) ? active : context.Document;
                if (active == null || !active.Equals(context.Document)) result.Warnings.Add("ACTIVE_DOCUMENT_CHANGED");
                result.NumberOfSaves = Document.GetDocumentVersion(current).NumberOfSaves;
            }
            catch
            {
                result.NumberOfSaves = null;
                result.Warnings.Add("SAVED_VERSION_UNAVAILABLE");
            }
            return result;
        }

        /// <summary>
        /// Save a project, a template opened for editing or a family to a new local file, which the document
        /// then continues as. Never overwrites a file; the new file starts with at least 20 backups.
        /// </summary>
        internal static SaveOutcome SaveAsNew(UIApplication app, Document doc, string target, out string error)
        {
            error = null;
            if (doc == null) { error = "NO_ACTIVE_DOCUMENT"; return null; }
            var context = Capture(doc);
            error = context.ModeError ?? SaveAsPathPolicy.CheckMode(context.Mode, doc.IsWorkshared);
            if (error != null) return null;
            var pathError = SaveAsPathPolicy.CheckPath(target, doc.IsFamilyDocument);
            if (pathError != null) { error = "SAVE_AS_PATH_INVALID: " + pathError; return null; }

            var path = System.IO.Path.GetFullPath(target);
            foreach (Document open in app.Application.Documents)
            {
                if (!open.Equals(doc) && OpenModelLocalPolicy.PathsEqual(open.PathName, path))
                {
                    error = "SAVE_AS_PATH_IN_USE: save_as_path is the file of another open document; choose another path.";
                    return null;
                }
            }
            var folder = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                error = "SAVE_AS_FOLDER_MISSING: the folder of save_as_path does not exist on the Revit machine.";
                return null;
            }
            if (File.Exists(path))
            {
                error = "SAVE_AS_TARGET_EXISTS: a file already exists at save_as_path and is never overwritten; choose a new file name.";
                return null;
            }

            using (var options = new SaveAsOptions { OverwriteExistingFile = false, MaximumBackups = BackupLimitRegistry.MinimumBackups })
                doc.SaveAs(path, options);
            // Native pre-events may cancel even if the API returns normally.
            FailureControl.ThrowIfStopped();

            var result = new SaveOutcome
            {
                Saved = true, SavedAs = true, SourceMode = context.Mode,
                PreviousPath = string.IsNullOrWhiteSpace(context.Path) ? null : context.Path, Path = doc.PathName, Mode = Capture(doc).Mode,
                MinBackupsEnsured = BackupLimitRegistry.MinimumBackups, EnsuredBy = "raised", RaisedNow = true
            };
            try
            {
                if (!new BackupLimitRegistry().Record(result.Path, "raised", DateTimeOffset.UtcNow, HostYear(app)))
                    result.Warnings.Add("BACKUP_REGISTRY_BUSY");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                result.Warnings.Add("BACKUP_REGISTRY_WRITE_FAILED");
            }
            try { result.NumberOfSaves = Document.GetDocumentVersion(doc).NumberOfSaves; }
            catch
            {
                result.Warnings.Add("SAVED_VERSION_UNAVAILABLE");
            }
            return result;
        }

        internal static Tuple<int, Guid> DiskVersion(string path)
        {
            using (var header = BasicFileInfo.Extract(path))
            {
                var version = header.GetDocumentVersion();
                return Tuple.Create(version.NumberOfSaves, version.VersionGUID);
            }
        }

        internal static string CheckpointDirectory(string modelPath) =>
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(modelPath), System.IO.Path.GetFileNameWithoutExtension(modelPath) + ".checkpoints");

        internal static string IndexPath(string modelPath) => System.IO.Path.Combine(CheckpointDirectory(modelPath), "index.json");
    }
}
