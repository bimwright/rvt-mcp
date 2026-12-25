using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace RvtMcp.Tests
{
    public class PluginHistoryWindowWiringTests
    {
        [Theory]
        [InlineData("plugin-r22")]
        [InlineData("plugin-r23")]
        [InlineData("plugin-r24")]
        [InlineData("plugin-r25")]
        [InlineData("plugin-r26")]
        [InlineData("plugin-r27")]
        public void ShowOrFocusHistoryWindow_opens_shared_HistoryWindow(string pluginFolder)
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(), "src", pluginFolder, "App.cs"));

            Assert.Contains("new HistoryWindow(", source);
            Assert.Contains("_historyWindow?.CloseForShutdown()", source);
            Assert.DoesNotContain("History window is not yet implemented", source);
        }

        [Theory]
        [InlineData("plugin-r22")]
        [InlineData("plugin-r23")]
        [InlineData("plugin-r24")]
        [InlineData("plugin-r25")]
        [InlineData("plugin-r26")]
        [InlineData("plugin-r27")]
        public void Toast_report_click_is_marshaled_to_the_Revit_dispatcher(string pluginFolder)
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(), "src", pluginFolder, "App.cs"));

            // The toast has its own thread, so the click arrives there and needs the dispatcher captured on Revit's.
            Assert.Contains("_revitDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;", source);
            Assert.Contains("public void ShowReportsFromToast(", source);
            Assert.Contains("dispatcher.BeginInvoke(new Action(() => Reports.Revit.ReportsModule.ShowReport(reportId))", source);
            // A toast click no longer opens History (owner decision 2026-12-10); History stays on the ribbon.
            Assert.DoesNotContain("ShowOrFocusHistoryWindowFromToast", source);
        }

        [Theory]
        [InlineData("plugin-r22")]
        [InlineData("plugin-r23")]
        [InlineData("plugin-r24")]
        [InlineData("plugin-r25")]
        [InlineData("plugin-r26")]
        [InlineData("plugin-r27")]
        public void Toast_settings_click_is_marshaled_to_the_Revit_dispatcher(string pluginFolder)
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(), "src", pluginFolder, "App.cs"));

            Assert.Contains("public void ShowSettingsFromToast(SettingsTab tab = SettingsTab.Toast)", source);
            Assert.Contains("dispatcher.BeginInvoke(new Action(() => ShowOrFocusSettingsWindow(tab))", source);
        }

        [Fact]
        public void Toast_click_opens_a_report_or_toast_settings_through_the_dispatcher_and_never_History()
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(),
                "src", "shared", "Views", "Toast", "McpToastNotifier.cs"));

            Assert.Contains("ShowReportsFromToast", source);
            Assert.Contains("SetSettingsOpenHandler", source);
            Assert.Contains("ShowSettingsFromToast(Settings.SettingsTab.Toast)", source);
            Assert.DoesNotContain("ShowOrFocusHistoryWindow", source);
        }

        [Theory]
        [InlineData("plugin-r22")]
        [InlineData("plugin-r23")]
        [InlineData("plugin-r24")]
        [InlineData("plugin-r25")]
        [InlineData("plugin-r26")]
        [InlineData("plugin-r27")]
        public void LocalizationHost_init_sits_between_config_load_and_ribbon(string pluginFolder)
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(), "src", pluginFolder, "App.cs"));

            var config = source.IndexOf("RvtMcpConfig.Load", System.StringComparison.Ordinal);
            var init = source.IndexOf("LocalizationHost.InitializePlugin", System.StringComparison.Ordinal);
            var ribbon = source.IndexOf("RibbonSetup.Create", System.StringComparison.Ordinal);

            Assert.True(config >= 0 && init > config && ribbon > init,
                $"{pluginFolder}: expected Load → InitializePlugin → RibbonSetup ordering " +
                $"(load={config}, init={init}, ribbon={ribbon})");
            Assert.Contains("LocalizationHost.ShutdownPlugin()", source);
            // Missing-key + init diagnostics must reach the real debug log file.
            Assert.Contains("Config.UiLanguage, DebugLog", source);
        }

        [Theory]
        [InlineData("plugin-r22")]
        [InlineData("plugin-r23")]
        [InlineData("plugin-r24")]
        [InlineData("plugin-r25")]
        [InlineData("plugin-r26")]
        [InlineData("plugin-r27")]
        public void Toast_host_reads_the_configured_idle_duration(string pluginFolder)
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(), "src", pluginFolder, "App.cs"));

            Assert.Contains("new McpToastHost(() => Config?.ToastIdleSecondsOrDefault ?? RvtMcpConfig.DefaultToastIdleSeconds)", source);
        }

        [Theory]
        [InlineData("plugin-r22")]
        [InlineData("plugin-r23")]
        [InlineData("plugin-r24")]
        [InlineData("plugin-r25")]
        [InlineData("plugin-r26")]
        [InlineData("plugin-r27")]
        public void Saved_branding_is_restored_before_the_listener_starts(string pluginFolder)
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(), "src", pluginFolder, "App.cs"));
            var config = source.IndexOf("Config = RvtMcpConfig.Load", System.StringComparison.Ordinal);
            var restore = source.IndexOf("toastHost.SetShowBranding(Config.ShowBrandingOrDefault)", System.StringComparison.Ordinal);
            var listener = source.IndexOf("CreateAndStartTransport();", System.StringComparison.Ordinal);
            Assert.True(config >= 0 && restore > config && listener > restore);
        }

        [Fact]
        public void LocalizationHost_init_is_nonfatal_and_logs_missing_keys()
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(),
                "src", "shared", "Localization", "LocalizationHost.cs"));

            // Init failure falls back to an English table instead of killing OnStartup.
            Assert.Contains("catch (Exception ex)", source);
            Assert.Contains("L.Initialize(\"Unknown\", \"en\"", source);
            // StringTable.Build gets the log callback — missing keys are logged.
            Assert.Contains("overrides, _log", source);
        }

        [Fact]
        public void ShowMessage_wire_payload_stays_english_while_display_localizes()
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(),
                "src", "shared", "Handlers", "Runtime", "ShowMessageHandler.cs"));

            Assert.Contains("TaskDialog.Show(title, displayMessage)", source);
            Assert.Contains("message_char_count = wireMessage.Length", source);
        }

        [Fact]
        public void McpEventHandler_unknown_summary_is_localized_and_preserved()
        {
            var source = File.ReadAllText(Path.Combine(GetRepoRoot(),
                "src", "shared", "Infrastructure", "Execution", "McpEventHandler.cs"));

            Assert.Contains("history.summary.unknown", source);
            Assert.DoesNotContain("$\"Unknown:", source);
        }

        private static string GetRepoRoot([CallerFilePath] string testFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", ".."));
        }
    }
}
