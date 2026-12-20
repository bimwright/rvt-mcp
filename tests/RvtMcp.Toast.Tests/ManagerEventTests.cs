using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using RvtMcp.Plugin.Presentation.Toast;
using RvtMcp.Plugin.Views.Toast;

/// <summary>
/// What reaches the manager from outside a render: the burst timer.
/// </summary>
internal static class ManagerEventTests
{
    internal static void Run()
    {
        CheckLateDrawFailureIsContained();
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

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);

    private static void SetField(object owner, string name, object value) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, value);

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
