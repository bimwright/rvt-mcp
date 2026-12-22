using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class CreateStructuralWallHandler : IRevitCommand
    {
        public string Name => "create_structural_wall";
        public string Description => "Create a structural wall (isStructural=true) between two points on a level. Uses Wall.Create with structural flag.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""wall_type_id"":{""type"":""integer""},""wall_type_name"":{""type"":""string""},""start_x_mm"":{""type"":""number""},""start_y_mm"":{""type"":""number""},""end_x_mm"":{""type"":""number""},""end_y_mm"":{""type"":""number""},""level_id"":{""type"":""integer""},""level_name"":{""type"":""string""},""height_mm"":{""type"":""number""}},""required"":[""start_x_mm"",""start_y_mm"",""end_x_mm"",""end_y_mm""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");

            var req = JObject.Parse(paramsJson ?? "{}");
            var typeId = req.Value<long?>("wall_type_id");
            var typeName = req.Value<string>("wall_type_name");
            var sx = req.Value<double?>("start_x_mm") ?? 0;
            var sy = req.Value<double?>("start_y_mm") ?? 0;
            var ex = req.Value<double?>("end_x_mm") ?? 0;
            var ey = req.Value<double?>("end_y_mm") ?? 0;
            var levelId = req.Value<long?>("level_id");
            var levelName = req.Value<string>("level_name");
            var heightMm = req.Value<double?>("height_mm") ?? 3000;

            var levelError = ResolveLevel(doc, levelId, levelName, out var level);
            if (levelError != null) return CommandResult.Fail(levelError);

            var wallTypeError = ResolveWallType(doc, typeId, typeName, out var wallType);
            if (wallTypeError != null) return CommandResult.Fail(wallTypeError);

            var start = new XYZ(sx / 304.8, sy / 304.8, 0);
            var end = new XYZ(ex / 304.8, ey / 304.8, 0);
            if (start.DistanceTo(end) < 1e-6)
                return CommandResult.Fail("start and end points are identical.");
            var line = Line.CreateBound(start, end);

            using (var tx = new Transaction(doc, "RvtMcp: Create structural wall"))
            {
                tx.Start();
                try
                {
                    var wall = Wall.Create(doc, line, level.Id, true); // isStructural=true
                    var height = wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM);
                    if (!ParameterWriter.TryWrite(height, heightMm / 304.8, false, out var heightError))
                        throw new InvalidOperationException("height_mm: " + heightError + " No wall was created.");

                    if (wallType != null) wall.WallType = wallType;

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    return CommandResult.Ok(new
                    {
                        created_id = RevitCompat.GetId(wall.Id),
                        wall_type_id = RevitCompat.GetId(wall.WallType.Id),
                        level_id = RevitCompat.GetId(level.Id),
                        height_mm = Math.Round(height.AsDouble() * 304.8, 1),
                        is_structural = true
                    });
                }
                catch (Exception ex_)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to create structural wall: {ex_.Message}");
                }
            }
        }

        private static string ResolveWallType(Document doc, long? typeId, string typeName, out WallType wallType)
        {
            wallType = null;
            if (typeId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(typeId.Value))
                    return "wall_type_id " + RevitCompat.ElementIdRangeError(typeId.Value);
                var element = doc.GetElement(RevitCompat.ToElementId(typeId.Value));
                wallType = element as WallType;
                if (wallType == null)
                    return element == null
                        ? $"wall_type_id {typeId.Value} does not exist in the document."
                        : $"wall_type_id {typeId.Value} is a {element.GetType().Name} ('{element.Name}'), not a wall type.";
                return null;
            }
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                var types = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().ToList();
                wallType = types.FirstOrDefault(t => t.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase));
                if (wallType == null)
                    return $"Wall type '{typeName}' was not found.";
            }
            return null;
        }

        private static string ResolveLevel(Document doc, long? levelId, string levelName, out Level level)
        {
            level = null;
            if (levelId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(levelId.Value))
                    return "level_id " + RevitCompat.ElementIdRangeError(levelId.Value);
                var element = doc.GetElement(RevitCompat.ToElementId(levelId.Value));
                level = element as Level;
                if (level == null)
                    return element == null
                        ? $"level_id {levelId.Value} does not exist in the document."
                        : $"level_id {levelId.Value} is a {element.GetType().Name} ('{element.Name}'), not a level.";
                return null;
            }
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            if (!string.IsNullOrWhiteSpace(levelName))
            {
                level = levels.FirstOrDefault(l => l.Name.Equals(levelName, StringComparison.OrdinalIgnoreCase));
                if (level == null)
                    return $"Level '{levelName}' was not found. Levels: {string.Join(", ", levels.Select(l => l.Name))}.";
                return null;
            }
            level = levels.OrderBy(l => l.Elevation).FirstOrDefault();
            return level == null ? "No level found in the project." : null;
        }
    }
}
