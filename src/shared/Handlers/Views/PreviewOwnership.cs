using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// What the user owned in a workshared model before a preview. Editing borrows an element from the central model
    /// and a rollback does not return it. Without worksharing everything counts as owned and nothing is borrowed.
    /// </summary>
    internal sealed class PreviewOwnership
    {
        private readonly Document _doc;
        private readonly HashSet<long> _ownedBefore;

        internal PreviewOwnership(Document doc)
        {
            _doc = doc;
            if (doc.IsWorkshared) _ownedBefore = new HashSet<long>(OwnedIds());
        }

        internal bool Owns(ElementId id) => _ownedBefore == null || _ownedBefore.Contains(RevitCompat.GetId(id));

        /// <summary>The elements the user does not own, with who holds each. Missing ids are left to the command to report.</summary>
        internal List<PreviewRules.UnownedElement> NotOwned(IEnumerable<long> ids) => ids
            .Where(id => !Owns(RevitCompat.ToElementId(id)) && _doc.GetElement(RevitCompat.ToElementId(id)) != null)
            .Select(id => new PreviewRules.UnownedElement(id, HolderOf(RevitCompat.ToElementId(id))))
            .ToList();

        /// <summary>Elements the preview left borrowed; null when the model is not workshared.</summary>
        internal List<long> Borrowed() => _ownedBefore == null ? null : PreviewRules.NewlyOwned(_ownedBefore, OwnedIds());

        private string HolderOf(ElementId id)
        {
            if (WorksharingUtils.GetCheckoutStatus(_doc, id) != CheckoutStatus.OwnedByOtherUser) return null;
            var owner = WorksharingUtils.GetWorksharingTooltipInfo(_doc, id).Owner;
            return string.IsNullOrWhiteSpace(owner) ? "another user" : owner;
        }

        private IEnumerable<long> OwnedIds() =>
            new FilteredElementCollector(_doc).WhereElementIsNotElementType().ToElementIds()
                .Where(id => WorksharingUtils.GetCheckoutStatus(_doc, id) == CheckoutStatus.OwnedByCurrentUser)
                .Select(RevitCompat.GetId);
    }
}
