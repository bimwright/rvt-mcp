using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>Result of a background decode including the worker-observed file stamp for LRU keying.</summary>
    internal readonly struct DecodedImageResult
    {
        public DecodedImageResult(BitmapSource bitmap, long lastWriteUtcTicks, long fileLength, bool hasFileStamp)
        {
            Bitmap = bitmap;
            LastWriteUtcTicks = lastWriteUtcTicks;
            FileLength = fileLength;
            HasFileStamp = hasFileStamp;
        }

        public BitmapSource Bitmap { get; }
        public long LastWriteUtcTicks { get; }
        public long FileLength { get; }
        public bool HasFileStamp { get; }
    }

    /// <summary>
    /// Background WPF image decoder for report thumbnails and Lightbox previews (BW-REPORT-002 RV-PRF-01).
    /// Never uses <see cref="BitmapImage.UriSource"/>, routes file reads through <see cref="IReportMediaRuntime.TryReadAttachmentBytes"/>
    /// (with a bounded non-locking fallback when no runtime is provided), closes OS handles before decoding,
    /// enforces longest-edge and total-pixel caps, and freezes bitmaps on the worker thread for safe zero-lock UI delivery.
    /// </summary>
    internal static class ReportImageDecoder
    {
        public const int ThumbnailMaxEdgePx = 280;
        public const int LightboxMaxEdgePx = 2048;
        public const long LightboxMaxDecodedPixels = 4_194_304L; // ~16 MiB raw BGRA32
        public const long MaxReadBytes = ReportAttachmentLimits.MaxBytesPerFile;

        private static readonly SemaphoreSlim DecodeGate = new SemaphoreSlim(2, 2);
        private static long _decodedCount;

        /// <summary>Total bitmaps decoded since process start (used by WPF performance checks).</summary>
        internal static long DecodedCount => Interlocked.Read(ref _decodedCount);

        internal static void ResetDecodedCountForTests() => Interlocked.Exchange(ref _decodedCount, 0);

        public static bool TryGetFileStamp(string path, out long lastWriteUtcTicks, out long fileLength)
        {
            lastWriteUtcTicks = 0;
            fileLength = 0;
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return false;
                lastWriteUtcTicks = info.LastWriteTimeUtc.Ticks;
                fileLength = info.Length;
                return fileLength > 0 && fileLength <= MaxReadBytes;
            }
            catch
            {
                return false;
            }
        }

        public static Task<DecodedImageResult> DecodeAsync(
            string path,
            int maxEdgePx,
            long maxTotalPixels,
            CancellationToken cancellationToken,
            IReportMediaRuntime mediaRuntime = null,
            string trustedRoot = null)
        {
            if (string.IsNullOrWhiteSpace(path) || cancellationToken.IsCancellationRequested)
                return Task.FromResult(default(DecodedImageResult));

            return Task.Run(
                () => DecodeCore(path, maxEdgePx, maxTotalPixels, cancellationToken, mediaRuntime, trustedRoot),
                cancellationToken);
        }

        /// <summary>
        /// Worker-thread thumbnail lookup + decode: checks file stamp once, returns a warm LRU hit without acquiring
        /// <see cref="DecodeGate"/> or reading the file, and on miss decodes and caches via <see cref="ReportBitmapCache.PutIfEpoch"/>.
        /// </summary>
        internal static BitmapSource DecodeOrGetCached(
            string path,
            int maxEdgePx,
            long maxTotalPixels,
            CancellationToken ct,
            ReportBitmapCache cache,
            long clearEpoch,
            IReportMediaRuntime mediaRuntime = null,
            string trustedRoot = null)
        {
            if (string.IsNullOrWhiteSpace(path) || ct.IsCancellationRequested)
                return null;

            var hasStamp = TryGetFileStamp(path, out var ticks, out var length);
            if (cache != null && hasStamp && cache.TryGet(path, ticks, length, maxEdgePx, out var cached))
                return cached;

            var result = DecodeCoreWithStamp(path, maxEdgePx, maxTotalPixels, ct, mediaRuntime, trustedRoot, hasStamp, ticks, length);
            if (result.Bitmap != null && cache != null && result.HasFileStamp && !ct.IsCancellationRequested)
            {
                cache.PutIfEpoch(
                    clearEpoch,
                    new ReportBitmapCacheKey(path, result.LastWriteUtcTicks, result.FileLength, maxEdgePx),
                    result.Bitmap);
            }
            return result.Bitmap;
        }

        internal static DecodedImageResult DecodeCore(
            string path,
            int maxEdgePx,
            long maxTotalPixels,
            CancellationToken ct,
            IReportMediaRuntime mediaRuntime = null,
            string trustedRoot = null)
        {
            if (string.IsNullOrWhiteSpace(path) || ct.IsCancellationRequested)
                return default;

            var hasStamp = TryGetFileStamp(path, out var ticks, out var length);
            return DecodeCoreWithStamp(path, maxEdgePx, maxTotalPixels, ct, mediaRuntime, trustedRoot, hasStamp, ticks, length);
        }

        internal static void ComputeDecodeTarget(
            int naturalWidth,
            int naturalHeight,
            int maxEdgePx,
            long maxTotalPixels,
            out int? decodePixelWidth,
            out int? decodePixelHeight)
        {
            decodePixelWidth = null;
            decodePixelHeight = null;
            if (naturalWidth <= 0 || naturalHeight <= 0) return;

            double scale = 1.0;
            var longest = Math.Max(naturalWidth, naturalHeight);
            if (maxEdgePx > 0 && longest > maxEdgePx)
                scale = Math.Min(scale, (double)maxEdgePx / longest);

            if (maxTotalPixels > 0)
            {
                var projectedPixels = (naturalWidth * scale) * (naturalHeight * scale);
                if (projectedPixels > maxTotalPixels)
                    scale = Math.Min(scale, Math.Sqrt((double)maxTotalPixels / ((double)naturalWidth * naturalHeight)));
            }

            if (scale >= 1.0) return;

            if (naturalWidth >= naturalHeight)
                decodePixelWidth = Math.Max(1, Math.Min(naturalWidth, (int)Math.Floor(naturalWidth * scale)));
            else
                decodePixelHeight = Math.Max(1, Math.Min(naturalHeight, (int)Math.Floor(naturalHeight * scale)));
        }

        private static DecodedImageResult DecodeCoreWithStamp(
            string path,
            int maxEdgePx,
            long maxTotalPixels,
            CancellationToken ct,
            IReportMediaRuntime mediaRuntime,
            string trustedRoot,
            bool hasStamp,
            long lastWriteUtcTicks,
            long fileLength)
        {
            if (ct.IsCancellationRequested) return default;

            var acquired = false;
            try
            {
                DecodeGate.Wait(ct);
                acquired = true;
                if (ct.IsCancellationRequested) return default;

                byte[] bytes;
                if (mediaRuntime != null)
                {
                    if (!mediaRuntime.TryReadAttachmentBytes(path, trustedRoot, MaxReadBytes, out bytes)
                        || bytes == null || bytes.Length == 0)
                        return default;
                }
                else
                {
                    if (!TryReadFileBounded(path, MaxReadBytes, ct, out bytes))
                        return default;
                }
                if (ct.IsCancellationRequested) return default;

                if (!ReportAttachmentLimits.TryInspectImageHeader(bytes, out _, out _, out var naturalW, out var naturalH, out _))
                    return default;

                ComputeDecodeTarget(naturalW, naturalH, maxEdgePx, maxTotalPixels, out var decodeW, out var decodeH);
                var bmp = DecodeFrozen(bytes, decodeW, decodeH);
                if (bmp == null) return default;

                // WIC aspect rounding can occasionally land 1 px past the total-pixel cap; tighten once if needed.
                if (maxTotalPixels > 0 && (long)bmp.PixelWidth * bmp.PixelHeight > maxTotalPixels)
                {
                    if (decodeW.HasValue && decodeW.Value > 1)
                        bmp = DecodeFrozen(bytes, decodeW.Value - 1, null);
                    else if (decodeH.HasValue && decodeH.Value > 1)
                        bmp = DecodeFrozen(bytes, null, decodeH.Value - 1);
                    if (bmp == null || (long)bmp.PixelWidth * bmp.PixelHeight > maxTotalPixels)
                        return default;
                }

                Interlocked.Increment(ref _decodedCount);
                return new DecodedImageResult(bmp, lastWriteUtcTicks, fileLength, hasStamp && fileLength == bytes.Length);
            }
            catch (OperationCanceledException)
            {
                return default;
            }
            catch
            {
                return default;
            }
            finally
            {
                if (acquired) DecodeGate.Release();
            }
        }

        private static BitmapSource DecodeFrozen(byte[] bytes, int? decodePixelWidth, int? decodePixelHeight)
        {
            using (var mem = new MemoryStream(bytes, writable: false))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (decodePixelWidth.HasValue) bmp.DecodePixelWidth = decodePixelWidth.Value;
                if (decodePixelHeight.HasValue) bmp.DecodePixelHeight = decodePixelHeight.Value;
                bmp.StreamSource = mem;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }

        private static bool TryReadFileBounded(string path, long maxBytes, CancellationToken ct, out byte[] bytes)
        {
            bytes = null;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.CanSeek && (stream.Length <= 0 || stream.Length > maxBytes))
                        return false;

                    using (var ms = new MemoryStream())
                    {
                        var buffer = new byte[16384];
                        long total = 0;
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (ct.IsCancellationRequested) return false;
                            total += read;
                            if (total > maxBytes) return false;
                            ms.Write(buffer, 0, read);
                        }
                        if (total <= 0) return false;
                        bytes = ms.ToArray();
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
