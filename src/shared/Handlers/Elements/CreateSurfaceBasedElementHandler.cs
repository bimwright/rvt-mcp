using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class CreateSurfaceBasedElementHandler : IRevitCommand
    {
        public string Name => "create_surface_based_element";
        public string Description => "Create surface-based elements (floor, ceiling) from corner points";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""elementType"":{""type"":""string"",""description"":""floor, ceiling""},""points"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""x"":{""type"":""number""},""y"":{""type"":""number""}}}},""level"":{""type"":""string""},""typeId"":{""type"":""integer""}},""required"":[""elementType"",""points""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var elementType = request.Value<string>("elementType")?.ToLower() ?? "";
            var levelName = request.Value<string>("level");
            var typeId = request.Value<long?>("typeId");
            var points = request["points"] as JArray;

            if (points == null || points.Count < 3)
                return CommandResult.Fail("At least 3 corner points are required. Each point: {x, y} in mm.");

            if (elementType != "floor" && elementType != "ceiling")
                return CommandResult.Fail($"Element type '{elementType}' not supported. Supported: floor, ceiling");

            // A named level must exist; only an omitted level falls back to the first one.
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            var level = string.IsNullOrEmpty(levelName)
                ? levels.FirstOrDefault()
                : levels.FirstOrDefault(lv => lv.Name.Equals(levelName, StringComparison.OrdinalIgnoreCase));
            if (level == null)
                return CommandResult.Fail(string.IsNullOrEmpty(levelName)
                    ? "No level found."
                    : $"Level '{levelName}' was not found. Levels: {string.Join(", ", levels.Select(lv => lv.Name))}.");

            // Check the requested type before creating anything: a type of the wrong kind must fail, not fall back to the first type.
            if (typeId.HasValue && (elementType == "floor" || elementType == "ceiling"))
            {
                if (!RevitCompat.CanRepresentElementId(typeId.Value))
                    return CommandResult.Fail("typeId " + RevitCompat.ElementIdRangeError(typeId.Value));
                var typeElement = doc.GetElement(RevitCompat.ToElementId(typeId.Value));
                var matches = elementType == "floor" ? typeElement is FloorType : typeElement is CeilingType;
                if (!matches)
                    return CommandResult.Fail(typeElement == null
                        ? $"typeId {typeId.Value} does not exist in the document."
                        : $"typeId {typeId.Value} is a {typeElement.GetType().Name} ('{typeElement.Name}'), not a {elementType} type. Pass a {(elementType == "floor" ? "FloorType" : "CeilingType")} id, for example the typeId revit_get_element_details returns for an existing {elementType}.");
            }

            // Build curve loop from points (mm → feet)
            var curveLoop = new CurveLoop();
            for (int i = 0; i < points.Count; i++)
            {
                var pt1 = points[i];
                var pt2 = points[(i + 1) % points.Count];
                var p1 = new XYZ(pt1.Value<double>("x") / 304.8, pt1.Value<double>("y") / 304.8, 0);
                var p2 = new XYZ(pt2.Value<double>("x") / 304.8, pt2.Value<double>("y") / 304.8, 0);
                curveLoop.Append(Line.CreateBound(p1, p2));
            }

            using (var tx = new Transaction(doc, "MCP: Create " + elementType))
            {
                tx.Start();
                try
                {
                    Element created = null;
                    switch (elementType)
                    {
                        case "floor":
                            var floorTypeEl = typeId.HasValue ? doc.GetElement(RevitCompat.ToElementId(typeId.Value)) as FloorType : null;
                            if (floorTypeEl == null)
                            {
                                // Restrict to OST_Floors so the default never picks a Structural Foundation slab.
                                floorTypeEl = new FilteredElementCollector(doc)
                                    .OfClass(typeof(FloorType))
                                    .OfCategory(BuiltInCategory.OST_Floors)
                                    .FirstElement() as FloorType;
                            }
                            if (floorTypeEl == null)
                            {
                                tx.RollBack();
                                return CommandResult.Fail("No floor type loaded in the project.");
                            }
                            // Floor.Create works on both Revit 2022 and 2024 (replaces deprecated NewFloor).
                            created = Floor.Create(doc, new List<CurveLoop> { curveLoop }, floorTypeEl.Id, level.Id);
                            break;

                        case "ceiling":
                            var ceilingTypeEl = typeId.HasValue ? doc.GetElement(RevitCompat.ToElementId(typeId.Value)) as CeilingType : null;
                            if (ceilingTypeEl == null)
                            {
                                ceilingTypeEl = new FilteredElementCollector(doc)
                                    .OfClass(typeof(CeilingType))
                                    .FirstElement() as CeilingType;
                            }
                            if (ceilingTypeEl == null)
                            {
                                tx.RollBack();
                                return CommandResult.Fail("No ceiling type loaded in the project.");
                            }
                            created = Ceiling.Create(doc, new List<CurveLoop> { curveLoop }, ceilingTypeEl.Id, level.Id);
                            break;

                        default:
                            tx.RollBack();
                            return CommandResult.Fail($"Element type '{elementType}' not supported. Supported: floor, ceiling");
                    }

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    return CommandResult.Ok(new
                    {
                        elementId = RevitCompat.GetId(created.Id),
                        elementType,
                        name = created.Name,
                        category = created.Category?.Name
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to create {elementType}: {ex.Message}");
                }
            }
        }
    }
}
