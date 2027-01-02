using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;
using RvtMcp.Plugin.Views;
using SyncExecutionPermit = RvtMcp.Plugin.Documents.SyncExecutionPermit;
using FailureMessage = RvtMcp.Failures.FailureMessage;

namespace RvtMcp.Plugin.Failures
{
    // Native objects never leave this UI-thread adapter. The ledger stores captured facts only.
    internal static partial class FailureControl
    {
        internal sealed class DocumentState
        {
            internal Document Document;
            internal string LiveId = Guid.NewGuid().ToString("N");
            internal FailureModel Model;
            internal long Revision;
            internal long ContentRevision;
            internal string Path;
            internal bool BaselineWarningsMeasured;
            internal readonly FailureElementIndex ElementIndex = new FailureElementIndex();
        }

        private static readonly Dictionary<Document, DocumentState> Documents = new Dictionary<Document, DocumentState>();
        private static readonly HashSet<string> UncertainModels = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, FailureIncident> NativeRequests = new Dictionary<string, FailureIncident>();
        private static readonly string SessionId = Guid.NewGuid().ToString("N");
        internal static readonly string HostInstanceId = ProcessIdentity(Process.GetCurrentProcess());
        internal static FailureLedgerStore Store { get; private set; }
        internal static Scope Active { get; private set; }
        private static FailureIssuesContext _uiContext = new FailureIssuesContext();
        private static readonly object OpenScopeGate = new object();
        private static HashSet<string> _openModelScopes = new HashSet<string>(StringComparer.Ordinal);
        internal static event EventHandler UiContextChanged;
        private static string _revitUser;
        private static string _storageError;
        private static string _ledgerResetGeneration;
        private static bool _ledgerIdentityRefreshPending;
        internal static bool IsResetting { get; private set; }
        private static int Year { get { int.TryParse(AuthToken.RevitVersion, out var year); return year; } }
        public static bool IsStopped { get { return Active != null && Active.Stopped; } }
        public static bool IsInBatch { get { return Active != null && Active.GroupStates.Count > 0; } }
        public static bool IsInPreview { get { return Active != null && Active.PreviewDepth > 0; } }

        private static string ProcessIdentity(Process process)
        {
            try { return process.Id + "-" + process.StartTime.ToUniversalTime().Ticks; }
            catch { return process.Id + "-unknown"; }
        }

        internal static string Hash(string value)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? ""))).Replace("-", "").ToLowerInvariant();
        }

        public static void ThrowIfStopped()
        {
            if (IsStopped) throw new InvalidOperationException(Active.ErrorCode ?? "REVIT_FAILURE_ROLLED_BACK");
        }

        /// <summary>Gives a native action that ran and failed the reason Revit reported to the handler.</summary>
        public static void ExplainNativeFailure(string error)
        {
            if (IsStopped && FailureCompletion.IsUnexplainedNativeFailure(Active.ErrorCode, Active.NativeOutcome, Active.GuardCancelled))
                Active.ErrorCode = error;
        }

        public static void NotifyBatchRolledBack()
        {
            if (Active == null) return;
            // Revit said the group rolled back, but part of it is still in the model: never report rolled_back.
            var deletions = Active.CheckRolledBackDeletions();
            if (Active.CheckRolledBackWorksets() || deletions)
            {
                Active.BatchRolledBack = false;
                Active.NativeOutcome = "unknown";
                Active.Operation.Complete = false;
                Active.InvalidateTopGroupElementIndexes();
                return;
            }
            Active.RollbackTopGroupElementIndexes();
            Active.AnyCommitted = Active.GroupStates.Count > 0 && Active.GroupStates.Peek();
            Active.BatchRolledBack = !Active.AnyCommitted
                && !Active.RollbackUnconfirmed
                && Active.DeletedDespiteRollback.Count == 0
                && Active.CheckedOutDespiteRollback.Count == 0;
        }

        /// <summary>
        /// Marks the active call as having an unconfirmed transaction-group rollback so completion,
        /// change capture, and the element index all fail closed instead of reporting a clean rollback.
        /// </summary>
        public static void NotifyBatchRollbackUnconfirmed()
        {
            if (Active == null) return;
            Active.BatchRolledBack = false;
            Active.RollbackUnconfirmed = true;
            Active.NativeOutcome = "unknown";
            Active.Operation.Complete = false;
            Active.InvalidateTopGroupElementIndexes();
        }

        /// <summary>
        /// Elements that a rolled-back group of this call deleted and Revit did not bring back (workshared models only; empty when
        /// everything came back). Read after <see cref="NotifyBatchRolledBack"/>.
        /// </summary>
        public static IReadOnlyList<long> DeletedDespiteRollback { get { return Active?.DeletedDespiteRollback ?? (IReadOnlyList<long>)new long[0]; } }

        /// <summary>
        /// Names of the view and family worksets that a rolled-back group of this call left checked out, which shows that Revit kept
        /// its changes (workshared models only). Read after <see cref="NotifyBatchRolledBack"/>.
        /// </summary>
        public static IReadOnlyList<string> CheckedOutDespiteRollback { get { return Active?.CheckedOutDespiteRollback ?? (IReadOnlyList<string>)new string[0]; } }

        // Dynamic code that failed to compile never ran, so the operation did not start.
        public static void NotifyCompileFailed()
        {
            if (Active != null && Active.GroupStates.Count == 0 && !Active.AnyCommitted && !Active.NativeCommitted)
                Active.ExecutionStarted = false;
        }

        /// <summary>Marks the start of a transaction group on <paramref name="doc"/>. Call it before the group changes anything.</summary>
        public static IDisposable BeginBatch(Document doc) { return new BatchMarker(Active, doc, isPreview: false); }

        /// <summary>Marks the start of a preview transaction-group sequence on <paramref name="doc"/>.</summary>
        public static IDisposable BeginPreview(Document doc) { return new BatchMarker(Active, doc, isPreview: true); }

        private sealed class BatchMarker : IDisposable
        {
            private readonly Scope _scope;
            private readonly bool _isPreview;
            private bool _disposed;
            internal BatchMarker(Scope scope, Document doc, bool isPreview = false)
            {
                _scope = scope;
                _isPreview = isPreview;
                if (scope == null) return;
                if (_isPreview) scope.PreviewDepth++;
                scope.GroupWorksets.Push(new LockedWorksets(doc));
                scope.GroupStates.Push(scope.AnyCommitted);
                scope.GroupMarks.Push(scope.GroupDeletions.Mark);
                scope.PushGroupElementFrame(doc);
            }
            public void Dispose()
            {
                if (_disposed || _scope == null) return;
                _disposed = true;
                try { _scope.ExitGroupElementFrame(); }
                finally
                {
                    _scope.GroupStates.Pop();
                    _scope.GroupMarks.Pop();
                    _scope.GroupWorksets.Pop();
                    if (_isPreview && _scope.PreviewDepth > 0) _scope.PreviewDepth--;
                }
            }
        }

        private static DocumentState State(Document doc, bool refresh = false)
        {
            PruneClosedDocuments();
            if (doc == null || !doc.IsValidObject) return null;
            if (!Documents.TryGetValue(doc, out var state))
                Documents.Add(doc, state = new DocumentState { Document = doc });
            var path = doc.PathName ?? "";
            if (state.Model != null && !refresh && state.Path == path) return state;
            var identity = McpChangeTracker.Scope.Identity(doc);
            bool isDetached = false;
            bool isCloud = false;
            try { isDetached = doc.IsDetached; } catch { }
            try { isCloud = doc.IsModelInCloud; } catch { }
            bool transient = isDetached || string.IsNullOrEmpty(path);
            string physical = null;
            if (!transient && !isCloud)
            {
                // Reuse the physical key already probed when identity targets the same local file;
                // workshared identity points to the central model while the ledger scopes by the local file.
                var kind = identity?.Value<string>("kind");
                physical = kind == "file"
                    ? identity.Value<string>("physicalKey")
                    : HistoryFileIdentity.TryGet(path, App.DebugLog);
            }
            var modelKey = transient ? null : identity?.Value<string>("key");
            state.Model = Store.ResolveModel(new FailureModelIdentity
            {
                ModelKey = modelKey, PhysicalKey = physical, Title = doc.Title,
                IsFamilyDocument = doc.IsFamilyDocument,
                LiveDocumentId = state.LiveId, HostInstanceId = HostInstanceId,
                IsTransient = transient || string.IsNullOrEmpty(modelKey),
                KnownScopeKey = state.Path == path ? state.Model?.ModelScopeKey : null
            });
            state.Path = path;
            return state;
        }

        internal static void RefreshContext(UIApplication app, bool resolveIdentity = true)
        {
            if (IsResetting) return;
            try
            {
                PruneClosedDocuments();
                RefreshLedgerResetState();
                resolveIdentity |= _ledgerIdentityRefreshPending;
                _revitUser = app.Application.Username;
                var doc = app.ActiveUIDocument?.Document;
                DocumentState state = null;
                if (resolveIdentity) state = State(doc);
                else if (doc != null) Documents.TryGetValue(doc, out state);
                UpdateContextSnapshot(doc, state?.Model?.ModelScopeKey);
                var open = new HashSet<string>(StringComparer.Ordinal);
                foreach (Document document in app.Application.Documents)
                {
                    try
                    {
                        // Linked models are loaded with their host; they are never MCP targets, so they get no ledger row.
                        if (document == null || !document.IsValidObject || document.IsLinked) continue;
                        DocumentState openState;
                        if (ReferenceEquals(document, doc)) openState = state;
                        else if (!resolveIdentity) Documents.TryGetValue(document, out openState);
                        else openState = State(document);
                        var key = openState?.Model?.ModelScopeKey;
                        if (!string.IsNullOrEmpty(key)) open.Add(key);
                    }
                    catch { /* One unreadable document does not hide the others. */ }
                }
                PublishUiContext(state == null ? new FailureIssuesContext() : new FailureIssuesContext
                {
                    IsAvailable = true, ModelScopeKey = state.Model.ModelScopeKey, ModelTitle = state.Model.Title,
                    RevitYear = Year, DocumentRevision = Revision(state), SyncDocumentRevision = ContentRevision(state),
                    RevitUser = _revitUser, HostInstanceId = HostInstanceId
                }, open);
                _ledgerIdentityRefreshPending = false;
            }
            catch
            {
                PublishUiContext(new FailureIssuesContext(), new HashSet<string>(StringComparer.Ordinal));
            }
        }

        private static bool IsLiveDocument(Document document)
        {
            try { return document != null && document.IsValidObject; }
            catch { return false; }
        }

        private static void PruneDocuments<T>(Dictionary<Document, T> cache)
        {
            // Remove(deadDocument) calls its native GetHashCode. Rebuild without ever
            // hashing invalid keys, while retaining equality between live API wrappers.
            var live = cache.Where(pair => IsLiveDocument(pair.Key)).ToArray();
            if (live.Length == cache.Count) return;
            cache.Clear();
            foreach (var pair in live) cache.Add(pair.Key, pair.Value);
        }

        private static void PruneClosedDocuments()
        {
            PruneDocuments(Documents);
            PruneDocuments(Saving);
            PruneDocuments(SyncAuthorities);
        }

        private static void PublishUiContext(FailureIssuesContext context, HashSet<string> open)
        {
            var previous = _uiContext;
            bool changed = previous.IsAvailable != context.IsAvailable || previous.ModelScopeKey != context.ModelScopeKey
                || previous.RevitYear != context.RevitYear;
            _uiContext = context;
            lock (OpenScopeGate)
            {
                changed |= !_openModelScopes.SetEquals(open);
                _openModelScopes = open;
            }
            if (!changed) return;
            // UI subscribers marshal their updates until after the native callback has returned.
            try { UiContextChanged?.Invoke(null, EventArgs.Empty); }
            catch (Exception ex) { FailureLedgerStore.Diagnostic?.Invoke("Issues context notification failed: " + ex.Message); }
        }

        internal static HashSet<string> CopyOpenModelScopes()
        {
            lock (OpenScopeGate) return new HashSet<string>(_openModelScopes, StringComparer.Ordinal);
        }

        private static string Revision(DocumentState state) { return state.LiveId + ":" + state.Revision; }
        private static string ContentRevision(DocumentState state) { return state.LiveId + ":" + state.ContentRevision; }

        internal static FailureIssuesContext GetUiContext()
        {
            var value = _uiContext;
            return new FailureIssuesContext
            {
                IsAvailable = value.IsAvailable, ModelScopeKey = value.ModelScopeKey, ModelTitle = value.ModelTitle,
                RevitYear = value.RevitYear, DocumentRevision = value.DocumentRevision,
                SyncDocumentRevision = value.SyncDocumentRevision,
                RevitUser = value.RevitUser, HostInstanceId = value.HostInstanceId
            };
        }

        internal static FailureIssuesContext GetUiContext(string modelScopeKey)
        {
            var current = GetUiContext();
            if (current.ModelScopeKey == modelScopeKey) return current;
            PruneClosedDocuments();
            var live = Documents.Values.FirstOrDefault(d => d.Model?.ModelScopeKey == modelScopeKey);
            if (live != null) return new FailureIssuesContext {
                IsAvailable = true, ModelScopeKey = modelScopeKey, ModelTitle = live.Model.Title,
                RevitYear = Year, DocumentRevision = Revision(live), SyncDocumentRevision = ContentRevision(live),
                RevitUser = _revitUser, HostInstanceId = HostInstanceId
            };
            var pending = NativeRequests.Values.Where(i => i.NativeAction == "open" && i.ModelScopeKey == modelScopeKey
                && i.CreatedUtc >= DateTimeOffset.UtcNow.AddMinutes(-5)).OrderByDescending(i => i.CreatedUtc).FirstOrDefault();
            return pending == null ? new FailureIssuesContext() : new FailureIssuesContext
            {
                IsAvailable = true, ModelScopeKey = pending.ModelScopeKey, ModelTitle = pending.ModelTitle,
                RevitYear = pending.RevitYear, DocumentRevision = pending.DocumentRevision,
                RevitUser = _revitUser, HostInstanceId = HostInstanceId
            };
        }

        internal static FailureGate GetUiGate(string modelScopeKey)
        {
            if (IsResetting) return new FailureGate { Blocked = true, Reason = "FAILURE_RESET_BUSY" };
            try
            {
                var gate = Store.GetGate(modelScopeKey);
                if (UncertainModels.Contains(modelScopeKey)) { gate.Blocked = true; gate.Reason = "FAILURE_STORAGE_FAILED"; }
                return gate;
            }
            catch { return new FailureGate { Blocked = true, Reason = "FAILURE_STORAGE_FAILED" }; }
        }

        private static SyncExecutionPermit _pendingSyncPermit;
        private static string _pendingSyncSourceOverride;
        private static string _pendingSyncWarningOverride;
        internal static readonly RvtMcp.Plugin.Documents.PendingSyncPreflightStore SyncPreflights =
            new RvtMcp.Plugin.Documents.PendingSyncPreflightStore();

        internal static void ClearPendingSyncPermit()
        {
            _pendingSyncPermit = null;
            _pendingSyncSourceOverride = null;
            _pendingSyncWarningOverride = null;
        }

        internal static string ActiveSyncApprovalSource
        {
            get
            {
                if (Active == null) return null;
                if (!string.IsNullOrEmpty(Active.SyncPermit?.ApprovalSource))
                    return Active.SyncPermit.ApprovalSource;
                if (!string.IsNullOrEmpty(Active.SyncApprovalSourceOverride))
                    return Active.SyncApprovalSourceOverride;
                if (Active.Incidents.Any(i => i.Source == "native" && i.NativeAction == "synchronize" && i.Action == "native_allowed"))
                    return "revit_ui";
                return null;
            }
        }

        internal static string ActiveSyncApprovalWarning =>
            Active?.SyncPermit?.PersistenceWarning ?? Active?.SyncApprovalWarningOverride;

        internal sealed class SyncPreflightOutcome
        {
            internal bool Proceed;
            internal bool AwaitingApproval;
            internal JObject NativeApprovalPrompt;
        }

        /// <summary>
        /// Checks persistent sync approval ("Always allow for this project" / "Always allow for all")
        /// and performs clean preflight for elicitation-capable MCP clients BEFORE FailureControl.Begin
        /// so normal sync prompts never create open Issues incidents or flash a failure toast.
        /// </summary>
        internal static SyncPreflightOutcome PrepareSyncRequest(UIApplication app, string paramsJson, bool elicitationCapable)
        {
            _pendingSyncPermit = null;
            if (IsResetting || Store == null || Active != null)
                return new SyncPreflightOutcome { Proceed = true };

            JObject args;
            try { args = JObject.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson); }
            catch { return new SyncPreflightOutcome { Proceed = true }; }

            var action = args.Value<string>("action") ?? RvtMcp.Plugin.Documents.SaveSyncPolicy.Save;
            if (action != RvtMcp.Plugin.Documents.SaveSyncPolicy.Sync)
                return new SyncPreflightOutcome { Proceed = true };

            var saveAsPath = args.Value<string>("save_as_path");
            var rawComment = args.Value<string>("comment");
            var relinquishUserWorksets = args.Value<bool?>("relinquish_user_worksets") ?? false;
            var allowUpgrade = args.Value<bool?>("allow_format_upgrade") ?? false;
            if (RvtMcp.Plugin.Documents.SaveSyncPolicy.CheckArguments(action, saveAsPath, rawComment, relinquishUserWorksets, allowUpgrade) != null)
                return new SyncPreflightOutcome { Proceed = true };

            var doc = app?.ActiveUIDocument?.Document;
            if (doc == null || !doc.IsValidObject)
                return new SyncPreflightOutcome { Proceed = true };

            var context = Handlers.DocumentLifecycleSupport.Capture(doc);
            var modeError = context.ModeError ?? RvtMcp.Plugin.Documents.SaveSyncPolicy.CheckSyncMode(context.Mode);
            if (modeError != null)
                return new SyncPreflightOutcome { Proceed = true };

            var exists = System.IO.File.Exists(context.Path);
            var isReadOnly = exists && (System.IO.File.GetAttributes(context.Path) & System.IO.FileAttributes.ReadOnly) != 0;
            Handlers.DocumentLifecycleSupport.Versions versions = null;
            try
            {
                if (exists) versions = Handlers.DocumentLifecycleSupport.ReadVersions(doc, context.Path, Handlers.DocumentLifecycleSupport.HostYear(app));
            }
            catch { return new SyncPreflightOutcome { Proceed = true }; }

            var centralExists = !string.IsNullOrWhiteSpace(context.CentralPath) && System.IO.File.Exists(context.CentralPath);
            if (RvtMcp.Plugin.Documents.SaveSyncPolicy.CheckSyncFiles(exists, isReadOnly, versions?.Status, versions?.UpgradeOnSave, centralExists) != null)
                return new SyncPreflightOutcome { Proceed = true };

            try
            {
                PruneClosedDocuments();
                var live = State(doc, refresh: true);
                if (live?.Model == null)
                    return new SyncPreflightOutcome { Proceed = true };

                if (!TryReadCentralFile(context.CentralPath, out var centralVersion, out var centralPhysical, out var centralRevision))
                    return new SyncPreflightOutcome { Proceed = true };

                var comment = RvtMcp.Plugin.Documents.SaveSyncPolicy.SyncComment(rawComment);
                var contentRev = ContentRevision(live);
                var contextHash = ComputeSynchronizeContextHash(
                    live.Model.ModelScopeKey, context.CentralPath, contentRev,
                    centralPhysical, centralVersion, centralRevision,
                    saveLocalBefore: true, saveLocalAfter: true, compact: false,
                    relinquishBorrowed: true, relinquishFamily: true, relinquishStandard: true,
                    relinquishUser: relinquishUserWorksets, relinquishView: true, comments: comment);
                var requestHash = Hash("save_sync\n" + Scope.Canonical(paramsJson));

                var persistentScope = new RvtMcp.Plugin.Documents.SyncApprovalStore().CheckAllowed(centralPhysical, live.Model.ModelScopeKey);
                if (!string.IsNullOrEmpty(persistentScope))
                {
                    _pendingSyncPermit = new SyncExecutionPermit
                    {
                        ModelScopeKey = live.Model.ModelScopeKey,
                        NativeContextHash = contextHash,
                        RequestHash = requestHash,
                        ContentRevision = contentRev,
                        ApprovalSource = persistentScope
                    };
                    return new SyncPreflightOutcome { Proceed = true };
                }

                // Honor a pre-existing one-time grant from Revit History -> Issues without prompting again.
                var existingGrant = FailurePolicy.MatchNativeGrant(
                    Store.GetGrants(live.Model.ModelScopeKey), live.Model.ModelScopeKey, Year,
                    "synchronize", contextHash, requestHash, contentRev);
                if (existingGrant != null)
                    return new SyncPreflightOutcome { Proceed = true };

                if (!elicitationCapable)
                    return new SyncPreflightOutcome { Proceed = true };

                // Starting a fresh interactive prompt supersedes any older open fallback sync block for this model.
                try { Store?.SupersedeOpenSyncApprovals(live.Model.ModelScopeKey); }
                catch { }

                var centralName = System.IO.Path.GetFileName(context.CentralPath);
                var approvalId = SyncPreflights.Store(new RvtMcp.Plugin.Documents.PendingSyncPreflight
                {
                    ModelScopeKey = live.Model.ModelScopeKey,
                    CentralPhysicalKey = centralPhysical,
                    ModelTitle = FailureCapture.SafeText(live.Model.Title, 256),
                    CentralFileName = string.IsNullOrEmpty(centralName) ? null : FailureCapture.SafeText(centralName, 256),
                    ContentRevision = contentRev,
                    NativeContextHash = contextHash,
                    RequestHash = requestHash,
                    RevitYear = Year
                });

                return new SyncPreflightOutcome
                {
                    AwaitingApproval = true,
                    NativeApprovalPrompt = new JObject
                    {
                        ["action"] = "synchronize",
                        ["approvalId"] = approvalId,
                        ["modelScopeKey"] = live.Model.ModelScopeKey,
                        ["modelTitle"] = FailureCapture.SafeText(live.Model.Title, 256),
                        ["centralFileName"] = string.IsNullOrEmpty(centralName) ? null : FailureCapture.SafeText(centralName, 256)
                    }
                };
            }
            catch
            {
                return new SyncPreflightOutcome { Proceed = true };
            }
        }

        internal sealed class ElicitationApprovalOutcome
        {
            internal bool Proceed;
            internal bool Declined;
            internal bool Stale;
            internal bool TimedOut;
            internal string Error;
        }

        /// <summary>
        /// Applies a user's MCP elicitation response for <c>revit_save_sync(action="sync")</c> BEFORE
        /// <c>FailureControl.Begin</c> runs. Supports both clean preflight (<c>approval_id</c>) and
        /// legacy Issues-backed (<c>incident_id</c>) flows, plus persistent project/global allow.
        /// </summary>
        internal static ElicitationApprovalOutcome ApplyElicitationApproval(
            UIApplication app, string commandName, string paramsJson, JObject nativeApproval)
        {
            ClearPendingSyncPermit();
            const string stalePrefix = "APPROVAL_STALE: ";
            if (IsResetting) return new ElicitationApprovalOutcome { Error = "FAILURE_RESET_BUSY" };
            if (Store == null || Active != null) return new ElicitationApprovalOutcome { Error = "REVIT_BUSY" };
            if (!string.Equals(commandName, "save_sync", StringComparison.Ordinal) || nativeApproval == null)
                return new ElicitationApprovalOutcome { Stale = true, Error = stalePrefix + "Invalid native approval payload." };

            var approvalId = nativeApproval.Value<string>("approval_id");
            var incidentId = nativeApproval.Value<string>("incident_id");
            var action = nativeApproval.Value<string>("decision");
            var client = FailureCapture.SafeText(nativeApproval.Value<string>("client"), 128);
            var clientSuffix = string.IsNullOrWhiteSpace(client) ? "" : " (" + client + ")";
            var isAllow = action == "native_grant" || action == "allow_project" || action == "allow_all";
            if ((string.IsNullOrWhiteSpace(approvalId) && string.IsNullOrWhiteSpace(incidentId)) || (!isAllow && action != "abandon"))
                return new ElicitationApprovalOutcome { Stale = true, Error = stalePrefix + "Invalid native approval decision." };

            // Clean preflight path: no open Issues incident was written on turn 1.
            if (!string.IsNullOrWhiteSpace(approvalId))
            {
                if (!SyncPreflights.TryConsume(approvalId, out var preflight, out var expired) || preflight.RevitYear != Year)
                {
                    if (expired)
                    {
                        return new ElicitationApprovalOutcome
                        {
                            Declined = true,
                            TimedOut = true,
                            Error = "SYNC_DECLINED: Sync approval timed out after 10 minutes with no response. Treated as declined; central was not changed. Do not call revit_save_sync(action=\"sync\") again unless the user asks."
                        };
                    }
                    if (action == "abandon")
                    {
                        return new ElicitationApprovalOutcome
                        {
                            Declined = true,
                            Error = "SYNC_DECLINED: The user declined to synchronize with central. Do not call revit_save_sync(action=\"sync\") again unless the user asks."
                        };
                    }
                    return new ElicitationApprovalOutcome { Stale = true, Error = stalePrefix + "This sync approval request has expired or was already used. Call revit_save_sync(action=\"sync\") again to ask again." };
                }

                if (action == "abandon")
                {
                    return new ElicitationApprovalOutcome
                    {
                        Declined = true,
                        Error = "SYNC_DECLINED: The user declined to synchronize with central. Do not call revit_save_sync(action=\"sync\") again unless the user asks."
                    };
                }

                var verify = VerifyLiveSyncFreshness(app, commandName, paramsJson,
                    preflight.ModelScopeKey, preflight.ContentRevision, preflight.RequestHash, preflight.NativeContextHash, stalePrefix);
                if (!verify.Ok)
                    return new ElicitationApprovalOutcome { Stale = true, Error = verify.Error };

                var persisted = PersistAlwaysAllowIfRequested(action, verify.CentralPhysical, verify.ModelScopeKey,
                    verify.ModelTitle, verify.CentralFileName, client);

                _pendingSyncPermit = new SyncExecutionPermit
                {
                    ModelScopeKey = verify.ModelScopeKey,
                    NativeContextHash = verify.ContextHash,
                    RequestHash = verify.RequestHash,
                    ContentRevision = verify.ContentRevision,
                    ApprovalSource = persisted ? (action == "native_grant" ? "allow_once" : action) : "allow_once",
                    PersistenceWarning = persisted ? null : "SYNC_APPROVAL_PERSIST_FAILED"
                };
                return new ElicitationApprovalOutcome { Proceed = true };
            }

            // Legacy Issues-backed path (older servers or fallback incidents).
            var incident = Store.GetIncident(incidentId);
            if (incident == null || incident.Source != "native" || incident.NativeAction != "synchronize" || incident.RevitYear != Year)
                return new ElicitationApprovalOutcome { Stale = true, Error = stalePrefix + "The pending sync approval was not found for this Revit session. Call revit_save_sync(action=\"sync\") again to ask again." };
            if (incident.State != "open")
                return new ElicitationApprovalOutcome { Stale = true, Error = stalePrefix + "This sync approval is no longer open. Call revit_save_sync(action=\"sync\") again if you still want to sync." };

            if (action == "abandon")
            {
                var declineDecision = new FailureDecision
                {
                    IncidentId = incident.IncidentId,
                    ModelScopeKey = incident.ModelScopeKey,
                    Action = "abandon",
                    Channel = FailureLedgerStore.ElicitationChannel,
                    Reason = "Declined by user via MCP elicitation" + clientSuffix,
                    WindowsUser = Environment.UserName,
                    RevitUser = _revitUser,
                    HostInstanceId = HostInstanceId,
                    VerifiedModel = false
                };
                try
                {
                    var recorded = Store.ApplyDecision(declineDecision);
                    if (!recorded.Recorded)
                        return new ElicitationApprovalOutcome { Error = recorded.ErrorCode ?? "FAILURE_DECISION_REJECTED" };
                }
                catch (Exception ex)
                {
                    return new ElicitationApprovalOutcome { Stale = true, Error = stalePrefix + FailureCapture.SafeText(ex.Message, 256) };
                }
                return new ElicitationApprovalOutcome
                {
                    Declined = true,
                    Error = "SYNC_DECLINED: The user declined to synchronize with central. Do not call revit_save_sync(action=\"sync\") again unless the user asks."
                };
            }

            var legacyVerify = VerifyLiveSyncFreshness(app, commandName, paramsJson,
                incident.ModelScopeKey, incident.DocumentRevision, incident.RequestHash, incident.NativeContextHash, stalePrefix);
            if (!legacyVerify.Ok)
            {
                try { Store.ExpireOpenSyncIncident(incident.IncidentId); } catch { }
                return new ElicitationApprovalOutcome { Stale = true, Error = legacyVerify.Error };
            }

            var legacyPersisted = PersistAlwaysAllowIfRequested(action, legacyVerify.CentralPhysical, legacyVerify.ModelScopeKey,
                legacyVerify.ModelTitle, legacyVerify.CentralFileName, client);
            _pendingSyncSourceOverride = legacyPersisted ? (action == "native_grant" ? "allow_once" : action) : "allow_once";
            _pendingSyncWarningOverride = legacyPersisted ? null : "SYNC_APPROVAL_PERSIST_FAILED";

            var grantDecision = new FailureDecision
            {
                IncidentId = incident.IncidentId,
                ModelScopeKey = incident.ModelScopeKey,
                Action = "native_grant",
                Channel = FailureLedgerStore.ElicitationChannel,
                Reason = (action == "allow_all" ? "Allowed for all projects" : action == "allow_project" ? "Allowed for this project" : "Allowed once")
                    + " by user via MCP elicitation" + clientSuffix,
                WindowsUser = Environment.UserName,
                RevitUser = _revitUser,
                HostInstanceId = HostInstanceId,
                VerifiedModel = true,
                DocumentRevision = incident.DocumentRevision,
                Grant = new FailureGrant
                {
                    ModelScopeKey = incident.ModelScopeKey,
                    RevitYear = incident.RevitYear,
                    OperationContext = incident.OperationContext,
                    NativeAction = incident.NativeAction,
                    NativeContextHash = incident.NativeContextHash,
                    RequestHash = incident.RequestHash,
                    DocumentRevision = incident.DocumentRevision,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5),
                    Enabled = true
                }
            };
            try
            {
                var recorded = Store.ApplyDecision(grantDecision);
                if (!recorded.Recorded)
                    return new ElicitationApprovalOutcome { Error = recorded.ErrorCode ?? "FAILURE_DECISION_REJECTED" };
                UncertainModels.Remove(incident.ModelScopeKey);
            }
            catch (Exception ex)
            {
                return new ElicitationApprovalOutcome { Stale = true, Error = stalePrefix + FailureCapture.SafeText(ex.Message, 256) };
            }

            return new ElicitationApprovalOutcome { Proceed = true };
        }

        private sealed class LiveSyncVerification
        {
            internal bool Ok;
            internal string Error;
            internal string ModelScopeKey;
            internal string ModelTitle;
            internal string CentralPhysical;
            internal string CentralFileName;
            internal string ContentRevision;
            internal string RequestHash;
            internal string ContextHash;
        }

        private static LiveSyncVerification VerifyLiveSyncFreshness(
            UIApplication app, string commandName, string paramsJson,
            string expectedScopeKey, string expectedContentRevision, string expectedRequestHash,
            string expectedContextHash, string stalePrefix)
        {
            var doc = app?.ActiveUIDocument?.Document;
            if (doc == null || !doc.IsValidObject || !doc.IsWorkshared || doc.IsModelInCloud)
                return new LiveSyncVerification { Error = stalePrefix + "The active model changed before sync approval could be applied. Call revit_save_sync(action=\"sync\") again to ask again." };

            PruneClosedDocuments();
            var live = State(doc);
            var liveContentRev = live == null ? null : ContentRevision(live);
            if (live?.Model == null || live.Model.ModelScopeKey != expectedScopeKey || liveContentRev != expectedContentRevision)
                return new LiveSyncVerification { Error = stalePrefix + "The model changed while waiting for sync approval. Call revit_save_sync(action=\"sync\") again to ask again." };

            var requestHash = Hash(commandName + "\n" + Scope.Canonical(paramsJson));
            if (!string.Equals(requestHash, expectedRequestHash, StringComparison.Ordinal))
                return new LiveSyncVerification { Error = stalePrefix + "The sync request arguments no longer match the approved attempt. Call revit_save_sync(action=\"sync\") again to ask again." };

            try
            {
                var req = JObject.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson);
                var syncAction = req.Value<string>("action") ?? RvtMcp.Plugin.Documents.SaveSyncPolicy.Save;
                if (syncAction != RvtMcp.Plugin.Documents.SaveSyncPolicy.Sync)
                    return new LiveSyncVerification { Error = stalePrefix + "Sync approval only applies to action=sync." };
                var comment = RvtMcp.Plugin.Documents.SaveSyncPolicy.SyncComment(req.Value<string>("comment"));
                var relinquishUserWorksets = req.Value<bool?>("relinquish_user_worksets") ?? false;
                var centralModelPath = doc.GetWorksharingCentralModelPath();
                var centralLocation = centralModelPath == null || centralModelPath.Empty
                    ? null : ModelPathUtils.ConvertModelPathToUserVisiblePath(centralModelPath);
                if (string.IsNullOrWhiteSpace(centralLocation) || !System.IO.File.Exists(centralLocation))
                    return new LiveSyncVerification { Error = stalePrefix + "The central model could not be verified before applying sync approval. Call revit_save_sync(action=\"sync\") again." };

                if (!TryReadCentralFile(centralLocation, out var centralVersion, out var centralPhysical, out var centralRevision))
                    return new LiveSyncVerification { Error = stalePrefix + "The central model could not be verified before applying sync approval. Call revit_save_sync(action=\"sync\") again." };
                var currentContextHash = ComputeSynchronizeContextHash(
                    live.Model.ModelScopeKey, centralLocation, liveContentRev,
                    centralPhysical, centralVersion, centralRevision,
                    saveLocalBefore: true, saveLocalAfter: true, compact: false,
                    relinquishBorrowed: true, relinquishFamily: true, relinquishStandard: true,
                    relinquishUser: relinquishUserWorksets, relinquishView: true, comments: comment);
                if (!string.Equals(currentContextHash, expectedContextHash, StringComparison.Ordinal))
                    return new LiveSyncVerification { Error = stalePrefix + "The model or central changed while waiting for sync approval. Call revit_save_sync(action=\"sync\") again to ask again." };

                return new LiveSyncVerification
                {
                    Ok = true,
                    ModelScopeKey = live.Model.ModelScopeKey,
                    ModelTitle = live.Model.Title,
                    CentralPhysical = centralPhysical,
                    CentralFileName = System.IO.Path.GetFileName(centralLocation),
                    ContentRevision = liveContentRev,
                    RequestHash = requestHash,
                    ContextHash = currentContextHash
                };
            }
            catch
            {
                return new LiveSyncVerification { Error = stalePrefix + "Could not verify the central model before applying sync approval. Call revit_save_sync(action=\"sync\") again." };
            }
        }

        private static bool TryReadCentralFile(string centralPath, out string version, out string physical, out string revision)
        {
            version = null;
            physical = null;
            revision = null;
            if (string.IsNullOrWhiteSpace(centralPath) || !System.IO.File.Exists(centralPath))
                return false;
            using (var header = BasicFileInfo.Extract(centralPath))
            {
                version = header.Format;
                physical = HistoryFileIdentity.TryGet(centralPath);
                revision = FileRevision(centralPath, physical, version);
            }
            return physical != null && revision != null;
        }

        private static bool PersistAlwaysAllowIfRequested(
            string action, string centralPhysical, string modelScopeKey,
            string modelTitle, string centralFileName, string client)
        {
            if (action != "allow_project" && action != "allow_all") return true;
            try
            {
                var store = new RvtMcp.Plugin.Documents.SyncApprovalStore();
                return action == "allow_all"
                    ? store.GrantAll(client, Environment.UserName, _revitUser, DateTimeOffset.UtcNow)
                    : store.GrantProject(centralPhysical, modelScopeKey, modelTitle, centralFileName,
                        client, Environment.UserName, _revitUser, DateTimeOffset.UtcNow);
            }
            catch (Exception ex)
            {
                App.DebugLog("Failed to persist sync approval policy: " + ex.Message);
                return false;
            }
        }

        internal static FailurePersistenceResult ApplyUiDecision(FailureDecision decision)
        {
            if (IsResetting) return new FailurePersistenceResult { Persistence = "failed", ErrorCode = "FAILURE_RESET_BUSY" };
            if (decision == null || Store == null || Active != null)
                return new FailurePersistenceResult { Persistence = "failed", ErrorCode = "REVIT_BUSY" };
            try
            {
                decision.Channel = "revit_ui";
                decision.WindowsUser = Environment.UserName;
                decision.RevitUser = _revitUser;
                decision.HostInstanceId = HostInstanceId;
                PruneClosedDocuments();
                var grants = new List<FailureGrant>();
                if (decision.Grant != null) grants.Add(decision.Grant);
                if (decision.Grants != null) grants.AddRange(decision.Grants);
                foreach (var grant in grants)
                {
                    var live = Documents.Values.FirstOrDefault(d => d.Model?.ModelScopeKey == decision.ModelScopeKey);
                    // Closed-model decisions retain the recorded revision. The execution policy
                    // revalidates year, request, revision, native context and expiry before use.
                    var liveRev = live == null ? null : (grant.NativeAction == "synchronize" ? ContentRevision(live) : Revision(live));
                    if (grant.NativeAction != "open" && grant.RevitYear == Year && live != null && liveRev != grant.DocumentRevision)
                        throw new InvalidOperationException("The model changed; inspect it and prepare a new attempt.");
                }
                var result = Store.ApplyDecision(decision);
                if (result.Recorded && decision.VerifiedModel) UncertainModels.Remove(decision.ModelScopeKey);
                return result;
            }
            catch { return new FailurePersistenceResult { Persistence = "failed", ErrorCode = "FAILURE_DECISION_REJECTED" }; }
        }

        internal static Task<FailureLedgerSummary> GetResetSummaryAsync()
        {
            var store = Store;
            var uncertain = UncertainModels.ToArray();
            return Task.Run(() => store.GetSummary(uncertain));
        }

        private static void RefreshLedgerResetState()
        {
            if (Store == null) return;
            var generation = Store.RefreshResetState();
            if (generation == _ledgerResetGeneration) return;
            _ledgerResetGeneration = generation;
            _ledgerIdentityRefreshPending = true;
            UncertainModels.Clear(); NativeRequests.Clear(); _storageError = null;
            foreach (var state in Documents.Values) state.Path = null;
            PublishUiContext(new FailureIssuesContext(), new HashSet<string>(StringComparer.Ordinal));
        }

        /// <summary>Backs up ledger and pending records. Refused while an MCP operation holds the shared activity lock.</summary>
        internal static async Task<string> ResetLedgerAsync()
        {
            if (Store == null || Active != null || IsResetting) throw new InvalidOperationException("FAILURE_RESET_BUSY");
            var store = Store;
            var time = DateTime.Now;
            var dispatcher = Dispatcher.CurrentDispatcher;
            IsResetting = true;
            string backup = null;
            try
            {
                backup = await Task.Run(() => store.Reset(time)).ConfigureAwait(false);
                return backup;
            }
            finally
            {
                // Native document caches and UI snapshots stay on their original dispatcher.
                await dispatcher.InvokeAsync(() =>
                {
                    IsResetting = false;
                    if (backup != null) RefreshLedgerResetState();
                });
            }
        }

        /// <summary>
        /// Lazily prepares a background, secondary, or newly opened/created document right before its
        /// first mutation in the active write scope. Safe and O(1) when already prepared or mid-transaction.
        /// </summary>
        internal static void EnsureDocumentPrepared(Document doc)
        {
            var scope = Active;
            if (scope == null || scope.IsRead || scope.Stopped || _applicationClosing) return;
            scope.EnsurePrepared(doc);
        }

        internal static Scope Begin(UIApplication app, PendingRequest request,
            string warningPolicy = WarningPolicyModes.Rollback,
            int elementIndexLimit = FailureElementIndex.DefaultLimit)
        {
            if (IsResetting) throw new InvalidOperationException("FAILURE_RESET_BUSY");
            if (Active != null) throw new InvalidOperationException("A failure scope is already active.");
            IDisposable activity = null;
            bool activityFailed = false;
            try { activity = Store?.BeginActivity(PendingRequestLifecycle.For(request.Tcs).OperationId); }
            catch (InvalidOperationException ex) when (ex.Message == "FAILURE_RESET_BUSY") { throw; }
            catch (Exception ex)
            {
                // A storage fault still permits read-only tools; Start blocks writes using this error.
                activityFailed = true;
                App.DebugLog("Failure activity lock failed: " + ex.GetType().Name + ": " + ex.Message);
            }
            try
            {
                RefreshContext(app, !ToolReadPolicy.IsReadOnly(request.CommandName));
                var isSaveSync = string.Equals(request.CommandName, "save_sync", StringComparison.Ordinal);
                var syncPermit = isSaveSync ? _pendingSyncPermit : null;
                var syncSourceOverride = isSaveSync ? _pendingSyncSourceOverride : null;
                var syncWarningOverride = isSaveSync ? _pendingSyncWarningOverride : null;
                ClearPendingSyncPermit();
                var scope = new Scope(app, request, warningPolicy, elementIndexLimit)
                {
                    Activity = activity,
                    ActivityFailed = activityFailed,
                    SyncPermit = syncPermit,
                    SyncApprovalSourceOverride = syncSourceOverride,
                    SyncApprovalWarningOverride = syncWarningOverride
                };
                Active = scope;
                scope.Window = BeginWindowTarget(scope);
                scope.Start();
                return scope;
            }
            catch { EndWindowTarget(Active?.Window); Active = null; activity?.Dispose(); throw; }
        }

        internal sealed class Scope : IDisposable
        {
            internal IDisposable Activity;
            internal bool ActivityFailed;
            internal WindowTarget Window;
            internal int OmittedWindows;
            internal readonly List<JObject> WindowsWithoutModel = new List<JObject>();
            internal readonly UIApplication Application;
            internal readonly PendingRequest Request;
            internal readonly PendingRequestLifecycle Lifecycle;
            internal readonly FailureOperation Operation;
            internal readonly List<FailureIncident> Incidents = new List<FailureIncident>();
            internal readonly int ElementIndexLimit;
            private readonly Dictionary<string, BeforeEditElementIndex> _beforeIndexes = new Dictionary<string, BeforeEditElementIndex>(StringComparer.Ordinal);
            private readonly Dictionary<string, FailureElementIndexStatus> _elementIndexStatuses = new Dictionary<string, FailureElementIndexStatus>(StringComparer.Ordinal);
            private readonly Dictionary<string, WarningBaseline> _warningBaselines = new Dictionary<string, WarningBaseline>(StringComparer.Ordinal);
            private readonly HashSet<string> _preparedDocuments = new HashSet<string>(StringComparer.Ordinal);
            internal readonly bool IsRead;
            private readonly bool _opensModel;
            internal bool Stopped, Cancelled, GuardCancelled, BatchRolledBack, RollbackUnconfirmed, AnyCommitted, NativeCommitted, StorageFailed, Persisted, ExecutionStarted;
            internal string ErrorCode;
            internal string FailureModelKey;
            internal string OpenPath;
            internal string NativeOutcome;
            internal JObject NativeApprovalPrompt;
            internal SyncExecutionPermit SyncPermit;
            internal string SyncApprovalSourceOverride;
            internal string SyncApprovalWarningOverride;
            internal int PreviewDepth;
            internal readonly Stack<bool> GroupStates = new Stack<bool>();
            internal readonly Stack<int> GroupMarks = new Stack<int>();
            internal readonly Stack<GroupElementFrame> GroupElementFrames = new Stack<GroupElementFrame>();
            internal readonly GroupDeletionLog GroupDeletions = new GroupDeletionLog();
            internal readonly List<long> DeletedDespiteRollback = new List<long>();
            internal readonly Stack<LockedWorksets> GroupWorksets = new Stack<LockedWorksets>();
            internal readonly List<string> CheckedOutDespiteRollback = new List<string>();
            private Document _groupDocument;
            internal readonly CommittedTransactionLog CommittedLog = new CommittedTransactionLog();
            internal readonly HashSet<string> OpeningPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // One entry per occurrence a rule or agent answered: the same dialog can appear again in this operation and be closed by the user.
            internal readonly Dictionary<string, List<JObject>> DialogAnswers = new Dictionary<string, List<JObject>>(StringComparer.Ordinal);
            private string _userDialogKey;
            private int _capturedMessages, _capturedReferences, _capturedBytes;
            private readonly HashSet<string> _snapshotKeys = new HashSet<string>();
            private bool _finished;
            private bool _activeDocumentBeforeObserved;
            private int _cycle;

            internal Scope(UIApplication app, PendingRequest request, string warningPolicy = WarningPolicyModes.Rollback,
                int elementIndexLimit = FailureElementIndex.DefaultLimit)
            {
                Application = app; Request = request; Lifecycle = PendingRequestLifecycle.For(request.Tcs);
                IsRead = ToolReadPolicy.IsReadOnly(request.CommandName);
                _opensModel = request.CommandName == "open_model";
                ElementIndexLimit = FailureElementIndex.NormalizeLimit(elementIndexLimit);
                Operation = new FailureOperation
                {
                    OperationId = Lifecycle.OperationId, SessionId = SessionId, HostInstanceId = HostInstanceId,
                    Tool = request.CommandName, RequestHash = Hash(request.CommandName + "\n" + Canonical(request.ParamsJson)),
                    RevitYear = Year, WarningPolicy = WarningPolicyModes.Normalize(warningPolicy),
                    ObservationCoverage = request.CommandName == "send_code_to_revit" || request.CommandName == "run_baked_tool"
                        ? "dynamic_code_unverified" : "supported_handlers_only"
                };
            }

            internal static string Canonical(string json)
            {
                try { return CanonicalToken(JToken.Parse(json)).ToString(Formatting.None); } catch { return json; }
            }
            private static JToken CanonicalToken(JToken token)
            {
                if (token is JObject obj) return new JObject(obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new JProperty(p.Name, CanonicalToken(p.Value))));
                if (token is JArray array) return new JArray(array.Select(CanonicalToken));
                return token.DeepClone();
            }

            internal void Start()
            {
                try { var current = Application.ActiveUIDocument?.Document; _userDialogKey = UserDialogBuffer.Key(current?.PathName, current?.Title); }
                catch { }
                if (Store == null || ActivityFailed)
                {
                    if (!IsRead) Stop("FAILURE_STORAGE_FAILED", null);
                    return;
                }
                try
                {
                    // A past initialization fault is not a permanent lock; recheck the store for this operation.
                    if (_storageError != null && !IsRead) { Store.Initialize(); _storageError = null; }
                    DocumentState state = null;
                    var activeDocument = Application.ActiveUIDocument?.Document;
                    if (IsRead) { if (activeDocument != null) Documents.TryGetValue(activeDocument, out state); }
                    else state = State(activeDocument, refresh: true);
                    _activeDocumentBeforeObserved = activeDocument == null || state != null;
                    if (state != null)
                    {
                        Operation.ActiveModelBefore = state.Model.ModelScopeKey;
                        Operation.DocumentRevision = Revision(state);
                        if (!_opensModel) Attach(state);
                        // The active model is context, not a mutation target of typed open_model.
                        // Native opening validates and reserves the actual target before it opens.
                        if (!IsRead && !_opensModel)
                        {
                            Reserve();
                            if (!Stopped)
                            {
                                IndexAndBaseline(state);
                                SnapshotWarnings(state);
                                _preparedDocuments.Add(state.LiveId);
                                AttachExistingOpenIndexes(state.LiveId);
                            }
                        }
                    }
                    else if (!IsRead && !_opensModel)
                    {
                        Reserve();
                        if (!Stopped) AttachExistingOpenIndexes(null);
                    }
                    if (!IsRead && !Persisted && !Stopped) Reserve();
                }
                catch (Exception ex)
                {
                    App.DebugLog("Failure scope start failed for " + Request.CommandName + ": " + ex.GetType().Name + ": " + ex.Message);
                    StorageFailure();
                }
            }

            internal void EnsurePrepared(Document doc)
            {
                if (IsRead || Stopped || doc == null) return;
                try
                {
                    if (!doc.IsValidObject || doc.IsLinked || doc.IsModifiable) return;
                    var state = State(doc);
                    if (state?.Model == null) return;
                    if (_preparedDocuments.Contains(state.LiveId)) return;
                    Attach(state);
                    if (Stopped) return;
                    IndexAndBaseline(state);
                    if (Stopped) return;
                    SnapshotWarnings(state);
                    _preparedDocuments.Add(state.LiveId);
                }
                catch (Exception ex)
                {
                    App.DebugLog("Failure document preparation failed for " + Request.CommandName + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            internal BeforeEditElementIndex TryGetBeforeIndex(string liveDocumentId)
            {
                if (string.IsNullOrEmpty(liveDocumentId)) return null;
                return _beforeIndexes.TryGetValue(liveDocumentId, out var before) ? before : null;
            }

            internal void RecordElementIndexStatus(string modelScopeKey, FailureElementIndexStatus status)
            {
                if (string.IsNullOrEmpty(modelScopeKey) || status == null) return;
                _elementIndexStatuses[modelScopeKey] = status;
            }

            private void AttachExistingOpenIndexes(string activeLiveDocumentId)
            {
                foreach (var other in Documents.Values)
                {
                    var liveId = other?.LiveId;
                    if (string.IsNullOrEmpty(liveId) || liveId == activeLiveDocumentId || _beforeIndexes.ContainsKey(liveId)) continue;
                    if (other.ElementIndex.IsComplete && other.ElementIndex.Count <= ElementIndexLimit)
                        _beforeIndexes[liveId] = other.ElementIndex.CreateBeforeView(ElementIndexLimit);
                }
            }

            internal void Attach(DocumentState state)
            {
                ClaimModel(state?.Model);
            }

            internal void ClaimModel(FailureModel model)
            {
                if (model == null || Operation.ModelScopeKeys.Contains(model.ModelScopeKey)) return;
                Operation.ModelScopeKeys.Add(model.ModelScopeKey);
                // Another host must see this claim before a secondary model can commit.
                if (ExecutionStarted || Persisted) Reserve();
            }

            private void IndexAndBaseline(DocumentState state)
            {
                // Revit rejects an unfiltered collector; element instances OR types still covers every element.
                var indexed = state.ElementIndex.EnsureIndexed(
                    ElementIndexLimit,
                    () =>
                    {
                        var everything = new LogicalOrFilter(new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true));
                        using (var collector = new FilteredElementCollector(state.Document).WherePasses(everything))
                            return collector.GetElementCount();
                    },
                    () =>
                    {
                        var everything = new LogicalOrFilter(new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true));
                        using (var collector = new FilteredElementCollector(state.Document).WherePasses(everything))
                            return collector.ToElementIds().Select(RevitCompat.GetId);
                    });

                var liveId = state.LiveId;
                var key = state.Model.ModelScopeKey;
                if (!_beforeIndexes.TryGetValue(liveId, out var existingBefore) || !existingBefore.IsComplete)
                    _beforeIndexes[liveId] = state.ElementIndex.CreateBeforeView(ElementIndexLimit);
                _elementIndexStatuses[key] = state.ElementIndex.CaptureStatus(ElementIndexLimit);

                if (!state.BaselineWarningsMeasured)
                {
                    state.BaselineWarningsMeasured = true;
                    var warnings = state.Document.GetWarnings();
                    if (warnings.Count > 0)
                    {
                        var baseline = NewIncident(state, "baseline", "existing warnings", "observed", "baseline");
                        int baselineReferences = 0;
                        int baselineBytes = 0;
                        foreach (var warning in warnings.Take(5000))
                        {
                            var message = new FailureMessage { Source = "baseline", Severity = "Warning" };
                            try { message.DefinitionId = warning.GetFailureDefinitionId().Guid.ToString(); message.Description = Bounded(warning.GetDescriptionText());
                                message.FailingElementIds = warning.GetFailingElements().Select(RevitCompat.GetId).Take(Math.Max(0, 50000 - baselineReferences)).ToList();
                                baselineReferences += message.FailingElementIds.Count; }
                            catch { message.Complete = false; baseline.Complete = false; }
                            baseline.Messages.Add(message);
                            baselineBytes += Encoding.UTF8.GetByteCount(FailureJson.Serialize(message));
                            if (baselineBytes > 16 * 1024 * 1024 || baselineReferences >= 50000) { baseline.Complete = false; break; }
                        }
                        baseline.MessageCount = warnings.Count;
                        baseline.Complete &= warnings.Count <= 5000;
                        baseline.OmittedMessageCount = Math.Max(0, warnings.Count - baseline.Messages.Count);
                        Record(baseline);
                    }
                }
                _ = indexed;
            }

            // The model's warnings before this operation, taken for every write (the baseline incident above is recorded
            // once per document). A warning Revit posts again at commit with the same definition and the same elements,
            // or a subset of them, existed before this call and is not decided by the warning policy.
            private void SnapshotWarnings(DocumentState state)
            {
                var baseline = new WarningBaseline();
                try
                {
                    var warnings = state.Document.GetWarnings();
                    if (warnings != null)
                    {
                        foreach (var warning in warnings)
                        {
                            if (baseline.Count >= WarningBaseline.MaxWarnings) break;
                            try
                            {
                                baseline.Add(warning.GetFailureDefinitionId().Guid.ToString(),
                                    warning.GetFailingElements().Concat(warning.GetAdditionalElements()).Select(RevitCompat.GetId));
                            }
                            catch
                            {
                                // A partial snapshot matches fewer warnings, never more.
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    App.DebugLog("Warning baseline snapshot failed for " + Request.CommandName + ": " + ex.GetType().Name + ": " + ex.Message);
                }
                _warningBaselines[state.LiveId] = baseline;
            }

            internal FailureIncident NewIncident(DocumentState state, string source, string transaction, string status = "open", string action = "rolled_back")
            {
                return new FailureIncident
                {
                    OperationId = Operation.OperationId, ModelScopeKey = state?.Model.ModelScopeKey ?? Operation.ActiveModelBefore,
                    ModelTitle = state?.Model.Title, Source = source, TransactionName = Bounded(transaction),
                    RequestHash = Operation.RequestHash, DocumentRevision = state == null ? Operation.DocumentRevision : Revision(state),
                    RevitYear = Year, OperationContext = OpenPath == null ? "edit" : "open", State = status, Action = action,
                    WarningPolicy = Operation.WarningPolicy
                };
            }

            internal void Record(FailureIncident incident, IEnumerable<string> grants = null)
            {
                if (!Persisted) SaveOperation();
                Incidents.Add(incident); Operation.IncidentIds.Add(incident.IncidentId);
                var persistence = Store.RecordIncident(incident, grants);
                incident.Persistence = persistence.Persistence;
                Persisted = true;
                if (!persistence.Recorded) StorageFailure();
            }

            internal void SaveOperation()
            {
                Operation.UpdatedUtc = DateTimeOffset.UtcNow;
                var persistence = Store.SaveOperation(Operation);
                Persisted = true;
                if (!persistence.Recorded) StorageFailure();
            }

            private void Reserve()
            {
                var reservation = Store.ReserveOperation(Operation);
                if (reservation.ErrorCode == "REVIT_BUSY")
                {
                    Stopped = true; ErrorCode = "REVIT_BUSY";
                    return;
                }
                Persisted = true;
                if (!reservation.Recorded) StorageFailure();
            }

            internal void StorageFailure()
            {
                StorageFailed = true; Stopped = true; ErrorCode = "FAILURE_STORAGE_FAILED";
                Operation.Complete = false;
                Operation.RequiresReview = true;
                foreach (var key in Operation.ModelScopeKeys) UncertainModels.Add(key);
            }

            internal void Stop(string code, DocumentState state)
            {
                Attach(state); Stopped = true; ErrorCode = code;
                FailureModelKey = FailureCapture.ReceiptModelScopeKey(state?.Model.ModelScopeKey ?? FailureModelKey,
                    Operation.Tool, Operation.ActiveModelBefore, Operation.ModelScopeKeys, null);
            }

            internal FailureProcessingResult Process(FailuresAccessor accessor, string source)
            {
                DocumentState state = null;
                var stage = "get_failure_messages";
                try
                {
                    var failures = accessor.GetFailureMessages();
                    if (OpenPath != null && !Stopped && failures.Count == 0) return FailureProcessingResult.Continue;
                    stage = "resolve_document";
                    state = State(accessor.GetDocument()); Attach(state);
                    if (Stopped) return Rollback(accessor);
                    if (state == null) throw new InvalidOperationException("The failure document is unavailable or no longer valid.");
                    if (failures.Count == 0) return FailureProcessingResult.Continue;
                    stage = "capture_messages";
                    var incident = NewIncident(state, source, accessor.GetTransactionName());
                    incident.Severity = accessor.GetSeverity().ToString();
                    incident.MessageCount = failures.Count;
                    int remainingMessages = Math.Max(0, 5000 - _capturedMessages);
                    incident.Complete = failures.Count <= remainingMessages;
                    incident.OmittedMessageCount = Math.Max(0, failures.Count - remainingMessages);
                    var cycle = (++_cycle).ToString();
                    var refs = new HashSet<long>();
                    foreach (var failure in failures.Take(remainingMessages))
                    {
                        if (_capturedBytes >= 30 * 1024 * 1024) { incident.Complete = false; incident.OmittedMessageCount++; break; }
                        var message = new FailureMessage { Source = source, TransactionKey = incident.TransactionName,
                            Cycle = cycle, Sequence = incident.Messages.Count };
                        try { message.Severity = failure.GetSeverity().ToString(); } catch { message.Complete = false; }
                        try { message.DefinitionId = failure.GetFailureDefinitionId().Guid.ToString(); } catch { message.Complete = false; }
                        try { var description = failure.GetDescriptionText(); message.Description = Bounded(description); message.TextTruncated = description?.Length > 4096; message.Complete &= !message.TextTruncated; } catch { message.Complete = false; }
                        try { CaptureIds(failure.GetFailingElementIds(), message.FailingElementIds, refs, incident, message); } catch { message.Complete = false; }
                        try { CaptureIds(failure.GetAdditionalElementIds(), message.AdditionalElementIds, refs, incident, message); } catch { message.Complete = false; }
                        if (OpenPath != null)
                            message.ExistingElementIds = message.FailingElementIds.Concat(message.AdditionalElementIds).Distinct().ToList();
                        else if (_beforeIndexes.TryGetValue(state.LiveId, out var before) && before.IsComplete)
                            message.ExistingElementIds = message.FailingElementIds.Concat(message.AdditionalElementIds).Where(before.ExistedBeforeOperation).Distinct().ToList();
                        else
                        {
                            message.ExistingElementIds = message.FailingElementIds.Concat(message.AdditionalElementIds).Distinct().ToList();
                            message.Complete = false;
                            var indexStatus = before != null
                                ? before.Status
                                : state.ElementIndex.IsComplete || state.ElementIndex.LastMeasuredCount.HasValue
                                    ? state.ElementIndex.CaptureStatus(ElementIndexLimit)
                                    : new FailureElementIndexStatus { Complete = false, Limit = ElementIndexLimit, NotIndexedBeforeEdit = true };
                            _elementIndexStatuses[state.Model.ModelScopeKey] = indexStatus;
                        }
                        foreach (var id in message.FailingElementIds.Concat(message.AdditionalElementIds).Distinct())
                        {
                            if (_snapshotKeys.Count >= 200 || !_snapshotKeys.Add(state.Model.ModelScopeKey + ":" + id)) continue;
                            try
                            {
                                var element = state.Document.GetElement(RevitCompat.ToElementId(id));
                                XYZ position = (element?.Location as LocationPoint)?.Point;
                                message.Snapshots.Add(new FailureElementSnapshot { ElementId = id, Category = element?.Category?.Name,
                                    Type = element == null ? null : state.Document.GetElement(element.GetTypeId())?.Name,
                                    Level = element == null ? null : state.Document.GetElement(element.LevelId)?.Name,
                                    Position = position == null ? null : new[] { position.X, position.Y, position.Z },
                                    ExistsAfterRollback = null });
                            }
                            catch { message.Complete = false; }
                        }
                        incident.Complete &= message.Complete;
                        _capturedMessages++; _capturedBytes += Encoding.UTF8.GetByteCount(FailureJson.Serialize(message));
                        incident.Messages.Add(message);
                    }
                    bool openingWarnings = OpenPath != null && incident.Messages.All(m => m.Severity == "Warning") && incident.Complete;
                    if (OpenPath == null && _warningBaselines.TryGetValue(state.LiveId, out var warningBaseline))
                        warningBaseline.MarkPreExisting(incident.Messages);
                    bool preExistingOnly = OpenPath == null && incident.Complete && incident.Messages.Count > 0 && incident.Messages.All(FailurePolicy.IsPreExisting);
                    var accumulated = Incidents.Where(i => i.ModelScopeKey == incident.ModelScopeKey && i.OperationContext == incident.OperationContext
                        && (i.State == "accepted_by_rule" || i.State == "accepted_once" || i.State == "accepted_by_policy")).SelectMany(i => i.Messages).Concat(incident.Messages);
                    var policy = openingWarnings ? new FailurePolicyResult { Action = "continue", Reason = "opened_with_warnings" }
                        : preExistingOnly ? new FailurePolicyResult { Action = "continue", Reason = "pre_existing_warnings" }
                        : FailurePolicy.Evaluate(accumulated, incident.Complete, state.Model.ModelScopeKey, Year,
                            incident.OperationContext, Operation.RequestHash, incident.DocumentRevision, Store.GetRules(state.Model.ModelScopeKey), Store.GetGrants(state.Model.ModelScopeKey),
                            warningPolicy: Operation.WarningPolicy);
                    incident.RuleIds = policy.RuleIds; incident.GrantIds = policy.GrantIds;
                    incident.State = policy.Action == "continue" ? (openingWarnings || preExistingOnly ? "observed" : policy.Reason == "accepted_by_policy" ? "accepted_by_policy"
                        : policy.RuleIds.Count == 0 && policy.GrantIds.Count > 0 ? "accepted_once" : "accepted_by_rule") : "open";
                    incident.Action = policy.Action == "continue" ? (openingWarnings ? "opened_with_warnings" : preExistingOnly ? "pre_existing_warnings" : "accepted_warning") : "rolled_back";
                    stage = "record_incident";
                    Record(incident, policy.GrantIds);
                    if (policy.Action != "continue" || StorageFailed)
                    { Stop(StorageFailed ? "FAILURE_STORAGE_FAILED" : !incident.Complete ? "FAILURE_CAPTURE_INCOMPLETE" : "REVIT_FAILURE_ROLLED_BACK", state); return Rollback(accessor); }
                    stage = "apply_accepted_warnings";
                    foreach (var failure in failures) if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
                    return FailureProcessingResult.Continue;
                }
                catch (Exception ex)
                {
                    // Do not call Attach again when resolving/claiming the document itself failed.
                    Stopped = true; ErrorCode = "FAILURE_CAPTURE_INCOMPLETE"; Operation.Complete = false;
                    Operation.RequiresReview = true;
                    App.DebugLog("Failure capture failed at " + stage + " for " + Request.CommandName + ": " + ex);
                    if (state != null) UncertainModels.Add(state.Model.ModelScopeKey);
                    try
                    {
                        var incident = NewIncident(state, "capture", "Failure capture incomplete: " + stage, action: "capture_failed");
                        incident.Complete = false;
                        incident.NativeContextDescription = FailureCapture.SafeText(stage + ": " + ex.GetType().Name + ": " + ex.Message, 512);
                        Record(incident);
                    }
                    catch (Exception recordingError)
                    {
                        App.DebugLog("Recording capture diagnostic failed: " + recordingError);
                        StorageFailure();
                    }
                    return Rollback(accessor);
                }
            }

            private void CaptureIds(ICollection<ElementId> ids, List<long> result, HashSet<long> all, FailureIncident incident, FailureMessage message)
            {
                foreach (var elementId in ids)
                {
                    var id = RevitCompat.GetId(elementId);
                    if (_capturedReferences >= 50000) { incident.Complete = false; message.Complete = false; incident.OmittedElementCount++; continue; }
                    _capturedReferences++; all.Add(id); result.Add(id);
                }
            }

            private FailureProcessingResult Rollback(FailuresAccessor accessor)
            {
                Stopped = true;
                accessor.SetFailureHandlingOptions(accessor.GetFailureHandlingOptions().SetClearAfterRollback(true));
                return FailureProcessingResult.ProceedWithRollBack;
            }

            internal sealed class GroupElementFrame
            {
                internal readonly Document GroupDocument;
                internal readonly Dictionary<string, (DocumentState State, ElementIndexGroupDelta Delta)> Touched =
                    new Dictionary<string, (DocumentState State, ElementIndexGroupDelta Delta)>(StringComparer.Ordinal);
                internal bool SawGroupRollbackEvent;
                internal bool RevertedOrInvalidated;

                internal GroupElementFrame(Document groupDocument)
                {
                    GroupDocument = groupDocument;
                }
            }

            internal void PushGroupElementFrame(Document doc)
            {
                GroupElementFrames.Push(new GroupElementFrame(doc));
            }

            internal bool IsTopGroupDocument(Document doc)
            {
                if (doc == null || GroupElementFrames.Count == 0) return false;
                var groupDoc = GroupElementFrames.Peek().GroupDocument;
                if (groupDoc == null) return false;
                try { return groupDoc.Equals(doc); }
                catch { return ReferenceEquals(groupDoc, doc); }
            }

            internal ElementIndexGroupDelta GetOrCreateGroupElementDelta(DocumentState state)
            {
                if (state == null || string.IsNullOrEmpty(state.LiveId) || !IsTopGroupDocument(state.Document)) return null;
                var frame = GroupElementFrames.Peek();
                frame.RevertedOrInvalidated = false;
                if (!frame.Touched.TryGetValue(state.LiveId, out var entry))
                {
                    entry = (state, new ElementIndexGroupDelta());
                    frame.Touched[state.LiveId] = entry;
                }
                return entry.Delta;
            }

            internal void MarkTopGroupRollbackEvent(DocumentState state)
            {
                if (GroupElementFrames.Count == 0) return;
                var frame = GroupElementFrames.Peek();
                frame.SawGroupRollbackEvent = true;
                frame.RevertedOrInvalidated = false;
                if (state != null && state.ElementIndex.IsComplete && !string.IsNullOrEmpty(state.LiveId)
                    && !frame.Touched.ContainsKey(state.LiveId))
                    frame.Touched[state.LiveId] = (state, new ElementIndexGroupDelta());
            }

            internal void RollbackTopGroupElementIndexes()
            {
                if (GroupElementFrames.Count == 0) return;
                var frame = GroupElementFrames.Peek();
                foreach (var entry in frame.Touched.Values)
                {
                    var before = TryGetBeforeIndex(entry.State.LiveId);
                    if (!entry.State.ElementIndex.RollbackGroupDelta(entry.Delta, before) && entry.State.Model != null)
                        RecordElementIndexStatus(entry.State.Model.ModelScopeKey, before != null
                            ? before.Status : entry.State.ElementIndex.CaptureStatus(ElementIndexLimit));
                }
                frame.Touched.Clear();
                frame.SawGroupRollbackEvent = false;
                frame.RevertedOrInvalidated = true;
            }

            internal void InvalidateTopGroupElementIndexes()
            {
                if (GroupElementFrames.Count == 0) return;
                InvalidateGroupElementFrame(GroupElementFrames.Peek());
            }

            internal void InvalidateGroupElementFrame(GroupElementFrame frame)
            {
                if (frame == null) return;
                var invalidatedLiveIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in frame.Touched.Values)
                {
                    InvalidateDocumentElementIndex(entry.State);
                    entry.Delta.MarkInvalidated();
                    if (!string.IsNullOrEmpty(entry.State?.LiveId))
                        invalidatedLiveIds.Add(entry.State.LiveId);
                }
                if (frame.GroupDocument != null)
                {
                    DocumentState groupState = null;
                    try
                    {
                        if (frame.GroupDocument.IsValidObject)
                            Documents.TryGetValue(frame.GroupDocument, out groupState);
                    }
                    catch { }
                    if (groupState != null && groupState.ElementIndex.IsComplete
                        && (string.IsNullOrEmpty(groupState.LiveId) || !invalidatedLiveIds.Contains(groupState.LiveId)))
                    {
                        InvalidateDocumentElementIndex(groupState);
                    }
                }
                frame.Touched.Clear();
                frame.SawGroupRollbackEvent = false;
                frame.RevertedOrInvalidated = true;
            }

            private void InvalidateDocumentElementIndex(DocumentState state)
            {
                if (state == null) return;
                state.ElementIndex.Invalidate();
                var before = TryGetBeforeIndex(state.LiveId);
                before?.MarkInvalidated();
                if (state.Model != null)
                    RecordElementIndexStatus(state.Model.ModelScopeKey, before != null
                        ? before.Status : state.ElementIndex.CaptureStatus(ElementIndexLimit));
            }

            internal void ExitGroupElementFrame()
            {
                if (GroupElementFrames.Count == 0) return;
                var frame = GroupElementFrames.Pop();
                if (frame.SawGroupRollbackEvent && !frame.RevertedOrInvalidated)
                {
                    InvalidateGroupElementFrame(frame);
                    return;
                }
                if (!frame.RevertedOrInvalidated && GroupElementFrames.Count > 0)
                {
                    var parent = GroupElementFrames.Peek();
                    var mergedAny = false;
                    foreach (var pair in frame.Touched)
                    {
                        if (!IsTopGroupDocument(pair.Value.State?.Document)) continue;
                        if (parent.Touched.TryGetValue(pair.Key, out var parentEntry))
                        {
                            parentEntry.Delta.MergeChild(pair.Value.Delta);
                        }
                        else
                        {
                            var merged = new ElementIndexGroupDelta();
                            merged.MergeChild(pair.Value.Delta);
                            parent.Touched[pair.Key] = (pair.Value.State, merged);
                        }
                        mergedAny = true;
                    }
                    if (mergedAny) parent.RevertedOrInvalidated = false;
                }
            }

            /// <summary>A commit inside a group on a workshared model: remember what it deleted.</summary>
            internal void RecordGroupDeletions(Document doc, IEnumerable<long> added, IEnumerable<long> deleted)
            {
                if (GroupMarks.Count == 0 || !doc.IsWorkshared || (_groupDocument != null && !_groupDocument.Equals(doc))) return;
                _groupDocument = doc;
                GroupDeletions.Committed(added, deleted);
            }

            /// <summary>After the innermost group rolled back: true when elements it deleted are still missing.</summary>
            internal bool CheckRolledBackDeletions()
            {
                if (GroupMarks.Count == 0 || _groupDocument == null || !_groupDocument.IsValidObject) return false;
                var doc = _groupDocument;
                var missing = GroupDeletions.RolledBack(GroupMarks.Peek(), id => doc.GetElement(RevitCompat.ToElementId(id)) != null);
                foreach (var id in missing) if (!DeletedDespiteRollback.Contains(id)) DeletedDespiteRollback.Add(id);
                return missing.Count > 0;
            }

            /// <summary>After the innermost group rolled back: true when it checked out view or family worksets, whose changes stay.</summary>
            internal bool CheckRolledBackWorksets()
            {
                if (GroupWorksets.Count == 0) return false;
                var checkedOut = GroupWorksets.Peek().CheckedOut();
                foreach (var name in checkedOut) if (!CheckedOutDespiteRollback.Contains(name)) CheckedOutDespiteRollback.Add(name);
                return checkedOut.Count > 0;
            }

            internal void Complete(CommandResult result)
            {
                if (_finished) return;
                _finished = true;
                RecordWindowIncidents(this);
                Operation.Execution = "completed";
                bool activeDocumentAfterObserved = false;
                try
                {
                    var doc = Application.ActiveUIDocument?.Document;
                    DocumentState state = null;
                    if (IsRead) { if (doc != null) Documents.TryGetValue(doc, out state); }
                    else state = State(doc);
                    Operation.ActiveModelAfter = state?.Model.ModelScopeKey;
                    activeDocumentAfterObserved = doc == null || state != null;
                }
                catch { Operation.Complete = false; }
                FailureCompletion.Apply(Operation, new FailureCompletionFacts
                {
                    ExecutionStarted = ExecutionStarted, HandlerSucceeded = result?.Success == true,
                    IsReadOnly = IsRead, IsDryRun = IsDryRunData(result?.Data), HasPersistedRecord = Persisted,
                    // Warnings the model already had are recorded with the first operation; they are not from this call.
                    HasIncidents = Incidents.Any(i => i.Source != "baseline"),
                    PolicyStopped = Stopped, NativeCancelled = Cancelled, GroupRolledBack = BatchRolledBack,
                    AnyCommittedChanges = AnyCommitted, NativeCommitted = NativeCommitted,
                    StorageFailed = StorageFailed, NativeOutcomeUnknown = NativeOutcome == "unknown",
                    ActiveDocumentObserved = _activeDocumentBeforeObserved && activeDocumentAfterObserved
                });
                if (Operation.RequiresReview)
                {
                    foreach (var key in Operation.ModelScopeKeys.Where(k => !Incidents.Any(i => i.ModelScopeKey == k && i.State == "open")).ToList())
                    {
                        var state = Documents.Values.FirstOrDefault(d => d.Model?.ModelScopeKey == key);
                        var incident = NewIncident(state, "outcome", "Operation outcome requires review", action: "outcome_unknown");
                        incident.ModelScopeKey = key; incident.Complete = false;
                        incident.NativeContextDescription = "The operation did not establish a complete native outcome. Inspect the model before closing this issue. " + Bounded(result?.Error);
                        try { Record(incident); } catch { StorageFailure(); }
                    }
                }
                if (Stopped && result != null)
                {
                    result.Success = false;
                    // The batch's own error says what the rollback left changed or unconfirmed; the stop code would claim a clean rollback.
                    if ((!RollbackUnconfirmed && DeletedDespiteRollback.Count == 0 && CheckedOutDespiteRollback.Count == 0) || result.Error == null)
                        result.Error = ErrorCode ?? "REVIT_FAILURE_ROLLED_BACK";
                }
            }

            private static bool IsDryRunData(object data)
            {
                if (data == null) return false;
                try
                {
                    return DryRunRequest.IsResult(data as JObject ?? JObject.FromObject(data));
                }
                catch
                {
                    return false;
                }
            }

            internal void Enrich(JObject envelope)
            {
                // Existing model warnings stay in the ledger but are not a failure of this call.
                var baselineIds = new HashSet<string>(Incidents.Where(i => i.Source == "baseline").Select(i => i.IncidentId));
                var preExistingOnlyIds = new HashSet<string>(Incidents.Where(i => i.Action == "pre_existing_warnings" && i.Persistence == "recorded").Select(i => i.IncidentId));
                // Warnings Revit posted again for this call's commit but that existed before it are reported apart.
                var preExisting = Incidents.Where(i => i.Source != "baseline").SelectMany(i => i.Messages).Where(FailurePolicy.IsPreExisting).ToList();
                var own = Incidents.Where(i => i.Source != "baseline" && !(i.Action == "pre_existing_warnings" && i.Persistence == "recorded")).ToList();
                if (own.Count > 0 || Stopped)
                {
                    var messages = own.SelectMany(i => i.Messages).Where(m => !FailurePolicy.IsPreExisting(m)).ToList();
                    // Review status describes the recorded outcome; it never locks later commands.
                    bool needsReview = Operation.RequiresReview || StorageFailed
                        || ErrorCode == "FAILURE_STORAGE_FAILED" || ErrorCode == "FAILURE_CAPTURE_INCOMPLETE"
                        || own.Any(i => i.State == "open" && !((i.Action == "rolled_back" || i.Action == "cancelled") && i.Complete));
                    // Windows without a Revit event share no code: each distinct window is its own group.
                    var groups = new JArray(messages.GroupBy(m => new { m.DefinitionId, m.Severity,
                        Window = m.Severity == "Window" ? m.TransactionKey + "|" + m.Description : null }).Take(20).Select(g =>
                    {
                        var group = new JObject
                        { ["failureDefinitionId"] = g.Key.DefinitionId, ["severity"] = g.Key.Severity, ["count"] = g.Count(),
                            ["description"] = (g.First().Description ?? "").Substring(0, Math.Min(320, (g.First().Description ?? "").Length)),
                            ["sampleElementIds"] = new JArray(g.SelectMany(m => m.FailingElementIds).Distinct().Take(20)), ["resolutionsApplied"] = false };
                        if (g.Key.Window != null) { group["kind"] = "window"; group["title"] = g.First().TransactionKey; group["answeredBy"] = "user"; }
                        return group;
                    }));
                    foreach (var group in groups.OfType<JObject>()) DescribeDialog(group);
                    var receiptModelKey = FailureCapture.ReceiptModelScopeKey(FailureModelKey, Operation.Tool,
                        Operation.ActiveModelBefore, Operation.ModelScopeKeys, own.Select(i => i.ModelScopeKey));
                    FailureElementIndexStatus failureElementIndex = null;
                    if (!string.IsNullOrEmpty(receiptModelKey) && _elementIndexStatuses.TryGetValue(receiptModelKey, out var modelIndexStatus) && !modelIndexStatus.Complete)
                        failureElementIndex = modelIndexStatus;
                    else
                        failureElementIndex = _elementIndexStatuses.Values.FirstOrDefault(s => s != null && !s.Complete);
                    var failureReceipt = new JObject
                    {
                        ["schemaVersion"] = 1, ["operationId"] = Operation.OperationId,
                        ["incidentIds"] = new JArray(Operation.IncidentIds.Where(id => !baselineIds.Contains(id) && !preExistingOnlyIds.Contains(id)).Distinct().Take(100)),
                        ["modelScopeKey"] = receiptModelKey,
                        ["action"] = Operation.Outcome, ["mutationApplied"] = Operation.MutationApplied,
                        ["gate"] = "open", ["requiresReview"] = needsReview, ["warningPolicy"] = Operation.WarningPolicy,
                        ["persistence"] = StorageFailed ? "failed" : "recorded",
                        ["complete"] = Operation.Complete && own.All(i => i.Complete),
                        ["messageCount"] = own.Sum(i => Math.Max(0, i.MessageCount - i.Messages.Count(FailurePolicy.IsPreExisting))), ["observationCoverage"] = Operation.ObservationCoverage,
                        ["groups"] = groups,
                        ["captureErrors"] = new JArray(own.Where(i => i.Action == "capture_failed").Take(10).Select(i => new JObject
                        { ["incidentId"] = i.IncidentId, ["description"] = FailureCapture.SafeText(i.NativeContextDescription, 512) })),
                        ["nextStep"] = FailureCapture.NextStep(Stopped ? ErrorCode ?? "REVIT_FAILURE_ROLLED_BACK" : null, needsReview,
                            own.Any(i => i.Source != "dialog" && i.Source != "native" && (i.State == "accepted_by_rule" || i.State == "accepted_once" || i.State == "accepted_by_policy")),
                            own.Any(i => i.State == "accepted_by_policy") ? WarningPolicyModes.AcceptAndLog : WarningPolicyModes.Rollback,
                            own.Any(i => i.Source == "dialog" && (i.State == "accepted_by_rule" || i.State == "accepted_once")),
                            failureElementIndex,
                            own.Any(i => i.Source == "native" && (i.Action == "native_allowed" || i.State == "accepted_once")))
                    };
                    if (failureElementIndex != null) failureReceipt["elementIndex"] = failureElementIndex.ToReceipt();
                    if (NativeApprovalPrompt != null && ErrorCode == "REVIT_OPERATION_REQUIRES_USER")
                        failureReceipt["nativeApproval"] = NativeApprovalPrompt.DeepClone();
                    envelope["_failure"] = failureReceipt;
                }
                bool windowExtras = WindowsWithoutModel.Count > 0 || OmittedWindows > 0;
                if (!IsRead || Persisted || Stopped || windowExtras)
                {
                    var operationReceipt = new JObject { ["operationId"] = Operation.OperationId,
                        ["hostInstanceId"] = HostInstanceId,
                        ["execution"] = Operation.Execution, ["outcome"] = Operation.Outcome, ["mutationApplied"] = Operation.MutationApplied,
                        ["activeModelBefore"] = Operation.ActiveModelBefore, ["activeModelAfter"] = Operation.ActiveModelAfter,
                        ["activeDocumentChanged"] = Operation.ActiveDocumentChanged.HasValue ? new JValue(Operation.ActiveDocumentChanged.Value) : JValue.CreateNull(),
                        ["complete"] = Operation.Complete, ["requiresReview"] = Operation.RequiresReview, ["warningPolicy"] = Operation.WarningPolicy,
                        ["observationCoverage"] = Operation.ObservationCoverage };
                    FailureElementIndexStatus opElementIndex = null;
                    if (!string.IsNullOrEmpty(Operation.ActiveModelBefore) && _elementIndexStatuses.TryGetValue(Operation.ActiveModelBefore, out var activeIndexStatus) && !activeIndexStatus.Complete)
                        opElementIndex = activeIndexStatus;
                    else
                        opElementIndex = _elementIndexStatuses.Values.FirstOrDefault(s => s != null && !s.Complete);
                    if (opElementIndex != null) operationReceipt["elementIndex"] = opElementIndex.ToReceipt();
                    envelope["_operation"] = operationReceipt;
                }
                if (baselineIds.Count > 0 && envelope["_operation"] is JObject operation)
                    operation["baselineIncidentId"] = baselineIds.First();
                if (preExisting.Count > 0 && envelope["_operation"] is JObject withPreExisting)
                    withPreExisting["preExistingWarnings"] = new JArray(preExisting.GroupBy(m => m.DefinitionId).Take(20).Select(g => new JObject
                    { ["failureDefinitionId"] = g.Key, ["count"] = g.Count(),
                        ["description"] = (g.First().Description ?? "").Substring(0, Math.Min(320, (g.First().Description ?? "").Length)),
                        ["sampleElementIds"] = new JArray(g.SelectMany(m => m.FailingElementIds.Concat(m.AdditionalElementIds)).Distinct().Take(20)) }));
                // Windows without a Revit event that have no incident: model not certain, or past the per-operation cap.
                if (windowExtras && envelope["_operation"] is JObject windowReceipt)
                {
                    if (WindowsWithoutModel.Count > 0) windowReceipt["windowDialogsWithoutModel"] = new JArray(WindowsWithoutModel.Select(w => w.DeepClone()));
                    if (OmittedWindows > 0)
                    {
                        windowReceipt["omittedWindowDialogs"] = OmittedWindows;
                        windowReceipt["windowDialogsComplete"] = false;
                    }
                }
                // An error without a receipt reaches the agent as plain text, so the report would be lost: keep it for the next call.
                if (_userDialogKey != null && envelope["_userDialogs"] == null
                    && (envelope.Value<bool?>("success") == true || envelope["_operation"] != null))
                {
                    var report = UserDialogs.Take(_userDialogKey);
                    if (report != null) envelope["_userDialogs"] = report;
                }
                SafetyResponseMetadata.Attach(envelope, envelope);
            }

            // Dialogs carry what the catalogue knows about them and who closed them; Revit does not say which button the user chose.
            private void DescribeDialog(JObject group)
            {
                var severity = group.Value<string>("severity");
                if (severity != "TaskDialog" && severity != "Dialog") return;
                var code = group.Value<string>("failureDefinitionId") ?? "";
                var entry = RevitMessageCatalog.FindDialog(code);
                if (entry?.Title != null) group["title"] = FailureCapture.SafeText(entry.Title, RevitMessageLookup.MaxTitle);
                if (entry?.Buttons.Count > 0) group["buttons"] = RevitMessageLookup.Buttons(entry);
                if (!string.IsNullOrEmpty(entry?.CommonButtons) && entry.CommonButtons != "None") group["commonButtons"] = entry.CommonButtons;
                FailureCapture.DescribeAnswers(group, DialogAnswers.TryGetValue(code, out var answers) ? answers : null);
            }

            internal void PersistFinal(JObject envelope)
            {
                if (IsRead && !Persisted && Incidents.Count == 0) return;
                var final = (JObject)envelope.DeepClone();
                if (final["changes"] != null) final["_changes"] = final["changes"].DeepClone();
                if (final["history_transfer"] is JObject marker)
                    final["_history"] = new JObject { ["status"] = marker.Value<string>("status") ?? "pending_transfer",
                        ["callId"] = Request.History?.Id, ["complete"] = false };
                else final.Remove("_history");
                final.Remove("history_transfer");
                if (Encoding.UTF8.GetByteCount(final.ToString(Formatting.None)) > 32768)
                    final["data"] = new JObject { ["omitted"] = true, ["reason"] = "Bounded durable operation result; inspect the original response." };
                Operation.FinalResult = final;
                try { SaveOperation(); } catch { StorageFailure(); }
                if (StorageFailed)
                { envelope["success"] = false; envelope["error"] = "FAILURE_STORAGE_FAILED"; Enrich(envelope); }
            }

            public void Dispose()
            {
                try
                {
                    if (!_finished) Complete(null);
                    EndWindowTarget(Window);
                    if (ReferenceEquals(Active, this)) Active = null;
                    RefreshContext(Application, !IsRead);
                }
                finally { EndWindowTarget(Window); if (ReferenceEquals(Active, this)) Active = null; Activity?.Dispose(); Activity = null; }
            }
        }

        private static string Bounded(string value)
        {
            return value == null ? null : FailureCapture.SafeText(value);
        }
    }
}
