using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>
    /// Cache key for <see cref="ReportBitmapCache"/>: <c>(path, lastWriteUtcTicks, fileLength, maxEdgePx)</c>.
    /// </summary>
    internal readonly struct ReportBitmapCacheKey : IEquatable<ReportBitmapCacheKey>
    {
        public ReportBitmapCacheKey(string path, long lastWriteUtcTicks, long fileLength, int maxEdgePx)
        {
            Path = path ?? "";
            LastWriteUtcTicks = lastWriteUtcTicks;
            FileLength = fileLength;
            MaxEdgePx = maxEdgePx;
        }

        public string Path { get; }
        public long LastWriteUtcTicks { get; }
        public long FileLength { get; }
        public int MaxEdgePx { get; }

        public bool Equals(ReportBitmapCacheKey other) =>
            LastWriteUtcTicks == other.LastWriteUtcTicks
            && FileLength == other.FileLength
            && MaxEdgePx == other.MaxEdgePx
            && string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object obj) => obj is ReportBitmapCacheKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(Path ?? "");
                hash = (hash * 397) ^ LastWriteUtcTicks.GetHashCode();
                hash = (hash * 397) ^ FileLength.GetHashCode();
                hash = (hash * 397) ^ MaxEdgePx;
                return hash;
            }
        }
    }

    /// <summary>
    /// Dual-bounded LRU cache for frozen report thumbnail <see cref="BitmapSource"/> instances (BW-REPORT-002 RV-PRF-02).
    /// Keyed by <c>(path, lastWriteUtcTicks, fileLength, maxEdgePx)</c>, capped at <see cref="MaxEntries"/> (32)
    /// AND <see cref="MaxDecodedBytes"/> (12 MiB), and cleared immediately when the window hides.
    /// </summary>
    internal sealed class ReportBitmapCache
    {
        public const int MaxEntries = 32;
        public const long MaxDecodedBytes = 12L * 1024 * 1024;

        private readonly object _gate = new object();
        private readonly Dictionary<ReportBitmapCacheKey, LinkedListNode<CacheEntry>> _map =
            new Dictionary<ReportBitmapCacheKey, LinkedListNode<CacheEntry>>();
        private readonly LinkedList<CacheEntry> _lru = new LinkedList<CacheEntry>();
        private long _decodedBytes;
        private long _clearEpoch;

        public int EntryCount
        {
            get { lock (_gate) return _map.Count; }
        }

        public long DecodedBytes
        {
            get { lock (_gate) return _decodedBytes; }
        }

        /// <summary>Monotonically incremented inside <see cref="Clear"/> so stale worker decodes cannot repopulate after hide.</summary>
        public long ClearEpoch
        {
            get { lock (_gate) return _clearEpoch; }
        }

        public static long EstimateBytes(BitmapSource bitmap)
        {
            if (bitmap == null) return 0L;
            var bytesPerPixel = Math.Max(4L, (bitmap.Format.BitsPerPixel + 7) / 8);
            return Math.Max(0L, (long)bitmap.PixelWidth * bitmap.PixelHeight * bytesPerPixel);
        }

        public bool TryGet(string path, long lastWriteUtcTicks, long fileLength, int maxEdgePx, out BitmapSource bitmap)
        {
            bitmap = null;
            if (string.IsNullOrWhiteSpace(path)) return false;
            var key = new ReportBitmapCacheKey(path, lastWriteUtcTicks, fileLength, maxEdgePx);
            lock (_gate)
            {
                if (!_map.TryGetValue(key, out var node)) return false;
                _lru.Remove(node);
                _lru.AddFirst(node);
                bitmap = node.Value.Bitmap;
                return true;
            }
        }

        public void Put(string path, long lastWriteUtcTicks, long fileLength, int maxEdgePx, BitmapSource bitmap)
        {
            if (string.IsNullOrWhiteSpace(path) || bitmap == null) return;
            var bytes = EstimateBytes(bitmap);
            if (bytes <= 0 || bytes > MaxDecodedBytes) return;

            var key = new ReportBitmapCacheKey(path, lastWriteUtcTicks, fileLength, maxEdgePx);
            lock (_gate)
            {
                PutLocked(key, bitmap, bytes);
            }
        }

        /// <summary>
        /// Inserts <paramref name="bitmap"/> only if <see cref="ClearEpoch"/> still equals <paramref name="expectedEpoch"/>,
        /// preventing background decodes started before window hide from repopulating a cleared cache.
        /// </summary>
        public void PutIfEpoch(long expectedEpoch, ReportBitmapCacheKey key, BitmapSource bitmap)
        {
            if (string.IsNullOrWhiteSpace(key.Path) || bitmap == null) return;
            var bytes = EstimateBytes(bitmap);
            if (bytes <= 0 || bytes > MaxDecodedBytes) return;

            lock (_gate)
            {
                if (_clearEpoch != expectedEpoch) return;
                PutLocked(key, bitmap, bytes);
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _clearEpoch++;
                _map.Clear();
                _lru.Clear();
                _decodedBytes = 0;
            }
        }

        private void PutLocked(ReportBitmapCacheKey key, BitmapSource bitmap, long bytes)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _decodedBytes -= existing.Value.Bytes;
                existing.Value = new CacheEntry(key, bitmap, bytes);
                _decodedBytes += bytes;
                _lru.Remove(existing);
                _lru.AddFirst(existing);
            }
            else
            {
                var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, bitmap, bytes));
                _lru.AddFirst(node);
                _map[key] = node;
                _decodedBytes += bytes;
            }

            while (_map.Count > MaxEntries || _decodedBytes > MaxDecodedBytes)
            {
                var oldest = _lru.Last;
                if (oldest == null) break;
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
                _decodedBytes -= oldest.Value.Bytes;
            }
            if (_decodedBytes < 0) _decodedBytes = 0;
        }

        private struct CacheEntry
        {
            public CacheEntry(ReportBitmapCacheKey key, BitmapSource bitmap, long bytes)
            {
                Key = key;
                Bitmap = bitmap;
                Bytes = bytes;
            }

            public ReportBitmapCacheKey Key;
            public BitmapSource Bitmap;
            public long Bytes;
        }
    }
}
