using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Tools that write parameters of existing elements must report what Revit stored. The seam's parameters can
/// refuse a value (Set returns false) or accept it without storing it (Set returns true), which is how
/// Revit 2022 was seen to behave. Every reply carries the seam's values before and after the call.
/// </summary>
public class ParameterWriteHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Annotations/ApplyKeynoteToElementHandler.cs",
        "src/shared/Handlers/Documents/SetProjectInfoHandler.cs",
        "src/shared/Handlers/Families/DuplicateFamilyTypeHandler.cs",
        "src/shared/Handlers/Materials/AssignMaterialToElementHandler.cs",
        "src/shared/Handlers/Materials/MaterialAssignmentInput.cs",
        "src/shared/Handlers/Materials/SetMaterialIdentityHandler.cs",
        "src/shared/Handlers/Organization/AssignElementsToWorksetHandler.cs",
        "src/shared/Handlers/Organization/SetElementPhaseHandler.cs",
        "src/shared/Handlers/Parameters/ParameterUpdateSummary.cs",
        "src/shared/Handlers/Parameters/SetElementParameterValuesHandler.cs",
        "src/shared/Handlers/Parameters/SetParameterValueByGuidHandler.cs",
        "src/shared/Handlers/Parameters/SetTypeParameterValuesHandler.cs",
        "src/shared/Handlers/Sheets/SetTitleblockParametersHandler.cs",
        "src/shared/Handlers/Structural/CreateStructuralColumnHandler.cs",
        "src/shared/Handlers/Structural/SetStructuralLoadHandler.cs",
        "src/shared/Handlers/Views/SetViewPhaseHandler.cs",
        "src/shared/Infrastructure/ParameterSpecResolver.cs",
        "src/shared/Infrastructure/ParameterUnitConverter.cs",
        "src/shared/Infrastructure/ParameterWriter.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    private static JObject Run(string handler, object request, bool commaProject = false)
        => Probe.Value(new JObject { ["handler"] = handler, ["request"] = JObject.FromObject(request), ["comma"] = commaProject }.ToString());

    private static JObject Succeeded(JObject result)
    {
        Assert.True(result.Value<bool>("success"), result.ToString());
        return (JObject)result["data"]!;
    }

    private static string Refused(JObject result)
    {
        Assert.False(result.Value<bool>("success"), result.ToString());
        AssertUnchanged(result);
        return result.Value<string>("error")!;
    }

    private static void AssertUnchanged(JObject result)
        => Assert.True(JToken.DeepEquals(result["before"], result["after"]), "The model changed: " + result);

    // ---- set_material_identity

    [Theory]
    [InlineData("abc")]
    [InlineData("N/A")]
    [InlineData("100 USD")]
    [InlineData("100 VND/m2")]
    [InlineData("")]
    [InlineData("$1,234")]
    [InlineData("2,5")]
    public void Material_cost_revit_cannot_read_cancels_the_whole_call(string cost)
    {
        foreach (var comma in new[] { false, true })
        {
            var error = Refused(Run("SetMaterialIdentityHandler", new { material_id = 400, mark = "M1", cost }, comma));
            Assert.Contains($"Cost '{cost}'", error);
            Assert.Contains("2.5", error);
        }
    }

    [Theory]
    [InlineData("2.5", 2.5)]
    [InlineData("$2.50", 2.5)]
    [InlineData("=2*3", 6)]
    [InlineData("$.50", 0.5)]
    public void Material_cost_returns_the_stored_number(string cost, double stored)
    {
        var result = Run("SetMaterialIdentityHandler", new { material_id = 400, cost });
        var field = Succeeded(result)["fields"]!["cost"]!;
        Assert.Equal("set", field.Value<string>("status"));
        Assert.Equal(stored, field.Value<double>("value"));
        Assert.Equal(stored, result["after"]!.Value<double>("400.Cost"));
    }

    [Fact]
    public void Material_cost_read_as_another_number_by_the_project_is_refused()
    {
        // A project with a decimal comma reads the dot as digit grouping.
        foreach (var dry_run in new[] { false, true })
        {
            var error = Refused(Run("SetMaterialIdentityHandler", new { material_id = 400, cost = "$1.234", dry_run }, commaProject: true));
            Assert.Contains("Revit read it as 1234", error);
        }
    }

    [Fact]
    public void Material_identity_reports_missing_and_read_only_fields_and_sets_the_rest()
    {
        var fields = Succeeded(Run("SetMaterialIdentityHandler",
            new { material_id = 400, manufacturer = "ACME", keynote = "03", url = "http://a", material_class = "Metal" }))["fields"]!;
        Assert.Equal("ACME", fields["manufacturer"]!.Value<string>("value"));
        Assert.Equal("Metal", fields["material_class"]!.Value<string>("value"));
        Assert.Equal("read_only", fields["keynote"]!.Value<string>("status"));
        Assert.Equal("not_found", fields["url"]!.Value<string>("status"));
    }

    [Fact]
    public void Material_identity_value_revit_does_not_store_is_refused()
        => Assert.Contains("did not store", Refused(Run("SetMaterialIdentityHandler", new { material_id = 400, manufacturer = "ACME", model = "ignored" })));

    // ---- assign_material_to_element

    [Theory]
    [InlineData("Type")]
    [InlineData("Phase Created")]
    [InlineData("Comments")]
    public void Assign_material_refuses_a_parameter_that_is_not_a_material(string parameter)
        => Assert.Contains($"no writable material parameter named '{parameter}'",
            Refused(Run("AssignMaterialToElementHandler", new { element_ids = new[] { 100 }, material_id = 400, parameter_name = parameter })));

    [Fact]
    public void Assign_material_reports_the_previous_and_stored_material()
    {
        var result = Run("AssignMaterialToElementHandler", new { element_ids = new[] { 100 }, material_id = 400, parameter_name = "Body Material" });
        var item = Succeeded(result)["results"]![0]!;
        Assert.Equal(401, item.Value<int>("previous_material_id"));
        Assert.Equal(400, item.Value<int>("stored_material_id"));
        Assert.Equal(400, result["after"]!.Value<int>("100.Body Material"));
    }

    [Fact]
    public void Assign_material_rolls_back_every_element_when_one_is_not_stored()
        => Assert.Contains("Element 101", Refused(Run("AssignMaterialToElementHandler",
            new { element_ids = new[] { 100, 101 }, material_id = 400, parameter_name = "Body Material" })));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Assign_material_to_a_layer_checks_the_stored_layer(bool stored)
    {
        var result = Run("AssignMaterialToElementHandler",
            new { element_ids = new[] { stored ? 110 : 111 }, material_id = 400, compound_layer_index = 0, allow_type_mutation = true });
        if (stored)
        {
            Assert.Equal("set", Succeeded(result)["results"]![0]!.Value<string>("status"));
            Assert.Equal(400, result["after"]!.Value<int>("210.layer"));
        }
        else
        {
            Assert.Contains("did not store the material on layer 0", Refused(result));
        }
    }

    // ---- set_structural_load

    [Fact]
    public void Structural_load_returns_the_stored_components()
    {
        var result = Run("SetStructuralLoadHandler", new { action = "update", load_id = 300, force_x = 5.5 });
        var data = Succeeded(result);
        Assert.Equal("updated", data.Value<string>("status"));
        Assert.Equal(1, data.Value<int>("changed_fields"));
        Assert.Equal(5.5, data["fields"]!["force_x"]!.Value<double>("value"));
        Assert.Equal(5.5, result["after"]!.Value<double>("300.FX"));
    }

    [Theory]
    [InlineData("force_z", "rejected")]
    [InlineData("force_y", "did not store")]
    [InlineData("moment_x", "not found")]
    public void Structural_load_component_that_cannot_be_set_cancels_the_call(string component, string reason)
    {
        var error = Refused(Run("SetStructuralLoadHandler",
            new JObject { ["action"] = "update", ["load_id"] = 300, ["force_x"] = 5.5, [component] = 7 }));
        Assert.Contains(component, error);
        Assert.Contains(reason, error);
    }

    // ---- duplicate_family_type

    [Fact]
    public void Duplicate_type_converts_every_length_kind_from_millimetres()
    {
        var result = Run("DuplicateFamilyTypeHandler", new
        {
            source_type_id = "200",
            new_type_name = "Copy",
            type_parameter_overrides = new JObject { ["Nominal Size"] = 100, ["Tray Width"] = "300", ["Width"] = 1318, ["Flow"] = 2, ["Refused"] = "x" }
        });
        var data = Succeeded(result);
        Assert.True(data.Value<bool>("duplicated"));
        Assert.Equal(100 / 304.8, result["after"]!.Value<double>("900.Nominal Size"), 9);
        Assert.Equal(300 / 304.8, result["after"]!.Value<double>("900.Tray Width"), 9);
        Assert.Equal(1318 / 304.8, result["after"]!.Value<double>("900.Width"), 9);
        Assert.Equal(2, result["after"]!.Value<double>("900.Flow"));
        Assert.Equal("set", data["parameters_set"]!.Value<string>("Nominal Size"));
        Assert.Equal(100, data["parameter_values"]!["Nominal Size"]!.Value<double>("value"), 6);
        Assert.Equal("mm", data["parameter_values"]!["Nominal Size"]!.Value<string>("unit"));
        Assert.Equal(2, data["parameter_values"]!["Flow"]!.Value<double>("value"));
        Assert.Equal("internal", data["parameter_values"]!["Flow"]!.Value<string>("unit"));
        Assert.StartsWith("error: Revit rejected", data["parameters_set"]!.Value<string>("Refused"));
        Assert.Null(data["parameter_values"]!["Refused"]);
    }

    // ---- the three parameter setters

    [Fact]
    public void Element_setter_reports_a_refused_or_ignored_value_as_failed()
    {
        foreach (var (name, reason) in new[] { ("Refused", "rejected"), ("Ignored", "did not store") })
        {
            var error = Refused(Run("SetElementParameterValuesHandler", new { elementIds = new[] { 100 }, parameterName = name, value = "new" }));
            Assert.Contains(reason, error);
        }
    }

    [Theory]
    [InlineData("SetElementParameterValuesHandler", 100, "elementIds")]
    [InlineData("SetTypeParameterValuesHandler", 200, "typeIds")]
    public void Named_setters_plan_the_converted_value_without_writing(string handler, int id, string idKey)
    {
        var request = new JObject { [idKey] = new JArray(id), ["parameterName"] = "Nominal Size", ["value"] = "100", ["dryRun"] = true };
        var result = Run(handler, request);
        var data = Succeeded(result);
        AssertUnchanged(result);
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.True(data.Value<bool>("dryRun"));
        Assert.Equal(0, data.Value<int>("updatedCount"));
        Assert.Empty(data["updated"]!);
        Assert.Equal(1, data.Value<int>("plannedCount"));
        var planned = data["planned"]![0]!;
        Assert.Equal(100 / 304.8, planned.Value<double>("plannedValue"), 9);
        Assert.Equal(50 / 304.8, planned.Value<double>("oldValue"), 9);
        Assert.Equal("internal", planned.Value<string>("plannedUnit"));
        Assert.Equal("100 mm", planned.Value<string>("plannedDisplayValue"));
        Assert.Null(planned["newValue"]);

        request["dryRun"] = false;
        var written = Run(handler, request);
        Assert.Equal(1, Succeeded(written).Value<int>("updatedCount"));
        Assert.Equal(100 / 304.8, written["after"]!.Value<double>(id + ".Nominal Size"), 9);
        Assert.Equal(1, written.Value<int>("transactions"));
    }

    [Fact]
    public void Dry_run_lists_the_elements_that_would_fail()
    {
        var result = Run("SetElementParameterValuesHandler",
            new { elementIds = new[] { 100, 102, 999 }, parameterName = "Nominal Size", value = "100", dryRun = true });
        var data = Succeeded(result);
        AssertUnchanged(result);
        Assert.Equal(1, data.Value<int>("plannedCount"));
        Assert.Equal(new[] { 102, 999 }, data["failed"]!.Select(f => f.Value<int>("elementId")));
    }

    [Theory]
    [InlineData("Body Material", "99999", "auto", "Element 99999 does not exist")]
    [InlineData("Comments", "text", "display", "Revit rejected the parameter display value")]
    [InlineData("Body Material", "Steel", "display", "Revit rejected the parameter display value")]
    public void Dry_run_refuses_what_the_write_would_refuse(string parameterName, string value, string valueType, string reason)
    {
        var error = Refused(Run("SetElementParameterValuesHandler",
            new { elementIds = new[] { 100 }, parameterName, value, valueType, dryRun = true }));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Dry_run_plans_display_text_as_the_number_revit_reads()
    {
        var planned = Succeeded(Run("SetElementParameterValuesHandler",
            new { elementIds = new[] { 100 }, parameterName = "Nominal Size", value = "120", valueType = "display", dryRun = true }))["planned"]![0]!;
        Assert.Equal(120 / 304.8, planned.Value<double>("plannedValue"), 9);
    }

    [Theory]
    [InlineData("Trimmed", " A")]
    [InlineData("Trimmed", "A ")]
    [InlineData("Late", "B")]
    public void A_write_revit_trims_or_shows_only_after_regeneration_is_not_a_failure(string parameterName, string value)
    {
        var data = Succeeded(Run("SetElementParameterValuesHandler", new { elementIds = new[] { 100 }, parameterName, value }));
        Assert.Equal(1, data.Value<int>("updatedCount"));
        Assert.Equal(value.Trim(), data["updated"]![0]!.Value<string>("newValue"));
    }

    [Fact]
    public void A_failed_regeneration_cancels_the_whole_call()
    {
        var error = Refused(Run("SetElementParameterValuesHandler", new { elementIds = new[] { 100, 103 }, parameterName = "Breaks", value = "B" }));
        Assert.Contains("Failed to set parameter values", error);
    }

    [Theory]
    [InlineData("vi-VN")]
    [InlineData("en-US")]
    public void The_value_that_stayed_is_written_with_a_dot(string culture)
    {
        _ = Probe.Value;
        var error = Cultures.Run(culture, () => Refused(Run("SetStructuralLoadHandler", new { action = "update", load_id = 300, force_y = 7 })));
        Assert.Contains("still '1.00'", error);
        Assert.Contains("still '2.5'", Cultures.Run(culture, () => Refused(Run("SetElementParameterValuesHandler",
            new { elementIds = new[] { 100 }, parameterName = "Raw", value = "7" }))));
    }

    [Theory]
    [InlineData("abc", false)]
    [InlineData("120", true)]
    public void Dry_run_checks_display_text_of_a_number_parameter(string value, bool ok)
    {
        var result = Run("SetElementParameterValuesHandler",
            new { elementIds = new[] { 100 }, parameterName = "Nominal Size", value, valueType = "display", dryRun = true });
        Assert.Equal(ok, result.Value<bool>("success"));
        AssertUnchanged(result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Guid_setter_plans_without_writing_and_then_writes(bool allOrNothing)
    {
        var request = new JObject { ["elementIds"] = new JArray(100), ["guid"] = "11111111-1111-1111-1111-111111111111", ["value"] = "4 in", ["allOrNothing"] = allOrNothing, ["dryRun"] = true };
        var result = Run("SetParameterValueByGuidHandler", request);
        var data = Succeeded(result);
        AssertUnchanged(result);
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal(4 / 12.0, data["planned"]![0]!.Value<double>("plannedValue"), 9);
        Assert.Equal(0, data.Value<int>("updatedCount"));

        request["dryRun"] = false;
        var written = Run("SetParameterValueByGuidHandler", request);
        Assert.Equal(1, Succeeded(written).Value<int>("updatedCount"));
        Assert.Equal(4 / 12.0, written["after"]!.Value<double>("100.Nominal Size"), 9);
    }

    // ---- the other tools that edit existing parameters

    [Fact]
    public void Titleblock_returns_planned_then_stored_values()
    {
        var request = new JObject { ["sheet_id"] = 10, ["parameters"] = new JObject { ["Border Offset"] = 50 }, ["dry_run"] = true };
        var planned = Run("SetTitleblockParametersHandler", request);
        var target = Succeeded(planned)["parameters"]!["Border Offset"]!["targets"]!["instance"]!;
        AssertUnchanged(planned);
        Assert.Equal("planned", target.Value<string>("status"));
        Assert.Equal(32, target.Value<double>("value"), 6);
        Assert.Equal(50, target.Value<double>("planned_value"), 6);
        Assert.Equal("mm", target.Value<string>("unit"));

        request["dry_run"] = false;
        var stored = Succeeded(Run("SetTitleblockParametersHandler", request))["parameters"]!["Border Offset"]!["targets"]!["instance"]!;
        Assert.Equal("set", stored.Value<string>("status"));
        Assert.Equal(50, stored.Value<double>("value"), 6);
    }

    [Fact]
    public void Titleblock_names_the_reason_when_revit_refuses_a_value()
        => Assert.Contains("'Refused': Revit rejected", Refused(Run("SetTitleblockParametersHandler",
            new JObject { ["sheet_id"] = 10, ["parameters"] = new JObject { ["Border Offset"] = 50, ["Refused"] = "x" } })));

    [Fact]
    public void Project_info_skips_a_refused_field_and_returns_stored_values()
    {
        var data = Succeeded(Run("SetProjectInfoHandler", new { name = "New", status = "x", address = "x" }));
        Assert.Equal(new[] { "name" }, data["changed_fields"]!.Values<string>());
        Assert.Equal("Old", data["values"]!["name"]!.Value<string>("before"));
        Assert.Equal("New", data["values"]!["name"]!.Value<string>("stored"));
        Assert.Equal(new[] { "address", "status" }, data["skipped"]!.Select(s => s.Value<string>("field")));
        Assert.All(data["skipped"]!, s => Assert.Equal("set_failed", s.Value<string>("reason")));
    }

    [Fact]
    public void Keynote_revit_does_not_store_is_listed_as_failed()
    {
        var data = Succeeded(Run("ApplyKeynoteToElementHandler", new { element_ids = new[] { 100, 101 }, keynote = "K9" }));
        Assert.Equal(1, data.Value<int>("updated"));
        Assert.Equal("K9", data["changes"]![0]!.Value<string>("new_keynote"));
        Assert.Equal(101, data["failed"]![0]!.Value<int>("element_id"));
    }

    [Fact]
    public void Element_phase_that_changes_nothing_is_not_reported_as_updated()
    {
        var data = Succeeded(Run("SetElementPhaseHandler", new { element_ids = new[] { 101 }, phase_created_name = "New Construction" }));
        Assert.False(data.Value<bool>("updated"));
        Assert.Contains("did not store", data["failed"]![0]!.ToString());
    }

    // Revit can give the default workset id 0; it was reported as "no workset" and written again.
    [Theory]
    [InlineData("Shell", true)]
    [InlineData("Core", false)]
    public void Assigning_an_element_on_workset_0_names_the_old_workset(string target, bool changed)
    {
        var result = Run("AssignElementsToWorksetHandler", new { elementIds = new[] { 100 }, worksetName = target });
        var row = Succeeded(result)["updated"]![0]!;
        Assert.Equal(0, row.Value<int?>("oldWorksetId"));
        Assert.Equal("Core", row.Value<string>("oldWorksetName"));
        Assert.Equal(changed, row.Value<bool>("changed"));
        Assert.Equal(changed, !JToken.DeepEquals(result["before"], result["after"]));
    }

    [Theory]
    [InlineData("SetProjectInfoHandler", "{\"name\":\"New\",\"dry_run\":true}")]
    [InlineData("SetMaterialIdentityHandler", "{\"material_id\":400,\"cost\":\"2.5\",\"material_class\":\"Metal\",\"dry_run\":true}")]
    [InlineData("AssignMaterialToElementHandler", "{\"element_ids\":[100],\"material_id\":400,\"parameter_name\":\"Body Material\",\"dry_run\":true}")]
    [InlineData("SetStructuralLoadHandler", "{\"action\":\"update\",\"load_id\":300,\"force_x\":5.5,\"dry_run\":true}")]
    [InlineData("SetElementPhaseHandler", "{\"element_ids\":[100],\"phase_created_name\":\"New Construction\",\"dry_run\":true}")]
    [InlineData("SetViewPhaseHandler", "{\"view_id\":600,\"phase_name\":\"New Construction\",\"dry_run\":true}")]
    [InlineData("AssignElementsToWorksetHandler", "{\"elementIds\":[100],\"worksetName\":\"Shell\",\"dryRun\":true}")]
    public void Dry_run_starts_no_transaction_and_the_same_request_then_writes(string handler, string json)
    {
        var request = JObject.Parse(json);
        var planned = Run(handler, request);
        Succeeded(planned);
        AssertUnchanged(planned);
        Assert.Equal(0, planned.Value<int>("transactions"));

        request.Property("dry_run")?.Remove();
        request.Property("dryRun")?.Remove();
        var written = Run(handler, request);
        Succeeded(written);
        Assert.False(JToken.DeepEquals(written["before"], written["after"]), written.ToString());
        Assert.Equal(1, written.Value<int>("transactions"));
    }

    [Theory]
    [InlineData("2.5", 2.5)]
    [InlineData("$100", 100)]
    [InlineData("=2*3", 6)]
    public void Material_dry_run_returns_the_planned_value_beside_the_current_one(string cost, double planned)
    {
        var fields = Succeeded(Run("SetMaterialIdentityHandler",
            new { material_id = 400, cost, mark = "M1", material_class = "Metal", dry_run = true }))["fields"]!;
        Assert.Equal(12.5, fields["cost"]!.Value<double>("value"));
        Assert.Equal(planned, fields["cost"]!.Value<double>("planned_value"));
        Assert.Equal("M0", fields["mark"]!.Value<string>("value"));
        Assert.Equal("M1", fields["mark"]!.Value<string>("planned_value"));
        Assert.Equal("Generic", fields["material_class"]!.Value<string>("value"));
        Assert.Equal("Metal", fields["material_class"]!.Value<string>("planned_value"));

        var written = Succeeded(Run("SetMaterialIdentityHandler", new { material_id = 400, cost }))["fields"]!["cost"]!;
        Assert.Equal(planned, written.Value<double>("value"));
        Assert.Null(written["planned_value"]);
    }

    [Fact]
    public void Structural_load_dry_run_returns_the_planned_value_beside_the_current_one()
    {
        var field = Succeeded(Run("SetStructuralLoadHandler", new { action = "update", load_id = 300, force_x = 7, dry_run = true }))["fields"]!["force_x"]!;
        Assert.Equal(1, field.Value<double>("value"));
        Assert.Equal(7, field.Value<double>("planned_value"));
        Assert.False(string.IsNullOrEmpty(field.Value<string>("planned_display")));
    }

    // ---- creation

    [Fact]
    public void Structural_column_is_not_created_when_its_height_cannot_be_set()
    {
        var error = Refused(Run("CreateStructuralColumnHandler", new { type_id = 202, level_id = 20, height_mm = 3500 }));
        Assert.Contains("height_mm", error);
        Assert.Contains("No column was created", error);
    }

    [Theory]
    [InlineData(20, 0, 3500, 500)]     // Level 1 to Level 2 is 3000 mm
    [InlineData(20, 0, 2000, -1000)]
    [InlineData(20, 200, 3500, 700)]
    [InlineData(20, 5000, 3500, 5500)] // the base goes above the level that holds the top
    [InlineData(20, -5000, 1000, -7000)]
    [InlineData(21, 0, 3500, 3500)]    // no level above: Revit uses the base level for the top too
    [InlineData(21, -100, 3500, 3400)]
    public void Structural_column_stands_at_its_offset_with_the_requested_height(int levelId, double z, double height, double topOffset)
    {
        var result = Run("CreateStructuralColumnHandler", new { type_id = 201, level_id = levelId, z_mm = z, height_mm = height });
        Assert.Equal(height, Succeeded(result).Value<double>("height_mm"), 3);
        Assert.Equal(z, result["after"]!.Value<double>("901.Base Offset") * 304.8, 3);
        Assert.Equal(topOffset, result["after"]!.Value<double>("901.Top Offset") * 304.8, 3);
        Assert.Equal((levelId == 21 ? 3000 : 0) + z, result["data"]!["base_point_mm"]!.Value<double>("z"), 3);
    }

    [Fact]
    public void Structural_column_with_an_offset_and_no_height_keeps_its_top()
    {
        var result = Run("CreateStructuralColumnHandler", new { type_id = 201, level_id = 20, z_mm = 500 });
        Assert.Equal(2500, Succeeded(result).Value<double>("height_mm"), 3);
        Assert.Equal(0, result["after"]!.Value<double>("901.Top Offset"));
    }

    [Fact]
    public void Structural_column_is_not_created_when_its_base_would_pass_its_top()
        => Assert.Contains("Pass height_mm", Refused(Run("CreateStructuralColumnHandler", new { type_id = 201, level_id = 20, z_mm = 3000 })));

    [Fact]
    public void Structural_column_without_a_height_reports_the_height_revit_gave_it()
        => Assert.Equal(3000, Succeeded(Run("CreateStructuralColumnHandler", new { type_id = 201, level_id = 20 })).Value<double>("height_mm"), 3);

    [Theory]
    [InlineData(0)]
    [InlineData(-9000)]
    public void Structural_column_height_must_be_positive(double height)
    {
        var result = Run("CreateStructuralColumnHandler", new { type_id = 201, level_id = 20, height_mm = height });
        Assert.Contains("height_mm must be greater than 0", Refused(result));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    private static readonly string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID = -1, OST_TitleBlocks = -2000280, OST_StructuralColumns = -2001330 }
 public enum BuiltInParameter { INVALID = -1, ALL_MODEL_MANUFACTURER = 1, ALL_MODEL_MODEL, ALL_MODEL_COST, KEYNOTE_PARAM, ALL_MODEL_MARK, STRUCTURAL_MATERIAL_PARAM,
  LOAD_FORCE_FX, LOAD_FORCE_FY, LOAD_FORCE_FZ, LOAD_MOMENT_MX, LOAD_MOMENT_MY, LOAD_MOMENT_MZ, PROJECT_NAME, PROJECT_NUMBER, CLIENT_NAME, PROJECT_ADDRESS, PROJECT_STATUS, PROJECT_ISSUE_DATE,
  PHASE_CREATED, PHASE_DEMOLISHED, VIEW_PHASE, VIEW_PHASE_FILTER, ELEM_PARTITION_PARAM, FAMILY_TOP_LEVEL_OFFSET_PARAM, FAMILY_BASE_LEVEL_PARAM, FAMILY_BASE_LEVEL_OFFSET_PARAM, FAMILY_TOP_LEVEL_PARAM }
 public enum StorageType { None, Integer, Double, String, ElementId }
 public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }
 public enum ViewType { FloorPlan }
 public class ElementId { public int IntegerValue; public ElementId(int id) { IntegerValue = id; } public static ElementId InvalidElementId = new ElementId(-1);
  public override bool Equals(object o) => o is ElementId e && e.IntegerValue == IntegerValue; public override int GetHashCode() => IntegerValue;
  public static bool operator ==(ElementId a, ElementId b) => Equals(a, b); public static bool operator !=(ElementId a, ElementId b) => !Equals(a, b); }
""" + Shared.Handlers.SpecUnitHandlerTests.CommonRevitUnitTypes.Replace("public static class SpecTypeId {",
        "public static class SpecTypeId { public static class Reference { public static ForgeTypeId Material = new ForgeTypeId(\"autodesk.spec.aec:material-1.0.0\"); } "
        + "public static ForgeTypeId CableTraySize = new ForgeTypeId(\"autodesk.spec.aec.electrical:cableTraySize-2.0.0\"), Flow = new ForgeTypeId(\"autodesk.spec.aec.hvac:flow-2.0.0\"), None = new ForgeTypeId(\"\"); ")
      .Replace("public static IList<ForgeTypeId> GetValidUnits(ForgeTypeId spec) => new List<ForgeTypeId>();",
        "public static IList<ForgeTypeId> GetValidUnits(ForgeTypeId spec) => spec == SpecTypeId.Flow ? new List<ForgeTypeId> { new ForgeTypeId(\"autodesk.unit.unit:litersPerSecond-1.0.1\") } : spec == SpecTypeId.CableTraySize ? new List<ForgeTypeId> { UnitTypeId.Millimeters } : new List<ForgeTypeId>();") + """
 public class XYZ { public double X, Y, Z; public static XYZ BasisZ = new XYZ(0, 0, 1); public XYZ(double x, double y, double z) { X = x; Y = y; Z = z; } public static XYZ operator +(XYZ a, XYZ b) => new XYZ(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
 public class Line { public static Line CreateBound(XYZ a, XYZ b) => new Line(); }
 public static class ElementTransformUtils { public static void RotateElement(Document d, ElementId id, Line axis, double angle) {} }
 public class Units { public bool Comma; }
 public static class UnitFormatUtils {
  // Like Revit: an optional leading currency sign, the project's decimal symbol, digit groups of three, or a product after "=".
  public static bool TryParse(Units units, ForgeTypeId spec, string text, out double value) {
   value = 0; text = (text ?? "").Trim();
   if (text.StartsWith("=")) { var parts = text.Substring(1).Split('*'); value = 1; foreach (var part in parts) { if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return false; value *= n; } return true; }
   var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
   if (units.Comma) { culture.NumberFormat.NumberDecimalSeparator = ","; culture.NumberFormat.NumberGroupSeparator = "."; }
   if (!double.TryParse(text.TrimStart('$'), NumberStyles.Float | NumberStyles.AllowThousands, culture, out value)) return false;
   if (spec == SpecTypeId.PipeSize) value /= 304.8;
   return true; }
  public static string Format(Units units, ForgeTypeId spec, double value, bool forEditing) => (value * 304.8).ToString("0", CultureInfo.InvariantCulture) + " mm"; }
 public class Definition { public string Name; public ForgeTypeId Spec = SpecTypeId.None; public ForgeTypeId GetDataType() => Spec; }
 public enum Behaviour { Stores, Refuses, Ignores, Trims, StoresOnRegenerate, BreaksRegeneration }
 public class Parameter {
  public Definition Definition; public StorageType StorageType; public bool IsReadOnly, HasValue = true; public object Value; public Behaviour Behaviour; public Element Element; public BuiltInParameter BuiltIn = BuiltInParameter.INVALID; public Guid Guid;
  public Parameter Copy(Element owner) => new Parameter { Definition = Definition, StorageType = StorageType, IsReadOnly = IsReadOnly, Value = Value, Behaviour = Behaviour, Element = owner, BuiltIn = BuiltIn, Guid = Guid };
  public double AsDouble() => (double)Value; public string AsString() => (string)Value; public int AsInteger() => (int)Value; public ElementId AsElementId() => (ElementId)Value;
  public object Pending; public string AsValueString() => StorageType == StorageType.Double && Definition.Name != "Raw" ? AsDouble().ToString("0.00", CultureInfo.InvariantCulture) : null;
  public Func<double, bool> Allows; private bool Store(StorageType type, object value) {
   if (Allows != null && !Allows((double)value)) return false;
   if (!Transaction.Open) throw new InvalidOperationException("Modification outside a transaction.");
   if (IsReadOnly) throw new InvalidOperationException("The parameter is read-only.");
   if (Behaviour == Behaviour.Refuses) return false;
   if (Behaviour == Behaviour.Stores && type == StorageType) Value = value;
   if (Behaviour == Behaviour.Trims) Value = ((string)value).Trim();
   if (Behaviour == Behaviour.StoresOnRegenerate || Behaviour == Behaviour.BreaksRegeneration) Pending = value;
   return true; }
  public bool Set(double v) => Store(StorageType.Double, v); public bool Set(string v) => Store(StorageType.String, v); public bool Set(int v) => Store(StorageType.Integer, v); public bool Set(ElementId v) => Store(StorageType.ElementId, v);
  public bool SetValueString(string v) => StorageType == StorageType.Double && UnitFormatUtils.TryParse(Element.Document.GetUnits(), Definition.Spec, v, out var number) && Store(StorageType.Double, number); }
 public class ParameterSet : IEnumerable { public List<Parameter> Items = new List<Parameter>(); public IEnumerator GetEnumerator() => Items.GetEnumerator(); }
 public class Category { public string Name = "Walls"; }
 public class Element { public ElementId Id; public string Name = ""; public Category Category = new Category(); public Document Document; public ElementId TypeId = ElementId.InvalidElementId; public WorksetId WorksetId => new WorksetId((int)Parameters.Items.First(p => p.BuiltIn == BuiltInParameter.ELEM_PARTITION_PARAM).Value);
  public ParameterSet Parameters = new ParameterSet(); public ElementId GetTypeId() => TypeId; public void ChangeTypeId(ElementId id) { TypeId = id; }
  public Parameter LookupParameter(string n) => Parameters.Items.FirstOrDefault(p => p.Definition.Name == n);
  public Parameter get_Parameter(BuiltInParameter b) => Parameters.Items.FirstOrDefault(p => p.BuiltIn == b);
  public Parameter get_Parameter(Guid g) => Parameters.Items.FirstOrDefault(p => p.Guid == g);
  public Element Add(string name, StorageType type, object value, ForgeTypeId spec = null, BuiltInParameter b = BuiltInParameter.INVALID, Behaviour behaviour = Behaviour.Stores, bool readOnly = false, string guid = null) {
   Parameters.Items.Add(new Parameter { Definition = new Definition { Name = name, Spec = spec ?? SpecTypeId.None }, StorageType = type, Value = value, BuiltIn = b, Behaviour = behaviour, IsReadOnly = readOnly, Element = this, Guid = guid == null ? Guid.Empty : new Guid(guid) }); return this; } }
 public class ElementType : Element { public string FamilyName = "Family"; public ElementType Duplicate(string name) { var copy = (ElementType)Activator.CreateInstance(GetType()); copy.Name = name; copy.Id = new ElementId(900); foreach (var p in Parameters.Items) copy.Parameters.Items.Add(p.Copy(copy)); Document.Add(copy); return copy; } }
 public class Family : Element { public ISet<ElementId> GetFamilySymbolIds() => new HashSet<ElementId>(); }
 public class FamilySymbol : ElementType { public Family Family = new Family(); public bool IsActive = true; public void Activate() {} }
 public class CompoundStructure { public int LayerCount = 1; public ElementId Layer; public ElementId GetMaterialId(int i) => Layer; public void SetMaterialId(int i, ElementId id) { Layer = id; } }
 public class HostObjAttributes : ElementType { public ElementId Layer = new ElementId(401); public bool KeepsLayer; public CompoundStructure GetCompoundStructure() => new CompoundStructure { Layer = Layer }; public void SetCompoundStructure(CompoundStructure c) { if (!KeepsLayer) Layer = c.Layer; } }
 public class Material : Element { public string MaterialClass = "Generic", MaterialCategory = "Generic"; }
 public class Phase : Element {} public class PhaseFilter : Element {} public class Level : Element { public double Elevation; public double ProjectElevation => Elevation; }
 public class ProjectInfo : Element {} public class View : Element { public ViewType ViewType; } public class ViewSheet : View { public string SheetNumber = "A101"; public bool IsPlaceholder; }
 public class FamilyInstance : Element {}
 public class PhaseArray : List<Phase> { public int Size => Count; }
 public class WorksetId { public int IntegerValue; public WorksetId(int id) { IntegerValue = id; } }
 public class Workset { public WorksetId Id; public string Name; } public enum WorksetKind { UserWorkset }
 public class WorksetTable { public Document Doc; public Workset GetWorkset(WorksetId id) => Doc.Worksets.FirstOrDefault(w => w.Id.IntegerValue == id.IntegerValue); }
 public class FilteredWorksetCollector { private Document _doc; public FilteredWorksetCollector(Document d) { _doc = d; } public FilteredWorksetCollector OfKind(WorksetKind k) => this; public IList<Workset> ToWorksets() => _doc.Worksets; }
 public class Creation { public Document Doc; public FamilyInstance NewFamilyInstance(XYZ p, FamilySymbol s, Level l, StructuralType t) {
  var top = Doc.Items.Values.OfType<Level>().Where(x => x.ProjectElevation > l.ProjectElevation).OrderBy(x => x.ProjectElevation).FirstOrDefault() ?? l; var column = new FamilyInstance { Id = new ElementId(901) };
  column.Add("Base Level", StorageType.ElementId, l.Id, b: BuiltInParameter.FAMILY_BASE_LEVEL_PARAM).Add("Base Offset", StorageType.Double, 0.0, b: BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM).Add("Top Level", StorageType.ElementId, top.Id, b: BuiltInParameter.FAMILY_TOP_LEVEL_PARAM)
   .Add("Top Offset", StorageType.Double, 0.0, b: BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM, behaviour: s.Name == "Refusing" ? Behaviour.Refuses : Behaviour.Stores); Doc.Add(column);
  // As in Revit, the base cannot pass the top, not even between two writes.
  Parameter bottom = column.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM), up = column.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM); var story = top.ProjectElevation - l.ProjectElevation; if (top == l) up.Value = 9.0;
  bottom.Allows = v => v < story + up.AsDouble(); up.Allows = v => bottom.AsDouble() < story + v; return column; } }
 public class Document {
  public Dictionary<int, Element> Items = new Dictionary<int, Element>(); public View ActiveView; public ProjectInfo ProjectInformation; public bool Comma, IsWorkshared = true; public List<Workset> Worksets = new List<Workset>();
  public PhaseArray Phases { get { var a = new PhaseArray(); a.AddRange(Items.Values.OfType<Phase>()); return a; } } public Creation Create => new Creation { Doc = this };
  public T Add<T>(T e) where T : Element { e.Document = this; Items[e.Id.IntegerValue] = e; return e; }
  public Element GetElement(ElementId id) => Items.TryGetValue(id.IntegerValue, out var e) ? e : null;
  public Units GetUnits() => new Units { Comma = Comma }; public void Regenerate() { foreach (var p in Items.Values.SelectMany(e => e.Parameters.Items).Where(p => p.Pending != null)) { if (p.Behaviour == Behaviour.BreaksRegeneration) throw new Autodesk.Revit.Exceptions.RegenerationFailedException(); p.Value = p.Pending; p.Pending = null; } } public WorksetTable GetWorksetTable() => new WorksetTable { Doc = this };
  public JObject Snapshot() { var o = new JObject(); foreach (var e in Items.Values) { foreach (var p in e.Parameters.Items) o[e.Id.IntegerValue + "." + p.Definition.Name] = p.Value is ElementId id ? new JValue(id.IntegerValue) : new JValue(p.Value); if (e is Material m) o[e.Id.IntegerValue + ".class"] = m.MaterialClass; if (e is HostObjAttributes h) o[e.Id.IntegerValue + ".layer"] = h.Layer.IntegerValue; o[e.Id.IntegerValue + ".type"] = e.TypeId.IntegerValue; } return o; } }
 // Rolling back restores the parameters and drops elements created since the start.
 public class Undo { private readonly Document _d; private readonly Dictionary<Parameter, object> _values = new Dictionary<Parameter, object>(); private readonly Dictionary<Material, string> _classes = new Dictionary<Material, string>(); private readonly List<int> _ids;
  public Undo(Document d) { _d = d; _ids = d.Items.Keys.ToList(); foreach (var e in d.Items.Values) { foreach (var p in e.Parameters.Items) _values[p] = p.Value; if (e is Material m) _classes[m] = m.MaterialClass; } }
  public void Restore() { foreach (var kv in _values) kv.Key.Value = kv.Value; foreach (var kv in _classes) kv.Key.MaterialClass = kv.Value; foreach (var id in _d.Items.Keys.Except(_ids).ToList()) _d.Items.Remove(id); } }
 public class Transaction : IDisposable { public static bool Open; public static int Count; private readonly Document _d; private Undo _undo; public Transaction(Document d, string n) { _d = d; }
  public TransactionStatus Start() { Open = true; Count++; _undo = new Undo(_d); return TransactionStatus.Started; }
  public TransactionStatus Commit() { if (!Open) throw new InvalidOperationException("Not started."); Open = false; return TransactionStatus.Committed; }
  public TransactionStatus RollBack() { if (!Open) throw new InvalidOperationException("Not started."); Open = false; _undo.Restore(); return TransactionStatus.RolledBack; }
  public bool HasStarted() => Open; public void Dispose() { if (Open) RollBack(); } }
 public class SubTransaction : IDisposable { private readonly Document _d; private Undo _undo; public SubTransaction(Document d) { _d = d; }
  public TransactionStatus Start() { if (!Transaction.Open) throw new InvalidOperationException("No open transaction."); _undo = new Undo(_d); return TransactionStatus.Started; } public TransactionStatus Commit() => TransactionStatus.Committed; public TransactionStatus RollBack() { _undo.Restore(); return TransactionStatus.RolledBack; } public void Dispose() {} }
 public class FilteredElementCollector : IEnumerable<Element> { private IEnumerable<Element> _items;
  public FilteredElementCollector(Document d) { _items = d.Items.Values; } public FilteredElementCollector(Document d, ElementId view) { _items = d.Items.Values; }
  public FilteredElementCollector OfClass(Type t) { _items = _items.Where(t.IsInstanceOfType); return this; } public FilteredElementCollector OfCategory(BuiltInCategory c) { _items = _items.Where(e => c != BuiltInCategory.OST_TitleBlocks || e.Id.IntegerValue == 30); return this; }
  public FilteredElementCollector WhereElementIsNotElementType() { _items = _items.Where(e => !(e is ElementType)); return this; } public IEnumerable<T> Cast<T>() => _items.ToList().Cast<T>();
  public IEnumerator<Element> GetEnumerator() => _items.ToList().GetEnumerator(); IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); }
}
namespace Autodesk.Revit.DB.Structure { public enum StructuralType { Column } }
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin { public interface IRevitCommand {} public class CommandResult { public bool Success; public string Error; public object Data; public static CommandResult Fail(string e) => new CommandResult { Error = e }; public static CommandResult Ok(object d) => new CommandResult { Success = true, Data = d }; } }
namespace RvtMcp.Plugin.Handlers { internal static class GetTypeParametersHandler { internal static string FamilyNameOf(ElementType t) => t.FamilyName; } }
public static class Probe {
 private const string Shared = "11111111-1111-1111-1111-111111111111";
 private static Document Model(bool comma) {
  var d = new Document { Comma = comma }; var no = Behaviour.Refuses; var ignore = Behaviour.Ignores;
  d.Worksets.Add(new Workset { Id = new WorksetId(0), Name = "Core" }); d.Worksets.Add(new Workset { Id = new WorksetId(2), Name = "Shell" });
  d.Add(new Material { Id = new ElementId(401), Name = "Concrete" });
  d.Add(new Material { Id = new ElementId(400), Name = "Steel" }).Add("Manufacturer", StorageType.String, "", b: BuiltInParameter.ALL_MODEL_MANUFACTURER).Add("Model", StorageType.String, "", b: BuiltInParameter.ALL_MODEL_MODEL, behaviour: ignore)
   .Add("Cost", StorageType.Double, 12.5, SpecTypeId.Currency, BuiltInParameter.ALL_MODEL_COST).Add("Keynote", StorageType.String, "01", b: BuiltInParameter.KEYNOTE_PARAM, readOnly: true).Add("Mark", StorageType.String, "M0", b: BuiltInParameter.ALL_MODEL_MARK);
  d.Add(new Phase { Id = new ElementId(500), Name = "Existing" }); d.Add(new Phase { Id = new ElementId(501), Name = "New Construction" });
  foreach (var id in new[] { 100, 101 }) d.Add(new Element { Id = new ElementId(id), Name = "Wall", TypeId = new ElementId(200) })
   .Add("Type", StorageType.ElementId, new ElementId(200)).Add("Comments", StorageType.String, "").Add("Nominal Size", StorageType.Double, 50 / 304.8, SpecTypeId.PipeSize, guid: Shared)
   .Add("Body Material", StorageType.ElementId, new ElementId(401), SpecTypeId.Reference.Material, behaviour: id == 101 ? ignore : Behaviour.Stores)
   .Add("Phase Created", StorageType.ElementId, new ElementId(500), b: BuiltInParameter.PHASE_CREATED, behaviour: id == 101 ? ignore : Behaviour.Stores).Add("Phase Demolished", StorageType.ElementId, ElementId.InvalidElementId, b: BuiltInParameter.PHASE_DEMOLISHED)
   .Add("Keynote", StorageType.String, "K1", b: BuiltInParameter.KEYNOTE_PARAM, behaviour: id == 101 ? ignore : Behaviour.Stores).Add("Workset", StorageType.Integer, 0, b: BuiltInParameter.ELEM_PARTITION_PARAM)
   .Add("Refused", StorageType.String, "old", behaviour: no).Add("Ignored", StorageType.String, "old", behaviour: ignore);
  d.GetElement(new ElementId(100)).Add("Trimmed", StorageType.String, "A", behaviour: Behaviour.Trims).Add("Late", StorageType.String, "A", behaviour: Behaviour.StoresOnRegenerate).Add("Breaks", StorageType.String, "A").Add("Raw", StorageType.Double, 2.5, behaviour: ignore);
  d.Add(new Element { Id = new ElementId(103), Name = "Broken" }).Add("Breaks", StorageType.String, "A", behaviour: Behaviour.BreaksRegeneration);
  foreach (var i in new[] { 0, 1 }) { d.Add(new HostObjAttributes { Id = new ElementId(210 + i), Name = "Layered", KeepsLayer = i == 1 }); d.Add(new Element { Id = new ElementId(110 + i), Name = "Layered wall", TypeId = new ElementId(210 + i) }); }
  d.Add(new Element { Id = new ElementId(102), Name = "Locked" }).Add("Nominal Size", StorageType.Double, 1.0, SpecTypeId.PipeSize, readOnly: true);
  d.Add(new ElementType { Id = new ElementId(200), Name = "Basic" }).Add("Nominal Size", StorageType.Double, 50 / 304.8, SpecTypeId.PipeSize).Add("Tray Width", StorageType.Double, 1.0, SpecTypeId.CableTraySize).Add("Width", StorageType.Double, 1.0, SpecTypeId.Length)
   .Add("Flow", StorageType.Double, 1.0, SpecTypeId.Flow).Add("Refused", StorageType.String, "old", behaviour: no);
  d.Add(new FamilySymbol { Id = new ElementId(201), Name = "Column" }); d.Add(new FamilySymbol { Id = new ElementId(202), Name = "Refusing" }); d.Add(new Level { Id = new ElementId(20), Name = "Level 1" }); d.Add(new Level { Id = new ElementId(21), Name = "Level 2", Elevation = 3000 / 304.8 });
  d.Add(new Element { Id = new ElementId(300), Name = "Point Load" }).Add("FX", StorageType.Double, 1.0, b: BuiltInParameter.LOAD_FORCE_FX).Add("FY", StorageType.Double, 1.0, b: BuiltInParameter.LOAD_FORCE_FY, behaviour: ignore).Add("FZ", StorageType.Double, 1.0, b: BuiltInParameter.LOAD_FORCE_FZ, behaviour: no);
  d.ProjectInformation = d.Add(new ProjectInfo { Id = new ElementId(700) }); d.ProjectInformation.Add("Name", StorageType.String, "Old", b: BuiltInParameter.PROJECT_NAME).Add("Status", StorageType.String, "", b: BuiltInParameter.PROJECT_STATUS, behaviour: no).Add("Address", StorageType.String, "", b: BuiltInParameter.PROJECT_ADDRESS, behaviour: ignore);
  d.Add(new View { Id = new ElementId(600), Name = "Plan" }).Add("Phase", StorageType.ElementId, new ElementId(500), b: BuiltInParameter.VIEW_PHASE);
  d.Add(new ViewSheet { Id = new ElementId(10), Name = "Sheet" }); d.Add(new FamilyInstance { Id = new ElementId(30), Name = "Title Block" }).Add("Border Offset", StorageType.Double, 32 / 304.8, SpecTypeId.SheetLength).Add("Refused", StorageType.String, "old", behaviour: no);
  return d; }
 public static string Run(string text) {
  var scenario = JObject.Parse(text); var doc = Model(scenario.Value<bool>("comma")); Transaction.Count = 0; Transaction.Open = false;
  var type = typeof(Probe).Assembly.GetType("RvtMcp.Plugin.Handlers." + scenario.Value<string>("handler"));
  var before = doc.Snapshot();
  var result = (RvtMcp.Plugin.CommandResult)type.GetMethod("Execute").Invoke(Activator.CreateInstance(type), new object[] { new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } }, scenario["request"].ToString() });
  return new JObject { ["success"] = result.Success, ["error"] = result.Error, ["data"] = result.Data == null ? null : JToken.FromObject(result.Data), ["before"] = before, ["after"] = doc.Snapshot(), ["transactions"] = Transaction.Count }.ToString(); }
}
""";
}
