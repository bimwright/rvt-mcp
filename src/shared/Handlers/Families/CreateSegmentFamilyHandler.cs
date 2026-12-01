using System;
using System.IO;
#if REVIT2027
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FailureControl = RvtMcp.Plugin.Failures.FailureControl;
#endif
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Revit 2027 tunnel-segment family. Two origin-anchored ReferenceLines at +/-HalfSegmentAngle
    /// drive the radial orientation via native angular FamilyLabels against the horizontal origin
    /// plane. The extrusion's radial sketch edges are locked to those reference lines by native
    /// alignments, and radial FamilyLabels (OuterRadius, InnerRadius) drive both arcs. A native
    /// flex pass inside one transaction proves the whole chain: changing SegmentAngle or
    /// OuterDiameter moves the solid to the analytic annular-sector volume and back.
    /// </summary>
    public sealed class CreateSegmentFamilyHandler : IRevitCommand
    {
        private static readonly string[] Names = { "OuterDiameter", "Thickness", "RingWidth", "SegmentAngle" };
        public string Name => "create_segment_family";
        public string Description => "Revit 2027: create a native arc-extrusion tunnel segment driven by four type parameters; never overwrites a file. work_plane_based=true makes the family WorkPlaneBased with Always Vertical off so it can be hosted on a reference plane and oriented out of the level plane.";
        public string ParametersSchema
        {
            get
            {
#if REVIT2027
                return @"{
  ""type"": ""object"",
  ""required"": [""family_name"", ""template_path"", ""output_path"", ""outer_diameter_mm"", ""thickness_mm"", ""ring_width_mm"", ""segment_angle_deg""],
  ""properties"": {
    ""family_name"": {""type"": ""string""},
    ""template_path"": {""type"": ""string"", ""description"": ""Absolute path of a Revit family template (.rft).""},
    ""output_path"": {""type"": ""string"", ""description"": ""New absolute local .rfa path. Existing files are never overwritten.""},
    ""type_name"": {""type"": ""string"", ""default"": ""Standard""},
    ""outer_diameter_mm"": {""type"": ""number"", ""exclusiveMinimum"": 0},
    ""thickness_mm"": {""type"": ""number"", ""exclusiveMinimum"": 0},
    ""ring_width_mm"": {""type"": ""number"", ""exclusiveMinimum"": 0},
    ""segment_angle_deg"": {""type"": ""number"", ""exclusiveMinimum"": 0, ""exclusiveMaximum"": 360},
    ""work_plane_based"": {""type"": ""boolean"", ""default"": false, ""description"": ""Create a WorkPlaneBased family with Always Vertical off, so the segment can be hosted on a reference plane and oriented out of the level plane. Requires a template that exposes FAMILY_WORK_PLANE_BASED (for example 公制常规模型.rft).""},
    ""timeout_seconds"": {""type"": ""integer"", ""minimum"": 1, ""maximum"": 900, ""default"": 300}
  }
}";
#else
                return @"{""type"":""object""}";
#endif
            }
        }

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
#if !REVIT2027
            return CommandResult.Fail("UNSUPPORTED_VERSION: create_segment_family requires Revit 2027. This Revit version was not changed and no file was written.");
#else
            JObject request;
            try { request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson); }
            catch (Exception ex) { return CommandResult.Fail("Parameters must be a JSON object: " + ex.Message); }
            var familyName = request.Value<string>("family_name")?.Trim();
            var typeName = request.Value<string>("type_name") ?? "Standard";
            var templatePath = request.Value<string>("template_path");
            var outputPath = request.Value<string>("output_path");
            var outerDiameter = request.Value<double?>("outer_diameter_mm") ?? double.NaN;
            var thickness = request.Value<double?>("thickness_mm") ?? double.NaN;
            var ringWidth = request.Value<double?>("ring_width_mm") ?? double.NaN;
            var angle = request.Value<double?>("segment_angle_deg") ?? double.NaN;
            var workPlaneBased = request.Value<bool?>("work_plane_based") ?? false;
            var error = SegmentFamilyInput.Validate(familyName, typeName, outerDiameter, thickness, ringWidth, angle)
                ?? SegmentFamilyInput.ValidateFiles(templatePath, outputPath);
            if (error != null) return CommandResult.Fail(error);
            templatePath = Path.GetFullPath(templatePath);
            outputPath = Path.GetFullPath(outputPath);
            var temporaryPath = SegmentFamilyInput.TemporaryOutputPath(outputPath);
            Document familyDoc = null;
            var closed = false;
            var closeAttempted = false;
            var saved = false;
            var closeError = (string)null;
            var stage = "opening the family template";
            CommandResult outcome;
            using (McpDocument.Begin(app))
            {
                try
                {
                    familyDoc = McpDocument.TrackOpened(app.Application.NewFamilyDocument(templatePath));
                    if (familyDoc == null || !familyDoc.IsFamilyDocument)
                        throw new InvalidOperationException("Revit did not open the supplied template as a family document.");
                    if (IsActiveDocument(app, familyDoc))
                    {
                        closeAttempted = true;
                        throw new InvalidOperationException("Revit opened the new family as the active document, which cannot be closed through Document.Close. The family remains open for user review; no file was written.");
                    }
                    var plan = SelectFamilyPlan(familyDoc);
                    var z0 = plan.GenLevel.Elevation;
                    var outerFt = SegmentFamilyInput.ToRevitFeet(outerDiameter * 0.5);
                    var innerFt = SegmentFamilyInput.ToRevitFeet(outerDiameter * 0.5 - thickness);
                    var widthFt = SegmentFamilyInput.ToRevitFeet(ringWidth);
                    var halfAngle = SegmentFamilyInput.HalfAngleRadians(angle);
                    var center = new XYZ(0, 0, z0);
                    var manager = familyDoc.FamilyManager;
                    if (manager == null) throw new InvalidOperationException("The family template does not expose a FamilyManager.");
                    Dictionary<string, FamilyParameter> parameters;

                    stage = "Tx1: creating family type, four parameters and derived radii";
                    using (var tx = new Transaction(familyDoc, "RvtMcp segment Tx1: type and parameters"))
                    {
                        tx.Start();
                        try
                        {
                            SelectType(manager, typeName);
                            parameters = CreateParameters(manager);
                            manager.Set(parameters["OuterDiameter"], SegmentFamilyInput.ToRevitFeet(outerDiameter));
                            manager.Set(parameters["Thickness"], SegmentFamilyInput.ToRevitFeet(thickness));
                            manager.Set(parameters["RingWidth"], widthFt);
                            manager.Set(parameters["SegmentAngle"], angle / SegmentFamilyInput.DegreesPerRadian);
                            if (workPlaneBased) SetWorkPlaneHosting(familyDoc);
                            RequireCommit(tx, "Tx1");
                        }
                        catch { RollBack(tx); throw; }
                    }

                    ReferencePlane horizontalPlane, verticalPlane;
                    ModelCurve negativeRefLine, positiveRefLine;
                    Extrusion extrusion;
                    stage = "Tx2: creating origin-locked reference lines, half-angle labels and extrusion";
                    var constraintStage = "resolving origin reference planes";
                    using (var tx = new Transaction(familyDoc, "RvtMcp segment Tx2: reference lines and extrusion"))
                    {
                        tx.Start();
                        try
                        {
                            var sketchPlane = SketchPlane.Create(familyDoc, plan.GenLevel.Id);
                            var existingPlanes = new FilteredElementCollector(familyDoc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>().ToList();
                            horizontalPlane = ResolveOriginPlane(familyDoc, plan, existingPlanes, isHorizontal: true,
                                "RvtMcp Segment Origin X", new XYZ(-outerFt, 0, z0), new XYZ(outerFt, 0, z0));
                            verticalPlane = ResolveOriginPlane(familyDoc, plan, existingPlanes, isHorizontal: false,
                                "RvtMcp Segment Origin Y", new XYZ(0, -outerFt, z0), new XYZ(0, outerFt, z0));

                            constraintStage = "creating radial reference lines";
                            var rayLength = outerFt * 1.1;
                            negativeRefLine = familyDoc.FamilyCreate.NewModelCurve(Line.CreateBound(center, Point(rayLength, -halfAngle, z0)), sketchPlane);
                            if (negativeRefLine == null) throw new InvalidOperationException("Revit did not create the negative radial reference line.");
                            negativeRefLine.ChangeToReferenceLine();
                            positiveRefLine = familyDoc.FamilyCreate.NewModelCurve(Line.CreateBound(center, Point(rayLength, halfAngle, z0)), sketchPlane);
                            if (positiveRefLine == null) throw new InvalidOperationException("Revit did not create the positive radial reference line.");
                            positiveRefLine.ChangeToReferenceLine();
                            familyDoc.Regenerate();
                            if (negativeRefLine.GeometryCurve?.Reference == null || positiveRefLine.GeometryCurve?.Reference == null)
                                throw new InvalidOperationException("Radial reference lines did not expose stable geometric references.");

                            constraintStage = "locking radial reference-line origins to orthogonal datum planes";
                            foreach (var refLine in new[] { negativeRefLine, positiveRefLine })
                            {
                                var originRef = refLine.GeometryCurve.GetEndPointReference(0);
                                if (originRef == null)
                                    throw new InvalidOperationException("Radial reference line did not expose an origin endpoint reference.");
                                LockAlignment(familyDoc, plan, horizontalPlane.GetReference(), originRef, "reference-line origin horizontal");
                                LockAlignment(familyDoc, plan, verticalPlane.GetReference(), originRef, "reference-line origin vertical");
                            }
                            familyDoc.Regenerate();

                            constraintStage = "creating negative half-angle dimension";
                            var negativeExtension = Arc.Create(center, outerFt * 0.5, -halfAngle, 0, XYZ.BasisX, XYZ.BasisY);
                            var negativeAngular = familyDoc.FamilyCreate.NewAngularDimension(plan, negativeExtension,
                                negativeRefLine.GeometryCurve.Reference, horizontalPlane.GetReference());
                            familyDoc.Regenerate();
                            SetLabel(negativeAngular, parameters["HalfSegmentAngle"], "negative HalfSegmentAngle");

                            constraintStage = "creating positive half-angle dimension";
                            var positiveExtension = Arc.Create(center, outerFt * 0.5, 0, halfAngle, XYZ.BasisX, XYZ.BasisY);
                            var positiveAngular = familyDoc.FamilyCreate.NewAngularDimension(plan, positiveExtension,
                                horizontalPlane.GetReference(), positiveRefLine.GeometryCurve.Reference);
                            familyDoc.Regenerate();
                            SetLabel(positiveAngular, parameters["HalfSegmentAngle"], "positive HalfSegmentAngle");

                            constraintStage = "creating segment extrusion";
                            extrusion = familyDoc.FamilyCreate.NewExtrusion(true, CreateProfile(center, outerFt, innerFt, halfAngle, z0), sketchPlane, widthFt);
                            if (extrusion == null) throw new InvalidOperationException("Revit did not create the segment extrusion.");
                            var end = extrusion.get_Parameter(BuiltInParameter.EXTRUSION_END_PARAM);
                            if (end == null || end.IsReadOnly) throw new InvalidOperationException("The extrusion end parameter is unavailable or read-only.");
                            manager.AssociateElementParameterToFamilyParameter(end, parameters["RingWidth"]);
                            RequireCommit(tx, "Tx2");
                        }
                        catch (Exception ex) { RollBack(tx); throw new InvalidOperationException(constraintStage + ": " + ex.Message, ex); }
                    }

                    object familyData;
                    stage = "Tx3: aligning profile edges and labelling radial dimensions";
                    constraintStage = "reading post-commit extrusion sketch curves";
                    using (var tx = new Transaction(familyDoc, "RvtMcp segment Tx3: profile alignments and radial dimensions"))
                    {
                        tx.Start();
                        try
                        {
                            var profileCurves = CurrentSketchCurves(familyDoc, extrusion, "post-commit").ToList();
                            var profileLines = profileCurves.Select(c => c.GeometryCurve).OfType<Line>()
                                .OrderBy(l => l.GetEndPoint(0).Y + l.GetEndPoint(1).Y).ToArray();
                            if (profileLines.Length != 2)
                                throw new InvalidOperationException("Expected exactly two radial lines in the annular-sector extrusion.");

                            constraintStage = "locking the sketch radial edges to their reference lines";
                            // Reference geometry is not stable across NewExtrusion's commit, so resolve the
                            // reference-line curve references again from the live document.
                            var liveNegative = familyDoc.GetElement(negativeRefLine.Id) as ModelCurve;
                            var livePositive = familyDoc.GetElement(positiveRefLine.Id) as ModelCurve;
                            if (liveNegative?.GeometryCurve?.Reference == null || livePositive?.GeometryCurve?.Reference == null)
                                throw new InvalidOperationException("The radial reference lines no longer expose geometric references.");
                            LockAlignment(familyDoc, plan, liveNegative.GeometryCurve.Reference, profileLines[0].Reference, "negative profile edge");
                            LockAlignment(familyDoc, plan, livePositive.GeometryCurve.Reference, profileLines[1].Reference, "positive profile edge");
                            familyDoc.Regenerate();

                            constraintStage = "creating profile radial dimensions from current sketch curves";
                            var currentArcs = CurrentSketchCurves(familyDoc, extrusion, "current").Select(c => c.GeometryCurve).OfType<Arc>().ToArray();
                            var outerRadius = familyDoc.FamilyCreate.NewRadialDimension(plan, currentArcs.Single(a => Math.Abs(a.Radius - outerFt) < 1e-6).Reference, new XYZ(outerFt, 0, z0));
                            currentArcs = CurrentSketchCurves(familyDoc, extrusion, "current").Select(c => c.GeometryCurve).OfType<Arc>().ToArray();
                            var innerRadius = familyDoc.FamilyCreate.NewRadialDimension(plan, currentArcs.Single(a => Math.Abs(a.Radius - innerFt) < 1e-6).Reference, new XYZ(innerFt, 0, z0));
                            familyDoc.Regenerate();
                            SetLabel(outerRadius, parameters["OuterRadius"], "OuterRadius");
                            SetLabel(innerRadius, parameters["InnerRadius"], "InnerRadius");
                            familyDoc.Regenerate();
                            RequireCommit(tx, "Tx3");
                        }
                        catch (Exception ex)
                        {
                            var diagnostics = DescribeSketch(familyDoc, extrusion, constraintStage);
                            var origin = DescribeExceptionOrigin(ex);
                            RollBack(tx);
                            throw new InvalidOperationException(constraintStage + ": " + ex.Message + " " + origin + " " + diagnostics, ex);
                        }
                    }

                    object nativeFlex;
                    stage = "Tx4: native parametric flex verification";
                    constraintStage = "driving SegmentAngle beyond its requested value";
                    using (var tx = new Transaction(familyDoc, "RvtMcp segment Tx4: native flex verification"))
                    {
                        tx.Start();
                        try
                        {
                            var baseVolume = SolidVolumeMm3(extrusion);
                            var baseExpected = SegmentFamilyInput.ExpectedVolumeMm3(outerDiameter, thickness, ringWidth, angle);
                            AssertVolume(baseVolume, baseExpected, "before the flex");

                            var angleProbe = angle * 2 < 355 ? angle * 2 : angle * 0.5;
                            manager.Set(parameters["SegmentAngle"], angleProbe / SegmentFamilyInput.DegreesPerRadian);
                            familyDoc.Regenerate();
                            var angleVolume = SolidVolumeMm3(extrusion);
                            var angleExpected = SegmentFamilyInput.ExpectedVolumeMm3(outerDiameter, thickness, ringWidth, angleProbe);
                            AssertVolume(angleVolume, angleExpected, "after changing SegmentAngle to " + angleProbe.ToString("G6", CultureInfo.InvariantCulture) + " deg");
                            AssertArcRadii(familyDoc, extrusion, outerFt, innerFt, "after the SegmentAngle flex");
                            manager.Set(parameters["SegmentAngle"], angle / SegmentFamilyInput.DegreesPerRadian);
                            familyDoc.Regenerate();
                            var angleRestoredVolume = SolidVolumeMm3(extrusion);
                            AssertVolume(angleRestoredVolume, baseExpected, "after restoring SegmentAngle");

                            constraintStage = "driving OuterDiameter beyond its requested value";
                            var diameterProbe = outerDiameter + Math.Max(400.0, outerDiameter * 0.05);
                            manager.Set(parameters["OuterDiameter"], SegmentFamilyInput.ToRevitFeet(diameterProbe));
                            familyDoc.Regenerate();
                            var diameterVolume = SolidVolumeMm3(extrusion);
                            var diameterExpected = SegmentFamilyInput.ExpectedVolumeMm3(diameterProbe, thickness, ringWidth, angle);
                            AssertVolume(diameterVolume, diameterExpected, "after changing OuterDiameter to " + diameterProbe.ToString("G6", CultureInfo.InvariantCulture) + " mm");
                            AssertArcRadii(familyDoc, extrusion, SegmentFamilyInput.ToRevitFeet(diameterProbe * 0.5),
                                SegmentFamilyInput.ToRevitFeet(diameterProbe * 0.5 - thickness), "after the OuterDiameter flex");
                            manager.Set(parameters["OuterDiameter"], SegmentFamilyInput.ToRevitFeet(outerDiameter));
                            familyDoc.Regenerate();
                            var diameterRestoredVolume = SolidVolumeMm3(extrusion);
                            AssertVolume(diameterRestoredVolume, baseExpected, "after restoring OuterDiameter");

                            nativeFlex = new
                            {
                                angle_probe_deg = Math.Round(angleProbe, 6, MidpointRounding.AwayFromZero),
                                angle_probe_volume_mm3 = Math.Round(angleVolume, 0),
                                angle_probe_expected_volume_mm3 = Math.Round(angleExpected, 0),
                                angle_restored_volume_mm3 = Math.Round(angleRestoredVolume, 0),
                                diameter_probe_mm = Math.Round(diameterProbe, 6, MidpointRounding.AwayFromZero),
                                diameter_probe_volume_mm3 = Math.Round(diameterVolume, 0),
                                diameter_probe_expected_volume_mm3 = Math.Round(diameterExpected, 0),
                                diameter_restored_volume_mm3 = Math.Round(diameterRestoredVolume, 0),
                                base_volume_mm3 = Math.Round(baseVolume, 0),
                                base_expected_volume_mm3 = Math.Round(baseExpected, 0),
                                restored = true
                            };
                            familyData = ReadBack(familyDoc, manager, parameters, extrusion, familyName, typeName,
                                new[] { outerDiameter, thickness, ringWidth, angle },
                                horizontalPlane, negativeRefLine, positiveRefLine, nativeFlex, workPlaneBased);
                            RequireCommit(tx, "Tx4");
                        }
                        catch (Exception ex)
                        {
                            var diagnostics = DescribeSketch(familyDoc, extrusion, constraintStage);
                            var origin = DescribeExceptionOrigin(ex);
                            RollBack(tx);
                            throw new InvalidOperationException(constraintStage + ": " + ex.Message + " " + origin + " " + diagnostics, ex);
                        }
                    }

                    if (File.Exists(outputPath) || Directory.Exists(outputPath))
                        throw new IOException("output_path already exists. This tool never overwrites an existing file or directory.");
                    stage = "saving the temporary family";
                    FailureControl.ThrowIfStopped();
                    using (FailureControl.AuthorizeFamilySave(familyDoc, temporaryPath))
                        familyDoc.SaveAs(temporaryPath, new SaveAsOptions { OverwriteExistingFile = false });
                    FailureControl.ThrowIfStopped();
                    if (!File.Exists(temporaryPath)) throw new IOException("Revit did not create the temporary family file.");
                    if (IsActiveDocument(app, familyDoc))
                    {
                        closeAttempted = true;
                        throw new IOException("The saved temporary family became Revit's active document and cannot be closed through Document.Close. It remains open for user review; the requested output was not written.");
                    }
                    closeAttempted = true;
                    if (!McpDocument.Close(familyDoc, false))
                        throw new IOException("Revit did not close the temporary family document. The saved temporary file was retained; the requested output was not written.");
                    familyDoc = null;
                    closed = true;
                    stage = "renaming the temporary family to output_path";
                    File.Move(temporaryPath, outputPath);
                    saved = true;
                    var result = JObject.FromObject(familyData);
                    result["created"] = true;
                    result["saved"] = true;
                    result["output_path"] = outputPath;
                    result["file_size_bytes"] = new FileInfo(outputPath).Length;
                    result["host_verification"] = "revit_2027_native_flex_passed";
                    result["native_commit"] = "temporary_rfa_saved";
                    result["file_output"] = "non_overwriting_rename";
                    result["document_cleanup"] = "closed";
                    outcome = CommandResult.Ok(result);
                }
                catch (Exception ex)
                {
                    if (saved)
                    {
                        outcome = CommandResult.Fail("The requested family file was created by a non-overwriting rename, but its response could not be completed. Inspect output_path before retrying: " + ex.Message);
                    }
                    else
                    {
                        if (!closed && !closeAttempted && familyDoc != null)
                        {
                            closeAttempted = true;
                            if (IsActiveDocument(app, familyDoc)) closeError = "The new family is Revit's active document, which Document.Close cannot close. Close or save it manually in Revit before retrying.";
                            else
                            {
                                try { closed = McpDocument.Close(familyDoc, false); if (!closed) closeError = "Revit returned false when closing the family document."; }
                                catch (Exception closeException) { closeError = closeException.Message; }
                            }
                        }
                        var cleanupError = closed || familyDoc == null ? SegmentFamilyInput.DeleteTemporaryFile(temporaryPath)
                            : "The owned family document remains open; its temporary file, if created, was retained for inspection at " + temporaryPath + ".";
                        if ((closed || familyDoc == null) && cleanupError == null && FailureControl.Active != null)
                            FailureControl.Active.MarkPrivateFamilyDiscarded();
                        var lifecycle = "Family creation failed; no requested output file was written. "
                            + (closed ? "The family document was closed without saving to output_path. " : familyDoc == null ? "No family document was opened or it was already closed. " : "The family document was not closed; see the lifecycle detail. ")
                            + (cleanupError == null ? "No temporary or output file was left behind. " : cleanupError + " ")
                            + (closeError == null ? "" : closeError + " ") + "Failure stage: " + stage + ". " + ex.Message;
                        outcome = CommandResult.Fail(lifecycle);
                        outcome.Data = new JObject { ["lifecycle_diagnostic"] = lifecycle };
                    }
                }
            }
            return outcome;
#endif
        }

#if REVIT2027
        private static bool IsActiveDocument(UIApplication app, Document document) => app.ActiveUIDocument?.Document != null && app.ActiveUIDocument.Document.Equals(document);
        private static void RequireCommit(Transaction tx, string name) { if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException(name + " failed to commit."); }
        private static void RollBack(Transaction tx) { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); }
        private static XYZ Point(double radius, double angle, double z) => new XYZ(radius * Math.Cos(angle), radius * Math.Sin(angle), z);

        private static ViewPlan SelectFamilyPlan(Document doc)
        {
            var plan = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel != null && Math.Abs(v.GenLevel.Elevation) <= 1e-8);
            if (plan == null) throw new InvalidOperationException("Use a standard 3D family template with a floor plan at zero elevation; this tool does not support annotation, massing or specialized family templates.");
            return plan;
        }

        private static void SelectType(FamilyManager manager, string typeName)
        {
            var existing = manager.Types.Cast<FamilyType>().FirstOrDefault(t => t.Name == typeName);
            if (existing != null) { manager.CurrentType = existing; return; }
            var created = manager.NewType(typeName);
            if (created == null || manager.CurrentType == null) throw new InvalidOperationException("Revit could not create and select the requested family type.");
            manager.CurrentType = created;
        }

        private static Dictionary<string, FamilyParameter> CreateParameters(FamilyManager manager)
        {
            var definitions = new[] {
                new { Name = "OuterDiameter", Spec = SpecTypeId.Length },
                new { Name = "Thickness", Spec = SpecTypeId.Length },
                new { Name = "OuterRadius", Spec = SpecTypeId.Length },
                new { Name = "InnerRadius", Spec = SpecTypeId.Length },
                new { Name = "RingWidth", Spec = SpecTypeId.Length },
                new { Name = "SegmentAngle", Spec = SpecTypeId.Angle },
                new { Name = "HalfSegmentAngle", Spec = SpecTypeId.Angle }
            };
            var result = new Dictionary<string, FamilyParameter>(StringComparer.Ordinal);
            foreach (var definition in definitions)
            {
                var existing = manager.GetParameters().FirstOrDefault(p => p.Definition.Name == definition.Name);
                var derived = definition.Name == "OuterRadius" || definition.Name == "InnerRadius";
                if (existing != null && (existing.IsInstance || existing.IsReporting || existing.StorageType != StorageType.Double
                    || !existing.Definition.GetDataType().NameEquals(definition.Spec) || existing.Formula != null || existing.AssociatedParameters.Size != 0))
                    throw new InvalidOperationException("The family template has an incompatible or already-used parameter named " + definition.Name + ".");
                var parameter = existing ?? manager.AddParameter(definition.Name, GroupTypeId.Geometry, definition.Spec, false);
                if (parameter == null || manager.CurrentType.AsDouble(parameter) == null) throw new InvalidOperationException("Family parameter " + definition.Name + " has no numeric value.");
                if (derived || definition.Name == "HalfSegmentAngle")
                    manager.SetFormula(parameter, definition.Name == "OuterRadius" ? "OuterDiameter / 2"
                        : definition.Name == "InnerRadius" ? "OuterDiameter / 2 - Thickness" : "SegmentAngle / 2");
                result.Add(definition.Name, parameter);
            }
            return result;
        }

        private static void SetLabel(Dimension dimension, FamilyParameter parameter, string name)
        {
            if (dimension == null) throw new InvalidOperationException("Revit returned no native driving dimension for " + name + ".");
            dimension.FamilyLabel = parameter;
            var actual = SafeFamilyLabel(dimension);
            if (!SameParameter(actual, parameter)) throw new InvalidOperationException(name + " dimension FamilyLabel was not retained by Revit.");
        }

        private static ReferencePlane ResolveOriginPlane(Document doc, ViewPlan plan, IReadOnlyList<ReferencePlane> existingPlanes,
            bool isHorizontal, string fallbackName, XYZ start, XYZ end)
        {
            var plane = existingPlanes.FirstOrDefault(p => p != null && p.Normal != null && p.BubbleEnd != null && p.FreeEnd != null
                && (isHorizontal
                    ? Math.Abs(p.Normal.Y) > 0.99 && Math.Abs(p.BubbleEnd.Y) < 1e-6 && Math.Abs(p.FreeEnd.Y) < 1e-6
                    : Math.Abs(p.Normal.X) > 0.99 && Math.Abs(p.BubbleEnd.X) < 1e-6 && Math.Abs(p.FreeEnd.X) < 1e-6))
                ?? CreateCentrePlane(doc, plan, fallbackName, start, end);
            if (!plane.Pinned) plane.Pinned = true;
            if (!plane.Pinned) throw new InvalidOperationException("Origin reference plane could not be pinned: " + fallbackName + ".");
            if (plane.GetReference() == null) throw new InvalidOperationException("Origin reference plane exposed no geometric reference: " + fallbackName + ".");
            return plane;
        }

        private static ReferencePlane CreateCentrePlane(Document doc, ViewPlan plan, string name, XYZ start, XYZ end)
        {
            var plane = doc.FamilyCreate.NewReferencePlane(start, end, XYZ.BasisZ, plan);
            if (plane == null) throw new InvalidOperationException("Failed to create fixed centre reference plane: " + name);
            plane.Name = name;
            plane.Pinned = true;
            return plane;
        }

        private static Dimension LockAlignment(Document doc, ViewPlan plan, Reference first, Reference second, string purpose)
        {
            if (first == null || second == null) throw new InvalidOperationException("Alignment references were null for " + purpose + ".");
            Dimension alignment;
            try { alignment = doc.FamilyCreate.NewAlignment(plan, first, second); }
            catch (Exception ex) { throw new InvalidOperationException("NewAlignment failed for " + purpose + ": " + ex.Message, ex); }
            if (alignment == null) throw new InvalidOperationException("NewAlignment returned null for " + purpose + ".");
            if (alignment.NumberOfSegments > 1) throw new InvalidOperationException("Alignment returned unexpected multi-segment dimension for " + purpose + ".");
            try
            {
                if (!alignment.IsLocked) alignment.IsLocked = true;
            }
            catch (Exception ex) { throw new InvalidOperationException("Failed to lock alignment for " + purpose + ": " + ex.Message, ex); }
            if (!alignment.IsLocked) throw new InvalidOperationException("Alignment was not locked for " + purpose + ".");
            return alignment;
        }

        private static string DescribeSketch(Document doc, Extrusion extrusion, string phase)
        {
            try
            {
                var ids = extrusion.Sketch.GetAllElements().ToArray();
                var curves = ids.Select(id => doc.GetElement(id)).OfType<ModelCurve>().Select(curve =>
                {
                    string geometry, reference;
                    try
                    {
                        var arc = curve.GeometryCurve as Arc;
                        geometry = arc == null ? curve.GeometryCurve.GetType().Name : "Arc radius_mm=" + SegmentFamilyInput.MillimetersFromFeet(arc.Radius).ToString("G17", CultureInfo.InvariantCulture);
                        reference = curve.GeometryCurve.Reference == null ? "null" : "present";
                    }
                    catch (Exception ex) { geometry = "error=" + ex.Message; reference = "unavailable"; }
                    return curve.Id + ": " + geometry + "; reference=" + reference;
                });
                return "Sketch at " + phase + ": " + string.Join(" | ", curves);
            }
            catch (Exception ex) { return "Sketch diagnostic unavailable at " + phase + ": " + ex.Message; }
        }

        private static string DescribeExceptionOrigin(Exception ex)
        {
            try
            {
                var stack = ex.StackTrace ?? "";
                var first = stack.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(2);
                return "throwAt[" + ex.TargetSite?.DeclaringType?.Name + "." + ex.TargetSite?.Name + " | " + string.Join(" | ", first) + "]";
            }
            catch { return "throwAt[unavailable]"; }
        }

        private static ModelCurve[] CurrentSketchCurves(Document doc, Extrusion extrusion, string phase)
        {
            var current = extrusion.Sketch.GetAllElements().Select(id => doc.GetElement(id) as ModelCurve)
                .Where(c => c?.GeometryCurve?.Reference != null).ToArray();
            if (current.Length != 4) throw new InvalidOperationException("The " + phase + " extrusion sketch did not expose four current curve references.");
            return current;
        }

        private static CurveArrArray CreateProfile(XYZ center, double outer, double inner, double halfAngle, double z)
        {
            var p1 = Point(outer, -halfAngle, z); var p2 = Point(outer, halfAngle, z);
            var p3 = Point(inner, halfAngle, z); var p4 = Point(inner, -halfAngle, z);
            var loop = new CurveArray();
            loop.Append(Arc.Create(p1, p2, new XYZ(outer, 0, z)));
            loop.Append(Line.CreateBound(p2, p3));
            loop.Append(Arc.Create(p3, p4, new XYZ(inner, 0, z)));
            loop.Append(Line.CreateBound(p4, p1));
            var loops = new CurveArrArray(); loops.Append(loop); return loops;
        }

        private static bool SameParameter(FamilyParameter actual, FamilyParameter expected) => actual != null && expected != null && RevitCompat.GetId(actual.Id) == RevitCompat.GetId(expected.Id) && actual.Definition.Name == expected.Definition.Name;
        private static FamilyParameter SafeFamilyLabel(Dimension dimension) { try { return dimension.FamilyLabel; } catch { return null; } }
        private static bool SafeIsLocked(Dimension dimension) { try { return dimension.IsLocked; } catch { return false; } }

        private static bool RefsContain(Dimension dimension, long elementId)
        {
            try { return dimension.References != null && dimension.References.Cast<Reference>().Any(r => r.ElementId != null && RevitCompat.GetId(r.ElementId) == elementId); }
            catch { return false; }
        }

        private static bool HasSketchReference(Dimension dimension, ICollection<long> sketchIds)
        {
            try { return dimension.References != null && dimension.References.Cast<Reference>().Any(r => r.ElementId != null && sketchIds.Contains(RevitCompat.GetId(r.ElementId))); }
            catch { return false; }
        }

        private static double SolidVolumeMm3(Extrusion extrusion)
        {
            var solids = extrusion.get_Geometry(new Options())?.OfType<Solid>().Where(s => s.IsElementGeometry && s.Volume > 0).ToArray();
            if (solids == null || solids.Length == 0) throw new InvalidOperationException("The regenerated extrusion has no positive-volume solid in its own element geometry.");
            return solids.Sum(s => s.Volume) * Math.Pow(304.8, 3);
        }

        private static void AssertVolume(double actualMm3, double expectedMm3, string phase)
        {
            if (Math.Abs(actualMm3 - expectedMm3) > expectedMm3 * 0.005)
                throw new InvalidOperationException("The native parametric flex did not move the solid to the analytic annular-sector volume "
                    + phase + ": actual=" + actualMm3.ToString("F0", CultureInfo.InvariantCulture) + " mm3, expected="
                    + expectedMm3.ToString("F0", CultureInfo.InvariantCulture) + " mm3.");
        }

        private static void AssertArcRadii(Document doc, Extrusion extrusion, double outerFt, double innerFt, string phase)
        {
            var arcs = extrusion.Sketch.GetAllElements().Select(id => (doc.GetElement(id) as ModelCurve)?.GeometryCurve).OfType<Arc>().ToArray();
            if (arcs.Length != 2) throw new InvalidOperationException("The flexed extrusion sketch no longer contains exactly two arcs " + phase + ".");
            var radii = arcs.Select(a => a.Radius).OrderByDescending(r => r).ToArray();
            const double feetTolerance = 1e-4;
            if (Math.Abs(radii[0] - outerFt) > feetTolerance || Math.Abs(radii[1] - innerFt) > feetTolerance)
                throw new InvalidOperationException("The native parametric flex did not drive the sketch arc radii to the new values " + phase + ".");
            foreach (var arc in arcs)
                if (Math.Sqrt(arc.Center.X * arc.Center.X + arc.Center.Y * arc.Center.Y) > feetTolerance)
                    throw new InvalidOperationException("The native parametric flex moved a sketch arc centre off the family origin " + phase + ".");
        }

        private static object ReadBack(Document doc, FamilyManager manager, IReadOnlyDictionary<string, FamilyParameter> parameters,
            Extrusion extrusion, string familyName, string typeName, double[] requested,
            ReferencePlane horizontalPlane, ModelCurve negativeRefLine, ModelCurve positiveRefLine, object nativeFlex, bool workPlaneBased)
        {
            var dimensions = new FilteredElementCollector(doc).OfClass(typeof(Dimension)).Cast<Dimension>().ToList();
            var halfAngles = dimensions.Where(d => SameParameter(SafeFamilyLabel(d), parameters["HalfSegmentAngle"])).ToArray();
            var associated = new[] { "OuterRadius", "InnerRadius", "HalfSegmentAngle" }.Select(n => dimensions.Count(d => SameParameter(SafeFamilyLabel(d), parameters[n]))).ToArray();
            if (associated[0] != 1 || associated[1] != 1 || associated[2] != 2) throw new InvalidOperationException("The two radii and both symmetric radial half-angles must each be associated with their native driving dimensions.");
            if (dimensions.Any(d => SameParameter(SafeFamilyLabel(d), parameters["SegmentAngle"])))
                throw new InvalidOperationException("SegmentAngle must not have a direct angular dimension; both radials use the HalfSegmentAngle formula.");
            var angleDriven = associated[2] == 2 && parameters["HalfSegmentAngle"].Formula == "SegmentAngle / 2";
            if (halfAngles.Any(d => d.NumberOfSegments > 1 || d.References == null || d.References.Size != 2))
                throw new InvalidOperationException("Both half-angle orientation dimensions must reference exactly the horizontal plane and their respective radial reference line.");
            var horizontalPlaneId = RevitCompat.GetId(horizontalPlane.Id);
            var negativeRefId = RevitCompat.GetId(negativeRefLine.Id);
            var positiveRefId = RevitCompat.GetId(positiveRefLine.Id);
            var boundRadials = new HashSet<long>();
            foreach (var halfDim in halfAngles)
            {
                var r0 = halfDim.References.get_Item(0)?.ElementId;
                var r1 = halfDim.References.get_Item(1)?.ElementId;
                if (r0 == null || r1 == null)
                    throw new InvalidOperationException("Half-angle dimension references did not resolve to element IDs.");
                var id0 = RevitCompat.GetId(r0);
                var id1 = RevitCompat.GetId(r1);
                if (id0 == horizontalPlaneId) boundRadials.Add(id1);
                else if (id1 == horizontalPlaneId) boundRadials.Add(id0);
                else throw new InvalidOperationException("Each half-angle orientation dimension must reference the shared horizontal origin plane.");
            }
            if (boundRadials.Count != 2 || !boundRadials.Contains(negativeRefId) || !boundRadials.Contains(positiveRefId))
                throw new InvalidOperationException("The two half-angle orientation dimensions must bind to the two distinct radial reference lines.");
            var sketchCurveIds = new HashSet<long>(CurrentSketchCurves(doc, extrusion, "read-back").Select(c => RevitCompat.GetId(c.Id)));
            var profileAlignments = dimensions.Where(d => SafeIsLocked(d) && d.NumberOfSegments <= 1
                && (RefsContain(d, negativeRefId) || RefsContain(d, positiveRefId)) && HasSketchReference(d, sketchCurveIds)).ToList();
            if (!profileAlignments.Any(d => RefsContain(d, negativeRefId)) || !profileAlignments.Any(d => RefsContain(d, positiveRefId)))
                throw new InvalidOperationException("The extrusion profile edges are not both locked to their radial reference lines by native alignments.");
            var halfAngleRadians = SegmentFamilyInput.HalfAngleRadians(requested[3]);
            const double originToleranceFt = 1e-4;
            foreach (var pair in new[] { new { RefLine = negativeRefLine, Sign = -1.0 }, new { RefLine = positiveRefLine, Sign = 1.0 } })
            {
                var curve = (doc.GetElement(pair.RefLine.Id) as ModelCurve)?.GeometryCurve as Line;
                if (curve == null) throw new InvalidOperationException("A radial reference line no longer exposes a straight curve at read-back.");
                var p0 = curve.GetEndPoint(0); var p1 = curve.GetEndPoint(1);
                var d0 = Math.Sqrt(p0.X * p0.X + p0.Y * p0.Y); var d1 = Math.Sqrt(p1.X * p1.X + p1.Y * p1.Y);
                var far = d0 <= d1 ? p1 : p0;
                if (Math.Min(d0, d1) > originToleranceFt)
                    throw new InvalidOperationException("A radial reference line no longer starts at the family origin.");
                if (Math.Abs(Math.Atan2(far.Y, far.X) - pair.Sign * halfAngleRadians) > 1e-4)
                    throw new InvalidOperationException("A radial reference line no longer sits at its requested half-angle.");
            }
            if (parameters["OuterRadius"].Formula != "OuterDiameter / 2"
                || parameters["InnerRadius"].Formula != "OuterDiameter / 2 - Thickness"
                || parameters["HalfSegmentAngle"].Formula != "SegmentAngle / 2")
                throw new InvalidOperationException("The native derived-radius or half-angle formulas no longer match their four user parameters.");
            var diameterDriven = associated[0] == 1 && parameters["OuterRadius"].Formula == "OuterDiameter / 2";
            var thicknessDriven = diameterDriven && associated[1] == 1 && parameters["InnerRadius"].Formula == "OuterDiameter / 2 - Thickness";
            var end = extrusion.get_Parameter(BuiltInParameter.EXTRUSION_END_PARAM);
            var widthAssociated = end != null && SameParameter(manager.GetAssociatedFamilyParameter(end), parameters["RingWidth"]);
            if (!widthAssociated) throw new InvalidOperationException("RingWidth is not associated with the extrusion end parameter.");
            var read = Names.Select((name, i) =>
            {
                var parameter = parameters[name]; var value = manager.CurrentType.AsDouble(parameter);
                if (value == null) throw new InvalidOperationException("Family parameter " + name + " has no numeric value.");
                var isAngle = name == "SegmentAngle";
                var actual = isAngle ? SegmentFamilyInput.DegreesFromRadians(value.Value) : SegmentFamilyInput.MillimetersFromFeet(value.Value);
                if (Math.Abs(actual - requested[i]) > 0.01) throw new InvalidOperationException("Family parameter " + name + " differs from its requested value.");
                return new
                {
                    name, scope = "type", spec = isAngle ? "Angle" : "Length",
                    value = Math.Round(actual, 6, MidpointRounding.AwayFromZero),
                    value_mm = isAngle ? (double?)null : Math.Round(actual, 6, MidpointRounding.AwayFromZero),
                    value_deg = isAngle ? Math.Round(actual, 6, MidpointRounding.AwayFromZero) : (double?)null,
                    unit = isAngle ? "deg" : "mm",
                    associated = isAngle ? angleDriven : name == "RingWidth" ? widthAssociated : name == "OuterDiameter" ? diameterDriven : thicknessDriven,
                    driving_path = isAngle ? "SegmentAngle -> HalfSegmentAngle formula -> two directed native angular FamilyLabels (+/- half-angle)" : name == "RingWidth" ? "RingWidth -> EXTRUSION_END_PARAM" : name == "OuterDiameter" ? "OuterDiameter -> OuterRadius formula -> radial FamilyLabel" : "Thickness -> InnerRadius formula -> radial FamilyLabel"
                };
            }).ToArray();
            // Derived labels prove the actual native driving path for diameter and thickness.
            var outerValue = manager.CurrentType.AsDouble(parameters["OuterRadius"]); var innerValue = manager.CurrentType.AsDouble(parameters["InnerRadius"]);
            if (outerValue == null || innerValue == null || Math.Abs((outerValue.Value - innerValue.Value) * 304.8 - requested[1]) > 0.01)
                throw new InvalidOperationException("OuterRadius/InnerRadius formulas do not produce the requested thickness.");
            var solids = extrusion.get_Geometry(new Options())?.OfType<Solid>().Where(s => s.IsElementGeometry && s.Volume > 0).ToArray();
            if (solids == null || solids.Length == 0) throw new InvalidOperationException("The regenerated extrusion has no positive-volume solid in its own element geometry.");
            var sketchArcs = extrusion.Sketch.GetAllElements().Select(id => (doc.GetElement(id) as ModelCurve)?.GeometryCurve).OfType<Arc>().OrderByDescending(a => a.Radius).ToArray();
            if (sketchArcs.Length != 2) throw new InvalidOperationException("The regenerated extrusion sketch does not contain exactly two concentric arcs.");
            foreach (var arc in sketchArcs)
            {
                if (Math.Sqrt(arc.Center.X * arc.Center.X + arc.Center.Y * arc.Center.Y) > originToleranceFt)
                    throw new InvalidOperationException("Regenerated extrusion arc centre drifted from the family origin.");
                var p0 = arc.GetEndPoint(0);
                var p1 = arc.GetEndPoint(1);
                var mid = arc.Evaluate(0.5, true);
                if (Math.Abs(p0.X - p1.X) > originToleranceFt || Math.Abs(p0.Y + p1.Y) > originToleranceFt || Math.Abs(mid.Y) > originToleranceFt || mid.X <= 0)
                    throw new InvalidOperationException("Regenerated extrusion arc is not symmetric about the +X horizontal origin axis.");
            }
            var cylindricalFaces = solids.Where(s => s.Faces != null).SelectMany(s => s.Faces.Cast<Face>()).OfType<CylindricalFace>().ToArray();
            if (cylindricalFaces.Length != 2)
                throw new InvalidOperationException("Regenerated arc extrusion solid must expose exactly two concentric cylindrical faces.");
            foreach (var cf in cylindricalFaces)
            {
                if (Math.Sqrt(cf.Origin.X * cf.Origin.X + cf.Origin.Y * cf.Origin.Y) > originToleranceFt || Math.Abs(cf.Axis.Z) < 0.9999)
                    throw new InvalidOperationException("Regenerated cylindrical face origin or axis drifted from the family Z-axis origin.");
            }
            var box = extrusion.get_BoundingBox(null);
            if (box == null) throw new InvalidOperationException("The extrusion has no geometry bounding box after regeneration.");
            if (Math.Abs(box.Min.Y + box.Max.Y) > 1e-3)
                throw new InvalidOperationException("Regenerated extrusion bounding box is not symmetric about the horizontal origin axis.");
            var actual = new[] { box.Max.X - box.Min.X, box.Max.Y - box.Min.Y, box.Max.Z - box.Min.Z }.Select(SegmentFamilyInput.MillimetersFromFeet).ToArray();
            var expected = SegmentFamilyInput.ExpectedBoundingBoxMm(requested[0], requested[1], requested[2], requested[3]);
            // Precise geometry proof: total solid volume matches the exact annular-sector volume.
            // Solid.Volume is exact (cubic feet) and, unlike the bounding box, is not affected by
            // Revit's chordal discretisation of arcs (which under-reports the arc-apex X extent).
            var volumeMm3 = solids.Sum(s => s.Volume) * Math.Pow(304.8, 3);
            var expectedVolumeMm3 = SegmentFamilyInput.ExpectedVolumeMm3(requested[0], requested[1], requested[2], requested[3]);
            var volumeMatches = Math.Abs(volumeMm3 - expectedVolumeMm3) <= expectedVolumeMm3 * 0.005; // 0.5% — absorbs feet rounding on a ~5m³ segment
            if (!volumeMatches) throw new InvalidOperationException(
                $"Regenerated arc extrusion volume does not match the analytic annular-sector volume within 0.5%. actual={volumeMm3:F0} mm³, expected={expectedVolumeMm3:F0} mm³.");
            // Bounding box: Y (chord) and Z (ring width) use exact endpoints and match to 1mm.
            // X spans the arc apex, which Revit's bbox under-reports by its chord discretisation, so
            // X is only sanity-checked to a chord-aware tolerance rather than an exact match.
            const double flatToleranceMm = 1.0;
            var arcApexAllowanceMm = requested[0] * 0.5 * 0.0003 + 1.0; // ~R*(1-cos(seg)) for the default ~2.4° arc segment
            var matches = new[]
            {
                Math.Abs(actual[0] - expected[0]) <= arcApexAllowanceMm,
                Math.Abs(actual[1] - expected[1]) <= flatToleranceMm,
                Math.Abs(actual[2] - expected[2]) <= flatToleranceMm
            };
            if (matches.Any(m => !m)) throw new InvalidOperationException(
                "Regenerated arc extrusion bounding box is inconsistent with the annular-sector geometry. "
                + $"actual_mm=[{actual[0]:F3}, {actual[1]:F3}, {actual[2]:F3}] (Min=({box.Min.X:F4},{box.Min.Y:F4},{box.Min.Z:F4}) Max=({box.Max.X:F4},{box.Max.Y:F4},{box.Max.Z:F4})) "
                + $"expected_mm=[{expected[0]:F3}, {expected[1]:F3}, {expected[2]:F3}].");
            var ownerFamily = doc.OwnerFamily;
            var workPlaneParam = ownerFamily == null ? null : ownerFamily.get_Parameter(BuiltInParameter.FAMILY_WORK_PLANE_BASED);
            var alwaysVerticalParam = ownerFamily == null ? null : ownerFamily.get_Parameter(BuiltInParameter.FAMILY_ALWAYS_VERTICAL);
            var actualWorkPlaneBased = workPlaneParam != null && workPlaneParam.AsInteger() == 1;
            var actualAlwaysVertical = alwaysVerticalParam == null ? (int?)null : alwaysVerticalParam.AsInteger();
            var actualPlacement = ownerFamily == null ? (FamilyPlacementType?)null : ownerFamily.FamilyPlacementType;
            var actualPlacementType = actualPlacement?.ToString() ?? "unknown";
            if (workPlaneBased && (!actualWorkPlaneBased || actualPlacement != FamilyPlacementType.WorkPlaneBased || actualAlwaysVertical != 0))
                throw new InvalidOperationException(
                    $"The family did not keep Work Plane Based placement with Always Vertical off (placement={actualPlacementType}, work_plane_based={actualWorkPlaneBased}, always_vertical={actualAlwaysVertical}).");
            return new
            {
                family_name = familyName, document_title = doc.Title, family_type = typeName, native_editable = true, geometry_kind = "arc_extrusion", parameters = read,
                placement_type = actualPlacementType, work_plane_based = actualWorkPlaneBased, always_vertical = actualAlwaysVertical,
                geometry = new { extrusion_id = RevitCompat.GetId(extrusion.Id).ToString(CultureInfo.InvariantCulture), solid_count = solids.Length, reference_arc_count = sketchArcs.Length,
                    radial_reference_count = 2, profile_alignment_count = profileAlignments.Count, orientation_constraint = "opposed_directed_horizontal_half_angle_labels",
                    labelled_dimension_count = associated.Sum(), cylindrical_face_count = cylindricalFaces.Length, bounding_box_mm = new { x = actual[0], y = actual[1], z = actual[2] },
                    expected_bounding_box_mm = new { x = expected[0], y = expected[1], z = expected[2] }, dimensions_match = matches.All(m => m),
                    volume_mm3 = Math.Round(volumeMm3, 0), expected_volume_mm3 = Math.Round(expectedVolumeMm3, 0), volume_matches = volumeMatches,
                    native_flex = nativeFlex }
            };
        }

        // Work Plane Based + Always Vertical off is how a level-independent family is made
        // orientable in 3D. Level-based instances cannot be tilted out of their level plane
        // in Revit 2027, so tunnel rings must be hosted on vertical reference planes instead.
        private static void SetWorkPlaneHosting(Document familyDoc)
        {
            var owner = familyDoc.OwnerFamily;
            if (owner == null)
                throw new InvalidOperationException("The family document has no owner family.");
            var workPlane = owner.get_Parameter(BuiltInParameter.FAMILY_WORK_PLANE_BASED);
            if (workPlane == null || workPlane.IsReadOnly)
                throw new InvalidOperationException("This family template does not allow Work Plane Based placement (FAMILY_WORK_PLANE_BASED is missing or read-only). Use a template that supports it, such as 公制常规模型.rft, or omit work_plane_based.");
            workPlane.Set(1);
            var alwaysVertical = owner.get_Parameter(BuiltInParameter.FAMILY_ALWAYS_VERTICAL);
            if (alwaysVertical != null && !alwaysVertical.IsReadOnly)
                alwaysVertical.Set(0);
        }
#endif
    }
}
