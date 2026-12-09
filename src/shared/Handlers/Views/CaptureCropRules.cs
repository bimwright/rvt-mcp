using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Revit-free rules of capture_view_image's mark hiding. ExportImage (FitToPage) frames a cropped view to its
    /// crop plus every section, elevation or callout mark the view draws, even a mark far outside the crop, so one
    /// stray section line can turn a portrait plan into a mostly empty landscape image. Marks whose box lies wholly
    /// outside the crop are hidden for the export only; marks that touch or cross the crop stay.
    /// </summary>
    public static class CaptureCropRules
    {
        /// <summary>Gap in the crop box's own XY (feet) a mark must clear to count as outside.</summary>
        public const double ToleranceFeet = 0.01;

        public const int MaxReportedIds = 50;

        public readonly struct Box2D
        {
            public Box2D(double minX, double minY, double maxX, double maxY)
            {
                MinX = Math.Min(minX, maxX); MaxX = Math.Max(minX, maxX);
                MinY = Math.Min(minY, maxY); MaxY = Math.Max(minY, maxY);
            }

            public double MinX { get; }
            public double MinY { get; }
            public double MaxX { get; }
            public double MaxY { get; }

            /// <summary>The XY extent of points already in the crop box's coordinates.</summary>
            public static Box2D Around(IEnumerable<(double X, double Y)> points)
            {
                var list = points.ToList();
                if (list.Count == 0) throw new ArgumentException("At least one point is required.", nameof(points));
                return new Box2D(list.Min(p => p.X), list.Min(p => p.Y), list.Max(p => p.X), list.Max(p => p.Y));
            }
        }

        /// <summary>True when the mark's box clears the crop on some side by more than the tolerance.</summary>
        public static bool IsWhollyOutside(Box2D crop, Box2D mark) =>
            mark.MaxX < crop.MinX - ToleranceFeet
            || mark.MinX > crop.MaxX + ToleranceFeet
            || mark.MaxY < crop.MinY - ToleranceFeet
            || mark.MinY > crop.MaxY + ToleranceFeet;

        /// <summary>The ids of the marks wholly outside the crop, in the order given.</summary>
        public static List<long> MarksToHide(Box2D crop, IEnumerable<(long Id, Box2D Box)> marks) =>
            marks.Where(m => IsWhollyOutside(crop, m.Box)).Select(m => m.Id).ToList();
    }
}
