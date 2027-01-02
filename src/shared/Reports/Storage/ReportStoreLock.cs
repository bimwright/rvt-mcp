using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RvtMcp.Plugin.Reports.Storage
{
    /// <summary>
    /// Cross-process lock synchronizing report JSON writes, media commits, deletions, and retention
    /// sweeps for a given <c>dataRoot</c> (BW-REPORT-002 P1-01).
    /// </summary>
    public sealed class ReportStoreLock : IDisposable
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

        private readonly Mutex _mutex;
        private bool _disposed;

        private ReportStoreLock(Mutex mutex)
        {
            _mutex = mutex;
        }

        internal static string MutexNameForDataRoot(string dataRoot)
        {
            var resolved = string.IsNullOrWhiteSpace(dataRoot)
                ? ReportMediaStore.DefaultDataRoot
                : dataRoot;
            string canonical;
            try
            {
                canonical = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(resolved));
            }
            catch
            {
                canonical = resolved;
            }

            canonical = canonical.TrimEnd('\\', '/').ToLowerInvariant();
            var sha16 = ReportMediaStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(canonical)).Substring(0, 16);
            var prefix = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? @"Local\" : string.Empty;
            return prefix + "Bimwright.RvtMcp.Reports." + sha16;
        }

        public static ReportStoreLock Acquire(string dataRoot, TimeSpan? timeout = null)
        {
            if (TryAcquire(dataRoot, timeout ?? DefaultTimeout, out var storeLock))
                return storeLock;
            throw new IOException("Timed out waiting for report store lock.");
        }

        public static bool TryAcquire(string dataRoot, TimeSpan timeout, out ReportStoreLock storeLock)
        {
            storeLock = null;
            var effectiveTimeout = timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout;
            var mutex = new Mutex(initiallyOwned: false, name: MutexNameForDataRoot(dataRoot));
            var acquired = false;
            try
            {
                try
                {
                    acquired = mutex.WaitOne(effectiveTimeout);
                }
                catch (AbandonedMutexException)
                {
                    // Previous owning process exited while holding the lock; this thread now owns it.
                    acquired = true;
                }

                if (!acquired)
                {
                    mutex.Dispose();
                    return false;
                }

                storeLock = new ReportStoreLock(mutex);
                return true;
            }
            catch
            {
                if (acquired)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
                mutex.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
        }
    }
}
