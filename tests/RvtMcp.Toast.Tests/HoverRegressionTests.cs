using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RvtMcp.Plugin.Views.Toast;

internal static class HoverRegressionTests
{
    internal static void Run()
    {
        CheckStationaryThenFirstMove();
        CheckSamePixelMouseLeaveCollapsesExpandedCard();
        CheckShadowMarginIsNotHitTestable();
        CheckMissedMouseLeaveReconcilesWhenCursorOutsideCard();
        CheckHoverAnswersWhileTheUiThreadIsBusy(motion: true);
        CheckHoverAnswersWhileTheUiThreadIsBusy(motion: false);
    }

    private static void CheckStationaryThenFirstMove()
    {
        var now = TimeSpan.Zero;
        var activity = new ActivityAggregator(() => 2, () => now);
        activity.RecordResult("Query", "Done", true, null, true);
        var snapshot = activity.TakeRender().Card;
        var cursor = new Point(100, 200);
        var entered = 0;
        var window = new McpToastWindow(snapshot, null, null, null,
            id => { entered++; activity.PointerEntered(id); }, activity.PointerLeft,
            () => cursor, () => false);
        try
        {
            window.CapturePointerBaseline();
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = Mouse.MouseEnterEvent });
            if (entered != 0) throw new Exception("Stationary entry must not pause idle.");
            now = TimeSpan.FromSeconds(1);
            cursor = new Point(101, 200);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = Mouse.MouseMoveEvent });
            now = TimeSpan.FromSeconds(3);
            activity.Tick(true);
            if (entered == 0 || activity.TakeRender().Phase != ActivityCardPhase.Visible)
                throw new Exception("First real move under an existing card must pause idle; card expired while reading.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: first real movement after stationary entry pauses idle through the actual WPF event path");
    }

    private static void CheckSamePixelMouseLeaveCollapsesExpandedCard()
    {
        var activity = new ActivityAggregator(() => 60);
        activity.RecordResult("List Rooms", "Done", true, null, true);
        var snapshot = activity.TakeRender().Card;
        var cursor = new Point(100, 200);
        var leftCount = 0;
        var window = new McpToastWindow(snapshot, null, null, null,
            id => activity.PointerEntered(id),
            id => { leftCount++; activity.PointerLeft(id); },
            () => cursor, () => false);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(120, 120);
            window.Show();
            cursor = new Point(180, 160);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            Pump(250);
            if (!window.HasExpandedRows)
                throw new Exception("Hover must expand the activity card before testing leave.");

            // Simulate Windows delivering WM_MOUSEMOVE right after the live GetCursorPos() already crossed out
            // of the card, followed immediately by WM_MOUSELEAVE at the exact same GetCursorPos() coordinates.
            cursor = new Point(600, 600);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent });
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            Pump(200);
            if (leftCount == 0 || window.HasExpandedRows)
                throw new Exception($"Same-pixel MouseLeave must still collapse the expanded card and notify host (leftCount={leftCount}, expanded={window.HasExpandedRows}).");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: same-pixel MouseLeave after final MouseMove still collapses expanded toast cleanly");
    }

    private static void CheckShadowMarginIsNotHitTestable()
    {
        var activity = new ActivityAggregator(() => 60);
        activity.RecordResult("List Rooms", "Done", true, null, true);
        var snapshot = activity.TakeRender().Card;
        var window = new McpToastWindow(snapshot, null, null, null, null, null, () => new Point(0, 0), () => false);
        try
        {
            window.SetPosition(100, 100);
            window.Show();
            window.UpdateLayout();
            var root = (Border)typeof(McpToastWindow)
                .GetField("_root", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(window);
            var marginHit = VisualTreeHelper.HitTest(window, new Point(4, 4));
            if (marginHit != null)
                throw new Exception("Transparent shadow margin outside _root must not be hit-testable.");
            var bottomMarginHit = VisualTreeHelper.HitTest(window, new Point(window.ActualWidth / 2, window.ActualHeight - 4));
            if (bottomMarginHit != null)
                throw new Exception("Bottom shadow margin below _root must not extend the hover hit zone.");
            var cardPoint = root.TranslatePoint(new Point(root.ActualWidth / 2, root.ActualHeight / 2), window);
            var cardHit = VisualTreeHelper.HitTest(window, cardPoint);
            if (cardHit == null)
                throw new Exception("Visible glass card body (_root) must remain hit-testable.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: transparent shadow margin is non-hit-testable while visible glass card remains hit-testable");
    }

    private static void CheckMissedMouseLeaveReconcilesWhenCursorOutsideCard()
    {
        var activity = new ActivityAggregator(() => 60);
        activity.RecordResult("List Rooms", "Done", true, null, true);
        var snapshot = activity.TakeRender().Card;
        var cursor = new Point(100, 200);
        var leftCount = 0;
        var window = new McpToastWindow(snapshot, null, null, null,
            id => activity.PointerEntered(id),
            id => { leftCount++; activity.PointerLeft(id); },
            () => cursor, () => false);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(120, 120);
            window.Show();
            window.UpdateLayout();
            var root = (Border)typeof(McpToastWindow)
                .GetField("_root", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(window);
            var insidePx = root.PointToScreen(new Point(root.ActualWidth / 2, root.ActualHeight / 2));
            cursor = insidePx;
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            Pump(250);
            if (!window.HasExpandedRows)
                throw new Exception("Card must be expanded before testing outside reconciliation.");

            // Cursor still inside _root: reconciliation must keep the card expanded.
            window.ReconcilePointerOutside(forceForTests: true);
            Pump(180);
            if (!window.HasExpandedRows || leftCount != 0)
                throw new Exception("ReconcilePointerOutside must not collapse while cursor is still inside _root.");

            // Cursor leaves _root without Windows delivering WM_MOUSELEAVE (e.g. ToolTip / external overlay).
            var bottomRightPx = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
            cursor = new Point(bottomRightPx.X + 40, bottomRightPx.Y + 40);
            window.ReconcilePointerOutside(forceForTests: true);
            Pump(200);
            if (window.HasExpandedRows || leftCount != 1)
                throw new Exception($"ReconcilePointerOutside must collapse when cursor left _root without MouseLeave (expanded={window.HasExpandedRows}, leftCount={leftCount}).");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: missed WM_MOUSELEAVE self-heals via ReconcilePointerOutside when cursor leaves _root");
    }

    /// <summary>
    /// A busy host never lets its dispatcher go idle. The hover delays must still elapse then: at the default
    /// Background priority they waited for an idle moment, and the card opened seconds after the pointer arrived.
    /// </summary>
    private static void CheckHoverAnswersWhileTheUiThreadIsBusy(bool motion)
    {
        var activity = new ActivityAggregator(() => 60);
        activity.RecordResult("List Rooms", "Done", true, null, true);
        var cursor = new Point(100, 200);
        var window = new McpToastWindow(activity.TakeRender().Card, null, null, null, null, null, () => cursor, () => motion);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(120, 120);
            window.Show();
            Pump(300);
            cursor = new Point(180, 160);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            if (!HappensWhileBusy(() => window.HasExpandedRows))
                throw new Exception($"Hover did not open the card while the UI thread was busy (motion={motion}).");
            cursor = new Point(600, 600);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            if (!HappensWhileBusy(() => !window.HasExpandedRows))
                throw new Exception($"Leaving did not close the card while the UI thread was busy (motion={motion}).");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine($"PASS: hover opens and leaving closes the card while the UI thread stays busy (motion={motion})");
    }

    /// <summary>Waits for a state while work above Background priority is always queued.</summary>
    private static bool HappensWhileBusy(Func<bool> condition)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var clock = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var happened = false;
        Action work = null;
        work = () =>
        {
            happened = condition();
            if (happened || clock.ElapsedMilliseconds > 3000) frame.Continue = false;
            else dispatcher.BeginInvoke(DispatcherPriority.Input, work);
        };
        dispatcher.BeginInvoke(DispatcherPriority.Input, work);
        Dispatcher.PushFrame(frame);
        return happened;
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
