using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class CreateRoomHandler : IRevitCommand
    {
        public string Name => "create_room";
        public string Description => "Create and place a room at a specified location";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""x"":{""type"":""number""},""y"":{""type"":""number""},""level"":{""type"":""string""},""name"":{""type"":""string""},""number"":{""type"":""string""}},""required"":[""x"",""y""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var x = request.Value<double>("x");
            var y = request.Value<double>("y");
            var levelName = request.Value<string>("level");
            var roomName = request.Value<string>("name");
            var roomNumber = request.Value<string>("number");

            var point = new UV(x / 304.8, y / 304.8);

            // NewRoom needs only the level, not a plan view of it.
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            var level = string.IsNullOrEmpty(levelName)
                ? levels.FirstOrDefault()
                : levels.FirstOrDefault(lv => lv.Name.Equals(levelName, StringComparison.OrdinalIgnoreCase));
            if (level == null)
                return CommandResult.Fail(string.IsNullOrEmpty(levelName)
                    ? "No level found."
                    : $"Level '{levelName}' was not found. Levels: {string.Join(", ", levels.Select(lv => lv.Name))}.");

            using (var tx = new Transaction(doc, "MCP: Create Room"))
            {
                tx.Start();
                var failures = new SafeFailuresPreprocessor();
                tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(failures));
                try
                {
                    var room = doc.Create.NewRoom(level, point);
                    if (!string.IsNullOrEmpty(roomName))
                        room.Name = roomName;
                    if (!string.IsNullOrEmpty(roomNumber))
                        room.Number = roomNumber;

                    var commitStatus = tx.Commit();
                    if (commitStatus != TransactionStatus.Committed)
                        return CommandResult.Fail("Create room transaction did not commit. Status: " + commitStatus
                            + (failures.Messages.Count > 0 ? ". " + string.Join("; ", failures.Messages) : ""));

                    return CommandResult.Ok(new
                    {
                        elementId = RevitCompat.GetId(room.Id),
                        name = room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString(),   // Room.Name reads back as "name number"
                        number = room.Number,
                        level = level.Name,
                        warnings = failures.HadWarnings ? failures.Messages : null
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to create room: {ex.Message}");
                }
            }
        }
    }
}
