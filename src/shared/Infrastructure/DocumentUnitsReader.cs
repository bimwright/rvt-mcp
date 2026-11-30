using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Reads project display unit system and key spec FormatOptions from a Revit Document.
    /// </summary>
    internal static class DocumentUnitsReader
    {
        internal static string TryGetDisplayUnitSystem(Document doc)
        {
            if (doc == null)
                return null;

            try
            {
                switch (doc.DisplayUnitSystem)
                {
                    case DisplayUnit.METRIC:
                        return "Metric";
                    case DisplayUnit.IMPERIAL:
                        return "Imperial";
                    default:
                        return doc.DisplayUnitSystem.ToString();
                }
            }
            catch
            {
                return null;
            }
        }

        internal static JObject ReadDocumentUnits(Document doc, JArray warnings)
        {
            if (doc == null)
                return null;

            var system = TryGetDisplayUnitSystem(doc);
            Units units = null;
            try
            {
                units = doc.GetUnits();
            }
            catch
            {
                warnings?.Add("UNITS_UNAVAILABLE");
            }

            if (system == null && units == null)
                return null;

            var specs = new JObject();
            if (units != null)
            {
                specs["length"] = ReadSpecUnit(units, SpecTypeId.Length);
                specs["pipe_size"] = ReadSpecUnit(units, SpecTypeId.PipeSize);
                specs["duct_size"] = ReadSpecUnit(units, SpecTypeId.DuctSize);
                specs["pipe_insulation_thickness"] = ReadSpecUnit(units, SpecTypeId.PipeInsulationThickness);
                specs["area"] = ReadSpecUnit(units, SpecTypeId.Area);
                specs["volume"] = ReadSpecUnit(units, SpecTypeId.Volume);
                specs["angle"] = ReadSpecUnit(units, SpecTypeId.Angle);
                specs["slope"] = ReadSpecUnit(units, SpecTypeId.Slope);
                specs["piping_slope"] = ReadSpecUnit(units, SpecTypeId.PipingSlope);
            }

            return new JObject
            {
                ["display_unit_system"] = system == null ? JValue.CreateNull() : new JValue(system),
                ["specs"] = specs
            };
        }

        private static JToken ReadSpecUnit(Units units, ForgeTypeId specTypeId)
        {
            try
            {
                var formatOptions = units.GetFormatOptions(specTypeId);
                var unitTypeId = formatOptions?.GetUnitTypeId()?.TypeId;
                if (string.IsNullOrWhiteSpace(unitTypeId))
                    return JValue.CreateNull();

                var label = ParameterUnitConverter.MapUnitTypeIdToLabel(unitTypeId);
                return new JObject
                {
                    ["unit_id"] = unitTypeId,
                    ["label"] = label == null ? JValue.CreateNull() : new JValue(label)
                };
            }
            catch
            {
                return JValue.CreateNull();
            }
        }
    }
}
