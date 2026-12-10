using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests;

// Live Revit 2027 (2026-12-10): project_point_onto_face used face 0 when faceIndex was omitted, an arbitrary face,
// so a point beside a duct was not projected. Omitting faceIndex now picks the nearest face.
public class NearestFaceTests
{
    [Fact]
    public void Picks_the_face_with_the_smallest_distance_and_skips_faces_that_took_no_projection()
    {
        Assert.Equal(2, NearestFace.Index(new double?[] { null, 5.0, 0.5, 3.0 }));
    }

    [Fact]
    public void A_tie_keeps_the_lower_face_index()
    {
        Assert.Equal(1, NearestFace.Index(new double?[] { 4.0, 1.0, 1.0 }));
    }

    [Fact]
    public void No_projection_on_any_face_returns_minus_one()
    {
        Assert.Equal(-1, NearestFace.Index(new double?[] { null, null }));
        Assert.Equal(-1, NearestFace.Index(new double?[0]));
    }
}
