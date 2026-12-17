using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>The image files of a preview: reads the two exports, writes their diff and describes all three for the response.</summary>
    internal static class PreviewImages
    {
        /// <summary>The diff is null, and changedPixels too, when the two exports differ in size.</summary>
        internal static object Compare(string beforePath, string afterPath, out int? changedPixels)
        {
            var before = Read(beforePath, out var width, out var height);
            var after = Read(afterPath, out var afterWidth, out var afterHeight);
            string diffPath = null;
            changedPixels = null;
            if (width == afterWidth && height == afterHeight)
            {
                var diff = PreviewImageDiff.Compare(before, after, width);
                changedPixels = diff.ChangedPixels;
                diffPath = CaptureOutputPath.NormalizeOrDefault(null, "png");
                Write(diffPath, diff.Pixels, width, height);
            }
            CaptureOutputPath.PruneGenerated(PathAllowlist.CapturesDirectory, afterPath, DateTime.UtcNow);
            return new { before = Describe(beforePath), after = Describe(afterPath), diff = diffPath == null ? null : Describe(diffPath) };
        }

        private static object Describe(string path) => new { saved_path = path, sha256 = Sha256(path) };

        private static byte[] Read(string path, out int width, out int height)
        {
            using (var source = new Bitmap(path))
            using (var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.White);
                    graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
                }
                width = bitmap.Width;
                height = bitmap.Height;
                var pixels = new byte[width * height * 4];
                var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
                finally { bitmap.UnlockBits(data); }
                return pixels;
            }
        }

        private static void Write(string path, byte[] pixels, int width, int height)
        {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
                finally { bitmap.UnlockBits(data); }
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private static string Sha256(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hasher = SHA256.Create())
                return BitConverter.ToString(hasher.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
