using System;
using System.IO;
using System.Linq;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    public class PdfFileNamesTests
    {
        private static PdfFileNames.Item Item(long id, string prefix, string name)
            => new PdfFileNames.Item { Id = id, Prefix = prefix, Name = name };

        [Fact]
        public void Sheets_that_share_a_name_keep_their_own_file()
        {
            var names = PdfFileNames.Plan(new[] { Item(1, "A302", "Building Sections"), Item(2, "A303", "Building Sections") }, null);
            Assert.Equal(new[] { "A302 - Building Sections", "A303 - Building Sections" }, names);
        }

        [Fact]
        public void Names_that_only_differ_in_characters_Windows_refuses_or_in_case_get_the_id()
        {
            var names = PdfFileNames.Plan(new[] { Item(1, "A/1", "Plan"), Item(2, "A:1", "PLAN"), Item(3, "A-2", "Plan") }, null);
            Assert.Equal(new[] { "A-1 - Plan (1)", "A-1 - PLAN (2)", "A-2 - Plan" }, names);
            Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void An_id_suffix_never_lands_on_a_name_already_taken()
        {
            var names = PdfFileNames.Plan(new[] { Item(1, null, "Plan (2)"), Item(2, null, "Plan"), Item(3, null, "Plan") }, null);
            Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal("Plan (2)", names[0]);
        }

        [Theory]
        [InlineData("r24-A101")]
        [InlineData("r24-A101.pdf")]
        [InlineData(" r24-A101.PDF ")]
        public void A_single_view_takes_the_given_name(string given)
            => Assert.Equal(new[] { "r24-A101" }, PdfFileNames.Plan(new[] { Item(7, "A101", "Test Plan") }, given));

        [Fact]
        public void With_several_views_the_given_name_goes_in_front()
            => Assert.Equal(new[] { "set - A1 - One", "set - A2 - Two" },
                PdfFileNames.Plan(new[] { Item(1, "A1", "One"), Item(2, "A2", "Two") }, "set"));

        [Fact]
        public void Long_and_dotted_names_stay_valid_and_different()
        {
            var lengthy = new string('x', 300);
            var names = PdfFileNames.Plan(new[] { Item(1, "A1", lengthy + "a"), Item(2, "A1", lengthy + "b"), Item(3, "A3", "Plan. . ") }, null);
            Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(names, n => Assert.True(n.Length <= PdfFileNames.MaxLength + 30));
            Assert.Equal("A3 - Plan", names[2]);
        }

        [Fact]
        public void A_failed_export_says_when_the_older_file_is_still_there_and_why()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvtmcp-" + Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                Assert.Equal("", PdfFileNames.OlderFileNote(path, null));
                Assert.Equal("", PdfFileNames.OlderFileNote(path, DateTime.UtcNow));

                File.WriteAllText(path, "old");
                var before = File.GetLastWriteTimeUtc(path);
                Assert.Equal("", PdfFileNames.OlderFileNote(path, before.AddMinutes(-1)));
                Assert.EndsWith("is the older version, not this export.", PdfFileNames.OlderFileNote(path, before));

                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.Contains("open in another program", PdfFileNames.OlderFileNote(path, before));

                File.SetAttributes(path, FileAttributes.ReadOnly);
                Assert.Contains("read-only", PdfFileNames.OlderFileNote(path, before));
                Assert.Equal("old", File.ReadAllText(path));
            }
            finally
            {
                if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); }
            }
        }

        [Fact]
        public void An_item_with_no_usable_name_falls_back_to_its_id()
            => Assert.Equal(new[] { "42" }, PdfFileNames.Plan(new[] { Item(42, null, " ") }, null));
    }
}
