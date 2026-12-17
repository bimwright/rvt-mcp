using System;
using System.Linq;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests;

public class PreviewImageDiffTests
{
    private static byte[] Grey(params byte[] values) => values.SelectMany(v => new byte[] { v, v, v, 255 }).ToArray();
    private static byte[] Pixel(byte[] image, int index) => image.Skip(index * 4).Take(4).ToArray();

    [Fact]
    public void The_old_place_is_orange_the_new_place_blue_and_the_rest_faded()
    {
        // pixel 0: same line, 1: the line left, 2: the line arrived, 3-4: same paper
        var result = PreviewImageDiff.Compare(Grey(0, 0, 255, 255, 255), Grey(0, 255, 0, 255, 255), 5);
        Assert.Equal(2, result.ChangedPixels);
        Assert.Equal(new byte[] { 170, 170, 170, 255 }, Pixel(result.Pixels, 0));
        Assert.Equal(new byte[] { 0, 110, 230, 255 }, Pixel(result.Pixels, 1));
        Assert.Equal(new byte[] { 200, 90, 0, 255 }, Pixel(result.Pixels, 2));
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, Pixel(result.Pixels, 3));
    }

    [Fact]
    public void An_element_lighter_than_the_floor_keeps_the_same_colours()
    {
        // A white table on a grey floor: pixel 1 is the old place, pixel 3 the new one.
        var result = PreviewImageDiff.Compare(Grey(200, 255, 200, 200, 200), Grey(200, 200, 200, 255, 200), 5);
        Assert.Equal(new byte[] { 0, 110, 230, 255 }, Pixel(result.Pixels, 1));
        Assert.Equal(new byte[] { 200, 90, 0, 255 }, Pixel(result.Pixels, 3));
    }

    [Fact]
    public void The_background_is_taken_near_the_change_not_from_the_whole_image()
    {
        // Mostly white paper with one grey room at the end, where a white table moves from pixel 21 to 23.
        var paper = Enumerable.Repeat((byte)255, 20).ToArray();
        var before = Grey(paper.Concat(new byte[] { 200, 255, 200, 200, 200 }).ToArray());
        var after = Grey(paper.Concat(new byte[] { 200, 200, 200, 255, 200 }).ToArray());
        var result = PreviewImageDiff.Compare(before, after, 25);
        Assert.Equal(new byte[] { 0, 110, 230, 255 }, Pixel(result.Pixels, 21));
        Assert.Equal(new byte[] { 200, 90, 0, 255 }, Pixel(result.Pixels, 23));
    }

    [Fact]
    public void Rendering_noise_is_not_a_change()
    {
        Assert.Equal(0, PreviewImageDiff.Compare(Grey(100), Grey(100 + PreviewImageDiff.Tolerance), 1).ChangedPixels);
        Assert.Equal(1, PreviewImageDiff.Compare(Grey(100), Grey(101 + PreviewImageDiff.Tolerance), 1).ChangedPixels);
    }

    [Fact]
    public void Images_of_different_size_are_refused() =>
        Assert.Throws<ArgumentException>(() => PreviewImageDiff.Compare(Grey(0), Grey(0, 0), 1));
}
