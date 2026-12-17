using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Create tools name the new element's id differently (duct_id, sheet_id, created_id, ...). The live sweep of
    /// 2026-12-10 found that an agent has to learn each key. A successful result of these commands also carries
    /// <c>elementId</c> (<c>elementIds</c> for a list), placed after the tool's own key, which stays for existing callers.
    /// API-free, shared with unit tests.
    /// </summary>
    public static class CreatedElementId
    {
        /// <summary>Wire command to the top-level key that holds the created element's id.</summary>
        public static readonly IReadOnlyDictionary<string, string> SourceKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["create_duct"] = "duct_id",
            ["create_pipe"] = "pipe_id",
            ["create_cable_tray"] = "cable_tray_id",
            ["create_conduit"] = "conduit_id",
            ["create_air_terminal"] = "instance_id",
            ["create_lighting_fixture"] = "instance_id",
            ["create_mep_fitting"] = "fitting_id",
            ["create_text_note"] = "text_note_id",
            ["create_detail_line"] = "detail_line_id",
            ["create_filled_region"] = "filled_region_id",
            ["create_dimensions"] = "dimension_id",
            ["create_callout_view"] = "callout_view_id",
            ["create_room_separator"] = "separator_ids",
            ["create_sheet"] = "sheet_id",
            ["create_placeholder_sheet"] = "sheet_id",
            ["create_revision"] = "revision_id",
            ["create_view_sheet_set"] = "set_id",
            ["create_material"] = "material_id",
            ["create_view_filter"] = "filter_id",
            ["create_group_from_elements"] = "groupId",
            ["create_reference_plane"] = "plane_id",
            ["create_view_template_from_view"] = "templateId",
            ["create_foundation_isolated"] = "created_id",
            ["create_foundation_wall"] = "created_id",
            ["create_rebar_set"] = "created_id",
            ["create_rebar_stirrup"] = "created_id",
            ["create_structural_beam"] = "created_id",
            ["create_structural_column"] = "created_id",
            ["create_structural_wall"] = "created_id",
        };

        public static bool Applies(string command) => command != null && SourceKeys.ContainsKey(command);

        /// <summary>Returns the data with the alias added, or the data unchanged when the command is not listed,
        /// the key is missing or null, or the alias is already present.</summary>
        public static object Apply(string command, object data)
        {
            if (data == null || !Applies(command))
                return data;
            JObject json;
            try { json = (data as JToken ?? JToken.FromObject(data)) as JObject; }
            catch { return data; }
            var source = json?.Property(SourceKeys[command]);
            if (source == null || source.Value.Type == JTokenType.Null)
                return data;
            var alias = source.Value.Type == JTokenType.Array ? "elementIds" : "elementId";
            if (json.Property(alias) != null)
                return data;
            source.AddAfterSelf(new JProperty(alias, source.Value.DeepClone()));
            return json;
        }
    }
}
