using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Storage;

namespace RvtMcp.Plugin.Reports.Revit
{
    /// <summary>
    /// The Reports view model's view of Revit: the shared report store and its folder watcher, the active
    /// document identity pushed by <see cref="ActiveDocumentTracker"/>, Revit's WPF dispatcher and the clipboard.
    /// </summary>
    internal sealed class RevitReportsRuntime : IReportsRuntime, IReportMediaRuntime, IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly ReportFolderWatcher _watcher;
        private volatile ActiveDocumentIdentity _active;
        private static readonly int OwnerPid = CapturePid();
        private ReportHostStatus _host = CaptureHost();
        private static int CapturePid() { using (var process = Process.GetCurrentProcess()) return process.Id; }

        public RevitReportsRuntime(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _watcher = new ReportFolderWatcher(log: App.DebugLog);
            _watcher.Changed += OnFolderChanged;
        }

        public event EventHandler ReportsChanged;
        public event EventHandler ActiveDocumentChanged;
        public event EventHandler HostStatusChanged;
        public ReportHostStatus HostStatus => _host;
        private static ReportHostStatus CaptureHost() => new ReportHostStatus(OwnerPid,
            App.Instance?.IsTransportRunning == true, App.Instance?.Transport?.ConnectionInfo);
        internal void RefreshHostStatus()
        {
            var next = CaptureHost();
            if (_host.Pid == next.Pid && _host.Running == next.Running && _host.Transport == next.Transport && _host.Endpoint == next.Endpoint) return;
            _host = next;
            HostStatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public ActiveDocumentIdentity ActiveDocument => _active;
        public DateTime Now => DateTime.Now;
        public TimeZoneInfo LocalTimeZone
        {
            get
            {
                // A visible Reports window must notice an OS time-zone change without restarting Revit.
                TimeZoneInfo.ClearCachedData();
                return TimeZoneInfo.Local;
            }
        }

        public IReadOnlyList<AgentReport> LoadReports() => ReportServices.Store.LoadNewest();

        public AgentReport LoadReportById(string reportId) => ReportServices.Store.LoadById(reportId);

        public ReportMediaFileInfo ResolveAttachmentFile(string reportId, ReportAttachment attachment, bool thumbnail)
        {
            var resolved = ReportServices.MediaStore.ResolveAttachmentFile(reportId, attachment, thumbnail);
            var state = resolved.State == AttachmentFileState.Available ? ReportMediaState.Available
                : resolved.State == AttachmentFileState.Pruned ? ReportMediaState.Pruned
                : resolved.State == AttachmentFileState.Expired ? ReportMediaState.Expired
                : ReportMediaState.Missing;
            return new ReportMediaFileInfo(resolved.Path, state, ReportServices.MediaStore.MediaRoot);
        }

        public bool TryReadAttachmentBytes(string path, string trustedRoot, long maxBytes, out byte[] bytes)
        {
            return ReportMediaStore.TryReadBoundedBytes(path, ReportServices.MediaStore.MediaRoot, maxBytes, out bytes, out _);
        }

        public bool TryOpenAttachmentExternal(string validatedPath, string trustedRoot, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(validatedPath) || string.IsNullOrWhiteSpace(trustedRoot))
            {
                error = "Invalid attachment path.";
                return false;
            }

            if (!ReportServices.MediaStore.TryValidateExternalImagePath(validatedPath, out var canonical, out error))
                return false;

            try
            {
                var canonicalTrusted = ExportPathPolicy.ResolveCanonicalPathBestEffort(System.IO.Path.GetFullPath(trustedRoot));
                if (!PathAllowlist.IsUnderRoot(canonical, canonicalTrusted))
                {
                    error = "Attachment path is outside trusted root.";
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            try
            {
                using (var proc = Process.Start(new ProcessStartInfo(canonical) { UseShellExecute = true }))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                App.DebugLog("Reports: opening attachment externally failed: " + ex.Message);
                return false;
            }
        }

        public void DeleteReport(string reportId) => ReportServices.Store.Delete(reportId);
        public Newtonsoft.Json.Linq.JObject LoadHistory(string reportId, int callOffset, int elementOffset)
            => new History.ReportHistoryLookup().Read(reportId, callOffset, elementOffset, 1, 10);

        public ReportImportOutcome ImportReport(string path)
        {
            var read = ReportShareFile.Read(path, DateTime.UtcNow);
            if (read.Error != ReportShareError.None)
                return new ReportImportOutcome { Error = read.Error, SourceHost = read.SourceHost };
            try
            {
                var saved = ReportServices.Store.SaveImported(read.Report);
                return new ReportImportOutcome { ReportId = saved.ReportId, Replaced = saved.Replaced };
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                App.DebugLog("Reports: saving an imported report failed: " + ex.Message);
                return new ReportImportOutcome { Error = ReportShareError.WriteFailed };
            }
        }

        public ReportShareError ExportReport(AgentReport report, string sharedBy, string note, bool includeChanges, string path)
        {
            var result = ReportShareFile.Export(report, sharedBy, note, includeChanges, DateTime.UtcNow);
            if (result.Error != ReportShareError.None) return result.Error;
            try
            {
                System.IO.File.WriteAllBytes(path, result.Bytes);
                return ReportShareError.None;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is ArgumentException
                || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                App.DebugLog("Reports: writing a shared report failed: " + ex.Message);
                return ReportShareError.WriteFailed;
            }
        }

        public string ShareFileName(AgentReport report) => ReportShareFile.FileName(report?.Summary, DateTime.Now);
        public string ImportedReportPath(string reportId) => ReportServices.Store.ImportedPath(reportId);
        public string SharedBy => RvtMcpConfig.LoadReadOnly().ReportsShareFrom ?? "";

        public void RememberSharedBy(string name)
        {
            if (string.Equals((name ?? "").Trim(), SharedBy, StringComparison.Ordinal)) return;
            if (!RvtMcpConfig.TrySaveReportsShareFrom(name, out var error)) App.DebugLog("Reports: saving the share name failed: " + error);
        }

        public bool Post(Action action)
        {
            if (action == null || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return false;
            return _dispatcher.BeginInvoke(action).Status != DispatcherOperationStatus.Aborted;
        }

        public bool CopyText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                return true;
            }
            catch (Exception ex) // Another program can hold the clipboard open.
            {
                App.DebugLog("Reports: copy to clipboard failed: " + ex.Message);
                return false;
            }
        }

        internal void SetActiveDocument(ActiveDocumentIdentity identity)
        {
            _active = identity;
            ActiveDocumentChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            _watcher.Changed -= OnFolderChanged;
            _watcher.Dispose();
        }

        private void OnFolderChanged(object sender, EventArgs e) => ReportsChanged?.Invoke(this, EventArgs.Empty);
    }
}
