using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public sealed class SecretMaskerTests
    {
        [Theory]
        [InlineData("key sk-ant-api03-1234567890abcdef end", "key [REDACTED] end")]
        [InlineData("Authorization: Bearer abc123.def-456_ghi=", "Authorization: [REDACTED]")]
        [InlineData("header bearer abc123def456", "header [REDACTED]")]
        [InlineData("{\"authorization\":\"Basic synthetic123\"}", "{[REDACTED]}")]
        [InlineData("{\"api_key\": \"abc123def456\"}", "{[REDACTED]}")]
        [InlineData("{\"apikey\":\"abc123def456\"}", "{[REDACTED]}")]
        [InlineData("{\"api-key\": \"abc123def456\"}", "{[REDACTED]}")]
        [InlineData("{\"password\": \"synthetic-pass\"}", "{[REDACTED]}")]
        public void Mask_keeps_existing_patterns_unchanged(string input, string expected)
        {
            Assert.Equal(expected, SecretMasker.Mask(input));
        }

        [Theory]
        [InlineData("{\"auth_token\":\"abc123def456\"}", "{\"auth_token\":\"[REDACTED]\"}")]
        [InlineData("{\"auth_token\": \"abc123def456\"}", "{\"auth_token\": \"[REDACTED]\"}")]
        [InlineData("{\"auth_token\" : \"abc123def456\"}", "{\"auth_token\" : \"[REDACTED]\"}")]
        [InlineData("{\"AUTH_TOKEN\": \"abc123+def/456==\"}", "{\"AUTH_TOKEN\": \"[REDACTED]\"}")]
        [InlineData("{\"token\":\"abc123def456\"}", "{\"token\":\"[REDACTED]\"}")]
        [InlineData("{\"Token\": \"abc123def456\"}", "{\"Token\": \"[REDACTED]\"}")]
        [InlineData("{\"access_token\":\"abc123def456\"}", "{\"access_token\":\"[REDACTED]\"}")]
        [InlineData("{\"refresh_token\": \"abc123def456\"}", "{\"refresh_token\": \"[REDACTED]\"}")]
        [InlineData("{\"secret\":\"abc123def456\"}", "{\"secret\":\"[REDACTED]\"}")]
        [InlineData("{\"client_secret\" : \"abc123def456\"}", "{\"client_secret\" : \"[REDACTED]\"}")]
        [InlineData("{\"CLIENT_SECRET\":\"abc\\u002Bdef\"}", "{\"CLIENT_SECRET\":\"[REDACTED]\"}")]
        [InlineData("{\"id\":\"catalog-1\",\"command\":\"set_tool_catalog\",\"params\":{},\"token\":\"abc123+def/456==\"}",
            "{\"id\":\"catalog-1\",\"command\":\"set_tool_catalog\",\"params\":{},\"token\":\"[REDACTED]\"}")]
        public void Mask_masks_json_token_and_secret_fields_while_keeping_keys(string input, string expected)
        {
            var masked = SecretMasker.Mask(input);
            Assert.Equal(expected, masked);
            Assert.Equal(masked, SecretMasker.Mask(masked));
        }

        [Theory]
        [InlineData("{\\\"auth_token\\\":\\\"abc123def456\\\"}", "{\\\"auth_token\\\":\\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"auth_token\\\" : \\\"abc123def456\\\"}", "{\\\"auth_token\\\" : \\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"AUTH_TOKEN\\\":\\\"abc123+def/456==\\\"}", "{\\\"AUTH_TOKEN\\\":\\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"token\\\":\\\"abc123def456\\\"}", "{\\\"token\\\":\\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"access_token\\\": \\\"abc123def456\\\"}", "{\\\"access_token\\\": \\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"refresh_token\\\":\\\"abc123def456\\\"}", "{\\\"refresh_token\\\":\\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"secret\\\":\\\"abc123def456\\\"}", "{\\\"secret\\\":\\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"client_secret\\\":\\\"abc123def456\\\"}", "{\\\"client_secret\\\":\\\"[REDACTED]\\\"}")]
        [InlineData("{\\\"password\\\":\\\"abc123def456\\\"}", "{\\\"password\\\":\\\"[REDACTED]\\\"}")]
        public void Mask_masks_escaped_json_token_and_secret_fields(string input, string expected)
        {
            var masked = SecretMasker.Mask(input);
            Assert.Equal(expected, masked);
            Assert.Equal(masked, SecretMasker.Mask(masked));
        }

        [Fact]
        public void Mask_masks_nested_json_inside_json_string_and_keeps_valid_json()
        {
            var inner = JsonConvert.SerializeObject(new
            {
                target_id = "revit-2026-12345",
                auth_token = "abc123+def/456=="
            });
            var outer = JsonConvert.SerializeObject(new { message = inner });

            var masked = SecretMasker.Mask(outer);

            Assert.DoesNotContain("abc123+def/456==", masked);
            var parsedOuter = JObject.Parse(masked);
            var parsedInner = JObject.Parse(parsedOuter.Value<string>("message"));
            Assert.Equal("revit-2026-12345", parsedInner.Value<string>("target_id"));
            Assert.Equal("[REDACTED]", parsedInner.Value<string>("auth_token"));
        }

        [Theory]
        [InlineData("auth_token=abc123def456", "auth_token=[REDACTED]")]
        [InlineData("auth_token: abc123def456", "auth_token: [REDACTED]")]
        [InlineData("AUTH_TOKEN=abc123+def/456==", "AUTH_TOKEN=[REDACTED]")]
        [InlineData("access_token=abc123def456", "access_token=[REDACTED]")]
        [InlineData("access_token: abc123def456", "access_token: [REDACTED]")]
        [InlineData("refresh_token=abc123def456", "refresh_token=[REDACTED]")]
        [InlineData("refresh_token: abc123def456", "refresh_token: [REDACTED]")]
        [InlineData("client_secret=abc123def456", "client_secret=[REDACTED]")]
        [InlineData("client_secret: abc123def456", "client_secret: [REDACTED]")]
        [InlineData("api_key=abc123def456", "api_key=[REDACTED]")]
        [InlineData("API_KEY: abc123def456", "API_KEY: [REDACTED]")]
        [InlineData("password=synthetic-pass-123", "password=[REDACTED]")]
        [InlineData("password: synthetic-pass-123", "password: [REDACTED]")]
        [InlineData("PASSWORD=p@ss!word", "PASSWORD=[REDACTED]")]
        [InlineData("https://example.test/v1?password=synthetic123&format=json",
            "https://example.test/v1?password=[REDACTED]&format=json")]
        [InlineData("https://example.test/v1?auth_token=abc123def456&format=json",
            "https://example.test/v1?auth_token=[REDACTED]&format=json")]
        [InlineData("[auth_token=abc123def456]", "[auth_token=[REDACTED]]")]
        [InlineData("auth_token=abc123def456(revit:1)", "auth_token=[REDACTED](revit:1)")]
        public void Mask_masks_unquoted_snake_case_key_value_pairs(string input, string expected)
        {
            var masked = SecretMasker.Mask(input);
            Assert.Equal(expected, masked);
            Assert.Equal(masked, SecretMasker.Mask(masked));
        }

        [Theory]
        [InlineData("var token = cancellationToken;")]
        [InlineData("CancellationToken token = default;")]
        [InlineData("token.ThrowIfCancellationRequested();")]
        [InlineData("var secret = GetSecret();")]
        [InlineData("tokenCount = 3")]
        [InlineData("\"Token budget exceeded\"")]
        [InlineData("{\"token_is_appcontainer\": true}")]
        [InlineData("{\"tokens\": 12}")]
        [InlineData("{\"page_token\": \"next-page-2\"}")]
        [InlineData("if (auth_token == expected) return;")]
        [InlineData("var api_key = Environment.GetEnvironmentVariable(\"K\");")]
        [InlineData("string auth_token = request.Headers[\"X\"];")]
        [InlineData("var password = GetPassword();")]
        [InlineData("if (password == expected) return;")]
        [InlineData("")]
        public void Mask_leaves_ordinary_code_prose_and_unrelated_fields_unchanged(string input)
        {
            Assert.Equal(input, SecretMasker.Mask(input));
        }

        [Theory]
        [InlineData("PRIVATE KEY")]
        [InlineData("RSA PRIVATE KEY")]
        [InlineData("EC PRIVATE KEY")]
        [InlineData("OPENSSH PRIVATE KEY")]
        [InlineData("ENCRYPTED PRIVATE KEY")]
        public void Mask_masks_entire_multiline_pem_private_key_block(string label)
        {
            var input =
                $"prefix\n-----BEGIN {label}-----\n" +
                "MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQC7synthetic1\n" +
                "SecondBase64BodyLineOfPrivateKeyData+/==\n" +
                $"-----END {label}-----\nsuffix";

            var masked = SecretMasker.Mask(input);

            Assert.Equal("prefix\n[REDACTED]\nsuffix", masked);
            Assert.DoesNotContain("MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQC7synthetic1", masked);
            Assert.DoesNotContain("SecondBase64BodyLineOfPrivateKeyData", masked);
            Assert.DoesNotContain("END " + label, masked);
            Assert.Equal(masked, SecretMasker.Mask(masked));
        }

        [Fact]
        public void Mask_masks_escaped_json_and_truncated_pem_private_key_blocks()
        {
            var jsonPem = JsonConvert.SerializeObject(new
            {
                key = "-----BEGIN RSA PRIVATE KEY-----\nMIIEpAIBAAKCAQEA0Z3VS5synthetic\n-----END RSA PRIVATE KEY-----",
                ok = true
            });
            var maskedJson = SecretMasker.Mask(jsonPem);
            Assert.DoesNotContain("MIIEpAIBAAKCAQEA0Z3VS5synthetic", maskedJson);
            var parsed = JObject.Parse(maskedJson);
            Assert.Equal("[REDACTED]", parsed.Value<string>("key"));
            Assert.True(parsed.Value<bool>("ok"));

            var truncated =
                "Error reading key:\n-----BEGIN RSA PRIVATE KEY-----\n" +
                "Proc-Type: 4,ENCRYPTED\n" +
                "MIIEpAIBAAKCAQEA0Z3VS5syntheticLine1\n" +
                "SecondSyntheticBase64Line+/==\n" +
                "Next normal diagnostic line";
            var maskedTruncated = SecretMasker.Mask(truncated);
            Assert.DoesNotContain("MIIEpAIBAAKCAQEA0Z3VS5syntheticLine1", maskedTruncated);
            Assert.DoesNotContain("SecondSyntheticBase64Line", maskedTruncated);
            Assert.Contains("Error reading key:\n[REDACTED]\nNext normal diagnostic line", maskedTruncated);
        }

        [Fact]
        public void Mask_returns_null_unchanged()
        {
            Assert.Null(SecretMasker.Mask(null));
        }
    }
}
