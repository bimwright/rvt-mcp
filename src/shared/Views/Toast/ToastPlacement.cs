using System;
using System.Collections.Generic;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>Pure rectangle (DIPs or physical pixels); no WPF, host objects, or screen-coordinate persistence.</summary>
    public readonly struct ToastBounds
    {
        public ToastBounds(double left, double top, double width, double height)
        {
            Left = left; Top = top; Width = Math.Max(0, width); Height = Math.Max(0, height);
        }

        public double Left { get; }
        public double Top { get; }
        public double Width { get; }
        public double Height { get; }
        public double Right => Left + Width;
        public double Bottom => Top + Height;
    }

    /// <summary>Pure placement geometry for the activity card.</summary>
    public static class ToastPlacement
    {
        public const double Margin = 16;

        /// <summary>Extra gap under the owner's top edge so a top-corner card clears Revit's title bar and ribbon tab row.</summary>
        public const double RibbonClearance = 56;

        /// <summary>Corner anchor inside the owner window, plus the saved drag offset when drag is on.</summary>
        public static ToastBounds Anchor(ToastBounds owner, double width, double height, ToastPositionOptions options)
        {
            var left = options.Right ? owner.Right - Margin - width : owner.Left + Margin;
            var top = options.Bottom ? owner.Bottom - Margin - height : owner.Top + Margin + RibbonClearance;
            if (options.DragEnabled && options.HasOffset)
            {
                left += options.OffsetX.Value;
                top += options.OffsetY.Value;
            }
            return new ToastBounds(left, top, width, height);
        }

        /// <summary>Keep the card inside the work area; non-finite input falls back to the work-area corner.</summary>
        public static ToastBounds Clamp(ToastBounds card, ToastBounds work)
        {
            var left = ToastPositionOptions.Finite(card.Left) ? card.Left : work.Left;
            var top = ToastPositionOptions.Finite(card.Top) ? card.Top : work.Top;
            return new ToastBounds(Math.Max(work.Left, Math.Min(left, work.Right - card.Width)),
                Math.Max(work.Top, Math.Min(top, work.Bottom - card.Height)), card.Width, card.Height);
        }

        /// <summary>
        /// Pick the monitor work area best matching <paramref name="card"/>: largest overlap first, or nearest
        /// center distance when off-screen (e.g. an unplugged secondary monitor).
        /// </summary>
        public static ToastBounds NearestWorkArea(ToastBounds card, IReadOnlyList<ToastBounds> workAreas, ToastBounds fallback)
        {
            if (workAreas == null || workAreas.Count == 0)
                return fallback;
            if (workAreas.Count == 1)
                return workAreas[0];

            var left = ToastPositionOptions.Finite(card.Left) ? card.Left : fallback.Left;
            var top = ToastPositionOptions.Finite(card.Top) ? card.Top : fallback.Top;
            var right = left + card.Width;
            var bottom = top + card.Height;
            var cx = left + card.Width * 0.5;
            var cy = top + card.Height * 0.5;

            var best = workAreas[0];
            var bestOverlap = -1.0;
            var bestDistSq = double.PositiveInfinity;

            for (var i = 0; i < workAreas.Count; i++)
            {
                var work = workAreas[i];
                var overlapW = Math.Max(0, Math.Min(right, work.Right) - Math.Max(left, work.Left));
                var overlapH = Math.Max(0, Math.Min(bottom, work.Bottom) - Math.Max(top, work.Top));
                var overlap = overlapW * overlapH;

                var dx = cx < work.Left ? work.Left - cx : (cx > work.Right ? cx - work.Right : 0);
                var dy = cy < work.Top ? work.Top - cy : (cy > work.Bottom ? cy - work.Bottom : 0);
                var distSq = dx * dx + dy * dy;

                if (overlap > bestOverlap || (overlap == bestOverlap && distSq < bestDistSq))
                {
                    bestOverlap = overlap;
                    bestDistSq = distSq;
                    best = work;
                }
            }
            return best;
        }

        /// <summary>
        /// Clamp a dragged card across all connected monitors so it glides smoothly across touching bezels
        /// without entering dead-corner voids on non-rectangular (L-shaped) monitor layouts.
        /// </summary>
        public static ToastBounds ClampToMonitors(ToastBounds card, IReadOnlyList<ToastBounds> workAreas,
            ToastBounds fallback, double? pointerX = null, double? pointerY = null)
        {
            if (workAreas == null || workAreas.Count == 0)
                return Clamp(card, fallback);
            if (workAreas.Count == 1)
                return Clamp(card, workAreas[0]);

            var primary = FindContainingWorkArea(pointerX, pointerY, workAreas)
                ?? NearestWorkArea(card, workAreas, fallback);

            var rawLeft = ToastPositionOptions.Finite(card.Left) ? card.Left : primary.Left;
            var rawTop = ToastPositionOptions.Finite(card.Top) ? card.Top : primary.Top;

            // Expand along touching horizontal neighbours whose vertical span covers the card, and likewise vertically.
            const double seamTolerance = 2.0;
            var clampedTop = Math.Max(primary.Top, Math.Min(rawTop, primary.Bottom - card.Height));
            var allowedLeft = primary.Left;
            var allowedRight = primary.Right;
            for (var pass = 0; pass < workAreas.Count; pass++)
            {
                var expanded = false;
                for (var i = 0; i < workAreas.Count; i++)
                {
                    var m = workAreas[i];
                    if (clampedTop < m.Top - seamTolerance || clampedTop + card.Height > m.Bottom + seamTolerance)
                        continue;
                    if (m.Left < allowedLeft && m.Right >= allowedLeft - seamTolerance)
                    {
                        allowedLeft = m.Left;
                        expanded = true;
                    }
                    if (m.Right > allowedRight && m.Left <= allowedRight + seamTolerance)
                    {
                        allowedRight = m.Right;
                        expanded = true;
                    }
                }
                if (!expanded) break;
            }
            var finalLeft = Math.Max(allowedLeft, Math.Min(rawLeft, allowedRight - card.Width));

            var allowedTop = primary.Top;
            var allowedBottom = primary.Bottom;
            for (var pass = 0; pass < workAreas.Count; pass++)
            {
                var expanded = false;
                for (var i = 0; i < workAreas.Count; i++)
                {
                    var m = workAreas[i];
                    if (finalLeft < m.Left - seamTolerance || finalLeft + card.Width > m.Right + seamTolerance)
                        continue;
                    if (m.Top < allowedTop && m.Bottom >= allowedTop - seamTolerance)
                    {
                        allowedTop = m.Top;
                        expanded = true;
                    }
                    if (m.Bottom > allowedBottom && m.Top <= allowedBottom + seamTolerance)
                    {
                        allowedBottom = m.Bottom;
                        expanded = true;
                    }
                }
                if (!expanded) break;
            }
            var finalTop = Math.Max(allowedTop, Math.Min(rawTop, allowedBottom - card.Height));
            return new ToastBounds(finalLeft, finalTop, card.Width, card.Height);
        }

        private static ToastBounds? FindContainingWorkArea(double? x, double? y, IReadOnlyList<ToastBounds> workAreas)
        {
            if (!x.HasValue || !y.HasValue || !ToastPositionOptions.Finite(x.Value) || !ToastPositionOptions.Finite(y.Value))
                return null;
            for (var i = 0; i < workAreas.Count; i++)
            {
                var w = workAreas[i];
                if (x.Value >= w.Left && x.Value <= w.Right && y.Value >= w.Top && y.Value <= w.Bottom)
                    return w;
            }
            return null;
        }

        /// <summary>
        /// A card opens downward. Only when the extra height does not fit below it, and there is more space above,
        /// it opens upward. The set corner does not matter: only where the resting card is.
        /// </summary>
        public static bool GrowUp(ToastBounds card, ToastBounds work, double extraHeight)
        {
            var above = card.Top - work.Top;
            var below = work.Bottom - card.Bottom;
            return below < extraHeight && above > below;
        }

        /// <summary>A press only becomes a drag past the system drag distance; below it stays a click.</summary>
        public static bool DragThreshold(double dx, double dy, double horizontal, double vertical) =>
            Math.Abs(dx) >= horizontal || Math.Abs(dy) >= vertical;
    }
}
