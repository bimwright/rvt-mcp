using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Views.Toast;

internal static class ToastVisualTests
{
    internal static void Run()
    {
        CheckRollingNumbers();
        CheckOdometerRolling();
        CheckThumbnailFrame();
        CheckThumbnailMotion();
        CheckThumbnailAsyncSafetyAndClickTarget();
        CheckBrandReveal();
        CheckHiddenBrand();
        CheckReducedMotionAndStatus();
        CheckPalette();
        CheckOpticalGlassAndWowEffects();
        CheckEventWave();
        CheckStatusMark();
        CheckWaitingAndCancelledStates();
        CheckShadowAndWaveFitWindow();
        CheckReportCounterClickAndFilter();
        CheckReportWave();
        CheckGlassOpacityAndPreview();
        CheckAppLine();
        CheckCountsShowOnlyInTheOpenCard();
        CheckRimLight();
        CheckRimLightFollowsTheIdleTime();
        CheckLightweightPerfInvariants();
    }

    private static void CheckRollingNumbers()
    {
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 9, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => cursor, () => true);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(350);
            var number = Field<RollingToastNumber>(window, "_successCount");
            var failures = Field<RollingToastNumber>(window, "_failedCount");
            var captured = Field<RollingToastNumber>(window, "_captureCount");
            var reports = Field<RollingToastNumber>(window, "_reportCount");

            // While compact (dock collapsed), counters track values immediately without wasting animation clocks.
            window.Update(new ActivitySnapshot(1, false, 9, 0, 1, "Capture View", "Saved", true, false));
            if (captured.Value != 1 || captured.IsRolling || number.IsRolling)
                throw new Exception("Hidden dock must update counts without running rolling animations while compact.");

            // Expand the Dynamic Island so the counter dock is visible, then verify rolling counters.
            cursor = new Point(24, 12);
            RaisePointer(window, Mouse.MouseEnterEvent);
            WaitUntil(() => window.HasExpandedRows, 500);
            Pump(200);
            // The capture above is still being written on the mark; on a slow display that delays the first frame of the roll.
            var mark = Field<ToastStatusMark>(window, "_mark");
            WaitUntil(() => !mark.IsPlaying, 2000);
            window.UpdateLayout();
            var width = window.ActualWidth;
            var height = window.ActualHeight;
            window.Update(new ActivitySnapshot(1, false, 10, 0, 2, "Capture View", "Saved", true, false));
            Pump(45);
            if (number.Value != 10 || captured.Value != 2 || failures.Value != 0)
                throw new Exception("Snapshot counters were not applied.");
            if (!number.IsRolling || number.RollProgress <= 0 || number.RollProgress >= 1)
                throw new Exception($"Expected a vertical roll in flight, got progress {number.RollProgress}.");
            if (failures.IsRolling)
                throw new Exception("Unchanged counters must not animate.");
            var brandCell = Field<Grid>(window, "_brandCell");
            var brandOpacity = brandCell.Opacity;
            window.RefreshLocalization();
            if (Math.Abs(brandCell.Opacity - brandOpacity) > 0.01)
                throw new Exception("Localization refresh replayed the brand animation.");

            // A burst keeps retargeting one roll; the last value wins, without a queue of animations.
            for (var i = 11; i <= 110; i++)
                window.Update(new ActivitySnapshot(1, false, i, 1, 2, "List Rooms", "Done", true, true));
            Pump(900);
            if (number.Value != 110 || number.IsRolling || number.ColumnCount != 3 || number.RollPosition != 110)
                throw new Exception("A burst did not settle at the last counter value.");
            if (Math.Abs(window.ActualWidth - width) > .1 || Math.Abs(window.ActualHeight - height) > .1)
                throw new Exception($"Counter changes resized the card (before={width:0.###}x{height:0.###}, after={window.ActualWidth:0.###}x{window.ActualHeight:0.###}).");
            window.Update(new ActivitySnapshot(1, false, int.MaxValue, 1, 2, "List Rooms", "Done", true, true));
            Pump(900);
            if (number.Value != int.MaxValue || number.ColumnCount != 10 || number.IsRolling
                || Math.Abs(window.ActualWidth - width) > .1)
                throw new Exception("Large counts must fit without widening the card.");
            window.Update(new ActivitySnapshot(1, false, int.MaxValue, 1, 2, "Agent sent a report", "Done", true, true, reports: 1));
            window.CloseImmediate();
            if (number.IsRolling || reports.IsRolling)
                throw new Exception("Closed window retained counter animation clocks.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: rolling counters (idle while compact, smooth while expanded), unchanged values, digit growth, burst settling and cleanup");
    }

    private static void CheckOdometerRolling()
    {
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 9, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => cursor, () => true);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(350);
            cursor = new Point(24, 12);
            RaisePointer(window, Mouse.MouseEnterEvent);
            WaitUntil(() => window.HasExpandedRows, 500);
            Pump(200);
            var number = Field<RollingToastNumber>(window, "_successCount"); // starts at 9

            // Gaining a digit opens the new column gradually instead of shifting the row in one step.
            window.UpdateLayout();
            var oneDigit = number.ActualWidth;
            window.Update(new ActivitySnapshot(1, false, 10, 0, 0, "List Rooms", "Done", true, false));
            var widths = Sample(() => { window.UpdateLayout(); return number.ActualWidth; }, () => !number.IsRolling);
            var twoDigits = widths[widths.Count - 1];
            if (twoDigits < oneDigit + 4)
                throw new Exception($"A second digit must widen the number ({oneDigit} -> {twoDigits}).");
            AssertGradual(widths, oneDigit, twoDigits, "The new digit column");
            if (number.RollPosition != 10)
                throw new Exception("The number did not settle after gaining a digit.");

            // Only the digits that change move: 10 -> 11 rolls the ones column, 19 -> 20 rolls both.
            window.Update(new ActivitySnapshot(1, false, 11, 0, 0, "List Rooms", "Done", true, false));
            if (number.RollingColumnCount != 1)
                throw new Exception($"10 -> 11 must roll only the ones digit, {number.RollingColumnCount} columns rolled.");
            Pump(900);
            window.Update(new ActivitySnapshot(1, false, 19, 0, 0, "List Rooms", "Done", true, false));
            Pump(900);
            window.Update(new ActivitySnapshot(1, false, 20, 0, 0, "List Rooms", "Done", true, false));
            if (number.RollingColumnCount != 2)
                throw new Exception($"19 -> 20 must roll both digits, {number.RollingColumnCount} columns rolled.");
            Pump(900);

            // A result that arrives mid-roll continues from where the digit is; it never jumps back.
            window.Update(new ActivitySnapshot(1, false, 21, 0, 0, "List Rooms", "Done", true, false));
            var clock = Stopwatch.StartNew();
            while (number.RollPosition < 20.15 && clock.ElapsedMilliseconds < 1000)
                Pump(5);
            var before = number.RollPosition;
            if (before < 20.15 || before > 20.97)
                throw new Exception($"Expected to catch the ones digit mid-roll, at {before}.");
            window.Update(new ActivitySnapshot(1, false, 22, 0, 0, "List Rooms", "Done", true, false));
            var after = number.RollPosition;
            if (Math.Abs(after - before) > 0.02)
                throw new Exception($"A new value must continue the roll, not restart it ({before} -> {after}).");
            var positions = Sample(() => number.RollPosition, () => !number.IsRolling);
            AssertGradual(positions, after, 22, "The retargeted roll");
            if (number.RollPosition != 22)
                throw new Exception("The roll did not settle on the newest value.");

            // A jump that adds several digits rolls each new digit in by one step, not through the alphabet.
            window.Update(new ActivitySnapshot(1, false, 4000, 0, 0, "List Rooms", "Done", true, false));
            if (number.ColumnCount != 4 || number.RollingColumnCount != 4)
                throw new Exception($"22 -> 4000 must move all four columns ({number.RollingColumnCount} of {number.ColumnCount}).");
            Sample(() => number.RollPosition, () => !number.IsRolling);
            if (number.RollPosition != 4000)
                throw new Exception("The number did not settle on the jump.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: odometer digits widen gradually, only changed digits roll, and a roll continues on retarget");
    }

    private const double ThumbnailRow = 162; // 6 gap + 156 frame

    /// <summary>Sample rendered frames, rather than timer ticks between WPF animation-clock updates.</summary>
    private static List<double> Sample(Func<double> read, Func<bool> done, int maxMilliseconds = 2000)
    {
        var values = new List<double> { read() };
        if (!done())
        {
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(maxMilliseconds) };
            EventHandler rendered = (_, __) =>
            {
                values.Add(read());
                if (done()) frame.Continue = false;
            };
            timeout.Tick += (_, __) => frame.Continue = false;
            CompositionTarget.Rendering += rendered;
            try
            {
                timeout.Start();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timeout.Stop();
                CompositionTarget.Rendering -= rendered;
            }
        }
        if (!done())
            throw new Exception("The animation did not finish in time.");
        values.Add(read());
        return values;
    }

    /// <summary>
    /// A gradual move: only ever toward <paramref name="to"/>, never past it, with values in between. A layer that the
    /// card removes when its animation completes has no frame at the end value, and how late its last frame is depends on
    /// the machine: pass <paramref name="removedAtEnd"/> and check every frame and the settled state instead.
    /// </summary>
    private static void AssertGradual(List<double> samples, double from, double to, string what, bool removedAtEnd = false)
    {
        var trace = string.Join(", ", samples.Select(v => v.ToString("0.##")));
        var sign = Math.Sign(to - from);
        var margin = Math.Max(0.02, Math.Abs(to - from) * 0.03); // "in between" means clear of both ends
        var between = 0;
        for (var i = 0; i < samples.Count; i++)
        {
            var v = samples[i];
            if ((v - from) * sign < -0.01 || (to - v) * sign < -0.01)
                throw new Exception($"{what} went outside {from} .. {to}: [{trace}].");
            if (i > 0 && (v - samples[i - 1]) * sign < -0.01)
                throw new Exception($"{what} moved backwards: [{trace}].");
            if (Math.Abs(v - from) > margin && Math.Abs(v - to) > margin)
                between++;
        }
        if (between == 0)
            throw new Exception($"{what} jumped from {from} to {to} without passing through anything in between: [{trace}].");
        if (!removedAtEnd && Math.Abs(samples[samples.Count - 1] - to) > margin)
            throw new Exception($"{what} ended at {samples[samples.Count - 1]}, not {to}: [{trace}].");
    }

    private static string WritePng(string name, int width, int height)
    {
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < pixels.Length; i += 3)
        {
            pixels[i] = 0x60; pixels[i + 1] = 0x50; pixels[i + 2] = 0x40;
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        var path = Path.Combine(Path.GetTempPath(), name);
        using (var stream = File.Create(path))
            encoder.Save(stream);
        return path;
    }

    private static ActivitySnapshot CaptureSnapshot(string image) =>
        new ActivitySnapshot(1, false, 10, 0, image == null ? 0 : 1, "Capture View", "Saved", true, false, imagePath: image);

    private static void CheckThumbnailFrame()
    {
        var wide = WritePng("rvtmcp-toast-frame-wide.png", 400, 100);
        var tall = WritePng("rvtmcp-toast-frame-tall.png", 100, 400);
        var window = Create(motion: false);
        try
        {
            window.SetPosition(50, 50);
            window.Show();
            Pump(50);
            var host = Field<Border>(window, "_thumbnailHost");
            var imageFrame = Field<Border>(window, "_thumbnailImageFrame");
            var backFrame = Field<Border>(window, "_thumbnailBackFrame");
            var image = Field<Image>(window, "_thumbnailImage");
            if (host.Background != Brushes.Transparent)
                throw new Exception("Thumbnail slot background must stay transparent so narrow/portrait captures never show dark side bars.");
            Size? frame = null;
            double? cardHeight = null;
            foreach (var path in new[] { wide, tall })
            {
                window.Update(CaptureSnapshot(path));
                WaitUntil(() => string.Equals(window.DisplayedThumbnailPath, path, StringComparison.Ordinal) && image.Source != null, 1000);
                window.UpdateLayout();
                if (backFrame.Visibility != Visibility.Collapsed)
                    throw new Exception("Resting thumbnail must collapse the back cross-fade frame.");
                var centre = image.TranslatePoint(new Point(image.ActualWidth / 2, image.ActualHeight / 2), host);
                if (Math.Abs(centre.X - host.ActualWidth / 2) > 0.6 || Math.Abs(centre.Y - host.ActualHeight / 2) > 0.6)
                    throw new Exception($"The capture must be centred on both axes: image centre {centre}, frame {host.ActualWidth}x{host.ActualHeight}.");
                var border = imageFrame.BorderThickness.Left;
                if (Math.Abs(imageFrame.ActualWidth - (image.ActualWidth + 2 * border)) > 0.6
                    || Math.Abs(imageFrame.ActualHeight - (image.ActualHeight + 2 * border)) > 0.6)
                    throw new Exception("The hairline border frame must hug the image tightly with zero side bars.");
                if (imageFrame.ActualWidth > host.ActualWidth + 0.5 || imageFrame.ActualHeight > host.ActualHeight + 0.5)
                    throw new Exception("The capture must fit inside the slot.");
                // Letterboxed, not stretched: the wide one fills the width, the tall one the height.
                var fillsWidth = Math.Abs(imageFrame.ActualWidth - host.ActualWidth) < 0.6;
                var fillsHeight = Math.Abs(imageFrame.ActualHeight - host.ActualHeight) < 0.6;
                if (path == wide ? !fillsWidth || fillsHeight : fillsWidth || !fillsHeight)
                    throw new Exception("The capture must keep its aspect ratio inside the slot.");
                var size = new Size(host.ActualWidth, host.ActualHeight);
                if (frame != null && (Math.Abs(frame.Value.Width - size.Width) > 0.1 || Math.Abs(frame.Value.Height - size.Height) > 0.1))
                    throw new Exception("The slot must keep one size for every capture shape.");
                if (cardHeight != null && Math.Abs(cardHeight.Value - window.ActualHeight) > 0.1)
                    throw new Exception("The card must not change height between capture shapes.");
                frame = size;
                cardHeight = window.ActualHeight;
            }
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: thumbnail is centred with a tight hairline border over transparent glass, whatever the capture shape");
    }

    internal static void CheckThumbnailMotion()
    {
        var first = WritePng("rvtmcp-toast-motion-a.png", 320, 200);
        var second = WritePng("rvtmcp-toast-motion-b.png", 200, 320);
        var window = Create();
        try
        {
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(350);
            var row = Field<Border>(window, "_thumbnailRow");
            var host = Field<Border>(window, "_thumbnailHost");
            var frontFrame = Field<Border>(window, "_thumbnailImageFrame");
            var backFrame = Field<Border>(window, "_thumbnailBackFrame");
            var front = Field<Image>(window, "_thumbnailImage");
            var back = Field<Image>(window, "_thumbnailBack");
            window.UpdateLayout();
            var closed = window.ActualHeight;
            bool Animated() => row.HasAnimatedProperties || host.HasAnimatedProperties
                || frontFrame.HasAnimatedProperties || backFrame.HasAnimatedProperties
                || front.HasAnimatedProperties || back.HasAnimatedProperties;
            double CardHeight() { window.UpdateLayout(); return window.ActualHeight; }

            // Opens asynchronously off UI thread: locks HWND once while smoothly morphing row height + opacity.
            var sizeChanges = 0;
            window.SizeChanged += (_, __) => sizeChanges++;
            window.Update(CaptureSnapshot(first));
            WaitUntil(() => row.Visibility == Visibility.Visible && row.HasAnimatedProperties, 800);
            var openHeight = new List<double>();
            var fadeIn = Sample(() =>
            {
                openHeight.Add(row.Height);
                return host.Opacity;
            }, () => !Animated());
            AssertGradual(fadeIn, 0, 1, "Fading the thumbnail in");
            AssertGradual(openHeight, 0, ThumbnailRow, "Morphing the thumbnail open");
            if (row.Height != ThumbnailRow || host.Opacity != 1 || front.Source == null)
                throw new Exception("The thumbnail did not settle open.");
            if (sizeChanges > 1)
                throw new Exception($"Opening the thumbnail must resize the HWND once, got {sizeChanges}.");
            var open = CardHeight();

            // A newer capture cross-fades over the old one and the card keeps its size.
            window.Update(CaptureSnapshot(second));
            WaitUntil(() => back.Source != null && frontFrame.HasAnimatedProperties, 800);
            var drift = 0.0;
            var backSeen = false;
            var overlap = 0.0;
            var backFade = new List<double>();
            var incoming = Sample(() =>
            {
                drift = Math.Max(drift, Math.Abs(CardHeight() - open));
                if (back.Source != null)
                {
                    backSeen = true;
                    backFade.Add(backFrame.Opacity);
                    overlap = Math.Max(overlap, frontFrame.Opacity + backFrame.Opacity);
                }
                return frontFrame.Opacity;
            }, () => !Animated());
            AssertGradual(incoming, 0, 1, "The new capture fading in");
            AssertGradual(backFade, 1, 0, "The old capture fading out", removedAtEnd: true);
            if (overlap > 1.4) // 1.31 at most with the two fade curves
                throw new Exception($"The old capture must fade out as the new one fades in, got {overlap:0.##} together.");
            if (!backSeen || back.Source != null || backFrame.Visibility != Visibility.Collapsed || front.Source == null || frontFrame.Opacity != 1)
                throw new Exception("The cross-fade did not settle on the new capture.");
            if (drift > 0.5)
                throw new Exception("Swapping captures resized the card.");

            // Closes: morphs height + opacity down inside locked HWND, then releases HWND once on settle.
            var sizeChangesBeforeClose = sizeChanges;
            window.Update(CaptureSnapshot(null));
            var fadeOut = new List<double>();
            var closeHeight = new List<double>();
            var shrankBeforeFading = false;
            var fadeLag = 0.0;
            var closing = Sample(() =>
            {
                var height = CardHeight();
                if (row.Visibility == Visibility.Visible)
                {
                    fadeOut.Add(host.Opacity);
                    closeHeight.Add(row.Height);
                    fadeLag = Math.Max(fadeLag, host.Opacity - row.Height / ThumbnailRow);
                    if (height < open - 1 && host.Opacity >= 1)
                        shrankBeforeFading = true;
                }
                return host.Opacity;
            }, () => row.Visibility == Visibility.Collapsed && !Animated());
            AssertGradual(fadeOut, 1, 0, "Fading the thumbnail out", removedAtEnd: true);
            AssertGradual(closeHeight, ThumbnailRow, 0, "Morphing the thumbnail closed", removedAtEnd: true);
            if (fadeLag > 0.2) // 0.08 at most with the two close curves
                throw new Exception($"The thumbnail must fade at least as fast as its row closes, lagged by {fadeLag:0.##}.");
            if (row.Height != 0)
                throw new Exception($"The closed thumbnail row still has a height of {row.Height}.");
            if (shrankBeforeFading)
                throw new Exception("The card collapsed before the thumbnail finished fading.");
            if (sizeChanges - sizeChangesBeforeClose > 1)
                throw new Exception($"Closing the thumbnail must resize the HWND once, got {sizeChanges - sizeChangesBeforeClose}.");
            if (front.Source != null || back.Source != null)
                throw new Exception("The closed thumbnail still holds its images.");

            // Closing and reopening in quick succession ends fully open, not half-way.
            window.Update(CaptureSnapshot(first));
            Pump(40);
            window.Update(CaptureSnapshot(null));
            Pump(40);
            window.Update(CaptureSnapshot(second));
            WaitUntil(() => row.Visibility == Visibility.Visible && !Animated() && front.Source != null, 1000);
            if (row.Visibility != Visibility.Visible || row.Height != ThumbnailRow || host.Opacity != 1
                || front.Source == null || back.Source != null)
                throw new Exception("An interrupted close must still end fully open.");

            window.CloseImmediate();
            if (Animated())
                throw new Exception("Closed window retained thumbnail animation clocks.");
        }
        finally { window.CloseImmediate(); }

        var still = Create(motion: false);
        try
        {
            still.SetPosition(50, 50);
            still.Show();
            var row = Field<Border>(still, "_thumbnailRow");
            still.Update(CaptureSnapshot(first));
            WaitUntil(() => row.Visibility == Visibility.Visible && string.Equals(still.DisplayedThumbnailPath, first, StringComparison.Ordinal), 1000);
            if (row.Visibility != Visibility.Visible || row.Height != ThumbnailRow || row.HasAnimatedProperties)
                throw new Exception("Reduced motion must open the thumbnail cleanly without animation clocks.");
            still.Update(CaptureSnapshot(null));
            if (row.Visibility != Visibility.Collapsed || row.HasAnimatedProperties)
                throw new Exception("Reduced motion must close the thumbnail at once.");
        }
        finally { still.CloseImmediate(); }
        Console.WriteLine("PASS: thumbnail decodes async, opens/cross-fades/closes smoothly inside <=2 HWND resizes, survives interruption, and is instant without motion");
    }

    private static void CheckBrandReveal()
    {
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 9, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => cursor, () => true);
        try
        {
            window.SetPosition(50, 50);
            window.CapturePointerBaseline();
            window.Show();
            window.PlayEnterAnimation();
            Pump(180);
            window.UpdateLayout();
            var footer = Field<Grid>(window, "_brandRow");
            var cell = Field<Grid>(window, "_brandCell");
            var brandText = Field<TextBlock>(window, "_brandText");
            var restingHeight = window.ActualHeight;
            if (footer.Visibility != Visibility.Collapsed || cell.HasAnimatedProperties || brandText.OpacityMask != null)
                throw new Exception("The wordmark must stay collapsed in the resting Dynamic Island until hover with zero OpacityMask.");

            cursor = new Point(24, 10);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(40);
            if (footer.Visibility != Visibility.Collapsed)
                throw new Exception("The wordmark must wait briefly so a quick pass does not flash.");

            WaitUntil(() => footer.Visibility == Visibility.Visible, 350);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Visible)
                throw new Exception("A real hover must show the wordmark.");

            window.Update(new ActivitySnapshot(1, false, 10, 0, 0, "List Rooms", "Done", true, false));
            Pump(320);
            if (Math.Abs(cell.Opacity - 0.8) > 0.02 || cell.HasAnimatedProperties)
                throw new Exception($"The wordmark did not settle cleanly at 0.8 opacity (got {cell.Opacity:0.##}).");

            cursor = new Point(28, 14);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(40);
            if (Math.Abs(cell.Opacity - 0.8) > 0.02 || cell.HasAnimatedProperties)
                throw new Exception("A further hover while the wordmark is up must not replay the fade.");

            cursor = new Point(90, 90);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            Pump(420);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Collapsed || cell.HasAnimatedProperties
                || Math.Abs(window.ActualHeight - restingHeight) > 1)
                throw new Exception("Leaving the card must collapse the wordmark and restore the resting Dynamic Island height.");

            cursor = new Point(30, 16);
            RaisePointer(window, Mouse.MouseEnterEvent);
            WaitUntil(() => footer.Visibility == Visibility.Visible, 350);
            if (footer.Visibility != Visibility.Visible)
                throw new Exception("The next hover must reveal the wordmark again.");
            window.CloseImmediate();
            if (cell.HasAnimatedProperties)
                throw new Exception("Close retained brand animation clocks.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: hover fades the wordmark in (0 OpacityMask), holds it, fades it out, and can reveal it again");
    }

    private static void CheckHiddenBrand()
    {
        const string expectedTitle = "Revit";
        string hoverTitle;
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) hoverTitle = "Revit · PID " + process.Id;
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 9, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => cursor, () => true);
        try
        {
            window.SetPosition(50, 50);
            window.CapturePointerBaseline();
            window.Show();
            window.PlayEnterAnimation();
            Pump(50);
            var title = Field<TextBlock>(window, "_titleText");
            var tool = Field<TextBlock>(window, "_toolText");
            var footer = Field<Grid>(window, "_brandRow");
            window.UpdateLayout();
            if (Program.PlainText(title) != expectedTitle || tool.Text != "List Rooms" || footer.Visibility != Visibility.Collapsed)
                throw new Exception("Resting Dynamic Island keeps the brand row collapsed until hover.");
            var restingHeight = window.ActualHeight;

            cursor = new Point(22, 10);
            RaisePointer(window, Mouse.MouseEnterEvent);
            WaitUntil(() => footer.Visibility == Visibility.Visible, 500);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Visible)
                throw new Exception("Hover must reveal the wordmark when branding is enabled.");

            cursor = new Point(80, 80);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            WaitUntil(() => footer.Visibility == Visibility.Collapsed && !window.HasExpandedRows
                && Program.PlainText(title) == expectedTitle && Math.Abs(window.ActualHeight - restingHeight) <= 1, 900);
            window.SetShowBranding(false);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Collapsed || Program.PlainText(title) != expectedTitle
                || Math.Abs(window.ActualHeight - restingHeight) > 1)
                throw new Exception("Hiding branding must keep the resting Dynamic Island collapsed and keep the title.");
            cursor = new Point(40, 12);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(200);
            if (footer.Visibility != Visibility.Collapsed)
                throw new Exception("Branding off must ignore hover.");
            window.Update(new ActivitySnapshot(1, false, 10, 0, 0, "Capture View", "Saved", true, false));
            if (Program.PlainText(title) != hoverTitle || tool.Text != "Capture View")
                throw new Exception("Later results must update the tool line under an unchanged title.");

            cursor = new Point(90, 90);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            WaitUntil(() => !window.HasExpandedRows && Program.PlainText(title) == expectedTitle && Math.Abs(window.ActualHeight - restingHeight) <= 1, 900);
            window.SetShowBranding(true);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Collapsed || Program.PlainText(title) != expectedTitle || tool.Text != "Capture View"
                || Math.Abs(window.ActualHeight - restingHeight) > 1)
                throw new Exception("Turning branding on keeps the resting Dynamic Island collapsed until hover.");
            var cell = Field<Grid>(window, "_brandCell");
            if (cell.HasAnimatedProperties)
                throw new Exception("Turning branding on must not start the fade by itself.");
            cursor = new Point(26, 16);
            RaisePointer(window, Mouse.MouseEnterEvent);
            WaitUntil(() => footer.Visibility == Visibility.Visible, 350);
            if (footer.Visibility != Visibility.Visible)
                throw new Exception("Hover after turning branding on must reveal the wordmark.");
            window.CloseImmediate();
            if (cell.HasAnimatedProperties)
                throw new Exception("Close retained brand animation clocks.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: branding off ignores hover; branding on reveals only while the pointer is on the card");
    }

    /// <summary>One lap of the rim, clockwise from the middle of the left edge; off without motion; stops with the card.</summary>
    private static void CheckRimLight()
    {
        double? progress = 0.02;
        var asked = 0;
        var motion = true;
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 9, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => new Point(-900, -900), () => motion, instanceIdentity: "Revit 2026 · Claude")
        {
            IdleProgress = () => { asked++; return progress; }
        };
        try
        {
            window.SetPosition(50, 50);
            window.CapturePointerBaseline();
            window.Show();
            window.PlayEnterAnimation();
            Pump(300);
            var light = Field<ToastRimLight>(window, "_rimLight");
            var root = Field<Border>(window, "_root");
            double w = root.ActualWidth, h = root.ActualHeight, windowHeight = window.ActualHeight;
            if (light.IsVisible)
                throw new Exception("The rim light must wait for the first tick.");

            Rect At(double value)
            {
                progress = value;
                window.UpdateRimLight();
                window.UpdateLayout();
                return VisualTreeHelper.GetDrawing(light).Bounds;
            }
            void Expect(bool ok, string where, Rect bounds)
            {
                if (!ok) throw new Exception($"The rim light must be {where}: {bounds} on a {w:0.#}x{h:0.#} card.");
            }
            var at = At(0.02);
            Expect(at.Right < 8 && at.Bottom < h / 2 + 2 && at.Top > h / 2 - 22, "just above the middle of the left edge at the start", at);
            at = At(0.25);
            Expect(at.Top < 2 && at.Bottom < h / 2 + 2 && at.Right > w * 0.35 && at.Right < w * 0.65, "on the top edge after a quarter", at);
            at = At(0.5);
            Expect(at.Right > w - 2 && at.Bottom > h / 2 - 3 && at.Bottom < h / 2 + 3, "at the middle of the right edge halfway", at);
            at = At(0.75);
            Expect(at.Bottom > h - 2 && at.Top > h / 2 - 2 && at.Left > w * 0.35 && at.Left < w * 0.65, "on the bottom edge after three quarters", at);
            at = At(1);
            Expect(at.Left < 2 && at.Bottom > h - 2 && at.Top > h / 2 - 3 && at.Top < h / 2 + 3, "back at the middle of the left edge at the end", at);
            if (Math.Abs(window.ActualHeight - windowHeight) > 0.1)
                throw new Exception($"The rim light changed the window height from {windowHeight} to {window.ActualHeight}.");
            AssertNoShaderEffects(window, "rim light");

            Color Stroke() => ((SolidColorBrush)VisualTreeHelper.GetDrawing(light).Children.OfType<GeometryDrawing>().Last().Pen.Brush).Color;
            var onLight = Stroke();
            window.SetDarkTheme(true);
            window.UpdateLayout();
            if (Stroke().R <= onLight.R)
                throw new Exception("The rim light must use its brighter colour on the dark card.");

            asked = 0;
            Pump(400);
            if (asked < 8)
                throw new Exception($"The rim light must follow the screen's frames; it moved {asked} times in 400 ms.");
            progress = null;
            Pump(100);
            asked = 0;
            Pump(150);
            if (light.IsVisible || asked != 0)
                throw new Exception("The rim light must hide and stop its frames when nothing runs out.");

            motion = false;
            At(0.5);
            if (light.IsVisible || Field<bool>(window, "_rimLightRunning"))
                throw new Exception("Reduced motion must keep the rim light off.");
            motion = true;
            At(0.5);
            window.CloseImmediate();
            asked = 0;
            Pump(100);
            if (asked != 0 || Field<bool>(window, "_rimLightRunning"))
                throw new Exception("A closed card must stop its rim light.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: the rim light runs one lap from the middle of the left edge, without resizing the card, and stops with the card or reduced motion");
    }

    private static void CheckRimLightFollowsTheIdleTime()
    {
        var now = TimeSpan.Zero;
        var cursor = new Point(-900, -900);
        var aggregator = new ActivityAggregator(() => 20, () => now);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, motionEnabled: () => true, cursorPosition: () => cursor);
        try
        {
            aggregator.RecordResult("List Rooms", "Done", true, null, true);
            manager.Render();
            Pump(300);
            var window = Field<McpToastWindow>(manager, "_window");
            var light = Field<ToastRimLight>(window, "_rimLight");
            double Progress() => Field<double>(light, "_progress");
            now = TimeSpan.FromSeconds(9);
            Pump(150);
            if (light.IsVisible || Field<bool>(window, "_rimLightRunning"))
                throw new Exception("The light must stay off, without frames, until the last 10 seconds.");
            now = TimeSpan.FromSeconds(15);
            Pump(150);
            if (!light.IsVisible || Math.Abs(Progress() - 0.5) > 0.001)
                throw new Exception($"Halfway through the last 10 seconds the light must be halfway: {Progress()}.");
            aggregator.RecordResult("List Sheets", "Done", true, null, true);
            manager.Render();
            Pump(150);
            if (light.IsVisible || Field<bool>(window, "_rimLightRunning"))
                throw new Exception("A new result must take the light away.");
            now = TimeSpan.FromSeconds(26);
            Pump(150);
            if (!light.IsVisible || Math.Abs(Progress() - 0.1) > 0.001)
                throw new Exception($"The light must start again 10 seconds before the new closing time: {Progress()}.");
            cursor = new Point(20, 10);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(150);
            if (light.IsVisible)
                throw new Exception("A card held open by the pointer must not show the light.");
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
        Console.WriteLine("PASS: the rim light runs in the last 10 seconds only, starts again after a new result and hides while the pointer holds the card");
    }

    private static void CheckReducedMotionAndStatus()
    {
        var window = Create(motion: false);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(50, 50); window.Show(); window.PlayEnterAnimation();
            window.Update(new ActivitySnapshot(1, false, 10, 0, 0, "List Rooms", "Done", true, false));
            var number = Field<RollingToastNumber>(window, "_successCount");
            if (window.Opacity != 1 || window.HasAnimatedProperties || number.IsRolling)
                throw new Exception("Reduced motion must settle the toast and counters without animation.");
            if (Field<Grid>(window, "_brandRow").Visibility != Visibility.Collapsed)
                throw new Exception("Reduced motion must keep the wordmark collapsed until hover.");
            window.BeginClose();
            if (window.IsVisible)
                throw new Exception("Reduced motion close should be immediate.");
        }
        finally { window.CloseImmediate(); }

        var reducedCursor = new Point(4, 4);
        var reduced = new McpToastWindow(
            new ActivitySnapshot(1, false, 1, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => reducedCursor, () => false);
        try
        {
            reduced.CapturePointerBaseline();
            reduced.Show();
            reducedCursor = new Point(18, 4);
            RaisePointer(reduced, Mouse.MouseEnterEvent);
            var cell = Field<Grid>(reduced, "_brandCell");
            if (Field<Grid>(reduced, "_brandRow").Visibility != Visibility.Visible
                || Math.Abs(cell.Opacity - 0.8) > 0.01
                || cell.HasAnimatedProperties)
                throw new Exception("Reduced motion hover must show the wordmark at 0.8 alpha with no animation.");
            reducedCursor = new Point(70, 70);
            RaisePointer(reduced, Mouse.MouseLeaveEvent);
            if (Field<Grid>(reduced, "_brandRow").Visibility != Visibility.Collapsed)
                throw new Exception("Reduced motion leave must collapse the wordmark.");
        }
        finally { reduced.CloseImmediate(); }

        var status = new McpToastWindow(new ActivitySnapshot(2, true, 0, 0, 0, "Connected", "Ready", true, false,
            () => new ActivityStatusText("Connected", "Localized ready")), null, null, null, null, null);
        try
        {
            status.RefreshLocalization();
            if (Field<Viewbox>(status, "_counterRow").Visibility != Visibility.Collapsed
                || Field<TextBlock>(status, "_bodyText").Text != "Localized ready")
                throw new Exception("Status toast must retain a localized summary instead of counters.");
        }
        finally { status.CloseImmediate(); }
        Console.WriteLine("PASS: reduced motion and status summary behavior");
    }

    private static void CheckPalette()
    {
        foreach (var kind in new[] { ToolActivityKind.Read, ToolActivityKind.Write })
        {
            var vm = new McpToastViewModel { Success = true, Kind = kind };
            if (!ReferenceEquals(McpToastTheme.BuildAccentBrush(vm), McpToastTheme.OpticalRimBrush)
                || McpToastTheme.BuildIconBrush(vm) != McpToastTheme.Success)
                throw new Exception("Successful tools must use the neutral optical glass rim and emerald icon ink.");
        }
        var error = new McpToastViewModel { Success = false };
        if (!ReferenceEquals(McpToastTheme.BuildAccentBrush(error), McpToastTheme.OpticalRimBrush)
            || McpToastTheme.BuildIconBrush(error) != McpToastTheme.Error)
            throw new Exception("Errors must keep the neutral optical glass rim (no red card gradient) and crimson icon ink.");
        Console.WriteLine("PASS: neutral optical glass rim with semantic emerald/crimson icon inks");
    }

    private static void CheckOpticalGlassAndWowEffects()
    {
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 1, 0, 0, "Tag Rooms", "Done", true, false),
            null, null, null, null, null, () => cursor, () => true);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(340);
            window.UpdateLayout();

            var root = Field<Border>(window, "_root");
            var glassBody = Field<Border>(window, "_glassBody");
            var slide = Field<TranslateTransform>(window, "_slideTransform");
            var dockGrid = Field<Grid>(window, "_dockGrid");
            var dockCells = Field<Grid[]>(window, "_dockCells");
            var dockSlider = Field<Border>(window, "_dockSlider");
            var dockShift = Field<TranslateTransform>(window, "_dockSliderShift");
            var dockScale = Field<ScaleTransform>(window, "_dockSliderScale");
            var identityRow = Field<Border>(window, "_identityRow");
            var dockExpandRow = Field<Border>(window, "_dockExpandRow");
            var toolText = Field<TextBlock>(window, "_toolText");
            var toolSwapTransform = Field<TranslateTransform>(window, "_toolSwapTransform");
            var mark = Field<ToastStatusMark>(window, "_mark");
            var orbPulse = Field<Border>(window, "_orbPulseRing");
            var orbPulseScale = Field<ScaleTransform>(window, "_orbPulseScale");
            var orbScale = Field<ScaleTransform>(window, "_orbScale");

            AssertNoShaderEffects(window, "resting compact card");

            void AssertLensMatchesColumn(int column, string context)
            {
                window.UpdateLayout();
                var def = dockGrid.ColumnDefinitions[column];
                if (def.ActualWidth <= 0)
                    throw new Exception($"{context}: column {column} was not laid out.");
                if (Math.Abs(dockShift.X - def.Offset) > 0.5 || Math.Abs(dockSlider.ActualWidth - def.ActualWidth) > 0.5)
                    throw new Exception($"{context}: lens ({dockShift.X:0.##}, w={dockSlider.ActualWidth:0.##}) drifted from col {column} ({def.Offset:0.##}, w={def.ActualWidth:0.##}).");
                var content = (FrameworkElement)dockCells[column].Children[0];
                var contentStart = content.TranslatePoint(new Point(0, 0), dockGrid).X;
                var contentEnd = contentStart + content.ActualWidth;
                var lensStart = dockShift.X;
                var lensEnd = dockShift.X + dockSlider.ActualWidth;
                if (contentStart < lensStart - 0.5 || contentEnd > lensEnd + 0.5)
                    throw new Exception($"{context}: column {column} content [{contentStart:0.##}..{contentEnd:0.##}] overflowed lens [{lensStart:0.##}..{lensEnd:0.##}].");
            }

            if (root.CornerRadius != new CornerRadius(McpToastTheme.RestingOuterCornerRadius)
                || glassBody.CornerRadius != new CornerRadius(McpToastTheme.RestingInnerCornerRadius))
                throw new Exception("Resting Dynamic Island pill must keep stadium outer/inner corners.");
            if (glassBody.BorderThickness != new Thickness(1))
                throw new Exception("Inner glass bevel must be uniform 1 DIP around all four sides to avoid a pinched waist.");
            if (dockExpandRow.Visibility != Visibility.Collapsed)
                throw new Exception("Hidden counter dock must stay Collapsed at rest so WPF skips Viewbox/odometer layout during compact bursts.");
            foreach (var isDark in new[] { false, true })
            {
                var p = ToastPalette.For(isDark);
                var rimGrad = (LinearGradientBrush)p.OpticalRimBrush;
                var surfaceGrad = (LinearGradientBrush)McpToastTheme.BuildGlassSurfaceBrush(80, isDark);
                if (rimGrad.StartPoint != new Point(0.5, 0) || rimGrad.EndPoint != new Point(0.5, 1)
                    || surfaceGrad.StartPoint != new Point(0.5, 0) || surfaceGrad.EndPoint != new Point(0.5, 1))
                    throw new Exception($"{(isDark ? "Dark" : "Light")} rim and glass surface must use vertical overhead gradients so horizontal edges stay optically parallel.");
            }

            // Dynamic Island hover open + close with <= 2 HWND SizeChanged events and zero ShaderEffects.
            var sizeChanges = 0;
            var sizeLog = new System.Collections.Generic.List<string>();
            window.SizeChanged += (_, e) => { sizeChanges++; sizeLog.Add($"{e.PreviousSize.Height:0.##}->{e.NewSize.Height:0.##}"); };
            cursor = new Point(25, 15);
            RaisePointer(window, Mouse.MouseEnterEvent);
            WaitUntil(() => window.HasExpandedRows && !dockExpandRow.HasAnimatedProperties, 600);
            Pump(60);
            if (identityRow.Height < 15 || dockExpandRow.Height < 40
                || root.CornerRadius != new CornerRadius(25, 25, 18, 18) || glassBody.CornerRadius != new CornerRadius(23.5, 23.5, 16.5, 16.5))
                throw new Exception("Deliberate hover must expand the Dynamic Island (dock, resting top corners, r18 bottom corners).");
            AssertNoShaderEffects(window, "hover expanded card");

            // While expanded: dock lens slides with elastic stretch, GlassSwap rises cleanly without blur,
            // the mark is written, the orb ripples in semantic colour, and errors NEVER shake.
            AssertLensMatchesColumn(0, "initial en col 0");
            var leftBeforeError = window.Left;
            window.Update(new ActivitySnapshot(1, false, 1, 1, 0, "Set Parameter", "Read-only", false, true));
            if (!dockShift.HasAnimatedProperties || !dockScale.HasAnimatedProperties)
                throw new Exception("Incrementing Failed while expanded must animate the elastic GlassLens to column 1.");
            if (toolText.Effect != null || !toolSwapTransform.HasAnimatedProperties
                || !mark.IsPlaying || !orbPulse.HasAnimatedProperties)
                throw new Exception("Live title & failure updates must trigger blur-free GlassSwap, a written mark, and orb ripple.");
            AssertNoShaderEffects(window, "live failure update");
            for (var sample = 0; sample < 3; sample++)
            {
                Pump(35);
                if (Math.Abs(slide.X) > 0.01 || Math.Abs(window.Left - leftBeforeError) > 0.01)
                    throw new Exception($"Errors must never shake or shift the toast card (slide.X={slide.X}, left={window.Left}).");
            }
            Pump(450);
            WaitUntil(() => !mark.IsPlaying && !orbPulse.HasAnimatedProperties, 1000);
            if (dockShift.HasAnimatedProperties || dockSlider.HasAnimatedProperties || dockScale.HasAnimatedProperties
                || Math.Abs(dockScale.ScaleX - 1.0) > 0.001 || toolText.Effect != null || Math.Abs(toolSwapTransform.Y) > 0.01
                || mark.IsPlaying
                || orbPulse.HasAnimatedProperties || orbPulse.Opacity > 0.01)
                throw new Exception("Dock lens, GlassSwap, the mark and orb ripple did not settle cleanly with zero retained clocks.");
            AssertLensMatchesColumn(1, "en failed col 1");

            // Bug 2 regression: no-op Update and deferred-capture Update (same counts) on a card with HasFailure
            // must NOT trigger a false red ripple.
            window.Update(new ActivitySnapshot(1, false, 1, 1, 0, "Set Parameter", "Read-only", false, true));
            Pump(60);
            if (orbPulse.Opacity > 0.01 || orbPulse.HasAnimatedProperties || mark.IsPlaying)
                throw new Exception($"Duplicate snapshot triggered false feedback (ripple opacity={orbPulse.Opacity}, mark={mark.IsPlaying}).");

            // Orb follows LatestSuccess (turns emerald checkmark again on a later success), while Failed stays crimson.
            if (!ShowsOnly(mark, ToastPalette.Light, ToastEventKind.Error))
                throw new Exception("Failed latest call must render crimson cross in the orb.");

            var deferredCapture = WritePng("rvtmcp-toast-deferred-capture.png", 120, 80);
            window.Update(new ActivitySnapshot(1, false, 1, 1, 0, "Set Parameter", "Read-only", false, true, imagePath: deferredCapture));
            Pump(60);
            if (orbPulse.Opacity > 0.01 || orbPulse.HasAnimatedProperties)
                throw new Exception("Deferred capture tick without counter increase triggered false red ripple.");

            window.Update(new ActivitySnapshot(1, false, 2, 1, 1, "Capture View", "Saved", true, true));
            WaitUntil(() => !mark.IsPlaying, 1500);
            if (!ShowsOnly(mark, ToastPalette.Light, ToastEventKind.Success))
                throw new Exception("A subsequent successful call must restore the emerald checkmark in the orb even when HasFailure is true.");
            Pump(450);
            AssertLensMatchesColumn(2, "en capture col 2");

            window.Update(new ActivitySnapshot(1, false, 3, 1, 1, "List Rooms", "Done", true, true));
            Pump(450);
            AssertLensMatchesColumn(0, "en success col 0");

            // Bug 1 secondary regression: column width grows mid-slide (en 99 -> 100 while sliding col 1 -> col 0).
            window.Update(new ActivitySnapshot(1, false, 99, 2, 1, "Set Parameter", "Failed", false, true));
            Pump(450);
            AssertLensMatchesColumn(1, "en 99 before growth");
            window.Update(new ActivitySnapshot(1, false, 100, 2, 1, "List Rooms", "Done", true, true));
            Pump(450);
            if (dockShift.HasAnimatedProperties || dockSlider.HasAnimatedProperties)
                throw new Exception("Dock lens retained clocks after 99 -> 100 mid-slide growth.");
            AssertLensMatchesColumn(0, "en 99->100 mid-slide col 0");

            // Pointer leave collapses back to the two resting lines in 1 single resize.
            cursor = new Point(120, 120);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            WaitUntil(() => !window.HasExpandedRows && dockExpandRow.Visibility == Visibility.Collapsed, 600);
            Pump(40);
            if (identityRow.Height < 15 || dockExpandRow.Height > 0.1
                || root.CornerRadius != new CornerRadius(McpToastTheme.RestingOuterCornerRadius))
                throw new Exception("Pointer leave must collapse the card back to its two resting lines.");
            if (sizeChanges > 4) // 1 expand + 1 deferred capture thumbnail open + 1 thumbnail close + 1 collapse
                throw new Exception($"Unexpected HWND resize churn during hover/thumbnail cycle: {sizeChanges} [{string.Join(", ", sizeLog)}].");

            // Trigger in-flight effects and verify CloseImmediate clears every clock cleanly.
            window.Update(new ActivitySnapshot(1, false, 101, 2, 1, "Align Views", "Done", true, true));
            window.CloseImmediate();
            if (dockShift.HasAnimatedProperties || dockSlider.HasAnimatedProperties || dockScale.HasAnimatedProperties
                || orbPulse.HasAnimatedProperties || orbPulseScale.HasAnimatedProperties || orbScale.HasAnimatedProperties
                || toolText.Effect != null || toolSwapTransform.HasAnimatedProperties
                || mark.IsPlaying)
                throw new Exception("Closing the toast retained animation clocks.");
        }
        finally { window.CloseImmediate(); }

        // Bug 1 regression: sweep all 15 shipped locales (including de: Erfolge / Fehler / Aufnahmen)
        // with 0-digit and 3-digit counts; lens must match exact Offset & ActualWidth of every column when expanded.
        var enCatalog = RvtMcp.Plugin.Localization.EmbeddedCatalog.Load(typeof(ToastVisualTests).Assembly, "en");
        var locales = new[] { "cs", "de", "en", "es", "fr", "hu", "it", "ja", "ko", "nl", "pl", "pt-BR", "ru", "zh-CN", "zh-TW" };
        try
        {
            foreach (var locale in locales)
            {
                var catalog = locale == "en"
                    ? enCatalog
                    : RvtMcp.Plugin.Localization.EmbeddedCatalog.Load(typeof(ToastVisualTests).Assembly, locale);
                RvtMcp.Plugin.Localization.L.InitializeForTests(
                    RvtMcp.Plugin.Localization.StringTable.Build(locale, catalog, enCatalog, null));
                var locCursor = new Point(10, 10);
                var locWindow = new McpToastWindow(
                    new ActivitySnapshot(2, false, 0, 0, 0, "Capture View", "Ready", true, false),
                    null, null, null, null, null, () => locCursor, () => false);
                try
                {
                    locWindow.CapturePointerBaseline();
                    locWindow.SetPosition(50, 50);
                    locWindow.Show();
                    locCursor = new Point(24, 12);
                    RaisePointer(locWindow, Mouse.MouseEnterEvent);
                    WaitUntil(() => locWindow.HasExpandedRows, 400);
                    locWindow.UpdateLayout();
                    var locGrid = Field<Grid>(locWindow, "_dockGrid");
                    var locCells = Field<Grid[]>(locWindow, "_dockCells");
                    var locSlider = Field<Border>(locWindow, "_dockSlider");
                    var locShift = Field<TranslateTransform>(locWindow, "_dockSliderShift");

                    void AssertLocColumn(int column, string label)
                    {
                        locWindow.UpdateLayout();
                        var def = locGrid.ColumnDefinitions[column];
                        if (Math.Abs(locShift.X - def.Offset) > 0.5 || Math.Abs(locSlider.ActualWidth - def.ActualWidth) > 0.5)
                            throw new Exception($"{locale} {label}: lens ({locShift.X:0.##}, w={locSlider.ActualWidth:0.##}) drifted from col {column} ({def.Offset:0.##}, w={def.ActualWidth:0.##}).");
                        var content = (FrameworkElement)locCells[column].Children[0];
                        var start = content.TranslatePoint(new Point(0, 0), locGrid).X;
                        var end = start + content.ActualWidth;
                        if (start < locShift.X - 0.5 || end > locShift.X + locSlider.ActualWidth + 0.5)
                            throw new Exception($"{locale} {label}: col {column} text [{start:0.##}..{end:0.##}] overflowed lens [{locShift.X:0.##}..{(locShift.X + locSlider.ActualWidth):0.##}].");
                    }

                    AssertLocColumn(0, "0/0/0 col 0");
                    locWindow.Update(new ActivitySnapshot(2, false, 120, 12, 105, "Capture View", "Failed", false, true));
                    AssertLocColumn(1, "120/12/105 col 1");
                    locWindow.Update(new ActivitySnapshot(2, false, 121, 12, 106, "Capture View", "Saved", true, true));
                    AssertLocColumn(2, "121/12/106 col 2");
                    locWindow.Update(new ActivitySnapshot(2, false, 122, 12, 106, "List Rooms", "Done", true, true));
                    AssertLocColumn(0, "122/12/106 col 0");
                }
                finally { locWindow.CloseImmediate(); }
            }
        }
        finally
        {
            RvtMcp.Plugin.Localization.L.InitializeForTests(
                RvtMcp.Plugin.Localization.StringTable.Build("en", enCatalog, null, null));
        }

        // Reduced motion: dock lens snaps immediately without clocks and no orb ripple runs.
        var stillCursor = new Point(10, 10);
        var still = new McpToastWindow(
            new ActivitySnapshot(1, false, 9, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => stillCursor, () => false);
        try
        {
            still.CapturePointerBaseline();
            still.SetPosition(50, 50);
            still.Show();
            stillCursor = new Point(24, 12);
            RaisePointer(still, Mouse.MouseEnterEvent);
            WaitUntil(() => still.HasExpandedRows, 400);
            still.UpdateLayout();
            var stillGrid = Field<Grid>(still, "_dockGrid");
            var slider = Field<Border>(still, "_dockSlider");
            var shift = Field<TranslateTransform>(still, "_dockSliderShift");
            var stillOrb = Field<Border>(still, "_orbPulseRing");
            still.Update(new ActivitySnapshot(1, false, 9, 1, 0, "Set Parameter", "Failed", false, true));
            still.UpdateLayout();
            var col1 = stillGrid.ColumnDefinitions[1];
            if (Math.Abs(shift.X - col1.Offset) > 0.5 || Math.Abs(slider.ActualWidth - col1.ActualWidth) > 0.5
                || shift.HasAnimatedProperties || slider.HasAnimatedProperties
                || stillOrb.Opacity != 0 || stillOrb.HasAnimatedProperties)
                throw new Exception("Reduced motion must snap the dock lens to column bounds and skip orb ripple animation.");
        }
        finally { still.CloseImmediate(); }
        Console.WriteLine("PASS: zero-shader optical glass vertical balance, exact-bounds dock lens (15 locales/3-digit/mid-slide), no-op feedback guard, calm no-shake errors and clock cleanup");
    }

    /// <summary>
    /// Agent reports get a violet fourth counter. The card body never takes a click; only a report row of the
    /// expanded list opens something: that row's own report. Each counter filters the activity list: nothing is
    /// filtered until a counter is clicked, a second click shows all again, an empty counter takes no click, and
    /// every hover starts unfiltered.
    /// </summary>
    private static void CheckReportCounterClickAndFilter()
    {
        var list = new List<ToastActivityEntry>
        {
            new ToastActivityEntry("List Rooms", "12 rooms", true),
            new ToastActivityEntry("Set Parameter", "Read-only", false),
            new ToastActivityEntry("Capture View", "Saved", true, isCapture: true),
            new ToastActivityEntry("List Walls", "40 walls", true),
        };
        ActivitySnapshot Card(int ok, int failed, int images, int reports) => new ActivitySnapshot(
            1, false, ok, failed, images, list[list.Count - 1].Title, list[list.Count - 1].Body, list[list.Count - 1].Success,
            failed > 0, null, null, list.ToArray(), reports);
        var cursor = new Point(10, 10);
        const string firstReport = "0123456789abcdef0123456789abcdef";
        const string secondReport = "fedcba9876543210fedcba9876543210";
        var opened = new List<string>();
        var window = new McpToastWindow(Card(3, 1, 1, 0), null, null, opened.Add, null, null, () => cursor, () => false);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(40);
            var cells = Field<Grid[]>(window, "_dockCells");
            var root = Field<Border>(window, "_root");
            var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
            int Filter() => Field<int>(window, "_filterColumn");
            void ClickCard()
            {
                window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            }
            List<Border> Rows() => TreeChildren<Border>(panel).Where(b => Equals(b.Tag, "OutcomeCard")).ToList();
            // Real input: the tunnelling mouse down/up, which WPF re-raises as the left-button events on each element.
            void PressRow(Border row, bool release = true)
            {
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                if (release)
                    row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                        { RoutedEvent = Mouse.PreviewMouseUpEvent });
            }
            bool ClickCell(int column)
            {
                var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
                cells[column].RaiseEvent(click);
                return click.Handled;
            }

            if (cells.Length != 4 || ToastPalette.Light.DotReport.Color != Color.FromRgb(0x7C, 0x3A, 0xED)
                || ToastPalette.Dark.DotReport.Color != Color.FromRgb(0xA7, 0x8B, 0xFA))
                throw new Exception("The dock must have four counters, and reports must be violet (Light #7C3AED, Dark #A78BFA).");
            if (root.Cursor == Cursors.Hand)
                throw new Exception("A card without a report shows no hand cursor.");
            ClickCard();
            if (opened.Count != 0)
                throw new Exception("A click on the card body must do nothing (History is no longer opened from the toast).");
            if (!ClickCell(3) || Filter() != -1 || cells[3].Cursor == Cursors.Hand || opened.Count != 0)
                throw new Exception("An empty counter must take no filter click and must not act as a card click.");

            list.Add(new ToastActivityEntry("Agent sent a report", "Moved 6 valves", true, reportId: firstReport));
            window.Update(Card(4, 1, 1, 1));
            if (Field<RollingToastNumber>(window, "_reportCount").Value != 1)
                throw new Exception("A report must be counted in the dock.");
            ClickCard();
            if (opened.Count != 0 || root.Cursor == Cursors.Hand)
                throw new Exception("The card body must take no click and show no hand cursor, even when the card holds a report.");

            cursor = new Point(24, 12);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(400);
            if (!Field<bool>(window, "_detailsRevealed") || panel.Entries.Count != 5)
                throw new Exception("Hover must show every result unfiltered: " + panel.Entries.Count);

            void ExpectFilter(int column, int count, Func<ToastActivityEntry, bool> match, string what)
            {
                var openedBefore = opened.Count;
                if (!ClickCell(column) || opened.Count != openedBefore)
                    throw new Exception("A counter click must be handled by the dock, never as a card click: " + what);
                if (Filter() != column || panel.Entries.Count != count || !panel.Entries.All(match)
                    || Field<int>(window, "_activeDockColumn") != column
                    || Enumerable.Range(0, 4).Any(i => Math.Abs(cells[i].Opacity - (i == column ? 1 : 0.45)) > 0.001))
                    throw new Exception($"Filtering {what} must list only those results, keep the lens on it and dim the rest "
                        + $"(filter {Filter()}, rows {panel.Entries.Count}).");
            }
            ExpectFilter(1, 1, e => !e.Success, "failures");
            ExpectFilter(3, 1, e => e.IsReport, "reports");
            var node = TreeChildren<Border>(panel).Single(b => Equals(b.Tag, "OutcomeNode"));
            if (((SolidColorBrush)node.Background).Color != ToastPalette.Light.DotReport.Color
                || System.Windows.Automation.AutomationProperties.GetName(node) != "Report")
                throw new Exception("A report in the activity list must carry the violet node named Report.");
            if (!ClickCell(3) || Filter() != -1 || panel.Entries.Count != 5 || cells.Any(c => Math.Abs(c.Opacity - 1) > 0.001))
                throw new Exception("A second click on the active counter must show every result again.");
            ExpectFilter(2, 1, e => e.IsCapture, "captures");
            ExpectFilter(0, 4, e => e.Success, "successes");

            // A new result that does not match stays out of the filtered list; a matching one joins it.
            list.Add(new ToastActivityEntry("Delete Element", "Pinned", false));
            window.Update(Card(4, 2, 1, 1));
            if (panel.Entries.Count != 4)
                throw new Exception("A failure must not join a success-only list.");
            list.Add(new ToastActivityEntry("List Doors", "8 doors", true));
            window.Update(Card(5, 2, 1, 1));
            if (panel.Entries.Count != 5 || !panel.Entries.All(e => e.Success))
                throw new Exception("A new success must join the success-only list.");

            // Each report row opens its own report; other rows take no click.
            list.Add(new ToastActivityEntry("Agent sent a report", "Fixed the read-only parameter", true, reportId: secondReport));
            window.Update(Card(6, 2, 1, 2));
            ExpectFilter(3, 2, e => e.IsReport, "both reports");
            var reportRows = Rows();
            if (reportRows.Count != 2 || reportRows.Any(r => r.Cursor != Cursors.Hand))
                throw new Exception("Report rows must show the hand cursor: " + reportRows.Count);
            var firstRow = reportRows.Single(r => ((ToastActivityEntry)r.DataContext).ReportId == firstReport);
            PressRow(firstRow, release: false);
            if (!(firstRow.RenderTransform is ScaleTransform pressed) || pressed.ScaleX >= 1 || opened.Count != 0)
                throw new Exception("Pressing a report row must sink it slightly and open nothing before release.");
            PressRow(firstRow);
            PressRow(reportRows.Single(r => ((ToastActivityEntry)r.DataContext).ReportId == secondReport));
            if (!opened.SequenceEqual(new[] { firstReport, secondReport }) || !firstRow.RenderTransform.Value.IsIdentity)
                throw new Exception("A report row must open its own report (older or newest) on release: " + string.Join(", ", opened));
            if (!ClickCell(3) || Filter() != -1)
                throw new Exception("A second click on the report counter must show every result again.");
            var plainRows = Rows().Where(r => !((ToastActivityEntry)r.DataContext).IsReport).ToList();
            if (plainRows.Count == 0 || plainRows.Any(r => r.Cursor == Cursors.Hand))
                throw new Exception("Rows that are not reports must not look clickable.");
            PressRow(plainRows[0]);
            if (opened.Count != 2)
                throw new Exception("A click on a row that is not a report must open nothing.");

            window.SetDarkTheme(true);
            if (!ReferenceEquals(Field<TextBlock>(window, "_reportLabel").Foreground, ToastPalette.Dark.TextSecondary))
                throw new Exception("Dark theme must recolour the report counter from the Dark palette.");
            window.SetDarkTheme(false);

            cursor = new Point(200, 200);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            Pump(700);
            if (Field<bool>(window, "_detailsRevealed") || Filter() != -1 || cells.Any(c => Math.Abs(c.Opacity - 1) > 0.001))
                throw new Exception("Closing the details must clear the filter so the next hover starts unfiltered.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: violet report counter, no card-body click, report rows open their own report, and dock counters filter the list (toggle, empty, live, reset)");
    }

    /// <summary>A report runs a soft violet orb ripple, takes over a success ripple, starts even inside the idle gap, and never covers a failure.</summary>
    private static void CheckReportWave()
    {
        McpToastWindow.EventFeedbackIdleGapForTests = TimeSpan.FromSeconds(30);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 1, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => new Point(-999, -999), () => true);
        try
        {
            window.SetPosition(50, 50);
            window.Show();
            window.UpdateLayout();
            var orbPulse = Field<Border>(window, "_orbPulseRing");
            Color RippleColor() => ((SolidColorBrush)orbPulse.BorderBrush).Color;

            window.PlayEnterAnimation();
            Pump(30);
            if (!orbPulse.HasAnimatedProperties || RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Success).Color)
                throw new Exception("The first success must run a soft pastel green orb ripple.");
            window.Update(new ActivitySnapshot(1, false, 2, 0, 0, "Agent sent a report", "Done", true, false, reports: 1));
            Pump(20);
            if (!orbPulse.HasAnimatedProperties || RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Report).Color)
                throw new Exception("A report must take a running success ripple over in soft violet.");
            window.Update(new ActivitySnapshot(1, false, 2, 1, 0, "Set Parameter", "Read-only", false, true, reports: 1));
            Pump(20);
            if (RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Error).Color)
                throw new Exception("A failure must take a report ripple over in soft red.");
            window.Update(new ActivitySnapshot(1, false, 3, 1, 0, "Agent sent a report", "Done", true, true, reports: 2));
            Pump(20);
            if (RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Error).Color)
                throw new Exception("A report during a failure ripple must keep the red ripple.");
            WaitUntil(() => !orbPulse.HasAnimatedProperties, 1500);
            window.Update(new ActivitySnapshot(1, false, 4, 1, 0, "Agent sent a report", "Done", true, true, reports: 3));
            Pump(20);
            if (!orbPulse.HasAnimatedProperties || RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Report).Color)
                throw new Exception("A report must always run a soft violet ripple, even inside the idle gap.");
        }
        finally
        {
            window.CloseImmediate();
            McpToastWindow.EventFeedbackIdleGapForTests = null;
        }
        Console.WriteLine("PASS: report orb ripple is soft violet, takes over success ripples, ignores the idle gap and yields to failures");
    }

    private static IEnumerable<T> TreeChildren<T>(DependencyObject root) where T : DependencyObject
    {
        if (root == null) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T item) yield return item;
            foreach (var descendant in TreeChildren<T>(child)) yield return descendant;
        }
    }

    private static void AssertNoShaderEffects(DependencyObject root, string context)
    {
        if (root is UIElement u && u.Effect != null)
            throw new Exception($"{context}: unexpected WPF Effect ({u.Effect.GetType().Name}) on {u.GetType().Name}.");
        foreach (var element in TreeChildren<UIElement>(root))
        {
            if (element.Effect != null)
                throw new Exception($"{context}: unexpected WPF Effect ({element.Effect.GetType().Name}) on {element.GetType().Name}.");
        }
    }

    /// <summary>
    /// The toast is a transparent layered window, so anything past its bounds is cut off. Both Light and Dark
    /// 0-shader 2-layer elevation shadows must stay inside the 12 DIP window margin with zero edge clipping.
    /// </summary>
    private static void CheckShadowAndWaveFitWindow()
    {
        int MaxEdgeAlpha(McpToastWindow window)
        {
            window.UpdateLayout();
            const double scale = 2;
            var shot = new RenderTargetBitmap((int)Math.Round(window.ActualWidth * scale), (int)Math.Round(window.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            shot.Render(window);
            int width = shot.PixelWidth, height = shot.PixelHeight;
            var pixels = new byte[width * height * 4];
            shot.CopyPixels(pixels, width * 4, 0);
            int Alpha(int x, int y) => pixels[(y * width + x) * 4 + 3];
            int top = 0, bottom = 0, left = 0, right = 0;
            for (var x = 0; x < width; x++) { top = Math.Max(top, Alpha(x, 0)); bottom = Math.Max(bottom, Alpha(x, height - 1)); }
            for (var y = 0; y < height; y++) { left = Math.Max(left, Alpha(0, y)); right = Math.Max(right, Alpha(width - 1, y)); }
            return Math.Max(Math.Max(top, bottom), Math.Max(left, right));
        }

        foreach (var dark in new[] { false, true })
        {
            var still = Create(motion: false);
            try
            {
                still.SetPosition(-3000, -3000);
                still.Show();
                still.SetDarkTheme(dark);
                still.PlayEnterAnimation();
                AssertNoShaderEffects(still, dark ? "Dark resting shadow" : "Light resting shadow");
                var edge = MaxEdgeAlpha(still);
                if (edge > 1)
                    throw new Exception($"{(dark ? "Dark" : "Light")} resting shadow is cut by the window edge (edge alpha={edge}).");
            }
            finally { still.CloseImmediate(); }
        }
        Console.WriteLine("PASS: Light and Dark 0-shader 2-layer shadows stay inside the 12 DIP window margin with zero edge clipping");
    }

    private const double TickLength = 13.95, CrossLength = 20.93;

    /// <summary>Length of the mark's own strokes in one colour; the ring, the disc and the light do not count.</summary>
    private static double Ink(ToastStatusMark mark, Color color)
    {
        mark.UpdateLayout();
        double Sum(Drawing drawing)
        {
            if (drawing is DrawingGroup group) return group.Children.Sum(Sum);
            if (!(drawing is GeometryDrawing stroke) || stroke.Pen == null || stroke.Pen.Thickness < 2
                || !(stroke.Pen.Brush is SolidColorBrush brush) || brush.Color != color) return 0;
            var length = 0.0;
            foreach (var figure in PathGeometry.CreateFromGeometry(stroke.Geometry).Figures)
            {
                var last = figure.StartPoint;
                foreach (var segment in figure.Segments)
                    foreach (var point in segment is PolyLineSegment many ? (IEnumerable<Point>)many.Points : new[] { ((LineSegment)segment).Point })
                    {
                        length += (point - last).Length;
                        last = point;
                    }
            }
            return length;
        }
        return VisualTreeHelper.GetDrawing(mark) is DrawingGroup all ? Sum(all) : 0;
    }

    /// <summary>Green tick, blue tick for a capture, violet tick for a report, or red cross; and no other mark.</summary>
    private static bool ShowsOnly(ToastStatusMark mark, ToastPalette palette, ToastEventKind kind)
    {
        bool Shows(ToastEventKind other, SolidColorBrush ink, double length) =>
            Math.Abs(Ink(mark, ink.Color) - (kind == other ? length : 0)) < 0.2;
        return Shows(ToastEventKind.Success, palette.Success, TickLength) && Shows(ToastEventKind.Capture, palette.Capture, TickLength)
            && Shows(ToastEventKind.Report, palette.DotReport, TickLength) && Shows(ToastEventKind.Error, palette.Error, CrossLength);
    }

    /// <summary>
    /// The tick used to be complete within one frame, while a new card was still fading in, so nobody saw it drawn.
    /// It must be written over time once the card is there, and be right at once when results come fast.
    /// </summary>
    private static void CheckStatusMark()
    {
        var elapsed = (DependencyProperty)typeof(ToastStatusMark).GetField("ElapsedProperty", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        foreach (var dark in new[] { false, true })
        foreach (var kind in new[] { ToastEventKind.Success, ToastEventKind.Capture, ToastEventKind.Report, ToastEventKind.Error })
        {
            var success = kind != ToastEventKind.Error;
            var palette = ToastPalette.For(dark);
            var ink = (kind == ToastEventKind.Success ? palette.Success : kind == ToastEventKind.Capture ? palette.Capture
                : kind == ToastEventKind.Report ? palette.DotReport : palette.Error).Color;
            var full = success ? TickLength : CrossLength;
            var still = new ToastStatusMark();
            still.SetDarkTheme(dark);
            still.Show(kind);
            still.Measure(new Size(100, 100)); still.Arrange(new Rect(0, 0, 28, 28));
            if (!ShowsOnly(still, palette, kind))
                throw new Exception($"A resting mark must be complete (dark={dark}, {kind}).");

            double At(double ms, bool lightOnly)
            {
                typeof(ToastStatusMark).GetField("_lightOnly", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(still, lightOnly);
                still.SetValue(elapsed, ms);
                return Ink(still, ink);
            }
            var written = new[] { -50.0, 60, 180, 240, 300, 380, 500 }.Select(ms => At(ms, false)).ToList();
            if (written[0] != 0 || written[1] != 0 || Math.Abs(written[5] - full) > 0.2 || Math.Abs(written[6] - full) > 0.2
                || !(written[2] > 0 && written[2] < written[3] && written[3] < written[4] && written[4] < full - 0.5))
                throw new Exception($"The mark must be written over time ({kind}): {string.Join(", ", written.Select(x => x.ToString("0.0")))} of {full}.");
            if (success && new[] { 0.0, 100, 300, 450, 600 }.Any(ms => Math.Abs(At(ms, true) - full) > 0.2))
                throw new Exception("The tick must stay complete while only the light passes.");
        }

        var motion = true;
        McpToastWindow Card(bool success, bool dark = false)
        {
            var card = new McpToastWindow(
                new ActivitySnapshot(1, false, success ? 1 : 0, success ? 0 : 1, 0, "List Rooms", "Done", success, !success),
                null, null, null, null, null, () => new Point(-999, -999), () => motion, isDark: dark);
            card.SetPosition(50, 50);
            card.Show();
            return card;
        }

        var window = Card(true, dark: true);
        try
        {
            var mark = Field<ToastStatusMark>(window, "_mark");
            window.PlayEnterAnimation();
            var partial = 0;
            for (var i = 0; i < 100 && (i < 5 || mark.IsPlaying); i++)
            {
                Pump(10);
                var ink = Ink(mark, ToastPalette.Dark.Success.Color);
                if (ink > 0 && window.Opacity < 0.9)
                    throw new Exception($"The mark was written while the card was still fading in (opacity {window.Opacity:0.00}).");
                if (ink > 0.5 && ink < TickLength - 0.5) partial++;
            }
            if (partial == 0 || mark.IsPlaying || !ShowsOnly(mark, ToastPalette.Dark, ToastEventKind.Success))
                throw new Exception($"A new card must write its tick and then rest without a clock ({partial} partial pictures).");

            window.SetDarkTheme(false);
            if (!ShowsOnly(mark, ToastPalette.Light, ToastEventKind.Success))
                throw new Exception("The mark must follow a theme change.");

            // The first change is written. The ones that come faster than a mark is written show the finished mark.
            int good = 1, bad = 0;
            for (var i = 0; i < 8; i++)
            {
                var success = i % 2 == 1;
                if (success) good++; else bad++;
                window.Update(new ActivitySnapshot(1, false, good, bad, 0, "Call " + i, "Done", success, true));
                if (i == 0 ? !mark.IsPlaying : mark.IsPlaying || !ShowsOnly(mark, ToastPalette.Light, success ? ToastEventKind.Success : ToastEventKind.Error))
                    throw new Exception($"Result {i} of a burst must {(i == 0 ? "be written" : "show its finished mark at once")}.");
                Pump(30);
            }
        }
        finally { window.CloseImmediate(); }

        motion = false;
        window = Card(false);
        try
        {
            var mark = Field<ToastStatusMark>(window, "_mark");
            window.PlayEnterAnimation();
            if (mark.IsPlaying || !ShowsOnly(mark, ToastPalette.Light, ToastEventKind.Error))
                throw new Exception("Reduced motion must show the finished mark at once.");
            window.Update(new ActivitySnapshot(1, false, 1, 1, 0, "List Walls", "Done", true, true));
            if (mark.IsPlaying || !ShowsOnly(mark, ToastPalette.Light, ToastEventKind.Success))
                throw new Exception("Reduced motion must change the mark at once.");
        }
        finally { window.CloseImmediate(); }

        // Through the real aggregator: the newest result decides, and a failed capture or report is a failure.
        const string report = "0123456789abcdef0123456789abcdef";
        var results = new[]
        {
            (Name: "Capture View", Success: true, Image: "a.png", Report: (string)null, Kind: ToastEventKind.Capture),
            (Name: "List Rooms", Success: true, Image: null, Report: null, Kind: ToastEventKind.Success),
            (Name: "Agent sent a report", Success: true, Image: null, Report: report, Kind: ToastEventKind.Report),
            (Name: "Capture View", Success: false, Image: "a.png", Report: null, Kind: ToastEventKind.Error),
            (Name: "Capture View", Success: true, Image: "b.png", Report: null, Kind: ToastEventKind.Capture),
            (Name: "Agent sent a report", Success: false, Image: null, Report: report, Kind: ToastEventKind.Error),
            (Name: "Set Parameter", Success: false, Image: null, Report: null, Kind: ToastEventKind.Error),
            (Name: "List Walls", Success: true, Image: null, Report: null, Kind: ToastEventKind.Success)
        };
        foreach (var animated in new[] { false, true })
        {
            var activity = new ActivityAggregator(() => 60);
            var manager = new McpToastManager(System.Windows.Threading.Dispatcher.CurrentDispatcher, activity, motionEnabled: () => animated,
                cursorPosition: () => new Point(-999, -999));
            try
            {
                foreach (var result in results)
                {
                    activity.RecordResult(result.Name, "", result.Success, result.Image, true, 5, result.Report);
                    manager.Render();
                    var mark = Field<ToastStatusMark>(Field<McpToastWindow>(manager, "_window"), "_mark");
                    if (animated) WaitUntil(() => !mark.IsPlaying, 2000);
                    if (!ShowsOnly(mark, ToastPalette.Light, result.Kind))
                        throw new Exception($"{result.Name} (success={result.Success}) must show the {result.Kind} mark (animated={animated}).");
                }
            }
            finally { manager.DismissAllImmediate(); manager.Dispose(); }
        }
        Console.WriteLine("PASS: the status mark is green, blue for a capture, violet for a report and red for any failure, is written stroke by stroke after the card has faded in, keeps its tick while the light passes, is complete at once in a burst or with reduced motion, and rests without a clock");
    }

    private static void CheckWaitingAndCancelledStates()
    {
        // All 6 ToastEventKind values must resolve Light/Dark ripple brushes and status marks cleanly.
        foreach (var dark in new[] { false, true })
        {
            var palette = ToastPalette.For(dark);
            foreach (ToastEventKind kind in Enum.GetValues(typeof(ToastEventKind)))
            {
                if (McpToastTheme.OrbRippleBrush(palette, kind) == null || ToastStatusMark.Ink(palette, kind) == null)
                    throw new Exception($"Missing palette/ripple brush for dark={dark}, kind={kind}.");
                var probe = new ToastStatusMark();
                probe.SetDarkTheme(dark);
                probe.Show(kind);
                probe.Measure(new Size(100, 100));
                probe.Arrange(new Rect(0, 0, 28, 28));
                if (probe.IsPlaying || probe.IsWaitingSpinning)
                    throw new Exception($"Static Show({kind}) must not retain clocks.");
            }
        }

        // Animated card: Waiting spins smoothly (amber arc + floating dots), keeps Failed == 0,
        // does not pollute the Failed dock filter, and stops spinning immediately on Cancelled / Success / Close.
        var activity = new ActivityAggregator(() => 60);
        activity.RecordResult("List Rooms", "12 rooms", true, null, true);
        activity.RecordNotice("Waiting for sync approval", "Respond in Antigravity to continue",
            ToastActivityOutcome.Waiting, true, 4);
        var cursor = new Point(10, 10);
        var window = new McpToastWindow(activity.TakeRender().Card, null, null, null, null, null, () => cursor, () => true);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(60);
            var mark = Field<ToastStatusMark>(window, "_mark");
            var tool = Field<TextBlock>(window, "_toolText");
            var failedCount = Field<RollingToastNumber>(window, "_failedCount");
            var panel = Field<ToastActivityPanel>(window, "_detailsPanel");
            var cells = Field<Grid[]>(window, "_dockCells");

            if (tool.Text != "Waiting for sync approval" || failedCount.Value != 0)
                throw new Exception($"Waiting card must show approval copy with Failed=0 (got '{tool.Text}', failed={failedCount.Value}).");
            if (mark.Kind != ToastEventKind.Waiting || !mark.IsWaitingSpinning || !mark.IsPlaying)
                throw new Exception("Animated waiting state must run the spinning ring + floating dots clock.");
            AssertNoShaderEffects(window, "waiting amber spinner");

            // Corner/position animation settles effects mid-move, then resumes the waiting spinner on completion.
            window.MoveTo(120, 120);
            WaitUntil(() => !window.IsPositionAnimating, 600);
            Pump(40);
            if (!mark.IsWaitingSpinning || !mark.IsPlaying)
                throw new Exception("MoveTo completion must resume the amber waiting spinner instead of freezing it.");

            // Interrupting MoveTo via SetPosition must also resume the waiting spinner.
            window.MoveTo(60, 60);
            window.SetPosition(50, 50);
            Pump(40);
            if (!mark.IsWaitingSpinning || !mark.IsPlaying)
                throw new Exception("Interrupting MoveTo with SetPosition must resume the amber waiting spinner.");

            // Hover open: timeline has 2 entries (Success + Waiting); Failed filter button is empty and stays disabled.
            cursor = new Point(24, 12);
            RaisePointer(window, Mouse.MouseEnterEvent);
            WaitUntil(() => window.HasExpandedRows, 500);
            Pump(60);
            if (panel.Entries.Count != 2 || cells[1].Cursor == Cursors.Hand)
                throw new Exception($"Waiting notice must appear in unfiltered timeline without enabling Failed filter (rows={panel.Entries.Count}).");

            // Transition Waiting -> Cancelled stops spinner immediately and keeps Failed=0.
            activity.RecordNotice("Sync declined", "No changes synced to central", ToastActivityOutcome.Cancelled, true, 2);
            window.Update(activity.TakeRender().Card);
            WaitUntil(() => !mark.IsPlaying, 1500);
            if (mark.Kind != ToastEventKind.Cancelled || mark.IsWaitingSpinning || mark.IsPlaying || failedCount.Value != 0)
                throw new Exception("Cancelled transition must stop waiting spinner, show neutral dash, and keep Failed=0.");

            // Transition Cancelled -> Waiting -> CloseImmediate must clear all clocks cleanly.
            activity.RecordNotice("Waiting for sync approval", "Respond in Antigravity to continue",
                ToastActivityOutcome.Waiting, true, 3);
            window.Update(activity.TakeRender().Card);
            Pump(40);
            if (!mark.IsWaitingSpinning)
                throw new Exception("Re-entering Waiting must restart the spinner.");
            window.CloseImmediate();
            if (mark.IsWaitingSpinning || mark.IsPlaying)
                throw new Exception("CloseImmediate during active Waiting spin must leave zero clocks.");
        }
        finally { window.CloseImmediate(); }

        // Reduced motion: Waiting renders static arc + 3 dots with zero clocks.
        var reducedActivity = new ActivityAggregator(() => 60);
        reducedActivity.RecordNotice("Waiting for sync approval", "Respond in Antigravity to continue",
            ToastActivityOutcome.Waiting, true, 3);
        var reduced = new McpToastWindow(reducedActivity.TakeRender().Card, null, null, null, null, null,
            () => new Point(-999, -999), () => false);
        try
        {
            reduced.SetPosition(50, 50);
            reduced.Show();
            reduced.PlayEnterAnimation();
            var mark = Field<ToastStatusMark>(reduced, "_mark");
            if (mark.Kind != ToastEventKind.Waiting || mark.IsWaitingSpinning || mark.IsPlaying)
                throw new Exception("Reduced motion waiting state must render static dots/arc with zero clocks.");
        }
        finally { reduced.CloseImmediate(); }
        Console.WriteLine("PASS: Waiting amber spinner + floating dots, Cancelled neutral dash, 6-kind Light/Dark palette, Failed filter isolation, reduced motion and zero leaked clocks");
    }

    /// <summary>
    /// Lightweight coalesced 4-colour orb feedback (success green, failure red, capture blue, report violet).
    /// Bursts coalesce; failures always show; theme switches recolour live; clocks clear cleanly on settle and close.
    /// </summary>
    private static void CheckEventWave()
    {
        McpToastWindow.EventFeedbackIdleGapForTests = TimeSpan.FromMilliseconds(220);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 1, 0, 0, "List Rooms", "Done", true, false),
            null, null, null, null, null, () => new Point(-999, -999), () => true);
        try
        {
            window.SetPosition(50, 50);
            window.Show();
            window.UpdateLayout();
            var orbPulse = Field<Border>(window, "_orbPulseRing");
            var orbScale = Field<ScaleTransform>(window, "_orbScale");
            Color RippleColor() => ((SolidColorBrush)orbPulse.BorderBrush).Color;

            window.PlayEnterAnimation();
            Pump(30);
            if (!orbPulse.HasAnimatedProperties
                || RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Success).Color)
                throw new Exception("A new card's first success must run a soft pastel green orb ripple.");

            // A burst result inside the running ripple coalesces without downgrading or recolouring.
            window.Update(new ActivitySnapshot(1, false, 2, 0, 0, "List Walls", "Done", true, false));
            Pump(20);
            if (RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Success).Color)
                throw new Exception("A burst success must keep the green orb ripple.");

            // A failure takes the running ripple over in soft red.
            window.Update(new ActivitySnapshot(1, false, 2, 1, 0, "Set Parameter", "Read-only", false, true));
            Pump(20);
            if (!orbPulse.HasAnimatedProperties
                || RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Error).Color)
                throw new Exception("A failure must take the running orb ripple over in soft red.");

            // A success during the red ripple must not downgrade it.
            window.Update(new ActivitySnapshot(1, false, 3, 1, 0, "List Rooms", "Done", true, true));
            Pump(20);
            if (RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Error).Color)
                throw new Exception("A success during a failure ripple must keep the red colour.");

            // Dark theme recolours the running orb ripple from the Dark palette live.
            window.SetDarkTheme(true);
            if (RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Dark, ToastEventKind.Error).Color)
                throw new Exception("Switching to Dark mid-ripple must recolour from the Dark palette.");
            window.SetDarkTheme(false);

            WaitUntil(() => !orbPulse.HasAnimatedProperties, 1500); // it runs as the cross is finished
            if (orbPulse.HasAnimatedProperties || orbPulse.Opacity > 0.01 || orbScale.HasAnimatedProperties)
                throw new Exception("The orb feedback must settle with zero retained clocks.");

            // After an idle gap, a capture runs a soft blue orb ripple.
            window.Update(new ActivitySnapshot(1, false, 4, 1, 1, "Capture View", "Saved", true, true));
            Pump(30);
            if (!orbPulse.HasAnimatedProperties
                || RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Capture).Color)
                throw new Exception("A counted capture after an idle gap must run a soft pastel blue orb ripple.");
            Pump(360);

            // Inside the idle gap of the previous result no new low-rank ripple starts, but a failure still shows.
            McpToastWindow.EventFeedbackIdleGapForTests = TimeSpan.FromSeconds(30);
            window.Update(new ActivitySnapshot(1, false, 5, 1, 1, "List Rooms", "Done", true, true));
            Pump(30);
            if (orbPulse.HasAnimatedProperties || orbPulse.Opacity > 0.01)
                throw new Exception("A result within the idle gap of the previous one must not start a new ripple.");
            window.Update(new ActivitySnapshot(1, false, 5, 2, 1, "Set Parameter", "Failed", false, true));
            Pump(30);
            if (!orbPulse.HasAnimatedProperties || RippleColor() != McpToastTheme.OrbRippleBrush(ToastPalette.Light, ToastEventKind.Error).Color)
                throw new Exception("A failure must always run a soft red ripple, even inside the idle gap.");

            window.CloseImmediate();
            if (orbPulse.HasAnimatedProperties || orbScale.HasAnimatedProperties)
                throw new Exception("Closing the toast retained orb feedback clocks.");
        }
        finally
        {
            window.CloseImmediate();
            McpToastWindow.EventFeedbackIdleGapForTests = null;
        }
        Console.WriteLine("PASS: coalesced 4-colour 0-shader orb feedback prioritizes errors/reports, recolours on theme switch, and clears clocks cleanly");
    }

    private static void CheckGlassOpacityAndPreview()
    {
        var opacity = 88;
        var dark = false;
        var activity = new ActivityAggregator(() => 60);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
            glassOpacity: () => opacity, darkTheme: () => dark);
        try
        {
            // Open a preview status card (same path as adjusting the slider with no toast open).
            activity.ShowStatus("Glass opacity", "88%", 4);
            manager.Render();
            Pump(40);
            var window = Field<McpToastWindow>(manager, "_window");
            if (window == null)
                throw new Exception("Preview status card was not created.");
            var cardId = window.CardId;
            var width = window.ActualWidth;
            var height = window.ActualHeight;
            var glassBody = Field<Border>(window, "_glassBody");
            var root = Field<Border>(window, "_root");
            var toolText = Field<TextBlock>(window, "_toolText");

            byte MidAlpha(Border body) => ((LinearGradientBrush)body.Background).GradientStops[1].Color.A;
            var alpha88 = MidAlpha(glassBody);
            opacity = 80;
            manager.ApplyGlassOpacity();
            var alpha80 = MidAlpha(glassBody);
            if (alpha80 >= alpha88 || Math.Abs(alpha80 - 204) > 2)
                throw new Exception($"80% glass opacity must scale linearly (~204 alpha) and sit strictly below 88% (got 80%={alpha80}, 88%={alpha88}).");

            // Dragging updates both opacity and status body in place (same HWND & CardId, zero flicker).
            opacity = 50; // the minimum
            manager.ApplyGlassOpacity();
            if (!activity.UpdateVisibleStatus("Glass opacity", "50%", 4))
                throw new Exception("UpdateVisibleStatus did not update the visible preview card.");
            manager.Render();
            Pump(40);
            var sameWindow = Field<McpToastWindow>(manager, "_window");
            var alpha50 = MidAlpha(glassBody);
            if (!ReferenceEquals(window, sameWindow) || sameWindow.CardId != cardId)
                throw new Exception("Live opacity preview recreated the toast window instead of updating in place.");
            if (Math.Abs(alpha50 - 128) > 2 || alpha50 >= alpha80 || alpha80 >= alpha88 || root.Opacity != 1 || toolText.Opacity != 1)
                throw new Exception($"50% (~128 alpha) < 80% < 88% glass must lower only background alpha ({alpha50} / {alpha80} / {alpha88}) while keeping text crisp.");
            if (Math.Abs(window.ActualWidth - width) > 0.1 || Math.Abs(window.ActualHeight - height) > 0.1)
                throw new Exception("Changing glass opacity resized the toast card.");

            opacity = 100;
            manager.ApplyGlassOpacity();
            var alpha100 = MidAlpha(glassBody);
            if (alpha100 != 255)
                throw new Exception($"100% opacity must render fully opaque glass (got alpha {alpha100}).");

            // Switching Dark Smoked vs Sculpted Light updates surface RGB, text ink and preserves opacity in place.
            Color MidColor(Border body) => ((LinearGradientBrush)body.Background).GradientStops[1].Color;
            var lightMid = MidColor(glassBody);
            dark = true;
            manager.ApplyDarkTheme();
            var darkMid = MidColor(glassBody);
            if (!ReferenceEquals(window, Field<McpToastWindow>(manager, "_window"))
                || darkMid.R >= lightMid.R || darkMid.A != 255
                || !ReferenceEquals(toolText.Foreground, ToastPalette.Dark.Text))
                throw new Exception("Dark Smoked switch must update surface & text ink in place while preserving opacity.");
            dark = false;
            manager.ApplyDarkTheme();
            if (!ReferenceEquals(toolText.Foreground, ToastPalette.Light.Text))
                throw new Exception("Switching back to Sculpted Light must restore light text ink.");

            // Switching to an activity card must not be overwritten by UpdateVisibleStatus; RearmVisible keeps it open.
            manager.DismissAllImmediate();
            activity.RecordResult("List Rooms", "Done", true, null, true);
            manager.Render();
            Pump(40);
            var activityWindow = Field<McpToastWindow>(manager, "_window");
            var activityGlass = Field<Border>(activityWindow, "_glassBody");
            if (activity.UpdateVisibleStatus("Glass opacity", "76%", 4))
                throw new Exception("UpdateVisibleStatus must never overwrite an open activity card.");
            activity.RearmVisible();
            opacity = 76;
            manager.ApplyGlassOpacity();
            if (!ReferenceEquals(activityWindow, Field<McpToastWindow>(manager, "_window")) || MidAlpha(activityGlass) >= alpha88)
                throw new Exception("Live opacity change on an open activity card must update its glass background in place.");
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
        Console.WriteLine("PASS: 50-100% glass opacity scales only background alpha, previews live in place without flicker, and preserves activity cards");
    }

    /// <summary>
    /// The resting card names its app and agent at once and in full, so cards of several hosts are never mixed up.
    /// Hovering adds the PID without moving or cutting the line.
    /// </summary>
    private static void CheckAppLine()
    {
        foreach (var identity in new[] { "Revit 2022 · Claude", "AutoCAD 2024 · Codex", "Navisworks 2025 · Antigravity", "Inventor 2026 · Antigravity" })
        {
            var cursor = new Point(10, 10);
            var window = new McpToastWindow(
                new ActivitySnapshot(1, false, 4, 1, 0, "List Sheets", "Done", true, false),
                null, null, null, null, null, () => cursor, () => true, instanceIdentity: identity);
            try
            {
                window.CapturePointerBaseline(); window.SetPosition(50, 50); window.Show();
                window.PlayEnterAnimation();
                window.UpdateLayout();
                var line = Field<TextBlock>(window, "_titleText");
                var tool = Field<TextBlock>(window, "_toolText");
                var resting = window.ActualHeight;
                if (Program.PlainText(line) != identity || !line.IsVisible || line.ActualHeight < 10 || tool.Text != "List Sheets" || tool.Opacity < 0.99)
                    throw new Exception($"The app and the tool must both show from the first frame: '{Program.PlainText(line)}' / '{tool.Text}' ({tool.Opacity:0.##}).");
                AssertNotCut(line, "resting");
                Pump(300); // the card slides in first
                var at = line.TranslatePoint(new Point(0, 0), window);

                cursor = new Point(30, 14);
                RaisePointer(window, Mouse.MouseEnterEvent);
                WaitUntil(() => window.HasExpandedRows && !Field<Border>(window, "_dockExpandRow").HasAnimatedProperties, 1500);
                window.UpdateLayout();
                var moved = line.TranslatePoint(new Point(0, 0), window) - at;
                if (!Program.PlainText(line).StartsWith(identity + " · PID ") || moved.Length > 0.1)
                    throw new Exception($"Hovering must add the PID and keep the app line in place: {Program.PlainText(line)}, moved {moved}.");
                AssertNotCut(line, "expanded");

                cursor = new Point(200, 200);
                RaisePointer(window, Mouse.MouseLeaveEvent);
                WaitUntil(() => !window.HasExpandedRows && Program.PlainText(line) == identity && Math.Abs(window.ActualHeight - resting) < 0.5, 1500);
                if (Program.PlainText(line) != identity || Math.Abs(window.ActualHeight - resting) > 0.5)
                    throw new Exception("Leaving must bring back the resting card: " + Program.PlainText(line));
            }
            finally { window.CloseImmediate(); }
        }

        var status = new McpToastWindow(new ActivitySnapshot(4, true, 0, 0, 0, "Glass opacity", "80%", true, false),
            null, null, null, null, null, () => new Point(-999, -999), () => true, instanceIdentity: "Revit 2027 · Claude");
        try
        {
            status.Show();
            if (Field<Border>(status, "_identityRow").ActualHeight > 0.1)
                throw new Exception("A status card has no app line.");
        }
        finally { status.CloseImmediate(); }
        Console.WriteLine("PASS: the resting card names its app and agent in full, hovering adds the PID in place, status cards have no app line");
    }

    /// <summary>
    /// The resting card is two lines and 300 DIP wide: the app and agent, then the tool with its full name. The numbers
    /// need their words to be understood, so they show only in the open card, and there they stay readable in every language.
    /// </summary>
    private static void CheckCountsShowOnlyInTheOpenCard()
    {
        const string identity = "Revit 2027 · Antigravity", tool = "Workflow Naming Normalization";
        const double fullSize = 11.5;
        try
        {
            foreach (var locale in LocaleResolver.SupportedLocales)
            {
                ReadyCardChecks.SetLanguage(locale);
                var cursor = new Point(10, 10);
                var window = new McpToastWindow(new ActivitySnapshot(1, false, 128, 12, 24, tool, "Done", true, true, reports: 13),
                    null, null, null, null, null, () => cursor, () => false, instanceIdentity: identity);
                try
                {
                    window.CapturePointerBaseline(); window.SetPosition(50, 50); window.Show(); window.PlayEnterAnimation();
                    Pump(40);
                    window.UpdateLayout();
                    var width = Field<Border>(window, "_root").ActualWidth;
                    if (Math.Abs(width - 300) > 0.1)
                        throw new Exception($"{locale}: the card must be 300 DIP wide, not {width:0.#}.");
                    var shown = VisibleTexts(window);
                    if (!shown.SequenceEqual(new[] { CloseGlyph, identity, tool }.OrderBy(t => t, StringComparer.Ordinal)))
                        throw new Exception($"{locale}: the resting card must show the app line, the tool and the close button only: {string.Join(" | ", shown)}.");
                    AssertNotCut(Field<TextBlock>(window, "_titleText"), "resting");
                    AssertNotCut(Field<TextBlock>(window, "_toolText"), "resting");

                    cursor = new Point(24, 12);
                    RaisePointer(window, Mouse.MouseEnterEvent);
                    WaitUntil(() => window.HasExpandedRows, 1500);
                    window.UpdateLayout();
                    shown = VisibleTexts(window);
                    foreach (var word in new[] { "success", "failed", "capture", "report" }.Select(k => L.T("toast.activity." + k)))
                        if (!shown.Contains(word))
                            throw new Exception($"{locale}: the open card must name the counter '{word}': {string.Join(" | ", shown)}.");
                    foreach (var (field, count) in new[] { ("_successCount", 128), ("_failedCount", 12), ("_captureCount", 24), ("_reportCount", 13) })
                        if (!Field<RollingToastNumber>(window, field).IsVisible || Field<RollingToastNumber>(window, field).Value != count)
                            throw new Exception($"{locale}: the open card must show {count} in {field}.");
                    // It opened under the pointer, over the counters. The newest row below has the same text.
                    if (Field<TextBlock>(window, "_toolText").ToolTip != null)
                        throw new Exception($"{locale}: the tool name must have no tooltip: it covers the counters of the open card.");
                    var dock = Field<Border>(window, "_counterDock");
                    var size = fullSize * dock.TransformToAncestor(window).TransformBounds(new Rect(0, 0, 100, 10)).Width / 100;
                    if (size < 10)
                        throw new Exception($"{locale}: the counters shrink to {size:0.0} DIP; they must stay at 10 or more.");
                    if (TreeChildren<Border>(dock).Any(b => b.Width == 6 && b.Height == 6))
                        throw new Exception($"{locale}: a counter has its word and needs no dot.");
                }
                finally { window.CloseImmediate(); }
            }
        }
        finally { ReadyCardChecks.SetLanguage("en"); }

        // LW-03 on what the user sees: a burst while the card rests must show its last counts when the card opens.
        var activity = new ActivityAggregator(() => 60);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false, instanceIdentity: () => identity);
        try
        {
            activity.RecordResult("Query", "ok", true, null, true);
            manager.ScheduleRender();
            for (var i = 1; i <= 50; i++)
                if (activity.RecordResult("Burst tool " + i, "ok", i % 10 != 0, null, true)) manager.ScheduleRender();
            var window = Field<McpToastWindow>(manager, "_window");
            WaitUntil(() => Field<TextBlock>(window, "_toolText").Text == "Burst tool 50", 1500);
            typeof(McpToastWindow).GetMethod("BeginDetailsReveal", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
            window.UpdateLayout();
            foreach (var (field, count) in new[] { ("_successCount", 46), ("_failedCount", 5) })
            {
                var number = Field<RollingToastNumber>(window, field);
                if (!number.IsVisible || number.RollPosition != count)
                    throw new Exception($"After a burst the open card must show {count} in {field}, not {number.RollPosition}.");
            }
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
        Console.WriteLine("PASS: the 300 DIP resting card shows only the app line and the full tool name; the open card names every count, readable in every language, also after a burst");

        List<string> VisibleTexts(McpToastWindow window) => TreeChildren<TextBlock>(window)
            .Where(t => t.IsVisible && t.ActualWidth > 0)
            .Select(Program.PlainText).Where(t => !string.IsNullOrWhiteSpace(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();
    }

    private const string CloseGlyph = "\uE711";

    private static void AssertNotCut(TextBlock line, string state)
    {
        var full = new TextBlock { FontFamily = line.FontFamily, FontSize = line.FontSize, FontWeight = line.FontWeight, Text = Program.PlainText(line) };
        full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var room = ((FrameworkElement)line.Parent).ActualWidth - line.Margin.Left - line.Margin.Right;
        if (full.DesiredSize.Width > room + 0.5)
            throw new Exception($"The {state} card cuts '{full.Text}': needs {full.DesiredSize.Width:0.#}, has {room:0.#}.");
    }

    /// <summary>
    /// Performance guardrails preventing regression back to software-rasterized shaders, per-frame HWND resizing,
    /// hidden-dock animation churn, or unpaced 60 Hz burst repaints on Revit's main UI thread.
    /// </summary>
    private static void CheckLightweightPerfInvariants()
    {
        var activity = new ActivityAggregator(() => 60);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => true,
            darkTheme: () => true, glassOpacity: () => 84, showBranding: () => true,
            instanceIdentity: () => "Revit 2027 · Claude");
        try
        {
            // 1. Leading call renders immediately (0 ms delay) in the right initial theme/opacity with zero ShaderEffects.
            activity.RecordResult("Query Walls", "12 walls", true, null, true);
            manager.ScheduleRender();
            var win = Field<McpToastWindow>(manager, "_window");
            if (win == null)
                throw new Exception("First ScheduleRender must open the toast immediately without burst delay.");
            AssertNoShaderEffects(win, "fresh dark toast");

            // 2. Burst of 50 rapid tool calls via ScheduleRender coalesces intermediate repaints while preserving all 50 entries.
            var vm = (RvtMcp.Plugin.Presentation.Toast.ToastCardViewModel)win.DataContext;
            var vmNotifies = 0;
            vm.PropertyChanged += (_, __) => vmNotifies++;
            for (var i = 1; i <= 50; i++)
            {
                if (activity.RecordResult("Burst Tool " + i, "ok " + i, i % 10 != 0, null, true))
                    manager.ScheduleRender();
            }
            if (vmNotifies > 2)
                throw new Exception($"ScheduleRender failed to coalesce rapid burst (immediate VM notifications={vmNotifies}).");
            WaitUntil(() => vm.Succeeded + vm.Failed == 51, 500);
            if (vm.RecentEntries.Count != 51 || vm.Title != "Burst Tool 50")
                throw new Exception($"Coalesced burst lost final state (entries={vm.RecentEntries.Count}, title='{vm.Title}').");
            if (vmNotifies > 4)
                throw new Exception($"50-call burst repainted too often ({vmNotifies} times; expected <= 4).");

            // 3. Hover expand + collapse (including branding!) triggers <= 2 HWND SizeChanged events total.
            var cursor = new Point(10, 10);
            var hWin = new McpToastWindow(activity.TakeRender().Card, null, null, null, null, null,
                () => cursor, () => true, "Revit 2027 · Claude", isDark: true, glassOpacity: 84, showBranding: true);
            try
            {
                hWin.CapturePointerBaseline();
                hWin.SetPosition(50, 50);
                hWin.Show();
                Pump(60);
                var sizeChanges = 0;
                hWin.SizeChanged += (_, __) => sizeChanges++;
                cursor = new Point(24, 12);
                RaisePointer(hWin, Mouse.MouseEnterEvent);
                WaitUntil(() => hWin.HasExpandedRows && !Field<ToastActivityPanel>(hWin, "_detailsPanel").HasAnimatedProperties, 600);
                AssertNoShaderEffects(hWin, "expanded dark toast with branding");
                // Sweeping mouse across card starts zero clocks and causes zero SizeChanged.
                var sizeAfterOpen = sizeChanges;
                for (var p = 0; p < 20; p++)
                {
                    cursor = new Point(30 + p * 5, 16 + p);
                    RaisePointer(hWin, Mouse.MouseMoveEvent);
                }
                if (sizeChanges != sizeAfterOpen)
                    throw new Exception("MouseMove sweep resized the card.");
                cursor = new Point(300, 300);
                RaisePointer(hWin, Mouse.MouseLeaveEvent);
                WaitUntil(() => !hWin.HasExpandedRows && Field<Grid>(hWin, "_brandRow").Visibility == Visibility.Collapsed, 600);
                if (sizeChanges > 2)
                    throw new Exception($"Full hover expand+collapse (with branding) must resize HWND at most twice, got {sizeChanges}.");
            }
            finally { hWin.CloseImmediate(); }

            // 4. Remote Desktop (SM_REMOTESESSION) automatically disables animations for crisp instant updates.
            var prevRemote = McpToastWindow.RemoteSessionDetectorForTests;
            try
            {
                McpToastWindow.RemoteSessionDetectorForTests = () => true;
                if (McpToastWindow.DefaultMotionEnabled())
                    throw new Exception("DefaultMotionEnabled must return false during a Remote Desktop session.");
                var rdpWin = new McpToastWindow(
                    new ActivitySnapshot(9, false, 1, 0, 0, "List Rooms", "Done", true, false),
                    null, null, null, null, null, () => new Point(-999, -999));
                try
                {
                    rdpWin.SetPosition(50, 50);
                    rdpWin.Show();
                    rdpWin.PlayEnterAnimation();
                    if (rdpWin.Opacity != 1 || rdpWin.HasAnimatedProperties)
                        throw new Exception("Remote Desktop session must open toast instantaneously with zero enter animation clocks.");
                }
                finally { rdpWin.CloseImmediate(); }
            }
            finally { McpToastWindow.RemoteSessionDetectorForTests = prevRemote; }
        }
        finally
        {
            manager.DismissAllImmediate();
            manager.Dispose();
        }
        Console.WriteLine("PASS: lightweight perf invariants (0 ShaderEffects, <=2 HWND resizes with branding, ScheduleRender 50-call burst coalescing, RDP auto-instant)");
    }

    private static void CheckThumbnailAsyncSafetyAndClickTarget()
    {
        var pathA = WritePng("rvtmcp-toast-t01-a.png", 320, 200);
        var pathB = WritePng("rvtmcp-toast-t01-b.png", 360, 240);
        var pathC = WritePng("rvtmcp-toast-t01-c.png", 280, 280);
        var corruptPath = Path.Combine(Path.GetTempPath(), "rvtmcp-toast-t01-corrupt.png");
        var oversizedPath = Path.Combine(Path.GetTempPath(), "rvtmcp-toast-t01-oversized.png");
        var missingPath = Path.Combine(Path.GetTempPath(), "rvtmcp-toast-t01-missing-never-created.png");
        File.WriteAllBytes(corruptPath, new byte[] { 0x00, 0x01, 0x02, 0x03 });
        File.WriteAllBytes(oversizedPath, new byte[8 * 1024 * 1024 + 64]);
        if (File.Exists(missingPath)) File.Delete(missingPath);

        var uiThreadId = Thread.CurrentThread.ManagedThreadId;
        var prevLoader = McpToastWindow.ThumbnailLoaderForTests;
        var prevOpen = McpToastWindow.ThumbnailOpenHandlerForTests;
        var prevRemote = McpToastWindow.RemoteSessionDetectorForTests;

        void ClickThumbnail(McpToastWindow win)
        {
            var host = Field<Border>(win, "_thumbnailHost");
            host.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
        }

        try
        {
            // T02.1 + T02.2: Initial image decodes on a background thread; ctor & Show return immediately while load is blocked.
            var initStarted = new ManualResetEventSlim(false);
            var initGate = new ManualResetEventSlim(false);
            var loaderThreads = new List<int>();
            McpToastWindow.ThumbnailLoaderForTests = p =>
            {
                lock (loaderThreads) loaderThreads.Add(Thread.CurrentThread.ManagedThreadId);
                if (string.Equals(p, pathA, StringComparison.Ordinal))
                {
                    initStarted.Set();
                    initGate.Wait(2000);
                }
                return McpToastWindow.LoadThumbnail(p);
            };
            var initDismisses = 0;
            var initWin = new McpToastWindow(CaptureSnapshot(pathA), null, _ => initDismisses++, null, null, null,
                () => new Point(-999, -999), () => true);
            try
            {
                initWin.SetPosition(50, 50);
                initWin.Show();
                var front = Field<Image>(initWin, "_thumbnailImage");
                var toolText = Field<TextBlock>(initWin, "_toolText");
                if (toolText.Text != "Capture View")
                    throw new Exception("T02.1: card title must render before async thumbnail decode completes.");
                if (front.Source != null || initWin.DisplayedThumbnailPath != null)
                    throw new Exception("T02.1: constructor/Show must not decode or bind thumbnail synchronously on UI thread.");
                if (!initStarted.Wait(1000))
                    throw new Exception("T02.1: initial thumbnail load did not start on background thread.");
                initGate.Set();
                WaitUntil(() => front.Source != null && string.Equals(initWin.DisplayedThumbnailPath, pathA, StringComparison.Ordinal), 1500);
                if (front.Source == null || !string.Equals(initWin.DisplayedThumbnailPath, pathA, StringComparison.Ordinal))
                    throw new Exception("T02.1: initial thumbnail failed to appear after background decode released.");
                if (loaderThreads.Count == 0 || loaderThreads.Any(id => id == uiThreadId))
                    throw new Exception("T02.2: initial thumbnail decode ran on the UI dispatcher thread.");
            }
            finally
            {
                initGate.Set();
                initWin.CloseImmediate();
            }

            // T01.1: While A is displayed and B is still loading in background, clicking opens A (never B).
            var opened = new List<string>();
            McpToastWindow.ThumbnailOpenHandlerForTests = p => opened.Add(p);
            var bStarted = new ManualResetEventSlim(false);
            var bGate = new ManualResetEventSlim(false);
            McpToastWindow.ThumbnailLoaderForTests = p =>
            {
                lock (loaderThreads) loaderThreads.Add(Thread.CurrentThread.ManagedThreadId);
                if (string.Equals(p, pathB, StringComparison.Ordinal))
                {
                    bStarted.Set();
                    bGate.Wait(2000);
                }
                return McpToastWindow.LoadThumbnail(p);
            };
            var dismissCount = 0;
            var t01a = new McpToastWindow(CaptureSnapshot(pathA), null, _ => dismissCount++, null, null, null,
                () => new Point(-999, -999), () => true);
            try
            {
                t01a.SetPosition(50, 50);
                t01a.Show();
                var front = Field<Image>(t01a, "_thumbnailImage");
                WaitUntil(() => front.Source != null && string.Equals(t01a.DisplayedThumbnailPath, pathA, StringComparison.Ordinal), 1500);
                var sourceA = front.Source;
                t01a.Update(CaptureSnapshot(pathB));
                if (!bStarted.Wait(1000))
                    throw new Exception("T01.1: B background decode did not start.");
                if (!ReferenceEquals(front.Source, sourceA) || !string.Equals(t01a.DisplayedThumbnailPath, pathA, StringComparison.Ordinal))
                    throw new Exception("T01.1: displayed image/path shifted to B while B was still decoding.");
                ClickThumbnail(t01a);
                if (opened.Count != 1 || !string.Equals(opened[0], pathA, StringComparison.Ordinal))
                    throw new Exception($"T01.1: expected click while A is shown to open A, got [{string.Join(", ", opened)}].");
            }
            finally
            {
                bGate.Set();
                t01a.CloseImmediate();
            }

            // T01.2: Click is locked during the 180 ms cross-fade (Cursor == null, no dismiss/open), then opens B once settled.
            opened.Clear();
            dismissCount = 0;
            bStarted.Reset();
            bGate.Reset();
            var t01b = new McpToastWindow(CaptureSnapshot(pathA), null, _ => dismissCount++, null, null, null,
                () => new Point(-999, -999), () => true);
            try
            {
                t01b.SetPosition(50, 50);
                t01b.Show();
                var host = Field<Border>(t01b, "_thumbnailHost");
                var front = Field<Image>(t01b, "_thumbnailImage");
                var back = Field<Image>(t01b, "_thumbnailBack");
                WaitUntil(() => front.Source != null && string.Equals(t01b.DisplayedThumbnailPath, pathA, StringComparison.Ordinal) && t01b.IsThumbnailClickable, 1500);
                t01b.Update(CaptureSnapshot(pathB));
                if (!bStarted.Wait(1000))
                    throw new Exception("T01.2: B background decode did not start.");
                bGate.Set();
                WaitUntil(() => back.Source != null && !t01b.IsThumbnailClickable, 1000);
                if (t01b.IsThumbnailClickable || host.Cursor != null)
                    throw new Exception("T01.2: thumbnail click/hand cursor must be locked during cross-fade.");
                ClickThumbnail(t01b);
                if (opened.Count != 0 || dismissCount != 0)
                    throw new Exception("T01.2: click during cross-fade must neither open a file nor dismiss the card.");
                WaitUntil(() => t01b.IsThumbnailClickable && back.Source == null, 1000);
                if (!t01b.IsThumbnailClickable || host.Cursor != Cursors.Hand || !string.Equals(t01b.DisplayedThumbnailPath, pathB, StringComparison.Ordinal))
                    throw new Exception("T01.2: settled B thumbnail must restore hand cursor and target B.");
                ClickThumbnail(t01b);
                if (opened.Count != 1 || !string.Equals(opened[0], pathB, StringComparison.Ordinal) || dismissCount != 1)
                    throw new Exception($"T01.2: settled click must open B once and dismiss (opened={opened.Count}, dismiss={dismissCount}).");
            }
            finally
            {
                bGate.Set();
                t01b.CloseImmediate();
            }

            // T01.3 + T02.4: Corrupt, deleted, disallowed, or oversized B never becomes click target and disables open on hide.
            McpToastWindow.ThumbnailLoaderForTests = p =>
            {
                lock (loaderThreads) loaderThreads.Add(Thread.CurrentThread.ManagedThreadId);
                return McpToastWindow.LoadThumbnail(p);
            };
            foreach (var badPath in new[] { corruptPath, missingPath, @"C:\Windows\System32\cmd.exe.png", oversizedPath })
            {
                opened.Clear();
                var badWin = new McpToastWindow(CaptureSnapshot(pathA), null, _ => { }, null, null, null,
                    () => new Point(-999, -999), () => false);
                try
                {
                    badWin.SetPosition(50, 50);
                    badWin.Show();
                    var row = Field<Border>(badWin, "_thumbnailRow");
                    WaitUntil(() => row.Visibility == Visibility.Visible && string.Equals(badWin.DisplayedThumbnailPath, pathA, StringComparison.Ordinal), 1500);
                    badWin.Update(CaptureSnapshot(badPath));
                    WaitUntil(() => row.Visibility == Visibility.Collapsed && badWin.DisplayedThumbnailPath == null, 1500);
                    if (row.Visibility != Visibility.Collapsed || badWin.IsThumbnailClickable || badWin.DisplayedThumbnailPath != null)
                        throw new Exception($"T01.3: bad thumbnail '{badPath}' must hide the row and disable clicks.");
                    ClickThumbnail(badWin);
                    if (opened.Count != 0)
                        throw new Exception($"T01.3: clicking after bad thumbnail '{badPath}' must open nothing.");
                }
                finally { badWin.CloseImmediate(); }
            }

            // T01.4: A -> B -> C with B completing AFTER C keeps C displayed and clickable (never overwritten by stale B).
            opened.Clear();
            bStarted.Reset();
            bGate.Reset();
            var bFinished = new ManualResetEventSlim(false);
            McpToastWindow.ThumbnailLoaderForTests = p =>
            {
                lock (loaderThreads) loaderThreads.Add(Thread.CurrentThread.ManagedThreadId);
                if (string.Equals(p, pathB, StringComparison.Ordinal))
                {
                    bStarted.Set();
                    bGate.Wait(2000);
                    var bmp = McpToastWindow.LoadThumbnail(p);
                    bFinished.Set();
                    return bmp;
                }
                return McpToastWindow.LoadThumbnail(p);
            };
            var t014 = new McpToastWindow(CaptureSnapshot(pathA), null, _ => { }, null, null, null,
                () => new Point(-999, -999), () => false);
            try
            {
                t014.SetPosition(50, 50);
                t014.Show();
                var front = Field<Image>(t014, "_thumbnailImage");
                WaitUntil(() => string.Equals(t014.DisplayedThumbnailPath, pathA, StringComparison.Ordinal), 1500);
                t014.Update(CaptureSnapshot(pathB));
                if (!bStarted.Wait(1000))
                    throw new Exception("T01.4: B decode did not start.");
                t014.Update(CaptureSnapshot(pathC));
                WaitUntil(() => string.Equals(t014.DisplayedThumbnailPath, pathC, StringComparison.Ordinal) && front.Source != null, 1500);
                var sourceC = front.Source;
                bGate.Set();
                bFinished.Wait(1000);
                Pump(120);
                if (!ReferenceEquals(front.Source, sourceC) || !string.Equals(t014.DisplayedThumbnailPath, pathC, StringComparison.Ordinal))
                    throw new Exception("T01.4: stale B completion overwrote C.");
                ClickThumbnail(t014);
                if (opened.Count != 1 || !string.Equals(opened[0], pathC, StringComparison.Ordinal))
                    throw new Exception($"T01.4: expected click to open C, got [{string.Join(", ", opened)}].");
            }
            finally
            {
                bGate.Set();
                t014.CloseImmediate();
            }

            // T01.5: Closing the card while B is decoding discards B completely with zero resurrection or file open.
            opened.Clear();
            bStarted.Reset();
            bGate.Reset();
            bFinished.Reset();
            var t015 = new McpToastWindow(CaptureSnapshot(pathA), null, _ => { }, null, null, null,
                () => new Point(-999, -999), () => true);
            try
            {
                t015.SetPosition(50, 50);
                t015.Show();
                var row = Field<Border>(t015, "_thumbnailRow");
                var front = Field<Image>(t015, "_thumbnailImage");
                WaitUntil(() => string.Equals(t015.DisplayedThumbnailPath, pathA, StringComparison.Ordinal), 1500);
                t015.Update(CaptureSnapshot(pathB));
                if (!bStarted.Wait(1000))
                    throw new Exception("T01.5: B decode did not start.");
                t015.CloseImmediate();
                bGate.Set();
                bFinished.Wait(1000);
                Pump(120);
                if (front.Source != null || t015.DisplayedThumbnailPath != null || t015.IsThumbnailClickable || opened.Count != 0)
                    throw new Exception("T01.5: late decode completion mutated or resurrected a closed toast.");
            }
            finally
            {
                bGate.Set();
                t015.CloseImmediate();
            }

            // T02.2 + T02.3: Remote Desktop (motion disabled via SM_REMOTESESSION) still decodes off UI thread with zero animations.
            var rdpThreads = new List<int>();
            McpToastWindow.RemoteSessionDetectorForTests = () => true;
            McpToastWindow.ThumbnailLoaderForTests = p =>
            {
                lock (rdpThreads) rdpThreads.Add(Thread.CurrentThread.ManagedThreadId);
                return McpToastWindow.LoadThumbnail(p);
            };
            var rdpWin = new McpToastWindow(CaptureSnapshot(pathA), null, _ => { }, null, null, null,
                () => new Point(-999, -999), motionEnabled: null);
            try
            {
                rdpWin.SetPosition(50, 50);
                rdpWin.Show();
                var row = Field<Border>(rdpWin, "_thumbnailRow");
                var host = Field<Border>(rdpWin, "_thumbnailHost");
                var frontFrame = Field<Border>(rdpWin, "_thumbnailImageFrame");
                WaitUntil(() => row.Visibility == Visibility.Visible && string.Equals(rdpWin.DisplayedThumbnailPath, pathA, StringComparison.Ordinal), 1500);
                if (row.HasAnimatedProperties || host.HasAnimatedProperties || frontFrame.HasAnimatedProperties)
                    throw new Exception("T02.3: RDP initial thumbnail must not create animation clocks.");
                rdpWin.Update(CaptureSnapshot(pathB));
                WaitUntil(() => string.Equals(rdpWin.DisplayedThumbnailPath, pathB, StringComparison.Ordinal), 1500);
                if (row.HasAnimatedProperties || host.HasAnimatedProperties || frontFrame.HasAnimatedProperties || !rdpWin.IsThumbnailClickable)
                    throw new Exception("T02.3: RDP updated thumbnail must settle immediately with zero animation clocks.");
                if (rdpThreads.Count < 2 || rdpThreads.Any(id => id == uiThreadId))
                    throw new Exception($"T02.2/T02.3: RDP thumbnail loads must execute off the UI thread (ui={uiThreadId}, seen=[{string.Join(",", rdpThreads)}]).");
            }
            finally { rdpWin.CloseImmediate(); }

            if (loaderThreads.Any(id => id == uiThreadId))
                throw new Exception($"T02.2: at least one thumbnail load ran on UI thread {uiThreadId}.");
        }
        finally
        {
            McpToastWindow.ThumbnailLoaderForTests = prevLoader;
            McpToastWindow.ThumbnailOpenHandlerForTests = prevOpen;
            McpToastWindow.RemoteSessionDetectorForTests = prevRemote;
            foreach (var p in new[] { corruptPath, oversizedPath, missingPath })
                try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
        Console.WriteLine("PASS: T01/T02 thumbnail async decode on worker thread (init/update/RDP), click-target integrity, cross-fade lock, stale/bad-file/close safety");
    }

    private static void RaisePointer(McpToastWindow window, RoutedEvent kind)
    {
        window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = kind });
    }

    private static McpToastWindow Create(bool motion = true) => new McpToastWindow(
        new ActivitySnapshot(1, false, 9, 0, 0, "List Rooms", "Done", true, false),
        null, null, null, null, null, () => new Point(-999, -999), () => motion);

    private static T Field<T>(object owner, string name) => (T)owner.GetType()
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(owner);

    private static void WaitUntil(Func<bool> condition, int maxMilliseconds)
    {
        var start = Environment.TickCount;
        while (!condition() && unchecked(Environment.TickCount - start) < maxMilliseconds)
            Pump(20);
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
}
