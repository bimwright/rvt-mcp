using System;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Resolves a Revit Parameter's ForgeTypeId into one of six canonical spec kinds using
    /// ParameterUnitConverter.ClassifySpecTypeId plus a Revit UnitUtils.GetValidUnits fallback.
    /// </summary>
    internal static class ParameterSpecResolver
    {
        internal static void Resolve(Parameter parameter, out string specId, out string specKind)
        {
            specId = null;
            specKind = ParameterUnitConverter.SpecDimensionless;

            ForgeTypeId dataType;
            try
            {
                dataType = parameter?.Definition?.GetDataType();
                specId = dataType?.TypeId;
            }
            catch
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(specId))
            {
                specId = null;
                return;
            }

            specKind = ResolveDataType(dataType);
        }

        internal static string ResolveDataType(ForgeTypeId dataType)
        {
            string specId;
            try
            {
                specId = dataType?.TypeId;
            }
            catch
            {
                return ParameterUnitConverter.SpecDimensionless;
            }

            if (string.IsNullOrWhiteSpace(specId))
                return ParameterUnitConverter.SpecDimensionless;

            var specKind = ParameterUnitConverter.ClassifySpecTypeId(specId);
            if (specKind != ParameterUnitConverter.SpecUnmappedPhysical)
                return specKind;

            // Never coerce slope specs via GetValidUnits even if an API version exposes degree-like units.
            var tokenName = ParameterUnitConverter.ExtractForgeTokenName(specId);
            if (string.Equals(tokenName, "slope", StringComparison.OrdinalIgnoreCase))
                return ParameterUnitConverter.SpecUnmappedPhysical;

            return ClassifyViaRevitUnits(dataType);
        }

        private static string ClassifyViaRevitUnits(ForgeTypeId dataType)
        {
            try
            {
                var validUnits = UnitUtils.GetValidUnits(dataType);
                if (validUnits == null || validUnits.Count == 0)
                    return ParameterUnitConverter.SpecDimensionless;

                bool allDimensionless = true;
                foreach (var unit in validUnits)
                {
                    if (unit == null)
                        continue;

                    if (unit.Equals(UnitTypeId.Millimeters))
                        return ParameterUnitConverter.SpecLength;
                    if (unit.Equals(UnitTypeId.SquareMeters))
                        return ParameterUnitConverter.SpecArea;
                    if (unit.Equals(UnitTypeId.CubicMeters))
                        return ParameterUnitConverter.SpecVolume;
                    if (unit.Equals(UnitTypeId.Degrees))
                        return ParameterUnitConverter.SpecAngle;

                    var unitToken = ParameterUnitConverter.ExtractForgeTokenName(unit.TypeId);
                    if (!IsDimensionlessUnitToken(unitToken))
                        allDimensionless = false;
                }

                return allDimensionless
                    ? ParameterUnitConverter.SpecDimensionless
                    : ParameterUnitConverter.SpecUnmappedPhysical;
            }
            catch
            {
                // Non-measurable specs (e.g. non-unit ForgeTypeIds) throw ArgumentException in GetValidUnits.
                return ParameterUnitConverter.SpecDimensionless;
            }
        }

        private static bool IsDimensionlessUnitToken(string unitToken)
        {
            if (string.IsNullOrEmpty(unitToken))
                return true;

            return string.Equals(unitToken, "general", StringComparison.OrdinalIgnoreCase)
                || string.Equals(unitToken, "fixed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(unitToken, "currency", StringComparison.OrdinalIgnoreCase)
                || string.Equals(unitToken, "percentage", StringComparison.OrdinalIgnoreCase);
        }
    }
}
