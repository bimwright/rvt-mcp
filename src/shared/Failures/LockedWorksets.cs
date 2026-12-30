using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Failures
{
    /// <summary>
    /// The view and family worksets of a workshared model that were not editable when a transaction group started. When a commit
    /// in the group checks one out (renaming a view or a sheet does), rolling the group back undoes neither that edit
    /// nor what the group changed before it, although Revit reports the rollback as done. So a workset that is editable after the
    /// rollback and was not before shows that the model has changed, also when nothing was deleted.
    /// Reads the open model only; the central model is not asked.
    /// </summary>
    internal sealed class LockedWorksets
    {
        private readonly Document _doc;
        private readonly HashSet<int> _ids;

        internal LockedWorksets(Document doc)
        {
            _doc = doc;
            _ids = new HashSet<int>(!doc.IsWorkshared ? Enumerable.Empty<int>()
                : ViewsAndFamilies(doc).Where(w => !w.IsEditable).Select(w => w.Id.IntegerValue));
        }

        /// <summary>The names of the worksets checked out since. Read after the group rolled back.</summary>
        internal List<string> CheckedOut() => _ids.Count == 0 || !_doc.IsValidObject ? new List<string>()
            : ViewsAndFamilies(_doc).Where(w => w.IsEditable && _ids.Contains(w.Id.IntegerValue)).Select(w => w.Name).ToList();

        private static IEnumerable<Workset> ViewsAndFamilies(Document doc) => new FilteredWorksetCollector(doc)
            .Where(w => w.Kind == WorksetKind.ViewWorkset || w.Kind == WorksetKind.FamilyWorkset);
    }
}
