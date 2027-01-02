using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Tracks workshared ownership around a preview in O(k + W + m) without scanning the full model:
    /// snapshots editable worksets (O(W)), pre-checks the k target elements, preview view, and their
    /// 1-hop related elements (host, inserts, geometry joins), records only the m elements touched
    /// via DocumentChanged during preview, and evaluates those m elements after rollback.
    /// Without worksharing everything counts as owned and nothing is borrowed.
    /// </summary>
    internal sealed class PreviewOwnership
    {
        private readonly Document _doc;
        private readonly PreviewOwnershipTracker _tracker;

        internal PreviewOwnership(Document doc, IEnumerable<long> targetIds = null, ElementId viewId = null)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
            if (!doc.IsWorkshared) return;

            _tracker = new PreviewOwnershipTracker();
            using (var collector = new FilteredWorksetCollector(doc))
            {
                _tracker.RecordEditableWorksets(
                    collector
                        .Where(w => w.IsEditable)
                        .Select(w => w.Id.IntegerValue));
            }

            var seen = new HashSet<long>();
            if (viewId != null) PreCheckElement(viewId, seen);
            if (targetIds != null)
            {
                foreach (var id in targetIds)
                {
                    if (!RevitCompat.CanRepresentElementId(id)) continue;
                    ElementId elementId;
                    Element element;
                    try
                    {
                        elementId = RevitCompat.ToElementId(id);
                        element = doc.GetElement(elementId);
                    }
                    catch
                    {
                        continue;
                    }
                    if (element == null) continue;
                    PreCheckElement(elementId, seen);
                    PreCheckOneHopRelated(element, seen);
                }
            }
        }

        internal bool Owns(ElementId id)
        {
            if (_tracker == null) return true;
            if (id == null || id == ElementId.InvalidElementId) return false;
            var numericId = RevitCompat.GetId(id);
            var preChecked = _tracker.WasOwnedBefore(numericId);
            if (preChecked.HasValue) return preChecked.Value;
            try
            {
                if (_doc.GetElement(id) == null) return false;
                var owned = WorksharingUtils.GetCheckoutStatus(_doc, id) == CheckoutStatus.OwnedByCurrentUser;
                _tracker.RecordPreChecked(numericId, owned);
                return owned;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>The elements the user does not own, with who holds each. Missing ids are left to the command to report.</summary>
        internal List<PreviewRules.UnownedElement> NotOwned(IEnumerable<long> ids) => _tracker == null || ids == null
            ? new List<PreviewRules.UnownedElement>()
            : ids
                .Where(id => RevitCompat.CanRepresentElementId(id)
                    && !Owns(RevitCompat.ToElementId(id))
                    && TryElementExists(RevitCompat.ToElementId(id)))
                .Select(id => new PreviewRules.UnownedElement(id, HolderOf(RevitCompat.ToElementId(id))))
                .ToList();

        /// <summary>Subscribes to DocumentChanged during the preview so only touched elements are checked after rollback.</summary>
        internal IDisposable TrackDocumentChanges(Autodesk.Revit.ApplicationServices.Application app)
        {
            if (_tracker == null || app == null) return null;
            EventHandler<DocumentChangedEventArgs> handler = OnDocumentChanged;
            app.DocumentChanged += handler;
            return new Subscription(app, handler);
        }

        /// <summary>Classifies touched elements owned after rollback; null when the model is not workshared.</summary>
        internal PreviewOwnershipReport Evaluate()
        {
            if (_tracker == null) return null;
            try
            {
                if (!_doc.IsValidObject)
                    return new PreviewOwnershipReport(new List<long>(), new List<long>());
            }
            catch
            {
                return new PreviewOwnershipReport(new List<long>(), new List<long>());
            }
            return _tracker.EvaluatePostRollback(
                id =>
                {
                    if (!RevitCompat.CanRepresentElementId(id)) return false;
                    try
                    {
                        var elementId = RevitCompat.ToElementId(id);
                        if (_doc.GetElement(elementId) == null) return false;
                        return WorksharingUtils.GetCheckoutStatus(_doc, elementId) == CheckoutStatus.OwnedByCurrentUser;
                    }
                    catch { return false; }
                },
                id =>
                {
                    if (!RevitCompat.CanRepresentElementId(id)) return null;
                    try
                    {
                        var element = _doc.GetElement(RevitCompat.ToElementId(id));
                        if (element == null) return null;
                        var worksetId = element.WorksetId;
                        return worksetId == null || worksetId.IntegerValue < 0 ? (int?)null : worksetId.IntegerValue;
                    }
                    catch { return null; }
                });
        }

        private bool TryElementExists(ElementId id)
        {
            try { return _doc.GetElement(id) != null; }
            catch { return false; }
        }

        private void PreCheckElement(ElementId id, HashSet<long> seen)
        {
            if (id == null || id == ElementId.InvalidElementId) return;
            var numericId = RevitCompat.GetId(id);
            if (!seen.Add(numericId)) return;
            try
            {
                if (_doc.GetElement(id) == null) return;
                var owned = WorksharingUtils.GetCheckoutStatus(_doc, id) == CheckoutStatus.OwnedByCurrentUser;
                _tracker.RecordPreChecked(numericId, owned);
            }
            catch { }
        }

        private void PreCheckOneHopRelated(Element element, HashSet<long> seen)
        {
            if (element is FamilyInstance fi)
            {
                try
                {
                    var hostElement = fi.Host;
                    if (hostElement != null) PreCheckElement(hostElement.Id, seen);
                }
                catch { }
            }

            if (element is HostObject host)
            {
                try
                {
                    var inserts = host.FindInserts(true, true, true, true);
                    if (inserts != null)
                    {
                        foreach (var insertId in inserts)
                            PreCheckElement(insertId, seen);
                    }
                }
                catch { }
            }

            try
            {
                var joined = JoinGeometryUtils.GetJoinedElements(_doc, element);
                if (joined != null)
                {
                    foreach (var joinedId in joined)
                        PreCheckElement(joinedId, seen);
                }
            }
            catch { }
        }

        private void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
        {
            try
            {
                if (_tracker == null || e == null || e.Operation != UndoOperation.TransactionCommitted) return;
                var changedDoc = e.GetDocument();
                if (changedDoc == null || !changedDoc.Equals(_doc)) return;
                _tracker.RecordDocumentChanges(
                    e.GetAddedElementIds().Select(RevitCompat.GetId),
                    e.GetModifiedElementIds().Select(RevitCompat.GetId),
                    e.GetDeletedElementIds().Select(RevitCompat.GetId));
            }
            catch { }
        }

        private string HolderOf(ElementId id)
        {
            try
            {
                if (WorksharingUtils.GetCheckoutStatus(_doc, id) != CheckoutStatus.OwnedByOtherUser) return null;
                var owner = WorksharingUtils.GetWorksharingTooltipInfo(_doc, id)?.Owner;
                return string.IsNullOrWhiteSpace(owner) ? "another user" : owner;
            }
            catch
            {
                return null;
            }
        }

        private sealed class Subscription : IDisposable
        {
            private Autodesk.Revit.ApplicationServices.Application _app;
            private EventHandler<DocumentChangedEventArgs> _handler;

            internal Subscription(Autodesk.Revit.ApplicationServices.Application app, EventHandler<DocumentChangedEventArgs> handler)
            {
                _app = app;
                _handler = handler;
            }

            public void Dispose()
            {
                var app = _app;
                var handler = _handler;
                _app = null;
                _handler = null;
                if (app != null && handler != null)
                {
                    try { app.DocumentChanged -= handler; }
                    catch { }
                }
            }
        }
    }
}
