using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class DetectSystemElementsHandler : IRevitCommand
    {
        public string Name => "detect_system_elements";
        public string Description => "Detect the elements connected to a seed element within its MEP system (the first system found on the seed's connectors; connectors of other systems are not followed) and return counts plus bounded element-ID previews by category.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""elementId"":{""type"":""integer"",""description"":""Element ID to trace connected system""},""start_element"":{""type"":""integer"",""default"":0,""minimum"":0},""max_elements"":{""type"":""integer"",""default"":500,""minimum"":1,""maximum"":5000}},""required"":[""elementId""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var elementId = request.Value<long?>("elementId");
            var startElement = request.Value<int?>("start_element") ?? 0;
            var maxElements = request.Value<int?>("max_elements") ?? 500;
            if (startElement < 0)
                return CommandResult.Fail("start_element must be at least 0.");
            if (maxElements < 1 || maxElements > 5000)
                return CommandResult.Fail("max_elements must be between 1 and the hard maximum of 5000.");
            if (elementId == null)
                return CommandResult.Fail("elementId is required.");

            var seedElement = doc.GetElement(RevitCompat.ToElementId(elementId.Value));
            if (seedElement == null)
                return CommandResult.Fail($"Element {elementId.Value} not found in model.");

            // Get the ConnectorManager for the seed element
            ConnectorManager seedCm = GetConnectorManager(seedElement);
            if (seedCm == null)
                return CommandResult.Fail($"Element {elementId.Value} has no MEP connectors.");

            // BFS traversal
            var visited = new HashSet<long>();
            var queue = new Queue<Element>();
            visited.Add(RevitCompat.GetId(seedElement.Id));
            queue.Enqueue(seedElement);

            string systemName = null;
            long? systemId = null;

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                ConnectorManager cm = GetConnectorManager(current);
                if (cm == null) continue;

                foreach (Connector connector in cm.Connectors)
                {
                    MEPSystem connectorSystem = null;
                    try { connectorSystem = connector.MEPSystem; } catch { }

                    // The system is the first one found on the seed. Equipment joins several systems
                    // (supply and return on one unit), so a connector of another system is not followed.
                    if (connectorSystem != null)
                    {
                        var connectorSystemId = RevitCompat.GetId(connectorSystem.Id);
                        if (systemId == null)
                        {
                            systemId = connectorSystemId;
                            try { systemName = connectorSystem.Name; } catch { }
                        }
                        else if (connectorSystemId != systemId.Value)
                            continue;
                    }

                    ConnectorSet refs;
                    try { refs = connector.AllRefs; } catch { continue; }

                    foreach (Connector refConn in refs)
                    {
                        var owner = refConn.Owner;
                        if (owner == null) continue;

                        // Skip logical connectors: system pseudo-connectors with no real element, and the
                        // MEPSystem element itself, which AllRefs lists but is not part of the network.
                        if (owner is MEPSystem) continue;
                        long ownerId = RevitCompat.GetId(owner.Id);
                        if (ownerId <= 0) continue;
                        if (visited.Contains(ownerId)) continue;

                        visited.Add(ownerId);
                        queue.Enqueue(owner);
                    }
                }
            }

            // Classify elements by category; every element lands in one bucket, so the counts add up to elementCount.
            var pipes = new List<long>();
            var ducts = new List<long>();
            var fittings = new List<long>();
            var accessories = new List<long>();
            var terminals = new List<long>();
            var equipment = new List<long>();
            var other = new List<long>();

            // Bounding box aggregation (in feet, convert at end)
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            bool hasBounds = false;

            foreach (long id in visited)
            {
                var el = doc.GetElement(RevitCompat.ToElementId(id));
                if (el == null) continue;

                // Classify
                long catId = RevitCompat.GetIdOrNull(el.Category?.Id) ?? 0;
                if (catId == (long)BuiltInCategory.OST_PipeCurves || catId == (long)BuiltInCategory.OST_FlexPipeCurves)
                    pipes.Add(id);
                else if (catId == (long)BuiltInCategory.OST_DuctCurves || catId == (long)BuiltInCategory.OST_FlexDuctCurves)
                    ducts.Add(id);
                else if (catId == (long)BuiltInCategory.OST_PipeFitting || catId == (long)BuiltInCategory.OST_DuctFitting)
                    fittings.Add(id);
                else if (catId == (long)BuiltInCategory.OST_PipeAccessory || catId == (long)BuiltInCategory.OST_DuctAccessory)
                    accessories.Add(id);
                else if (catId == (long)BuiltInCategory.OST_DuctTerminal || catId == (long)BuiltInCategory.OST_PlumbingFixtures
                    || catId == (long)BuiltInCategory.OST_Sprinklers)
                    terminals.Add(id);
                else if (catId == (long)BuiltInCategory.OST_MechanicalEquipment)
                    equipment.Add(id);
                else
                    other.Add(id);

                // Aggregate bounding box
                BoundingBoxXYZ bb = null;
                try { bb = el.get_BoundingBox(null); } catch { }
                if (bb == null) continue;

                hasBounds = true;
                if (bb.Min.X < minX) minX = bb.Min.X;
                if (bb.Min.Y < minY) minY = bb.Min.Y;
                if (bb.Min.Z < minZ) minZ = bb.Min.Z;
                if (bb.Max.X > maxX) maxX = bb.Max.X;
                if (bb.Max.Y > maxY) maxY = bb.Max.Y;
                if (bb.Max.Z > maxZ) maxZ = bb.Max.Z;
            }

            const double feetToMm = 304.8;

            object boundingBox = hasBounds
                ? (object)new
                {
                    minX = Math.Round(minX * feetToMm, 1),
                    minY = Math.Round(minY * feetToMm, 1),
                    minZ = Math.Round(minZ * feetToMm, 1),
                    maxX = Math.Round(maxX * feetToMm, 1),
                    maxY = Math.Round(maxY * feetToMm, 1),
                    maxZ = Math.Round(maxZ * feetToMm, 1)
                }
                : null;

            var buckets = new[] { pipes, ducts, fittings, accessories, terminals, equipment, other };
            long[] Preview(List<long> ids) => ids.OrderBy(id => id).Skip(startElement).Take(maxElements).ToArray();
            var pipePreview = Preview(pipes);
            var ductPreview = Preview(ducts);
            var fittingPreview = Preview(fittings);
            var accessoryPreview = Preview(accessories);
            var terminalPreview = Preview(terminals);
            var equipmentPreview = Preview(equipment);
            var otherPreview = Preview(other);
            var classifiedCount = buckets.Sum(b => b.Count) - other.Count;
            var returnedCount = new[] { pipePreview, ductPreview, fittingPreview, accessoryPreview, terminalPreview, equipmentPreview, otherPreview }.Sum(p => p.Length);
            var truncated = buckets.Any(b => b.Count > startElement + maxElements);

            return CommandResult.Ok(new
            {
                systemName,
                elementCount = visited.Count,
                classified_element_count = classifiedCount,
                start_element = startElement,
                max_elements_per_category = maxElements,
                returned_element_id_count = returnedCount,
                truncated,
                next_element = truncated ? (int?)(startElement + maxElements) : null,
                boundingBox,
                by_category_counts = new
                {
                    pipes = pipes.Count,
                    ducts = ducts.Count,
                    fittings = fittings.Count,
                    accessories = accessories.Count,
                    terminals = terminals.Count,
                    equipment = equipment.Count,
                    other = other.Count
                },
                byCategory = new
                {
                    pipes = pipePreview,
                    ducts = ductPreview,
                    fittings = fittingPreview,
                    accessories = accessoryPreview,
                    terminals = terminalPreview,
                    equipment = equipmentPreview,
                    other = otherPreview
                }
            });
        }

        private static ConnectorManager GetConnectorManager(Element el)
        {
            try
            {
                if (el is MEPCurve curve)
                    return curve.ConnectorManager;

                if (el is FamilyInstance fi)
                    return fi.MEPModel?.ConnectorManager;
            }
            catch { }

            return null;
        }
    }
}
