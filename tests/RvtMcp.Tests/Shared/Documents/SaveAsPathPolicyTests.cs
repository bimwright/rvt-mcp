using RvtMcp.Plugin;
using RvtMcp.Plugin.Documents;
using Xunit;

namespace RvtMcp.Tests.Shared.Documents
{
    /// <summary>
    /// Save As rules behind revit_save_sync(action=save_as). Path cases from PR #29.
    /// </summary>
    public class SaveAsPathPolicyTests
    {
        [Theory]
        [InlineData("local_file")]
        [InlineData("family")]
        [InlineData("unsaved")]
        [InlineData("template")]
        public void Projects_templates_and_families_may_save_as(string mode)
        {
            Assert.Null(SaveAsPathPolicy.CheckMode(mode, false));
        }

        [Theory]
        [InlineData("workshared_local", "SAVE_AS_NOT_ALLOWED: ")]
        [InlineData("workshared_central", "CENTRAL_OPEN_DIRECTLY: ")]
        [InlineData("cloud", "CLOUD_MODEL_UNSUPPORTED")]
        [InlineData(null, "WORKSHARED_CENTRAL_UNKNOWN")]
        public void Workshared_and_cloud_models_may_not_save_as(string mode, string error)
        {
            Assert.StartsWith(error, SaveAsPathPolicy.CheckMode(mode, true));
        }

        [Fact]
        public void A_model_detached_with_its_worksets_is_not_an_ordinary_unsaved_project()
        {
            // It has no path, so its mode is "unsaved", but Revit only saves it as a new central.
            Assert.Equal(SaveAsPathPolicy.SaveAsNotAllowed, SaveAsPathPolicy.CheckMode("unsaved", true));
        }

        [Theory]
        [InlineData(@"C:\Projects\Office.rvt")]
        [InlineData("C:/Projects/Office.RVT")]
        public void Local_absolute_rvt_path_is_accepted(string path)
        {
            Assert.Null(SaveAsPathPolicy.CheckPath(path, false));
        }

        [Fact]
        public void Extension_must_match_the_document()
        {
            Assert.Null(SaveAsPathPolicy.CheckPath(@"C:\Families\Door.rfa", true));
            Assert.Contains("rfa extension", SaveAsPathPolicy.CheckPath(@"C:\Families\Door.rvt", true));
            Assert.Contains("rvt extension", SaveAsPathPolicy.CheckPath(@"C:\Projects\Office.rfa", false));
        }

        [Theory]
        [InlineData(@"\\server\share\Office.rvt", "network")]
        [InlineData("//server/share/Office.rvt", "network")]
        [InlineData(@"\Projects\Office.rvt", "drive letter")]
        [InlineData("C:Office.rvt", "drive letter")]
        [InlineData(@"Projects\Office.rvt", "drive letter")]
        [InlineData(@"C:\Projects\Office.rte", "rvt extension")]
        [InlineData("", "empty")]
        public void Other_paths_are_refused_with_a_reason(string path, string reason)
        {
            Assert.Contains(reason, SaveAsPathPolicy.CheckPath(path, false));
        }

        [Theory]
        [InlineData(@"\\server\share\Office.rvt")]
        [InlineData("C:Office.rvt")]
        [InlineData(@"C:\Projects\Office.rte")]
        [InlineData("")]
        public void Refusals_survive_redaction_unchanged(string path)
        {
            // Error text goes through BakeRedactor, which replaces anything that looks like a path or a
            // .rvt file name, so a refusal must not quote either or the agent gets a garbled message.
            foreach (var isFamily in new[] { false, true })
            {
                var reason = SaveAsPathPolicy.CheckPath(path, isFamily);
                Assert.Equal(reason, BakeRedactor.RedactForBake(reason));
            }
        }

        [Fact]
        public void Protected_directories_are_refused_for_save_as()
        {
            var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            var bimwrightRvt = System.IO.Path.Combine(localAppData, "Bimwright", "rvt-mcp", "evil.rvt");
            var reason = SaveAsPathPolicy.CheckPath(bimwrightRvt, false);
            Assert.NotNull(reason);
            Assert.Contains("protected", reason, System.StringComparison.OrdinalIgnoreCase);
            Assert.Equal(reason, BakeRedactor.RedactForBake(reason));
        }
    }
}
