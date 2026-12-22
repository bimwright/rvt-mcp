using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetStructuralLoadHandler : IRevitCommand
    {
        public string Name => "set_structural_load";
        public string Description => "Update force/moment components of an existing structural load. action='update' supported; action='create' returns not_implemented (deferred).";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""action"":{""type"":""string"",""enum"":[""create"",""update""]},""load_id"":{""type"":""integer""},""force_x"":{""type"":""number""},""force_y"":{""type"":""number""},""force_z"":{""type"":""number""},""moment_x"":{""type"":""number""},""moment_y"":{""type"":""number""},""moment_z"":{""type"":""number""},""dry_run"":{""type"":""boolean"",""default"":false}},""required"":[""action""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");

            var req = JObject.Parse(paramsJson ?? "{}");
            var action = (req.Value<string>("action") ?? "").ToLowerInvariant();

            if (action == "create")
            {
                return CommandResult.Ok(new
                {
                    status = "not_implemented",
                    reason = "Load creation is not implemented yet; PointLoad/LineLoad/AreaLoad.Create still need checking on Revit 2022-2027. Use action=update on an existing load."
                });
            }

            if (action != "update")
                return CommandResult.Fail("action must be 'update' (create is deferred).");

            var loadId = req.Value<long?>("load_id");
            if (!loadId.HasValue) return CommandResult.Fail("load_id is required for update.");

            var load = doc.GetElement(RevitCompat.ToElementId(loadId.Value));
            if (load == null) return CommandResult.Fail($"load_id {loadId} not found.");

            var dryRun = req.Value<bool?>("dry_run") ?? false;
            var fields = new JObject();

            using (var tx = new Transaction(doc, "RvtMcp: Update structural load"))
            {
                if (!dryRun) tx.Start();
                try
                {
                    SetIfPresent(load, BuiltInParameter.LOAD_FORCE_FX, req, "force_x", dryRun, fields);
                    SetIfPresent(load, BuiltInParameter.LOAD_FORCE_FY, req, "force_y", dryRun, fields);
                    SetIfPresent(load, BuiltInParameter.LOAD_FORCE_FZ, req, "force_z", dryRun, fields);
                    SetIfPresent(load, BuiltInParameter.LOAD_MOMENT_MX, req, "moment_x", dryRun, fields);
                    SetIfPresent(load, BuiltInParameter.LOAD_MOMENT_MY, req, "moment_y", dryRun, fields);
                    SetIfPresent(load, BuiltInParameter.LOAD_MOMENT_MZ, req, "moment_z", dryRun, fields);

                    if (!dryRun && tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    return CommandResult.Ok(new
                    {
                        dry_run = dryRun,
                        load_id = loadId.Value,
                        changed_fields = dryRun ? 0 : fields.Count,
                        status = fields.Count == 0 ? "no_changes" : dryRun ? "planned" : "updated",
                        fields
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed to update load, nothing was changed: {ex.Message}");
                }
            }
        }

        // Line and area loads keep their forces in other parameters, so a component can be missing here.
        private static void SetIfPresent(Element element, BuiltInParameter builtInParameter, JObject request, string key, bool dryRun, JObject fields)
        {
            var value = request.Value<double?>(key);
            if (!value.HasValue) return;

            var parameter = element.get_Parameter(builtInParameter);
            if (!ParameterWriter.TryWrite(parameter, value.Value, dryRun, out var error))
                throw new InvalidOperationException(key + ": " + error);
            var field = ParameterWriter.Stored(parameter);
            if (dryRun)
                ParameterWriter.AddPlanned(field, parameter, value.Value);
            fields[key] = field;
        }
    }
}
