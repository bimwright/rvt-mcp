using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Bimwright.Targeting;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;
using RvtMcp.Plugin;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("meta")]
    public class FailureTools
    {
        internal static Func<FailureLedgerStore> StoreFactory = () => new FailureLedgerStore(readOnly: true);

        [McpServerTool(Name = "revit_set_dialog_answers", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false), Description(
            "Declare answers before a Revit write operation: answers is a JSON array [{code, button}]. Use a command-link ID string (such as 1002) or a common button name (such as Close) from revit_lookup_message. " +
            "Only catalogue-valid, permitted pairs are accepted; one invalid pair rejects the entire batch. User rules/grants take priority. " +
            "scope=next (default) applies to the next write actually sent to the add-in, including open_model/export/send_code; reads and server-side rejections do not consume it. " +
            "An uncertain/partial wire write consumes next: inspect operation status before retrying. scope=session answers every subsequent write until clear=true, a change of target or active document, or server restart; a declaration dropped by such a change is reported once as _dialogAnswers. " +
            "A new declaration replaces the previous one. clear=true with no answers removes it. Does not close an already visible dialog or grant acceptance of native failures. " +
            "Example: {answers: \"[{\\\"code\\\":\\\"<dialog code from lookup>\\\",\\\"button\\\":\\\"Close\\\"}]\", scope: \"next\"}.")]
        public static string SetDialogAnswers(string answers = null, string scope = "next", bool clear = false)
        {
            try
            {
                if (ServerState.Config?.ReadOnlyOrDefault == true) return Error("READ_ONLY", "Dialog declarations are disabled in read-only mode.");
                if (scope != "next" && scope != "session") throw new ArgumentException("scope must be next or session.");
                if (clear && !string.IsNullOrWhiteSpace(answers)) throw new ArgumentException("clear cannot be combined with answers.");
                if (!clear && (string.IsNullOrWhiteSpace(answers) || answers.Length > 32768)) throw new ArgumentException("answers is required and must fit in 32768 characters.");
                return ToolGateway.ConfigureDialogAnswers(clear ? null : JArray.Parse(answers), scope, clear).ToString(Formatting.None);
            }
            catch (TargetException ex) { return MetaTools.TargetEnvelope(ex.Payload, ex.Operation).ToString(Formatting.None); }
            catch (JsonException) { return Error("INVALID_ARGUMENT", "answers must be a JSON array of {code, button} objects."); }
            catch (ArgumentException ex) { return Error("INVALID_ARGUMENT", ex.Message); }
            catch { return Error("CATALOG_UNAVAILABLE", "The target message catalogue could not be read; no declaration was changed."); }
        }

        [McpServerTool(Name = "revit_get_failure_records", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description(
            "Read the local failure ledger without dispatching Revit; works while native UI is modal and with history or send-code disabled. " +
            "Supply an issued modelScopeKey, incidentId or operationId; no model is guessed. Filter by state, elementId, ISO UTC from/until, limit 1-100 and returned cursor. " +
            "includeDetails adds captured evidence. Missing records do not certify a model safe. Decisions and rules can only be changed by the user in Revit. " +
            "Example: {operationId: \"<issued-id>\", includeDetails: true}.")]
        public static string GetFailureRecords(string modelScopeKey = null, string incidentId = null, string operationId = null,
            string state = null, long? elementId = null, string from = null, string until = null, int limit = 50, string cursor = null, bool includeDetails = false)
        {
            try
            {
                if (modelScopeKey == null && incidentId == null && operationId == null)
                    throw new ArgumentException("Supply modelScopeKey, incidentId or operationId from a previous receipt; this query never dispatches Revit.");
                ValidateKey(modelScopeKey); ValidateKey(incidentId); ValidateKey(operationId);
                if (limit < 1 || limit > 100) throw new ArgumentException("limit must be between 1 and 100.");
                var query = new FailureRecordQuery { ModelScopeKey = modelScopeKey, IncidentId = incidentId, OperationId = operationId,
                    State = state, ElementId = elementId, From = ParseTime(from), Until = ParseTime(until), Limit = limit, Cursor = cursor, IncludeDetails = includeDetails };
                if (query.From > query.Until) throw new ArgumentException("from must not be after until.");
                return FailureJson.Serialize(StoreFactory().Query(query));
            }
            catch (ArgumentException ex) { return Error("INVALID_ARGUMENT", ex.Message); }
            catch { return Error("FAILURE_STORAGE_FAILED", "Local failure records are unavailable. No Revit operation was dispatched; model safety is unknown."); }
        }

        [McpServerTool(Name = "revit_show_issue", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description(
            "Open History > Issues in Revit on one recorded incident so the user can decide it: shows all states, selects its model and incident and highlights the suggested action. " +
            "Use this instead of telling the user where to click. It records nothing and never decides; the user reviews, ticks the review box and clicks the action. " +
            "action (optional): rework, abandon, accept_once, create_rule (Add rule) or native_grant. Read the outcome afterwards with revit_get_failure_records. " +
            "Example: {incidentId: \"<issued-id>\", action: \"create_rule\"}.")]
        public static async Task<string> ShowIssue(string incidentId, string action = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(incidentId)) throw new ArgumentException("incidentId is required; take it from a receipt or revit_get_failure_records.");
                ValidateKey(incidentId);
                if (action != null && Array.IndexOf(IssueActions, action) < 0)
                    throw new ArgumentException("action must be one of " + string.Join(", ", IssueActions) + ".");
            }
            catch (ArgumentException ex) { return Error("INVALID_ARGUMENT", ex.Message); }
            return await ToolGateway.CallAsync("show_issue", new { incident_id = incidentId, action });
        }
        private static readonly string[] IssueActions = { "rework", "abandon", "accept_once", "create_rule", "native_grant" };

        internal const int MaxWaitSeconds = 90;
        internal static TimeSpan WaitPollInterval = TimeSpan.FromMilliseconds(500);

        [McpServerTool(Name = "revit_get_operation_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description(
            "Read an issued operationId's local execution/outcome receipts while Revit is modal; finalResult.data is available while retained, and waitSeconds (0-90, default 0) waits without holding Revit. " +
            "Never dispatches or retries; missing records do not prove failure or authorize retry, and unfinished waits return stillWaiting=true. " +
            "Example: {operationId: \"<issued-id>\", waitSeconds: 60}.")]
        public static async Task<string> GetOperationStatus(string operationId, int waitSeconds = 0)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(operationId)) throw new ArgumentException("operationId is required.");
                ValidateKey(operationId);
                if (waitSeconds < 0 || waitSeconds > MaxWaitSeconds)
                    throw new ArgumentException($"waitSeconds must be between 0 and {MaxWaitSeconds} (got {waitSeconds}). The unit is seconds.");
                var clock = Stopwatch.StartNew();
                var limit = TimeSpan.FromSeconds(waitSeconds);
                while (true)
                {
                    var status = ReadStatus(operationId);
                    var unfinished = Unfinished(status);
                    var remaining = limit - clock.Elapsed;
                    if (!unfinished || remaining <= TimeSpan.Zero)
                    {
                        if (waitSeconds > 0)
                        {
                            status["waitedSeconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
                            if (unfinished) status["stillWaiting"] = true;
                        }
                        return status.ToString(Formatting.None);
                    }
                    // The session's own request wakes the wait as soon as its result arrives; otherwise only the ledger can tell.
                    var execution = ToolGateway.PreviousOperations.ExecutionOf(operationId);
                    if (execution != null && !execution.IsCompleted) await Task.WhenAny(execution, Task.Delay(remaining));
                    else await Task.Delay(remaining < WaitPollInterval ? remaining : WaitPollInterval);
                }
            }
            catch (ArgumentException ex) { return Error("INVALID_ARGUMENT", ex.Message); }
            catch { return Error("FAILURE_STORAGE_FAILED", "Local operation status is unavailable. Do not retry the model operation."); }
        }

        private static bool Unfinished(JObject status)
        {
            if (status.Value<bool?>("available") != true) return false;
            var execution = status.Value<string>("execution");
            return execution == "waiting_for_user" || execution == "timed_out_running" || execution == "running" || execution == "queued";
        }

        private static JObject ReadStatus(string operationId)
        {
            var operation = StoreFactory().GetOperation(operationId);
            if (operation == null)
                // Reads have no durable record; this session may still hold the request.
                return ToolGateway.PreviousOperations.Status(operationId) is JObject session
                    ? MarkReadIfCompleted(operationId, session)
                    : new JObject { ["available"] = false, ["operationId"] = operationId,
                        ["complete"] = false, ["note"] = "No durable operation record is available. Do not infer that execution failed or retry unchanged." };
            var result = JObject.Parse(FailureJson.Serialize(operation));
            if (result["finalResult"] is JObject final)
            {
                var bounded = new JObject { ["success"] = final["success"], ["error"] = final["error"], ["_changes"] = ChangeSummary.ForAgent(final["_changes"] ?? final["changes"]), ["_history"] = final["_history"] ?? final["history_transfer"] };
                // The ledger keeps receipts only; the command's own result is available while this session holds it.
                var data = operation.Execution == "completed" ? ToolGateway.PreviousOperations.FinalData(operationId) : null;
                if (data != null) bounded["data"] = data;
                SafetyResponseMetadata.Attach(bounded, final);
                if (operation.Execution == "completed")
                    ToolGateway.CarryOnce(ToolGateway.PreviousOperations.Status(operationId)?["finalResult"] as JObject, bounded);
                result["finalResult"] = bounded;
            }
            result["available"] = true;
            return MarkReadIfCompleted(operationId, result);
        }

        private static JObject MarkReadIfCompleted(string operationId, JObject status)
        {
            if (status.Value<string>("execution") == "completed") ToolGateway.PreviousOperations.MarkRead(operationId);
            return status;
        }
        [McpServerTool(Name = "revit_lookup_message", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description(
            "Explain a Revit dialog or failure code from the catalogue of the bound Revit instance. Reads a local file and never dispatches Revit, so it works while Revit shows a dialog. " +
            "Pass a dialog code (_operation.dialog.code, blockedBy.dialog.code) or a failure GUID (failureDefinitionId). Returns the dialog's title, template text and buttons, " +
            "or the failure's name, severity and resolutions (live warning/failure receipts carry the actual failure text). The add-in builds the catalogue from the Revit installed on this machine; " +
            "add-in dialogs, Windows dialogs and dialogs without a code are not in it. Example: {code: \"<code from a receipt>\"}.")]
        public static string LookupMessage(string code)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(code) || code.Length > 256)
                    throw new ArgumentException("code is required: a dialog code or failure GUID taken from a receipt.");
                var target = ResolveCatalogTarget();
                if (target == null)
                    return Error("TARGET_NOT_BOUND", "No Revit target is bound yet. Call revit_get_current_target or another Revit tool first; this lookup never dispatches Revit.");
                var resolved = target.Value;
                return RevitMessageLookup.Lookup(Catalog(resolved.Year, resolved.Build, resolved.Language), code.Trim(), resolved.Year).ToString(Formatting.None);
            }
            catch (ArgumentException ex) { return Error("INVALID_ARGUMENT", ex.Message); }
            catch { return Error("CATALOG_UNAVAILABLE", "The local message catalogue could not be read. No Revit operation was dispatched."); }
        }

        internal readonly struct CatalogTarget
        {
            public CatalogTarget(int year, string build = null, string language = null)
            {
                Year = year;
                Build = string.IsNullOrWhiteSpace(build) ? null : build;
                Language = string.IsNullOrWhiteSpace(language) ? null : language;
            }

            public int Year { get; }
            public string Build { get; }
            public string Language { get; }
        }

        private static readonly Func<int?> DefaultYearProvider = () => int.TryParse(ToolGateway.CurrentRevitVersion, out var year) ? year : (int?)null;
        internal static Func<int?> YearProvider = DefaultYearProvider;
        private static readonly object CatalogGate = new object();
        private static readonly Dictionary<string, (DateTime Stamp, long Length, RevitMessageCatalogData Data)> CatalogCache =
            new Dictionary<string, (DateTime, long, RevitMessageCatalogData)>(StringComparer.OrdinalIgnoreCase);

        private static CatalogTarget? ResolveCatalogTarget()
        {
            if (!ReferenceEquals(YearProvider, DefaultYearProvider))
            {
                var overriddenYear = YearProvider();
                return overriddenYear.HasValue ? new CatalogTarget(overriddenYear.Value) : (CatalogTarget?)null;
            }
            var snap = RevitTargetBinding.Snapshot();
            if (snap.State == BindingState.Bound && snap.Record != null)
            {
                var descriptor = RvtMcp.Server.AuthToken.ReadDescriptorFor(snap.Record.Pid, snap.Record.HostYear);
                if (descriptor != null && descriptor.TargetId == snap.Record.TargetId)
                    return new CatalogTarget(snap.Record.HostYear, descriptor.RevitBuild, descriptor.RevitLanguage);
                return new CatalogTarget(snap.Record.HostYear);
            }
            var year = DefaultYearProvider();
            return year.HasValue ? new CatalogTarget(year.Value) : (CatalogTarget?)null;
        }

        internal static void ClearCatalogCache()
        {
            lock (CatalogGate) CatalogCache.Clear();
        }

        // Reads the exact (year, build, language) cache when known; falls back to legacy revit-<year>.json only for older add-ins without build/language in their descriptor.
        internal static RevitMessageCatalogData Catalog(int year, string build = null, string language = null)
        {
            var scoped = !string.IsNullOrWhiteSpace(build) || !string.IsNullOrWhiteSpace(language);
            var path = scoped ? RevitMessageLookup.CachePath(year, build, language) : RevitMessageLookup.CachePath(year);
            var data = ReadCachedCatalog(path);
            if (data == null || data.RevitYear != year) return null;
            if (!string.IsNullOrWhiteSpace(build) && !string.Equals(data.Build, build, StringComparison.Ordinal)) return null;
            if (!string.IsNullOrWhiteSpace(language) && !string.Equals(data.Language, language, StringComparison.Ordinal)) return null;
            return data;
        }

        private static RevitMessageCatalogData ReadCachedCatalog(string path)
        {
            var info = new FileInfo(path);
            var exists = info.Exists;
            var stamp = exists ? info.LastWriteTimeUtc : DateTime.MinValue;
            var length = exists ? info.Length : -1L;
            lock (CatalogGate)
            {
                if (CatalogCache.TryGetValue(path, out var entry) && entry.Stamp == stamp && entry.Length == length)
                    return entry.Data;
                if (CatalogCache.Count >= 32) CatalogCache.Clear();
                var data = exists ? RevitMessageLookup.Read(path) : null;
                CatalogCache[path] = (stamp, length, data);
                return data;
            }
        }

        private static string Error(string code, string message) => new JObject { ["success"] = false, ["error"] = code, ["message"] = message }.ToString(Formatting.None);
        private static void ValidateKey(string key)
        {
            if (key == null) return;
            if (!FailureCapture.IsKey(key)) throw new ArgumentException("Invalid identifier; use a bounded issued key, not a file path.");
        }
        private static DateTimeOffset? ParseTime(string value)
        {
            if (value == null) return null;
            if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
                throw new ArgumentException("Dates must use ISO date/time format.");
            return time.ToUniversalTime();
        }
    }
}
