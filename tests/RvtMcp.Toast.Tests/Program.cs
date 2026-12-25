using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RvtMcp.Plugin.Views.Toast;

internal static class Program
{
    /// <summary>
    /// The checks raise their own mouse events and pass in the pointer position. Windows also reports the real pointer
    /// to a card that opens or moves under it, even when nobody touches the mouse. Without a pressed button that ends
    /// the drag of a check, and a pointer that rests on the card opens it. Keep the real pointer out, so that a run
    /// does not depend on where it is.
    /// </summary>
    private static void IgnoreRealPointer()
    {
        const int wmMouseFirst = 0x0200, wmMouseLast = 0x020E;
        UIElement.IsHitTestVisibleProperty.OverrideMetadata(typeof(McpToastWindow), new UIPropertyMetadata(false));
        ComponentDispatcher.ThreadFilterMessage += (ref MSG message, ref bool handled) =>
            handled |= message.message >= wmMouseFirst && message.message <= wmMouseLast;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var en = RvtMcp.Plugin.Localization.EmbeddedCatalog.Load(typeof(Program).Assembly, "en");
            RvtMcp.Plugin.Localization.L.InitializeForTests(RvtMcp.Plugin.Localization.StringTable.Build("en", en, null, null));
            if (args.Length != 1 || args[0] != "--demo") IgnoreRealPointer();
            if (args.Length == 1 && args[0] == "--card-state-only")
            {
                ToastCardStateChecks.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--visual")
            {
                CheckCompactBody();
                CheckCloseHover();
                CheckCompactLayout();
                ToastVisualTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--hover-regression")
            {
                HoverRegressionTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--thumbnail-motion")
            {
                ToastVisualTests.CheckThumbnailMotion();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--live-motion")
            {
                for (var i = 0; i < 20; i++) LiveTailVisualTests.CheckIncomingDuringMotionAndClosedState();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--arrival")
            {
                ArrivalVisualTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--position")
            {
                PositionVisualTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--position-layout")
            {
                PositionVisualTests.Run(includeNativeDrag: false);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ready-card")
            {
                ReadyCardChecks.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--demo")
                return ToastPreview.Run();
            if (args.Length == 1 && args[0] == "--manager")
            {
                CheckSingleActivityCard();
                CheckStatusAndClickLifecycle();
                CheckPauseKeepsTheCard();
                CheckSettingsKeepsTheCard();
                ManagerEventTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--own-thread")
            {
                ToastHostTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--activity")
            {
                RecentActivityVisualTests.Run();
                LiveTailVisualTests.Run();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--capture")
            {
                TimelineVisualTests.Run(args[1]);
                return 0;
            }
            ToastCardStateChecks.Run();
            CheckCompactBody();
            CheckCloseHover();
            CheckCompactLayout();
            ToastVisualTests.Run();
            CheckNaNSafePlacement();
            CheckBrandingFollowsPreference();
            CheckIdentityRow();
            ReadyCardChecks.Run();
            CheckThumbnailRow();
            CheckStationaryPointerFiltering();
            HoverRegressionTests.Run();
            RecentActivityVisualTests.Run();
            LiveTailVisualTests.Run();
            PositionVisualTests.Run();
            ArrivalVisualTests.Run();
            TimelineVisualTests.Run();
            CheckSingleActivityCard();
            CheckStatusAndClickLifecycle();
            CheckPauseKeepsTheCard();
            CheckSettingsKeepsTheCard();
            ManagerEventTests.Run();
            // Last: it needs a process without a WPF Application, and then creates one.
            ToastHostTests.Run();
            Console.WriteLine("PASS: single-card activity manager and WPF guards");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void CheckCompactBody()
    {
        var cases = new (string Summary, string Detail, string Expected)[]
        {
            ("24 rooms", "Placed 22, unplaced 2", "24 rooms · Placed 22, unplaced 2"),
            ("Done", null, "Done"),
            (null, "Context only", "Context only"),
            (null, null, ""),
            (" ", " ", ""),
            ("Done", " list rooms ", "Done"),
            (" Done ", " done ", "Done"),
            (" output_path is required. ", " Export a view. ", "output_path is required. · Export a view."),
            ("Saved view.png", "Click to open", "Saved view.png · Click to open")
        };
        foreach (var item in cases)
        {
            var vm = new McpToastViewModel
            {
                Title = "List Rooms", Summary = item.Summary, Detail = item.Detail
            };
            if (vm.Body != item.Expected)
                throw new Exception($"Expected body '{item.Expected}', got '{vm.Body}'.");
        }
        Console.WriteLine("PASS: merged body preserves results, handles blanks, removes duplicates");
    }

    private static void CheckCloseHover()
    {
        var snapshot = new ActivitySnapshot(1, false, 1, 0, 0, "List Rooms", "Done", true, false);
        var window = new McpToastWindow(snapshot, null, null, null, null, null);
        try
        {
            var close = (Border)typeof(McpToastWindow).GetField("_closeHost",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(window);
            var original = close.Background;
            close.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            if (!ReferenceEquals(close.Background, McpToastTheme.CloseHoverBackground)
                || !ReferenceEquals(close.BorderBrush, McpToastTheme.CloseHoverBorder))
                throw new Exception("Hovering × must show the frosted glass pill highlight.");
            close.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            if (!ReferenceEquals(close.Background, original) || !ReferenceEquals(close.BorderBrush, System.Windows.Media.Brushes.Transparent))
                throw new Exception("Leaving × must restore its transparent resting state.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: close control shows frosted glass pill on hover and restores transparent state on leave");
    }

    private static void CheckCompactLayout()
    {
        int processId;
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) processId = process.Id;
        double Measure(string body)
        {
            var snapshot = new ActivitySnapshot(1, false, 2, 1, 1, "List Rooms", body, true, true);
            var window = new McpToastWindow(snapshot, null, null, null, null, null);
            try
            {
                var root = (Border)typeof(McpToastWindow).GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                if (root.CornerRadius != new CornerRadius(McpToastTheme.RestingOuterCornerRadius))
                    throw new Exception("Resting Dynamic Island pill must keep stadium outer corners.");
                var glassBody = (Border)root.Child;
                if (glassBody.CornerRadius != new CornerRadius(McpToastTheme.RestingInnerCornerRadius))
                    throw new Exception("Inner glass body must nest cleanly inside the outer rim.");
                var grid = (Grid)glassBody.Child;
                if (grid.RowDefinitions.Count != 5 || grid.Children.Count != 5)
                    throw new Exception("Expected the five-row Dynamic Island activity card layout.");
                var titleBlock = (TextBlock)typeof(McpToastWindow).GetField("_titleText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var toolBlock = (TextBlock)typeof(McpToastWindow).GetField("_toolText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var identityRow = (Border)typeof(McpToastWindow).GetField("_identityRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var dockExpandRow = (Border)typeof(McpToastWindow).GetField("_dockExpandRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var miniPill = (Border)typeof(McpToastWindow).GetField("_miniPill", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var miniStatusPill = (Border)typeof(McpToastWindow).GetField("_miniStatusPill", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var counterRow = (Viewbox)typeof(McpToastWindow).GetField("_counterRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                if (PlainText(titleBlock) != "Revit" || (string)titleBlock.ToolTip != "Revit · PID " + processId)
                    throw new Exception("The resting card must name the app, with the owning process PID in the tooltip: " + PlainText(titleBlock));
                if (toolBlock.Text != "List Rooms")
                    throw new Exception("The primary line must name the latest tool.");
                if (identityRow.Height != 16 || dockExpandRow.Height != 0 || miniPill.Visibility != Visibility.Visible || miniStatusPill.Visibility != Visibility.Collapsed)
                    throw new Exception("The resting card must show the app line, the tool line and the mini count badge only.");
                if (miniPill.CornerRadius != new CornerRadius(McpToastTheme.MiniPillCornerRadius)
                    || miniStatusPill.CornerRadius != new CornerRadius(McpToastTheme.MiniPillCornerRadius)
                    || miniPill.CornerRadius.TopLeft > miniPill.Height / 2.0 + 0.01)
                    throw new Exception("Mini count pills must use radius <= height/2 (flat-edged stadium pill, never CornerRadius 999 oval).");
                var miniFailGroup = (StackPanel)typeof(McpToastWindow).GetField("_miniFailGroup", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var miniCaptureGroup = (StackPanel)typeof(McpToastWindow).GetField("_miniCaptureGroup", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                if (miniFailGroup.Visibility != Visibility.Visible || miniCaptureGroup.Visibility != Visibility.Visible)
                    throw new Exception("Compact mini count pill must show all three green/red/blue status dots together.");
                var miniReportGroup = (StackPanel)typeof(McpToastWindow).GetField("_miniReportGroup", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                if (miniReportGroup.Visibility != Visibility.Collapsed)
                    throw new Exception("The violet report count must stay out of the resting pill until the card holds a report.");
                if (counterRow.Visibility != Visibility.Visible || counterRow.ToolTip != null)
                    throw new Exception("Activity counter dock must stay laid out for hover expansion without tooltips.");
                var thumbnail = (Border)grid.Children[3];
                if (thumbnail.Visibility != Visibility.Collapsed)
                    throw new Exception("Thumbnail row must stay collapsed without a capture.");
                var footer = (Grid)grid.Children[4];
                if (footer.Visibility != Visibility.Collapsed || ((Grid)footer.Children[0]).HorizontalAlignment != HorizontalAlignment.Right)
                    throw new Exception("Brand must align right and stay collapsed in the resting Dynamic Island.");
                root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                root.Arrange(new Rect(root.DesiredSize));
                var compactTotalHeight = root.DesiredSize.Height;
                var visibleCapsuleHeight = compactTotalHeight - root.Margin.Top - root.Margin.Bottom;
                if (visibleCapsuleHeight > 57)
                    throw new Exception($"The resting two-line card should stay compact (~55 DIP), got {visibleCapsuleHeight:0.#}.");

                // Expand the dock row to verify the unified 4-column counter dock layout (success, failed, capture, report).
                dockExpandRow.Visibility = Visibility.Visible;
                dockExpandRow.Height = 41;
                dockExpandRow.Measure(new Size(300, 41));
                dockExpandRow.Arrange(new Rect(0, 0, 300, 41));
                var dock = (Border)counterRow.Child;
                var dockGrid = (Grid)dock.Child;
                if (dockGrid.ColumnDefinitions.Count != 4)
                    throw new Exception($"Counter dock must have 4 equal columns, got {dockGrid.ColumnDefinitions.Count}.");
                var col0 = dockGrid.ColumnDefinitions[0].ActualWidth;
                var col1 = dockGrid.ColumnDefinitions[1].ActualWidth;
                var col2 = dockGrid.ColumnDefinitions[2].ActualWidth;
                var col3 = dockGrid.ColumnDefinitions[3].ActualWidth;
                if (col0 <= 0 || Math.Abs(col0 - col1) > 0.5 || Math.Abs(col1 - col2) > 0.5 || Math.Abs(col2 - col3) > 0.5)
                    throw new Exception($"Counter dock columns must be equal ({col0} / {col1} / {col2} / {col3}).");
                return compactTotalHeight;
            }
            finally { window.CloseImmediate(); }
        }

        var first = Measure("Done");
        var second = Measure("A longer body still stays on one fixed row");
        if (Math.Abs(first - second) > 0.1)
            throw new Exception($"Activity card height changed ({first} -> {second}).");
        Console.WriteLine("PASS: r16 optical glass layout, identity/tool hierarchy, unified 4-column counter dock, right-aligned brand and stable height");
    }

    private static void CheckNaNSafePlacement()
    {
        void VerifyFixedGeometry(string label, ToastBounds owner, ToastBounds work, double expectedTop, double expectedLeft)
        {
            var agg = new ActivityAggregator();
            var mgr = new McpToastManager(Dispatcher.CurrentDispatcher, agg, motionEnabled: () => false,
                geometry: () => Tuple.Create(owner, work));
            try
            {
                if (!agg.RecordResult("revit_list_rooms", "Done", true, null, true))
                    throw new Exception($"{label}: first activity result did not request a render.");
                mgr.Render();
                Pump();
                var card = Current(mgr);
                if (card == null)
                    throw new Exception($"{label}: first activity card was not created.");
                AssertPosition(card, expectedTop, expectedLeft);
            }
            finally { mgr.DismissAllImmediate(); mgr.Dispose(); }
        }

        // T03a.1: zero-origin work area lands at (72, 16).
        VerifyFixedGeometry("zero-origin",
            new ToastBounds(0, 0, 1920, 1080), new ToastBounds(0, 0, 1920, 1040),
            ToastPlacement.Margin + ToastPlacement.RibbonClearance, ToastPlacement.Margin);

        // T03a.2: left-docked bar (WorkArea.Left = 440), top-docked bar (WorkArea.Top = 96), negative-origin monitor.
        VerifyFixedGeometry("left-docked-440",
            new ToastBounds(0, 0, 1920, 1080), new ToastBounds(440, 0, 1480, 1032),
            ToastPlacement.Margin + ToastPlacement.RibbonClearance, 440);
        VerifyFixedGeometry("top-docked-96",
            new ToastBounds(0, 0, 1920, 1080), new ToastBounds(0, 96, 1920, 984),
            96, ToastPlacement.Margin);
        VerifyFixedGeometry("negative-monitor",
            new ToastBounds(-1920, 0, 1920, 1080), new ToastBounds(-1920, 0, 1920, 1040),
            ToastPlacement.Margin + ToastPlacement.RibbonClearance, -1920 + ToastPlacement.Margin);

        // T03a.3: default manager (no injected geometry) clamps zero-origin fallback to live SystemParameters.WorkArea.
        var aggregator = new ActivityAggregator();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator);
        try
        {
            if (!aggregator.RecordResult("revit_list_rooms", "Done", true, null, true))
                throw new Exception("The first activity result did not request a render.");
            manager.Render();
            Pump();
            var first = Current(manager);
            if (first == null)
                throw new Exception("The first activity card was not created.");
            var work = SystemParameters.WorkArea;
            AssertPosition(first, Math.Max(work.Top, ToastPlacement.Margin + ToastPlacement.RibbonClearance),
                Math.Max(work.Left, ToastPlacement.Margin));
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
        Console.WriteLine("PASS: first placement from unset WPF coordinates via manager (zero-origin, docked work areas, negative monitor, live WorkArea)");
    }

    private static void CheckBrandingFollowsPreference()
    {
        const string expectedTitle = "Revit";
        var show = false;
        var aggregator = new ActivityAggregator();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, showBranding: () => show);
        try
        {
            if (!aggregator.RecordResult("List Rooms", "Done", true, null, true))
                throw new Exception("The first activity result did not request a render.");
            manager.Render();
            Pump();
            var window = Current(manager);
            if (window == null)
                throw new Exception("The activity card was not created.");
            var footer = BrandRow(window);
            if (TitleText(window) != expectedTitle || ToolText(window) != "List Rooms"
                || footer.Visibility != Visibility.Collapsed)
                throw new Exception("A card opened with branding off must omit the wordmark row.");
            show = true;
            manager.ApplyShowBranding();
            Pump();
            if (TitleText(window) != expectedTitle || ToolText(window) != "List Rooms"
                || footer.Visibility != Visibility.Collapsed)
                throw new Exception("Turning branding on keeps the resting Dynamic Island compact until hover.");
        }
        finally { manager.DismissAllImmediate(); }
        Console.WriteLine("PASS: new and open cards follow the branding preference");
    }

    private static void CheckIdentityRow()
    {
        var snapshot = new ActivitySnapshot(1, false, 1, 0, 0, "List Rooms", "Done", true, false);

        var window = new McpToastWindow(snapshot, null, null, null, null, null,
            instanceIdentity: "Revit 2027");
        try
        {
            if (TitleText(window) != "Revit 2027" || ToolText(window) != "List Rooms")
                throw new Exception("The title must carry the app and year above the tool.");
            window.SetShowBranding(false);
            if (TitleText(window) != "Revit 2027" || BrandRow(window).Visibility != Visibility.Collapsed)
                throw new Exception("Turning branding off must keep the title and collapse the wordmark row.");
            window.SetShowBranding(true);
            if (TitleText(window) != "Revit 2027" || BrandRow(window).Visibility != Visibility.Collapsed)
                throw new Exception("Turning branding on keeps the resting Dynamic Island collapsed until hover.");
        }
        finally { window.CloseImmediate(); }

        var plain = new McpToastWindow(snapshot, null, null, null, null, null);
        try
        {
            if (TitleText(plain) != "Revit")
                throw new Exception("A card without instance metadata must still name the app.");
        }
        finally { plain.CloseImmediate(); }
        Console.WriteLine("PASS: title names the instance independently of branding");
    }

    private static void CheckThumbnailRow()
    {
        var png = WriteTempPng();
        var snapshot = new ActivitySnapshot(1, false, 1, 0, 1, "Capture View", "Saved", true, false,
            imagePath: png);

        var window = new McpToastWindow(snapshot, null, null, null, null, null);
        try
        {
            var host = (Border)typeof(McpToastWindow)
                .GetField("_thumbnailRow", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(window);
            var image = (Image)typeof(McpToastWindow)
                .GetField("_thumbnailImage", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(window);
            WaitUntil(() => host.Visibility == Visibility.Visible && image.Source != null, 1500);
            if (host.Visibility != Visibility.Visible || image.Source == null)
                throw new Exception("A capture result must render its thumbnail in the card.");

            // A newer result without an image collapses the row again.
            window.Update(new ActivitySnapshot(1, false, 2, 0, 1, "List Rooms", "Done", true, false));
            if (host.Visibility != Visibility.Collapsed || image.Source != null)
                throw new Exception("The thumbnail must clear when the latest result has no image.");

            // An unsafe path never renders (validated asynchronously off UI thread).
            window.Update(new ActivitySnapshot(1, false, 3, 0, 1, "Capture View", "Saved", true, false,
                imagePath: @"C:\Windows\System32\cmd.exe.png"));
            Pump();
            if (host.Visibility != Visibility.Collapsed || image.Source != null)
                throw new Exception("An out-of-allowlist path must not render a thumbnail.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: latest-capture thumbnail shows, clears and rejects unsafe paths");
    }

    private static string WriteTempPng()
    {
        var path = Path.Combine(Path.GetTempPath(), "rvtmcp-toast-check.png");
        // 1x1 transparent PNG
        var bytes = new byte[]
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44,
            0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F,
            0x15, 0xC4, 0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00,
            0x01, 0x00, 0x00, 0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49,
            0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82
        };
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string ToolText(McpToastWindow window)
    {
        var tool = (TextBlock)typeof(McpToastWindow).GetField("_toolText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        return tool.Text;
    }

    private static string TitleText(McpToastWindow window)
    {
        var title = (TextBlock)typeof(McpToastWindow).GetField("_titleText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        return PlainText(title);
    }

    /// <summary>Text of a TextBlock built from Runs (TextBlock.Text stays empty then).</summary>
    internal static string PlainText(TextBlock block)
    {
        if (block.Inlines.Count == 0) return block.Text;
        var text = new System.Text.StringBuilder();
        foreach (var inline in block.Inlines)
            if (inline is System.Windows.Documents.Run run) text.Append(run.Text);
        return text.ToString();
    }

    private static Grid BrandRow(McpToastWindow window)
    {
        return (Grid)typeof(McpToastWindow).GetField("_brandRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
    }

    private static void CheckSingleActivityCard()
    {
        var aggregator = new ActivityAggregator();
        // Pin motion on: the fade assertions below must not depend on the machine's
        // Windows animation setting (with it off, a dismissed card closes instantly).
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, motionEnabled: () => true);
        try
        {
            for (var i = 0; i < 100; i++)
            {
                if (aggregator.RecordResult("revit_list_rooms", "Done", true, null, true))
                    manager.Render();
            }
            Pump();

            var first = Current(manager);
            if (first == null)
                throw new Exception("The activity card was not created.");
            var firstId = first.CardId;
            var stableHeight = first.ActualHeight;

            if (aggregator.RecordResult("revit_list_rooms", "Updated", true, null, true))
                manager.Render();
            Pump();
            var updated = Current(manager);
            if (!ReferenceEquals(first, updated) || updated.CardId != firstId)
                throw new Exception("A result update must reuse the one visible window and CardId.");
            if (Math.Abs(updated.ActualHeight - stableHeight) > 0.1)
                throw new Exception("Updating an activity card changed its height.");

            if (!aggregator.Dismiss(firstId))
                throw new Exception("The current card could not be dismissed.");
            manager.Render(); // begin the one-way fade

            if (aggregator.RecordResult("revit_list_rooms", "New card", true, null, true))
                manager.Render(); // force-closes the fading card before creating the new one
            Pump();
            var replacement = Current(manager);
            if (replacement == null || replacement.CardId == firstId)
                throw new Exception("A result during fade must create one replacement card.");

            if (!aggregator.Dismiss(replacement.CardId))
                throw new Exception("The replacement card could not enter its fade.");
            manager.Render();
            if (!aggregator.Reset())
                throw new Exception("Turning toast off during fade did not clear the card.");
            manager.Render();
            Pump();
            if (Current(manager) != null)
                throw new Exception("Turning toast off during fade left a topmost window behind.");

            if (!aggregator.RecordResult("revit_list_rooms", "Restored", true, null, true))
                throw new Exception("The post-toggle activity result did not request a render.");
            manager.Render();
            Pump();
            replacement = Current(manager);
            if (replacement == null)
                throw new Exception("The activity card did not return after the toggle test.");

            if (!aggregator.Tick(false))
                throw new Exception("Minimized/modal frame did not park the visible card.");
            manager.Render();
            Pump();
            if (Current(manager) != null)
                throw new Exception("Parking a card left a topmost window behind.");

            if (!aggregator.FlushIfUsable(true))
                throw new Exception("A parked card did not flush when the frame became usable.");
            manager.Render();
            Pump();
            if (Current(manager) == null)
                throw new Exception("The parked activity card was not restored.");

            manager.DismissAllImmediate();
            if (Current(manager) != null)
                throw new Exception("DismissAllImmediate left a toast window behind.");

            if (!aggregator.RecordResult("revit_list_rooms", "After shutdown", true, null, true))
                throw new Exception("DismissAllImmediate left the aggregator render request stuck.");
            manager.Render();
            Pump();
            if (Current(manager) == null)
                throw new Exception("A result after DismissAllImmediate was not rendered.");
        }
        finally
        {
            manager.DismissAllImmediate();
        }
    }

    private static void CheckStationaryPointerFiltering()
    {
        var snapshot = new ActivitySnapshot(1, false, 1, 0, 0, "List Rooms", "Done", true, false);
        var window = new McpToastWindow(snapshot, null, null, null, null, null,
            () => new Point(100, 200));
        try
        {
            window.CapturePointerBaseline();
            var changed = (bool)typeof(McpToastWindow)
                .GetMethod("PointerPositionChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(window, null);
            if (changed)
                throw new Exception("A stationary pointer was treated as a real MouseEnter/Leave event.");
            window.SetPosition(30, 30);
            window.Show();
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            Pump();
            if (BrandRow(window).Visibility != Visibility.Collapsed)
                throw new Exception("A stationary pointer must not reveal the wordmark.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: stationary pointer baseline filters synthetic WPF events");
    }

    private static void CheckStatusAndClickLifecycle()
    {
        var aggregator = new ActivityAggregator();
        string opened = null;
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator,
            onOpenReport: reportId => opened = reportId);
        try
        {
            if (!aggregator.ShowStatus("Agent connected", "rvt-mcp is ready", 6))
                throw new Exception("The status card did not request a render.");
            manager.Render();
            Pump();

            var window = Current(manager);
            if (window == null || window.ViewModel.Title != "Agent connected")
                throw new Exception("The status card was not rendered in the shared slot.");

            var closeHost = (Border)typeof(McpToastWindow)
                .GetField("_closeHost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(window);
            var closeArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            };
            closeHost.RaiseEvent(closeArgs);
            Pump();
            if (Current(manager) != null)
                throw new Exception("Clicking the × control did not dismiss the status card.");

            if (!aggregator.ShowStatus("Agent connected", "rvt-mcp is ready", 6))
                throw new Exception("The status card could not be recreated for the click test.");
            manager.Render();
            Pump();
            window = Current(manager);
            if (window == null)
                throw new Exception("The recreated status card was not rendered.");

            const string reportId = "0123456789abcdef0123456789abcdef";
            var click = typeof(McpToastManager).GetMethod(
                "OnReportClicked",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (click == null)
                throw new Exception("The manager report-click callback seam is missing.");
            click.Invoke(manager, new object[] { reportId });
            Pump();

            if (opened != reportId)
                throw new Exception("A report row click did not reach the host callback with its report id.");
            if (!ReferenceEquals(Current(manager), window))
                throw new Exception("Opening a report must keep the toast open (only × or idle dismisses it).");

            Console.WriteLine("PASS: status card uses the shared slot, × dismisses, and a report row click reaches the host with its report id without hiding the toast");
        }
        finally
        {
            manager.DismissAllImmediate();
        }
    }

    /// <summary>
    /// Through the manager: pausing keeps the open card and offers Resume.
    /// </summary>
    private static void CheckPauseKeepsTheCard()
    {
        var aggregator = new ActivityAggregator();
        var paused = false;
        var pauses = 0;
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, motionEnabled: () => false,
            isPaused: () => paused, setPaused: value => { pauses++; paused = value; return paused; });
        try
        {
            if (aggregator.RecordResult("List Rooms", "Done", true, null, true)) manager.Render();
            Pump();
            var window = Current(manager);
            var pause = (Border)typeof(McpToastWindow).GetField("_snoozeButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (window == null || pause.Visibility != Visibility.Visible)
                throw new Exception("A manager given a pause action must offer the pause button.");
            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            pause.RaiseEvent(click);
            Pump();
            var label = (System.Windows.Documents.Run)typeof(McpToastWindow).GetField("_pauseText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (pauses != 1 || !paused || !ReferenceEquals(Current(manager), window) || !window.IsVisible || !label.Text.Contains("Resume"))
                throw new Exception("Pausing must keep the open card and offer Resume.");
            if (aggregator.RecordResult("List Rooms", "Done again", true, null, true)) manager.Render();
            Pump();
            if (!ReferenceEquals(Current(manager), window) || !label.Text.Contains("Resume"))
                throw new Exception("A render while paused must keep the card and its Resume label.");
        }
        finally { manager.DismissAllImmediate(); }
        Console.WriteLine("PASS: the pause button keeps the open card and turns into Resume");
    }

    /// <summary>
    /// Through the manager: clicking the Settings gear icon calls the host callback while keeping the card open.
    /// </summary>
    private static void CheckSettingsKeepsTheCard()
    {
        var aggregator = new ActivityAggregator();
        var opened = 0;
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, motionEnabled: () => false,
            onOpenSettings: () => opened++);
        try
        {
            if (aggregator.RecordResult("List Rooms", "Done", true, null, true)) manager.Render();
            Pump();
            var window = Current(manager);
            var settings = (Border)typeof(McpToastWindow).GetField("_settingsButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (window == null || settings.Visibility != Visibility.Visible)
                throw new Exception("A manager given a settings action must offer the settings icon button.");
            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            settings.RaiseEvent(click);
            Pump();
            if (!click.Handled || opened != 1 || !ReferenceEquals(Current(manager), window) || !window.IsVisible)
                throw new Exception("Opening Settings from the expanded card must invoke the callback once and keep the card open.");
        }
        finally { manager.DismissAllImmediate(); }

        var plainAggregator = new ActivityAggregator();
        var plainManager = new McpToastManager(Dispatcher.CurrentDispatcher, plainAggregator, motionEnabled: () => false);
        try
        {
            if (plainAggregator.RecordResult("List Rooms", "Done", true, null, true)) plainManager.Render();
            Pump();
            var window = Current(plainManager);
            var settings = (Border)typeof(McpToastWindow).GetField("_settingsButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (window == null || settings.Visibility != Visibility.Collapsed)
                throw new Exception("A manager without a settings action must hide the settings icon button.");
        }
        finally { plainManager.DismissAllImmediate(); }
        Console.WriteLine("PASS: the settings icon invokes the host callback and keeps the open card");
    }

    private static McpToastWindow Current(McpToastManager manager)
    {
        return (McpToastWindow)typeof(McpToastManager)
            .GetField("_window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .GetValue(manager);
    }

    private static void WaitUntil(Func<bool> condition, int maxMilliseconds)
    {
        var start = Environment.TickCount;
        while (!condition() && unchecked(Environment.TickCount - start) < maxMilliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void AssertPosition(McpToastWindow window, double top, double left)
    {
        if (double.IsNaN(window.Top) || double.IsInfinity(window.Top)
            || double.IsNaN(window.Left) || double.IsInfinity(window.Left)
            || Math.Abs(window.Top - top) > 1 || Math.Abs(window.Left - left) > 1)
            throw new Exception($"Expected ({top}, {left}); got ({window.Top}, {window.Left}).");
    }
}
