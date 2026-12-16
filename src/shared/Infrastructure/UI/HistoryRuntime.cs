using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Presentation.History;

namespace RvtMcp.Plugin.Infrastructure.UI
{
    public sealed class HistoryRuntime : IHistoryRuntime
    {
        private readonly McpSessionLog _log;
        private readonly CommandDispatcher _commands;
        private readonly McpEventHandler _handler;
        private readonly Autodesk.Revit.UI.ExternalEvent _externalEvent;
        private readonly Dispatcher _dispatcher;
        private bool _active, _disposed;
        private int _generation;

        public HistoryRuntime(McpSessionLog log, CommandDispatcher commands, McpEventHandler handler,
            Autodesk.Revit.UI.ExternalEvent externalEvent)
        {
            _log = log; _commands = commands; _handler = handler; _externalEvent = externalEvent;
            _dispatcher = Dispatcher.CurrentDispatcher;
        }
        public ObservableCollection<McpCallEntry> Entries => _log.Entries;
        public event EventHandler LanguageChanged;
        public int LanguageVersion => L.Version;
        public void Activate() { if (!_active && !_disposed) { _active = true; _generation++; L.Changed += OnLanguageChanged; } }
        public void Deactivate() { if (_active) { _active = false; _generation++; L.Changed -= OnLanguageChanged; } }
        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var generation = _generation;
            Action publish = () => { if (_active && !_disposed && generation == _generation) LanguageChanged?.Invoke(this, EventArgs.Empty); };
            try { if (_dispatcher.CheckAccess()) publish(); else _dispatcher.BeginInvoke(publish); } catch { }
        }
        public void RefreshSummaries() { foreach (var entry in Entries) McpSessionLog.RefreshSummary(entry); }
        public string Description(string toolName) =>
            _commands.GetCommand(toolName)?.Description ?? _commands.GetBakedCommand(toolName)?.Description;
        public string ParametersSchema(string toolName) =>
            _commands.GetCommand(toolName)?.ParametersSchema ?? _commands.GetBakedCommand(toolName)?.ParametersSchema;
        public string ServerDescription(string toolName)
        {
            var entry = RvtMcp.ToolCatalog.ToolCatalogStore.FindTool(toolName);
            return entry?.FullDescriptionEn ?? entry?.ShortDescriptionEn;
        }
        public string FindCode(string hash) => SendCodeJournal.TryFindCodeByHash(hash);
        public void ClearSession() => _log.Clear();
        public int LoadPastSessions()
        {
            var folder = !string.IsNullOrEmpty(McpLogger.CurrentLogPath) ? Path.GetDirectoryName(McpLogger.CurrentLogPath)
                : Path.Combine(McpLogger.LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp");
            var entries = SessionLogHistoryLoader.LoadPastSessions(folder, McpLogger.CurrentSessionId,
                _log.Count, liveEntries: Entries.Where(e => !e.IsHistorical));
            foreach (var entry in entries) entry.ToolDescription = Description(entry.ToolName);
            _log.RefreshHistory(entries);
            return Entries.Count;
        }
        public void OpenLogs()
        {
            var folder = Path.Combine(McpLogger.LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp");
            try { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); } catch { }
        }

        public async Task<HistoryRerunOutput> Rerun(HistoryRerunRequest request)
        {
            var sw = Stopwatch.StartNew();
            var pending = new PendingRequest { Id = Guid.NewGuid().ToString(), CommandName = request.ToolName,
                ParamsJson = request.ParamsJson, Tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously) };
            var lifecycle = PendingRequestLifecycle.For(pending.Tcs);
            lifecycle.Configure(pending.Id, null, null);
            var result = await Task.Run(async () =>
            {
                _handler.Enqueue(pending);
                var raiseStatus = _externalEvent.Raise();
                if (raiseStatus != Autodesk.Revit.UI.ExternalEventRequest.Accepted
                    && raiseStatus != Autodesk.Revit.UI.ExternalEventRequest.Pending)
                    lifecycle.FailRaiseRejected(raiseStatus.ToString());

                var timeout = RequestWait.EffectiveTimeout(null);
                var completed = await Task.WhenAny(pending.Tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
                string rawResponse = completed == pending.Tcs.Task
                    ? await pending.Tcs.Task.ConfigureAwait(false)
                    : lifecycle.Timeout();

                var response = JObject.Parse(rawResponse);
                return new CommandResult { Success = response.Value<bool>("success"), Error = response.Value<string>("error"), Data = response["data"]?.ToObject<object>() };
            });
            sw.Stop();
            string json = null;
            try { json = result.Data != null ? Newtonsoft.Json.JsonConvert.SerializeObject(result.Data) : null; } catch { }
            var bounded = json != null && json.Length > 10240 ? json.Substring(0, 10240) : json;
            var inputBytes = System.Text.Encoding.UTF8.GetByteCount(request.ParamsJson ?? string.Empty);
            var outputBytes = System.Text.Encoding.UTF8.GetByteCount((result.Success ? json : result.Error) ?? string.Empty);
            var outputTruncated = result.Success && json != null && json.Length > 10240;
            // The native handler already recorded this execution; do not add it twice.
            var recorded = Entries.FirstOrDefault(e => e.CallId == pending.LogId);
            if (recorded != null) recorded.RerunOfIndex = request.OriginalIndex;
            var isSendCode = string.Equals(request.ToolName, "send_code_to_revit", StringComparison.OrdinalIgnoreCase);
            // Always present the privacy-redacted output (never raw wire output for send_code_to_revit).
            var safeResultJson = recorded != null
                ? recorded.ResultJson
                : BakeRedactor.RedactForBake(bounded, redactResultFields: isSendCode);
            var safeError = recorded != null
                ? recorded.ErrorMessage
                : McpResponsePrivacy.RedactErrorForResponse(result.Error);
            // Logging still completes if its originating UI is hidden/disposed; it never retries the request.
            return new HistoryRerunOutput { Entry = new McpCallEntry { ToolName = request.ToolName,
                Success = recorded != null ? recorded.Success : result.Success,
                ParamsJson = recorded != null ? recorded.ParamsJson : request.ParamsJson,
                ResultJson = safeResultJson, ErrorMessage = safeError,
                DurationMs = sw.ElapsedMilliseconds, Timestamp = DateTime.Now, RerunOfIndex = request.OriginalIndex,
                ServerDescription = recorded?.ServerDescription,
                InputBytes = recorded?.InputBytes ?? inputBytes,
                OutputBytes = recorded?.OutputBytes ?? outputBytes,
                OutputTruncated = recorded != null ? recorded.OutputTruncated : outputTruncated,
                OutputSpilled = recorded != null && recorded.OutputSpilled,
                SpillPath = recorded?.SpillPath,
                Script = recorded?.Script,
                Task = recorded?.Task,
                Operation = recorded?.Operation },
                OriginalIndex = request.OriginalIndex, OriginalResultJson = request.OriginalResultJson, CompletedAt = DateTime.Now };
        }
        public void Dispose() { if (_disposed) return; Deactivate(); _disposed = true; }
    }
}
