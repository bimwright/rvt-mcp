using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RvtMcp.Plugin.Views.Toast;

internal static class RecentActivityVisualTests
{
    internal static void Run()
    {
        CheckIntentAndSmoothMotion();
        CheckLiveUpdatesAndInterruptedLeave();
        CheckReducedMotionAndCleanup();
        CheckAnimationCleanup();
        CheckStationaryMoveAndStatus();
        CheckCompactBorderedCards();
        CheckAllCallsScrollingAndVirtualization();
        CheckScrollbarMotionAndReducedMotion();
        CheckAgentTitlePidAndPause();
        CheckHeadingCountsOneCallInTheSingular();
    }

    private static void CheckHeadingCountsOneCallInTheSingular()
    {
        var panel = new ToastActivityPanel(() => false);
        var heading = Field<TextBlock>(panel, "_heading");
        panel.SetEntries(ToastActivityLog.Freeze(new[] { new ToastActivityEntry("Get Document Info", "2 loaded models", true, 90) }));
        if (heading.Text != "Activity · 1 call")
            throw new Exception("One call must read in the singular: " + heading.Text);
        panel.SetEntries(ToastActivityLog.Freeze(new[]
        {
            new ToastActivityEntry("Get Document Info", "2 loaded models", true, 90),
            new ToastActivityEntry("Find Items", "24 matching items", true, 830)
        }));
        if (heading.Text != "Activity · 2 calls")
            throw new Exception("Two calls must read in the plural: " + heading.Text);
        Console.WriteLine("PASS: the activity heading reads 1 call in the singular and 2 calls in the plural");
    }

    /// <summary>
    /// Title "Revit 2027 · Claude", plus " · PID n" from a deliberate hover until the pointer leaves (also with
    /// branding off): the agent follows the latest call, and the expanded card's pause button pauses without
    /// opening History.
    /// </summary>
    private static void CheckAgentTitlePidAndPause()
    {
        var cursor = new Point(10, 10);
        var clicks = 0; var pauses = 0; var paused = false; var settingsOpens = 0;
        var window = new McpToastWindow(Snapshot(), null, null, _ => clicks++, null, null,
            () => cursor, () => true, "Revit 2027 · Claude", () => paused, value => { pauses++; paused = value; return paused; },
            onOpenSettings: () => settingsOpens++);
        try
        {
            window.SetShowBranding(false);
            window.CapturePointerBaseline();
            window.SetPosition(50, 50); window.Show(); window.PlayEnterAnimation();
            Pump(350);
            var title = Field<TextBlock>(window, "_titleText");
            var pid = Field<SolidColorBrush>(window, "_pidBrush");
            int processId;
            using (var process = Process.GetCurrentProcess()) processId = process.Id;
            if (Program.PlainText(title) != "Revit 2027 · Claude" || pid.Opacity != 0
                || (string)title.ToolTip != "Revit 2027 · Claude · PID " + processId)
                throw new Exception("The title must name the app and agent, with the PID in the tooltip only: " + Program.PlainText(title));
            var compactAt = title.TranslatePoint(new Point(0, 0), window);

            Raise(window, Mouse.MouseEnterEvent); // stationary pointer under a new card
            Pump(250);
            if (pid.Opacity != 0)
                throw new Exception("A stationary pointer revealed the PID.");
            var mark = Field<ToastStatusMark>(window, "_mark");
            for (var i = 0; i < 100 && mark.IsPlaying; i++) Pump(20); // a new card rests once its mark is written
            cursor = new Point(24, 10); Raise(window, Mouse.MouseEnterEvent);
            var fade = Sample(() => pid.Opacity, () => pid.Opacity == 1 && !pid.HasAnimatedProperties);
            AssertGradual(fade, 0, 1, "PID reveal");
            window.UpdateLayout();
            if ((title.TranslatePoint(new Point(0, 0), window) - compactAt).Length > .1
                || Program.PlainText(title) != "Revit 2027 · Claude · PID " + processId)
                throw new Exception("A deliberate hover must add the PID without moving the title: " + Program.PlainText(title));

            var row = Field<Border>(window, "_detailsRow");
            Sample(() => row.Height, () => row.Height > 0 && !row.HasAnimatedProperties);
            var footer = Field<Grid>(window, "_detailsFooterRow");
            var pause = Field<Border>(window, "_snoozeButton");
            var settings = Field<Border>(window, "_settingsButton");
            var settingsGlyph = Field<TextBlock>(window, "_settingsGlyph");
            window.UpdateLayout();
            var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
            if (footer.Visibility != Visibility.Visible
                || pause.Visibility != Visibility.Visible || pause.ActualHeight <= 0
                || settings.Visibility != Visibility.Visible || settings.ActualHeight <= 0 || settings.ActualWidth <= 0
                || row.Height < panel.ActualHeight + footer.ActualHeight)
                throw new Exception("The expanded card must show the whole footer row (pause + settings) below the recent results.");
            if (pause.HorizontalAlignment != HorizontalAlignment.Left || settings.HorizontalAlignment != HorizontalAlignment.Right)
                throw new Exception("Pause must align left and Settings must align right in the expanded footer.");
            var pauseLeft = pause.TranslatePoint(new Point(0, 0), footer).X;
            var pauseRight = pauseLeft + pause.ActualWidth;
            var settingsLeft = settings.TranslatePoint(new Point(0, 0), footer).X;
            var settingsRight = settingsLeft + settings.ActualWidth;
            if (pauseLeft > 1.0 || pauseRight >= settingsLeft || Math.Abs(footer.ActualWidth - settingsRight) > 1.0)
                throw new Exception($"Expected pause on left [{pauseLeft:0.#}..{pauseRight:0.#}] and settings on right [{settingsLeft:0.#}..{settingsRight:0.#}] within footer width {footer.ActualWidth:0.#}.");
            if (settingsGlyph.Text != "\uE713" || (string)settings.ToolTip != "Settings · Toast")
                throw new Exception($"Unexpected settings glyph '{settingsGlyph.Text}' or tooltip '{settings.ToolTip}'.");

            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            pause.RaiseEvent(click);
            var label = Field<System.Windows.Documents.Run>(window, "_pauseText");
            if (!click.Handled || pauses != 1 || !paused || clicks != 0 || settingsOpens != 0)
                throw new Exception("The pause button must pause once and must not open History or Settings.");
            if (!label.Text.Contains("Resume") || row.Visibility != Visibility.Visible || !window.IsVisible)
                throw new Exception("After pausing, the card must stay open and offer Resume: " + label.Text);
            var undo = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            pause.RaiseEvent(undo);
            if (!undo.Handled || pauses != 2 || paused || !label.Text.Contains("Pause for today") || clicks != 0 || settingsOpens != 0)
                throw new Exception("Resume must undo the pause in place: " + label.Text);

            var settingsClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            settings.RaiseEvent(settingsClick);
            if (!settingsClick.Handled || settingsOpens != 1 || pauses != 2 || clicks != 0
                || row.Visibility != Visibility.Visible || !window.IsVisible)
                throw new Exception("Clicking the settings icon must invoke the Settings callback once while keeping the expanded card open.");

            settings.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            if (!ReferenceEquals(settings.Background, ToastPalette.Light.CloseHoverBackground)
                || !ReferenceEquals(settingsGlyph.Foreground, ToastPalette.Light.Text))
                throw new Exception("Hovering the settings icon must apply the frosted glass hover pill.");
            settings.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            if (!ReferenceEquals(settings.Background, Brushes.Transparent)
                || !ReferenceEquals(settingsGlyph.Foreground, ToastPalette.Light.TextSecondary))
                throw new Exception("Leaving the settings icon must restore its transparent resting state.");

            window.SetDarkTheme(true);
            if (!ReferenceEquals(settingsGlyph.Foreground, ToastPalette.Dark.TextSecondary))
                throw new Exception("Switching to dark theme must re-theme the settings icon.");
            window.SetDarkTheme(false);
            if (!ReferenceEquals(settingsGlyph.Foreground, ToastPalette.Light.TextSecondary))
                throw new Exception("Switching back to light theme must re-theme the settings icon.");

            window.SetIdentityTitle("Revit 2027 · Codex");
            if (Program.PlainText(title) != "Revit 2027 · Codex · PID " + processId)
                throw new Exception("An update from another agent must rename the title.");
            window.SetIdentityTitle(null);
            if (Program.PlainText(title) != "Revit · PID " + processId)
                throw new Exception("No identity must fall back to the app name.");

            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent);
            Sample(() => pid.Opacity, () => pid.Opacity == 0 && !pid.HasAnimatedProperties);
            if (Program.PlainText(title) != "Revit")
                throw new Exception("The hidden PID must not take room from the app name: " + Program.PlainText(title));
        }
        finally { window.CloseImmediate(); }
        if (window.HasAnimatedProperties || Field<SolidColorBrush>(window, "_pidBrush").HasAnimatedProperties)
            throw new Exception("Close retained PID animation clocks.");

        var plain = new McpToastWindow(Snapshot(), null, null, null, null, null, () => new Point(10, 10), () => true);
        try
        {
            if (Field<Border>(plain, "_snoozeButton").Visibility != Visibility.Collapsed
                || Field<Border>(plain, "_settingsButton").Visibility != Visibility.Collapsed
                || Field<Grid>(plain, "_detailsFooterRow").Visibility != Visibility.Collapsed)
                throw new Exception("A card without pause or settings handlers must hide the entire footer row.");
        }
        finally { plain.CloseImmediate(); }

        var settingsOnly = new McpToastWindow(Snapshot(), null, null, null, null, null, () => new Point(10, 10), () => true,
            onOpenSettings: () => { });
        try
        {
            if (Field<Border>(settingsOnly, "_snoozeButton").Visibility != Visibility.Collapsed
                || Field<Border>(settingsOnly, "_settingsButton").Visibility != Visibility.Visible
                || Field<Grid>(settingsOnly, "_detailsFooterRow").Visibility != Visibility.Visible)
                throw new Exception("A card with only a settings handler must keep the footer row and settings icon visible.");
        }
        finally { settingsOnly.CloseImmediate(); }
        Console.WriteLine("PASS: agent in the title, PID fades in on deliberate hover without moving the title, expanded left pause + right settings footer");
    }

    private static ActivitySnapshot Snapshot(string newest = "Hide Items") => new ActivitySnapshot(
        1, false, 4, 1, 0, newest, "Hidden 24 items", true, true,
        recentEntries: Array.AsReadOnly(new[]
        {
            new ToastActivityEntry("Get Document Info", "2 loaded models", true, 90),
            new ToastActivityEntry("Send Code", "Compile error: missing return value", false, 123),
            new ToastActivityEntry("Find Items", "24 matching items", true, 830),
            new ToastActivityEntry("Select Items By Search", "Selected 12 items", true, 250),
            new ToastActivityEntry(newest, "Hidden 24 items", true, 325)
        }));

    private static void CheckIntentAndSmoothMotion()
    {
        var cursor = new Point(10, 10);
        var clicks = 0;
        var window = new McpToastWindow(Snapshot(), null, null, _ => clicks++, null, null,
            () => cursor, () => true);
        try
        {
            window.SetShowBranding(false);
            window.CapturePointerBaseline();
            window.SetPosition(50, 50); window.Show(); window.PlayEnterAnimation();
            Pump(350);
            var row = Field<Border>(window, "_detailsRow");
            var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
            var width = window.ActualWidth;
            var compactHeight = window.ActualHeight;
            var sizeChanges = 0;
            window.SizeChanged += (_, __) => sizeChanges++;
            Raise(window, Mouse.MouseEnterEvent); // card under a stationary cursor
            Pump(250);
            if (row.Visibility != Visibility.Collapsed)
                throw new Exception("A stationary pointer exposed recent activity.");

            cursor = new Point(20, 10); Raise(window, Mouse.MouseEnterEvent);
            Pump(40, DispatcherPriority.Send);
            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent);
            Pump(250);
            if (row.Visibility != Visibility.Collapsed)
                throw new Exception("A quick pointer pass flashed recent activity.");

            cursor = new Point(24, 10); Raise(window, Mouse.MouseEnterEvent);
            Pump(80, DispatcherPriority.Send);
            if (row.Height != 0)
                throw new Exception("Recent activity did not wait for the intent delay.");
            var openHeight = new List<double>();
            var openOpacity = Sample(() =>
            {
                openHeight.Add(row.Height);
                return panel.Opacity;
            }, () => row.Height > 0 && !row.HasAnimatedProperties && panel.Opacity >= 0.99 && !panel.HasAnimatedProperties);
            var expanded = row.Height;
            AssertGradual(openOpacity, 0, 1, "Details fade-in");
            AssertGradual(openHeight, 0, expanded, "Details height morph-in");
            window.UpdateLayout();
            if (panel.Entries.Count != 5 || panel.Opacity != 1 || expanded <= 30
                || window.ActualHeight <= compactHeight + 30 || Math.Abs(window.ActualWidth - width) > .1)
                throw new Exception("Details must expand vertically, show five outcomes, and work with branding off.");
            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            row.RaiseEvent(click);
            if (!click.Handled || clicks != 0)
                throw new Exception("Reading the detail panel invoked the card dismiss action.");

            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent);
            Pump(40, DispatcherPriority.Send);
            if (Math.Abs(row.Height - expanded) > .1)
                throw new Exception("Leaving must allow a short boundary-crossing grace period.");
            var closeHeight = new List<double>();
            var closeOpacity = Sample(() =>
            {
                closeHeight.Add(row.Height);
                return panel.Opacity;
            }, () => row.Visibility == Visibility.Collapsed && !row.HasAnimatedProperties);
            AssertGradual(closeOpacity, 1, 0, "Details fade-out");
            AssertGradual(closeHeight, expanded, 0, "Details height morph-out");
            window.UpdateLayout();
            if (Math.Abs(window.ActualHeight - compactHeight) > 1 || panel.HasAnimatedProperties || row.HasAnimatedProperties)
                throw new Exception("Collapsed details retained height or animation clocks.");
            if (sizeChanges > 2)
                throw new Exception($"Expand+collapse must resize the layered HWND at most twice (1 open + 1 close), got {sizeChanges}.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: deliberate hover, no quick-pass flash, smooth height morph inside <=2 HWND resizes, fixed width and non-dismissable details");
    }

    private static void CheckLiveUpdatesAndInterruptedLeave()
    {
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(Snapshot(), null, null, null, null, null, () => cursor, () => true);
        try
        {
            window.CapturePointerBaseline(); window.SetPosition(50, 50); window.Show();
            cursor = new Point(20, 10); Raise(window, Mouse.MouseEnterEvent); Pump(600);
            var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
            var row = Field<Border>(window, "_detailsRow");
            var height = row.Height;
            for (var i = 0; i < 20; i++) window.Update(Snapshot("New tool " + i));
            Pump(100);
            if (panel.Entries[panel.Entries.Count - 1].Title != "New tool 19"
                || row.HasAnimatedProperties || Math.Abs(row.Height - height) > .1)
                throw new Exception("A held-open result burst did not refresh without replaying the entrance.");
            var entries = panel.Entries;

            // Re-enter during the grace period: keep the same preview without animation.
            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent); Pump(40, DispatcherPriority.Send);
            cursor = new Point(22, 10); Raise(window, Mouse.MouseEnterEvent); Pump(160);
            if (row.HasAnimatedProperties || !ReferenceEquals(entries, panel.Entries))
                throw new Exception("Boundary re-entry restarted or replaced the preview.");

            // Re-enter during the close fade: reverse smoothly without collapsing or jumping height.
            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent);
            Sample(() => panel.Opacity, () => panel.HasAnimatedProperties && panel.Opacity > 0.05 && panel.Opacity < 0.95);
            cursor = new Point(24, 10); Raise(window, Mouse.MouseEnterEvent);
            if (Math.Abs(row.Height - height) > 1)
                throw new Exception("Reversing a close jumped the panel height.");
            Pump(350);
            if (Math.Abs(row.Height - height) > 1 || panel.Opacity < 0.99 || !ReferenceEquals(entries, panel.Entries))
                throw new Exception("Interrupted close did not restore the current preview.");

            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent); Pump(450);
            cursor = new Point(26, 10); Raise(window, Mouse.MouseEnterEvent); Pump(600);
            if (panel.Entries[panel.Entries.Count - 1].Title != "New tool 19")
                throw new Exception("A new reading session did not take the latest outcomes.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: live held-open updates, boundary grace, continuous close reversal and next-hover refresh");
    }

    private static void CheckReducedMotionAndCleanup()
    {
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(Snapshot(), null, null, null, null, null, () => cursor, () => false);
        try
        {
            window.CapturePointerBaseline(); window.SetPosition(50, 50); window.Show();
            cursor = new Point(20, 10); Raise(window, Mouse.MouseEnterEvent); Pump(250);
            var row = Field<Border>(window, "_detailsRow");
            var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
            var shift = Field<TranslateTransform>(window, "_detailsShift");
            if (row.Height <= 0 || panel.Opacity != 1 || row.HasAnimatedProperties || shift.HasAnimatedProperties)
                throw new Exception("Reduced motion must preserve intent delay but skip expansion animation.");
            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent); Pump(170);
            if (row.Visibility != Visibility.Collapsed || row.HasAnimatedProperties)
                throw new Exception("Reduced motion retained closing animation.");
            cursor = new Point(22, 10); Raise(window, Mouse.MouseEnterEvent);
            window.CloseImmediate(); Pump(300);
            if (Field<DispatcherTimer>(window, "_detailsRevealTimer") != null
                || Field<DispatcherTimer>(window, "_detailsHideTimer") != null
                || row.HasAnimatedProperties || panel.HasAnimatedProperties || shift.HasAnimatedProperties
                || panel.Entries.Count != 0)
                throw new Exception("Close retained preview timers, animation clocks or outcomes.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: reduced motion, pending-reveal cancellation and preview cleanup");
    }

    private static void CheckAnimationCleanup()
    {
        foreach (var closeWhileHiding in new[] { false, true })
        {
            var cursor = new Point(10, 10);
            var window = new McpToastWindow(Snapshot(), null, null, null, null, null,
                () => cursor, () => true);
            try
            {
                window.CapturePointerBaseline(); window.Show();
                cursor = new Point(20, 10); Raise(window, Mouse.MouseEnterEvent);
                var row = Field<Border>(window, "_detailsRow");
                var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
                var shift = Field<TranslateTransform>(window, "_detailsShift");
                Sample(() => panel.Opacity, () => panel.HasAnimatedProperties && row.Height > 0);
                if (closeWhileHiding)
                {
                    Pump(300);
                    cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent);
                    Sample(() => panel.Opacity, () => panel.HasAnimatedProperties);
                }
                window.CloseImmediate(); Pump(300);
                if (row.HasAnimatedProperties || panel.HasAnimatedProperties || shift.HasAnimatedProperties
                    || Field<ActivitySnapshot>(Field<RvtMcp.Plugin.Presentation.Toast.ToastCardViewModel>(window, "_card"), "_snapshot") != null
                    || Field<DispatcherTimer>(window, "_detailsRevealTimer") != null
                    || Field<DispatcherTimer>(window, "_detailsHideTimer") != null)
                    throw new Exception("Close during a detail animation retained clocks, timers or a snapshot.");
            }
            finally { window.CloseImmediate(); }
        }
        Console.WriteLine("PASS: force-close during opening and closing cancels clocks, timers and retained snapshots");
    }

    private static void CheckStationaryMoveAndStatus()
    {
        var cursor = new Point(10, 10);
        var enters = 0;
        var window = new McpToastWindow(Snapshot(), null, null, null, _ => enters++, null,
            () => cursor, () => false);
        try
        {
            window.CapturePointerBaseline(); window.Show(); Raise(window, Mouse.MouseEnterEvent);
            cursor = new Point(12, 10); Raise(window, Mouse.MouseMoveEvent); Pump(250);
            if (enters == 0 || Field<Border>(window, "_detailsRow").Height == 0)
                throw new Exception("First movement on a card under the cursor must pause idle and reveal outcomes.");
        }
        finally { window.CloseImmediate(); }
        var status = new McpToastWindow(new ActivitySnapshot(2, true, 0, 0, 0, "Connected", "Ready", true, false),
            null, null, null, null, null, () => cursor, () => false);
        try
        {
            status.CapturePointerBaseline(); status.Show();
            cursor = new Point(20, 10); Raise(status, Mouse.MouseEnterEvent); Pump(250);
            if (Field<Border>(status, "_detailsRow").Visibility != Visibility.Collapsed)
                throw new Exception("A connection/toggle status exposed an empty activity panel.");
        }
        finally { status.CloseImmediate(); }
        Console.WriteLine("PASS: first actual mouse movement reveals details; status cards stay compact");
    }

    private static void CheckCompactBorderedCards()
    {
        foreach (var count in new[] { 1, 3, 5 })
        {
            var entries = Enumerable.Range(0, count).Select(i => new ToastActivityEntry("Tool " + i,
                string.Concat(Enumerable.Repeat("A long matching outcome with descenders gyp and details. ", 10)), i != 1)).ToArray();
            var snapshot = new ActivitySnapshot(1, false, count, 0, 0, entries[count - 1].Title,
                entries[count - 1].Body, true, false, recentEntries: entries);
            var cursor = new Point(10, 10);
            var window = new McpToastWindow(snapshot, null, null, null, null, null, () => cursor, () => false);
            try
            {
                window.CapturePointerBaseline(); window.SetPosition(50, 50); window.Show(); window.UpdateLayout();
                var compactHeight = window.ActualHeight;
                var width = window.ActualWidth;
                cursor = new Point(20, 10); Raise(window, Mouse.MouseEnterEvent); Pump(300);
                window.UpdateLayout();
                var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
                var list = Field<ListBox>(panel, "_list");
                var viewer = Field<ScrollViewer>(panel, "_scrollViewer");
                if (((StackPanel)panel.Child).Children.Count != 2)
                    throw new Exception("The activity panel must contain only its heading and list, with no scroll/refresh footer.");
                // Dynamic Island expands identity (16) + 3-column dock (41) + up to 3 compact 42 DIP rows (+ optional brand row).
                if (list.Height != Math.Min(3, count) * 42 || window.ActualHeight - compactHeight > 240
                    || Math.Abs(window.ActualWidth - width) > .1)
                    throw new Exception("Bordered activity cards must use compact 42 DIP slots without changing toast width.");
                if (VisibleEntries(list, viewer).Length != Math.Min(3, count))
                    throw new Exception("Compact bordered cards do not fit completely in the viewport.");
                for (var i = Math.Max(0, count - 3); i < count; i++)
                {
                    var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i);
                    var card = VisualChildren<Border>(container).Single(b =>
                        System.Windows.Automation.AutomationProperties.GetName(b) == entries[i].Title);
                    if (card.BorderThickness != new Thickness(1) || card.CornerRadius != new CornerRadius(McpToastTheme.ActivityCardCornerRadius)
                        || card.ActualHeight > 38.1 || card.Margin != new Thickness(16, 0, 0, 4)
                        || !(card.BorderBrush is SolidColorBrush stroke)
                        || stroke.Color != (Color)ColorConverter.ConvertFromString("#D8DEE8"))
                        throw new Exception("Activity entries need a thin rounded neutral border and compact card height.");
                    var body = VisualChildren<TextBlock>(card).Single(t => t.Text == entries[i].Body);
                    var title = VisualChildren<TextBlock>(card).Single(t => t.Text == entries[i].Title);
                    var bodyBottom = body.TransformToAncestor(card).Transform(new Point(0, body.ActualHeight)).Y;
                    if (body.TextWrapping != TextWrapping.NoWrap || body.TextTrimming != TextTrimming.CharacterEllipsis
                        || !Equals(body.ToolTip, entries[i].TooltipText) || body.ActualHeight < 14
                        || bodyBottom > card.ActualHeight - card.BorderThickness.Bottom - card.Padding.Bottom + .1
                        || title.ActualHeight < 15)
                        throw new Exception("Compact cards must show title plus one unclipped result line, with the full outcome in the tooltip.");
                }
            }
            finally { window.CloseImmediate(); }
        }
        Console.WriteLine("PASS: 1/3/5-call cards have 1 DIP rounded borders, 42 DIP slots, unclipped one-line results, no footer and unchanged width");
    }

    private static void CheckAllCallsScrollingAndVirtualization()
    {
        var activity = new ActivityAggregator(now: () => TimeSpan.Zero);
        for (var i = 0; i < 5000; i++)
            activity.RecordResult("Tool " + i, "Result " + i, true, null, true, durationMs: 830);
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(activity.TakeRender().Card, null, null, null, null, null,
            () => cursor, () => true);
        try
        {
            window.CapturePointerBaseline(); window.SetPosition(50, 50); window.Show();
            cursor = new Point(20, 10); Raise(window, Mouse.MouseEnterEvent);
            var stressRow = Field<Border>(window, "_detailsRow");
            var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
            var stressMotion = Sample(() => panel.Opacity, () => stressRow.Height > 0 && panel.Opacity >= 0.99 && !panel.HasAnimatedProperties);
            AssertGradual(stressMotion, 0, 1, "Details fade-in with 5,000 calls");
            Pump(100);
            var row = stressRow;
            var list = Field<ListBox>(panel, "_list");
            var viewer = Field<ScrollViewer>(panel, "_scrollViewer");
            var bar = Field<System.Windows.Controls.Primitives.ScrollBar>(panel, "_verticalBar");
            if (list.Items.Count != 5000 || list.Height != 3 * ToastActivityPanel.EntryHeight
                || Math.Abs(viewer.ViewportHeight - list.Height) > .1
                || viewer.ScrollableHeight <= 0 || Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight) > .1)
                throw new Exception("All calls must be retained with exactly three rows, initially scrolled to the newest.");
            var visible = VisibleEntries(list, viewer);
            if (!visible.SequenceEqual(new[] { "Tool 4997", "Tool 4998", "Tool 4999" }))
                throw new Exception("Newest three entries are not fully visible: " + string.Join(", ", visible));
            var realized = Enumerable.Range(0, list.Items.Count).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) != null);
            if (realized > 16 || !System.Windows.Controls.VirtualizingPanel.GetIsVirtualizing(list))
                throw new Exception("Large activity lists created too many controls: " + realized);
            if (bar == null || Math.Abs(bar.ActualWidth - 8) > .1 || bar.Focusable)
                throw new Exception("Scrollbar must follow the RVT 8 DIP non-focusable pattern.");
            var track = (System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track", bar);
            track.Thumb.ApplyTemplate();
            var thumbBorder = (Border)track.Thumb.Template.FindName("ThumbBorder", track.Thumb);
            if (thumbBorder.CornerRadius != new CornerRadius(4) || thumbBorder.Margin != new Thickness(1)
                || ((SolidColorBrush)track.Thumb.Background).Color != (Color)ColorConverter.ConvertFromString("#CBD5E1"))
                throw new Exception("Scrollbar thumb differs from the RVT ribbon style.");
            if (!VisualChildren<TextBlock>(list).Any(t => t.Text == panel.Entries[4999].LocalTimeText)
                || VisualChildren<TextBlock>(list).Any(t => t.Text == "830 ms" || t.Text == "0.8 s"))
                throw new Exception("Rows must display local HH:mm:ss completion times, not duration.");
            var height = row.Height;
            viewer.ScrollToTop(); Pump(100);
            if (!VisibleEntries(list, viewer).SequenceEqual(new[] { "Tool 0", "Tool 1", "Tool 2" }))
                throw new Exception("Scrolling up did not reach the oldest retained calls.");
            activity.RecordResult("Incoming", "New result", true, null, true);
            window.Update(activity.TakeRender().Card); Pump(100);
            if (panel.Entries.Count != 5001 || panel.Entries[5000].Title != "Incoming"
                || viewer.VerticalOffset != 0 || row.Height != height)
                throw new Exception("Incoming results were not appended while preserving the older-call scroll position.");
            var entries = panel.Entries;
            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent);
            Sample(() => panel.Opacity, () => panel.HasAnimatedProperties && panel.Opacity > 0.05 && panel.Opacity < 0.95);
            cursor = new Point(22, 10); Raise(window, Mouse.MouseEnterEvent); Pump(350);
            if (viewer.VerticalOffset != 0 || !ReferenceEquals(entries, panel.Entries))
                throw new Exception("Close reversal reset the reader to the bottom.");
            cursor = new Point(90, 90); Raise(window, Mouse.MouseLeaveEvent); Pump(450);
            cursor = new Point(24, 10); Raise(window, Mouse.MouseEnterEvent); Pump(650);
            if (panel.Entries.Count != 5001 || panel.Entries[5000].Title != "Incoming"
                || Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight) > .1 || Math.Abs(row.Height - height) > .1)
                throw new Exception("Next hover did not refresh all calls at the same three-row height. row=" + row.Height + " expected=" + height + " offset=" + viewer.VerticalOffset + "/" + viewer.ScrollableHeight + " entries=" + panel.Entries.Count);
            window.CloseImmediate(); Pump(250);
            if (Field<DispatcherTimer>(panel, "_scrollFadeTimer") != null || bar.HasAnimatedProperties
                || panel.Entries.Count != 0 || list.Items.Count != 0)
                throw new Exception("Close retained scrollbar timers, clocks or activity items.");
            Console.WriteLine("PASS: 5,001 retained calls; exactly 3 visible; oldest reachable; virtualized containers="
                + realized + "; RVT 8 DIP rounded overlay scrollbar; local HH:mm:ss; live append/scroll retention/reversal/cleanup");
        }
        finally { window.CloseImmediate(); }
    }

    private static void CheckScrollbarMotionAndReducedMotion()
    {
        foreach (var motion in new[] { true, false })
        {
            var cursor = new Point(10, 10);
            var window = new McpToastWindow(Snapshot(), null, null, null, null, null, () => cursor, () => motion);
            try
            {
                window.CapturePointerBaseline(); window.Show();
                cursor = new Point(20, 10); Raise(window, Mouse.MouseEnterEvent); Pump(600);
                var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
                var bar = Field<System.Windows.Controls.Primitives.ScrollBar>(panel, "_verticalBar");
                panel.StopScrollCue();
                panel.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                    { RoutedEvent = Mouse.PreviewMouseWheelEvent });
                if (motion)
                {
                    var fadeIn = Sample(() => bar.Opacity, () => !bar.HasAnimatedProperties && Math.Abs(bar.Opacity - 1) < .001);
                    AssertGradual(fadeIn, .22, 1, "Scrollbar reveal");
                    typeof(ToastActivityPanel).GetMethod("FadeScrollBar", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(panel, new object[] { false });
                    var fadeOut = Sample(() => bar.Opacity, () => !bar.HasAnimatedProperties && Math.Abs(bar.Opacity - .22) < .001);
                    AssertGradual(fadeOut, 1, .22, "Scrollbar settle");
                }
                else if (bar.Opacity != 1 || bar.HasAnimatedProperties)
                    throw new Exception("Reduced motion must skip scrollbar animations.");
                window.CloseImmediate(); Pump(200);
                if (Field<DispatcherTimer>(panel, "_scrollFadeTimer") != null || bar.HasAnimatedProperties)
                    throw new Exception("Closing retained a scrollbar timer or fade clock.");
            }
            finally { window.CloseImmediate(); }
        }
        Console.WriteLine("PASS: RVT-style 160 ms scrollbar fades have intermediate frames, settle at 0.22, respect reduced motion and clean up");
    }

    private static string[] VisibleEntries(ListBox list, ScrollViewer viewer) => Enumerable.Range(0, list.Items.Count)
        .Select(i => list.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem)
        .Where(item => item != null && item.TransformToAncestor(viewer).Transform(new Point()).Y >= -.1
            && item.TransformToAncestor(viewer).Transform(new Point()).Y + item.ActualHeight <= viewer.ActualHeight + .1)
        .Select(item => ((ToastActivityEntry)item.DataContext).Title).ToArray();

    private static IEnumerable<T> VisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in VisualChildren<T>(child)) yield return nested;
        }
    }

    private static List<double> Sample(Func<double> read, Func<bool> done)
    {
        var values = new List<double> { read() };
        if (!done())
        {
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            EventHandler rendered = (_, __) =>
            {
                values.Add(read());
                if (done()) frame.Continue = false;
            };
            timeout.Tick += (_, __) => frame.Continue = false;
            CompositionTarget.Rendering += rendered;
            try { timeout.Start(); Dispatcher.PushFrame(frame); }
            finally { timeout.Stop(); CompositionTarget.Rendering -= rendered; }
        }
        if (!done()) throw new Exception("Detail animation did not settle within two seconds.");
        values.Add(read()); return values;
    }

    private static void AssertGradual(List<double> values, double from, double to, string label)
    {
        var sign = Math.Sign(to - from);
        var margin = Math.Max(.02, Math.Abs(to - from) * .03);
        if (!values.Any(v => Math.Abs(v - from) > margin && Math.Abs(v - to) > margin))
            throw new Exception(label + " jumped without intermediate frames: " + string.Join(", ", values));
        for (var i = 1; i < values.Count; i++)
            if ((values[i] - values[i - 1]) * sign < -.1 || values[i] < Math.Min(from, to) - .1
                || values[i] > Math.Max(from, to) + .1)
                throw new Exception(label + " moved backwards or overshot.");
        Console.WriteLine("MOTION: " + label + "; samples=" + values.Count + "; intermediate="
            + values.Count(v => Math.Abs(v - from) > margin && Math.Abs(v - to) > margin)
            + "; monotonic, no overshoot, endpoints settled");
    }

    private static T Field<T>(object owner, string name) => (T)owner.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
    private static void Raise(McpToastWindow window, RoutedEvent kind) => window.RaiseEvent(
        new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = kind });
    /// <summary>
    /// Pass Send for a wait that must end inside the card's hover delays (120 and 140 ms, Input priority): on a busy
    /// machine both timers can be overdue at once, and Send is handled first.
    /// </summary>
    private static void Pump(int milliseconds, DispatcherPriority priority = DispatcherPriority.Background)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(priority) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
}
