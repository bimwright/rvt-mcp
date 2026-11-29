using System;
using System.Globalization;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Host-free unit conversion for all parameter writers (mm/m/mm2/m2/mm3/m3/deg/internal -> Revit internal feet/radians).
    /// Unified plain-number defaults match read tools: length -> mm, area -> m2, volume -> m3, angle -> deg.
    /// </summary>
    public static class ParameterUnitConverter
    {
        public const double MillimetersPerFoot = 304.8;
        public const double MetersPerFoot = 0.3048;
        public const double SquareMillimetersPerSquareFoot = MillimetersPerFoot * MillimetersPerFoot;
        public const double SquareMetersPerSquareFoot = MetersPerFoot * MetersPerFoot;
        public const double CubicMillimetersPerCubicFoot = MillimetersPerFoot * MillimetersPerFoot * MillimetersPerFoot;
        public const double CubicMetersPerCubicFoot = MetersPerFoot * MetersPerFoot * MetersPerFoot;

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
                    case "length":
                        unitUsed = "mm";
                        return value / MillimetersPerFoot;
                    case "area":
                        unitUsed = "m2";
                        return value / SquareMetersPerSquareFoot;
                    case "volume":
                        unitUsed = "m3";
                        return value / CubicMetersPerCubicFoot;
                    case "angle":
                        unitUsed = "deg";
                        return value * Math.PI / 180.0;
                    default:
                        error = "Cannot auto-infer units for this parameter type. Please specify 'unit' explicitly (internal, mm, m, mm2, m2, mm3, m3, deg).";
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
                case "m":
                    unitUsed = "m";
                    return value / MetersPerFoot;
                case "mm2":
                    unitUsed = "mm2";
                    return value / SquareMillimetersPerSquareFoot;
                case "m2":
                    unitUsed = "m2";
                    return value / SquareMetersPerSquareFoot;
                case "mm3":
                    unitUsed = "mm3";
                    return value / CubicMillimetersPerCubicFoot;
                case "m3":
                    unitUsed = "m3";
                    return value / CubicMetersPerCubicFoot;
                case "deg":
                    unitUsed = "deg";
                    return value * Math.PI / 180.0;
                default:
                    error = $"Unsupported unit override: {requestedUnit}";
                    return 0;
            }
        }

        /// <summary>
        /// Parses a numeric string with an optional explicit unit suffix (e.g. "25", "25 m2", "25 m²", "1.5 m3", "25000000 mm2")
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
                    error = $"Unsupported unit suffix: {inlineUnit}";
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
                    case "length":
                        interpretedUnit = "millimeters";
                        internalValue = parsedNumber / MillimetersPerFoot;
                        return true;
                    case "area":
                        interpretedUnit = "squareMeters";
                        internalValue = parsedNumber / SquareMetersPerSquareFoot;
                        return true;
                    case "volume":
                        interpretedUnit = "cubicMeters";
                        internalValue = parsedNumber / CubicMetersPerCubicFoot;
                        return true;
                    case "angle":
                        interpretedUnit = "degrees";
                        internalValue = parsedNumber * Math.PI / 180.0;
                        return true;
                    default:
                        interpretedUnit = "internal";
                        internalValue = parsedNumber;
                        return true;
                }
            }

            var normalizedUnit = NormalizeUnitToken(inlineUnit);
            if (!IsKnownUnit(normalizedUnit))
            {
                error = $"Unsupported unit suffix: {inlineUnit}";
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
                case "m":
                case "meter":
                case "meters":
                    return "m";
                case "mm2":
                case "sqmm":
                case "squaremillimeter":
                case "squaremillimeters":
                    return "mm2";
                case "m2":
                case "sqm":
                case "squaremeter":
                case "squaremeters":
                    return "m2";
                case "mm3":
                case "cubicmillimeter":
                case "cubicmillimeters":
                    return "mm3";
                case "m3":
                case "cubicmeter":
                case "cubicmeters":
                    return "m3";
                case "deg":
                case "degree":
                case "degrees":
                case "°":
                    return "deg";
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
                case "m":
                case "mm2":
                case "m2":
                case "mm3":
                case "m3":
                case "deg":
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
                case "length": return normalizedUnit == "mm" || normalizedUnit == "m";
                case "area": return normalizedUnit == "mm2" || normalizedUnit == "m2";
                case "volume": return normalizedUnit == "mm3" || normalizedUnit == "m3";
                case "angle": return normalizedUnit == "deg";
                default: return false;
            }
        }

        private static string CanonicalLongUnitName(string shortUnit)
        {
            switch (shortUnit)
            {
                case "mm": return "millimeters";
                case "m": return "meters";
                case "mm2": return "squareMillimeters";
                case "m2": return "squareMeters";
                case "mm3": return "cubicMillimeters";
                case "m3": return "cubicMeters";
                case "deg": return "degrees";
                default: return "internal";
            }
        }
    }
}
