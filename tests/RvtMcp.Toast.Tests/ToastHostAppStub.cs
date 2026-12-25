using System;
using System.Collections.Concurrent;
using RvtMcp.Plugin.Views.Settings;

// Only the parts of the add-in that the real toast host and notifier call.
namespace RvtMcp.Plugin
{
    public sealed class App
    {
        internal static readonly ConcurrentQueue<string> Log = new ConcurrentQueue<string>();
        internal Action<string> ReportOpened = _ => { };
        internal Action SettingsOpened = () => { };

        public static App Instance { get; internal set; }
        public static void DebugLog(string message) => Log.Enqueue(message);
        public void ShowReportsFromToast(string reportId) => ReportOpened(reportId);
        public void ShowSettingsFromToast(SettingsTab tab) => SettingsOpened();
    }
}
