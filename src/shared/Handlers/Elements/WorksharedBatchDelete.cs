using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RvtMcp.Plugin.Failures;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Deletes that a batch could not undo. On a workshared model a commit that deletes a view, view template or family and has
    /// to borrow it from the central model is not undone when the transaction group around it is rolled back, although Revit
    /// reports the rollback as done; what the group changed before it stays too (measured on Revit 2027). A level takes its plan
    /// views with it, so it counts. Walls, rooms, types, materials, filters and most edits do come back, and so do a view that is not
    /// in the central model yet and anything in a detached copy.
    /// So inside a batch such a delete is refused before it commits: one failing step later would leave it deleted.
    /// </summary>
    internal static class WorksharedBatchDelete
    {
        public const string Code = "WORKSHARED_DELETE_IN_BATCH";
        public const string PreviewLinkDeleteCode = "PREVIEW_DELETE_LINK_REFUSED";

        private static bool Applies(Document doc) => FailureControl.IsInBatch && doc.IsWorkshared && !doc.IsDetached;

        /// <summary>
        /// Refuses deleting a Revit or CAD link type inside a preview on any model (workshared or non-workshared),
        /// because Revit deletes links outside the transaction so preview rollback cannot restore them.
        /// </summary>
        public static string PreviewDeleteRefusal(Document doc, IEnumerable<long> ids)
        {
            if (!FailureControl.IsInPreview || doc == null || ids == null) return null;
            var links = new List<Element>();
            var seen = new HashSet<long>();
            foreach (var id in ids)
            {
                if (!seen.Add(id)) continue;
                try
                {
                    if (!RevitCompat.CanRepresentElementId(id)) continue;
                    var element = doc.GetElement(RevitCompat.ToElementId(id));
                    if (element is RevitLinkType || element is CADLinkType)
                        links.Add(element);
                }
                catch (Exception)
                {
                    // Leave unreadable IDs for the delete handler to report.
                }
            }
            if (links.Count == 0) return null;
            return PreviewLinkDeleteCode + ": cannot delete " + links.Count.ToString(CultureInfo.InvariantCulture)
                + " link type(s) ("
                + string.Join(", ", links.Take(5).Select(e => "'" + e.Name + "' " + RevitCompat.GetId(e.Id).ToString(CultureInfo.InvariantCulture)))
                + (links.Count > 5 ? ", ..." : string.Empty)
                + ") during preview because Revit deletes links outside the transaction, so preview rollback cannot restore them."
                + " Nothing was deleted.";
        }

        /// <summary>Why this delete cannot run inside the current batch, or null when it can.</summary>
        /// <param name="deleted">What the delete takes, read while the elements exist.</param>
        public static string Refusal(Document doc, IEnumerable<Element> deleted)
        {
            if (!Applies(doc)) return null;
            var stuck = deleted.Where(e => (e is View || e is Family) && MayBeInCentral(doc, e.Id)).ToList();
            if (stuck.Count == 0) return null;
            return Code + ": this would delete " + stuck.Count.ToString(CultureInfo.InvariantCulture) + " views or families ("
                + string.Join(", ", stuck.Take(5).Select(e => "'" + e.Name + "' " + RevitCompat.GetId(e.Id).ToString(CultureInfo.InvariantCulture)))
                + (stuck.Count > 5 ? ", ..." : string.Empty) + ") on a workshared model, and Revit cannot bring those back if a later step of the batch"
                + " fails. Nothing was deleted by this command. Run it on its own, outside the batch; Revit Undo then restores it.";
        }

        // Revit asks the central model. When it cannot be reached, the delete could not be undone either: refuse.
        private static bool MayBeInCentral(Document doc, ElementId id)
        {
            try { return WorksharingUtils.GetModelUpdatesStatus(doc, id) != ModelUpdatesStatus.NotYetInCentral; }
            catch (Exception) { return true; }
        }

        /// <summary>The same for ids of any element, whose delete can take others with it: a trial delete, rolled back, shows what it takes.</summary>
        public static string RefusalAfterTrial(Document doc, IEnumerable<long> ids)
        {
            if (!Applies(doc)) return null;
            var taken = new List<ElementId>();
            using (var tx = new Transaction(doc, "MCP: Trial delete"))
            {
                tx.Start();
                tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetClearAfterRollback(true));
                foreach (var id in ids)
                {
                    try
                    {
                        var element = doc.GetElement(RevitCompat.ToElementId(id));
                        // Revit removes a link outside the transaction, so a trial would remove it for real.
                        if (element != null && !(element is RevitLinkType) && !(element is CADLinkType))
                            taken.AddRange(doc.Delete(element.Id));
                    }
                    catch (Exception)
                    {
                        // The real delete reports what Revit refuses to delete.
                    }
                }
                if (tx.RollBack() != TransactionStatus.RolledBack)
                    return "MODEL_MAY_HAVE_CHANGED: Revit did not confirm the rollback of a trial delete. Check the model.";
            }
            return Refusal(doc, taken.Select(id => doc.GetElement(id)).Where(e => e != null));
        }
    }
}
