namespace RvtMcp.Plugin.Reports.Navigation
{
    /// <summary>Host-free mirror of Revit's CategoryType values that decide whether an element can be shown in a view.</summary>
    public enum ReportElementCategoryKind
    {
        Other = 0,
        Model = 1,
        Annotation = 2,
        AnalyticalModel = 3,
        Internal = 4
    }

    /// <summary>
    /// Decides whether a resolved Revit element has graphics that a report link or Quick Preview can select and show.
    /// Groups and assemblies carry CategoryType.Internal in Revit even though they have model/view graphics;
    /// analytical elements carry CategoryType.AnalyticalModel. Non-graphic internal objects (materials, phases,
    /// project info) stay rejected so clicks fail fast instead of scanning closed views.
    /// </summary>
    public static class ReportElementGraphics
    {
        public const int MaxExpandedInstancesPerType = 5000;

        public static bool CanDisplay(bool isElementType, bool isView, bool isGroup, bool isAssembly, ReportElementCategoryKind categoryKind)
        {
            if (isElementType || isView) return false;
            if (isGroup || isAssembly) return true;
            return categoryKind == ReportElementCategoryKind.Model
                || categoryKind == ReportElementCategoryKind.Annotation
                || categoryKind == ReportElementCategoryKind.AnalyticalModel;
        }

        /// <summary>
        /// An ElementType has no graphics of its own, so clicking one expands to its placed graphic instances
        /// (equivalent to "Select All Instances in Entire Project"). ViewFamilyType is excluded so a click never
        /// picks an arbitrary view to activate.
        /// </summary>
        public static bool CanExpandType(bool isElementType, bool isViewFamilyType) =>
            isElementType && !isViewFamilyType;

        /// <summary>
        /// When no element yields a model bounding-box probe, closed-view fallback is only useful if at least
        /// one graphic target is not view-specific (view-specific annotations/details only exist in their owner view).
        /// </summary>
        public static bool ShouldSearchClosedViewsWithoutProbes(int probeCount, bool hasNonViewSpecificGraphic) =>
            probeCount == 0 && hasNonViewSpecificGraphic;
    }
}
