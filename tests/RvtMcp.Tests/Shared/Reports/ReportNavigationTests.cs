using System;
using System.Collections.Generic;
using System.Linq;
using RvtMcp.Plugin.Reports.Navigation;
using Xunit;

namespace RvtMcp.Tests.Reports
{
    public class ReportNavigationTests
    {
        private static ViewCandidate Plan(long id, int inside, double area = double.PositiveInfinity) =>
            new ViewCandidate(id, ViewCandidateKind.Plan, inside, area);

        [Fact]
        public void Order_puts_plans_first_then_the_default_3D_then_sections()
        {
            var ordered = ViewSearch.Order(new[]
            {
                new ViewCandidate(1, ViewCandidateKind.SectionOrElevation, 5, 10),
                new ViewCandidate(2, ViewCandidateKind.Default3D, 5, double.PositiveInfinity),
                Plan(3, 1),
            });
            Assert.Equal(new long[] { 3, 2, 1 }, ordered.Select(c => c.Id));
        }

        [Fact]
        public void Within_a_kind_more_elements_come_first_then_the_smaller_crop_and_uncropped_last()
        {
            var ordered = ViewSearch.Order(new[] { Plan(1, 1), Plan(2, 2, 500), Plan(3, 2, 100), Plan(4, 1, 50) });
            Assert.Equal(new long[] { 3, 2, 4, 1 }, ordered.Select(c => c.Id));
        }

        [Fact]
        public void Order_drops_views_without_elements_inside_and_nulls()
        {
            var ordered = ViewSearch.Order(new[] { Plan(1, 0), null, Plan(2, 1) });
            Assert.Equal(new long[] { 2 }, ordered.Select(c => c.Id));
            Assert.Empty(ViewSearch.Order(null));
        }

        [Fact]
        public void FindFirst_returns_the_first_view_that_shows_an_element()
        {
            var ordered = ViewSearch.Order(new[] { Plan(1, 3), Plan(2, 2), Plan(3, 1) });
            var checkedIds = new List<long>();
            var hit = ViewSearch.FindFirst(ordered, c => { checkedIds.Add(c.Id); return c.Id == 2; }, () => TimeSpan.Zero, ViewSearch.Budget);
            Assert.Equal(2, hit.Id);
            Assert.Equal(new long[] { 1, 2 }, checkedIds);
        }

        [Fact]
        public void Past_the_budget_only_the_default_3D_is_still_checked()
        {
            var ordered = ViewSearch.Order(new[]
            {
                Plan(1, 3), Plan(2, 2),
                new ViewCandidate(3, ViewCandidateKind.Default3D, 1, double.PositiveInfinity),
                new ViewCandidate(4, ViewCandidateKind.Default3D, 1, double.PositiveInfinity),
                new ViewCandidate(5, ViewCandidateKind.SectionOrElevation, 1, 10),
            });
            var elapsed = TimeSpan.Zero;
            var checkedIds = new List<long>();
            var hit = ViewSearch.FindFirst(ordered, c =>
            {
                checkedIds.Add(c.Id);
                elapsed += TimeSpan.FromSeconds(3); // every check is slow
                return false;
            }, () => elapsed, ViewSearch.Budget);
            Assert.Null(hit);
            Assert.Equal(new long[] { 1, 3 }, checkedIds);
        }

        [Fact]
        public void One_view_is_checked_even_when_the_budget_is_already_spent()
        {
            var checkedIds = new List<long>();
            var hit = ViewSearch.FindFirst(new[] { Plan(1, 1), Plan(2, 1) }, c => { checkedIds.Add(c.Id); return true; },
                () => TimeSpan.FromMinutes(1), ViewSearch.Budget);
            Assert.Equal(1, hit.Id);
            Assert.Equal(new long[] { 1 }, checkedIds);
        }

        [Fact]
        public void Sections_are_checked_while_time_remains()
        {
            var ordered = ViewSearch.Order(new[] { Plan(1, 1), new ViewCandidate(2, ViewCandidateKind.SectionOrElevation, 1, 10) });
            var hit = ViewSearch.FindFirst(ordered, c => c.Id == 2, () => TimeSpan.FromMilliseconds(100), ViewSearch.Budget);
            Assert.Equal(2, hit.Id);
        }

        [Fact]
        public void Latest_request_slot_keeps_only_the_newest_click()
        {
            var slot = new LatestRequestSlot<string>();
            Assert.Null(slot.Take());
            slot.Put("first");
            slot.Put("second");
            Assert.Equal("second", slot.Take());
            Assert.Null(slot.Take());
        }

        [Theory]
        [InlineData(false, false, true, false, ReportElementCategoryKind.Internal, true)]  // Model Group
        [InlineData(false, false, true, false, ReportElementCategoryKind.Other, true)]     // Group with null category
        [InlineData(false, false, false, true, ReportElementCategoryKind.Internal, true)]  // AssemblyInstance
        [InlineData(false, false, false, false, ReportElementCategoryKind.Model, true)]
        [InlineData(false, false, false, false, ReportElementCategoryKind.Annotation, true)]
        [InlineData(false, false, false, false, ReportElementCategoryKind.AnalyticalModel, true)]
        [InlineData(true, false, false, false, ReportElementCategoryKind.Model, false)]    // ElementType
        [InlineData(true, false, false, false, ReportElementCategoryKind.Internal, false)] // GroupType / AssemblyType
        [InlineData(false, true, false, false, ReportElementCategoryKind.Internal, false)] // View
        [InlineData(false, false, false, false, ReportElementCategoryKind.Internal, false)] // Material / Phase / ProjectInfo
        [InlineData(false, false, false, false, ReportElementCategoryKind.Other, false)]
        public void CanDisplay_accepts_groups_assemblies_and_analytical_models_while_rejecting_non_graphic_internals(
            bool isType, bool isView, bool isGroup, bool isAssembly, ReportElementCategoryKind categoryKind, bool expected)
        {
            Assert.Equal(expected, ReportElementGraphics.CanDisplay(isType, isView, isGroup, isAssembly, categoryKind));
        }

        [Theory]
        [InlineData(true, false, true)]   // FamilySymbol, WallType, GroupType, etc.
        [InlineData(true, true, false)]   // ViewFamilyType never expands to arbitrary views
        [InlineData(false, false, false)] // Regular instance
        public void CanExpandType_expands_element_types_except_view_family_types(bool isType, bool isViewFamilyType, bool expected)
        {
            Assert.Equal(expected, ReportElementGraphics.CanExpandType(isType, isViewFamilyType));
        }

        [Theory]
        [InlineData(0, true, true)]
        [InlineData(0, false, false)]
        [InlineData(1, true, false)]
        [InlineData(2, false, false)]
        public void ShouldSearchClosedViewsWithoutProbes_only_falls_back_for_non_view_specific_targets(
            int probeCount, bool hasNonViewSpecificGraphic, bool expected)
        {
            Assert.Equal(expected, ReportElementGraphics.ShouldSearchClosedViewsWithoutProbes(probeCount, hasNonViewSpecificGraphic));
        }

        [Theory]
        [InlineData(double.NaN, 1.0)]
        [InlineData(double.PositiveInfinity, 1.0)]
        [InlineData(0.0, 1.0)]
        [InlineData(-1.5, 1.0)]
        [InlineData(0.1, ReportLinkZoom.MinZoomFactor)]
        [InlineData(10.0, ReportLinkZoom.MaxZoomFactor)]
        [InlineData(0.75, 0.75)]
        [InlineData(1.4, 1.4)]
        public void ReportLinkZoom_normalizes_and_clamps_zoom_factor(double input, double expected)
        {
            Assert.Equal(expected, ReportLinkZoom.NormalizeFactor(input), 6);
        }

        [Fact]
        public void ReportLinkZoom_plan_is_idempotent_monotonic_and_keeps_selection_inside_frame_at_200_percent()
        {
            // Repeated calls at 75% always return identical half-extents (never compound across clicks).
            var first = ReportLinkZoom.PlanHalfExtents(5.0, 0.0, 0.75);
            var second = ReportLinkZoom.PlanHalfExtents(5.0, 0.0, 0.75);
            Assert.Equal(first, second);

            // Monotonicity across all five UI steps: 50% wider > 75% > 100% > 140% > 200% tighter.
            var steps = new[] { 0.50, 0.75, 1.00, 1.40, 2.00 };
            var widths = steps.Select(f => ReportLinkZoom.PlanHalfExtents(10.0, 6.0, f).HalfRight * 2.0).ToList();
            for (var i = 0; i < widths.Count - 1; i++)
                Assert.True(widths[i] > widths[i + 1], $"Expected width[{i}] ({widths[i]}) > width[{i + 1}] ({widths[i + 1]})");

            // Horizontal 5 ft line has non-zero vertical span (MinBaseSpanFeet) and stays unclipped even at 200%.
            var tight = ReportLinkZoom.PlanHalfExtents(5.0, 0.0, 2.0);
            Assert.True(tight.HalfRight * 2.0 >= 5.0);
            Assert.True(tight.HalfUp >= ReportLinkZoom.MinHalfSpanFeet);
        }

        [Fact]
        public void ReportLinkZoom_computes_exact_corners_for_plan_section_and_rotated_views()
        {
            // Rotated plan (37 degrees around Z): orthonormal Right, Up, ViewDir.
            var rad = 37.0 * Math.PI / 180.0;
            var rx = Math.Cos(rad); var ry = Math.Sin(rad);
            var ux = -Math.Sin(rad); var uy = Math.Cos(rad);
            var ok = ReportLinkZoom.TryComputeCorners(
                10, 20, -4, 6, 3, 3,
                rx, ry, 0,
                ux, uy, 0,
                0, 0, 1,
                0.75,
                out var c1X, out var c1Y, out var c1Z,
                out var c2X, out var c2Y, out var c2Z);
            Assert.True(ok);

            var midX = (c1X + c2X) * 0.5;
            var midY = (c1Y + c2Y) * 0.5;
            var midZ = (c1Z + c2Z) * 0.5;
            Assert.Equal(15.0, midX * rx + midY * ry, 6);
            Assert.Equal(1.0, midX * ux + midY * uy, 6);
            Assert.Equal(3.0, midZ, 6);

            var (expectedHalfR, expectedHalfU) = ReportLinkZoom.PlanHalfExtents(10.0, 10.0, 0.75);
            var actualWidth = (c2X - c1X) * rx + (c2Y - c1Y) * ry;
            var actualHeight = (c2X - c1X) * ux + (c2Y - c1Y) * uy;
            Assert.Equal(expectedHalfR * 2.0, actualWidth, 6);
            Assert.Equal(expectedHalfU * 2.0, actualHeight, 6);
        }

        [Fact]
        public void ReportLinkZoom_rejects_invalid_bounds_and_non_orthogonal_axes()
        {
            Assert.False(ReportLinkZoom.TryComputeCorners(
                10, 5, 0, 1, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1.0,
                out _, out _, out _, out _, out _, out _));
            Assert.False(ReportLinkZoom.TryComputeCorners(
                double.NaN, 1, 0, 1, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1.0,
                out _, out _, out _, out _, out _, out _));
            // Non-orthogonal Right and Up
            Assert.False(ReportLinkZoom.TryComputeCorners(
                0, 1, 0, 1, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1, 1.0,
                out _, out _, out _, out _, out _, out _));
        }
    }
}
