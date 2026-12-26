using System;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Documents;
using Xunit;

namespace RvtMcp.Tests.Shared.Documents
{
    public class SaveSyncPolicyTests
    {
        [Theory]
        [InlineData("save", null, null, false, false)]
        [InlineData("save", null, null, false, true)]
        [InlineData("save", "", " ", false, false)]
        [InlineData("save_as", @"C:\Projects\Office.rvt", null, false, false)]
        [InlineData("sync", null, null, false, false)]
        [InlineData("sync", null, "Level 2 doors", true, false)]
        public void Arguments_of_the_chosen_action_are_accepted(string action, string path, string comment, bool relinquish, bool upgrade)
        {
            Assert.Null(SaveSyncPolicy.CheckArguments(action, path, comment, relinquish, upgrade));
        }

        [Theory]
        [InlineData("publish", null, null, false, false, "action must be")]
        [InlineData("SYNC", null, null, false, false, "action must be")]
        [InlineData("", null, null, false, false, "action must be")]
        [InlineData("save_as", null, null, false, false, "needs save_as_path")]
        [InlineData("save_as", " ", null, false, false, "needs save_as_path")]
        [InlineData("save", @"C:\Projects\Office.rvt", null, false, false, "save_as_path is only")]
        [InlineData("sync", @"C:\Projects\Office.rvt", null, false, false, "save_as_path is only")]
        [InlineData("save", null, "note", false, false, "comment is only")]
        [InlineData("save_as", @"C:\Projects\Office.rvt", "note", false, false, "comment is only")]
        [InlineData("save", null, null, true, false, "relinquish_user_worksets is only")]
        [InlineData("save_as", @"C:\Projects\Office.rvt", null, true, false, "relinquish_user_worksets is only")]
        [InlineData("sync", null, null, false, true, "allow_format_upgrade is only")]
        [InlineData("save_as", @"C:\Projects\Office.rvt", null, false, true, "allow_format_upgrade is only")]
        public void Wrong_or_misplaced_arguments_are_refused_not_ignored(string action, string path, string comment,
            bool relinquish, bool upgrade, string reason)
        {
            var error = SaveSyncPolicy.CheckArguments(action, path, comment, relinquish, upgrade);
            Assert.StartsWith("INVALID_ARGUMENT: ", error);
            Assert.Contains(reason, error);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  \t ")]
        public void Sync_without_a_comment_uses_the_default(string comment)
        {
            Assert.Equal("sync with agents", SaveSyncPolicy.SyncComment(comment));
        }

        [Fact]
        public void Sync_comment_is_trimmed_and_limited_to_1000_characters()
        {
            Assert.Equal("Level 2 doors", SaveSyncPolicy.SyncComment("  Level 2 doors\n"));
            Assert.Null(SaveSyncPolicy.CheckArguments("sync", null, " " + new string('a', 1000) + " ", false, false));
            Assert.Contains("longer than 1000", SaveSyncPolicy.CheckArguments("sync", null, new string('a', 1001), false, false));
        }

        [Theory]
        [InlineData("workshared_local", null)]
        [InlineData("workshared_central", "CENTRAL_OPEN_DIRECTLY: ")]
        [InlineData("cloud", "CLOUD_MODEL_UNSUPPORTED")]
        [InlineData("local_file", "SYNC_NOT_WORKSHARED: ")]
        [InlineData("family", "SYNC_NOT_WORKSHARED: ")]
        [InlineData("unsaved", "SYNC_NOT_WORKSHARED: ")]
        [InlineData("template", "SYNC_NOT_WORKSHARED: ")]
        [InlineData(null, "WORKSHARED_CENTRAL_UNKNOWN")]
        public void Only_a_local_copy_of_a_central_may_sync(string mode, string error)
        {
            var actual = SaveSyncPolicy.CheckSyncMode(mode);
            if (error == null) Assert.Null(actual);
            else Assert.StartsWith(error, actual);
        }

        [Fact]
        public void Unknown_mode_is_never_synchronized()
        {
            Assert.Throws<ArgumentException>(() => SaveSyncPolicy.CheckSyncMode("unknown"));
        }

        [Fact]
        public void Central_opened_directly_advises_against_working_in_the_main_file()
        {
            Assert.Contains("not recommended", SaveSyncPolicy.CentralOpenDirectly);
            Assert.Contains("affects everyone", SaveSyncPolicy.CentralOpenDirectly);
            Assert.Contains("revit_open_model", SaveSyncPolicy.CentralOpenDirectly);
            // save, save_as and sync give the same advice.
            Assert.Equal(SaveSyncPolicy.CentralOpenDirectly,
                DocumentSavePolicy.Check("workshared_central", true, "in_sync", true, false, false, false, false));
            Assert.Equal(SaveSyncPolicy.CentralOpenDirectly, SaveAsPathPolicy.CheckMode("workshared_central", true));
        }

        [Theory]
        [InlineData(true, false, "in_sync", false, true, null)]
        [InlineData(false, false, null, null, true, "FILE_MISSING_ON_DISK")]
        [InlineData(true, true, "in_sync", false, true, "FILE_READ_ONLY")]
        [InlineData(true, false, "changed_on_disk", false, true, "FILE_CHANGED_ON_DISK")]
        [InlineData(true, false, "in_sync", null, true, "FILE_FORMAT_UNKNOWN")]
        [InlineData(true, false, "in_sync", true, true, "WORKSHARED_UPGRADE_NEEDS_USER: ")]
        [InlineData(true, false, "in_sync", false, false, "CENTRAL_UNREACHABLE: ")]
        // The first failed check wins.
        [InlineData(true, true, "changed_on_disk", true, false, "FILE_READ_ONLY")]
        public void Sync_checks_the_local_file_then_central(bool exists, bool readOnly, string status, bool? upgrade, bool central, string error)
        {
            var actual = SaveSyncPolicy.CheckSyncFiles(exists, readOnly, status, upgrade, central);
            if (error == null) Assert.Null(actual);
            else Assert.StartsWith(error, actual);
        }

        [Fact]
        public void Only_a_sync_that_started_warns_that_the_local_file_may_have_changed()
        {
            const string warning = "local file may already have been saved";
            Assert.DoesNotContain(warning, SaveSyncPolicy.CheckSyncFiles(true, false, "in_sync", false, false));
            var started = SaveSyncPolicy.AfterStart(SaveSyncPolicy.CentralLocked);
            Assert.StartsWith("CENTRAL_LOCKED: ", started);
            Assert.Contains(warning, started);
            Assert.Contains("revit_get_document_state", started);
        }

        [Fact]
        public void Messages_survive_redaction_unchanged()
        {
            foreach (var message in new[]
            {
                SaveSyncPolicy.CentralOpenDirectly, SaveSyncPolicy.SyncNotWorkshared, SaveSyncPolicy.WorksharedUpgrade,
                SaveSyncPolicy.AfterStart(SaveSyncPolicy.CentralLocked), SaveSyncPolicy.AfterStart(SaveSyncPolicy.CentralUnreachable),
                SaveSyncPolicy.AfterStart(SaveSyncPolicy.CentralAccessDenied), SaveAsPathPolicy.SaveAsNotAllowed,
                SaveSyncPolicy.AfterStart(SaveSyncPolicy.SyncRefused("The central model is missing.")),
                SaveSyncPolicy.CheckArguments("publish", null, null, false, false),
                SaveSyncPolicy.CheckArguments("save_as", null, null, false, false),
            })
                Assert.Equal(message, McpResponsePrivacy.RedactErrorForResponse(message));
        }

        [Fact]
        public void Workshared_local_save_note_reflects_actual_sync_state()
        {
            Assert.Equal("Saved locally; changes have not been synchronized to central.",
                SaveSyncPolicy.SaveNote("workshared_local", saved: true, allLocalChangesInCentral: false, previousPath: null));
            Assert.Equal("Saved locally; changes have not been synchronized to central.",
                SaveSyncPolicy.SaveNote("workshared_local", saved: true, allLocalChangesInCentral: true, previousPath: null));
            Assert.Equal("No unsaved changes; local copy is already synchronized with central.",
                SaveSyncPolicy.SaveNote("workshared_local", saved: false, allLocalChangesInCentral: true, previousPath: null));
            Assert.Equal("No unsaved changes in memory; earlier local saves have not been synchronized to central.",
                SaveSyncPolicy.SaveNote("workshared_local", saved: false, allLocalChangesInCentral: false, previousPath: null));
            Assert.Null(SaveSyncPolicy.SaveNote("workshared_local", saved: false, allLocalChangesInCentral: null, previousPath: null));
            Assert.Null(SaveSyncPolicy.SaveNote("local_file", saved: true, allLocalChangesInCentral: null, previousPath: null));
            Assert.Contains("new file",
                SaveSyncPolicy.SaveNote("local_file", saved: true, allLocalChangesInCentral: null, previousPath: @"C:\a.rvt"));
        }
    }
}
