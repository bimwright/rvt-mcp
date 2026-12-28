using System;
using System.Text.RegularExpressions;

namespace RvtMcp.Plugin
{
    public static class SecretMasker
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        private static readonly Regex[] Patterns = new[]
        {
            // OpenAI / Anthropic style: sk-... or sk-ant-...
            new Regex(@"sk-[A-Za-z0-9_\-]{10,}", RegexOptions.Compiled),
            // AWS access key IDs (AKIA / ASIA + 16 uppercase alphanumeric chars)
            new Regex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            // GitHub personal / fine-grained access tokens
            new Regex(@"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.Compiled | RegexOptions.CultureInvariant),
            // Bearer tokens
            new Regex(@"(?i)bearer\s+[A-Za-z0-9_\-\.=]+", RegexOptions.Compiled),
            // Authorization header
            new Regex(@"(?i)""authorization""\s*:\s*""[^""]+""", RegexOptions.Compiled),
            // Generic api_key / apikey JSON field
            new Regex(@"(?i)""api[_\-]?key""\s*:\s*""[^""]+""", RegexOptions.Compiled),
            // password JSON field
            new Regex(@"(?i)""password""\s*:\s*""[^""]+""", RegexOptions.Compiled),
        };

        // Complete multiline (or escaped-\n) PEM private key blocks
        private static readonly Regex PemBlock = new Regex(
            @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----[\s\S]*?-----END (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RegexTimeout);

        // Truncated / unclosed PEM private key blocks (header + optional armor headers/base64 lines)
        private static readonly Regex TruncatedPemBlock = new Regex(
            @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----(?:(?:\\r\\n|\\n|\r?\n)(?:(?:Proc-Type|DEK-Info):[^\r\n\\""']+|[A-Za-z0-9+/=]{4,}(?=$|\r|\n|\\r|\\n|""|')))*",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RegexTimeout);

        // JSON string fields for session tokens and secrets (keep key, mask value)
        private static readonly Regex JsonSecretField = new Regex(
            @"(""(?:auth_token|token|access_token|refresh_token|secret|client_secret)""\s*:\s*"")(?:\\.|[^""\\\r\n])+("")",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Escaped JSON string fields (e.g. JSON logged inside a JSON string)
        private static readonly Regex EscapedJsonSecretField = new Regex(
            @"(\\""(?:auth_token|token|access_token|refresh_token|secret|client_secret|password)\\""\s*:\s*\\"")(?:\\[^""\r\n]|[^""\\\r\n])+(\\"")",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Unquoted key=value / key: value pairs (e.g. log lines or URL queries).
        // The separator must touch the key, so a spaced C# assignment such as
        // `var api_key = Environment.GetEnvironmentVariable("K");` stays readable and storable.
        private static readonly Regex KeyValueSecret = new Regex(
            @"(\b(?:auth_token|access_token|refresh_token|client_secret|api_key|password)\b(?::(?!:)[ \t]*|=(?!=)))[^\s,&;'""()\[\]{}<>\\]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Mask(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var result = input;
            if (result.IndexOf("-----BEGIN ", StringComparison.Ordinal) >= 0)
            {
                result = PemBlock.Replace(result, "[REDACTED]");
                if (result.IndexOf("-----BEGIN ", StringComparison.Ordinal) >= 0)
                    result = TruncatedPemBlock.Replace(result, "[REDACTED]");
            }
            foreach (var rx in Patterns)
                result = rx.Replace(result, "[REDACTED]");
            result = JsonSecretField.Replace(result, "$1[REDACTED]$2");
            result = EscapedJsonSecretField.Replace(result, "$1[REDACTED]$2");
            result = KeyValueSecret.Replace(result, "$1[REDACTED]");
            return result;
        }
    }
}
