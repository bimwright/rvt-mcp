using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class CreateViewHandler : IRevitCommand
    {
        public string Name => "create_view";
        public string Description => "Create a floor plan, section, or 3D view";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""viewType"":{""type"":""string"",""enum"":[""FloorPlan"",""CeilingPlan"",""Section"",""Elevation"",""3D"",""Sheet"",""floorplan"",""3d""]},""level"":{""type"":""string""},""name"":{""type"":""string""}},""required"":[""viewType""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var viewType = request.Value<string>("viewType")?.ToLower() ?? "";
            var levelName = request.Value<string>("level");
            var name = request.Value<string>("name");

            var isFloorPlan = viewType == "floorplan" || viewType == "floor plan";
            var isThreeD = viewType == "3d" || viewType == "3dview";
            if (!isFloorPlan && !isThreeD)
                return CommandResult.Fail($"View type '{viewType}' not supported. Supported: floorplan, 3d");

            // Resolve level before starting a transaction: a named level must exist; only an omitted level uses the lowest elevation.
            Level level = null;
            if (isFloorPlan)
            {
                var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
                level = string.IsNullOrEmpty(levelName)
                    ? levels.OrderBy(lv => lv.Elevation).FirstOrDefault()
                    : levels.FirstOrDefault(lv => lv.Name.Equals(levelName, StringComparison.OrdinalIgnoreCase));
                if (level == null)
                    return CommandResult.Fail(string.IsNullOrEmpty(levelName)
                        ? "No level found in the project."
                        : $"Level '{levelName}' was not found. Levels: {string.Join(", ", levels.Select(lv => lv.Name))}.");
            }

            using (var tx = new Transaction(doc, "MCP: Create View"))
            {
                tx.Start();
                try
                {
                    View created = null;

                    if (isFloorPlan)
                    {
                        var floorPlanType = new FilteredElementCollector(doc)
                            .OfClass(typeof(ViewFamilyType))
                            .Cast<ViewFamilyType>()
                            .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.FloorPlan);
                        if (floorPlanType == null)
                        {
                            tx.RollBack();
                            return CommandResult.Fail("No floor plan view family type found.");
                        }
                        created = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    }
                    else
                    {
                        var threeDType = new FilteredElementCollector(doc)
                            .OfClass(typeof(ViewFamilyType))
                            .Cast<ViewFamilyType>()
                            .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.ThreeDimensional);
                        if (threeDType == null)
                        {
                            tx.RollBack();
                            return CommandResult.Fail("No 3D view family type found.");
                        }
                        created = View3D.CreateIsometric(doc, threeDType.Id);
                    }

                    if (!string.IsNullOrEmpty(name))
                        created.Name = name;

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    return CommandResult.Ok(new
                    {
                        elementId = RevitCompat.GetId(created.Id),
                        viewName = created.Name,
                        viewType = created.ViewType.ToString()
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to create view: {ex.Message}");
                }
            }
        }
    }
}
