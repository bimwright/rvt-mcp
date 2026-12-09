using System.Collections.Generic;
using RvtMcp.Plugin.Handlers;
using Xunit;
using Box = RvtMcp.Plugin.Handlers.CaptureCropRules.Box2D;

namespace RvtMcp.Tests
{
    public class CaptureCropRulesTests
    {
        // A portrait crop like a tall building's floor plan, in the crop box's own XY (feet).
        private static readonly Box Crop = new Box(-9, 13, 74, 159);

        [Theory]
        [InlineData(-140, -30, 120, -25)]   // a section line well below the building
        [InlineData(-50, 20, -20, 40)]      // left
        [InlineData(80, 20, 90, 40)]        // right
        [InlineData(0, 170, 10, 180)]       // above
        public void A_mark_wholly_outside_the_crop_is_hidden(double minX, double minY, double maxX, double maxY)
        {
            Assert.True(CaptureCropRules.IsWhollyOutside(Crop, new Box(minX, minY, maxX, maxY)));
        }

        [Theory]
        [InlineData(10, 20, 20, 30)]        // inside
        [InlineData(-20, 50, 0, 60)]        // crosses the left edge
        [InlineData(-200, 100, 200, 101)]   // a section line across the building, heads far outside
        [InlineData(74, 20, 90, 40)]        // touches the right edge
        public void A_mark_touching_the_crop_stays(double minX, double minY, double maxX, double maxY)
        {
            Assert.False(CaptureCropRules.IsWhollyOutside(Crop, new Box(minX, minY, maxX, maxY)));
        }

        [Fact]
        public void A_gap_within_the_tolerance_counts_as_touching()
        {
            Assert.False(CaptureCropRules.IsWhollyOutside(Crop, new Box(74 + CaptureCropRules.ToleranceFeet / 2, 20, 90, 40)));
            Assert.True(CaptureCropRules.IsWhollyOutside(Crop, new Box(74 + CaptureCropRules.ToleranceFeet * 2, 20, 90, 40)));
        }

        [Fact]
        public void Marks_to_hide_keeps_order_and_skips_marks_in_view()
        {
            var marks = new List<(long, Box)>
            {
                (5, new Box(-140, -30, 120, -25)),
                (6, new Box(10, 20, 20, 30)),
                (7, new Box(80, 20, 90, 40)),
            };
            Assert.Equal(new long[] { 5, 7 }, CaptureCropRules.MarksToHide(Crop, marks));
        }

        [Fact]
        public void Around_takes_the_extent_of_points_and_normalises_reversed_corners()
        {
            var box = Box.Around(new[] { (3.0, -1.0), (-2.0, 4.0), (1.0, 1.0) });
            Assert.Equal((-2.0, -1.0, 3.0, 4.0), (box.MinX, box.MinY, box.MaxX, box.MaxY));
            var reversed = new Box(5, 6, 1, 2);
            Assert.Equal((1.0, 2.0, 5.0, 6.0), (reversed.MinX, reversed.MinY, reversed.MaxX, reversed.MaxY));
        }
    }
}
