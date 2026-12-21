using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Navigation;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Revit
{
    /// <summary>
    /// SPEC section 9, steps 1–9, on the Revit UI thread. Opens no transaction and edits no view. ShowElements only
    /// gets elements already visible in the active view: given anything else, Revit picks its own view or asks the user.
    /// </summary>
    internal static class ElementNavigator
    {
        // Cheap ranking looks at this many elements; the real visibility check uses all of them.
        private const int RankedElements = 50;
        private const int MaxDiagnosticElements = 10;

        internal static ReportNavigationResult Navigate(UIApplication app, ReportNavigationRequest request)
        {
            var uidoc = app?.ActiveUIDocument;
            var doc = uidoc?.Document;
            var activeBefore = uidoc?.ActiveView;
            var docTitle = doc?.Title;
            if (doc == null || request == null || !ReportDocumentMatch.Matches(request.Document, DocumentMatcher.Identify(doc)))
                return Result(ReportNavigationOutcome.NotMatched, activeBefore: activeBefore, docTitle: docTitle);

            var targets = request.Elements ?? (IReadOnlyList<ReportElement>)new ReportElement[0];
            var found = new List<Element>();
            var missingTargets = new List<ReportElement>();
            var seen = new HashSet<ElementId>();
            var missing = 0;
            foreach (var target in targets)
            {
                // unique_id only: the same element id in another copy of the model can be a different element.
                var element = string.IsNullOrEmpty(target?.UniqueId) ? null : doc.GetElement(target.UniqueId);
                if (element == null)
                {
                    missing++;
                    if (missingTargets.Count < MaxDiagnosticElements && target != null) missingTargets.Add(target);
                }
                else if (seen.Add(element.Id)) found.Add(element);
            }
            if (found.Count == 0)
                return Result(ReportNavigationOutcome.ElementsGone, missing: missing, activeBefore: activeBefore, docTitle: docTitle,
                    diagnostics: BuildDiagnostics(doc, activeBefore, found, missingTargets));

            var linkedView = found.OfType<View>().FirstOrDefault(CanActivate);
            if (linkedView != null)
            {
                var clock = Stopwatch.StartNew();
                if (uidoc.ActiveView?.Id != linkedView.Id) uidoc.ActiveView = linkedView;
                App.DebugLog("Reports navigation " + request.TraceId + ": active_view_ms="
                    + clock.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture));
                return Result(ReportNavigationOutcome.ViewActivated, view: linkedView, activeBefore: activeBefore, docTitle: docTitle);
            }

            var graphic = ExpandGraphicTargets(doc, found, out var expandedFromTypeIds, out var typeCounts, out var typeTruncated);
            if (graphic.Count == 0)
                return Result(ReportNavigationOutcome.NoGraphics, missing: missing, activeBefore: activeBefore, docTitle: docTitle,
                    diagnostics: BuildDiagnostics(doc, activeBefore, found, missingTargets, typeCounts));
            var ids = graphic.Select(e => e.Id).ToList();

            var active = uidoc.ActiveView;
            var choice = Choose(doc, uidoc, active, request.ViewHint, graphic, ids);
            if (choice == null)
                return Result(ReportNavigationOutcome.NoViewFound, missing: missing, activeBefore: activeBefore, docTitle: docTitle,
                    diagnostics: BuildDiagnostics(doc, activeBefore, found, missingTargets, typeCounts),
                    expandedFromTypeIds: expandedFromTypeIds, typeTruncated: typeTruncated);

            if (active == null || choice.View.Id != active.Id) uidoc.ActiveView = choice.View;
            uidoc.Selection.SetElementIds(ids);
            // Zoom only when the chosen view really is active, so Revit never searches views on its own.
            if (uidoc.ActiveView?.Id == choice.View.Id)
                FocusElements(doc, uidoc, choice.View, choice.Visible, request.ZoomFactor);
            var includeDiagnostics = missing > 0 || expandedFromTypeIds.Count > 0 || graphic.Count < found.Count
                || graphic.Any(e => e is Group || e is AssemblyInstance || SafeHasParentContainer(e));
            return Result(ReportNavigationOutcome.Selected, ids.Count, missing, choice.View, activeBefore, docTitle,
                includeDiagnostics ? BuildDiagnostics(doc, choice.View, found, missingTargets, typeCounts) : null,
                expandedFromTypeIds: expandedFromTypeIds, typeTruncated: typeTruncated);
        }

        /// <summary>
        /// Toggles Temporary Hide/Isolate for a report's changed elements in the active view.
        /// Uses a single Transaction outside McpChangeTracker so report change capture is unaffected.
        /// </summary>
        internal static ReportQuickPreviewResult ToggleQuickPreview(UIApplication app, ReportQuickPreviewRequest request)
        {
            var uidoc = app?.ActiveUIDocument;
            var doc = uidoc?.Document;
            var activeView = uidoc?.ActiveView;
            var docTitle = doc?.Title;
            if (doc == null || activeView == null || request == null)
                return PreviewResult(ReportQuickPreviewOutcome.NotMatched, request?.ReportId, docTitle: docTitle);

            if (request.RestoreOnly)
            {
                if (!activeView.IsTemporaryHideIsolateActive())
                    return PreviewResult(ReportQuickPreviewOutcome.Restored, null, view: activeView, isActive: false, docTitle: docTitle);
                if (doc.IsReadOnly || doc.IsModifiable)
                    return PreviewResult(ReportQuickPreviewOutcome.Failed, request.ReportId, view: activeView, isActive: true, docTitle: docTitle,
                        error: doc.IsReadOnly ? "document_read_only" : "document_modifiable");
                using (var tx = new Transaction(doc, "BIMwright: Restore view"))
                {
                    tx.Start();
                    activeView.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                    if (tx.Commit() != TransactionStatus.Committed)
                        return PreviewResult(ReportQuickPreviewOutcome.Failed, request.ReportId, view: activeView, isActive: activeView.IsTemporaryHideIsolateActive(),
                            docTitle: docTitle, error: "transaction_not_committed");
                }
                try { uidoc.Selection.SetElementIds(new List<ElementId>()); } catch { }
                return PreviewResult(ReportQuickPreviewOutcome.Restored, null, view: activeView, isActive: false, docTitle: docTitle);
            }

            if (!ReportDocumentMatch.Matches(request.Document, DocumentMatcher.Identify(doc)))
                return PreviewResult(ReportQuickPreviewOutcome.NotMatched, request.ReportId, docTitle: docTitle);

            if (!CanTemporaryIsolate(activeView))
                return PreviewResult(ReportQuickPreviewOutcome.UnsupportedView, request.ReportId, view: activeView, isActive: false, docTitle: docTitle);

            var targets = request.Elements ?? (IReadOnlyList<ReportElement>)new ReportElement[0];
            var found = new List<Element>();
            var seen = new HashSet<ElementId>();
            var missing = 0;
            foreach (var target in targets)
            {
                var element = string.IsNullOrEmpty(target?.UniqueId) ? null : doc.GetElement(target.UniqueId);
                if (element == null) missing++;
                else if (seen.Add(element.Id)) found.Add(element);
            }
            var graphic = ExpandGraphicTargets(doc, found, out _, out _, out _);
            if (graphic.Count == 0)
                return PreviewResult(ReportQuickPreviewOutcome.NoVisibleElements, request.ReportId, missing: missing, view: activeView,
                    isActive: activeView.IsTemporaryHideIsolateActive(), targetCount: targets.Count, docTitle: docTitle);

            if (doc.IsReadOnly || doc.IsModifiable)
                return PreviewResult(ReportQuickPreviewOutcome.Failed, request.ReportId, view: activeView, isActive: activeView.IsTemporaryHideIsolateActive(),
                    targetCount: targets.Count, docTitle: docTitle, error: doc.IsReadOnly ? "document_read_only" : "document_modifiable");

            // Revit's IsolateElementsTemporary requires every member of a group (including nested groups) or assembly;
            // passing only the container ID leaves the isolated view blank or incomplete.
            var ids = ExpandContainerMembers(doc, graphic);
            using (var tx = new Transaction(doc, "BIMwright: Preview report changes"))
            {
                tx.Start();
                var wasIsolated = activeView.IsTemporaryHideIsolateActive();
                if (wasIsolated)
                {
                    activeView.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                    doc.Regenerate();
                }
                var visible = Visible(doc, activeView, ids);
                if (visible.Count == 0)
                {
                    tx.RollBack();
                    return PreviewResult(ReportQuickPreviewOutcome.NoVisibleElements, request.ReportId, missing: missing, view: activeView,
                        isActive: wasIsolated, targetCount: targets.Count, expandedCount: ids.Count, docTitle: docTitle);
                }
                activeView.IsolateElementsTemporary(visible);
                if (tx.Commit() != TransactionStatus.Committed)
                    return PreviewResult(ReportQuickPreviewOutcome.Failed, request.ReportId, view: activeView, isActive: wasIsolated,
                        targetCount: targets.Count, expandedCount: ids.Count, docTitle: docTitle, error: "transaction_not_committed");

                uidoc.Selection.SetElementIds(visible);
                FocusElements(doc, uidoc, activeView, visible, request.ZoomFactor);
                return PreviewResult(ReportQuickPreviewOutcome.Isolated, request.ReportId, visible.Count, missing, activeView, isActive: true,
                    targetCount: targets.Count, expandedCount: ids.Count, docTitle: docTitle);
            }
        }

        /// <summary>
        /// Frames <paramref name="visible"/> in <paramref name="view"/> at an absolute zoom level derived from
        /// the elements' union bounding box and <paramref name="zoomFactor"/>. Falls back to <c>ShowElements</c>
        /// (without relative <c>UIView.Zoom</c>) for perspective 3D, sheets, schedules, or elements without bounds.
        /// </summary>
        internal static void FocusElements(Document doc, UIDocument uidoc, View view, ICollection<ElementId> visible, double zoomFactor)
        {
            if (doc == null || uidoc == null || view == null || visible == null || visible.Count == 0)
                return;
            if (TryZoomAbsolute(doc, uidoc, view, visible, zoomFactor))
                return;
            try { uidoc.ShowElements(visible); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { }
        }

        private static bool TryZoomAbsolute(Document doc, UIDocument uidoc, View view, ICollection<ElementId> visible, double zoomFactor)
        {
            if (view is View3D view3D && view3D.IsPerspective) return false;
            if (view is ViewSchedule || view is ViewSheet) return false;

            UIView uiView;
            try { uiView = uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
            if (uiView == null) return false;

            XYZ right, up, dir;
            try
            {
                right = view.RightDirection;
                up = view.UpDirection;
                dir = view.ViewDirection;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
            if (right == null || up == null || dir == null || right.GetLength() < 1e-6 || up.GetLength() < 1e-6 || dir.GetLength() < 1e-6)
                return false;
            right = right.Normalize();
            up = up.Normalize();
            dir = dir.Normalize();

            double minR = double.PositiveInfinity, maxR = double.NegativeInfinity;
            double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
            double minD = double.PositiveInfinity, maxD = double.NegativeInfinity;
            var any = false;

            foreach (var id in visible)
            {
                var element = doc.GetElement(id);
                if (element == null) continue;
                if (TryAccumulateProjectedBounds(doc, view, element, right, up, dir,
                    ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD))
                    any = true;
            }
            if (!any) return false;

            if (!ReportLinkZoom.TryComputeCorners(
                minR, maxR, minU, maxU, minD, maxD,
                right.X, right.Y, right.Z,
                up.X, up.Y, up.Z,
                dir.X, dir.Y, dir.Z,
                zoomFactor,
                out var c1X, out var c1Y, out var c1Z,
                out var c2X, out var c2Y, out var c2Z))
                return false;

            try
            {
                uiView.ZoomAndCenterRectangle(new XYZ(c1X, c1Y, c1Z), new XYZ(c2X, c2Y, c2Z));
                return true;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
        }

        private static bool TryAccumulateProjectedBounds(Document doc, View view, Element element, XYZ right, XYZ up, XYZ dir,
            ref double minR, ref double maxR, ref double minU, ref double maxU, ref double minD, ref double maxD)
        {
            if (TryGetBoundingBox(element, view, out var viewBox))
            {
                AccumulateBox(viewBox, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
                return true;
            }
            if (TryGetBoundingBox(element, null, out var modelBox))
            {
                AccumulateBox(modelBox, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
                return true;
            }
            if (element is Grid grid && TryGetGridExtents(grid, out var gMin, out var gMax))
            {
                AccumulateMinMax(gMin, gMax, null, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
                return true;
            }
            if (element is Group || element is AssemblyInstance)
            {
                var anyMember = false;
                var memberIds = ExpandContainerMembers(doc, new[] { element });
                var count = 0;
                foreach (var memberId in memberIds)
                {
                    if (memberId == element.Id) continue;
                    if (++count > 200) break;
                    var member = doc.GetElement(memberId);
                    if (member == null) continue;
                    if (TryGetBoundingBox(member, view, out var mViewBox))
                    {
                        AccumulateBox(mViewBox, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
                        anyMember = true;
                    }
                    else if (TryGetBoundingBox(member, null, out var mModelBox))
                    {
                        AccumulateBox(mModelBox, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
                        anyMember = true;
                    }
                }
                if (anyMember) return true;
                if (element is AssemblyInstance assembly && TryGetAssemblyCenter(assembly, out var center))
                {
                    AccumulatePoint(center, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
                    return true;
                }
            }
            return false;
        }

        private static bool TryGetBoundingBox(Element element, View view, out BoundingBoxXYZ box)
        {
            box = null;
            try { box = element.get_BoundingBox(view); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
            return box != null && IsFinitePoint(box.Min) && IsFinitePoint(box.Max);
        }

        private static bool TryGetGridExtents(Grid grid, out XYZ min, out XYZ max)
        {
            min = max = null;
            try
            {
                var outline = grid.GetExtents();
                if (outline == null || outline.IsEmpty || !IsFinitePoint(outline.MinimumPoint) || !IsFinitePoint(outline.MaximumPoint))
                    return false;
                min = outline.MinimumPoint;
                max = outline.MaximumPoint;
                return true;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
        }

        private static bool TryGetAssemblyCenter(AssemblyInstance assembly, out XYZ center)
        {
            center = null;
            try
            {
                center = assembly.GetCenter();
                return IsFinitePoint(center);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
        }

        private static void AccumulateBox(BoundingBoxXYZ box, XYZ right, XYZ up, XYZ dir,
            ref double minR, ref double maxR, ref double minU, ref double maxU, ref double minD, ref double maxD)
        {
            var transform = box.Transform != null && !box.Transform.IsIdentity ? box.Transform : null;
            AccumulateMinMax(box.Min, box.Max, transform, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
        }

        private static void AccumulateMinMax(XYZ min, XYZ max, Transform transform, XYZ right, XYZ up, XYZ dir,
            ref double minR, ref double maxR, ref double minU, ref double maxU, ref double minD, ref double maxD)
        {
            var xs = new[] { min.X, max.X };
            var ys = new[] { min.Y, max.Y };
            var zs = new[] { min.Z, max.Z };
            foreach (var x in xs)
                foreach (var y in ys)
                    foreach (var z in zs)
                    {
                        var pt = new XYZ(x, y, z);
                        if (transform != null) pt = transform.OfPoint(pt);
                        if (!IsFinitePoint(pt)) continue;
                        AccumulatePoint(pt, right, up, dir, ref minR, ref maxR, ref minU, ref maxU, ref minD, ref maxD);
                    }
        }

        private static void AccumulatePoint(XYZ pt, XYZ right, XYZ up, XYZ dir,
            ref double minR, ref double maxR, ref double minU, ref double maxU, ref double minD, ref double maxD)
        {
            var r = pt.DotProduct(right);
            var u = pt.DotProduct(up);
            var d = pt.DotProduct(dir);
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (d < minD) minD = d;
            if (d > maxD) maxD = d;
        }

        private static bool IsFinitePoint(XYZ pt) =>
            pt != null
            && !double.IsNaN(pt.X) && !double.IsInfinity(pt.X)
            && !double.IsNaN(pt.Y) && !double.IsInfinity(pt.Y)
            && !double.IsNaN(pt.Z) && !double.IsInfinity(pt.Z);

        private static bool TryGetModelExtents(Document doc, Element element, out XYZ min, out XYZ max)
        {
            min = max = null;
            if (TryGetBoundingBox(element, null, out var box))
                return TryWorldMinMax(box, out min, out max);
            if (element is Grid grid && TryGetGridExtents(grid, out min, out max))
                return true;
            if (element is Group || element is AssemblyInstance)
            {
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
                var any = false;
                var memberIds = ExpandContainerMembers(doc, new[] { element });
                var count = 0;
                foreach (var memberId in memberIds)
                {
                    if (memberId == element.Id) continue;
                    if (++count > 100) break;
                    var member = doc.GetElement(memberId);
                    if (member == null || !TryGetBoundingBox(member, null, out var mBox)) continue;
                    if (!TryWorldMinMax(mBox, out var mMin, out var mMax)) continue;
                    if (mMin.X < minX) minX = mMin.X; if (mMin.Y < minY) minY = mMin.Y; if (mMin.Z < minZ) minZ = mMin.Z;
                    if (mMax.X > maxX) maxX = mMax.X; if (mMax.Y > maxY) maxY = mMax.Y; if (mMax.Z > maxZ) maxZ = mMax.Z;
                    any = true;
                }
                if (any)
                {
                    min = new XYZ(minX, minY, minZ);
                    max = new XYZ(maxX, maxY, maxZ);
                    return true;
                }
                if (element is AssemblyInstance assembly && TryGetAssemblyCenter(assembly, out var center))
                {
                    min = center;
                    max = center;
                    return true;
                }
            }
            return false;
        }

        private static bool TryWorldMinMax(BoundingBoxXYZ box, out XYZ min, out XYZ max)
        {
            min = max = null;
            if (box == null || !IsFinitePoint(box.Min) || !IsFinitePoint(box.Max)) return false;
            var transform = box.Transform != null && !box.Transform.IsIdentity ? box.Transform : null;
            if (transform == null)
            {
                min = new XYZ(Math.Min(box.Min.X, box.Max.X), Math.Min(box.Min.Y, box.Max.Y), Math.Min(box.Min.Z, box.Max.Z));
                max = new XYZ(Math.Max(box.Min.X, box.Max.X), Math.Max(box.Min.Y, box.Max.Y), Math.Max(box.Min.Z, box.Max.Z));
                return true;
            }
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            foreach (var x in new[] { box.Min.X, box.Max.X })
                foreach (var y in new[] { box.Min.Y, box.Max.Y })
                    foreach (var z in new[] { box.Min.Z, box.Max.Z })
                    {
                        var pt = transform.OfPoint(new XYZ(x, y, z));
                        if (!IsFinitePoint(pt)) return false;
                        if (pt.X < minX) minX = pt.X; if (pt.Y < minY) minY = pt.Y; if (pt.Z < minZ) minZ = pt.Z;
                        if (pt.X > maxX) maxX = pt.X; if (pt.Y > maxY) maxY = pt.Y; if (pt.Z > maxZ) maxZ = pt.Z;
                    }
            min = new XYZ(minX, minY, minZ);
            max = new XYZ(maxX, maxY, maxZ);
            return true;
        }

        private static bool SafeViewSpecific(Element element)
        {
            try { return element.ViewSpecific; }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
        }

        private static bool SafeHasParentContainer(Element element)
        {
            try
            {
                if (element.GroupId != null && element.GroupId != ElementId.InvalidElementId) return true;
                if (element.AssemblyInstanceId != null && element.AssemblyInstanceId != ElementId.InvalidElementId) return true;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { }
            return false;
        }

        private static bool CanTemporaryIsolate(View view) =>
            view != null && !view.IsTemplate && !(view is ViewSchedule) && !(view is ViewSheet)
            && view.ViewType != ViewType.Undefined && view.ViewType != ViewType.Internal
            && view.ViewType != ViewType.ProjectBrowser && view.ViewType != ViewType.SystemBrowser
            && view.ViewType != ViewType.Legend;

        /// <summary>Step 6: view hint, active view, the open view showing most, owner views of view-specific elements, then closed views.</summary>
        private static Choice Choose(Document doc, UIDocument uidoc, View active, ReportView hint, List<Element> graphic, List<ElementId> ids)
        {
            var hintView = string.IsNullOrEmpty(hint?.UniqueId) ? null : doc.GetElement(hint.UniqueId) as View;
            foreach (var view in new[] { CanActivate(hintView) ? hintView : null, active })
            {
                var visible = Visible(doc, view, ids);
                if (visible.Count > 0) return new Choice(view, visible);
            }

            var open = uidoc.GetOpenUIViews().Select(v => v.ViewId).ToList();
            Choice best = null;
            foreach (var id in open)
            {
                if (active != null && id == active.Id) continue;
                var view = doc.GetElement(id) as View;
                var visible = Visible(doc, view, ids);
                if (visible.Count > (best?.Visible.Count ?? 0)) best = new Choice(view, visible);
            }
            if (best != null) return best;

            // Tags, text and dimensions show only in the view that owns them.
            foreach (var ownerId in graphic.Where(e => e.ViewSpecific).Select(e => e.OwnerViewId).Distinct())
            {
                var view = doc.GetElement(ownerId) as View;
                if (!CanActivate(view)) continue;
                var visible = Visible(doc, view, ids);
                if (visible.Count > 0) return new Choice(view, visible);
            }

            return ChooseClosed(doc, new HashSet<ElementId>(open), graphic, ids);
        }

        /// <summary>Step 6.4: rank closed views with cheap checks, then spend the time budget on real visibility checks.</summary>
        private static Choice ChooseClosed(Document doc, HashSet<ElementId> open, List<Element> graphic, List<ElementId> ids)
        {
            var probes = graphic.Take(RankedElements).Select(e => Probe.Of(doc, e)).Where(p => p != null).ToList();
            var unprobedFallback = false;
            if (probes.Count == 0)
            {
                var hasNonViewSpecific = graphic.Any(e => !SafeViewSpecific(e));
                if (!ReportElementGraphics.ShouldSearchClosedViewsWithoutProbes(probes.Count, hasNonViewSpecific))
                    return null;
                unprobedFallback = true;
            }
            var nonViewSpecific = unprobedFallback ? graphic.Where(e => !SafeViewSpecific(e)).Take(RankedElements).ToList() : null;
            var levels = unprobedFallback ? null
                : new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation).ToList();
            var views = new Dictionary<long, View>();
            var candidates = new List<ViewCandidate>();
            foreach (var view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (view.IsTemplate || open.Contains(view.Id)) continue;
                var kind = KindOf(view);
                if (kind == null) continue;
                int inside;
                try
                {
                    if (unprobedFallback)
                    {
                        inside = nonViewSpecific.Count(e => !IsHiddenByCategoryOrElement(view, e));
                    }
                    else
                    {
                        var range = kind == ViewCandidateKind.Plan ? PlanRange((ViewPlan)view, levels) : null;
                        inside = probes.Count(p => Inside(view, kind.Value, p, range));
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { continue; }
                if (inside == 0) continue;
                var id = RevitCompat.GetId(view.Id);
                views[id] = view;
                candidates.Add(new ViewCandidate(id, kind.Value, inside, CropArea(view)));
            }

            ICollection<ElementId> visible = null;
            var clock = Stopwatch.StartNew();
            var hit = ViewSearch.FindFirst(ViewSearch.Order(candidates), c =>
            {
                visible = Visible(doc, views[c.Id], ids);
                return visible.Count > 0;
            }, () => clock.Elapsed, ViewSearch.Budget);
            return hit == null ? null : new Choice(views[hit.Id], visible);
        }

        private static bool IsHiddenByCategoryOrElement(View view, Element element)
        {
            Category cat = null;
            try { cat = element.Category; } catch (Autodesk.Revit.Exceptions.ApplicationException) { }
            if (cat != null && CategoryHidden(view, cat.Id)) return true;
            try { return element.IsHidden(view); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
        }

        private static ViewCandidateKind? KindOf(View view)
        {
            switch (view.ViewType)
            {
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                    return view is ViewPlan ? ViewCandidateKind.Plan : (ViewCandidateKind?)null;
                case ViewType.ThreeD:
                    return view is View3D view3D && !view3D.IsPerspective && view.Name.StartsWith("{3D", StringComparison.Ordinal)
                        ? ViewCandidateKind.Default3D : (ViewCandidateKind?)null;
                case ViewType.Section:
                case ViewType.Elevation:
                    return ViewCandidateKind.SectionOrElevation;
                default:
                    return null;
            }
        }

        private static bool Inside(View view, ViewCandidateKind kind, Probe probe, ZRange range)
        {
            if (!InCrop(view, kind, probe.Center)) return false;
            if (range != null && (probe.MaxZ < range.Low || probe.MinZ > range.High)) return false;
            if (probe.CategoryId != null && CategoryHidden(view, probe.CategoryId)) return false;
            return !probe.Element.IsHidden(view);
        }

        /// <summary>Plans and sections test the crop in the view plane; the default 3D view tests its section box.</summary>
        private static bool InCrop(View view, ViewCandidateKind kind, XYZ point)
        {
            if (kind == ViewCandidateKind.Default3D)
            {
                var view3D = (View3D)view;
                if (!view3D.IsSectionBoxActive) return true;
                var box3D = view3D.GetSectionBox();
                var p = box3D.Transform.Inverse.OfPoint(point);
                return Between(p.X, box3D.Min.X, box3D.Max.X) && Between(p.Y, box3D.Min.Y, box3D.Max.Y) && Between(p.Z, box3D.Min.Z, box3D.Max.Z);
            }
            if (!view.CropBoxActive) return true;
            var box = view.CropBox;
            var local = box.Transform.Inverse.OfPoint(point);
            return Between(local.X, box.Min.X, box.Max.X) && Between(local.Y, box.Min.Y, box.Max.Y);
        }

        private static bool Between(double value, double min, double max) => value >= min && value <= max;

        private static bool CategoryHidden(View view, ElementId categoryId)
        {
            try { return view.GetCategoryHidden(categoryId); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
        }

        /// <summary>
        /// Heights a plan can show, from its view range. Ceiling plans look up, so the range spans every plane;
        /// an unlimited plane leaves its side open. Levels are compared by elevation, not id: an MEP element has
        /// no level id and often shows in the plan of a level other than its reference level.
        /// </summary>
        private static ZRange PlanRange(ViewPlan plan, List<Level> levels)
        {
            PlanViewRange range;
            try { range = plan.GetViewRange(); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return null; }
            var top = Plane(plan, range, PlanViewPlane.TopClipPlane, levels);
            var cut = Plane(plan, range, PlanViewPlane.CutPlane, levels);
            var bottom = Plane(plan, range, PlanViewPlane.BottomClipPlane, levels);
            var depth = Plane(plan, range, PlanViewPlane.ViewDepthPlane, levels);
            var finite = new[] { top, cut, bottom, depth }.Where(z => z.HasValue).Select(z => z.Value).ToList();
            if (finite.Count == 0) return null;
            return new ZRange
            {
                Low = depth == null || bottom == null ? double.NegativeInfinity : finite.Min(),
                High = top == null ? double.PositiveInfinity : finite.Max()
            };
        }

        private static double? Plane(ViewPlan plan, PlanViewRange range, PlanViewPlane which, List<Level> levels)
        {
            var id = range.GetLevelId(which);
            if (id == null || id == PlanViewRange.Unlimited) return null;
            var current = plan.GenLevel;
            Level level;
            if (id == PlanViewRange.Current) level = current;
            else if (id == PlanViewRange.LevelAbove)
                level = current == null ? null : levels.FirstOrDefault(l => l.ProjectElevation > current.ProjectElevation + 1e-6);
            else if (id == PlanViewRange.LevelBelow)
                level = current == null ? null : levels.LastOrDefault(l => l.ProjectElevation < current.ProjectElevation - 1e-6);
            else level = plan.Document.GetElement(id) as Level;
            return level == null ? (double?)null : level.ProjectElevation + range.GetOffset(which);
        }

        private static double CropArea(View view)
        {
            if (view is View3D || !view.CropBoxActive) return double.PositiveInfinity;
            var box = view.CropBox;
            return (box.Max.X - box.Min.X) * (box.Max.Y - box.Min.Y);
        }

        private static ICollection<ElementId> Visible(Document doc, View view, ICollection<ElementId> ids)
        {
            if (view == null || view.IsTemplate || ids.Count == 0) return new List<ElementId>();
            try { return new FilteredElementCollector(doc, view.Id).WherePasses(new ElementIdSetFilter(ids)).ToElementIds(); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { return new List<ElementId>(); } // e.g. schedules have no element collector
        }

        private static bool IsGraphic(Element element)
        {
            if (element == null) return false;
            Category category = null;
            try { category = element.Category; }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { }
            return ReportElementGraphics.CanDisplay(
                element is ElementType,
                element is View,
                element is Group,
                element is AssemblyInstance,
                MapCategoryKind(category));
        }

        private static ReportElementCategoryKind MapCategoryKind(Category category)
        {
            if (category == null) return ReportElementCategoryKind.Other;
            switch (category.CategoryType)
            {
                case CategoryType.Model: return ReportElementCategoryKind.Model;
                case CategoryType.Annotation: return ReportElementCategoryKind.Annotation;
                case CategoryType.AnalyticalModel: return ReportElementCategoryKind.AnalyticalModel;
                case CategoryType.Internal: return ReportElementCategoryKind.Internal;
                default: return ReportElementCategoryKind.Other;
            }
        }

        private static List<Element> ExpandGraphicTargets(Document doc, List<Element> found,
            out List<long> expandedFromTypeIds, out Dictionary<ElementId, int> typeInstanceCounts, out bool truncated)
        {
            var graphic = new List<Element>();
            var seenGraphic = new HashSet<ElementId>();
            expandedFromTypeIds = new List<long>();
            typeInstanceCounts = new Dictionary<ElementId, int>();
            truncated = false;
            foreach (var element in found)
            {
                if (element == null) continue;
                if (IsGraphic(element))
                {
                    if (seenGraphic.Add(element.Id)) graphic.Add(element);
                    continue;
                }
                if (element is ElementType elementType && ReportElementGraphics.CanExpandType(true, elementType is ViewFamilyType))
                {
                    var instances = FindPlacedInstancesOfType(doc, elementType, ReportElementGraphics.MaxExpandedInstancesPerType, out var hitCap);
                    typeInstanceCounts[elementType.Id] = instances.Count;
                    if (hitCap) truncated = true;
                    if (instances.Count > 0)
                    {
                        expandedFromTypeIds.Add(RevitCompat.GetId(elementType.Id));
                        foreach (var instance in instances)
                            if (seenGraphic.Add(instance.Id)) graphic.Add(instance);
                    }
                }
            }
            return graphic;
        }

        private static List<Element> FindPlacedInstancesOfType(Document doc, ElementType elementType, int limit, out bool truncated)
        {
            var list = new List<Element>();
            truncated = false;
            try
            {
                if (elementType is GroupType groupType)
                {
                    foreach (Group group in groupType.Groups)
                    {
                        if (!IsGraphic(group)) continue;
                        if (list.Count >= limit) { truncated = true; break; }
                        list.Add(group);
                    }
                    return list;
                }

                Category cat = null;
                try { cat = elementType.Category; } catch (Autodesk.Revit.Exceptions.ApplicationException) { }

                if (elementType is FamilySymbol symbol && cat != null && cat.CategoryType == CategoryType.Model)
                {
                    foreach (var elem in new FilteredElementCollector(doc).WherePasses(new FamilyInstanceFilter(doc, symbol.Id)))
                    {
                        if (!IsGraphic(elem)) continue;
                        if (list.Count >= limit) { truncated = true; break; }
                        list.Add(elem);
                    }
                    return list;
                }

                var collector = cat != null
                    ? new FilteredElementCollector(doc).OfCategoryId(cat.Id).WhereElementIsNotElementType()
                    : new FilteredElementCollector(doc).WhereElementIsNotElementType();
                var targetTypeId = elementType.Id;
                foreach (var elem in collector)
                {
                    ElementId elemTypeId;
                    try { elemTypeId = elem.GetTypeId(); }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { continue; }
                    if (elemTypeId != targetTypeId || !IsGraphic(elem)) continue;
                    if (list.Count >= limit) { truncated = true; break; }
                    list.Add(elem);
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { }
            return list;
        }

        private static List<ElementId> ExpandContainerMembers(Document doc, IEnumerable<Element> elements)
        {
            var result = new List<ElementId>();
            var visited = new HashSet<ElementId>();
            var pending = new Queue<Element>();
            foreach (var element in elements)
            {
                if (element == null || !visited.Add(element.Id)) continue;
                result.Add(element.Id);
                if (element is Group || element is AssemblyInstance) pending.Enqueue(element);
            }
            while (pending.Count > 0)
            {
                var current = pending.Dequeue();
                ICollection<ElementId> members = null;
                try
                {
                    if (current is Group group) members = group.GetMemberIds();
                    else if (current is AssemblyInstance assembly) members = assembly.GetMemberIds();
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { continue; }
                if (members == null) continue;
                foreach (var memberId in members)
                {
                    if (memberId == null || memberId == ElementId.InvalidElementId || !visited.Add(memberId)) continue;
                    result.Add(memberId);
                    var member = doc.GetElement(memberId);
                    if (member is Group || member is AssemblyInstance) pending.Enqueue(member);
                }
            }
            return result;
        }

        private static IReadOnlyList<ReportElementDiagnostic> BuildDiagnostics(Document doc, View view, List<Element> found,
            List<ReportElement> missingTargets, Dictionary<ElementId, int> typeInstanceCounts = null)
        {
            var list = new List<ReportElementDiagnostic>();
            var visibleInView = new HashSet<ElementId>();
            if (view != null && found.Count > 0)
            {
                foreach (var id in Visible(doc, view, found.Take(MaxDiagnosticElements).Select(e => e.Id).ToList()))
                    visibleInView.Add(id);
            }
            foreach (var element in found)
            {
                if (list.Count >= MaxDiagnosticElements) break;
                Category cat = null;
                try { cat = element.Category; } catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                long? groupId = null;
                try { if (element.GroupId != null && element.GroupId != ElementId.InvalidElementId) groupId = RevitCompat.GetId(element.GroupId); }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                long? assemblyId = null;
                try { if (element.AssemblyInstanceId != null && element.AssemblyInstanceId != ElementId.InvalidElementId) assemblyId = RevitCompat.GetId(element.AssemblyInstanceId); }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                bool? viewSpecific = null;
                try { viewSpecific = element.ViewSpecific; } catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                int? placedInstances = null;
                if (typeInstanceCounts != null && typeInstanceCounts.TryGetValue(element.Id, out var count))
                    placedInstances = count;
                list.Add(new ReportElementDiagnostic
                {
                    Id = RevitCompat.GetId(element.Id),
                    Found = true,
                    ClrType = element.GetType().Name,
                    Category = cat?.Name,
                    CategoryType = cat?.CategoryType.ToString(),
                    GroupId = groupId,
                    AssemblyId = assemblyId,
                    ViewSpecific = viewSpecific,
                    Graphic = IsGraphic(element),
                    VisibleInActiveView = view == null ? (bool?)null : visibleInView.Contains(element.Id),
                    PlacedInstances = placedInstances
                });
            }
            foreach (var missing in missingTargets)
            {
                if (list.Count >= MaxDiagnosticElements) break;
                list.Add(new ReportElementDiagnostic
                {
                    Id = missing.Id,
                    Found = false,
                    Category = missing.Category
                });
            }
            return list.Count == 0 ? null : list;
        }

        private static bool CanActivate(View view) =>
            view != null && !view.IsTemplate && view.ViewType != ViewType.Undefined && view.ViewType != ViewType.Internal
            && view.ViewType != ViewType.ProjectBrowser && view.ViewType != ViewType.SystemBrowser;

        private static ReportNavigationResult Result(ReportNavigationOutcome outcome, int selected = 0, int missing = 0,
            View view = null, View activeBefore = null, string docTitle = null, IReadOnlyList<ReportElementDiagnostic> diagnostics = null, string error = null,
            IReadOnlyList<long> expandedFromTypeIds = null, bool typeTruncated = false) =>
            new ReportNavigationResult
            {
                Outcome = outcome, SelectedCount = selected, MissingCount = missing,
                ViewName = FormatViewName(view), ActiveViewBefore = FormatViewName(activeBefore), DocumentTitle = docTitle,
                ExpandedFromTypeIds = expandedFromTypeIds != null && expandedFromTypeIds.Count > 0 ? expandedFromTypeIds : null,
                TypeExpansionTruncated = typeTruncated,
                ElementDiagnostics = diagnostics, Error = error
            };

        private static ReportQuickPreviewResult PreviewResult(ReportQuickPreviewOutcome outcome, string reportId,
            int isolated = 0, int missing = 0, View view = null, bool isActive = false,
            int targetCount = 0, int expandedCount = 0, string docTitle = null, string error = null) =>
            new ReportQuickPreviewResult
            {
                Outcome = outcome, ReportId = isActive ? reportId : null, IsolatedCount = isolated, MissingCount = missing,
                TargetCount = targetCount, ExpandedCount = expandedCount, ViewName = FormatViewName(view), DocumentTitle = docTitle,
                IsActive = isActive, Error = error
            };

        private static string FormatViewName(View view) =>
            view == null ? null : view is ViewSheet sheet ? sheet.SheetNumber + " - " + sheet.Name : view.Name;

        private sealed class Choice
        {
            public Choice(View view, ICollection<ElementId> visible) { View = view; Visible = visible; }
            public View View { get; }
            public ICollection<ElementId> Visible { get; }
        }

        private sealed class ZRange
        {
            public double Low { get; set; }
            public double High { get; set; }
        }

        private sealed class Probe
        {
            public Element Element { get; private set; }
            public ElementId CategoryId { get; private set; }
            public XYZ Center { get; private set; }
            public double MinZ { get; private set; }
            public double MaxZ { get; private set; }

            /// <summary>Null for an element without a model bounding box, such as a view-specific annotation.</summary>
            public static Probe Of(Document doc, Element element)
            {
                if (!TryGetModelExtents(doc, element, out var min, out var max)) return null;
                Category cat = null;
                try { cat = element.Category; } catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                return new Probe
                {
                    Element = element, CategoryId = cat?.Id,
                    Center = (min + max) / 2, MinZ = min.Z, MaxZ = max.Z
                };
            }
        }
    }
}
