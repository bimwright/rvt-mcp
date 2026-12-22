using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    public class BasePointMoveCheckTests
    {
        [Fact]
        public void Move_over_16_km_warns_about_the_revit_confirmation()
        {
            // The live case: east/west 417 km back to 1 m.
            var warning = BasePointMoveCheck.FarMoveWarning(417000000, 0, 1000, 0);
            Assert.StartsWith("This moves the point 417 km.", warning);
            Assert.Contains("Project Base Point Moved Too Far", warning);
        }

        [Theory]
        [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
        public void Warning_writes_the_distance_with_a_dot_in_every_culture(string culture)
        {
            var warning = Cultures.Run(culture, () => BasePointMoveCheck.FarMoveWarning(17500000, 0, 0, 0));
            Assert.StartsWith("This moves the point 17.5 km.", warning);
        }

        [Fact]
        public void Diagonal_move_counts_the_planar_distance()
        {
            // 12 km east and 12 km north is about 17 km.
            Assert.NotNull(BasePointMoveCheck.FarMoveWarning(0, 0, 12000000, 12000000));
        }

        [Theory]
        [InlineData(16000000)]
        [InlineData(5000)]
        [InlineData(0)]
        public void Move_up_to_16_km_has_no_warning(double eastWestMm)
        {
            Assert.Null(BasePointMoveCheck.FarMoveWarning(0, 0, eastWestMm, 0));
        }
    }
}
