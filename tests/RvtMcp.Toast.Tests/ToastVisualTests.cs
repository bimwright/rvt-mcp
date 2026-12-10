using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RvtMcp.Plugin.Views.Toast;

internal static class ToastVisualTests
{
    internal static void Run()
    {
        CheckRollingNumbers();
        CheckOdometerRolling();
        CheckThumbnailFrame();
        CheckThumbnailMotion();
        CheckBrandReveal();
        CheckHiddenBrand();
        CheckReducedMotionAndStatus();
        CheckPalette();
        CheckOpticalGlassAndWowEffects();
        CheckGlassOpacityAndPreview();
    }

    private static void CheckRollingNumbers()
    {
        var window = Create();
        try
        {
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(350);
            var number = Field<RollingToastNumber>(window, "_successCount");
            var failures = Field<RollingToastNumber>(window, "_failedCount");
            var captured = Field<RollingToastNumber>(window, "_captureCount");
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
            var mask = Field<TextBlock>(window, "_brandText").OpacityMask;
            window.RefreshLocalization();
            if (!ReferenceEquals(mask, Field<TextBlock>(window, "_brandText").OpacityMask))
                throw new Exception("Localization refresh replayed the brand animation.");

            // A burst keeps retargeting one roll; the last value wins, without a queue of animations.
            for (var i = 11; i <= 110; i++)
                window.Update(new ActivitySnapshot(1, false, i, 1, 2, "List Rooms", "Done", true, true));
            Pump(900);
            if (number.Value != 110 || number.IsRolling || number.ColumnCount != 3 || number.RollPosition != 110)
                throw new Exception("A burst did not settle at the last counter value.");
            if (Math.Abs(window.ActualWidth - width) > .1 || Math.Abs(window.ActualHeight - height) > .1)
                throw new Exception("Counter changes resized the card.");
            window.Update(new ActivitySnapshot(1, false, int.MaxValue, 1, 2, "List Rooms", "Done", true, true));
            Pump(900);
            if (number.Value != int.MaxValue || number.ColumnCount != 10 || number.IsRolling
                || Math.Abs(window.ActualWidth - width) > .1)
                throw new Exception("Large counts must fit without widening the card.");
            window.CloseImmediate();
            if (number.IsRolling)
                throw new Exception("Closed window retained counter animation clocks.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: rolling counters, unchanged values, digit growth, burst settling and cleanup");
    }

    private static void CheckOdometerRolling()
    {
        var window = Create();
        try
        {
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump(350);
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

    private const double ThumbnailRow = 126; // 6 gap + 120 frame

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

    /// <summary>A gradual move: only ever toward <paramref name="to"/>, never past it, with values in between.</summary>
    private static void AssertGradual(List<double> samples, double from, double to, string what, double endTolerance = -1)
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
        if (Math.Abs(samples[samples.Count - 1] - to) > (endTolerance >= 0 ? endTolerance : margin))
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
            var image = Field<Image>(window, "_thumbnailImage");
            Size? frame = null;
            double? cardHeight = null;
            foreach (var path in new[] { wide, tall })
            {
                window.Update(CaptureSnapshot(path));
                window.UpdateLayout();
                var centre = image.TranslatePoint(new Point(image.ActualWidth / 2, image.ActualHeight / 2), host);
                if (Math.Abs(centre.X - host.ActualWidth / 2) > 0.6 || Math.Abs(centre.Y - host.ActualHeight / 2) > 0.6)
                    throw new Exception($"The capture must be centred on both axes: image centre {centre}, frame {host.ActualWidth}x{host.ActualHeight}.");
                var padding = host.Padding.Left + host.BorderThickness.Left;
                if (image.ActualWidth > host.ActualWidth - 2 * padding + 0.5 || image.ActualHeight > host.ActualHeight - 2 * padding + 0.5)
                    throw new Exception("The capture must fit inside the frame.");
                // Letterboxed, not stretched: the wide one fills the width, the tall one the height.
                var fillsWidth = Math.Abs(image.ActualWidth - (host.ActualWidth - 2 * padding)) < 0.6;
                var fillsHeight = Math.Abs(image.ActualHeight - (host.ActualHeight - 2 * padding)) < 0.6;
                if (path == wide ? !fillsWidth || fillsHeight : fillsWidth || !fillsHeight)
                    throw new Exception("The capture must keep its aspect ratio inside the frame.");
                var size = new Size(host.ActualWidth, host.ActualHeight);
                if (frame != null && (Math.Abs(frame.Value.Width - size.Width) > 0.1 || Math.Abs(frame.Value.Height - size.Height) > 0.1))
                    throw new Exception("The frame must keep one size for every capture shape.");
                if (cardHeight != null && Math.Abs(cardHeight.Value - window.ActualHeight) > 0.1)
                    throw new Exception("The card must not change height between capture shapes.");
                frame = size;
                cardHeight = window.ActualHeight;
            }
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: thumbnail is centred on both axes in one fixed frame, whatever the capture shape");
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
            var front = Field<Image>(window, "_thumbnailImage");
            var back = Field<Image>(window, "_thumbnailBack");
            window.UpdateLayout();
            var closed = window.ActualHeight;
            bool Animated() => row.HasAnimatedProperties || host.HasAnimatedProperties
                || front.HasAnimatedProperties || back.HasAnimatedProperties;
            double CardHeight() { window.UpdateLayout(); return window.ActualHeight; }

            // Opens from nothing: the row grows, the card follows it, and the frame fades in.
            window.Update(CaptureSnapshot(first));
            var fadeIn = new List<double>();
            var opening = Sample(() =>
            {
                fadeIn.Add(host.Opacity);
                return CardHeight();
            }, () => !Animated());
            AssertGradual(opening, closed, closed + ThumbnailRow, "Opening the thumbnail");
            AssertGradual(fadeIn, 0, 1, "Fading the thumbnail in");
            if (row.Height != ThumbnailRow || host.Opacity != 1 || front.Source == null)
                throw new Exception("The thumbnail did not settle open.");
            var open = CardHeight();

            // A newer capture cross-fades over the old one and the card keeps its size.
            window.Update(CaptureSnapshot(second));
            var drift = 0.0;
            var backSeen = false;
            var backFade = new List<double>();
            var incoming = Sample(() =>
            {
                drift = Math.Max(drift, Math.Abs(CardHeight() - open));
                if (back.Source != null)
                {
                    backSeen = true;
                    backFade.Add(back.Opacity);
                }
                return front.Opacity;
            }, () => !Animated());
            AssertGradual(incoming, 0, 1, "The new capture fading in");
            // Sampled only while the old capture is on screen, so the last sample is just short of 0.
            AssertGradual(backFade, 1, 0, "The old capture fading out", endTolerance: 0.25);
            if (!backSeen || back.Source != null || front.Source == null || front.Opacity != 1)
                throw new Exception("The cross-fade did not settle on the new capture.");
            if (drift > 0.5)
                throw new Exception("Swapping captures resized the card.");

            // Closes: the frame fades first, then the card closes up around the gap.
            window.Update(CaptureSnapshot(null));
            var fadeOut = new List<double>();
            var shrankBeforeFading = false;
            var closing = Sample(() =>
            {
                var height = CardHeight();
                if (row.Visibility == Visibility.Visible)
                {
                    fadeOut.Add(host.Opacity);
                    if (height < open - 1 && host.Opacity >= 1)
                        shrankBeforeFading = true;
                }
                return height;
            }, () => row.Visibility == Visibility.Collapsed && !Animated());
            AssertGradual(closing, open, closed, "Closing the card up");
            AssertGradual(fadeOut, 1, 0, "Fading the thumbnail out");
            if (shrankBeforeFading)
                throw new Exception("The card started closing before the thumbnail had begun to fade.");
            if (front.Source != null || back.Source != null)
                throw new Exception("The closed thumbnail still holds its images.");

            // Closing and reopening in quick succession ends fully open, not half-way.
            window.Update(CaptureSnapshot(first));
            Pump(60);
            window.Update(CaptureSnapshot(null));
            Pump(60);
            window.Update(CaptureSnapshot(second));
            Sample(CardHeight, () => !Animated());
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
            if (row.Visibility != Visibility.Visible || row.Height != ThumbnailRow || row.HasAnimatedProperties)
                throw new Exception("Reduced motion must open the thumbnail at once.");
            still.Update(CaptureSnapshot(null));
            if (row.Visibility != Visibility.Collapsed || row.HasAnimatedProperties)
                throw new Exception("Reduced motion must close the thumbnail at once.");
        }
        finally { still.CloseImmediate(); }
        Console.WriteLine("PASS: thumbnail opens, cross-fades and closes gradually, survives interruption, and is instant without motion");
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
            var sweep = Field<TranslateTransform>(window, "_brandSweep");
            var restingHeight = window.ActualHeight;
            if (footer.Visibility != Visibility.Collapsed || sweep.HasAnimatedProperties)
                throw new Exception("The wordmark must stay collapsed in the resting Dynamic Island until hover.");

            cursor = new Point(24, 10);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(40);
            if (footer.Visibility != Visibility.Collapsed)
                throw new Exception("The wordmark must wait briefly so a quick pass does not flash.");

            Pump(140);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Visible)
                throw new Exception("A real hover must show the wordmark.");
            var baseMask = (LinearGradientBrush)Field<TextBlock>(window, "_brandText").OpacityMask;
            var shineMask = (LinearGradientBrush)Field<TextBlock>(window, "_brandShine").OpacityMask;
            if (baseMask.GradientStops[0].Color.A != 204 || baseMask.GradientStops[4].Color.A != 0)
                throw new Exception("The wipe must settle behind the crest and stay transparent ahead of it.");
            if (baseMask.GradientStops[2].Color.A != 0 || shineMask.GradientStops[2].Color.A != 255)
                throw new Exception("At the sweep crest the bright letters must replace the base letters.");
            for (var i = 0; i < 5; i++)
            {
                if (baseMask.GradientStops[i].Offset != shineMask.GradientStops[i].Offset)
                    throw new Exception("The two letter masks must have aligned crossfade stops.");
            }
            for (var i = 0; i < 3; i++)
            {
                var a = baseMask.GradientStops[i].Color.A / 255.0;
                var b = shineMask.GradientStops[i].Color.A / 255.0;
                if (a + b < .79)
                    throw new Exception("The trailing crossfade must not blank the letters already revealed.");
            }
            window.Update(new ActivitySnapshot(1, false, 10, 0, 0, "List Rooms", "Done", true, false));
            if (!ReferenceEquals(baseMask, Field<TextBlock>(window, "_brandText").OpacityMask))
                throw new Exception("An activity update restarted the brand sweep.");
            Pump(700);
            var shineSweep = Field<TranslateTransform>(window, "_shineSweep");
            if (Math.Abs(sweep.X - .75) > .02 || Math.Abs(shineSweep.X - .75) > .02)
                throw new Exception("The two wordmark layers did not settle together.");

            cursor = new Point(28, 14);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(40);
            if (Math.Abs(sweep.X - .75) > .05)
                throw new Exception("A further hover while the wordmark is up must not replay the wipe.");

            cursor = new Point(90, 90);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            Pump(420);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Collapsed || sweep.HasAnimatedProperties
                || Math.Abs(window.ActualHeight - restingHeight) > 1)
                throw new Exception("Leaving the card must collapse the wordmark and restore the resting Dynamic Island height.");

            cursor = new Point(30, 16);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(160);
            if (footer.Visibility != Visibility.Visible || !sweep.HasAnimatedProperties)
                throw new Exception("The next hover must reveal the wordmark again.");
            window.CloseImmediate();
            if (sweep.HasAnimatedProperties || shineSweep.HasAnimatedProperties)
                throw new Exception("Close retained brand animation clocks.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: hover wipes the wordmark in, holds it, fades it out, and can reveal it again");
    }

    private static void CheckHiddenBrand()
    {
        string expectedTitle;
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) expectedTitle = "rvt-mcp · PID " + process.Id;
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
            Pump(180);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Visible)
                throw new Exception("Hover must reveal the wordmark when branding is enabled.");

            cursor = new Point(80, 80);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            Pump(420);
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
            if (Program.PlainText(title) != expectedTitle || tool.Text != "Capture View")
                throw new Exception("Later results must update the tool line under an unchanged title.");

            cursor = new Point(90, 90);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            Pump(420);
            window.SetShowBranding(true);
            window.UpdateLayout();
            if (footer.Visibility != Visibility.Collapsed || Program.PlainText(title) != expectedTitle || tool.Text != "Capture View"
                || Math.Abs(window.ActualHeight - restingHeight) > 1)
                throw new Exception("Turning branding on keeps the resting Dynamic Island collapsed until hover.");
            var sweep = Field<TranslateTransform>(window, "_brandSweep");
            if (sweep.HasAnimatedProperties)
                throw new Exception("Turning branding on must not start the wipe by itself.");
            cursor = new Point(26, 16);
            RaisePointer(window, Mouse.MouseEnterEvent);
            Pump(180);
            if (footer.Visibility != Visibility.Visible)
                throw new Exception("Hover after turning branding on must reveal the wordmark.");
            window.CloseImmediate();
            if (sweep.HasAnimatedProperties)
                throw new Exception("Close retained brand animation clocks.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: branding off ignores hover; branding on reveals only while the pointer is on the card");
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
            var brand = Field<TextBlock>(reduced, "_brandText");
            var sweep = Field<TranslateTransform>(reduced, "_brandSweep");
            if (Field<Grid>(reduced, "_brandRow").Visibility != Visibility.Visible
                || !(brand.OpacityMask is SolidColorBrush solid) || solid.Color.A != 204
                || sweep.HasAnimatedProperties)
                throw new Exception("Reduced motion hover must show the wordmark at 0.8 alpha with no sweep.");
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
            var rimBrush = Field<RadialGradientBrush>(window, "_cursorRimBrush");
            var causticBrush = Field<RadialGradientBrush>(window, "_cursorCausticBrush");
            var rimOverlay = Field<Border>(window, "_cursorRimOverlay");
            var causticLayer = Field<Border>(window, "_cursorCausticLayer");
            var dockGrid = Field<Grid>(window, "_dockGrid");
            var dockCells = Field<Grid[]>(window, "_dockCells");
            var dockSlider = Field<Border>(window, "_dockSlider");
            var dockShift = Field<TranslateTransform>(window, "_dockSliderShift");
            var dockScale = Field<ScaleTransform>(window, "_dockSliderScale");
            var identityRow = Field<Border>(window, "_identityRow");
            var dockExpandRow = Field<Border>(window, "_dockExpandRow");
            var miniPill = Field<Border>(window, "_miniPill");
            var toolText = Field<TextBlock>(window, "_toolText");
            var toolSwapTransform = Field<TranslateTransform>(window, "_toolSwapTransform");
            var iconPath = Field<System.Windows.Shapes.Path>(window, "_iconPath");
            var orbPulse = Field<Border>(window, "_orbPulseRing");
            var orbPulseScale = Field<ScaleTransform>(window, "_orbPulseScale");
            var orbScale = Field<ScaleTransform>(window, "_orbScale");
            var sheenLayer = Field<Border>(window, "_eventSheenLayer");
            var sheenSweep = Field<TranslateTransform>(window, "_eventSheenSweep");
            var rimOrbitOverlay = Field<Border>(window, "_eventRimOverlay");
            var rimOrbitRotate = Field<RotateTransform>(window, "_eventRimRotate");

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
                throw new Exception("Resting Dynamic Island pill must keep r22 outer / r20.5 inner corners.");

            // Dynamic Island hover morph + cursor-tracking specular rim & caustic reflection
            cursor = new Point(25, 15);
            RaisePointer(window, Mouse.MouseEnterEvent);
            window.UpdateCursorSpotlight(new Point(root.ActualWidth * 0.75, root.ActualHeight * 0.25));
            Pump(520);
            if (Math.Abs(rimBrush.Center.X - 0.75) > 0.02 || Math.Abs(rimBrush.Center.Y - 0.25) > 0.02
                || Math.Abs(causticBrush.Center.X - 0.75) > 0.02 || rimOverlay.Opacity < 0.99 || causticLayer.Opacity < 0.99)
                throw new Exception("Pointer hover must track and illuminate the optical rim and caustic reflection.");
            if (identityRow.Height < 15 || dockExpandRow.Height < 40 || miniPill.Opacity > 0.05
                || root.CornerRadius != new CornerRadius(McpToastTheme.ExpandedOuterCornerRadius)
                || rimOrbitOverlay.CornerRadius != new CornerRadius(McpToastTheme.ExpandedOuterCornerRadius))
                throw new Exception("Deliberate hover must morph the Dynamic Island open (identity + dock + r18 corners) and fade the mini pill.");

            cursor = new Point(120, 120);
            RaisePointer(window, Mouse.MouseLeaveEvent);
            Pump(460);
            if (rimOverlay.Opacity > 0.01 || causticLayer.Opacity > 0.01)
                throw new Exception("Pointer leave must fade out the optical rim and caustic reflection.");
            if (identityRow.Height > 0.1 || dockExpandRow.Height > 0.1 || miniPill.Opacity < 0.99
                || root.CornerRadius != new CornerRadius(McpToastTheme.RestingOuterCornerRadius))
                throw new Exception("Pointer leave must collapse the Dynamic Island back to the 1-row r22 resting pill.");

            // WOW #2: unified recessed counter dock slides with elastic GlassLens stretch,
            // GlassSwap blurs->sharpens incoming titles, GlassDraw draws vector icons, and errors NEVER shake.
            AssertLensMatchesColumn(0, "initial en col 0");
            var leftBeforeError = window.Left;
            window.Update(new ActivitySnapshot(1, false, 1, 1, 0, "Set Parameter", "Read-only", false, true));
            if (!dockShift.HasAnimatedProperties || !dockScale.HasAnimatedProperties)
                throw new Exception("Incrementing Failed must animate the elastic GlassLens to column 1.");
            if (toolText.Effect == null || !iconPath.HasAnimatedProperties
                || !rimOrbitRotate.HasAnimatedProperties || !rimOrbitOverlay.HasAnimatedProperties)
                throw new Exception("Live title & failure updates must trigger GlassSwap blur, GlassDraw stroke, and orbiting border light animations.");
            for (var sample = 0; sample < 3; sample++)
            {
                Pump(35);
                if (Math.Abs(slide.X) > 0.01 || Math.Abs(window.Left - leftBeforeError) > 0.01)
                    throw new Exception($"Errors must never shake or shift the toast card (slide.X={slide.X}, left={window.Left}).");
            }
            Pump(950);
            if (dockShift.HasAnimatedProperties || dockSlider.HasAnimatedProperties || dockScale.HasAnimatedProperties
                || Math.Abs(dockScale.ScaleX - 1.0) > 0.001 || toolText.Effect != null || Math.Abs(toolSwapTransform.Y) > 0.01
                || iconPath.HasAnimatedProperties || Math.Abs(iconPath.StrokeDashOffset) > 0.01
                || rimOrbitRotate.HasAnimatedProperties || rimOrbitOverlay.HasAnimatedProperties || rimOrbitOverlay.Opacity > 0.01)
                throw new Exception("Dock lens, GlassSwap, GlassDraw and orbiting rim light did not settle cleanly with zero retained clocks.");
            AssertLensMatchesColumn(1, "en failed col 1");

            // Bug 2 regression: no-op Update and deferred-capture Update (same counts) on a card with HasFailure
            // must NOT trigger a false red ripple, sheen sweep or orbiting rim light.
            window.Update(new ActivitySnapshot(1, false, 1, 1, 0, "Set Parameter", "Read-only", false, true));
            Pump(60);
            if (orbPulse.Opacity > 0.01 || orbPulse.HasAnimatedProperties || sheenLayer.Opacity > 0.01 || sheenSweep.HasAnimatedProperties
                || rimOrbitOverlay.Opacity > 0.01 || rimOrbitRotate.HasAnimatedProperties)
                throw new Exception($"Duplicate snapshot triggered false feedback (ripple opacity={orbPulse.Opacity}, sheen opacity={sheenLayer.Opacity}, rim opacity={rimOrbitOverlay.Opacity}).");

            var deferredCapture = WritePng("rvtmcp-toast-deferred-capture.png", 120, 80);
            window.Update(new ActivitySnapshot(1, false, 1, 1, 0, "Set Parameter", "Read-only", false, true, imagePath: deferredCapture));
            Pump(60);
            if (orbPulse.Opacity > 0.01 || orbPulse.HasAnimatedProperties || sheenLayer.Opacity > 0.01 || sheenSweep.HasAnimatedProperties
                || rimOrbitOverlay.Opacity > 0.01 || rimOrbitRotate.HasAnimatedProperties)
                throw new Exception("Deferred capture tick without counter increase triggered false red ripple, sheen or rim orbit.");

            window.Update(new ActivitySnapshot(1, false, 2, 1, 1, "Capture View", "Saved", true, true));
            Pump(650);
            AssertLensMatchesColumn(2, "en capture col 2");

            window.Update(new ActivitySnapshot(1, false, 3, 1, 1, "List Rooms", "Done", true, true));
            Pump(650);
            AssertLensMatchesColumn(0, "en success col 0");

            // Bug 1 secondary regression: column width grows mid-slide (en 99 -> 100 while sliding col 1 -> col 0).
            window.Update(new ActivitySnapshot(1, false, 99, 2, 1, "Set Parameter", "Failed", false, true));
            Pump(750);
            AssertLensMatchesColumn(1, "en 99 before growth");
            window.Update(new ActivitySnapshot(1, false, 100, 2, 1, "List Rooms", "Done", true, true));
            Pump(750);
            if (dockShift.HasAnimatedProperties || dockSlider.HasAnimatedProperties)
                throw new Exception("Dock lens retained clocks after 99 -> 100 mid-slide growth.");
            AssertLensMatchesColumn(0, "en 99->100 mid-slide col 0");

            // Trigger in-flight effects and verify CloseImmediate clears every clock cleanly.
            window.Update(new ActivitySnapshot(1, false, 101, 2, 1, "Align Views", "Done", true, true));
            window.CloseImmediate();
            if (dockShift.HasAnimatedProperties || dockSlider.HasAnimatedProperties || dockScale.HasAnimatedProperties
                || orbPulse.HasAnimatedProperties || orbPulseScale.HasAnimatedProperties || orbScale.HasAnimatedProperties
                || sheenLayer.HasAnimatedProperties || sheenSweep.HasAnimatedProperties || rimOverlay.HasAnimatedProperties
                || causticLayer.HasAnimatedProperties || toolText.Effect != null || toolSwapTransform.HasAnimatedProperties
                || iconPath.HasAnimatedProperties || rimOrbitOverlay.HasAnimatedProperties || rimOrbitRotate.HasAnimatedProperties)
                throw new Exception("Closing the toast retained optical glass animation clocks.");
        }
        finally { window.CloseImmediate(); }

        // Bug 1 regression: sweep all 15 shipped locales (including de: Erfolge / Fehler / Aufnahmen)
        // with 0-digit and 3-digit counts; lens must match exact Offset & ActualWidth of every column.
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
                var locWindow = new McpToastWindow(
                    new ActivitySnapshot(2, false, 0, 0, 0, "Capture View", "Ready", true, false),
                    null, null, null, null, null, () => new Point(-999, -999), () => false);
                try
                {
                    locWindow.SetPosition(50, 50);
                    locWindow.Show();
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

        // Reduced motion: dock lens snaps immediately without clocks and no event sheen runs.
        var still = Create(motion: false);
        try
        {
            still.SetPosition(50, 50);
            still.Show();
            still.UpdateLayout();
            var stillGrid = Field<Grid>(still, "_dockGrid");
            var slider = Field<Border>(still, "_dockSlider");
            var shift = Field<TranslateTransform>(still, "_dockSliderShift");
            var sheen = Field<Border>(still, "_eventSheenLayer");
            var stillRim = Field<Border>(still, "_eventRimOverlay");
            still.Update(new ActivitySnapshot(1, false, 9, 1, 0, "Set Parameter", "Failed", false, true));
            still.UpdateLayout();
            var col1 = stillGrid.ColumnDefinitions[1];
            if (Math.Abs(shift.X - col1.Offset) > 0.5 || Math.Abs(slider.ActualWidth - col1.ActualWidth) > 0.5
                || shift.HasAnimatedProperties || slider.HasAnimatedProperties || sheen.Opacity != 0 || stillRim.Opacity != 0)
                throw new Exception("Reduced motion must snap the dock lens to column bounds and skip optical sheen/rim animations.");
        }
        finally { still.CloseImmediate(); }
        Console.WriteLine("PASS: optical glass r16 rim, cursor refraction, exact-bounds dock lens (en/de/3-digit/mid-slide), no-op feedback guard, calm no-shake errors and clock cleanup");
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

            // Dragging updates both opacity and status body in place (same HWND & CardId, zero flicker).
            opacity = 70;
            manager.ApplyGlassOpacity();
            if (!activity.UpdateVisibleStatus("Glass opacity", "70%", 4))
                throw new Exception("UpdateVisibleStatus did not update the visible preview card.");
            manager.Render();
            Pump(40);
            var sameWindow = Field<McpToastWindow>(manager, "_window");
            var alpha70 = MidAlpha(glassBody);
            if (!ReferenceEquals(window, sameWindow) || sameWindow.CardId != cardId)
                throw new Exception("Live opacity preview recreated the toast window instead of updating in place.");
            if (alpha70 >= alpha88 || root.Opacity != 1 || toolText.Opacity != 1)
                throw new Exception($"70% glass must lower only background alpha ({alpha70} vs {alpha88}) while keeping text crisp.");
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
        Console.WriteLine("PASS: 70-100% glass opacity scales only background alpha, previews live in place without flicker, and preserves activity cards");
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

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
}
