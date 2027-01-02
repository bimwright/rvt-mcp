using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Revit
{
    /// <summary>
    /// Plugin-only JPEG thumbnail generator for report attachments (BW-REPORT-002 RV-SEC-02, D3).
    /// Always decodes from MemoryStream (never new Bitmap(path)), flattens alpha onto white,
    /// caps longest edge at 320 px (no upscaling), and guarantees &lt;= 32 KiB output by stepping
    /// quality (75 -> 60 -> 45) and downscaling to 240 px if needed.
    /// </summary>
    internal static class ReportThumbnailEncoder
    {
        private static readonly long[] QualitySteps = { 75L, 60L, 45L };
        private static readonly ImageCodecInfo JpegCodec = FindJpegCodec();

        internal static ThumbnailEncoded Encode(byte[] sourceBytes)
        {
            if (sourceBytes == null || sourceBytes.Length == 0)
                throw new ArgumentException("Source image bytes are required.", nameof(sourceBytes));
            if (JpegCodec == null)
                throw new InvalidOperationException("JPEG image codec is unavailable.");

            using (var input = new MemoryStream(sourceBytes, writable: false))
            using (var source = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true))
            {
                if (source.Width <= 0 || source.Height <= 0
                    || source.Width > ReportAttachmentLimits.MaxEdgePixels
                    || source.Height > ReportAttachmentLimits.MaxEdgePixels
                    || (long)source.Width * source.Height > ReportAttachmentLimits.MaxTotalPixels)
                    throw new InvalidOperationException("Source image has invalid or oversized dimensions.");

                ComputeScaledSize(source.Width, source.Height, ReportAttachmentLimits.MaxThumbEdgePixels, out var targetW, out var targetH);

                for (var i = 0; i < QualitySteps.Length; i++)
                {
                    var encoded = RenderJpeg(source, targetW, targetH, QualitySteps[i]);
                    if (encoded.Length <= ReportAttachmentLimits.MaxThumbBytes)
                        return Wrap(encoded, targetW, targetH);
                }

                // Fallback: downscale to 240 px longest edge at quality 45, then 30 if needed.
                ComputeScaledSize(source.Width, source.Height, 240, out var smallW, out var smallH);
                var small45 = RenderJpeg(source, smallW, smallH, 45L);
                if (small45.Length <= ReportAttachmentLimits.MaxThumbBytes)
                    return Wrap(small45, smallW, smallH);

                var small30 = RenderJpeg(source, smallW, smallH, 30L);
                if (small30.Length <= ReportAttachmentLimits.MaxThumbBytes)
                    return Wrap(small30, smallW, smallH);

                // Final fallback for extreme high-entropy noise images: 160 px at quality 30.
                ComputeScaledSize(source.Width, source.Height, 160, out var tinyW, out var tinyH);
                var tiny30 = RenderJpeg(source, tinyW, tinyH, 30L);
                if (tiny30.Length <= ReportAttachmentLimits.MaxThumbBytes)
                    return Wrap(tiny30, tinyW, tinyH);

                throw new InvalidOperationException($"Thumbnail could not be compressed within {ReportAttachmentLimits.MaxThumbBytes} bytes.");
            }
        }

        private static void ComputeScaledSize(int width, int height, int maxEdge, out int targetW, out int targetH)
        {
            var longest = Math.Max(width, height);
            if (longest <= maxEdge)
            {
                targetW = width;
                targetH = height;
                return;
            }

            if (width >= height)
            {
                targetW = maxEdge;
                targetH = Math.Max(1, (int)Math.Round(height * (double)maxEdge / width));
            }
            else
            {
                targetH = maxEdge;
                targetW = Math.Max(1, (int)Math.Round(width * (double)maxEdge / height));
            }
        }

        private static byte[] RenderJpeg(Image source, int width, int height, long quality)
        {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                using (var attributes = new ImageAttributes())
                {
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.Clear(Color.White);
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.SmoothingMode = SmoothingMode.HighQuality;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.DrawImage(
                        source,
                        new Rectangle(0, 0, width, height),
                        0,
                        0,
                        source.Width,
                        source.Height,
                        GraphicsUnit.Pixel,
                        attributes);
                }

                using (var output = new MemoryStream())
                using (var qualityParam = new EncoderParameter(Encoder.Quality, quality))
                using (var parameters = new EncoderParameters(1))
                {
                    parameters.Param[0] = qualityParam;
                    bitmap.Save(output, JpegCodec, parameters);
                    return output.ToArray();
                }
            }
        }

        private static ThumbnailEncoded Wrap(byte[] bytes, int width, int height)
        {
            string sha256;
            using (var sha = SHA256.Create())
                sha256 = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            return new ThumbnailEncoded
            {
                Bytes = bytes,
                Sha256 = sha256,
                Width = width,
                Height = height
            };
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            var codecs = ImageCodecInfo.GetImageEncoders();
            for (var i = 0; i < codecs.Length; i++)
            {
                if (codecs[i].FormatID == ImageFormat.Jpeg.Guid)
                    return codecs[i];
            }
            return null;
        }
    }
}
