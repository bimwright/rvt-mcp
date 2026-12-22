using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>Tools that edit parameters of existing elements send the dry-run flag their handler reads.</summary>
    public class ParameterDryRunShellTests
    {
        private static readonly long[] Ids = { 7 };

        private static readonly Dictionary<string, (string Key, Func<bool, Task<string>> Call)> Cases = new()
        {
            ["set_element_parameter_values"] = ("dryRun", dry => ModifyTools.SetElementParameterValues(Ids, "Mark", "A", dryRun: dry)),
            ["set_type_parameter_values"] = ("dryRun", dry => ModifyTools.SetTypeParameterValues("Mark", "A", typeIds: Ids, dryRun: dry)),
            ["assign_elements_to_workset"] = ("dryRun", dry => ModifyTools.AssignElementsToWorkset(Ids, 2, dryRun: dry)),
            ["set_wall_top"] = ("dry_run", dry => ModifyTools.SetWallTop(Ids, "Roof", dry_run: dry)),
            ["set_parameter_value_by_guid"] = ("dryRun", dry => ParametersTools.SetParameterValueByGuid(Ids, "11111111-1111-1111-1111-111111111111", "A", dryRun: dry)),
            ["set_titleblock_parameters"] = ("dry_run", dry => SheetsTools.SetTitleblockParameters(new Dictionary<string, object> { ["Note"] = "A" }, 7, dryRun: dry)),
            ["set_material_identity"] = ("dry_run", dry => MaterialsTools.SetMaterialIdentity(7, mark: "A", dryRun: dry)),
            ["assign_material_to_element"] = ("dry_run", dry => MaterialsTools.AssignMaterialToElement(Ids, 8, dryRun: dry)),
            ["set_structural_load"] = ("dry_run", dry => StructuralTools.SetStructuralLoad("update", 7, force_x: 1, dry_run: dry)),
            ["set_project_info"] = ("dry_run", dry => MetaTools.SetProjectInfo(name: "A", dry_run: dry)),
            ["set_element_phase"] = ("dry_run", dry => GraphicsTools.SetElementPhase(Ids, 8, dryRun: dry)),
            ["set_view_phase"] = ("dry_run", dry => GraphicsTools.SetViewPhase(7, 8, dryRun: dry)),
        };

        public static IEnumerable<object[]> Commands => Cases.Keys.Select(command => new object[] { command });

        [Theory]
        [MemberData(nameof(Commands))]
        public async Task The_tool_sends_its_dry_run_flag_and_writes_by_default(string command)
        {
            var (key, call) = Cases[command];
            foreach (var dry in new[] { true, false })
            {
                var sent = await Capture.Send(() => call(dry));
                Assert.Equal(command, sent.Command);
                Assert.Equal(dry, sent.Json().Value<bool>(key));
            }
        }

        [Fact]
        public void Every_command_guarded_against_an_older_addin_has_a_case()
            => Assert.Equal(ToolGateway.ParameterDryRunCommands.OrderBy(c => c), Cases.Keys.OrderBy(c => c));
    }
}
