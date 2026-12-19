using System;
using System.Diagnostics;
using System.IO;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests.Shared.Security
{
    public class ExportPathPolicyTests : IDisposable
    {
        private readonly string _root;

        public ExportPathPolicyTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "RvtMcp_ExportPathPolicy_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, recursive: true);
            }
            catch { }
        }

        [Theory]
        [InlineData("elements.json", ".json")]
        [InlineData("elements.JSON", ".json")]
        [InlineData("schedule.csv", ".csv")]
        [InlineData("params.txt", ".txt")]
        public void WriteFile_valid_local_path_with_matching_extension_is_accepted(string fileName, string allowedExt)
        {
            var path = Path.Combine(_root, fileName);
            Assert.Null(ExportPathPolicy.ValidateWriteFilePath(path, "output_path", new[] { allowedExt }, requireParentExists: true));
        }

        [Fact]
        public void WriteFolder_valid_existing_local_folder_is_accepted()
        {
            Assert.Null(ExportPathPolicy.ValidateWriteFolderPath(_root, "output_folder", requireExists: true));
        }

        [Fact]
        public void ReadFile_valid_local_path_is_accepted()
        {
            var path = Path.Combine(_root, "shared.txt");
            File.WriteAllText(path, "# test");
            Assert.Null(ExportPathPolicy.ValidateReadFilePath(path, "sharedParameterFilePath", new[] { ".txt" }, requireExists: true));
        }

        [Theory]
        [InlineData("", "required")]
        [InlineData("   ", "required")]
        [InlineData("relative.json", "drive-rooted")]
        [InlineData(@".\relative.json", "drive-rooted")]
        [InlineData(@"..\escape.json", "drive-rooted")]
        [InlineData(@"\root-relative.json", "drive-rooted")]
        [InlineData("C:drive-relative.json", "drive-rooted")]
        [InlineData(@"\\attacker\share\file.json", "UNC")]
        [InlineData("//attacker/share/file.json", "UNC")]
        [InlineData(@"\\?\UNC\attacker\share\file.json", "UNC")]
        [InlineData(@"\\?\C:\temp\file.json", "UNC")]
        [InlineData(@"\\.\pipe\RvtMcp", "UNC")]
        [InlineData(@"C:\temp\file.json:ads", "alternate data stream")]
        [InlineData(@"C:\temp\file.json.", "valid file")]
        [InlineData(@" C:\temp\file.json", "whitespace")]
        [InlineData(@"C:\temp\file.json ", "whitespace")]
        public void WriteFile_rejects_malformed_relative_unc_device_and_ads_paths(string path, string expectedFragment)
        {
            var err = ExportPathPolicy.ValidateWriteFilePath(path, "output_path", new[] { ".json" }, requireParentExists: false);
            Assert.NotNull(err);
            Assert.Contains(expectedFragment, err, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(err, BakeRedactor.RedactForBake(err));
        }

        [Theory]
        [InlineData(@"\\attacker\share\shared.txt")]
        [InlineData("//attacker/share/shared.txt")]
        [InlineData(@"\\?\UNC\attacker\share\shared.txt")]
        [InlineData(@"\\.\CON")]
        [InlineData("relative.txt")]
        [InlineData("C:relative.txt")]
        public void ReadFile_rejects_unc_device_and_non_drive_rooted_paths(string path)
        {
            var err = ExportPathPolicy.ValidateReadFilePath(path, "sharedParameterFilePath", new[] { ".txt" }, requireExists: false);
            Assert.NotNull(err);
            Assert.Equal(err, BakeRedactor.RedactForBake(err));
        }

        [Theory]
        [InlineData("payload.cmd")]
        [InlineData("payload.bat")]
        [InlineData("payload.ps1")]
        [InlineData("payload.vbs")]
        [InlineData("payload.cs")]
        [InlineData("noextension")]
        [InlineData("wrong.csv")]
        public void WriteFile_rejects_disallowed_or_missing_extensions(string fileName)
        {
            var path = Path.Combine(_root, fileName);
            var err = ExportPathPolicy.ValidateWriteFilePath(path, "output_path", new[] { ".json" }, requireParentExists: true);
            Assert.NotNull(err);
            Assert.Equal(err, BakeRedactor.RedactForBake(err));
        }

        [Fact]
        public void WriteFile_blocks_bimwright_config_addins_startup_and_system_directories()
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            var targets = new[]
            {
                Path.Combine(localAppData, "Bimwright", "rvt-mcp", "rvtmcp.config.json"),
                Path.Combine(localAppData, "Bimwright", "rvt-mcp", "baked", "evil.json"),
                Path.Combine(localAppData, "RvtMcp", "rvtmcp.config.json"),
                Path.Combine(appData, "Autodesk", "Revit", "Addins", "2026", "evil.json"),
                Path.Combine(startup, "evil.json"),
                Path.Combine(windows, "System32", "evil.json"),
            };

            foreach (var target in targets)
            {
                var err = ExportPathPolicy.ValidateWriteFilePath(target, "output_path", new[] { ".json" }, requireParentExists: false);
                Assert.NotNull(err);
                Assert.Contains("protected", err, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(err, BakeRedactor.RedactForBake(err));
            }
        }

        [Fact]
        public void WriteFile_blocks_dotdot_traversal_into_protected_directory()
        {
            var blockedRoot = Path.Combine(_root, "Protected");
            var safeSibling = Path.Combine(_root, "Safe");
            Directory.CreateDirectory(blockedRoot);
            Directory.CreateDirectory(safeSibling);

            var traversal = Path.Combine(safeSibling, "..", "Protected", "rvtmcp.config.json");
            var err = ExportPathPolicy.ValidateWriteFilePath(
                traversal,
                "output_path",
                new[] { ".json" },
                requireParentExists: true,
                blockedRoots: new[] { blockedRoot });

            Assert.NotNull(err);
            Assert.Contains("protected", err, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void WriteFile_allows_sibling_folder_with_same_prefix_as_protected_root()
        {
            var blockedRoot = Path.Combine(_root, "Bimwright");
            var sibling = Path.Combine(_root, "BimwrightExports");
            Directory.CreateDirectory(blockedRoot);
            Directory.CreateDirectory(sibling);

            var file = Path.Combine(sibling, "out.json");
            var err = ExportPathPolicy.ValidateWriteFilePath(
                file,
                "output_path",
                new[] { ".json" },
                requireParentExists: true,
                blockedRoots: new[] { blockedRoot });

            Assert.Null(err);
        }

        [Fact]
        public void WriteFolder_blocks_protected_root_itself_and_subfolders()
        {
            var blockedRoot = Path.Combine(_root, "Bimwright");
            var sub = Path.Combine(blockedRoot, "rvt-mcp");
            Directory.CreateDirectory(sub);

            Assert.NotNull(ExportPathPolicy.ValidateWriteFolderPath(blockedRoot, "output_folder", requireExists: true, blockedRoots: new[] { blockedRoot }));
            Assert.NotNull(ExportPathPolicy.ValidateWriteFolderPath(sub, "output_folder", requireExists: true, blockedRoots: new[] { blockedRoot }));
        }

        [Fact]
        public void Junction_in_path_is_rejected_for_write_and_read()
        {
            var realDir = Path.Combine(_root, "RealTarget");
            var junctionDir = Path.Combine(_root, "LinkDir");
            Directory.CreateDirectory(realDir);

            // Create a Windows directory junction (does not require elevation).
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{realDir}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var proc = Process.Start(psi))
            {
                proc.WaitForExit(5000);
                Assert.Equal(0, proc.ExitCode);
            }

            try
            {
                var writeViaJunction = Path.Combine(junctionDir, "out.json");
                var writeErr = ExportPathPolicy.ValidateWriteFilePath(writeViaJunction, "output_path", new[] { ".json" }, requireParentExists: true);
                Assert.NotNull(writeErr);
                Assert.Contains("junction", writeErr, StringComparison.OrdinalIgnoreCase);

                var folderErr = ExportPathPolicy.ValidateWriteFolderPath(junctionDir, "output_folder", requireExists: true);
                Assert.NotNull(folderErr);
                Assert.Contains("junction", folderErr, StringComparison.OrdinalIgnoreCase);

                var readViaJunction = Path.Combine(junctionDir, "params.txt");
                var readErr = ExportPathPolicy.ValidateReadFilePath(readViaJunction, "sharedParameterFilePath", new[] { ".txt" }, requireExists: false);
                Assert.NotNull(readErr);
                Assert.Contains("junction", readErr, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                // Directory.Delete removes the junction itself without deleting realDir contents.
                if (Directory.Exists(junctionDir))
                    Directory.Delete(junctionDir, recursive: false);
            }
        }

        [Fact]
        public void Dangling_junction_and_non_existing_child_under_junction_are_rejected()
        {
            var realDir = Path.Combine(_root, "DeletedTarget");
            var junctionDir = Path.Combine(_root, "DanglingLink");
            Directory.CreateDirectory(realDir);

            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{realDir}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var proc = Process.Start(psi))
            {
                proc.WaitForExit(5000);
                Assert.Equal(0, proc.ExitCode);
            }

            // Delete target so the junction becomes dangling (Directory.Exists returns false).
            Directory.Delete(realDir, recursive: false);

            try
            {
                var nestedFile = Path.Combine(junctionDir, "nested", "out.txt");
                var writeErr = ExportPathPolicy.ValidateWriteFilePath(nestedFile, "sharedParameterFilePath", new[] { ".txt" }, requireParentExists: false);
                Assert.NotNull(writeErr);
                Assert.Contains("junction", writeErr, StringComparison.OrdinalIgnoreCase);

                var readErr = ExportPathPolicy.ValidateReadFilePath(nestedFile, "sharedParameterFilePath", new[] { ".txt" }, requireExists: false);
                Assert.NotNull(readErr);
                Assert.Contains("junction", readErr, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                // Remove the dangling junction via rmdir.
                var cleanup = new ProcessStartInfo("cmd.exe", $"/c rmdir \"{junctionDir}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(cleanup))
                    proc.WaitForExit(5000);
            }
        }

        [Fact]
        public void Eight_dot_three_short_name_cannot_bypass_protected_directory()
        {
            var longProtected = Path.Combine(_root, "BimwrightProtectedLongDir");
            Directory.CreateDirectory(longProtected);

            // Query Windows 8.3 short path for longProtected; skip only if volume has 8.3 disabled.
            var sb = new System.Text.StringBuilder(260);
            var len = GetShortPathNameW(longProtected, sb, (uint)sb.Capacity);
            var shortProtected = len > 0 ? sb.ToString() : longProtected;

            var targetViaShort = Path.Combine(shortProtected, "rvtmcp.config.json");
            var err = ExportPathPolicy.ValidateWriteFilePath(
                targetViaShort,
                "output_path",
                new[] { ".json" },
                requireParentExists: true,
                blockedRoots: new[] { longProtected });

            Assert.NotNull(err);
            Assert.Contains("protected", err, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData(".rfa")]
        [InlineData(".rvt")]
        [InlineData(".json")]
        public void Extension_refusal_messages_survive_bake_redactor(string allowedExt)
        {
            var badPath = Path.Combine(_root, "wrong.cmd");
            var err = ExportPathPolicy.ValidateWriteFilePath(badPath, "output_path", new[] { allowedExt }, requireParentExists: true);
            Assert.NotNull(err);
            Assert.Equal(err, BakeRedactor.RedactForBake(err));

            var noExt = Path.Combine(_root, "noext");
            var errNoExt = ExportPathPolicy.ValidateWriteFilePath(noExt, "output_path", new[] { allowedExt }, requireParentExists: true);
            Assert.NotNull(errNoExt);
            Assert.Equal(errNoExt, BakeRedactor.RedactForBake(errNoExt));
        }

        [Fact]
        public void Null_byte_trailing_separator_type_mismatch_and_additional_protected_roots_are_rejected()
        {
            Assert.NotNull(ExportPathPolicy.ValidateWriteFilePath(_root + "\\a\0b.json", "output_path", new[] { ".json" }, requireParentExists: false));
            Assert.NotNull(ExportPathPolicy.ValidateWriteFilePath(Path.Combine(_root, "a.json") + "\\", "output_path", new[] { ".json" }, requireParentExists: false));

            // Existing directory passed as file path
            var dirNamedJson = Path.Combine(_root, "folder.json");
            Directory.CreateDirectory(dirNamedJson);
            Assert.NotNull(ExportPathPolicy.ValidateWriteFilePath(dirNamedJson, "output_path", new[] { ".json" }, requireParentExists: true));

            // Existing file passed as folder path
            var filePath = Path.Combine(_root, "actual.json");
            File.WriteAllText(filePath, "{}");
            Assert.NotNull(ExportPathPolicy.ValidateWriteFolderPath(filePath, "output_folder", requireExists: true));

            // Common/machine protected roots including ApplicationPlugins
            var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var commonStartup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            foreach (var target in new[]
            {
                Path.Combine(commonAppData, "Autodesk", "Revit", "Addins", "2026", "evil.json"),
                Path.Combine(commonAppData, "Autodesk", "ApplicationPlugins", "evil.bundle", "evil.json"),
                Path.Combine(appData, "Autodesk", "ApplicationPlugins", "evil.bundle", "evil.json"),
                Path.Combine(commonStartup, "evil.json"),
                Path.Combine(programFiles, "evil.json")
            })
            {
                var err = ExportPathPolicy.ValidateWriteFilePath(target, "output_path", new[] { ".json" }, requireParentExists: false);
                Assert.NotNull(err);
                Assert.Contains("protected", err, StringComparison.OrdinalIgnoreCase);
            }

            // CaptureOutputPath & MeshShapeFile reject ADS and do not throw on 1-char input
            Assert.NotNull(CaptureOutputPath.Validate(Path.Combine(PathAllowlist.TempDirectory, "view.png:ads")));
            Assert.NotNull(CaptureOutputPath.Validate("a"));
            Assert.Null(ExportPathPolicy.ValidateNoAdsOrReparsePoint("a", "output_path"));
            Assert.NotNull(RvtMcp.Plugin.Handlers.MeshShapeFile.ValidatePath(Path.Combine(_root, "mesh:ads.json")));
        }

        [Theory]
        [InlineData("*")]
        [InlineData("?")]
        [InlineData("\"")]
        [InlineData("<")]
        [InlineData(">")]
        [InlineData("|")]
        [InlineData("\x01")]
        public void Wildcards_and_disallowed_path_chars_are_rejected(string badChar)
        {
            var file = Path.Combine(_root, "out" + badChar + "name.json");
            var err = ExportPathPolicy.ValidateWriteFilePath(file, "output_path", new[] { ".json" }, requireParentExists: false);
            Assert.NotNull(err);
            Assert.Contains("invalid path characters", err, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(err, BakeRedactor.RedactForBake(err));

            var noAdsErr = ExportPathPolicy.ValidateNoAdsOrReparsePoint(file, "output_path");
            Assert.NotNull(noAdsErr);
            Assert.Contains("invalid path characters", noAdsErr, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData(0x9000001Au, true)]  // IO_REPARSE_TAG_CLOUD
        [InlineData(0x9000101Au, true)]  // IO_REPARSE_TAG_CLOUD_1
        [InlineData(0x9000F01Au, true)]  // IO_REPARSE_TAG_CLOUD_F
        [InlineData(0x90001018u, false)] // IO_REPARSE_TAG_WCI_1
        [InlineData(0x90000018u, false)] // IO_REPARSE_TAG_WCI
        [InlineData(0x9000001Cu, false)] // IO_REPARSE_TAG_PROJFS
        [InlineData(0xA000000Cu, false)] // IO_REPARSE_TAG_SYMLINK
        [InlineData(0xA0000003u, false)] // IO_REPARSE_TAG_MOUNT_POINT
        public void Cloud_placeholder_tag_mask_matches_only_windows_cloud_tags(uint tag, bool expected)
        {
            Assert.Equal(expected, ExportPathPolicy.IsCloudPlaceholderReparseTag(tag));
        }

        [Theory]
        [InlineData(@"\\?\C:\Users\Admin\AppData\Local\Bimwright", @"C:\Users\Admin\AppData\Local\Bimwright")]
        [InlineData(@"\\?\UNC\localhost\C$\Users\Admin\AppData\Local\Bimwright", @"C:\Users\Admin\AppData\Local\Bimwright")]
        [InlineData(@"\\?\UNC\127.0.0.1\d$\Projects\out.json", @"D:\Projects\out.json")]
        [InlineData(@"\\?\UNC\fileserver\share\out.json", @"\\fileserver\share\out.json")]
        public void NormalizeFinalPathPrefix_handles_extended_and_loopback_admin_share_paths(string raw, string expected)
        {
            Assert.Equal(expected, ExportPathPolicy.NormalizeFinalPathPrefix(raw));
        }

        [Fact]
        public void AllowedExactPaths_permits_only_default_shared_parameters_file_inside_bimwright()
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var defaultSharedParam = Path.Combine(localAppData, "Bimwright", "rvt-mcp", "shared-parameters.txt");
            var otherTxt = Path.Combine(localAppData, "Bimwright", "rvt-mcp", "other.txt");
            var configJson = Path.Combine(localAppData, "Bimwright", "rvt-mcp", "rvtmcp.config.json");

            Assert.Null(ExportPathPolicy.ValidateWriteFilePath(
                defaultSharedParam,
                "sharedParameterFilePath",
                new[] { ".txt" },
                requireParentExists: false,
                allowedExactPaths: new[] { defaultSharedParam }));

            Assert.NotNull(ExportPathPolicy.ValidateWriteFilePath(
                otherTxt,
                "sharedParameterFilePath",
                new[] { ".txt" },
                requireParentExists: false,
                allowedExactPaths: new[] { defaultSharedParam }));

            Assert.NotNull(ExportPathPolicy.ValidateWriteFilePath(
                configJson,
                "output_path",
                new[] { ".json" },
                requireParentExists: false,
                allowedExactPaths: new[] { defaultSharedParam }));
        }

        [Fact]
        public void WriteFile_blocks_mcp_client_config_and_ssh_directories()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var targets = new[]
            {
                Path.Combine(appData, "Claude", "claude_desktop_config.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data", "claude_test", "claude_desktop_config.json"),
                Path.Combine(userProfile, ".claude", "settings.json"),
                Path.Combine(userProfile, ".cursor", "mcp.json"),
                Path.Combine(userProfile, ".codex", "config.json"),
                Path.Combine(userProfile, ".gemini", "settings.json"),
                Path.Combine(userProfile, ".ssh", "config.txt")
            };

            foreach (var target in targets)
            {
                var ext = Path.GetExtension(target);
                var err = ExportPathPolicy.ValidateWriteFilePath(target, "output_path", new[] { ext }, requireParentExists: false);
                Assert.NotNull(err);
                Assert.Contains("protected", err, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(err, BakeRedactor.RedactForBake(err));
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern uint GetShortPathNameW(string lpszLongPath, System.Text.StringBuilder lpszShortPath, uint cchBuffer);
    }
}
