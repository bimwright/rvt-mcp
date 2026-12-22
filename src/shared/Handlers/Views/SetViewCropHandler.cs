using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetViewCropHandler : IRevitCommand
    {
        public string Name => "set_view_crop";
        public string Description => "Modify view crop box: toggle active/visible, set explicit bounds (mm), or fit to a list of element ids with optional padding_mm.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""view_id"":{""type"":""integer""},""enabled"":{""type"":""boolean""},""visible"":{""type"":""boolean""},""bounds"":{""type"":""object"",""description"":""Plan views: model XY in mm, mapped into the crop box frame. Other views: the crop box frame. min_x_mm, min_y_mm, max_x_mm and max_y_mm are required; min_z_mm and max_z_mm go together, and without them the crop keeps its depth. Unknown keys or an empty box are refused."",""properties"":{""min_x_mm"":{""type"":""number""},""min_y_mm"":{""type"":""number""},""min_z_mm"":{""type"":""number""},""max_x_mm"":{""type"":""number""},""max_y_mm"":{""type"":""number""},""max_z_mm"":{""type"":""number""}}},""fit_element_ids"":{""type"":""array"",""items"":{""type"":""integer""}},""padding_mm"":{""type"":""number"",""default"":100}}}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var uidoc = app.ActiveUIDocument;
            var doc = uidoc?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");

            var req = JObject.Parse(paramsJson ?? "{}");
            var viewIdParam = req.Value<long?>("view_id");
            var enabled = req.Value<bool?>("enabled");
            var visible = req.Value<bool?>("visible");
            var boundsObj = req["bounds"] as JObject;
            var fitIdsToken = req["fit_element_ids"] as JArray;
            var paddingMm = req.Value<double?>("padding_mm") ?? 100;

            var view = viewIdParam.HasValue
                ? doc.GetElement(RevitCompat.ToElementId(viewIdParam.Value)) as View
                : uidoc.ActiveView;
            if (view == null) return CommandResult.Fail("Could not resolve view.");
            if (view.IsTemplate) return CommandResult.Fail("Cannot modify a view template.");

            double[] bounds = null;
            if (boundsObj != null)
            {
                var boundsError = ReadBounds(boundsObj, out bounds);
                if (boundsError != null) return CommandResult.Fail(boundsError + " Nothing was changed.");
            }
            var fitRequested = fitIdsToken != null && fitIdsToken.Any();
            if (bounds != null && fitRequested)
                return CommandResult.Fail("Give bounds or fit_element_ids, not both. Nothing was changed.");
            if (fitRequested && (double.IsNaN(paddingMm) || double.IsInfinity(paddingMm) || paddingMm < 0))
                return CommandResult.Fail("padding_mm must be a non-negative finite number. Nothing was changed.");

            if (bounds != null || fitRequested)
            {
                var scopeBoxId = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP)?.AsElementId();
                if (scopeBoxId != null && RevitCompat.GetId(scopeBoxId) != RevitCompat.GetId(ElementId.InvalidElementId))
                    return CommandResult.Fail("Cannot modify crop bounds while a Scope Box is assigned to this view. Remove or change the Scope Box first. Nothing was changed.");

                var cropShape = view.GetCropRegionShapeManager();
                if (cropShape != null && cropShape.ShapeSet)
                    return CommandResult.Fail("Cannot modify crop bounds on a view with a non-rectangular edited crop boundary. Reset the crop shape first. Nothing was changed.");
            }

            using (var tx = new Transaction(doc, "RvtMcp: Set view crop"))
            {
                tx.Start();
                try
                {
                    if (enabled.HasValue) view.CropBoxActive = enabled.Value;
                    if (visible.HasValue) view.CropBoxVisible = visible.Value;

                    var newBox = bounds != null ? BuildExplicitBox(view, bounds) : BuildFitBox(doc, view, fitIdsToken, paddingMm);
                    if (fitRequested && newBox == null)
                    {
                        tx.RollBack();
                        return CommandResult.Fail("None of fit_element_ids has a bounding box in this view. Nothing was changed.");
                    }
                    if (newBox != null) view.CropBox = newBox;

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    return CommandResult.Ok(new
                    {
                        view_id = RevitCompat.GetId(view.Id),
                        crop_active = view.CropBoxActive,
                        crop_visible = view.CropBoxVisible,
                        bounds_updated = newBox != null,
                        crop_box_model_mm = newBox == null ? null : ModelExtentsMm(view.CropBox)
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to set view crop: {ex.Message}");
                }
            }
        }

        private static readonly string[] BoundsKeys = { "min_x_mm", "min_y_mm", "max_x_mm", "max_y_mm", "min_z_mm", "max_z_mm" };

        // A missing or misspelled key used to be read as 0, which set a zero-size crop and still reported bounds_updated.
        // Returns min x, min y, max x, max y in mm, then min z and max z in mm or NaN when not given.
        private static string ReadBounds(JObject json, out double[] bounds)
        {
            bounds = null;
            var unknown = json.Properties().Select(p => p.Name).Where(k => !BoundsKeys.Contains(k)).ToList();
            if (unknown.Count > 0)
                return "bounds has unknown keys (" + string.Join(", ", unknown) + "); use min_x_mm, min_y_mm, max_x_mm, max_y_mm and optionally min_z_mm, max_z_mm.";
            var values = BoundsKeys.Select(k =>
            {
                var tok = json[k];
                if (tok == null || (tok.Type != JTokenType.Integer && tok.Type != JTokenType.Float))
                    return double.NaN;
                var d = tok.Value<double>();
                return double.IsNaN(d) || double.IsInfinity(d) ? double.NaN : d;
            }).ToArray();
            if (values.Take(4).Any(double.IsNaN))
                return "bounds needs numeric min_x_mm, min_y_mm, max_x_mm and max_y_mm.";
            if (double.IsNaN(values[4]) != double.IsNaN(values[5]))
                return "bounds gives only one of min_z_mm and max_z_mm; give both or neither.";
            if (values[2] - values[0] < 1 || values[3] - values[1] < 1 || values[5] - values[4] < 1)
            {
                var zText = double.IsNaN(values[4]) ? "" : FormattableString.Invariant($", z {values[4]}..{values[5]}");
                return FormattableString.Invariant($"bounds is empty: each max must exceed its min by at least 1 mm (x {values[0]}..{values[2]}, y {values[1]}..{values[3]}{zText}).");
            }
            bounds = values;
            return null;
        }

        // Keeps the crop box's own frame: a plan's bounds are model XY mapped into it, other views' bounds are in it.
        // Without z the crop keeps its depth.
        private static BoundingBoxXYZ BuildExplicitBox(View view, double[] mm)
        {
            var current = view.CropBox;
            var t = current.Transform;
            double minX = mm[0] / 304.8, minY = mm[1] / 304.8, maxX = mm[2] / 304.8, maxY = mm[3] / 304.8;
            if (view is ViewPlan)
            {
                var corners = new[] { new XYZ(minX, minY, t.Origin.Z), new XYZ(maxX, minY, t.Origin.Z), new XYZ(maxX, maxY, t.Origin.Z), new XYZ(minX, maxY, t.Origin.Z) }
                    .Select(p => t.Inverse.OfPoint(p)).ToList();
                minX = corners.Min(p => p.X); minY = corners.Min(p => p.Y);
                maxX = corners.Max(p => p.X); maxY = corners.Max(p => p.Y);
            }
            var minZ = double.IsNaN(mm[4]) ? current.Min.Z : mm[4] / 304.8;
            var maxZ = double.IsNaN(mm[5]) ? current.Max.Z : mm[5] / 304.8;
            return new BoundingBoxXYZ { Transform = t, Min = new XYZ(minX, minY, minZ), Max = new XYZ(maxX, maxY, maxZ) };
        }

        private static object ModelExtentsMm(BoundingBoxXYZ box)
        {
            var points = new[]
            {
                new XYZ(box.Min.X, box.Min.Y, box.Min.Z), new XYZ(box.Max.X, box.Min.Y, box.Min.Z),
                new XYZ(box.Min.X, box.Max.Y, box.Min.Z), new XYZ(box.Max.X, box.Max.Y, box.Min.Z),
                new XYZ(box.Min.X, box.Min.Y, box.Max.Z), new XYZ(box.Max.X, box.Min.Y, box.Max.Z),
                new XYZ(box.Min.X, box.Max.Y, box.Max.Z), new XYZ(box.Max.X, box.Max.Y, box.Max.Z)
            }.Select(p => box.Transform.OfPoint(p)).ToList();
            return new
            {
                min = new { x = Math.Round(points.Min(p => p.X) * 304.8, 1), y = Math.Round(points.Min(p => p.Y) * 304.8, 1), z = Math.Round(points.Min(p => p.Z) * 304.8, 1) },
                max = new { x = Math.Round(points.Max(p => p.X) * 304.8, 1), y = Math.Round(points.Max(p => p.Y) * 304.8, 1), z = Math.Round(points.Max(p => p.Z) * 304.8, 1) }
            };
        }

        private static BoundingBoxXYZ BuildFitBox(Document doc, View view, JArray fitIdsToken, double paddingMm)
        {
            if (fitIdsToken == null || !fitIdsToken.Any()) return null;

            var ids = fitIdsToken.Select(t => RevitCompat.ToElementId(t.Value<long>())).ToList();
            XYZ min = null;
            XYZ max = null;

            foreach (var id in ids)
            {
                var box = doc.GetElement(id)?.get_BoundingBox(view);
                if (box == null) continue;

                min = min == null
                    ? box.Min
                    : new XYZ(Math.Min(min.X, box.Min.X), Math.Min(min.Y, box.Min.Y), Math.Min(min.Z, box.Min.Z));
                max = max == null
                    ? box.Max
                    : new XYZ(Math.Max(max.X, box.Max.X), Math.Max(max.Y, box.Max.Y), Math.Max(max.Z, box.Max.Z));
            }

            if (min == null || max == null) return null;

            // Element boxes are model coordinates; the crop box has its own frame (rotated plans, sections).
            var current = view.CropBox;
            var inverse = current.Transform.Inverse;
            var local = new[]
            {
                new XYZ(min.X, min.Y, min.Z), new XYZ(max.X, min.Y, min.Z), new XYZ(min.X, max.Y, min.Z), new XYZ(max.X, max.Y, min.Z),
                new XYZ(min.X, min.Y, max.Z), new XYZ(max.X, min.Y, max.Z), new XYZ(min.X, max.Y, max.Z), new XYZ(max.X, max.Y, max.Z)
            }.Select(p => inverse.OfPoint(p)).ToList();
            var padding = paddingMm / 304.8;
            var keepDepth = view is ViewPlan || view is ViewSection;   // plans use view range; sections/elevations use cut plane + far clip
            return new BoundingBoxXYZ
            {
                Transform = current.Transform,
                Min = new XYZ(local.Min(p => p.X) - padding, local.Min(p => p.Y) - padding, keepDepth ? current.Min.Z : local.Min(p => p.Z) - padding),
                Max = new XYZ(local.Max(p => p.X) + padding, local.Max(p => p.Y) + padding, keepDepth ? current.Max.Z : local.Max(p => p.Z) + padding)
            };
        }
    }
}
