using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// A hair-thin streak of light that runs one lap of the card's rim in the last seconds before the card closes: clockwise,
    /// from the middle of the left edge. It draws plain strokes only (no Effect, no OpacityMask, no animation
    /// clock) and asks for no room, so it can never change the card's size.
    /// </summary>
    internal sealed class ToastRimLight : FrameworkElement
    {
        private const double Thickness = 0.9;
        private const double TailShare = 0.22; // of the whole rim
        private const double SoftHead = 5;
        // A smaller move cannot be seen, so it is not drawn.
        private const double MinStep = 0.5;

        private static readonly Pen[] LightCore = Pens(Color.FromRgb(0xD6, 0xCC, 0xFF), 28, 0.96, Thickness);
        private static readonly Pen[] LightHalo = Pens(Color.FromRgb(0xD6, 0xCC, 0xFF), 12, 0.14, Thickness * 2.6);
        private static readonly Pen[] DarkCore = Pens(Color.FromRgb(0xEC, 0xE8, 0xFF), 28, 0.96, Thickness);
        private static readonly Pen[] DarkHalo = Pens(Color.FromRgb(0xEC, 0xE8, 0xFF), 12, 0.20, Thickness * 2.6);

        private readonly List<Point> _points = new List<Point>();
        private readonly List<double> _distances = new List<double>();
        private Size _card;
        private CornerRadius _corners;
        private bool _isDark;
        private double _progress;
        private double _drawnProgress = -1;

        internal ToastRimLight()
        {
            IsHitTestVisible = false;
            Visibility = Visibility.Collapsed;
        }

        private double Length => _distances.Count == 0 ? 0 : _distances[_distances.Count - 1];

        internal void SetCard(Size size, CornerRadius corners)
        {
            if (_card == size && _corners == corners)
                return;
            _card = size;
            _corners = corners;
            _points.Clear(); // built again when the light is drawn
            _distances.Clear();
            InvalidateVisual();
        }

        internal void SetDarkTheme(bool isDark)
        {
            _isDark = isDark;
            InvalidateVisual();
        }

        /// <summary>0 = just started, 1 = back at the start; null hides the light.</summary>
        internal void SetProgress(double? progress)
        {
            Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
            if (!progress.HasValue)
                return;
            _progress = Math.Max(0, Math.Min(1, progress.Value));
            if (_drawnProgress < 0 || Math.Abs(_progress - _drawnProgress) * Length >= MinStep)
                InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) => new Size(0, 0);

        protected override void OnRender(DrawingContext context)
        {
            if (_points.Count == 0)
                BuildRim();
            _drawnProgress = _progress;
            if (_points.Count == 0)
                return;
            var head = _progress * Length;
            var tail = Math.Min(TailShare * Length, head); // grows out of the start point
            DrawStreak(context, _isDark ? DarkHalo : LightHalo, head, tail);
            DrawStreak(context, _isDark ? DarkCore : LightCore, head, tail);
        }

        /// <summary>Strokes of falling length on top of each other. There are no joints that could show while the streak moves.</summary>
        private void DrawStreak(DrawingContext context, Pen[] pens, double head, double tail)
        {
            for (var i = 0; i < pens.Length; i++)
            {
                var x = (double)i / pens.Length;
                var from = head - tail * (1 - x);
                var to = head - SoftHead * x;
                if (to - from > 0.2)
                    context.DrawGeometry(null, pens[i], RimPart(from, to));
            }
        }

        private void BuildRim()
        {
            double w = _card.Width, h = _card.Height;
            if (w < 60 || h < 40)
                return;
            const double inset = McpToastTheme.RimThickness / 2;
            var top = Math.Min(_corners.TopLeft, h / 2) - inset;
            var bottom = Math.Min(_corners.BottomLeft, h / 2) - inset;

            void Add(double x, double y)
            {
                var point = new Point(x, y);
                var n = _points.Count;
                var step = n == 0 ? 0 : (point - _points[n - 1]).Length;
                if (n > 0 && step < 0.001)
                    return;
                _points.Add(point);
                _distances.Add(n == 0 ? 0 : _distances[n - 1] + step);
            }
            void Corner(double x, double y, double radius, double fromDegrees)
            {
                for (var i = 0; i <= 30; i++)
                {
                    var angle = (fromDegrees + 3 * i) * Math.PI / 180;
                    Add(x + radius * Math.Cos(angle), y + radius * Math.Sin(angle));
                }
            }

            Add(inset, h / 2);
            Corner(inset + top, inset + top, top, 180);
            Corner(w - inset - top, inset + top, top, 270);
            Corner(w - inset - bottom, h - inset - bottom, bottom, 0);
            Corner(inset + bottom, h - inset - bottom, bottom, 90);
            Add(inset, h / 2);
        }

        private Geometry RimPart(double from, double to)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(PointAt(from, out var next), false, false);
                for (; next < _points.Count && _distances[next] < to; next++)
                    context.LineTo(_points[next], true, true);
                context.LineTo(PointAt(to, out _), true, true);
            }
            geometry.Freeze();
            return geometry;
        }

        private Point PointAt(double distance, out int next)
        {
            var i = _distances.BinarySearch(distance);
            if (i < 0) i = ~i;
            next = Math.Max(1, Math.Min(_distances.Count - 1, i));
            var start = _distances[next - 1];
            return _points[next - 1] + (_points[next] - _points[next - 1]) * ((distance - start) / (_distances[next] - start));
        }

        /// <summary>The strokes overlap, so each one adds only the step up to the next brightness.</summary>
        private static Pen[] Pens(Color color, int levels, double peak, double width)
        {
            double Brightness(int level)
            {
                var x = (double)level / levels;
                return peak * x * x * (3 - 2 * x);
            }
            var pens = new Pen[levels];
            for (var i = 0; i < levels; i++)
            {
                var alpha = 1 - (1 - Brightness(i + 1)) / (1 - Brightness(i));
                var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * alpha), color.R, color.G, color.B));
                brush.Freeze();
                pens[i] = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
                pens[i].Freeze();
            }
            return pens;
        }
    }
}
