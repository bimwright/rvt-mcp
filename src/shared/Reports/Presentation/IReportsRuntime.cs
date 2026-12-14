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
    }
}
