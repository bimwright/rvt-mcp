using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Presentation.Toast;
using RvtMcp.Plugin.Views.Toast;

/// <summary>
/// The real notifier and host. This thread stands in for Revit's UI thread: the card must keep working while it is
/// blocked, as it is while Revit loads a model.
/// </summary>
internal static class ToastHostTests
{
    internal static void Run()
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "rvt-toast-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        var previousConfig = RvtMcpConfig.ConfigFilePathOverride;
        RvtMcpConfig.ConfigFilePathOverride = Path.Combine(sandbox, "rvtmcp.config.json");
        App.Instance = new App();
        try
        {
#if NETFRAMEWORK
            CheckToastThreadNeverOwnsTheSystemEventsWindow();
#endif
            CheckNoApplicationIsCreated();
            CreateHostApplication();
            CheckCardWorksWhileTheHostIsBlocked();
            CheckCardClosesOnTimeWhileTheHostIsBlocked();
            CheckClicksDoNotWaitForTheHost();
            CheckCardWaitsForAUsableHostWindow();
            CheckErrorOnTheToastThreadIsContained();
            CheckShutdownWithAnOpenCard();
            CheckFailedStartTurnsToastsOff();
        }
        finally
        {
            App.Instance = null;
            RvtMcpConfig.ConfigFilePathOverride = previousConfig;
            Directory.Delete(sandbox, recursive: true);
        }
    }

    /// <summary>
    /// An AppDomain has one WPF Application. If the toast created it, it would end with the toast thread, and no
    /// window opened afterwards would become visible.
    /// </summary>
    private static void CheckNoApplicationIsCreated()
    {
        Expect(Application.Current == null, "the fixture needs a process without a WPF Application");
        using (var toast = new Toast())
        {
            toast.Result("list_rooms");
            toast.WaitForTitle("List Rooms");
            Expect(Application.Current == null, "the toast created the process's WPF Application");
        }
        ExpectHostCanOpenAWindow();
        Console.WriteLine("PASS: the toast works without a WPF Application and does not create one");
    }

    /// <summary>Revit's Application, with implicit styles that hold unfrozen values made on Revit's thread.</summary>
    private static void CreateHostApplication()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var (type, property) in new[] { (typeof(TextBlock), TextBlock.BackgroundProperty), (typeof(Border), Border.BackgroundProperty) })
        {
            var style = new Style(type);
            style.Setters.Add(new Setter(property, new SolidColorBrush(Colors.Transparent)));
            app.Resources.Add(type, style);
        }
    }

    private static void CheckCardWorksWhileTheHostIsBlocked()
    {
        var frame = HostFrame();
        var frameHandle = new WindowInteropHelper(frame).Handle;
        var hostThread = GetCurrentThreadId();
        try
        {
            using (var toast = new Toast(frameHandle))
            {
                BlockHostDuring(() =>
                {
                    toast.Result("list_rooms");
                    toast.WaitForTitle("List Rooms");
                    var first = toast.Handle();
                    Expect(GetWindowThreadProcessId(first, IntPtr.Zero) != hostThread, "the card's window belongs to the host's thread");
                    // An owner on another thread joins the input queues of both, and the card hangs with the host.
                    Expect(GetAncestor(first, RootOwner) != frameHandle, "the card is owned by the host's window");

                    toast.Result("list_levels");
                    toast.WaitForTitle("List Levels");
                    Expect(toast.Handle() == first, "a later result opened another card");
                    Expect(SendMessageTimeout(first, 0, IntPtr.Zero, IntPtr.Zero, 2, 1000, out _) != IntPtr.Zero, "the card's window does not answer");

                    toast.On(manager => { manager.DismissAllImmediate(); return true; });
                    toast.Result("create_grid");
                    toast.WaitForTitle("Create Grid");
                    Expect(toast.Handle() != first && IsWindowVisible(toast.Handle()), "a new card did not open");
                });
            }
            Expect(ReferenceEquals(Application.Current.Dispatcher, Dispatcher.CurrentDispatcher), "the toast replaced the host's Application");
            ExpectHostCanOpenAWindow();
        }
        finally { frame.Close(); }
        Console.WriteLine("PASS: results update the card and open new ones while the host's UI thread is blocked");
    }

    private static void CheckCardClosesOnTimeWhileTheHostIsBlocked()
    {
        using (var toast = new Toast(idleSeconds: 1))
        {
            BlockHostDuring(() =>
            {
                toast.Result("list_rooms");
                toast.WaitForTitle("List Rooms");
                WaitUntil(() => toast.Title() == null, "the card did not close at the end of its idle time");
            });
        }
        Console.WriteLine("PASS: the card closes on time while the host's UI thread is blocked");
    }

    private static void CheckClicksDoNotWaitForTheHost()
    {
        var settings = 0;
        string report = null;
        App.Instance.SettingsOpened = () => settings++;
        App.Instance.ReportOpened = id => report = id;
        using (var toast = new Toast())
        {
            BlockHostDuring(() =>
            {
                toast.Result("list_rooms");
                toast.WaitForTitle("List Rooms");
                toast.On(manager =>
                {
                    var window = Field<McpToastWindow>(manager, "_window");
                    Field<Border>(window, "_settingsButton").RaiseEvent(
                        new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                    Field<ToastCardViewModel>(window, "_card").OpenReport("report-1");
                    return true;
                });
                Expect(settings == 1 && report == "report-1", $"the clicks did not reach the add-in: settings={settings}, report={report}");
                toast.Result("list_levels");
                toast.WaitForTitle("List Levels");
            });
        }
        Console.WriteLine("PASS: the settings icon and a report row call the add-in without waiting for the host's UI thread");
    }

    /// <summary>Without an owner only this rule keeps the card away from a minimized host and from the buttons of its dialogs.</summary>
    private static void CheckCardWaitsForAUsableHostWindow()
    {
        var frame = HostFrame();
        var handle = new WindowInteropHelper(frame).Handle;
        try
        {
            using (var toast = new Toast(handle))
            {
                toast.Result("list_rooms");
                toast.WaitForTitle("List Rooms");
                foreach (var (what, block, release) in new (string, Action, Action)[]
                {
                    ("minimized", () => frame.WindowState = WindowState.Minimized, () => frame.WindowState = WindowState.Normal),
                    ("blocked by a dialog", () => EnableWindow(handle, false), () => EnableWindow(handle, true))
                })
                {
                    block();
                    WaitUntil(() => toast.Title() == null, "the card stayed over a host window that is " + what);
                    release();
                    toast.Notifier.FlushPendingIfUsable(); // Revit's Idling event
                    toast.WaitForTitle("List Rooms");
                }
            }
        }
        finally { frame.Close(); }
        Console.WriteLine("PASS: the card hides while the host window is minimized or blocked by a dialog, then comes back");
    }

    private static void CheckErrorOnTheToastThreadIsContained()
    {
        const string marker = "fixture toast thread failure";
        using (var toast = new Toast())
        {
            toast.Result("list_rooms");
            toast.WaitForTitle("List Rooms");
            toast.Dispatcher.BeginInvoke(new Action(() => throw new InvalidOperationException(marker)));
            WaitUntil(() => App.Log.Any(line => line.Contains(marker)), "an error on the toast thread was not logged");
            toast.Result("list_levels");
            toast.WaitForTitle("List Levels");
        }
        Console.WriteLine("PASS: an error on the toast thread is logged and the next result draws");
    }

    private static void CheckShutdownWithAnOpenCard()
    {
        var toast = new Toast();
        toast.Result("list_rooms");
        toast.WaitForTitle("List Rooms");
        var handle = toast.Handle();
        var thread = Field<Thread>(toast.Host, "_thread");
        var clock = Stopwatch.StartNew();
        toast.Notifier.Shutdown();
        Expect(clock.ElapsedMilliseconds < 4500, $"shutdown held the host for {clock.ElapsedMilliseconds} ms");
        Expect(!thread.IsAlive, "the toast thread did not end");
        Expect(!IsWindow(handle), "the card is still open after shutdown");
        toast.Notifier.Shutdown();
        toast.Result("list_levels");
        Expect(ReferenceEquals(Field<Thread>(toast.Host, "_thread"), thread), "a result after shutdown started the toast again");
        ExpectHostCanOpenAWindow();
        Console.WriteLine("PASS: shutdown closes the open card, ends its thread and can run twice");
    }

    private static void CheckFailedStartTurnsToastsOff()
    {
        const string marker = "fixture start failure";
        var starts = 0;
        using (var toast = new Toast())
        {
            toast.Host.Starting = () => { Interlocked.Increment(ref starts); throw new InvalidOperationException(marker); };
            for (var i = 0; i < 3; i++) toast.Result("list_rooms");
        }
        Expect(starts == 1, $"a toast thread that cannot start was tried {starts} times");
        Expect(App.Log.Count(line => line.Contains(marker)) == 1, "a failed start was not logged once");
        Console.WriteLine("PASS: a toast thread that cannot start is logged once and turns toasts off for the session");
    }

#if NETFRAMEWORK
    /// <summary>
    /// .NET Framework makes the SystemEvents window of the whole process on the first subscriber's thread when that
    /// is STA. On the toast thread, every display event in Revit would stop when the toast ends. It runs in its own
    /// AppDomain, so the toast is the first subscriber.
    /// </summary>
    private static void CheckToastThreadNeverOwnsTheSystemEventsWindow()
    {
        var domain = AppDomain.CreateDomain("toast", null, AppDomain.CurrentDomain.SetupInformation);
        try
        {
            var probe = (SystemEventsProbe)domain.CreateInstanceAndUnwrap(typeof(SystemEventsProbe).Assembly.FullName, typeof(SystemEventsProbe).FullName);
            Expect(probe.WindowsOnTheToastThread() == 0, "the toast thread owns the SystemEvents window of the process");
        }
        finally { AppDomain.Unload(domain); }
        Console.WriteLine("PASS: the toast thread does not own the SystemEvents window of the process");
    }

    public sealed class SystemEventsProbe : MarshalByRefObject
    {
        public int WindowsOnTheToastThread()
        {
            var host = new McpToastHost();
            host.EnsureStarted();
            try
            {
                var count = 0;
                var thread = Field<Dispatcher>(host, "_dispatcher").Invoke(() => GetCurrentThreadId());
                EnumThreadWindows(thread, (window, _) =>
                {
                    var name = new StringBuilder(256);
                    GetClassName(window, name, name.Capacity);
                    if (name.ToString().StartsWith(".NET-BroadcastEventWindow", StringComparison.Ordinal)) count++;
                    return true;
                }, IntPtr.Zero);
                return count;
            }
            finally { host.Shutdown(); }
        }
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
#endif

    /// <summary>The add-in's toast. Its state is read on the toast thread, and only for a limited time.</summary>
    private sealed class Toast : IDisposable
    {
        internal readonly McpToastHost Host;
        internal readonly McpToastNotifier Notifier;

        internal Toast(IntPtr owner = default(IntPtr), int idleSeconds = 60)
        {
            Host = new McpToastHost(() => idleSeconds);
            Notifier = new McpToastNotifier(Host, () => true);
            Notifier.SetOwnerHandle(owner);
        }

        internal Dispatcher Dispatcher => Field<Dispatcher>(Host, "_dispatcher");
        internal void Result(string tool) => Notifier.OnCompleted(tool, "{}", "{\"success\":true}", true, null, 84, null);
        internal IntPtr Handle() => On(manager => new WindowInteropHelper(Field<McpToastWindow>(manager, "_window")).Handle);
        internal string Title() => On(manager => Field<McpToastWindow>(manager, "_window") is McpToastWindow window ? Field<ToastCardViewModel>(window, "_card").Title : null);
        internal void WaitForTitle(string title) => WaitUntil(() => Title() == title, $"the card did not show '{title}'");

        internal T On<T>(Func<McpToastManager, T> read)
        {
            var result = default(T);
            var operation = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => result = read(Field<McpToastManager>(Host, "_manager"))));
            Expect(operation.Wait(TimeSpan.FromSeconds(2)) == DispatcherOperationStatus.Completed, "the toast does not answer");
            return result;
        }

        public void Dispose() => Notifier.Shutdown();
    }

    private static Window HostFrame()
    {
        var frame = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.CanMinimize, ShowInTaskbar = false, ShowActivated = false,
            Left = SystemParameters.WorkArea.Left + 40, Top = SystemParameters.WorkArea.Top + 40, Width = 500, Height = 300
        };
        frame.Show();
        return frame;
    }

    private static void ExpectHostCanOpenAWindow()
    {
        var window = HostFrame();
        try { Expect(IsWindowVisible(new WindowInteropHelper(window).Handle), "the host cannot open a window after the toast ended"); }
        finally { window.Close(); }
    }

    /// <summary>
    /// Runs the check on another thread while this one handles no message at all. The wait is a native one: a .NET wait
    /// on an STA thread still answers messages sent by other threads, and a loading Revit does not.
    /// </summary>
    private static void BlockHostDuring(Action check)
    {
        Exception error = null;
        using (var done = new ManualResetEvent(false))
        {
            var worker = new Thread(() =>
            {
                try { check(); }
                catch (Exception ex) { error = ex; }
                finally { done.Set(); }
            }) { IsBackground = true };
            worker.Start();
            if (WaitForSingleObject(done.SafeWaitHandle.DangerousGetHandle(), 30000) != 0)
                throw new Exception("The check did not finish while the host was blocked.");
            worker.Join();
        }
        if (error != null) throw new Exception("While the host's UI thread is blocked: " + error.Message, error);
    }

    private static void WaitUntil(Func<bool> condition, string failure)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 5000) throw new Exception(failure);
            Thread.Sleep(20);
        }
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private const uint RootOwner = 3;
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr window, bool enable);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint milliseconds, out IntPtr result);
}
