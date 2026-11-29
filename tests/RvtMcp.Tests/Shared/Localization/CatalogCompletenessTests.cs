using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtMcp.Plugin.Localization;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>Strict catalog checks: every shipped strings.&lt;locale&gt;.json
    /// embedded in this assembly has exactly the English key set, non-empty
    /// values, and identical placeholder tokens (name + :n flag).</summary>
    public class CatalogCompletenessTests
    {
        private static readonly string[] ExpectedLocales =
            LocaleResolver.SupportedLocales.Where(c => c != "en" && c != "auto").ToArray();

        private static IReadOnlyDictionary<string, string> En() =>
            EmbeddedCatalog.Load(typeof(CatalogCompletenessTests).Assembly, "en");

        [Fact]
        public void Every_supported_locale_has_an_embedded_catalog()
        {
            foreach (var code in LocaleResolver.SupportedLocales)
            {
                if (code == "auto") continue;
                var catalog = EmbeddedCatalog.Load(typeof(CatalogCompletenessTests).Assembly, code);
                Assert.True(catalog != null, $"missing embedded catalog for {code}");
                Assert.True(catalog.Count > 0, $"empty embedded catalog for {code}");
            }
        }

        [Fact]
        public void Catalogs_have_exactly_the_english_key_set()
        {
            var en = En();
            foreach (var code in ExpectedLocales)
            {
                var cat = EmbeddedCatalog.Load(typeof(CatalogCompletenessTests).Assembly, code);
                Assert.True(cat != null, $"missing catalog {code}");
                var missing = en.Keys.Where(k => !cat.ContainsKey(k)).OrderBy(k => k).ToList();
                var extra = cat.Keys.Where(k => !en.ContainsKey(k)).OrderBy(k => k).ToList();
                Assert.True(missing.Count == 0, $"{code} missing keys: {string.Join(", ", missing)}");
                Assert.True(extra.Count == 0, $"{code} extra keys: {string.Join(", ", extra)}");
            }
        }

        [Fact]
        public void Catalog_values_are_non_empty_and_preserve_placeholders()
        {
            var en = En();
            foreach (var code in ExpectedLocales)
            {
                var cat = EmbeddedCatalog.Load(typeof(CatalogCompletenessTests).Assembly, code);
                foreach (var kv in en)
                {
                    if (!cat.TryGetValue(kv.Key, out var value))
                        continue; // covered by the key-set test
                    Assert.False(string.IsNullOrWhiteSpace(value), $"{code}:{kv.Key} is empty");
                    var enTokens = StringTable.ExtractTokens(kv.Value);
                    var tokens = StringTable.ExtractTokens(value);
                    Assert.True(enTokens.SetEquals(tokens),
                        $"{code}:{kv.Key} placeholders {string.Join(",", tokens)} != en {string.Join(",", enTokens)}");
                }
            }
        }

        [Fact]
        public void Catalog_meta_locale_matches_filename()
        {
            var asm = typeof(CatalogCompletenessTests).Assembly;
            foreach (var code in LocaleResolver.SupportedLocales)
            {
                if (code == "auto") continue;
                using (var stream = asm.GetManifestResourceStream(EmbeddedCatalog.ResourceName(code)))
                {
                    Assert.True(stream != null, $"missing resource for {code}");
                    var root = Newtonsoft.Json.Linq.JObject.Parse(new StreamReader(stream).ReadToEnd());
                    Assert.Equal(code, (string)root["_meta"]?["locale"]);
                }
            }
        }

        [Fact]
        public void History_paging_buttons_and_hints_stay_consistent_in_every_catalog()
        {
            // A back-navigation hint must name the exact localized button the user can click;
            // an English "Previous elements" inside a translated sentence points at no real button.
            foreach (var code in ExpectedLocales.Concat(new[] { "en" }))
            {
                var cat = EmbeddedCatalog.Load(typeof(CatalogCompletenessTests).Assembly, code);
                Assert.Contains(cat["reports.history.previousCall"], cat["reports.history.pageEmpty"]);
                Assert.Contains(cat["reports.history.previousElements"], cat["reports.history.elementsPageEmpty"]);
                Assert.Contains(cat["reports.history.refresh"], cat["reports.history.elementsUnavailable"]);
                // The round-4 merged-line regression put both keys on one physical line; keep them separate.
                var file = Path.Combine(CatalogRoot(), "strings." + code + ".json");
                var lines = File.ReadLines(file).Where(l => l.Contains("\"reports.history."));
                Assert.All(lines, l => Assert.Equal(1, l.Split(new[] { "\": \"" }, System.StringSplitOptions.None).Length - 1));
            }
        }

        private static string CatalogRoot([System.Runtime.CompilerServices.CallerFilePath] string testFile = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "..", "..", "src", "shared", "Localization", "Catalog"));

        [Fact]
        public void Inline_status_tokens_stay_short_in_every_catalog()
        {
            // These keys render inline between separators in the call trace; a full sentence there mixes
            // languages and breaks the row layout (the exact regression the review caught on callFailed).
            var inlineTokens = new[] { "reports.history.callFailed", "reports.history.callSucceeded", "reports.history.callUnknown" };
            foreach (var code in ExpectedLocales.Concat(new[] { "en" }))
            {
                var cat = EmbeddedCatalog.Load(typeof(CatalogCompletenessTests).Assembly, code);
                foreach (var key in inlineTokens)
                {
                    var value = cat[key];
                    Assert.True(value.Length <= 60, $"{code}:{key} is too long for an inline token: {value}");
                    Assert.True(!value.Contains(';') && !value.EndsWith('.'), $"{code}:{key} must be a status word, not a sentence: {value}");
                }
            }
        }

        [Fact]
        public void Security_keys_exist_and_stay_recognizable_in_every_catalog()
        {
            var en = En();
            var securityKeys = en.Keys.Where(k => k.StartsWith("security.", System.StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(securityKeys);
            foreach (var code in ExpectedLocales)
            {
                var cat = EmbeddedCatalog.Load(typeof(CatalogCompletenessTests).Assembly, code);
                foreach (var key in securityKeys)
                {
                    Assert.True(cat.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value),
                        $"{code}:{key} missing or empty");
                    // send_code stays an ASCII identifier; redacted params carry code_hash.
                    if (key == "security.send_code.redacted_summary")
                    {
                        Assert.Contains("code_hash", value);
                        Assert.Contains("code_length", value);
                    }
                }
            }
        }
    }
}
