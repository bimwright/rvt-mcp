using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetMaterialIdentityHandler : IRevitCommand
    {
        public string Name => "set_material_identity";
        public string Description => "Set identity parameters for a material";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""properties"": {
    ""material_id"": { ""type"": ""integer"" },
    ""material_name"": { ""type"": ""string"" },
    ""manufacturer"": { ""type"": ""string"" },
    ""model"": { ""type"": ""string"" },
    ""cost"": { ""type"": ""string"" },
    ""keynote"": { ""type"": ""string"" },
    ""mark"": { ""type"": ""string"" },
    ""url"": { ""type"": ""string"" },
    ""material_class"": { ""type"": ""string"" },
    ""material_category"": { ""type"": ""string"" },
    ""dry_run"": { ""type"": ""boolean"", ""default"": false }
  }
}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try
            {
                request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (JsonException ex)
            {
                return CommandResult.Fail("Parameters must be a JSON object: " + ex.Message);
            }

            var materialId = request.Value<long?>("material_id");
            var materialName = request.Value<string>("material_name") ?? "";

            Material mat = null;
            var allMats = new FilteredElementCollector(doc)
                .OfClass(typeof(Material))
                .Cast<Material>()
                .ToList();

            if (materialId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(materialId.Value))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(materialId.Value));

                var elId = RevitCompat.ToElementId(materialId.Value);
                mat = doc.GetElement(elId) as Material;
                if (mat == null)
                    return CommandResult.Fail($"Material with ID {materialId} not found.");
            }
            else if (!string.IsNullOrEmpty(materialName))
            {
                var matching = allMats
                    .Where(m => m.Name.Equals(materialName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matching.Count == 0)
                    return CommandResult.Fail($"Material with name '{materialName}' not found.");
                if (matching.Count > 1)
                    return CommandResult.Fail($"Multiple materials found with name '{materialName}'. Please use material_id.");

                mat = matching[0];
            }
            else
            {
                return CommandResult.Fail("Either material_id or material_name must be supplied.");
            }

            var manufacturer = request.Value<string>("manufacturer");
            var model = request.Value<string>("model");
            var cost = request.Value<string>("cost");
            var keynote = request.Value<string>("keynote");
            var mark = request.Value<string>("mark");
            var url = request.Value<string>("url");
            var materialClass = request.Value<string>("material_class");
            var materialCategory = request.Value<string>("material_category");

            int attemptedCount = 0;
            if (materialClass != null) attemptedCount++;
            if (materialCategory != null) attemptedCount++;
            if (manufacturer != null) attemptedCount++;
            if (model != null) attemptedCount++;
            if (cost != null) attemptedCount++;
            if (keynote != null) attemptedCount++;
            if (mark != null) attemptedCount++;
            if (url != null) attemptedCount++;

            if (attemptedCount == 0)
                return CommandResult.Fail("No identity fields were provided for update.");

            var dryRun = request.Value<bool?>("dry_run") ?? false;
            var fields = new Dictionary<string, JObject>();
            int successCount = 0;

            void Apply(string key, BuiltInParameter bip, string label, string value)
            {
                if (value == null) return;
                fields[key] = SetIdentityField(mat, bip, label, value, dryRun, out var done);
                if (done) successCount++;
            }

            using (var tx = new Transaction(doc, "RvtMcp: set material identity"))
            {
                if (!dryRun) tx.Start();
                try
                {
                    if (materialClass != null)
                    {
                        if (!dryRun) mat.MaterialClass = materialClass;
                        fields["material_class"] = new JObject { ["status"] = dryRun ? "planned" : "set", ["value"] = mat.MaterialClass };
                        if (dryRun) fields["material_class"]["planned_value"] = materialClass;
                        successCount++;
                    }
                    if (materialCategory != null)
                    {
                        if (!dryRun) mat.MaterialCategory = materialCategory;
                        fields["material_category"] = new JObject { ["status"] = dryRun ? "planned" : "set", ["value"] = mat.MaterialCategory };
                        if (dryRun) fields["material_category"]["planned_value"] = materialCategory;
                        successCount++;
                    }

                    Apply("manufacturer", BuiltInParameter.ALL_MODEL_MANUFACTURER, "Manufacturer", manufacturer);
                    Apply("model", BuiltInParameter.ALL_MODEL_MODEL, "Model", model);
                    Apply("cost", BuiltInParameter.ALL_MODEL_COST, "Cost", cost);
                    Apply("keynote", BuiltInParameter.KEYNOTE_PARAM, "Keynote", keynote);
                    Apply("mark", BuiltInParameter.ALL_MODEL_MARK, "Mark", mark);
                    Apply("url", BuiltInParameter.INVALID, "URL", url);

                    if (successCount == 0)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        return CommandResult.Fail("All supplied fields failed to set (they were either not found or read-only).");
                    }

                    if (!dryRun)
                    {
                        var commitStatus = tx.Commit();
                        if (commitStatus != TransactionStatus.Committed)
                            return CommandResult.Fail($"Transaction did not commit. Status: {commitStatus}.");
                    }

                    return CommandResult.Ok(new
                    {
                        dry_run = dryRun,
                        updated = !dryRun,
                        material_id = RevitCompat.GetId(mat.Id),
                        name = mat.Name,
                        fields,
                        error = (string)null
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail("Failed to set material identity, nothing was changed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Sets one field and returns its status with the value Revit holds afterwards. A value Revit does not
        /// take is an error for the whole call: until now it was reported as "set" and the old value stayed.
        /// </summary>
        private static JObject SetIdentityField(Material mat, BuiltInParameter bip, string name, string value, bool dryRun, out bool done)
        {
            done = false;
            Parameter p = null;
            try
            {
                if (bip != BuiltInParameter.INVALID)
                    p = mat.get_Parameter(bip);
            }
            catch { }

            if (p == null)
            {
                try
                {
                    p = mat.LookupParameter(name);
                }
                catch { }
            }

            if (p == null)
                return new JObject { ["status"] = "not_found" };
            if (p.IsReadOnly)
                return new JObject { ["status"] = "read_only" };

            string error;
            object planned = value;
            if (p.StorageType == StorageType.String)
            {
                ParameterWriter.TryWrite(p, value, dryRun, out error);
            }
            else if (p.StorageType == StorageType.Double && InvariantNumber.TryParse(value, out var number))
            {
                planned = number;
                ParameterWriter.TryWrite(p, number, dryRun, out error);
            }
            else if (p.StorageType == StorageType.Integer && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            {
                planned = integer;
                ParameterWriter.TryWrite(p, integer, dryRun, out error);
            }
            else
            {
                // Revit reads "2,5" by the project's digit grouping and may store 25, so it never gets a number with a comma.
                if (p.StorageType == StorageType.Double && (InvariantNumber.LooksLikeNumber(value) || Regex.IsMatch(value, @"\d,\d")))
                    throw new ArgumentException($"{name} '{value}' is not a valid number. {InvariantNumber.FormatHint}");

                if (ParameterWriter.TryWriteDisplay(p, value, dryRun, out var read, out error) && read.HasValue)
                {
                    planned = read.Value;
                    error = OtherNumberRead(value, read.Value);
                }
            }

            if (error != null)
                throw new ArgumentException($"{name} '{value}' was not stored. {error}" +
                    (p.StorageType == StorageType.Double ? " Pass a plain number, for example 2.5." : ""));

            done = true;
            var field = ParameterWriter.Stored(p);
            field["status"] = dryRun ? "planned" : "set";
            if (dryRun)
                ParameterWriter.AddPlanned(field, p, planned);
            return field;
        }

        // A project with a decimal comma reads "$1.234" as 1234.
        private static string OtherNumberRead(string text, double read)
        {
            var numbers = Regex.Matches(text, @"[\d.]*\d[\d.]*");
            if (text.TrimStart().StartsWith("=", StringComparison.Ordinal) || numbers.Count != 1
                || !InvariantNumber.TryParse(numbers[0].Value, out var expected)
                || Math.Abs(Math.Abs(read) - expected) <= 1e-9 * Math.Max(1, expected))
                return null;
            return "Revit read it as " + read.ToString("R", CultureInfo.InvariantCulture) + " with this project's number format.";
        }
    }
}
