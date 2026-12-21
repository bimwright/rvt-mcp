using System;

namespace RvtMcp.Plugin.Reports.Navigation
{
    /// <summary>
    /// Host-free absolute zoom rectangle math for report link clicks and Quick Preview.
    /// Computes deterministic half-extents along a view's Right and Up axes from the target elements'
    /// union bounding box and the configured zoom factor, avoiding the relative zoom drift caused by
    /// calling Revit's <c>UIView.Zoom(factor)</c> after <c>UIDocument.ShowElements</c>.
    /// </summary>
    public static class ReportLinkZoom
    {
        /// <summary>
        /// Framing multiplier at 100% zoom so the selection occupies ~45% of the framed span.
        /// Even at the tightest 200% step (~91% of frame), the full selection stays inside the viewport.
        /// </summary>
        public const double BaseSpanFactor = 2.2;

        /// <summary>Minimum base span in Revit internal feet (~1.2 m) so a point, tag, or axis-aligned line stays readable.</summary>
        public const double MinBaseSpanFeet = 4.0;

        /// <summary>Minimum target half-extent in feet (~0.15 m full span) so ZoomAndCenterRectangle never gets a degenerate box.</summary>
        public const double MinHalfSpanFeet = 0.25;

        public const double MinZoomFactor = 0.25;
        public const double MaxZoomFactor = 4.0;

        public static double NormalizeFactor(double zoomFactor)
        {
            if (double.IsNaN(zoomFactor) || double.IsInfinity(zoomFactor) || zoomFactor <= 0)
                return 1.0;
            if (zoomFactor < MinZoomFactor) return MinZoomFactor;
            if (zoomFactor > MaxZoomFactor) return MaxZoomFactor;
            return zoomFactor;
        }

        /// <summary>
        /// Computes target half-extents (in Revit internal feet) along the view's Right and Up axes from
        /// the projected union spans and <paramref name="zoomFactor"/>. Values &lt; 1.0 widen the frame
        /// for context; values &gt; 1.0 tighten focus. Purely a function of target bounds and zoom factor,
        /// so repeated clicks always produce the exact same viewport.
        /// </summary>
        public static (double HalfRight, double HalfUp) PlanHalfExtents(double spanRight, double spanUp, double zoomFactor)
        {
            var r = IsFinite(spanRight) && spanRight > 0 ? spanRight : 0.0;
            var u = IsFinite(spanUp) && spanUp > 0 ? spanUp : 0.0;
            var factor = NormalizeFactor(zoomFactor);

            var baseRight = Math.Max(r * BaseSpanFactor, MinBaseSpanFeet);
            var baseUp = Math.Max(u * BaseSpanFactor, MinBaseSpanFeet);

            var halfRight = Math.Max((baseRight * 0.5) / factor, MinHalfSpanFeet);
            var halfUp = Math.Max((baseUp * 0.5) / factor, MinHalfSpanFeet);
            return (halfRight, halfUp);
        }

        /// <summary>
        /// Computes two opposite model-space corners for <c>UIView.ZoomAndCenterRectangle</c> from
        /// target bounds projected onto an orthonormal view basis (Right, Up, ViewDirection).
        /// </summary>
        public static bool TryComputeCorners(
            double minR, double maxR, double minU, double maxU, double minD, double maxD,
            double rightX, double rightY, double rightZ,
            double upX, double upY, double upZ,
            double dirX, double dirY, double dirZ,
            double zoomFactor,
            out double c1X, out double c1Y, out double c1Z,
            out double c2X, out double c2Y, out double c2Z)
        {
            c1X = c1Y = c1Z = c2X = c2Y = c2Z = 0;
            if (!IsFinite(minR) || !IsFinite(maxR) || !IsFinite(minU) || !IsFinite(maxU) || !IsFinite(minD) || !IsFinite(maxD))
                return false;
            if (maxR < minR || maxU < minU || maxD < minD)
                return false;

            var rLen = Math.Sqrt(rightX * rightX + rightY * rightY + rightZ * rightZ);
            var uLen = Math.Sqrt(upX * upX + upY * upY + upZ * upZ);
            var dLen = Math.Sqrt(dirX * dirX + dirY * dirY + dirZ * dirZ);
            if (!IsFinite(rLen) || !IsFinite(uLen) || !IsFinite(dLen) || rLen < 1e-6 || uLen < 1e-6 || dLen < 1e-6)
                return false;

            var rx = rightX / rLen; var ry = rightY / rLen; var rz = rightZ / rLen;
            var ux = upX / uLen; var uy = upY / uLen; var uz = upZ / uLen;
            var dx = dirX / dLen; var dy = dirY / dLen; var dz = dirZ / dLen;

            // Require an orthonormal basis before reconstructing the model-space center from dot-product projections.
            if (Math.Abs(rx * ux + ry * uy + rz * uz) > 1e-3
                || Math.Abs(rx * dx + ry * dy + rz * dz) > 1e-3
                || Math.Abs(ux * dx + uy * dy + uz * dz) > 1e-3)
                return false;

            var cR = (minR + maxR) * 0.5;
            var cU = (minU + maxU) * 0.5;
            var cD = (minD + maxD) * 0.5;

            var centerX = cR * rx + cU * ux + cD * dx;
            var centerY = cR * ry + cU * uy + cD * dy;
            var centerZ = cR * rz + cU * uz + cD * dz;

            var (halfR, halfU) = PlanHalfExtents(maxR - minR, maxU - minU, zoomFactor);

            c1X = centerX - halfR * rx - halfU * ux;
            c1Y = centerY - halfR * ry - halfU * uy;
            c1Z = centerZ - halfR * rz - halfU * uz;

            c2X = centerX + halfR * rx + halfU * ux;
            c2Y = centerY + halfR * ry + halfU * uy;
            c2Z = centerZ + halfR * rz + halfU * uz;

            return IsFinite(c1X) && IsFinite(c1Y) && IsFinite(c1Z) && IsFinite(c2X) && IsFinite(c2Y) && IsFinite(c2Z);
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
