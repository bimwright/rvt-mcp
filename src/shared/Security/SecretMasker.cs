using System.Text.RegularExpressions;

namespace RvtMcp.Plugin
{
    public static class SecretMasker
    {
        private static readonly Regex[] Patterns = new[]
        {
            // OpenAI / Anthropic style: sk-... or sk-ant-...
            new Regex(@"sk-[A-Za-z0-9_\-]{10,}", RegexOptions.Compiled),
            // AWS access key IDs (AKIA / ASIA + 16 uppercase alphanumeric chars)
            new Regex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            // GitHub personal / fine-grained access tokens
            new Regex(@"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            // PEM private key blocks
            new Regex(@"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY-----", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            // Bearer tokens
            new Regex(@"(?i)bearer\s+[A-Za-z0-9_\-\.=]+", RegexOptions.Compiled),
            // Authorization header
            new Regex(@"(?i)""authorization""\s*:\s*""[^""]+""", RegexOptions.Compiled),
            // Generic api_key / apikey JSON field
            new Regex(@"(?i)""api[_\-]?key""\s*:\s*""[^""]+""", RegexOptions.Compiled),
            // password JSON field
            new Regex(@"(?i)""password""\s*:\s*""[^""]+""", RegexOptions.Compiled),
        };

        // JSON string fields for session tokens and secrets (keep key, mask value)
        private static readonly Regex JsonSecretField = new Regex(
            @"(""(?:auth_token|token|access_token|refresh_token|secret|client_secret)""\s*:\s*"")(?:\\.|[^""\\\r\n])+("")",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Escaped JSON string fields (e.g. JSON logged inside a JSON string)
        private static readonly Regex EscapedJsonSecretField = new Regex(
            @"(\\""(?:auth_token|token|access_token|refresh_token|secret|client_secret)\\""\s*:\s*\\"")(?:\\[^""\r\n]|[^""\\\r\n])+(\\"")",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Unquoted snake_case key=value / key: value pairs (e.g. log lines or URL queries).
        // The separator must touch the key, so a spaced C# assignment such as
        // `var api_key = Environment.GetEnvironmentVariable("K");` stays readable and storable.
        private static readonly Regex KeyValueSecret = new Regex(
            @"(\b(?:auth_token|access_token|refresh_token|client_secret|api_key)\b(?::(?!:)[ \t]*|=(?!=)))[^\s,&;'""()\[\]{}<>\\]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Mask(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var result = input;
            foreach (var rx in Patterns)
                result = rx.Replace(result, "[REDACTED]");
            result = JsonSecretField.Replace(result, "$1[REDACTED]$2");
            result = EscapedJsonSecretField.Replace(result, "$1[REDACTED]$2");
            result = KeyValueSecret.Replace(result, "$1[REDACTED]");
            return result;
        }
    }
}
