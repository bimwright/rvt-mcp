using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Host-free import validation and CSV roundtrip reconciliation helpers for
    /// <c>workflow_data_roundtrip</c>. Ensures imported rows only mutate instance elements
    /// belonging to the requested category, rejects non-scalar keys and duplicate targets,
    /// and preserves roundtrip symmetry for CSV cells neutralized against formula injection.
    /// </summary>
    public static class WorkflowRoundtripValidator
    {
        public static string ValidateImportKeyToken(int rowIndex, string keyField, JToken keyToken, out string key)
        {
            key = null;
            if (keyToken == null || keyToken.Type == JTokenType.Null || keyToken.Type == JTokenType.Undefined)
            {
                return "Row " + rowIndex.ToString(CultureInfo.InvariantCulture) +
                    ": missing key_field '" + (keyField ?? string.Empty) + "'.";
            }

            if (keyToken.Type != JTokenType.String && keyToken.Type != JTokenType.Integer)
            {
                return "Row " + rowIndex.ToString(CultureInfo.InvariantCulture) +
                    ": key_field '" + (keyField ?? string.Empty) + "' must be a string or integer.";
            }

            var text = keyToken is JValue jv && jv.Value is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : keyToken.ToString();
            text = (text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text))
            {
                return "Row " + rowIndex.ToString(CultureInfo.InvariantCulture) +
                    ": missing key_field '" + (keyField ?? string.Empty) + "'.";
            }

            key = text;
            return null;
        }

        public static string ValidateTargetElement(
            int rowIndex,
            long elementId,
            bool isElementType,
            long? elementCategoryId,
            string elementCategoryName,
            long expectedCategoryId,
            string expectedCategoryName)
        {
            if (isElementType)
            {
                return "Row " + rowIndex.ToString(CultureInfo.InvariantCulture) +
                    " element " + elementId.ToString(CultureInfo.InvariantCulture) +
                    ": ElementType targets are not allowed in instance parameter roundtrip.";
            }

            if (!elementCategoryId.HasValue || elementCategoryId.Value != expectedCategoryId)
            {
                var actualName = string.IsNullOrWhiteSpace(elementCategoryName) ? "(none)" : elementCategoryName;
                return "Row " + rowIndex.ToString(CultureInfo.InvariantCulture) +
                    " element " + elementId.ToString(CultureInfo.InvariantCulture) +
                    ": category '" + actualName + "' does not match requested category '" +
                    (expectedCategoryName ?? string.Empty) + "'.";
            }

            return null;
        }

        public static string ValidateUniqueTargetElementId(
            int rowIndex,
            long elementId,
            string key,
            ISet<long> seenElementIds)
        {
            if (seenElementIds != null && !seenElementIds.Add(elementId))
            {
                return "Row " + rowIndex.ToString(CultureInfo.InvariantCulture) +
                    ": duplicate target element " + elementId.ToString(CultureInfo.InvariantCulture) +
                    " (key '" + (key ?? string.Empty) + "').";
            }

            return null;
        }

        /// <summary>
        /// Returns true when the imported value matches the existing parameter value,
        /// accounting for CSV formula neutralization (e.g. untouched <c>@200 c/c</c>,
        /// <c>-01 Basement</c>, <c>+/- 5mm</c> exported as <c>'@200 c/c</c> and saved back by Excel).
        /// </summary>
        public static bool IsUnchangedValue(string oldValue, string newValue, bool isCsvImport)
        {
            var oldText = oldValue ?? string.Empty;
            var newText = newValue ?? string.Empty;
            if (string.Equals(oldText, newText, StringComparison.Ordinal))
                return true;

            return isCsvImport &&
                   string.Equals(CsvCodec.NeutralizeFormula(oldText), newText, StringComparison.Ordinal);
        }

        /// <summary>
        /// Looks up a requested parameter column in an imported row, falling back to its
        /// formula-neutralized CSV header name (e.g. <c>+Offset</c> exported as <c>'+Offset</c>).
        /// </summary>
        public static bool TryGetImportCellValue(
            JObject row,
            string requestedParameterName,
            bool isCsvImport,
            out JToken valueToken)
        {
            valueToken = null;
            if (row == null || string.IsNullOrEmpty(requestedParameterName))
                return false;

            if (row.TryGetValue(requestedParameterName, StringComparison.OrdinalIgnoreCase, out valueToken))
                return true;

            if (isCsvImport)
            {
                var neutralized = CsvCodec.NeutralizeFormula(requestedParameterName);
                if (!string.Equals(neutralized, requestedParameterName, StringComparison.Ordinal) &&
                    row.TryGetValue(neutralized, StringComparison.OrdinalIgnoreCase, out valueToken))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Maps an inferred CSV header column back to the original Revit parameter name when
        /// export prefixed it with <c>'</c> for formula neutralization (e.g. <c>'+Offset</c> → <c>+Offset</c>).
        /// </summary>
        public static string ResolveImportParameterName(
            string columnName,
            bool isCsvImport,
            Func<string, bool> parameterExists)
        {
            if (string.IsNullOrEmpty(columnName) || !isCsvImport || parameterExists == null)
                return columnName;

            if (parameterExists(columnName))
                return columnName;

            if (columnName.Length > 1 && columnName[0] == '\'')
            {
                var unprefixed = columnName.Substring(1);
                if (string.Equals(CsvCodec.NeutralizeFormula(unprefixed), columnName, StringComparison.Ordinal) &&
                    parameterExists(unprefixed))
                {
                    return unprefixed;
                }
            }

            return columnName;
        }
    }
}
