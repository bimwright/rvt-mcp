using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Update;
using RvtMcp.Plugin.Views.Update;

/// <summary>The "update available" card and when it may appear. No network and no write to the user's update state.</summary>
internal static class UpdateNoticeChecks
{
    private const string ReleaseUrl = "https://github.com/bimwright/rvt-mcp/releases/tag/v2.6.1";

    private static UpdateInfo Info(bool skipped = false) => new UpdateInfo
    {
        CurrentVersion = "v2.6.0", LatestVersion = "v2.6.1", ReleaseUrl = ReleaseUrl, IsSkipped = skipped
    };

    internal static void Run()
    {
        try
        {
            CheckCompactCard();
            CheckEveryLanguageFits();
            CheckOpenCardFollowsTheLanguage();
        }
        finally { L.ResetForTests(); }
        CheckOnlyWhileMcpIsOn();
    }

    internal static int RunDemo(string language)
    {
        SetLanguage(language);
        try
        {
            // Revit owns the card in the product; on its own it must not end up behind other windows.
            return new Application().Run(new UpdateNoticeWindow(Info(), _ => { }) { Topmost = true });
        }
        finally { L.ResetForTests(); }
    }

    private static void CheckCompactCard()
    {
        SetLanguage("en");
        string skipped = null;
        var window = new UpdateNoticeWindow(Info(), version => skipped = version);
        window.Show(); Pump();
        try
        {
            Expect(window.ActualWidth <= 380 && window.ActualHeight <= 230,
                $"the folded card is small, not {window.ActualWidth:0} x {window.ActualHeight:0}");
            var buttons = Find<Button>(window).ToList();
            Expect(buttons.Count == 5 && buttons.Any(b => (string)b.Content == "What's new ↗"),
                "the card has the What's new link, the prompt toggle, Skip, Copy and Close");
            var text = Find<TextBox>(window).Single();
            Expect(!text.IsVisible, "the agent prompt starts folded");

            var folded = window.ActualHeight;
            var bottom = window.Top + folded;
            Click(buttons.Single(b => ((string)b.Content).Contains("Preview agent update prompt")));
            Pump();
            Expect(text.IsVisible && window.ActualHeight > folded, "the toggle opens the prompt");
            Expect(text.Text.Replace("\r\n", "\n") == "Please help me update rvt-mcp (the Revit MCP server and add-in by bimwright).\n"
                + "Installed version: v2.6.0\nLatest version: v2.6.1\nRelease page: " + ReleaseUrl,
                "the prompt is these four lines only: " + text.Text);
            Expect(text.ExtentHeight <= text.ViewportHeight + .5, "the open prompt needs no scrolling");
            Near(window.Top + window.ActualHeight, bottom, "the open card grows upward");
            Click(buttons.Single(b => ((string)b.Content).Contains("Preview agent update prompt")));
            Pump();
            Near(window.Top + window.ActualHeight, bottom, "the folded card is back in its corner");

            Click(buttons.Single(b => (string)b.Content == "Skip this version"));
            Expect(skipped == "v2.6.1" && !window.IsVisible, "Skip remembers this version and closes the card");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: the update card is compact, links to what is new and offers a four-line prompt");
    }

    private static void CheckEveryLanguageFits()
    {
        var widest = 0.0;
        foreach (var language in LocaleResolver.SupportedLocales)
        {
            SetLanguage(language);
            var window = new UpdateNoticeWindow(Info(), _ => { });
            window.Show(); Pump();
            try
            {
                var root = (FrameworkElement)window.Content;
                widest = Math.Max(widest, window.ActualWidth);
                Expect(window.Left + window.ActualWidth <= SystemParameters.WorkArea.Right, $"{language}: the card stays on the screen");
                var rows = Find<Button>(window).Select(b => (Text: (string)b.Content,
                        Box: b.TransformToAncestor(root).TransformBounds(new Rect(b.RenderSize)), Wanted: Wanted(b), b.ActualWidth)).ToList();
                foreach (var row in rows)
                {
                    Expect(row.Box.Left >= -.5 && row.Box.Right <= root.ActualWidth + .5 && row.ActualWidth >= row.Wanted - .5,
                        $"{language}: '{row.Text}' is cut off ({row.ActualWidth:0} of {row.Wanted:0} DIP)");
                    foreach (var other in rows.Where(o => o.Text != row.Text))
                    {
                        var overlap = Rect.Intersect(row.Box, other.Box);
                        Expect(overlap.IsEmpty || overlap.Width < .5 || overlap.Height < .5, $"{language}: '{row.Text}' and '{other.Text}' overlap");
                    }
                }
            }
            finally { window.Close(); }
        }
        Expect(widest <= 480, $"the widest language stays small, not {widest:0} DIP");
        Console.WriteLine($"PASS: the update card fits in all {LocaleResolver.SupportedLocales.Count} languages (widest {widest:0} DIP)");
    }

    /// <summary>The language can change while the card is open (Settings or an edited catalog), also from a background thread.</summary>
    private static void CheckOpenCardFollowsTheLanguage()
    {
        SetLanguage("en");
        var window = new UpdateNoticeWindow(Info(), _ => { });
        window.Show(); Pump();
        double right = window.Left + window.ActualWidth, bottom = window.Top + window.ActualHeight;
        try
        {
            Click(Find<Button>(window).Single(b => ((string)b.Content).Contains("Preview agent update prompt"))); Pump();
            foreach (var language in new[] { "ru", "ja", "en" })
            {
                Task.Run(() => SetLanguage(language)).Wait();
                Pump();
                var texts = Find<Button>(window).Select(b => (string)b.Content).ToList();
                Expect(window.Title == L.T("update.title") && texts.Contains(L.T("update.whatsNew") + " ↗") && texts.Contains(L.T("update.copyPrompt"))
                    && texts.Contains(L.T("update.skip")) && texts.Contains(L.T("update.close")) && texts.Contains("▾ " + L.T("update.previewPrompt"))
                    && Find<TextBlock>(window).Any(t => t.Text == L.T("update.message", ("latest", "v2.6.1"))),
                    $"the open card switches to {language}: {window.Title} | {string.Join(" | ", texts)}");
                Expect(Find<TextBox>(window).Single().IsVisible, "an opened prompt stays open in the new language");
                Near(window.Left + window.ActualWidth, right, $"{language}: the card keeps its right edge");
                Near(window.Top + window.ActualHeight, bottom, $"{language}: the card keeps its bottom edge");
            }
        }
        finally { window.Close(); }
        Expect(Subscribers() == 0, "a closed card no longer listens for language changes");
        Console.WriteLine("PASS: an open update card follows the interface language and keeps its corner");
    }

    private static int Subscribers() => ((EventHandler)typeof(L).GetField(nameof(L.Changed), BindingFlags.Static | BindingFlags.NonPublic)
        .GetValue(null))?.GetInvocationList().Count(h => h.Target is UpdateNoticeWindow) ?? 0;

    private static void Near(double actual, double expected, string what) => Expect(Math.Abs(actual - expected) <= 1, $"{what} ({actual:0.0}, not {expected:0.0})");

    private static double Wanted(Button button)
    {
        var label = new TextBlock { Text = (string)button.Content, FontFamily = button.FontFamily, FontSize = button.FontSize, FontWeight = button.FontWeight };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return label.DesiredSize.Width;
    }

    private static void CheckOnlyWhileMcpIsOn()
    {
        var owner = new Window { Width = 10, Height = 10, Left = -5000, ShowInTaskbar = false, ShowActivated = false };
        var hwnd = new WindowInteropHelper(owner).EnsureHandle();
        var disabled = Environment.GetEnvironmentVariable(UpdateChecker.DisableEnvVar);
        var prevConfigPath = RvtMcpConfig.ConfigFilePathOverride;
        var tempConfigDir = Path.Combine(Path.GetTempPath(), "rvtmcp-update-notice-" + Guid.NewGuid().ToString("N"));
        var tempConfigPath = Path.Combine(tempConfigDir, "rvtmcp.config.json");
        try
        {
            RvtMcpConfig.ConfigFilePathOverride = tempConfigPath;
            Environment.SetEnvironmentVariable(UpdateChecker.DisableEnvVar, null);
            Expect(UpdateChecker.InteractiveCheckInterval == TimeSpan.FromHours(4), "interactive update check interval is 4 hours");

            // Off when Revit starts, for whatever reason: no request and no card, also from History or Reports.
            var session = new Session(hwnd);
            session.Idle(false, 5); session.Notice.TriggerFromUi(false);
            Expect(session.Checks == 0 && !session.Shown, "MCP off must not check for updates or show the card");
            // Switched on later in the same session: from now on rvt-mcp is in use.
            session.Idle(true);
            Expect(session.Checks == 1 && !session.Shown, "switching MCP on starts the check");
            session.Answer(Info()); session.Idle(true);
            Expect(session.Shown, "a newer release is shown while MCP is on");
            session.CloseCard(); session.Idle(true, 5); session.Notice.TriggerFromUi(true); session.Idle(true, 5);
            Expect(session.Checks == 1 && !session.Shown, "the card is shown once per session");

            // Switched off while the answer is on its way.
            session = new Session(hwnd);
            session.Idle(true); session.Answer(Info()); session.Idle(false, 5);
            Expect(session.Checks == 1 && !session.Shown, "an answer that arrives after MCP was switched off is not shown");
            session.Idle(true);
            Expect(session.Shown, "it is shown when MCP is on again");
            session.CloseCard();

            // History and Reports ask again only while MCP is on.
            session = new Session(hwnd);
            session.Idle(true); session.Answer(null); session.Idle(true);
            session.Notice.TriggerFromUi(false);
            Expect(session.Checks == 1, "opening History with MCP off must not check");
            session.Notice.TriggerFromUi(true);
            Expect(session.Checks == 2 && session.LastInterval == UpdateChecker.InteractiveCheckInterval, "opening History with MCP on checks with the short cooldown");

            session = new Session(hwnd);
            session.Idle(true); session.Answer(Info(skipped: true)); session.Idle(true, 3);
            Expect(!session.Shown, "a skipped version is not shown");

            Environment.SetEnvironmentVariable(UpdateChecker.DisableEnvVar, "1");
            session = new Session(hwnd);
            session.Idle(true, 5); session.Notice.TriggerFromUi(true);
            Expect(session.Checks == 0, "the environment variable turns the check off");

            Environment.SetEnvironmentVariable(UpdateChecker.DisableEnvVar, null);
            Directory.CreateDirectory(tempConfigDir);
            File.WriteAllText(tempConfigPath, "{\"disableUpdateCheck\": true}");
            session = new Session(hwnd);
            session.Idle(true, 5); session.Notice.TriggerFromUi(true);
            Expect(session.Checks == 0, "disableUpdateCheck in rvtmcp.config.json turns the check off");

            Environment.SetEnvironmentVariable(UpdateChecker.DisableEnvVar, "0");
            session = new Session(hwnd);
            session.Idle(true);
            Expect(session.Checks == 1, "BIMWRIGHT_DISABLE_UPDATE_CHECK=0 overrides disableUpdateCheck in JSON");
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateChecker.DisableEnvVar, disabled);
            RvtMcpConfig.ConfigFilePathOverride = prevConfigPath;
            try { if (Directory.Exists(tempConfigDir)) Directory.Delete(tempConfigDir, true); } catch { }
            owner.Close();
        }
        Console.WriteLine("PASS: the update check and its card only run while MCP is on");
    }

    /// <summary>One Revit session with a check that answers when the test says so.</summary>
    private sealed class Session
    {
        private readonly IntPtr _owner;
        private TaskCompletionSource<UpdateInfo> _answer;

        internal Session(IntPtr owner)
        {
            _owner = owner;
            Notice = new UpdateNoticeCoordinator(null, interval =>
            {
                Checks++; LastInterval = interval;
                _answer = new TaskCompletionSource<UpdateInfo>();
                return _answer.Task;
            });
        }

        internal UpdateNoticeCoordinator Notice { get; }
        internal int Checks { get; private set; }
        internal TimeSpan LastInterval { get; private set; }
        internal bool Shown => Card?.IsVisible == true;
        internal void Answer(UpdateInfo info) => _answer.SetResult(info);
        internal void CloseCard() => Card.Close();
        internal void Idle(bool mcpRunning, int times = 1) { for (var i = 0; i < times; i++) Notice.OnIdling(_owner, mcpRunning); }
        private UpdateNoticeWindow Card => (UpdateNoticeWindow)typeof(UpdateNoticeCoordinator)
            .GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Notice);
    }

    private static void SetLanguage(string language) => L.InitializeForTests(StringTable.Build(language,
        EmbeddedCatalog.Load(typeof(UpdateNoticeChecks).Assembly, "en"), EmbeddedCatalog.Load(typeof(UpdateNoticeChecks).Assembly, language), null));

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var below in Find<T>(child)) yield return below;
        }
    }

    private static void Click(Button button) => typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(button, null);
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Expect(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); }
}
