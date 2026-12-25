using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Views.Toast;

/// <summary>The "rvt-mcp is ready" status card: its text fits in every language, also when the language changes while it is open.</summary>
internal static class ReadyCardChecks
{
    internal static void Run()
    {
        var before = L.Locale;
        var activity = new ActivityAggregator(() => 30);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
            cursorPosition: () => new Point(-1000, -1000),
            geometry: () => Tuple.Create(new ToastBounds(100, 100, 1000, 600), new ToastBounds(0, 0, 1200, 800)));
        try
        {
            SetLanguage("en");
            Func<ActivityStatusText> text = () => new ActivityStatusText(L.T("toast.connected.summary"), "Revit 2026");
            activity.ShowStatus(text().Title, text().Body, 60, text);
            manager.Render();
            var window = Field<McpToastWindow>(manager, "_window");
            foreach (var language in LocaleResolver.SupportedLocales)
            {
                SetLanguage(language);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                foreach (var (block, expected) in new[] { (Field<TextBlock>(window, "_toolText"), L.T("toast.connected.summary")), (Field<TextBlock>(window, "_bodyText"), "Revit 2026") })
                {
                    if (block.Text != expected)
                        throw new Exception($"{language}: the open card shows '{block.Text}', not '{expected}'.");
                    var full = new TextBlock { Text = block.Text, FontFamily = block.FontFamily, FontSize = block.FontSize, FontWeight = block.FontWeight };
                    full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (!block.IsVisible || block.ActualWidth + .5 < full.DesiredSize.Width)
                        throw new Exception($"{language}: '{block.Text}' is cut off ({block.ActualWidth:0} of {full.DesiredSize.Width:0} DIP).");
                }
            }
        }
        finally
        {
            manager.DismissAllImmediate(); manager.Dispose();
            SetLanguage(before);
        }
        Console.WriteLine($"PASS: the ready card fits in all {LocaleResolver.SupportedLocales.Count} languages and follows a language change while open");
    }

    internal static void SetLanguage(string language)
    {
        var assembly = typeof(ReadyCardChecks).Assembly;
        L.InitializeForTests(StringTable.Build(language, EmbeddedCatalog.Load(assembly, "en"), EmbeddedCatalog.Load(assembly, language), null));
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
}
