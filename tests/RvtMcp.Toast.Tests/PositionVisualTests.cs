using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Views.Toast;

internal static class PositionVisualTests
{
    public static void Run(bool includeNativeDrag = true)
    {
        CheckAnchorsAndExpansion();
        CheckMoveEndsOnTargetAfterDroppedFrames();
        CheckBottomLiveTail();
        if (includeNativeDrag)
        {
            CheckDragAndClick();
            CheckDragStabilityUnderLiveUpdates();
            CheckMultiMonitorDragAndFallback();
        }
        CheckMotionAndCleanup();
        Console.WriteLine(includeNativeDrag
            ? "PASS: four corners, fixed expansion edge, opposite-side fallback, moves land on target after dropped frames, relative drag/reset, mid-drag tool stability, multi-monitor drag/fallback, click threshold, owner reflow and motion cleanup"
            : "PASS: positioning layout, moves land on target after dropped frames, and motion cleanup; native drag/click was not exercised");
    }

    /// <summary>
    /// WPF writes each rendered frame's rounded window position back into Top/Left. A move whose last frames are
    /// dropped must still end on its target, not where the last rendered frame left the window. No manager here,
    /// so nothing repositions the card afterwards.
    /// </summary>
    private static void CheckMoveEndsOnTargetAfterDroppedFrames()
    {
        var window = new McpToastWindow(Activity().TakeRender().Card, null, null, null, null, null, motionEnabled: () => true);
        window.SetPosition(400, 700);
        window.Show(); Pump(60);
        var stalledAt = double.NaN;
        EventHandler stall = null;
        // Stall inside a frame, not after a timer: a DispatcherTimer yields to rendering and can wake after the move.
        stall = (_, __) =>
        {
            if (!double.IsNaN(stalledAt) || !(window.Left > 130 && window.Left < 650)) return;
            stalledAt = window.Left;
            CompositionTarget.Rendering -= stall;
            // Render nothing until the 260 ms move is over, like a long dropped-frame gap.
            System.Threading.Thread.Sleep(320);
        };
        try
        {
            CompositionTarget.Rendering += stall;
            window.MoveTo(172, 116);
            for (var i = 0; i < 50 && (double.IsNaN(stalledAt) || window.IsPositionAnimating); i++) Pump(20);
            if (double.IsNaN(stalledAt)) throw new Exception("The move never rendered a part-way frame.");
            if (window.IsPositionAnimating) throw new Exception("Position animation did not settle.");
            Near(window.Left, 116); Near(window.Top, 172);
        }
        finally { CompositionTarget.Rendering -= stall; window.CloseImmediate(); }
    }

    private static void CheckAnchorsAndExpansion()
    {
        foreach (var right in new[] { false, true })
        foreach (var bottom in new[] { false, true })
        {
            var options = new ToastPositionOptions(right, bottom);
            var branding = false;
            var cursor = new Point(-1000, -1000);
            var owner = new ToastBounds(100, 100, 1000, 600);
            var work = new ToastBounds(0, 0, 1200, 800);
            var activity = Activity();
            var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
                positionOptions: () => options, showBranding: () => branding,
                geometry: () => Tuple.Create(owner, work), cursorPosition: () => cursor);
            manager.Render();
            var window = Window(manager);
            try
            {
                Pump(50);
                var expected = ToastPlacement.Anchor(owner, window.ActualWidth, window.ActualHeight, options);
                Near(window.Left, expected.Left); Near(window.Top, expected.Top);
                var edge = bottom ? window.Top + window.ActualHeight : window.Top;
                var horizontalEdge = right ? window.Left + window.ActualWidth : window.Left;
                Hover(window, ref cursor);
                Pump(270);
                if (Field<Border>(window, "_detailsRow").ActualHeight < 100) throw new Exception("Hover did not expand details.");
                Near(bottom ? window.Top + window.ActualHeight : window.Top, edge);
                Near(right ? window.Left + window.ActualWidth : window.Left, horizontalEdge);
                branding = true; manager.ApplyShowBranding(); Pump(30);
                Near(bottom ? window.Top + window.ActualHeight : window.Top, edge);
                branding = false; manager.ApplyShowBranding(); Pump(30);
                Near(bottom ? window.Top + window.ActualHeight : window.Top, edge);
                window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseLeaveEvent });
                cursor += new Vector(20, 20);
                window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseLeaveEvent });
                Pump(170);
                Near(bottom ? window.Top + window.ActualHeight : window.Top, edge);
                owner = new ToastBounds(150, 120, 900, 550);
                manager.Tick(true);
                expected = ToastPlacement.Anchor(owner, window.ActualWidth, window.ActualHeight, options);
                Near(window.Left, expected.Left); Near(window.Top, expected.Top);

                options = new ToastPositionOptions(right, bottom, true, 0, bottom ? -450 : 450);
                manager.ApplyPosition();
                Pump(30);
                var compactTop = window.Top;
                var compactBottom = window.Top + window.ActualHeight;
                Hover(window, ref cursor);
                Pump(270);
                if (bottom) Near(window.Top, compactTop); // Near the top: bottom preference must expand downward.
                else Near(window.Top + window.ActualHeight, compactBottom); // Near bottom: expand upward.
                if (window.Top < work.Top || window.Top + window.ActualHeight > work.Bottom + .5)
                    throw new Exception("Expansion escaped monitor work area.");
            }
            finally { manager.DismissAllImmediate(); manager.Dispose(); }
        }
    }

    private static void CheckBottomLiveTail()
    {
        var options = new ToastPositionOptions(true, true);
        var cursor = new Point(-1000, -1000);
        var activity = new ActivityAggregator(() => 60);
        activity.RecordResult("First", "Done", true, null, true);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => true,
            positionOptions: () => options, cursorPosition: () => cursor,
            geometry: () => Tuple.Create(new ToastBounds(100, 100, 1000, 600), new ToastBounds(0, 0, 1200, 800)));
        manager.Render(); var window = Window(manager); Pump(350);
        try
        {
            var bottom = window.Top + window.ActualHeight;
            var right = window.Left + window.ActualWidth;
            Hover(window, ref cursor); Pump(280);
            Near(window.Top + window.ActualHeight, bottom);
            for (var i = 2; i <= 4; i++)
            {
                activity.RecordResult("Tool " + i, "New result", true, null, true);
                manager.Render(); Pump(90);
                Near(window.Top + window.ActualHeight, bottom);
                Near(window.Left + window.ActualWidth, right);
                Pump(250);
                Near(window.Top + window.ActualHeight, bottom);
            }
            options = options.WithCorner(false, false); manager.ApplyPosition(); Pump(300);
            Near(window.Left, 116); Near(window.Top, 116 + ToastPlacement.RibbonClearance);
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
    }

    private static void CheckDragAndClick()
    {
        var clicks = 0; var saves = 0; var entered = 0; var left = 0;
        // The card body opens nothing, even on a card that holds a report (only its row in the expanded list does).
        var reportActivity = Activity();
        reportActivity.RecordResult("Agent sent a report", "Done", true, null, true, reportId: "0123456789abcdef0123456789abcdef");
        var snapshot = reportActivity.TakeRender().Card;
        var window = new McpToastWindow(snapshot, null, null, _ => clicks++, _ => entered++, _ => left++, motionEnabled: () => false);
        window.SetPosition(100, 100);
        window.Show(); window.PlayEnterAnimation(); Pump(30);
        try
        {
            window.DragCompleted = _ => saves++;
            window.SetPositionPreferences(false, false, false);
            window.BeginHeaderDrag(new Point(100, 100));
            if (window.IsDragging) throw new Exception("Disabling drag must block header dragging.");
            window.SetPositionPreferences(true, false, false);
            if (Field<DockPanel>(window, "_dragHeader").Cursor == Cursors.SizeAll || Field<Border>(window, "_root").Cursor == Cursors.SizeAll)
                throw new Exception("Enabling drag-move must never switch the cursor to Cursors.SizeAll.");
            foreach (var field in new[] { "_closeHost", "_detailsRow", "_dockExpandRow", "_thumbnailHost" })
            {
                Field<FrameworkElement>(window, field).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                if (window.IsDragging) throw new Exception("Interactive regions must not start dragging: " + field);
            }
            var fgBeforeCapture = GetForegroundWindow();
            window.BeginHeaderDrag(new Point(100, 100));
            if (!window.IsDragging || !window.IsMouseCaptured)
                throw new Exception($"Non-activating mouse capture failed (IsDragging={window.IsDragging}, IsMouseCaptured={window.IsMouseCaptured}, Mouse.Captured={Mouse.Captured?.GetType().Name ?? "null"}, fgBefore=0x{fgBeforeCapture.ToInt64():X}, fgAfter=0x{GetForegroundWindow().ToInt64():X}).");
            window.ContinueHeaderDrag(new Point(101, 101));
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            if (clicks != 0 || saves != 0 || window.IsDragging)
                throw new Exception("A below-threshold gesture must neither move the card nor open anything: clicks=" + clicks + ", saves=" + saves);
            var foreground = GetForegroundWindow();
            window.BeginHeaderDrag(new Point(100, 100));
            window.ContinueHeaderDrag(new Point(200, 200));
            var release = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent };
            window.RaiseEvent(release);
            if (!release.Handled || saves != 1 || clicks != 0 || window.IsMouseCaptured || window.IsDragging)
                throw new Exception("Drag release must persist once without dismissing or retaining capture.");
            if (GetForegroundWindow() != foreground) throw new Exception("Drag stole foreground focus.");
            if (entered < 2 || (!window.IsMouseOver && left < 2)) throw new Exception("Drag must pause/rearm idle even outside the card.");
            // Lost capture BEFORE crossing drag threshold cancels without saving.
            window.BeginHeaderDrag(new Point(200, 200));
            window.ContinueHeaderDrag(new Point(201, 201));
            window.ReleaseMouseCapture();
            if (window.IsDragging || saves != 1) throw new Exception("Pre-threshold lost capture must cancel without saving.");
            // Lost capture AFTER dragging commits where the card sits instead of snapping back on the next tick.
            window.BeginHeaderDrag(new Point(200, 200));
            window.ContinueHeaderDrag(new Point(300, 300));
            window.ReleaseMouseCapture();
            if (window.IsDragging || saves != 2) throw new Exception("Mid-drag lost capture must commit the dragged position.");
            window.BeginHeaderDrag(new Point(300, 300));
            window.CloseImmediate();
            if (window.IsMouseCaptured || window.IsDragging || window.DragCompleted != null || window.DragEnded != null)
                throw new Exception("Close retained drag state or callbacks.");
        }
        finally { window.CloseImmediate(); }

        var options = new ToastPositionOptions(dragEnabled: true);
        var activity = Activity();
        var owner = new ToastBounds(100, 100, 1000, 600);
        var work = new ToastBounds(0, 0, 1200, 800);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
            positionOptions: () => options, positionChanged: value => { options = value; saves++; }, geometry: () => Tuple.Create(owner, work));
        manager.Render(); window = Window(manager); Pump(30);
        try
        {
            window.BeginHeaderDrag(new Point(100, 100));
            window.ContinueHeaderDrag(new Point(200, 180));
            if (!window.FinishHeaderDrag() || !options.HasOffset) throw new Exception("Manager did not store relative offset.");
            var offsetX = options.OffsetX; var offsetY = options.OffsetY;
            var dragLeft = window.Left; var dragTop = window.Top;
            options = options.WithDrag(false); manager.ApplyPosition(); Pump(20);
            Near(window.Left, 116); Near(window.Top, 116 + ToastPlacement.RibbonClearance);
            if (options.OffsetX != offsetX || options.OffsetY != offsetY) throw new Exception("Disabling drag erased offset.");
            options = options.WithDrag(true); manager.ApplyPosition(); Pump(20);
            Near(window.Left, dragLeft); Near(window.Top, dragTop);
            owner = new ToastBounds(150, 150, 1000, 600); manager.Tick(true);
            Near(window.Left, dragLeft + 50); Near(window.Top, dragTop + 50);
            options = options.WithOffset(null, null); manager.ApplyPosition(); Pump(20);
            Near(window.Left, 166); Near(window.Top, 166 + ToastPlacement.RibbonClearance);
            options = new ToastPositionOptions(true, true, true, 100000, -100000); manager.ApplyPosition(); Pump(20);
            if (window.Left < 0 || window.Top < 0 || window.Left + window.ActualWidth > work.Right + .5)
                throw new Exception("Restored out-of-monitor offset was not clamped.");
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
    }

    private static void CheckMotionAndCleanup()
    {
        var options = new ToastPositionOptions();
        var cursor = new Point(-1000, -1000);
        var activity = Activity();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => true,
            positionOptions: () => options, cursorPosition: () => cursor,
            geometry: () => Tuple.Create(new ToastBounds(100, 100, 1000, 600), new ToastBounds(0, 0, 1200, 800)));
        manager.Render(); var window = Window(manager); Pump(350);
        try
        {
            var original = window.Left;
            options = new ToastPositionOptions(true, true);
            manager.ApplyPosition();
            Pump(80);
            var target = 1100 - 16 - window.ActualWidth;
            if (window.Left <= original || window.Left >= target || !window.IsPositionAnimating)
                throw new Exception("Corner changes must slide through intermediate positions.");
            Pump(250);
            Near(window.Left, target);
            Near(window.Top + window.ActualHeight, 684);
            if (window.IsPositionAnimating) throw new Exception("Position animation did not settle.");
            var slide = Field<TranslateTransform>(window, "_slideTransform");
            window.PlayEnterAnimation();
            for (var i = 0; i < 8 && slide.X <= 0; i++) Pump(20);
            if (slide.X <= 0) throw new Exception("Right-aligned toast must enter from right.");
            Pump(300);
            Hover(window, ref cursor); Pump(235);
            options = new ToastPositionOptions();
            var swMove = System.Diagnostics.Stopwatch.StartNew();
            var cancelledOnResize = false;
            SizeChangedEventHandler onResize = (_, __) =>
            {
                if (swMove.ElapsedMilliseconds < 220 && !window.IsPositionAnimating)
                    cancelledOnResize = true;
            };
            window.SizeChanged += onResize;
            try
            {
                manager.ApplyPosition();
                if (!window.IsPositionAnimating)
                    throw new Exception("Changing corners during expansion did not start movement.");
                Pump(40);
                if (cancelledOnResize)
                    throw new Exception("Changing corners during expansion cancelled movement on SizeChanged.");
                if (!window.IsPositionAnimating && swMove.ElapsedMilliseconds < 240)
                    throw new Exception($"Changing corners during expansion cancelled movement early ({swMove.ElapsedMilliseconds} ms).");
            }
            finally { window.SizeChanged -= onResize; }
            Pump(600); Near(window.Left, 116); Near(window.Top, 116 + ToastPlacement.RibbonClearance);
            options = new ToastPositionOptions(true, true); manager.ApplyPosition(); Pump(350);
            window.BeginClose();
            // Poll for the first animation frame; a fixed short pump can sample before it renders.
            for (var i = 0; i < 8 && slide.X <= 0; i++) Pump(20);
            if (slide.X <= 0) throw new Exception("Right-aligned toast must exit to right.");
            manager.DismissAllImmediate();
            if (window.IsPositionAnimating || window.PrepareExpansion != null || window.DragStarted != null
                || window.ConstrainDrag != null || window.ConstrainDragPixels != null || window.DragEnded != null)
                throw new Exception("Forced close retained positioning callbacks/clocks.");
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }

        // Regression: cached drag work-area avoids calling geometry on every MouseMove, and losing
        // capture mid-drag leaves the subsequent MouseLeftButtonUp without any action.
        var geometryCalls = 0;
        var dragClicks = 0;
        var dragActivity = Activity();
        var dragManager = new McpToastManager(Dispatcher.CurrentDispatcher, dragActivity,
            onOpenReport: _ => dragClicks++, motionEnabled: () => false,
            positionOptions: () => new ToastPositionOptions(dragEnabled: true),
            geometry: () =>
            {
                geometryCalls++;
                return Tuple.Create(new ToastBounds(100, 100, 1000, 600), new ToastBounds(0, 0, 1200, 800));
            });
        dragManager.Render();
        var dragWindow = Window(dragManager);
        Pump(30);
        try
        {
            // Drag defaults on, keeps cursor unchanged (never Cursors.SizeAll), and caches work-area during drag.
            if (Field<DockPanel>(dragWindow, "_dragHeader").Cursor == Cursors.SizeAll || Field<Border>(dragWindow, "_root").Cursor == Cursors.SizeAll)
                throw new Exception("Drag-move must not change the cursor to Cursors.SizeAll.");
            dragWindow.DragStarted?.Invoke();
            var callsAfterStart = geometryCalls;
            for (var i = 0; i < 20; i++)
                dragWindow.ConstrainDrag?.Invoke(new Point(150 + i * 5, 150 + i * 3));
            if (geometryCalls != callsAfterStart)
                throw new Exception($"ConstrainDrag must use cached monitor work-area during drag (expected 0 extra geometry calls, got {geometryCalls - callsAfterStart}).");

            // Simulate an active drag cancelled by LostMouseCapture: the next MouseLeftButtonUp must open nothing.
            var t = typeof(McpToastWindow);
            t.GetField("_dragPending", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(dragWindow, true);
            t.GetField("_dragStarted", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(dragWindow, true);
            dragWindow.CancelHeaderDrag();
            dragWindow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            if (dragClicks != 0)
                throw new Exception("Cancelled drag leaked into an open action on MouseLeftButtonUp.");
        }
        finally { dragManager.DismissAllImmediate(); dragManager.Dispose(); }
    }

    /// <summary>
    /// Regression: (1) dragging a hovered bottom-anchored card must never teleport it downward when rows collapse;
    /// (2) tool results, thumbnails, status->activity CardId switches, or transient frameUsable=false modals must
    /// not kill, animate, or resize the window mid-drag; (3) dropping while a thumbnail is open must not pollute
    /// _compactHeight.
    /// </summary>
    private static void CheckDragStabilityUnderLiveUpdates()
    {
        var options = new ToastPositionOptions(right: true, bottom: true, dragEnabled: true);
        var cursor = new Point(-1000, -1000);
        var owner = new ToastBounds(100, 100, 1000, 600);
        var work = new ToastBounds(0, 0, 1200, 800);
        var activity = Activity();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => true,
            positionOptions: () => options, positionChanged: value => options = value,
            geometry: () => Tuple.Create(owner, work), cursorPosition: () => cursor);
        manager.Render();
        var window = Window(manager);
        Pump(350);
        var thumbPath = CreateTempPng("rvtmcp-drag-stability-thumb.png", 320, 180);
        try
        {
            var restingHeight = window.ActualHeight;
            // 1. Hover bottom-anchored card so it expands upward, then start dragging Row 0 header.
            Hover(window, ref cursor);
            Pump(320);
            var expandedHeight = window.ActualHeight;
            if (expandedHeight <= restingHeight + 80)
                throw new Exception($"Expected hovered bottom-anchored card to expand (resting={restingHeight}, expanded={expandedHeight}).");
            var topBeforeDrag = window.Top;
            window.BeginHeaderDrag(new Point(500, 500));
            window.ContinueHeaderDrag(new Point(512, 500));
            Pump(20);
            // Row 0 sits at window.Top; collapsing rows below it must keep window.Top glued to topBeforeDrag (no downward jump).
            if (Math.Abs(window.Top - topBeforeDrag) > 2.0)
                throw new Exception($"Dragging a hovered bottom-anchored card jumped vertically ({topBeforeDrag:0.#} -> {window.Top:0.#}).");

            // 2. While dragging: incoming capture thumbnail + new tool must NOT change height or start event waves,
            // and transient frameUsable=false must NOT close the window mid-drag.
            var heightDuringDrag = window.ActualHeight;
            activity.RecordResult("Capture View", "Saved", true, thumbPath, frameUsable: true);
            manager.Render();
            Pump(40);
            if (!ReferenceEquals(Window(manager), window) || !window.IsDragging)
                throw new Exception("Live tool update interrupted an active drag.");
            if (Math.Abs(window.ActualHeight - heightDuringDrag) > 0.5)
                throw new Exception($"Thumbnail mutated card height mid-drag ({heightDuringDrag:0.#} -> {window.ActualHeight:0.#}).");
            var orbPulse = Field<Border>(window, "_orbPulseRing");
            if (orbPulse.HasAnimatedProperties)
                throw new Exception("Event feedback animation started during an active drag.");

            // Transient modal (frameUsable=false) mid-drag parks the aggregator, NOT the live dragged HWND.
            manager.Tick(frameUsable: false);
            Pump(20);
            if (!ReferenceEquals(Window(manager), window) || !window.IsDragging)
                throw new Exception("Transient frameUsable=false destroyed the window mid-drag.");
            activity.FlushIfUsable(true);

            // Finish drag: position commits AND the deferred thumbnail now opens cleanly.
            window.ContinueHeaderDrag(new Point(420, 460));
            if (!window.FinishHeaderDrag() || !options.HasOffset)
                throw new Exception("Drag release failed to persist offset.");
            Pump(350);
            if (!window.HasExpandedRows || window.ActualHeight < restingHeight + 140)
                throw new Exception("Deferred thumbnail did not open after drag finished.");

            // 3. Dragging & releasing while a thumbnail is ALREADY open must NOT pollute _compactHeight.
            var bottomWithThumb = window.Top + window.ActualHeight;
            window.BeginHeaderDrag(new Point(420, 460));
            window.ContinueHeaderDrag(new Point(380, 430));
            if (!window.FinishHeaderDrag())
                throw new Exception("Second drag with open thumbnail did not commit.");
            Pump(40);
            var droppedBottom = window.Top + window.ActualHeight;
            var compactField = Field<double>(manager, "_compactHeight");
            if (Math.Abs(compactField - restingHeight) > 1.5)
                throw new Exception($"Dragging with an open thumbnail polluted _compactHeight ({compactField:0.#} vs resting {restingHeight:0.#}).");
            // When the thumbnail later closes, the bottom-anchored card keeps its resting bottom edge
            // and must not ghost-expand hover details after the drag released with pointer outside.
            activity.RecordResult("List Rooms", "Done", true, null, true);
            window.Update(new ActivitySnapshot(window.CardId, false, 7, 0, 1, "List Rooms", "Done", true, false, imagePath: null));
            for (var i = 0; i < 30 && window.HasExpandedRows; i++) Pump(20);
            Pump(40);
            if (window.HasExpandedRows)
                throw new Exception("Thumbnail did not collapse or card ghost-expanded after drag release.");
            Near(window.Top + window.ActualHeight, droppedBottom);

            // 4. Dragging a status card while a tool result arrives (new CardId) defers replacement until drop
            // and opens the activity card at the newly saved offset.
            manager.DismissAllImmediate();
            options = new ToastPositionOptions(false, false, true);
            activity.ShowStatus("Glass opacity", "80%", 60);
            manager.Render();
            var statusWindow = Window(manager);
            Pump(40);
            statusWindow.BeginHeaderDrag(new Point(200, 200));
            statusWindow.ContinueHeaderDrag(new Point(360, 280));
            var expectedLeft = statusWindow.Left;
            var expectedTop = statusWindow.Top;
            activity.RecordResult("List Walls", "Done", true, null, true);
            manager.Render();
            if (!ReferenceEquals(Window(manager), statusWindow) || !statusWindow.IsDragging)
                throw new Exception("Status-to-activity CardId switch killed an active drag.");
            statusWindow.FinishHeaderDrag();
            Pump(60);
            var activityWindow = Window(manager);
            if (activityWindow == null || ReferenceEquals(activityWindow, statusWindow))
                throw new Exception("Deferred activity card did not replace the status card after drag ended.");
            Near(activityWindow.Left, expectedLeft);
            Near(activityWindow.Top, expectedTop);
        }
        finally
        {
            manager.DismissAllImmediate();
            manager.Dispose();
            try { if (System.IO.File.Exists(thumbPath)) System.IO.File.Delete(thumbPath); } catch { }
        }
    }

    /// <summary>
    /// Regression: users with 2+ monitors can drag the card onto another monitor (including negative coordinates),
    /// keep it there across 100 ms ticks, and fall back safely onto a remaining monitor when disconnected.
    /// </summary>
    private static void CheckMultiMonitorDragAndFallback()
    {
        var leftMonitor = new ToastBounds(-1920, 0, 1920, 1040);
        var primaryMonitor = new ToastBounds(0, 0, 1920, 1040);
        var rightMonitor = new ToastBounds(1920, 0, 1920, 1040);
        var owner = new ToastBounds(100, 100, 1200, 700);
        ToastBounds[] monitors = { leftMonitor, primaryMonitor, rightMonitor };
        var options = new ToastPositionOptions(false, false, dragEnabled: true);
        var activity = Activity();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
            positionOptions: () => options, positionChanged: value => options = value,
            geometry: () => Tuple.Create(owner, primaryMonitor),
            workAreas: () => monitors);
        manager.Render();
        var window = Window(manager);
        Pump(40);
        try
        {
            var startLeft = window.Left;
            // Drag onto the right monitor (past primary's X=1920 edge).
            var source = PresentationSource.FromVisual(window);
            var scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            window.BeginHeaderDrag(new Point(200 * scaleX, 200 * scaleX));
            window.ContinueHeaderDrag(new Point((200 + 2200) * scaleX, 240 * scaleX));
            if (!window.FinishHeaderDrag() || !options.HasOffset)
                throw new Exception("Multi-monitor drag did not save offset.");
            Pump(30);
            if (window.Left < 1920)
                throw new Exception($"Card was clamped back onto primary monitor instead of staying on right monitor (Left={window.Left:0.#}, start={startLeft:0.#}).");
            var rightPosLeft = window.Left;
            manager.Tick(true);
            Near(window.Left, rightPosLeft);

            // Drag onto the negative-coordinate left monitor.
            window.BeginHeaderDrag(new Point(2400 * scaleX, 240 * scaleX));
            window.ContinueHeaderDrag(new Point((2400 - 3200) * scaleX, 240 * scaleX));
            window.FinishHeaderDrag();
            Pump(30);
            if (window.Left >= 0)
                throw new Exception($"Card did not move onto negative-coordinate left monitor (Left={window.Left:0.#}).");
            var leftPosLeft = window.Left;
            manager.Tick(true);
            Near(window.Left, leftPosLeft);

            // Simulate unplugging both secondary monitors: Tick must clamp the card safely back onto primary.
            monitors = new[] { primaryMonitor };
            manager.Tick(true);
            Pump(20);
            if (window.Left < primaryMonitor.Left || window.Left + window.ActualWidth > primaryMonitor.Right + 0.5)
                throw new Exception($"Unplugging secondary monitor left the card off-screen (Left={window.Left:0.#}).");
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
    }

    private static string CreateTempPng(string name, int width, int height)
    {
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < pixels.Length; i += 3) { pixels[i] = 0x55; pixels[i + 1] = 0x77; pixels[i + 2] = 0x99; }
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name);
        using (var fs = System.IO.File.Create(path)) enc.Save(fs);
        return path;
    }

    private static ActivityAggregator Activity()
    {
        var activity = new ActivityAggregator(() => 60);
        for (var i = 0; i < 5; i++) activity.RecordResult("Tool " + i, "Result " + i, true, null, true);
        return activity;
    }
    private static void Hover(McpToastWindow window, ref Point cursor)
    {
        cursor += new Vector(25, 25);
        window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent });
        window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseMoveEvent });
    }
    private static McpToastWindow Window(McpToastManager manager) => Field<McpToastWindow>(manager, "_window");
    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(value);
    private static void Near(double actual, double expected)
    {
        if (Math.Abs(actual - expected) > .7) throw new Exception("Position mismatch: " + actual + " vs " + expected);
    }
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
}
