using System;
using System.Collections.Generic;
using System.Globalization;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Host-free unit conversion, ForgeTypeId spec classification, and unit-label mapping for parameter tools.
    /// Unified plain-number defaults match read tools: length -> mm, area -> m2, volume -> m3, angle -> deg.
    /// Explicit inline units support Metric, Imperial, and raw Revit internal units.
    /// </summary>
    public static class ParameterUnitConverter
    {
        public const string SpecLength = "length";
        public const string SpecArea = "area";
        public const string SpecVolume = "volume";
        public const string SpecAngle = "angle";
        public const string SpecDimensionless = "dimensionless";
        public const string SpecUnmappedPhysical = "unmapped_physical";

        public const double MillimetersPerFoot = 304.8;
        public const double CentimetersPerFoot = 30.48;
        public const double MetersPerFoot = 0.3048;
        public const double InchesPerFoot = 12.0;
        public const double SquareMillimetersPerSquareFoot = MillimetersPerFoot * MillimetersPerFoot;
        public const double SquareCentimetersPerSquareFoot = CentimetersPerFoot * CentimetersPerFoot;
        public const double SquareMetersPerSquareFoot = MetersPerFoot * MetersPerFoot;
        public const double SquareInchesPerSquareFoot = InchesPerFoot * InchesPerFoot;
        public const double CubicMillimetersPerCubicFoot = MillimetersPerFoot * MillimetersPerFoot * MillimetersPerFoot;
        public const double CubicMetersPerCubicFoot = MetersPerFoot * MetersPerFoot * MetersPerFoot;
        public const double CubicInchesPerCubicFoot = InchesPerFoot * InchesPerFoot * InchesPerFoot;

        private static readonly HashSet<string> LengthSpecNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "length",
            "distance",
            "sheetlength",
            "pipesize",
            "ductsize",
            "pipedimension",
            "pipeinsulationthickness",
            "ductinsulationthickness",
            "ductliningthickness",
            "cabletraysize",
            "conduitsize",
            "bardiameter",
            "wirediameter",
            "sectiondimension",
            "reinforcementlength",
            "reinforcementcover",
            "reinforcementspacing",
            "crackwidth",
            "displacement",
            "roughness",
            "hvacroughness",
            "pipingroughness",
            "benddiameter",
            "stationing",
            "stationinginterval",
            "surfaceheight"
        };

        private static readonly HashSet<string> AreaSpecNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "area",
            "sectionarea",
            "reinforcementarea",
            "surfacearea",
            "crosssection"
        };

        private static readonly HashSet<string> VolumeSpecNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "volume",
            "reinforcementvolume"
        };

        private static readonly HashSet<string> AngleSpecNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "angle",
            "rotationangle",
            "siteangle"
        };

        private static readonly HashSet<string> DimensionlessSpecNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "number",
            "currency",
            "numberofpoles",
            "percentage"
        };

        /// <summary>
        /// Classifies a Revit ForgeTypeId string (e.g. "autodesk.spec.aec.piping:pipeSize-2.0.0") into one of six
        /// canonical kinds: length, area, volume, angle, dimensionless, or unmapped_physical.
        /// </summary>
        public static string ClassifySpecTypeId(string typeId)
        {
            if (string.IsNullOrWhiteSpace(typeId))
                return SpecDimensionless;

            var specName = ExtractForgeTokenName(typeId);
            if (string.IsNullOrEmpty(specName))
                return SpecDimensionless;

            if (LengthSpecNames.Contains(specName))
                return SpecLength;
            if (AreaSpecNames.Contains(specName))
                return SpecArea;
            if (VolumeSpecNames.Contains(specName))
                return SpecVolume;
            if (AngleSpecNames.Contains(specName))
                return SpecAngle;
            if (DimensionlessSpecNames.Contains(specName))
                return SpecDimensionless;

            return SpecUnmappedPhysical;
        }

        /// <summary>
        /// Converts a Revit internal double value (ft, ft², ft³, rad) to canonical wire units (mm, m2, m3, deg)
        /// for readback on length/area/volume/angle parameters.
        /// </summary>
        public static bool TryConvertFromInternalToCanonical(
            double internalValue,
            string specKind,
            out double canonicalValue,
            out string canonicalUnit)
        {
            canonicalValue = 0;
            canonicalUnit = null;

            if (double.IsNaN(internalValue) || double.IsInfinity(internalValue))
                return false;

            switch (specKind)
            {
                case SpecLength:
                    canonicalValue = Math.Round(internalValue * MillimetersPerFoot, 6);
                    canonicalUnit = "mm";
                    return true;
                case SpecArea:
                    canonicalValue = Math.Round(internalValue * SquareMetersPerSquareFoot, 6);
                    canonicalUnit = "m2";
                    return true;
                case SpecVolume:
                    canonicalValue = Math.Round(internalValue * CubicMetersPerCubicFoot, 6);
                    canonicalUnit = "m3";
                    return true;
                case SpecAngle:
                    canonicalValue = Math.Round(internalValue * (180.0 / Math.PI), 6);
                    canonicalUnit = "deg";
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Maps a Revit UnitTypeId string (e.g. "autodesk.unit.unit:feetFractionalInches-1.0.1") to a concise human label.
        /// </summary>
        public static string MapUnitTypeIdToLabel(string unitTypeId)
        {
            if (string.IsNullOrWhiteSpace(unitTypeId))
                return null;

            var token = ExtractForgeTokenName(unitTypeId);
            if (string.IsNullOrEmpty(token))
                return null;

            switch (token.ToLowerInvariant())
            {
                case "millimeters": return "mm";
                case "centimeters": return "cm";
                case "decimeters": return "dm";
                case "meters": return "m";
                case "metersandcentimeters": return "m-cm";
                case "feetfractionalinches": return "ft-in";
                case "fractionalinches":
                case "inches":
                case "decimalinches": return "in";
                case "feet":
                case "decimalfeet": return "ft";
                case "ussurveyfeet": return "usft";
                case "squaremillimeters": return "mm2";
                case "squarecentimeters": return "cm2";
                case "squaremeters": return "m2";
                case "squareinches": return "in2";
                case "squarefeet": return "ft2";
                case "cubicmillimeters": return "mm3";
                case "cubiccentimeters": return "cm3";
                case "cubicmeters": return "m3";
                case "cubicinches": return "in3";
                case "cubicfeet": return "ft3";
                case "degrees":
                case "degreesminutes":
                case "slopedegrees": return "deg";
                case "radians": return "rad";
                case "gradians": return "grad";
                case "percentage": return "%";
                case "risedividedby12inches": return "in/12in";
                case "risedividedby1000millimeters": return "mm/1000mm";
                case "risedividedby10feet": return "ft/10ft";
                case "risedividedby1foot": return "ft/ft";
                case "millimeterspermeter": return "mm/m";
                case "ratioto1": return "1:x";
                case "ratioto10": return "10:x";
                case "ratioto12": return "12:x";
                case "general":
                case "fixed": return "number";
                default: return token;
            }
        }

        /// <summary>
        /// Validates that an explicit valueType ("display" or "internal") on set_parameter_value_by_guid
        /// does not conflict with an explicit unit parameter.
        /// </summary>
        public static bool TryValidateByGuidValueTypeAndUnit(string requestedValueType, string requestedUnit, out string error)
        {
            error = null;

            if (string.Equals(requestedValueType, "display", StringComparison.OrdinalIgnoreCase))
            {
                bool unitIsAuto = string.IsNullOrEmpty(requestedUnit)
                    || string.Equals(requestedUnit, "auto", StringComparison.OrdinalIgnoreCase);
                if (!unitIsAuto)
                {
                    error = $"Conflicting units: valueType is 'display' (uses project display units) but unit parameter specifies '{requestedUnit}'.";
                    return false;
                }
                return true;
            }

            if (string.Equals(requestedValueType, "internal", StringComparison.OrdinalIgnoreCase))
            {
                bool unitIsAutoOrInternal = string.IsNullOrEmpty(requestedUnit)
                    || string.Equals(requestedUnit, "auto", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(requestedUnit, "internal", StringComparison.OrdinalIgnoreCase);
                if (!unitIsAutoOrInternal)
                {
                    error = $"Conflicting units: valueType is 'internal' but unit parameter specifies '{requestedUnit}'.";
                    return false;
                }
                return true;
            }

            return true;
        }

        /// <summary>
        /// Parses a numeric string for explicit valueType="internal" (raw Revit internal units, no conversion).
        /// </summary>
        public static bool TryParseInternalDouble(string rawValue, out double parsedNumber, out string error)
        {
            parsedNumber = 0;
            error = null;

            if (!TrySplitNumberAndOptionalUnit(rawValue, out parsedNumber, out var inlineUnit, out error))
                return false;

            if (!string.IsNullOrEmpty(inlineUnit) && NormalizeUnitToken(inlineUnit) != "internal")
            {
                if (LooksLikeDecimalComma(inlineUnit))
                {
                    error = $"Decimal comma in '{rawValue}' is not supported with valueType='internal'. Use a decimal point '.' (e.g. '0.25'), or pass valueType='display' to parse using Revit's UI locale.";
                    return false;
                }
                error = $"valueType 'internal' does not accept unit suffix '{inlineUnit}'. Pass a plain number in Revit internal units or use valueType='double'.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Converts a finite double value with an explicit or auto-inferred unit into Revit internal units (ft, ft², ft³, rad).
        /// Rejects NaN/Infinity and refuses incompatible unit/spec combinations (e.g. unit="mm" on an area parameter).
        /// </summary>
        public static double ConvertByUnitToInternal(
            double value,
            string inferredSpec,
            string requestedUnit,
            out string unitUsed,
            out string error)
        {
            error = null;
            unitUsed = requestedUnit;

            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                error = "Value must be a finite number.";
                return 0;
            }

            if (string.Equals(requestedUnit, "auto", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(requestedUnit))
            {
                switch (inferredSpec)
                {
                    case SpecLength:
                        unitUsed = "mm";
                        return value / MillimetersPerFoot;
                    case SpecArea:
                        unitUsed = "m2";
                        return value / SquareMetersPerSquareFoot;
                    case SpecVolume:
                        unitUsed = "m3";
                        return value / CubicMetersPerCubicFoot;
                    case SpecAngle:
                        unitUsed = "deg";
                        return value * Math.PI / 180.0;
                    case SpecDimensionless:
                        unitUsed = "internal";
                        return value;
                    default:
                        error = "Cannot auto-infer units for this parameter type. Pass valueType='display' with project units, valueType='internal', or specify 'unit' explicitly (internal, mm, cm, m, in, ft, mm2, cm2, m2, in2, ft2, mm3, m3, in3, ft3, deg, rad).";
                        return 0;
                }
            }

            var normalized = NormalizeUnitToken(requestedUnit);
            if (!IsKnownUnit(normalized))
            {
                error = $"Unsupported unit override: {requestedUnit}";
                return 0;
            }

            if (!string.IsNullOrEmpty(inferredSpec)
                && normalized != "internal"
                && !IsUnitCompatibleWithSpec(normalized, inferredSpec))
            {
                error = $"Unit '{requestedUnit}' is incompatible with parameter spec '{inferredSpec}'.";
                return 0;
            }

            switch (normalized)
            {
                case "internal":
                    unitUsed = "internal";
                    return value;
                case "mm":
                    unitUsed = "mm";
                    return value / MillimetersPerFoot;
                case "cm":
                    unitUsed = "cm";
                    return value / CentimetersPerFoot;
                case "m":
                    unitUsed = "m";
                    return value / MetersPerFoot;
                case "in":
                    unitUsed = "in";
                    return value / InchesPerFoot;
                case "ft":
                    unitUsed = "ft";
                    return value;
                case "mm2":
                    unitUsed = "mm2";
                    return value / SquareMillimetersPerSquareFoot;
                case "cm2":
                    unitUsed = "cm2";
                    return value / SquareCentimetersPerSquareFoot;
                case "m2":
                    unitUsed = "m2";
                    return value / SquareMetersPerSquareFoot;
                case "in2":
                    unitUsed = "in2";
                    return value / SquareInchesPerSquareFoot;
                case "ft2":
                    unitUsed = "ft2";
                    return value;
                case "mm3":
                    unitUsed = "mm3";
                    return value / CubicMillimetersPerCubicFoot;
                case "m3":
                    unitUsed = "m3";
                    return value / CubicMetersPerCubicFoot;
                case "in3":
                    unitUsed = "in3";
                    return value / CubicInchesPerCubicFoot;
                case "ft3":
                    unitUsed = "ft3";
                    return value;
                case "deg":
                    unitUsed = "deg";
                    return value * Math.PI / 180.0;
                case "rad":
                    unitUsed = "rad";
                    return value;
                default:
                    error = $"Unsupported unit override: {requestedUnit}";
                    return 0;
            }
        }

        /// <summary>
        /// Parses a numeric string with an optional explicit unit suffix (e.g. "25", "25 m2", "4 in", "1.5 ft", "25000000 mm2")
        /// for set_parameter_value_by_guid. Rejects NaN/Infinity, incompatible units, and conflicting suffix vs requestedUnit.
        /// </summary>
        public static bool TryParseAndConvertByGuidDouble(
            string rawValue,
            string inferredSpec,
            string requestedUnit,
            out double internalValue,
            out string unitUsed,
            out string error)
        {
            internalValue = 0;
            unitUsed = null;
            error = null;

            if (!TrySplitNumberAndOptionalUnit(rawValue, out var parsedNumber, out var inlineUnit, out error))
                return false;

            var effectiveUnit = requestedUnit;
            if (!string.IsNullOrEmpty(inlineUnit))
            {
                var normalizedInline = NormalizeUnitToken(inlineUnit);
                if (!IsKnownUnit(normalizedInline))
                {
                    error = FormatUnsupportedInlineUnitError(rawValue, inlineUnit);
                    return false;
                }

                bool requestedIsAuto = string.IsNullOrEmpty(requestedUnit)
                    || string.Equals(requestedUnit, "auto", StringComparison.OrdinalIgnoreCase);
                if (!requestedIsAuto && NormalizeUnitToken(requestedUnit) != normalizedInline)
                {
                    error = $"Conflicting units: value specifies '{inlineUnit}' but unit parameter specifies '{requestedUnit}'.";
                    return false;
                }

                effectiveUnit = normalizedInline;
            }

            internalValue = ConvertByUnitToInternal(parsedNumber, inferredSpec, effectiveUnit, out unitUsed, out error);
            return error == null;
        }

        /// <summary>
        /// Parses a numeric string with an optional explicit unit suffix for set_element_parameter_values / set_type_parameter_values.
        /// Plain numbers use the unified defaults matching read tools: length -> mm, area -> m2, volume -> m3, angle -> deg.
        /// </summary>
        public static bool TryParseAndConvertElementParameterDouble(
            string rawValue,
            string inferredSpec,
            out double parsedNumber,
            out double internalValue,
            out string interpretedUnit,
            out string error)
        {
            return TryParseAndConvertElementParameterDouble(
                rawValue,
                inferredSpec,
                specId: null,
                out parsedNumber,
                out internalValue,
                out interpretedUnit,
                out error);
        }

        /// <summary>
        /// Parses a numeric string with an optional explicit unit suffix and includes specId in diagnostics when an unmapped physical spec is rejected.
        /// </summary>
        public static bool TryParseAndConvertElementParameterDouble(
            string rawValue,
            string inferredSpec,
            string specId,
            out double parsedNumber,
            out double internalValue,
            out string interpretedUnit,
            out string error)
        {
            parsedNumber = 0;
            internalValue = 0;
            interpretedUnit = null;
            error = null;

            if (!TrySplitNumberAndOptionalUnit(rawValue, out parsedNumber, out var inlineUnit, out error))
                return false;

            if (string.IsNullOrEmpty(inlineUnit))
            {
                switch (inferredSpec)
                {
                    case SpecLength:
                        interpretedUnit = "millimeters";
                        internalValue = parsedNumber / MillimetersPerFoot;
                        return true;
                    case SpecArea:
                        interpretedUnit = "squareMeters";
                        internalValue = parsedNumber / SquareMetersPerSquareFoot;
                        return true;
                    case SpecVolume:
                        interpretedUnit = "cubicMeters";
                        internalValue = parsedNumber / CubicMetersPerCubicFoot;
                        return true;
                    case SpecAngle:
                        interpretedUnit = "degrees";
                        internalValue = parsedNumber * Math.PI / 180.0;
                        return true;
                    case SpecUnmappedPhysical:
                        error = string.IsNullOrWhiteSpace(specId)
                            ? "This physical parameter spec has no automatic wire-unit conversion. Pass valueType='display' with project units or valueType='internal' to write raw Revit internal units."
                            : $"Parameter spec '{specId}' has no automatic wire-unit conversion. Pass valueType='display' with project units or valueType='internal' to write raw Revit internal units.";
                        return false;
                    default:
                        interpretedUnit = "internal";
                        internalValue = parsedNumber;
                        return true;
                }
            }

            var normalizedUnit = NormalizeUnitToken(inlineUnit);
            if (!IsKnownUnit(normalizedUnit))
            {
                error = FormatUnsupportedInlineUnitError(rawValue, inlineUnit);
                return false;
            }

            if (!string.IsNullOrEmpty(inferredSpec)
                && normalizedUnit != "internal"
                && !IsUnitCompatibleWithSpec(normalizedUnit, inferredSpec))
            {
                error = $"Unit '{inlineUnit}' is incompatible with parameter spec '{inferredSpec}'.";
                return false;
            }

            internalValue = ConvertByUnitToInternal(parsedNumber, inferredSpec, normalizedUnit, out var used, out error);
            if (error != null)
                return false;

            interpretedUnit = CanonicalLongUnitName(used);
            return true;
        }

        internal static string ExtractForgeTokenName(string typeId)
        {
            if (string.IsNullOrWhiteSpace(typeId))
                return null;

            var trimmed = typeId.Trim();
            var sepIndex = trimmed.LastIndexOf(':');
            if (sepIndex < 0)
                sepIndex = trimmed.LastIndexOf('.');

            var tail = sepIndex >= 0 ? trimmed.Substring(sepIndex + 1) : trimmed;
            var dashIndex = tail.IndexOf('-');
            if (dashIndex >= 0)
                tail = tail.Substring(0, dashIndex);

            return tail.Trim();
        }

        private static string FormatUnsupportedInlineUnitError(string rawValue, string inlineUnit)
        {
            if (LooksLikeDecimalComma(inlineUnit))
            {
                return $"Decimal comma in '{rawValue}' is not supported with valueType='double'. Use a decimal point '.' (e.g. '32.5'), or pass valueType='display' to parse using Revit's UI locale.";
            }

            if (LooksLikeCompoundOrFractionalImperial(inlineUnit))
            {
                return $"Compound or fractional value '{rawValue}' is not supported with valueType='double'. Pass valueType='display' to parse with project units, or pass a single unit such as '4 in' or '3.5 ft'.";
            }

            return $"Unsupported unit suffix: {inlineUnit}";
        }

        private static bool LooksLikeDecimalComma(string inlineUnit)
        {
            if (string.IsNullOrEmpty(inlineUnit))
                return false;

            var trimmed = inlineUnit.TrimStart();
            return trimmed.Length >= 2 && trimmed[0] == ',' && char.IsDigit(trimmed[1]);
        }

        private static bool LooksLikeCompoundOrFractionalImperial(string inlineUnit)
        {
            if (string.IsNullOrEmpty(inlineUnit))
                return false;

            var trimmed = inlineUnit.Trim();
            if (trimmed.Contains("'") && (trimmed.Contains("\"") || trimmed.Contains("-") || ContainsDigit(trimmed)))
                return true;
            if (trimmed.Contains("/") && ContainsDigit(trimmed))
                return true;

            return false;
        }

        private static bool ContainsDigit(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsDigit(text[i]))
                    return true;
            }
            return false;
        }

        private static bool TrySplitNumberAndOptionalUnit(
            string rawValue,
            out double parsedNumber,
            out string inlineUnit,
            out string error)
        {
            parsedNumber = 0;
            inlineUnit = null;
            error = null;

            if (string.IsNullOrWhiteSpace(rawValue))
            {
                error = "Value must be a number.";
                return false;
            }

            var trimmed = rawValue.Trim();
            if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedNumber))
            {
                if (double.IsNaN(parsedNumber) || double.IsInfinity(parsedNumber))
                {
                    error = "Value must be a finite number.";
                    return false;
                }
                return true;
            }

            int splitIndex = FindUnitSuffixIndex(trimmed);
            if (splitIndex <= 0 || splitIndex >= trimmed.Length)
            {
                error = "Value must be a number.";
                return false;
            }

            var numberPart = trimmed.Substring(0, splitIndex).Trim();
            var unitPart = trimmed.Substring(splitIndex).Trim();
            if (!double.TryParse(numberPart, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedNumber))
            {
                error = "Value must be a number.";
                return false;
            }

            if (double.IsNaN(parsedNumber) || double.IsInfinity(parsedNumber))
            {
                error = "Value must be a finite number.";
                return false;
            }

            inlineUnit = unitPart;
            return true;
        }

        private static int FindUnitSuffixIndex(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsDigit(c) || c == '.' || c == '+' || c == '-' || ((c == 'e' || c == 'E') && i > 0 && i + 1 < text.Length && (char.IsDigit(text[i + 1]) || text[i + 1] == '+' || text[i + 1] == '-')))
                    continue;
                return i;
            }
            return -1;
        }

        private static string NormalizeUnitToken(string unit)
        {
            var token = (unit ?? string.Empty).Trim().ToLowerInvariant()
                .Replace("²", "2")
                .Replace("³", "3")
                .Replace("^", "")
                .Replace(" ", "");

            switch (token)
            {
                case "mm":
                case "millimeter":
                case "millimeters":
                    return "mm";
                case "cm":
                case "centimeter":
                case "centimeters":
                    return "cm";
                case "m":
                case "meter":
                case "meters":
                    return "m";
                case "in":
                case "inch":
                case "inches":
                case "\"":
                    return "in";
                case "ft":
                case "foot":
                case "feet":
                case "'":
                    return "ft";
                case "mm2":
                case "sqmm":
                case "squaremillimeter":
                case "squaremillimeters":
                    return "mm2";
                case "cm2":
                case "sqcm":
                case "squarecentimeter":
                case "squarecentimeters":
                    return "cm2";
                case "m2":
                case "sqm":
                case "squaremeter":
                case "squaremeters":
                    return "m2";
                case "in2":
                case "sqin":
                case "squareinch":
                case "squareinches":
                    return "in2";
                case "ft2":
                case "sqft":
                case "sf":
                case "squarefoot":
                case "squarefeet":
                    return "ft2";
                case "mm3":
                case "cubicmillimeter":
                case "cubicmillimeters":
                    return "mm3";
                case "m3":
                case "cubicmeter":
                case "cubicmeters":
                    return "m3";
                case "in3":
                case "cuin":
                case "cubicinch":
                case "cubicinches":
                    return "in3";
                case "ft3":
                case "cuft":
                case "cf":
                case "cubicfoot":
                case "cubicfeet":
                    return "ft3";
                case "deg":
                case "degree":
                case "degrees":
                case "°":
                    return "deg";
                case "rad":
                case "radian":
                case "radians":
                    return "rad";
                case "internal":
                    return "internal";
                default:
                    return token;
            }
        }

        private static bool IsKnownUnit(string normalizedUnit)
        {
            switch (normalizedUnit)
            {
                case "internal":
                case "mm":
                case "cm":
                case "m":
                case "in":
                case "ft":
                case "mm2":
                case "cm2":
                case "m2":
                case "in2":
                case "ft2":
                case "mm3":
                case "m3":
                case "in3":
                case "ft3":
                case "deg":
                case "rad":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsUnitCompatibleWithSpec(string normalizedUnit, string inferredSpec)
        {
            if (normalizedUnit == "internal")
                return true;

            switch (inferredSpec)
            {
                case SpecLength:
                    return normalizedUnit == "mm" || normalizedUnit == "cm" || normalizedUnit == "m"
                        || normalizedUnit == "in" || normalizedUnit == "ft";
                case SpecArea:
                    return normalizedUnit == "mm2" || normalizedUnit == "cm2" || normalizedUnit == "m2"
                        || normalizedUnit == "in2" || normalizedUnit == "ft2";
                case SpecVolume:
                    return normalizedUnit == "mm3" || normalizedUnit == "m3"
                        || normalizedUnit == "in3" || normalizedUnit == "ft3";
                case SpecAngle:
                    return normalizedUnit == "deg" || normalizedUnit == "rad";
                default:
                    return false;
            }
        }

        private static string CanonicalLongUnitName(string shortUnit)
        {
            switch (shortUnit)
            {
                case "mm": return "millimeters";
                case "cm": return "centimeters";
                case "m": return "meters";
                case "in": return "inches";
                case "ft": return "feet";
                case "mm2": return "squareMillimeters";
                case "cm2": return "squareCentimeters";
                case "m2": return "squareMeters";
                case "in2": return "squareInches";
                case "ft2": return "squareFeet";
                case "mm3": return "cubicMillimeters";
                case "m3": return "cubicMeters";
                case "in3": return "cubicInches";
                case "ft3": return "cubicFeet";
                case "deg": return "degrees";
                case "rad": return "radians";
                default: return "internal";
            }
        }
    }
}
