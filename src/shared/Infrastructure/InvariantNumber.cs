using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Reads and writes numbers exchanged with the agent. They always use a dot as the decimal separator,
    /// whatever the Windows regional format is. "2,5" is refused: reading it as 25 would be a silent error.
    /// </summary>
    public static class InvariantNumber
    {
        public const string FormatHint = "Use a dot as the decimal separator and no thousands separator, for example 2.5.";

        public static bool TryParse(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && !double.IsNaN(value) && !double.IsInfinity(value);

        /// <summary>Reads a JSON number, or a JSON string that holds a number.</summary>
        public static bool TryRead(JToken token, out double value)
        {
            value = 0;
            if (IsNumber(token))
            {
                value = (double)token;
                return !double.IsNaN(value) && !double.IsInfinity(value);
            }
            return token?.Type == JTokenType.String && TryParse((string)token, out value);
        }

        /// <summary>Same as token.ToString(), except that JToken writes numbers in the current culture ("2,5").</summary>
        public static string Text(JToken token) => IsNumber(token) ? (string)token : token.ToString();

        /// <summary>True for text made only of digits, signs, spaces and separators, such as "2,5", but not "2.50 USD".</summary>
        public static bool LooksLikeNumber(string text) =>
            text.Any(char.IsDigit) && text.All(c => char.IsDigit(c) || char.IsWhiteSpace(c) || "+-.,'".IndexOf(c) >= 0);

        private static bool IsNumber(JToken token) =>
            token?.Type == JTokenType.Integer || token?.Type == JTokenType.Float;
    }
}
