using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.Changes;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin
{
    /// <summary>One UI-thread subscription per shell. Events outside a synchronous MCP scope are ignored.</summary>
    public static class McpChangeTracker
    {
        private static Scope _active;

        public static Scope Begin(bool history = false)
        {
            if (_active != null) throw new InvalidOperationException("A change capture scope is already active.");
            return _active = new Scope(history);
        }

        public static void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
        {
            Survey.SurveyHistoryBridge.DocumentChanged(); // UI edits and Undo invalidate RAM only; they are not persisted.
            var scope = _active;
            if (scope == null)
            {
                try
                {
                    if (e.Operation != UndoOperation.TransactionCommitted && e.Operation != UndoOperation.TransactionRolledBack)
                        ReportChangeBuffer.Shared.MarkIncomplete(DocumentTargetGuard.TryGetToken(e.GetDocument()));
                }
                catch (Exception ex) { try { App.DebugLog("Report change invalidation failed: " + ex.Message); } catch { } }
                return;
            }
            try { scope.Record(e); }
            catch { scope.Incomplete = true; } // Diagnostics must never interrupt a model transaction.
        }

        private static JObject ModelIdentity(Document doc)
        {
            if (doc == null || !doc.IsValidObject) return null;
            // A detached session must not write history into the source central's database.
            if (doc.IsDetached) return null;
            if (doc.IsModelInCloud)
            {
                try
                {
                    var cloud = doc.GetCloudModelPath();
                    if (cloud == null || cloud.Empty) return null;
                    return ChangeHistoryIdentity.Create(cloud.GetProjectGUID() + "/" + cloud.GetModelGUID(), "cloud", doc.Title);
                }
                catch (Exception ex)
                {
                    HistoryDiagnostics.Report("history_identity_cloud", ex, log: App.DebugLog);
                    return null;
                }
            }
            string path;
            if (doc.IsWorkshared)
            {
                try
                {
                    var central = doc.GetWorksharingCentralModelPath();
                    if (central == null || central.Empty) return null;
                    path = ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                }
                catch (Exception ex)
                {
                    HistoryDiagnostics.Report("history_identity_central", ex, log: App.DebugLog);
                    return null;
                }
            }
            else
            {
                path = doc.PathName;
            }
            return ChangeHistoryIdentity.Create(path, doc.IsWorkshared ? "central" : "file", doc.Title, path);
        }

        internal static ReportDocument DescribeForReport(Document doc)
        {
            JObject identity = null;
            try { identity = ModelIdentity(doc); }
            catch (Exception ex) { try { App.DebugLog("Report model identity failed: " + ex.Message); } catch { } }
            bool isDetached = false;
            try { isDetached = doc.IsDetached; }
            catch { }
            var kind = identity?.Value<string>("kind") ?? (isDetached ? ReportDocumentKinds.Detached : ReportDocumentKinds.Unsaved);
            string centralPath = kind == ReportDocumentKinds.Central ? identity?.Value<string>("path") : null;
            return new ReportDocument
            {
                Token = DocumentTargetGuard.GetOrCreateToken(doc),
                ModelKey = identity?.Value<string>("key"),
                Title = doc.Title,
                IsFamily = doc.IsFamilyDocument,
                Kind = kind,
                MatchName = ReportMatchName.ForDocument(kind, doc.Title, centralPath)
            };
        }

        public sealed class Scope : IDisposable
        {
            private sealed class CapturedDocument
            {
                public readonly DocumentChangeAccumulator Changes = new DocumentChangeAccumulator();
                public string Title;
                public JObject Identity;
                public ReportDocument Report;
            }
            private readonly Dictionary<Document, CapturedDocument> _documents = new Dictionary<Document, CapturedDocument>();
            private readonly bool _history;
            private bool _reportIncomplete;
            internal bool Incomplete;
            internal Scope(bool history) { _history = history; }

            internal void Record(DocumentChangedEventArgs e)
            {
                if (e.Operation == UndoOperation.TransactionRolledBack) return;
                var doc = e.GetDocument();
                if (!_documents.TryGetValue(doc, out var captured))
                {
                    if (_documents.Count >= 8) { Incomplete = true; return; }
                    _documents[doc] = captured = new CapturedDocument
                    { Title = doc.Title, Identity = _history ? Identity(doc) : null };
                    try { captured.Report = DescribeForReport(doc); }
                    catch (Exception ex)
                    {
                        _reportIncomplete = true;
                        try { App.DebugLog("Report document capture failed: " + ex.Message); } catch { }
                    }
                }
                var changes = captured.Changes;
                if (e.Operation != UndoOperation.TransactionCommitted)
                {
                    changes.MarkIncomplete("A group rollback or undo occurred; final element changes cannot be reconstructed from this event.");
                    return;
                }
                foreach (var name in e.GetTransactionNames()) changes.AddTransaction(name);
                Observe(doc, changes, e.GetAddedElementIds(), "added");
                Observe(doc, changes, e.GetModifiedElementIds(), "modified");
                Observe(doc, changes, e.GetDeletedElementIds(), "deleted");
            }

            private void Observe(Document doc, DocumentChangeAccumulator changes, ICollection<ElementId> ids, string kind)
            {
                // Stops at the tracking limit: past it the change set is discarded, so reading more elements is wasted.
                changes.ObserveAll(ids, kind, id =>
                {
                    // Deleted elements no longer exist. Do not scan the whole model to guess their category.
                    var element = kind == "deleted" ? null : doc.GetElement(id);
                    var category = element?.Category?.Name;
                    string uniqueId = null;
                    if (_history) uniqueId = element?.UniqueId;
                    else
                    {
                        try { uniqueId = element?.UniqueId; }
                        catch (Exception ex) { _reportIncomplete = true; try { App.DebugLog("Report unique ID capture failed: " + ex.Message); } catch { } }
                    }
                    return new DocumentChangeAccumulator.ObservedElement(RevitCompat.GetId(id), category, uniqueId);
                });
            }

            internal static JObject Identity(Document doc)
            {
                if (doc == null || !doc.IsValidObject) return null;
                try
                {
                    var identity = ModelIdentity(doc);
                    if (identity != null)
                    {
                        var kind = identity.Value<string>("kind");
                        identity["physicalKey"] = kind == "cloud" ? null : HistoryFileIdentity.TryGet(identity.Value<string>("path"), App.DebugLog);
                        // Optional evidence must not discard an otherwise valid model key.
                        try
                        {
                            // A lineage hint only proposes choices. A copied RVT can retain it.
                            string lineage = null;
#if REVIT2024_OR_GREATER
                            if (doc.CreationGUID != Guid.Empty) lineage = "creation:" + doc.CreationGUID;
#else
                            lineage = doc.IsFamilyDocument ? doc.OwnerFamily?.UniqueId : doc.ProjectInformation?.UniqueId;
#endif
                            identity["lineageKey"] = string.IsNullOrEmpty(lineage) ? null : ChangeHistoryIdentity.Create(lineage, "revit-lineage", null).Value<string>("key");
                        }
                        catch (Exception ex) { HistoryDiagnostics.Report("history_lineage_identity", ex, log: App.DebugLog); }
                        try
                        {
                            identity["workshared"] = doc.IsWorkshared;
                            if (!doc.IsFamilyDocument)
                            {
                                var info = doc.ProjectInformation;
                                identity["projectName"] = BakeRedactor.RedactForBake(info?.Name ?? "");
                                identity["projectNumber"] = BakeRedactor.RedactForBake(info?.Number ?? "");
                            }
                        }
                        catch (Exception ex) { HistoryDiagnostics.Report("history_identity_metadata", ex, log: App.DebugLog); }
                    }
                    return identity;
                }
                catch (Exception ex)
                {
                    HistoryDiagnostics.Report("history_identity", ex, log: App.DebugLog);
                    return null;
                } // Never assign a title-based identity when the authoritative identity is unavailable.
            }

            internal CommandChanges ReportSnapshot(bool batchRolledBack)
            {
                if (batchRolledBack) return new CommandChanges();
                var result = new CommandChanges { Incomplete = Incomplete || _reportIncomplete };
                foreach (var captured in _documents.Values)
                {
                    if (captured.Report == null) { result.Incomplete = true; continue; }
                    var document = new CommandDocumentChanges { Document = captured.Report, Incomplete = captured.Changes.IsIncomplete };
                    foreach (var element in captured.Changes.ReportElements("added"))
                        document.Added.Add(new ReportChangedElement { Id = element.Id, UniqueId = element.UniqueId, Category = element.Category });
                    foreach (var element in captured.Changes.ReportElements("modified"))
                        document.Modified.Add(new ReportChangedElement { Id = element.Id, UniqueId = element.UniqueId, Category = element.Category });
                    foreach (var element in captured.Changes.ReportElements("deleted"))
                        document.Deleted.Add(new ReportChangedElement { Id = element.Id });
                    result.Documents.Add(document);
                }
                return result;
            }

            public JObject HistorySnapshot(Document activeDocument, bool batchRolledBack = false)
            {
                if (!_history) return null;
                var documents = new JArray();
                if (!batchRolledBack)
                    // Do not hash/access a Document here: arbitrary code can close it
                    // before returning. All metadata was captured while it was valid.
                    foreach (var captured in _documents.Values)
                    {
                        if (!captured.Changes.HasObservedActivity) continue;
                        var summary = captured.Changes.Snapshot(captured.Title, includeNetZero: true);
                        if (captured.Identity == null) Incomplete = true;
                        documents.Add(new JObject
                        {
                            ["model"] = captured.Identity, ["summary"] = summary,
                            ["elements"] = captured.Changes.HistoryElements()
                        });
                    }
                if (documents.Count == 0 && !Incomplete) return null;
                return new JObject { ["activeModel"] = Identity(activeDocument), ["documents"] = documents,
                    ["complete"] = batchRolledBack || !Incomplete };
            }

            public JObject Snapshot(bool batchRolledBack = false)
            {
                // batch_execute owns a single outer group and guarantees all its commands were rolled back.
                if (batchRolledBack) return null;
                var documents = new JArray();
                foreach (var captured in _documents.Values)
                {
                    var item = captured.Changes.Snapshot(captured.Title);
                    if (item?.Value<string>("status") == "incomplete") Incomplete = true;
                    if (item != null) documents.Add(item);
                }
                if (documents.Count == 0 && !Incomplete) return null;
                return new JObject
                {
                    ["documents"] = documents,
                    ["complete"] = !Incomplete,
                    ["note"] = Incomplete ? "Capture was incomplete; do not infer that unlisted elements were unchanged." : null
                };
            }

            public void Dispose()
            {
                if (ReferenceEquals(_active, this)) _active = null;
            }
        }
    }
}
