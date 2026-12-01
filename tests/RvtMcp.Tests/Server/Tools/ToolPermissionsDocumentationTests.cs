using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class ToolPermissionsDocumentationTests
    {
        [Fact]
        public void Safety_doc_permissions_allow_list_matches_read_only_annotations()
        {
            var safetyPath = Path.Combine(RepoRoot(), "docs", "safety.md");
            Assert.True(File.Exists(safetyPath), "docs/safety.md must exist with the generated read-only allowlist");
            var text = File.ReadAllText(safetyPath);
            Assert.Contains("Permissions and Auto Mode", text);
            Assert.Contains("`mcp__rvt-mcp__*`", text);
            var start = text.IndexOf("<!-- read-only-allowlist:start -->");
            var end = text.IndexOf("<!-- read-only-allowlist:end -->");
            Assert.True(start >= 0 && end > start);
            var block = text.Substring(start, end - start);
            var actual = Regex.Matches(block, "mcp__rvt-mcp__revit_([a-z0-9_]+)")
                .Select(match => match.Groups[1].Value).OrderBy(n => n).ToArray();
            Assert.Equal(actual.Length, actual.Distinct().Count());
            Assert.Equal(ToolReadPolicy.ReadOnlyCommands.OrderBy(n => n).ToArray(), actual);
            Assert.DoesNotContain("send_code_to_revit", actual);
        }

        [Theory]
        [InlineData("README.md")]
        [InlineData("README.vi.md")]
        [InlineData("README.ja.md")]
        [InlineData("README.zh-CN.md")]
        public void Every_readme_warns_against_wildcards_and_links_safety_doc(string file)
        {
            var text = File.ReadAllText(Path.Combine(RepoRoot(), file));
            Assert.Contains("`mcp__rvt-mcp__*`", text);
            Assert.Contains("docs/safety.md", text);
        }

        private static string RepoRoot([CallerFilePath] string source = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source), "..", "..", "..", ".."));
    }
}
