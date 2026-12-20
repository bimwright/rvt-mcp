using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using RvtMcp.Plugin.Presentation.Toast;
using RvtMcp.Plugin.Views.Toast;

/// <summary>
/// What reaches the manager from outside a render: the owner window, the work area, display events and the burst timer.
/// </summary>
internal static class ManagerEventTests
{
    internal static void Run()
    {
        CheckDisplayChangeReachesTheToastThread();
        CheckCardFollowsOwnerAndWorkArea();
        CheckLateDrawFailureIsContained();
    }

    /// <summary>SystemEvents may call from its own thread; the placement cache is only touched on the toast thread.</summary>
    private static void CheckDisplayChangeReachesTheToastThread()
    {
        var activity = new ActivityAggregator();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false);
        var handler = DisplayHandler(manager);
        void Fill()
        {
            SetField(manager, "_cachedMonitorsPx", new[] { new ToastBounds(0, 0, 100, 100) });
            SetField(manager, "_lastPosWindow", Field<McpToastWindow>(manager, "_window"));
        }
        bool Filled() => Field<object>(manager, "_cachedMonitorsPx") != null && Field<object>(manager, "_lastPosWindow") != null;
        bool Empty() => Field<object>(manager, "_cachedMonitorsPx") == null && Field<object>(manager, "_lastPosWindow") == null;
        try
        {
            if (activity.RecordResult("List Rooms", "Done", true, null, true)) manager.Render();

            Fill();
            OnOtherThread(() => handler(null, EventArgs.Empty));
            Expect(Filled(), "a display change changed the placement cache on the event's thread");
            // Above the manager's own Background timer, which would place the card and fill the cache again.
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            Expect(Empty(), "a display change from another thread did not clear the placement cache on the toast thread");

            Fill();
            handler(null, EventArgs.Empty);
            Expect(Empty(), "a display change on the toast thread must clear the placement cache at once");
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }

        // A toast thread that has already ended: the event is ignored.
        McpToastManager ended = null;
        OnOtherThread(() =>
        {
            ended = new McpToastManager(Dispatcher.CurrentDispatcher, new ActivityAggregator());
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        try
        {
            SetField(ended, "_cachedMonitorsPx", new[] { new ToastBounds(0, 0, 100, 100) });
            DisplayHandler(ended)(null, EventArgs.Empty);
            Expect(Field<object>(ended, "_cachedMonitorsPx") != null, "a display change after the toast thread ended must be ignored");
        }
        finally { ended.Dispose(); }
        Console.WriteLine("PASS: a display change clears the placement cache on the toast thread only");
    }

    /// <summary>The card follows the owner window, and a work area that changes without a display event.</summary>
    private static void CheckCardFollowsOwnerAndWorkArea()
    {
        // Stands in for Revit's main window. Everything below stays on a 1024x768 screen.
        var owner = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Left = SystemParameters.WorkArea.Left + 40, Top = SystemParameters.WorkArea.Top + 40, Width = 500, Height = 300
        };
        owner.Show();
        var activity = new ActivityAggregator(() => 60);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
            cursorPosition: () => new Point(-999, -999));
        try
        {
            var handle = new WindowInteropHelper(owner).Handle;
            manager.SetOwnerHandle(handle);
            if (activity.RecordResult("List Rooms", "Done", true, null, true)) manager.Render();
            var window = Field<McpToastWindow>(manager, "_window");
            Point At() => window.TryGetWindowDeviceRect(out var topLeft, out _) ? topLeft : default(Point);
            Pump(250);

            var before = At();
            GetWindowRect(handle, out var rect);
            SetWindowPos(handle, IntPtr.Zero, rect.Left + 120, rect.Top + 80, 0, 0, 0x0001 | 0x0004 | 0x0010); // no size, z-order or focus change
            WaitUntil(() => Math.Abs(At().X - before.X - 120) <= 1 && Math.Abs(At().Y - before.Y - 80) <= 1,
                "the card did not follow its owner window");

            // The state left behind when a bar docked at the left of every monitor is hidden: the card stands beside
            // it and the remembered work areas still leave it out. Windows raises no display event for that.
            const int bar = 400;
            var home = At();
            var monitors = Field<IReadOnlyList<ToastBounds>>(manager, "_cachedMonitorsPx");
            SetField(manager, "_cachedMonitorsPx",
                monitors.Select(m => new ToastBounds(m.Left + bar, m.Top, m.Width - bar, m.Height)).ToArray());
            SetField(manager, "_lastTargetLeftPx", (int)home.X + bar);
            window.SetPositionPixels((int)home.X + bar, (int)home.Y);
            Expect(At().X == home.X + bar, "the fixture could not place the card beside the docked bar");
            WaitUntil(() => At() == home, "the card stayed in the old work area after it changed without a display event");

            // Reading every monitor on each tick is what the cache avoids.
            monitors = Field<IReadOnlyList<ToastBounds>>(manager, "_cachedMonitorsPx");
            Pump(250);
            Expect(monitors != null && ReferenceEquals(monitors, Field<IReadOnlyList<ToastBounds>>(manager, "_cachedMonitorsPx")),
                "an unchanged work area must keep the cached monitors");
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); owner.Close(); }
        Console.WriteLine("PASS: the card follows its owner window and a work area that changes without a display event");
    }

    /// <summary>The last redraw of a burst runs from a timer: a failure there is logged and never reaches Revit's dispatcher.</summary>
    private static void CheckLateDrawFailureIsContained()
    {
        const string marker = "fixture draw failure";
        var activity = new ActivityAggregator(() => 60);
        var log = new List<string>();
        var fail = false;
        var failures = 0;
        Exception escaped = null;
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false, log: log.Add,
            instanceIdentity: () =>
            {
                if (!fail) return null;
                failures++;
                throw new InvalidOperationException(marker);
            });
        void Add(string title)
        {
            if (activity.RecordResult(title, "Done", true, null, true)) manager.ScheduleRender();
        }
        DispatcherUnhandledExceptionEventHandler onUnhandled = (_, e) => { escaped = e.Exception; e.Handled = true; };
        Dispatcher.CurrentDispatcher.UnhandledException += onUnhandled;
        try
        {
            Add("List Rooms");
            // As if the card was drawn a moment ago, however slow this machine is: the next result waits for the timer.
            SetField(manager, "_lastRenderTimestamp", Stopwatch.GetTimestamp() + Stopwatch.Frequency);
            Add("List Levels");
            Expect(Field<bool>(manager, "_burstRenderPending"), "the second result was not held for the burst timer");
            fail = true;
            WaitUntil(() => failures > 0, "the last redraw of a burst never ran");
            Expect(escaped == null, "a failed redraw reached the dispatcher: " + escaped?.Message);
            Expect(log.Count == 1 && log[0].Contains(marker), "a failed redraw was not logged once");
            fail = false;
            Add("Create Grid");
            WaitUntil(() => Field<ToastCardViewModel>(Field<McpToastWindow>(manager, "_window"), "_card").Title == "Create Grid",
                "the card stopped drawing after a failed redraw");
        }
        finally
        {
            fail = false;
            Dispatcher.CurrentDispatcher.UnhandledException -= onUnhandled;
            manager.DismissAllImmediate();
            manager.Dispose();
        }
        Console.WriteLine("PASS: a failed redraw at the end of a burst is logged, does not reach the dispatcher and the next result draws");
    }

    private static EventHandler DisplayHandler(McpToastManager manager) => (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), manager,
        typeof(McpToastManager).GetMethod("OnDisplaySettingsChanged", BindingFlags.Instance | BindingFlags.NonPublic));

    private static void WaitUntil(Func<bool> condition, string failure)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 2000) throw new Exception(failure);
            Pump(10);
        }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void OnOtherThread(Action action)
    {
        Exception error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(5000)) throw new Exception("The helper thread did not finish.");
        if (error != null) throw new Exception("The helper thread failed: " + error.Message, error);
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);

    private static void SetField(object owner, string name, object value) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, value);

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
