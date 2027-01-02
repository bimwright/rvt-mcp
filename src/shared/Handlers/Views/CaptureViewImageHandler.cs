using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Failures;

namespace RvtMcp.Plugin.Handlers
{
    public class CaptureViewImageHandler : IRevitCommand
    {
        public string Name => "capture_view_image";
        public string Description => "Export a view to a raster image (png/jpeg). output_path is optional; if provided it must be absolute and inside %TEMP%, %LOCALAPPDATA%\\Bimwright\\rvt-mcp\\captures\\ or a folder the user allowed (captureRoots). Returns saved path + pixel size. On a cropped view, section, elevation and callout marks wholly outside the crop are hidden for the export only (rolled back), so they do not widen the image.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""view_id"":{""type"":""integer""},""output_path"":{""type"":""string"",""description"":""Optional absolute path inside %TEMP%, %LOCALAPPDATA%\\Bimwright\\rvt-mcp\\captures\\ or a folder the user allowed (captureRoots). Defaults to a generated name under captures.""},""pixel_size"":{""type"":""integer"",""default"":1600},""image_format"":{""type"":""string"",""enum"":[""png"",""jpeg""],""default"":""png""},""hide_markers_outside_crop"":{""type"":""boolean"",""default"":true,""description"":""On a cropped view, hide section, elevation and callout marks wholly outside the crop for the export only, in a transaction group that is rolled back. Not done on a workshared view the user does not already own.""}},""required"":[]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var uidoc = app.ActiveUIDocument;
            var doc = uidoc?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");

            var req = JObject.Parse(paramsJson ?? "{}");
            var viewIdParam = req.Value<long?>("view_id");
            var rawOutputPath = req.Value<string>("output_path");
            var pixelSize = req.Value<int?>("pixel_size") ?? 1600;
            var imageFormat = (req.Value<string>("image_format") ?? "png").ToLowerInvariant();
            var hideMarks = req.Value<bool?>("hide_markers_outside_crop") ?? true;

            if (imageFormat != "png" && imageFormat != "jpeg")
                return CommandResult.Fail("image_format must be 'png' or 'jpeg'.");

            var outputPath = CaptureOutputPath.NormalizeOrDefault(rawOutputPath, imageFormat);
            var pathError = CaptureOutputPath.Validate(outputPath);
            if (pathError != null)
                return new CommandResult { Success = false, Error = pathError, Data = new { allowed_roots = CaptureOutputPath.AllowedRoots() } };

            var view = viewIdParam.HasValue
                ? doc.GetElement(RevitCompat.ToElementId(viewIdParam.Value)) as View
                : uidoc.ActiveView;
            if (view == null) return CommandResult.Fail("Could not resolve view.");
            if (view.IsTemplate) return CommandResult.Fail("Cannot export a view template.");

            var directory = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrWhiteSpace(directory)) return CommandResult.Fail("output_path must include a directory.");
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);

            var options = new ImageExportOptions
            {
                FilePath = outputPath,
                ZoomType = ZoomFitType.FitToPage,
                PixelSize = pixelSize,
                FitDirection = FitDirectionType.Horizontal,
                ImageResolution = ImageResolution.DPI_150,
                HLRandWFViewsFileType = imageFormat == "jpeg" ? ImageFileType.JPEGMedium : ImageFileType.PNG,
                ShadowViewsFileType = imageFormat == "jpeg" ? ImageFileType.JPEGMedium : ImageFileType.PNG,
                ExportRange = ExportRange.SetOfViews
            };
            options.SetViewsAndSheets(new List<ElementId> { view.Id });
            // Revit appends " - <view type> - <view name>" to the file name and leaves earlier files in place:
            // remember what was there, so only a file this export wrote is returned.
            var before = CaptureOutputResolver.Snapshot(outputPath, imageFormat);

            // FitToPage frames the crop plus every section, elevation and callout mark the view draws, however far
            // away. Marks wholly outside the crop are hidden for the export only; the group is rolled back below.
            string marksSkipped = null;
            var hiddenMarks = new List<long>();
            TransactionGroup marksGroup = null;
            string exportError = null;
            var marksRestored = true;
            var alreadyInBatch = FailureControl.IsInBatch;
            using (alreadyInBatch ? null : FailureControl.BeginBatch(doc))
            {
                if (hideMarks)
                {
                    try
                    {
                        marksGroup = StartHidingMarksOutsideCrop(doc, view, alreadyInBatch, hiddenMarks, out marksSkipped, out var startRollbackFailed);
                        if (startRollbackFailed)
                        {
                            FailureControl.NotifyBatchRollbackUnconfirmed();
                            return CommandResult.Fail("Revit did not roll back the marks hidden for the capture; they may still be hidden in the view. Check the view and use Undo. Hidden mark ids: "
                                + string.Join(", ", hiddenMarks.Take(CaptureCropRules.MaxReportedIds)));
                        }
                    }
                    catch (Exception ex)
                    {
                        if (FailureControl.IsStopped)
                            return CommandResult.Fail($"Could not hide marks outside the crop: {ex.Message}");
                        marksSkipped = "hide_failed";
                        hiddenMarks.Clear();
                        marksGroup = null;
                    }
                }

                try
                {
                    doc.ExportImage(options);
                }
                catch (Exception ex)
                {
                    exportError = ex.Message;
                }
                finally
                {
                    if (marksGroup != null)
                    {
                        try { marksRestored = marksGroup.RollBack() == TransactionStatus.RolledBack; }
                        catch { marksRestored = false; }
                        finally { try { marksGroup.Dispose(); } catch { } }
                        if (marksRestored)
                            FailureControl.NotifyBatchRolledBack();
                        else
                            FailureControl.NotifyBatchRollbackUnconfirmed();
                    }
                }
            }
            if (!marksRestored)
                return CommandResult.Fail("Revit did not roll back the marks hidden for the capture; they may still be hidden in the view. Check the view and use Undo. Hidden mark ids: "
                    + string.Join(", ", hiddenMarks.Take(CaptureCropRules.MaxReportedIds)));

            var actualPath = CaptureOutputResolver.FindActualOutput(outputPath, imageFormat, before);
            if (actualPath == null)
            {
                if (!string.IsNullOrEmpty(exportError))
                    return CommandResult.Fail($"ExportImage failed: {exportError}");
                return CommandResult.Fail("ExportImage completed but wrote no output file; an older file with this name was not returned.");
            }

            if (PathAllowlist.IsUnderRoot(actualPath, PathAllowlist.CapturesDirectory))
                CaptureOutputPath.PruneGenerated(PathAllowlist.CapturesDirectory, actualPath, DateTime.UtcNow);

            long? sizeBytes = null;
            string sha256 = null;
            try
            {
                using (var stream = new FileStream(actualPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    sizeBytes = stream.Length;
                    using (var hasher = SHA256.Create())
                    {
                        sha256 = BitConverter.ToString(hasher.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    }
                }
            }
            catch { }

            return CommandResult.Ok(new
            {
                view_id = RevitCompat.GetId(view.Id),
                saved_path = actualPath,
                pixel_size = pixelSize,
                image_format = imageFormat,
                size_bytes = sizeBytes,
                sha256,
                // The marks were shown again before returning: the model is as it was.
                markers_hidden = hiddenMarks.Count,
                markers_hidden_ids = hiddenMarks.Count > 0 ? hiddenMarks.Take(CaptureCropRules.MaxReportedIds).ToList() : null,
                group_rolled_back = marksGroup != null ? true : (bool?)null,
                markers_skipped = marksSkipped
            });
        }

        /// <summary>
        /// On a view whose crop is on, hides the marks (sections, elevations, callouts) whose box in the view lies
        /// wholly outside the crop, inside a transaction group the caller rolls back after the export. Returns null
        /// when there is nothing to hide, or when hiding would change the document in a way a rollback does not undo
        /// (<paramref name="skipped"/> says why).
        /// </summary>
        private static TransactionGroup StartHidingMarksOutsideCrop(Document doc, View view, bool alreadyInBatch, List<long> hidden, out string skipped, out bool rollbackFailed)
        {
            skipped = null;
            rollbackFailed = false;
            if (view is ViewSheet || view is TableView || view is View3D) return null;
            if (!view.CropBoxActive || view.CropBox == null) return null;
            if (doc.IsReadOnly || doc.IsModifiable) { skipped = "document_not_editable"; return null; }
            // Inside batch_execute an outer TransactionGroup owns rollback and change-tracker accounting.
            if (alreadyInBatch) { skipped = "in_batch"; return null; }
            // Editing the view would borrow it from the central model, and rolling the edit back does not return it.
            if (doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, view.Id) != CheckoutStatus.OwnedByCurrentUser)
            { skipped = "workshared_view_not_owned"; return null; }

            var ids = MarksOutsideCrop(doc, view);
            if (ids.Count == 0) return null;

            var group = new TransactionGroup(doc, "MCP: Capture without far marks");
            if (group.Start() != TransactionStatus.Started)
            {
                group.Dispose();
                throw new InvalidOperationException("Revit did not start the transaction group to hide marks outside the crop.");
            }
            try
            {
                using (var tx = new Transaction(doc, "MCP: Hide marks outside the crop for capture"))
                {
                    if (tx.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Revit did not start the transaction to hide marks outside the crop.");
                    view.HideElements(ids.Select(RevitCompat.ToElementId).ToList());
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit hiding the marks outside the crop.");
                }
            }
            catch
            {
                var rolled = false;
                try { rolled = group.RollBack() == TransactionStatus.RolledBack; }
                catch { rolled = false; }
                finally { try { group.Dispose(); } catch { } }
                if (rolled)
                {
                    FailureControl.NotifyBatchRolledBack();
                    throw;
                }
                hidden.AddRange(ids);
                rollbackFailed = true;
                return null;
            }
            hidden.AddRange(ids);
            return group;
        }

        /// <summary>The section, elevation and callout marks that lie wholly outside the view's crop and can be hidden.</summary>
        internal static List<long> MarksOutsideCrop(Document doc, View view)
        {
            var crop = view.CropBox;
            var toCrop = crop.Transform.Inverse;
            var cropBox = new CaptureCropRules.Box2D(crop.Min.X, crop.Min.Y, crop.Max.X, crop.Max.Y);
            var candidates = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Viewers).WhereElementIsNotElementType().ToElements()
                .Concat(new FilteredElementCollector(doc).OfClass(typeof(ElevationMarker)).ToElements())
                .GroupBy(e => RevitCompat.GetId(e.Id)).Select(g => g.First());
            var marks = new List<(long Id, CaptureCropRules.Box2D Box)>();
            foreach (var mark in candidates)
            {
                if (!mark.CanBeHidden(view) || mark.IsHidden(view)) continue;
                var box = mark.get_BoundingBox(view);
                if (box == null) continue;
                marks.Add((RevitCompat.GetId(mark.Id), CaptureCropRules.Box2D.Around(Corners(box).Select(p => toCrop.OfPoint(p)).Select(p => (p.X, p.Y)))));
            }
            return CaptureCropRules.MarksToHide(cropBox, marks);
        }

        internal static IEnumerable<XYZ> Corners(BoundingBoxXYZ box)
        {
            foreach (var x in new[] { box.Min.X, box.Max.X })
            foreach (var y in new[] { box.Min.Y, box.Max.Y })
            foreach (var z in new[] { box.Min.Z, box.Max.Z })
                yield return box.Transform.OfPoint(new XYZ(x, y, z));
        }
    }
}
