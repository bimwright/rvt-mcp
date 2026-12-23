using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// The tick or cross in the card's status orb, on a pale disc and ring in the colour of the latest result: green
    /// for a success, blue for a capture, violet for a report, red for anything that failed. A ring closes
    /// around the disc, the mark is written stroke by stroke, and a short light passes over a tick. One clock drives
    /// plain strokes (no Effect, no OpacityMask); at rest there is no clock and nothing is drawn again.
    /// </summary>
    internal sealed class ToastStatusMark : FrameworkElement
    {
        internal const double Diameter = 28;
        private const double WrittenMs = 380; // the last stroke ends
        private const double TotalMs = 660;
        private const double PassMs = 560; // the light alone

        private const double Radius = 13.3;
        private const double RingMs = 320;
        private const double MarkStartMs = 120;
        private const double TailDegrees = 95;
        private static readonly Point Center = new Point(Diameter / 2, Diameter / 2);
        private static readonly Point[] Tick = { new Point(9.4, 14.3), new Point(12.8, 17.6), new Point(18.8, 10.6) };
        private static readonly Point[] CrossDown = { new Point(10.3, 10.3), new Point(17.7, 17.7) };
        private static readonly Point[] CrossUp = { new Point(17.7, 10.3), new Point(10.3, 17.7) };

        private static readonly DependencyProperty ElapsedProperty = DependencyProperty.Register("Elapsed", typeof(double),
            typeof(ToastStatusMark), new FrameworkPropertyMetadata(TotalMs, FrameworkPropertyMetadataOptions.AffectsRender));

        private bool _isDark;
        private bool _lightOnly;
        private ToastEventKind? _from;
        private int _generation;

        internal ToastStatusMark()
        {
            Width = Height = Diameter;
            IsHitTestVisible = false;
        }

        internal ToastEventKind Kind { get; private set; }
        internal bool IsPlaying => HasAnimatedProperties;
        /// <summary>How long after the last start the mark is complete; 0 when it already is.</summary>
        internal double WrittenAfterMs { get; private set; }

        internal void SetDarkTheme(bool isDark)
        {
            _isDark = isDark;
            InvalidateVisual();
        }

        /// <summary>Shows the finished mark at once.</summary>
        internal void Show(ToastEventKind kind)
        {
            Kind = kind;
            Settle();
            InvalidateVisual();
        }

        /// <summary>Writes the mark. <paramref name="from"/> is the result it replaces, null on a new card.</summary>
        internal void Write(ToastEventKind? from, double waitMs = 0) => Play(from, lightOnly: false, waitMs);

        /// <summary>The same kind of success again: the tick stays and only the light passes.</summary>
        internal void PassLight()
        {
            if (!IsPlaying)
                Play(Kind, lightOnly: true, 0);
        }

        internal void Settle()
        {
            _generation++;
            WrittenAfterMs = 0;
            BeginAnimation(ElapsedProperty, null);
        }

        private void Play(ToastEventKind? from, bool lightOnly, double waitMs)
        {
            _from = from;
            _lightOnly = lightOnly;
            WrittenAfterMs = lightOnly ? 0 : waitMs + WrittenMs;
            var generation = ++_generation;
            var end = lightOnly ? PassMs : TotalMs;
            var run = new DoubleAnimation(-waitMs, end, TimeSpan.FromMilliseconds(waitMs + end));
            run.Completed += (_, __) =>
            {
                if (generation == _generation)
                    Settle();
            };
            BeginAnimation(ElapsedProperty, run);
        }

        protected override void OnRender(DrawingContext context)
        {
            var t = (double)GetValue(ElapsedProperty);
            var look = Look.For(_isDark, Kind);
            if (_lightOnly || t >= TotalMs)
            {
                DrawFinished(context, look);
                if (t < TotalMs)
                {
                    DrawRingLight(context, look, 360 * Ease(t / 520), 1 - Share(t, 380, 520));
                    DrawTickLight(context, look, Share(t, 260, PassMs));
                }
                return;
            }

            if (_from.HasValue && t < 200)
            {
                context.PushOpacity(1 - Share(t, 0, 200));
                DrawFinished(context, Look.For(_isDark, _from.Value));
                context.Pop();
            }
            if (t <= 0)
                return;

            context.PushOpacity(Share(t, 0, 240));
            context.DrawEllipse(look.Disc, null, Center, Radius, Radius);
            context.Pop();
            var ring = 360 * Ease(t / RingMs);
            DrawArc(context, look.Ring, 0, ring);
            DrawRingLight(context, look, ring, 1 - Share(t, RingMs - 60, RingMs + 160));
            if (look.IsTick)
            {
                DrawPart(context, look.Stroke, Tick, 0, Ease(Share(t, MarkStartMs, WrittenMs)));
                DrawTickLight(context, look, Share(t, WrittenMs - 20, TotalMs - 20));
            }
            else
            {
                DrawPart(context, look.Stroke, CrossDown, 0, Ease(Share(t, MarkStartMs, 250)));
                DrawPart(context, look.Stroke, CrossUp, 0, Ease(Share(t, 240, WrittenMs)));
            }
        }

        private void DrawFinished(DrawingContext context, Look look)
        {
            context.DrawEllipse(look.Disc, look.Ring, Center, Radius, Radius);
            if (look.IsTick)
                DrawPart(context, look.Stroke, Tick, 0, 1);
            else
            {
                DrawPart(context, look.Stroke, CrossDown, 0, 1);
                DrawPart(context, look.Stroke, CrossUp, 0, 1);
            }
        }

        /// <summary>A soft tail that ends in the head of the ring: strokes of falling length on top of each other.</summary>
        private static void DrawRingLight(DrawingContext context, Look look, double head, double opacity)
        {
            if (opacity <= 0)
                return;
            context.PushOpacity(opacity);
            var tail = Math.Min(TailDegrees, head);
            for (var i = 0; i < look.Light.Length; i++)
                DrawArc(context, look.Light[i], head - tail * (1 - (double)i / look.Light.Length), head);
            context.Pop();
        }

        private static void DrawTickLight(DrawingContext context, Look look, double share)
        {
            if (share <= 0 || share >= 1)
                return;
            const double length = 0.5;
            var middle = Ease(share) * (1 + length) - length / 2;
            for (var i = 0; i < look.Glint.Length; i++) // soft at both ends
            {
                var half = length / 2 * (1 - (double)i / look.Glint.Length);
                DrawPart(context, look.Glint[i], Tick, Math.Max(0, middle - half), Math.Min(1, middle + half));
            }
        }

        /// <summary>Clockwise, in degrees from the middle of the left edge, like the light on the card's rim.</summary>
        private static void DrawArc(DrawingContext context, Pen pen, double from, double to)
        {
            if (to - from < 0.5)
                return;
            Point At(double degrees)
            {
                var angle = (180 + degrees) * Math.PI / 180;
                return new Point(Center.X + Radius * Math.Cos(angle), Center.Y + Radius * Math.Sin(angle));
            }
            var arc = new StreamGeometry();
            using (var path = arc.Open())
            {
                var middle = (from + to) / 2; // two halves, so a full lap is not an arc between equal points
                path.BeginFigure(At(from), false, false);
                path.ArcTo(At(middle), new Size(Radius, Radius), 0, false, SweepDirection.Clockwise, true, true);
                path.ArcTo(At(to), new Size(Radius, Radius), 0, false, SweepDirection.Clockwise, true, true);
            }
            arc.Freeze();
            context.DrawGeometry(null, pen, arc);
        }

        /// <summary>The part of a stroke between two shares of its length.</summary>
        private static void DrawPart(DrawingContext context, Pen pen, Point[] points, double from, double to)
        {
            if (to - from <= 0.001)
                return;
            double length = 0;
            for (var i = 1; i < points.Length; i++)
                length += (points[i] - points[i - 1]).Length;
            double start = from * length, end = to * length, passed = 0;
            var part = new StreamGeometry();
            using (var path = part.Open())
            {
                var begun = false;
                for (var i = 1; i < points.Length; i++)
                {
                    var step = points[i] - points[i - 1];
                    double a = Math.Max(start - passed, 0), b = Math.Min(end - passed, step.Length);
                    if (b > a)
                    {
                        if (!begun)
                            path.BeginFigure(points[i - 1] + step * (a / step.Length), false, false);
                        begun = true;
                        path.LineTo(points[i - 1] + step * (b / step.Length), true, true);
                    }
                    passed += step.Length;
                }
            }
            part.Freeze();
            context.DrawGeometry(null, pen, part);
        }

        internal static SolidColorBrush Ink(ToastPalette palette, ToastEventKind kind) =>
            kind == ToastEventKind.Error ? palette.Error
            : kind == ToastEventKind.Report ? palette.DotReport
            : kind == ToastEventKind.Capture ? palette.Capture : palette.Success;

        private static double Share(double t, double from, double to) => Math.Max(0, Math.Min(1, (t - from) / (to - from)));

        private static double Ease(double x)
        {
            x = Math.Max(0, Math.Min(1, x));
            return x * x * (3 - 2 * x);
        }

        private sealed class Look
        {
            private static readonly Look[,] All = Build();

            private Look(bool isDark, ToastEventKind kind)
            {
                IsTick = kind != ToastEventKind.Error;
                var palette = ToastPalette.For(isDark);
                var ink = Ink(palette, kind).Color;
                // The same colours as the dots of the counters and of the result rows.
                var tint = (kind == ToastEventKind.Error ? palette.DotError
                    : kind == ToastEventKind.Report ? palette.DotReport
                    : kind == ToastEventKind.Capture ? palette.DotCapture : palette.DotSuccess).Color;
                Color Alpha(byte a) => Color.FromArgb(a, tint.R, tint.G, tint.B);

                var disc = new LinearGradientBrush(Alpha(isDark ? (byte)0x0A : (byte)0x07), Alpha(isDark ? (byte)0x1A : (byte)0x16), 90);
                disc.Freeze();
                Disc = disc;
                Ring = NewPen(Alpha(isDark ? (byte)0x3C : (byte)0x38), 1.3);
                Stroke = NewPen(ink, 2.1);
                Pen[] Soft(int strokes, byte alpha, Color color, double width)
                {
                    var pens = new Pen[strokes];
                    for (var i = 0; i < strokes; i++)
                        pens[i] = NewPen(Color.FromArgb(alpha, color.R, color.G, color.B), width);
                    return pens;
                }
                Light = Soft(8, 0x11, isDark ? ToastPalette.Lighten(tint, 0.45) : tint, 1.6);
                Glint = Soft(5, isDark ? (byte)0x50 : (byte)0x34, ToastPalette.Lighten(tint, 0.8), 2.1);
            }

            internal bool IsTick { get; }
            internal Brush Disc { get; }
            internal Pen Ring { get; }
            internal Pen Stroke { get; }
            internal Pen[] Glint { get; }
            internal Pen[] Light { get; }

            internal static Look For(bool isDark, ToastEventKind kind) => All[isDark ? 1 : 0, (int)kind];

            private static Look[,] Build()
            {
                var all = new Look[2, 4];
                for (var kind = 0; kind < 4; kind++)
                {
                    all[0, kind] = new Look(false, (ToastEventKind)kind);
                    all[1, kind] = new Look(true, (ToastEventKind)kind);
                }
                return all;
            }

            private static Pen NewPen(Color color, double width)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                pen.Freeze();
                return pen;
            }
        }
    }
}
