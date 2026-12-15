using System;
using System.Collections.Generic;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    public interface IReportsRuntime
    {
        IReadOnlyList<AgentReport> LoadReports();
        void DeleteReport(string reportId);
        Newtonsoft.Json.Linq.JObject LoadHistory(string reportId, int callOffset, int elementOffset);
        event EventHandler ReportsChanged;
        ActiveDocumentIdentity ActiveDocument { get; }
        event EventHandler ActiveDocumentChanged;
        /// <summary>Queues <paramref name="action"/> on the UI thread; false when it was not queued (the dispatcher is shutting down).</summary>
        bool Post(Action action);
        /// <summary>Puts text on the clipboard; false when another program holds it.</summary>
        bool CopyText(string text);
        DateTime Now { get; }
        TimeZoneInfo LocalTimeZone { get; }
        ReportHostStatus HostStatus { get; }
        event EventHandler HostStatusChanged;

        /// <summary>Reads, checks and saves one .bwreport file into reports\imported. Runs off the UI thread (RC-UI-04).</summary>
        ReportImportOutcome ImportReport(string path);
        /// <summary>Writes <paramref name="report"/> to <paramref name="path"/> as a .bwreport file. Runs off the UI thread (RC-UI-04).</summary>
        ReportShareError ExportReport(AgentReport report, string sharedBy, string note, bool includeChanges, string path);
        /// <summary>The file name the Share dialog proposes for <paramref name="report"/>.</summary>
        string ShareFileName(AgentReport report);
        /// <summary>Full path of an imported report's file, or null when it is not in reports\imported.</summary>
        string ImportedReportPath(string reportId);
        /// <summary>The "From" name last used in the Share dialog; empty when none.</summary>
        string SharedBy { get; }
        /// <summary>Remembers the "From" name for the next Share. Runs off the UI thread.</summary>
        void RememberSharedBy(string name);
    }

    /// <summary>What happened to one imported file.</summary>
    public sealed class ReportImportOutcome
    {
        public string ReportId { get; set; }
        public bool Replaced { get; set; }
        public ReportShareError Error { get; set; }
        /// <summary>The other product's host when <see cref="Error"/> is <see cref="ReportShareError.WrongProduct"/>.</summary>
        public string SourceHost { get; set; }
    }
}
