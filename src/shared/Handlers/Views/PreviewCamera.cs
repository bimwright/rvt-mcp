using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Exports one view several times in the same frame. The frame is a temporary crop around the included elements,
    /// or the view's own crop. The caller runs Export inside a transaction group and rolls it back.
    /// </summary>
    internal sealed class PreviewCamera
    {
        private const double FrameToleranceFeet = 0.1;
        // On paper, not in the model: 1/8 inch.
        private const double AnnotationMarginFeet = 0.125 / 12;

        private readonly Document _doc;
        private readonly View _view;
        private readonly int _pixelSize;
        // On a workshared model, cropping or hiding marks would borrow a view the user does not own.
        private readonly bool _canEditView;
        private readonly List<CaptureCropRules.Box2D> _included = new List<CaptureCropRules.Box2D>();

        internal PreviewCamera(Document doc, View view, int pixelSize, bool frameChanges, bool canEditView)
        {
            _doc = doc;
            _view = view;
            _pixelSize = pixelSize;
            _canEditView = canEditView;
            FramesChanges = frameChanges && canEditView && IsSupported && !HasLockedCrop();
        }

        /// <summary>True when the frame is a temporary crop around the included elements.</summary>
        internal bool FramesChanges { get; }

        private bool IsSupported => !_view.IsTemplate && !(_view is ViewSheet) && !(_view is TableView) && _view.CropBox != null;

        /// <summary>Why this view cannot be previewed, or null.</summary>
        internal string ViewError()
        {
            if (!IsSupported) return "Choose a plan, elevation, section or 3D view; sheets, schedules and templates cannot be previewed.";
            if (FramesChanges || _view.CropBoxActive) return null;
            return "This view has no active crop, so both images cannot be held to the same frame. "
                + (_canEditView ? "Use frame='changes' or a cropped view." : "Use a cropped view, or a view you own.");
        }

        /// <summary>Adds the place the elements have now to the frame. Elements the view does not show are left out.</summary>
        internal void Include(IEnumerable<long> elementIds)
        {
            var toCrop = _view.CropBox.Transform.Inverse;
            _included.AddRange(elementIds
                .Select(id => _doc.GetElement(RevitCompat.ToElementId(id))?.get_BoundingBox(_view))
                .Where(box => box != null)
                .Select(box => CaptureCropRules.Box2D.Around(
                    CaptureViewImageHandler.Corners(box).Select(toCrop.OfPoint).Select(p => (p.X, p.Y)))));
        }

        /// <summary>Exports the view as it is now and returns the saved path.</summary>
        internal string Export()
        {
            if (_included.Count == 0)
                throw new InvalidOperationException("none of the elements are visible in this view; choose another view_id.");
            if (_canEditView) PrepareView();

            var path = CaptureOutputPath.NormalizeOrDefault(null, "png");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var options = new ImageExportOptions
            {
                FilePath = path,
                ZoomType = ZoomFitType.FitToPage,
                PixelSize = _pixelSize,
                FitDirection = FitDirectionType.Horizontal,
                ImageResolution = ImageResolution.DPI_150,
                HLRandWFViewsFileType = ImageFileType.PNG,
                ShadowViewsFileType = ImageFileType.PNG,
                ExportRange = ExportRange.SetOfViews
            };
            options.SetViewsAndSheets(new List<ElementId> { _view.Id });
            _doc.ExportImage(options);
            return CaptureOutputResolver.FindActualOutput(path, "png", null)
                ?? throw new InvalidOperationException("ExportImage wrote no output file.");
        }

        private void PrepareView()
        {
            using (var tx = new Transaction(_doc, "MCP: Frame the preview"))
            {
                if (tx.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit did not start the framing transaction.");
                if (FramesChanges) CropTo(PreviewRules.Frame(_included));
                HideMarksOutsideCrop();
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit did not accept the temporary crop; use frame='view' on a cropped view.");
            }
        }

        private void CropTo(CaptureCropRules.Box2D frame)
        {
            ReleaseCrop();
            var crop = _view.CropBox;
            crop.Min = new XYZ(frame.MinX, frame.MinY, crop.Min.Z);
            crop.Max = new XYZ(frame.MaxX, frame.MaxY, crop.Max.Z);
            _view.CropBox = crop;
            _view.CropBoxActive = true;
            _view.CropBoxVisible = false;
            CropAnnotations();
            _doc.Regenerate();

            var actual = _view.CropBox;
            if (!_view.CropBoxActive || !IsNear(actual.Min, frame.MinX, frame.MinY) || !IsNear(actual.Max, frame.MaxX, frame.MaxY))
                throw new InvalidOperationException("Revit kept another crop; use frame='view' on a cropped view.");
        }

        // Legends, tags and north arrows ignore the model crop, so far ones would widen the image and shrink the change.
        private void CropAnnotations()
        {
            if (_view is View3D) return;
            var active = _view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
            var shape = _view.GetCropRegionShapeManager();
            if (active == null || active.IsReadOnly || !shape.CanHaveAnnotationCrop) return;
            active.Set(1);
            shape.LeftAnnotationCropOffset = AnnotationMarginFeet;
            shape.RightAnnotationCropOffset = AnnotationMarginFeet;
            shape.TopAnnotationCropOffset = AnnotationMarginFeet;
            shape.BottomAnnotationCropOffset = AnnotationMarginFeet;
        }

        // ExportImage widens the image to every section, elevation and callout mark the view draws.
        private void HideMarksOutsideCrop()
        {
            if (_view is View3D) return;
            var marks = CaptureViewImageHandler.MarksOutsideCrop(_doc, _view);
            if (marks.Count > 0) _view.HideElements(marks.Select(RevitCompat.ToElementId).ToList());
        }

        // A perspective crop is part of its camera, and a view template can hold the scope box.
        private bool HasLockedCrop() => _view is View3D view3D && view3D.IsPerspective
            || HasScopeBox && ScopeBox.IsReadOnly;

        private Parameter ScopeBox => _view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);

        private bool HasScopeBox => ScopeBox != null
            && RevitCompat.GetId(ScopeBox.AsElementId()) != RevitCompat.GetId(ElementId.InvalidElementId);

        // A scope box or an edited crop shape would override the temporary crop. Both come back with the rollback.
        private void ReleaseCrop()
        {
            if (HasScopeBox) ScopeBox.Set(ElementId.InvalidElementId);
            if (_view is View3D) return;
            var shape = _view.GetCropRegionShapeManager();
            if (shape.ShapeSet) shape.RemoveCropRegionShape();
        }

        private static bool IsNear(XYZ point, double x, double y) =>
            Math.Abs(point.X - x) <= FrameToleranceFeet && Math.Abs(point.Y - y) <= FrameToleranceFeet;
    }
}
