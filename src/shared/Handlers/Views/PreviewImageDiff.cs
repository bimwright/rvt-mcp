using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Compares two exports of the same frame. Pixels are 32-bit BGRA, row by row without padding. The result is a
    /// faded grey copy of the image with the old place in orange and the new place in blue.
    /// </summary>
    public static class PreviewImageDiff
    {
        /// <summary>Largest channel difference still taken as rendering noise.</summary>
        public const int Tolerance = 24;

        public sealed class Result
        {
            public byte[] Pixels;
            public int ChangedPixels;
        }

        public static Result Compare(byte[] before, byte[] after, int width)
        {
            if (before.Length != after.Length || width <= 0 || before.Length % (4 * width) != 0)
                throw new ArgumentException("Both images must have the same size and 4 bytes per pixel.");
            var background = BackgroundNearChanges(before, after, width);
            var pixels = new byte[after.Length];
            var changed = 0;
            for (var i = 0; i < after.Length; i += 4)
            {
                if (!IsChanged(before, after, i))
                {
                    var faded = (byte)(255 - (255 - Light(after, i)) / 3);
                    Set(pixels, i, faded, faded, faded);
                    continue;
                }
                changed++;
                // The element stands out from what is behind it, so the image further from the background shows it.
                if (Distance(before, i, background) > Distance(after, i, background)) Set(pixels, i, 0, 110, 230);
                else Set(pixels, i, 200, 90, 0);
            }
            return new Result { Pixels = pixels, ChangedPixels = changed };
        }

        /// <summary>The most common unchanged colour in and just around the changed area; white when there is none.</summary>
        private static byte[] BackgroundNearChanges(byte[] before, byte[] after, int width)
        {
            int height = before.Length / 4 / width, left = width, right = -1, top = height, bottom = -1;
            for (var i = 0; i < before.Length; i += 4)
            {
                if (!IsChanged(before, after, i)) continue;
                int x = i / 4 % width, y = i / 4 / width;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
            int marginX = (right - left) / 4 + 2, marginY = (bottom - top) / 4 + 2;
            var counts = new Dictionary<int, int>();
            for (var y = Math.Max(0, top - marginY); y <= Math.Min(height - 1, bottom + marginY); y++)
            for (var x = Math.Max(0, left - marginX); x <= Math.Min(width - 1, right + marginX); x++)
            {
                var i = (y * width + x) * 4;
                if (IsChanged(before, after, i)) continue;
                var colour = after[i] | after[i + 1] << 8 | after[i + 2] << 16;
                counts.TryGetValue(colour, out var count);
                counts[colour] = count + 1;
            }
            if (counts.Count == 0) return new byte[] { 255, 255, 255 };
            var most = counts.OrderByDescending(c => c.Value).First().Key;
            return new[] { (byte)most, (byte)(most >> 8), (byte)(most >> 16) };
        }

        private static bool IsChanged(byte[] before, byte[] after, int i) =>
            Math.Max(Math.Abs(before[i] - after[i]),
                Math.Max(Math.Abs(before[i + 1] - after[i + 1]), Math.Abs(before[i + 2] - after[i + 2]))) > Tolerance;

        private static int Distance(byte[] p, int i, byte[] colour) =>
            Math.Abs(p[i] - colour[0]) + Math.Abs(p[i + 1] - colour[1]) + Math.Abs(p[i + 2] - colour[2]);

        private static int Light(byte[] p, int i) => (p[i] * 29 + p[i + 1] * 150 + p[i + 2] * 77) >> 8;

        private static void Set(byte[] p, int i, byte blue, byte green, byte red)
        {
            p[i] = blue; p[i + 1] = green; p[i + 2] = red; p[i + 3] = 255;
        }
    }
}
