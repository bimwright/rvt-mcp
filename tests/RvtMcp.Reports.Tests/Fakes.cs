using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using RvtMcp.Plugin.Views.Toast;

/// <summary>Reports in memory; no store, watcher, clipboard or user profile access.</summary>
internal sealed class FakeReportsRuntime : IReportsRuntime, IReportMediaRuntime
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly object _gate = new object();
    private List<AgentReport> _reports = new List<AgentReport>();

    public List<string> Deleted { get; } = new List<string>();
    public List<string> Copied { get; } = new List<string>();
    public bool CopyResult { get; set; } = true;
    public int LoadCount { get; private set; }
    public ActiveDocumentIdentity ActiveDocument { get; set; }
    public DateTime Now { get; set; } = DemoData.Now;
    public TimeZoneInfo LocalTimeZone { get; set; } = TimeZoneInfo.Local;
    public ReportHostStatus HostStatus { get; set; } = new ReportHostStatus(12345, true, "Pipe:synthetic-revit-12345");
    public event EventHandler HostStatusChanged;
    public void SetHost(ReportHostStatus status) { HostStatus = status; HostStatusChanged?.Invoke(this, EventArgs.Empty); }

    public event EventHandler ReportsChanged;
    public event EventHandler ActiveDocumentChanged;

    public List<AgentReport> Reports
    {
        get { lock (_gate) return _reports.ToList(); }
        set { lock (_gate) _reports = (value ?? new List<AgentReport>()).ToList(); }
    }

    /// <summary>Runs on the loading thread first: wait in it for a slow disk, throw for a broken one.</summary>
    public Action BeforeLoad { get; set; }

    public IReadOnlyList<AgentReport> LoadReports()
    {
        BeforeLoad?.Invoke();
        lock (_gate)
        {
            LoadCount++;
            return _reports.ToList();
        }
    }

    public Func<string, int, int, Newtonsoft.Json.Linq.JObject> HistoryReader { get; set; }
    public Newtonsoft.Json.Linq.JObject LoadHistory(string reportId, int callOffset, int elementOffset) => HistoryReader?.Invoke(reportId, callOffset, elementOffset) ?? new Newtonsoft.Json.Linq.JObject { ["status"] = "no_provenance", ["calls"] = new Newtonsoft.Json.Linq.JArray() };
    public void DeleteReport(string reportId)
    {
        lock (_gate) _reports.RemoveAll(r => r.ReportId == reportId);
        Deleted.Add(reportId);
    }

    public bool Post(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
        return true;
    }

    public bool CopyText(string text)
    {
        Copied.Add(text);
        return CopyResult;
    }

    public void RaiseReportsChanged() => ReportsChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Imports add the scripted report to the in-memory list; a missing entry is refused as a bad file.</summary>
    public Dictionary<string, AgentReport> ImportSources { get; } = new Dictionary<string, AgentReport>();
    public Dictionary<string, string> ImportedFiles { get; } = new Dictionary<string, string>();
    public ReportImportOutcome ImportReport(string path)
    {
        if (!ImportSources.TryGetValue(path, out var report)) return new ReportImportOutcome { Error = ReportShareError.InvalidFormat };
        lock (_gate) _reports.Add(report);
        ImportedFiles[report.ReportId] = @"C:\Synthetic\reports\imported\20261215T080000000Z-" + report.ReportId + ".json";
        return new ReportImportOutcome { ReportId = report.ReportId };
    }
    public List<string> ExportedPaths { get; } = new List<string>();
    public ReportShareError ExportReport(AgentReport report, string sharedBy, string note, bool includeChanges, string path)
    {
        lock (_gate) ExportedPaths.Add(path);
        return ReportShareError.None;
    }
    public string ShareFileName(AgentReport report) => "2026-12-15_synthetic.bwreport";
    public string ImportedReportPath(string reportId) => reportId != null && ImportedFiles.TryGetValue(reportId, out var path) ? path : null;
    public string SharedBy { get; set; } = "";
    public void RememberSharedBy(string name) => SharedBy = name;

    public void SetActive(ActiveDocumentIdentity active)
    {
        ActiveDocument = active;
        ActiveDocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Optional older local reports outside LoadReports() top-500, served by LoadReportById.</summary>
    public Dictionary<string, AgentReport> OlderReportsById { get; } = new Dictionary<string, AgentReport>(StringComparer.OrdinalIgnoreCase);
    public int LoadByIdCount { get; private set; }
    public string MediaRoot { get; set; }
    public List<string> ExternalOpens { get; } = new List<string>();
    public bool ExternalOpenResult { get; set; } = true;
    public int ReadBytesCount { get; private set; }
    public Action<string> BeforeReadBytes { get; set; }

    public AgentReport LoadReportById(string reportId)
    {
        lock (_gate)
        {
            LoadByIdCount++;
            if (string.IsNullOrEmpty(reportId)) return null;
            return OlderReportsById.TryGetValue(reportId, out var report) ? report : null;
        }
    }

    public ReportMediaFileInfo ResolveAttachmentFile(string reportId, ReportAttachment attachment, bool thumbnail)
    {
        if (attachment == null || string.IsNullOrWhiteSpace(reportId) || string.IsNullOrWhiteSpace(MediaRoot))
            return new ReportMediaFileInfo(null, ReportMediaState.Missing, MediaRoot);

        var isTemp = string.Equals(attachment.Storage, ReportAttachmentStorage.Temp, StringComparison.OrdinalIgnoreCase);
        var fileName = thumbnail ? attachment.ThumbFile : attachment.File;
        if (string.IsNullOrWhiteSpace(fileName))
            return new ReportMediaFileInfo(null, isTemp ? ReportMediaState.Expired : ReportMediaState.Missing, MediaRoot);

        var dir = isTemp
            ? Path.Combine(MediaRoot, "temp", reportId)
            : Path.Combine(MediaRoot, reportId);
        var fullPath = Path.GetFullPath(Path.Combine(dir, fileName));

        if (File.Exists(fullPath))
            return new ReportMediaFileInfo(fullPath, ReportMediaState.Available, MediaRoot);
        if (isTemp)
            return new ReportMediaFileInfo(null, ReportMediaState.Expired, MediaRoot);
        return Directory.Exists(dir)
            ? new ReportMediaFileInfo(null, ReportMediaState.Missing, MediaRoot)
            : new ReportMediaFileInfo(null, ReportMediaState.Pruned, MediaRoot);
    }

    public bool TryReadAttachmentBytes(string path, string trustedRoot, long maxBytes, out byte[] bytes)
    {
        bytes = null;
        if (string.IsNullOrWhiteSpace(path) || maxBytes <= 0) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return false;

        var root = !string.IsNullOrWhiteSpace(MediaRoot) ? MediaRoot : trustedRoot;
        if (string.IsNullOrWhiteSpace(root)) return false;

        string canonicalPath;
        string canonicalRoot;
        try
        {
            canonicalPath = Path.GetFullPath(path);
            canonicalRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        }
        catch
        {
            return false;
        }

        if (!canonicalPath.StartsWith(canonicalRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(trustedRoot))
        {
            try
            {
                var canonicalTrusted = Path.GetFullPath(trustedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (!canonicalPath.StartsWith(canonicalTrusted, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            catch
            {
                return false;
            }
        }

        BeforeReadBytes?.Invoke(canonicalPath);

        try
        {
            using (var stream = new FileStream(canonicalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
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
                        total += read;
                        if (total > maxBytes) return false;
                        ms.Write(buffer, 0, read);
                    }
                    if (total <= 0) return false;
                    bytes = ms.ToArray();
                    lock (_gate) ReadBytesCount++;
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }
    }

    public bool TryOpenAttachmentExternal(string validatedPath, string trustedRoot, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(validatedPath) || string.IsNullOrWhiteSpace(trustedRoot) || !File.Exists(validatedPath))
        {
            error = "File not found.";
            return false;
        }
        ExternalOpens.Add(validatedPath);
        if (!ExternalOpenResult)
        {
            error = "Simulated viewer failure.";
            return false;
        }
        return true;
    }
}

/// <summary>Records requests and answers with the scripted result, like the host's ExternalEvent would later.</summary>
internal sealed class FakeNavigation : INavigationService
{
    public List<ReportNavigationRequest> Requests { get; } = new List<ReportNavigationRequest>();
    public List<ReportQuickPreviewRequest> PreviewRequests { get; } = new List<ReportQuickPreviewRequest>();
    public ReportNavigationResult Next { get; set; }
    public ReportQuickPreviewResult NextPreview { get; set; }
    public event EventHandler<ReportNavigationRequest> Started;
    public event EventHandler<ReportNavigationResult> Completed;
    public event EventHandler<ReportQuickPreviewResult> QuickPreviewChanged;

    public void Navigate(ReportNavigationRequest request)
    {
        Requests.Add(request);
        Started?.Invoke(this, request);
        if (Next != null) Completed?.Invoke(this, Next);
    }

    public void ToggleQuickPreview(ReportQuickPreviewRequest request)
    {
        PreviewRequests.Add(request);
        if (NextPreview != null)
        {
            QuickPreviewChanged?.Invoke(this, NextPreview);
            return;
        }
        if (request.RestoreOnly)
        {
            QuickPreviewChanged?.Invoke(this, new ReportQuickPreviewResult
            {
                Outcome = ReportQuickPreviewOutcome.Restored,
                ViewName = "Level 2 - Mechanical",
                IsActive = false
            });
        }
        else
        {
            QuickPreviewChanged?.Invoke(this, new ReportQuickPreviewResult
            {
                Outcome = ReportQuickPreviewOutcome.Isolated,
                ReportId = request.ReportId,
                IsolatedCount = request.Elements?.Count ?? 0,
                ViewName = "Level 2 - Mechanical",
                IsActive = true
            });
        }
    }

    public void RaiseQuickPreviewChanged(ReportQuickPreviewResult result) => QuickPreviewChanged?.Invoke(this, result);
}

/// <summary>Fixed owner and work area in DIPs; small enough to stay on a 1280×720 DIP desktop.</summary>
internal sealed class FakeScreen : IReportsScreen
{
    public ToastBounds? Owner { get; set; } = new ToastBounds(40, 20, 1200, 640);
    public ToastBounds Work { get; set; } = new ToastBounds(0, 0, 1280, 680);
    public ToastBounds GetWorkArea(Window window, ToastBounds? near) => Work;
    public ToastBounds? GetOwnerBounds(Window window) => Owner;
}
