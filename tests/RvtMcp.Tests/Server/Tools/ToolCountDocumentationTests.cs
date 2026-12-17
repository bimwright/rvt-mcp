using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    public class ToolCountDocumentationTests
    {
        [Fact]
        public void Current_documentation_matches_golden_tool_counts()
        {
            var root = GetRepoRoot();
            var goldenRoot = Path.Combine(root, "tests", "RvtMcp.Tests", "Golden");
            var standard = ReadToolCount(Path.Combine(goldenRoot, "tools-list.json"));
            var adaptive = ReadToolCount(Path.Combine(goldenRoot, "tools-list-adaptive-bake.json"));
            // docs/tools.md lists every tool in code, including the experimental, off-by-default revit_preview_changes.
            var everyTool = ReadToolCount(Path.Combine(goldenRoot, "tools-list-preview-changes.json"));

            foreach (var readmeName in new[] { "README.md", "README.vi.md", "README.zh-CN.md", "README.ja.md" })
            {
                var readme = File.ReadAllText(Path.Combine(root, readmeName));
                Assert.Contains("MCP-" + standard + "%20tools", readme);
                Assert.Contains("**" + standard + "**", readme);
                Assert.Contains("**" + adaptive + "**", readme);
                Assert.Contains("docs/tools.md", readme);
            }

            var toolsDoc = File.ReadAllText(Path.Combine(root, "docs", "tools.md"));
            Assert.Contains("| `--toolsets all` | **" + standard + "**", toolsDoc);
            Assert.Contains("| `all` + adaptive bake | **" + adaptive + "**", toolsDoc);
            var documentedToolRows = Regex.Matches(toolsDoc, @"^\| `revit_[a-z0-9_]+` \| (Yes|No) \|", RegexOptions.Multiline).Count;
            Assert.Equal(everyTool, documentedToolRows);

            var changelog = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));
            Assert.Contains("`--toolsets all` **" + standard + "**, adaptive bake **" + adaptive + "**", changelog);
        }

        private static int ReadToolCount(string path)
        {
            return JObject.Parse(File.ReadAllText(path)).Value<int>("tool_count");
        }

        private static string GetRepoRoot([CallerFilePath] string testFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "..", ".."));
        }
    }
}
