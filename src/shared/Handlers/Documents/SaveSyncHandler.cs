using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Documents;

namespace RvtMcp.Plugin.Handlers
{
    public sealed class SaveSyncHandler : IRevitCommand
    {
        public string Name => "save_sync";
        public string Description => "Save the active project or family, save it to a new file, or synchronize a workshared local copy with its central model.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""action"":{""type"":""string"",""enum"":[""save"",""save_as"",""sync""]},""save_as_path"":{""type"":""string""},""comment"":{""type"":""string""},""relinquish_user_worksets"":{""type"":""boolean""},""allow_format_upgrade"":{""type"":""boolean""}}}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var args = JObject.Parse(paramsJson);
            var action = args.Value<string>("action") ?? SaveSyncPolicy.Save;
            var saveAsPath = args.Value<string>("save_as_path");
            var comment = args.Value<string>("comment");
            var relinquishUserWorksets = args.Value<bool?>("relinquish_user_worksets") ?? false;
            var allowUpgrade = args.Value<bool?>("allow_format_upgrade") ?? false;
            var argumentError = SaveSyncPolicy.CheckArguments(action, saveAsPath, comment, relinquishUserWorksets, allowUpgrade);
            if (argumentError != null) return CommandResult.Fail(argumentError);

            var doc = app.ActiveUIDocument?.Document;
            if (action == SaveSyncPolicy.Sync)
                return CentralSynchronizer.Synchronize(app, doc, SaveSyncPolicy.SyncComment(comment), relinquishUserWorksets);
            if (action == SaveSyncPolicy.SaveAs)
            {
                var outcome = DocumentLifecycleSupport.SaveAsNew(app, doc, saveAsPath.Trim().Trim('"'), out var error);
                return outcome == null ? CommandResult.Fail(error) : CommandResult.Ok(outcome.ToDto());
            }
            var prep = DocumentLifecycleSupport.Prepare(app, doc, allowUpgrade, false);
            if (prep.Error != null && prep.Error != "no_changes") return CommandResult.Fail(prep.Error);
            return CommandResult.Ok(DocumentLifecycleSupport.Save(app, prep).ToDto());
        }
    }
}
