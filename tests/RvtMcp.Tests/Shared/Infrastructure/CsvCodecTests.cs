using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class CsvCodecTests
    {
        [Fact]
        public void ReadRows_PreservesMultiLineQuotedValues_PreventingRowInjection()
        {
            // Lead 9 payload: a Comments value containing CRLF + a fake CSV row for another element.
            var rows = new JArray
            {
                new JObject
                {
                    ["element_id"] = 1001,
                    ["Mark"] = "W-01",
                    ["Comments"] = "First line\r\n9999,HACKED,Injected row\nThird line\rFourth line"
                },
                new JObject
                {
                    ["element_id"] = 1002,
                    ["Mark"] = "W-02",
                    ["Comments"] = "He said \"hello, world\"!"
                }
            };

            var csv = CsvCodec.Write(rows, new[] { "element_id", "Mark", "Comments" });
            var parsed = CsvCodec.ReadRows(csv);

            Assert.Equal(2, parsed.Count);
            Assert.Equal("1001", parsed[0]!.Value<string>("element_id"));
            Assert.Equal("W-01", parsed[0]!.Value<string>("Mark"));
            Assert.Equal("First line\r\n9999,HACKED,Injected row\nThird line\rFourth line", parsed[0]!.Value<string>("Comments"));

            Assert.Equal("1002", parsed[1]!.Value<string>("element_id"));
            Assert.Equal("W-02", parsed[1]!.Value<string>("Mark"));
            Assert.Equal("He said \"hello, world\"!", parsed[1]!.Value<string>("Comments"));
        }

        [Fact]
        public void ReadRows_HandlesUtf8BomTrailingCommasQuotedEmptyCellsAndBlankLines()
        {
            var csv = "\uFEFFelement_id,Mark,Comments\r\n" +
                      "\r\n" +
                      "100,\"\",note\r\n" +
                      "101,M2,\r\n" +
                      "102,M3,";

            var parsed = CsvCodec.ReadRows(csv);

            Assert.Equal(3, parsed.Count);
            Assert.Equal("100", parsed[0]!.Value<string>("element_id"));
            Assert.Equal(string.Empty, parsed[0]!.Value<string>("Mark"));
            Assert.Equal("note", parsed[0]!.Value<string>("Comments"));

            Assert.Equal("101", parsed[1]!.Value<string>("element_id"));
            Assert.Equal("M2", parsed[1]!.Value<string>("Mark"));
            Assert.Equal(string.Empty, parsed[1]!.Value<string>("Comments"));

            Assert.Equal("102", parsed[2]!.Value<string>("element_id"));
            Assert.Equal("M3", parsed[2]!.Value<string>("Mark"));
            Assert.Equal(string.Empty, parsed[2]!.Value<string>("Comments"));
        }

        [Fact]
        public void ReadRows_SingleColumnExplicitQuotedEmptyCellIsNotDropped()
        {
            var csv = "Mark\r\n\"\"\r\nW-1\r\n";
            var parsed = CsvCodec.ReadRows(csv);

            Assert.Equal(2, parsed.Count);
            Assert.Equal(string.Empty, parsed[0]!.Value<string>("Mark"));
            Assert.Equal("W-1", parsed[1]!.Value<string>("Mark"));
        }

        [Fact]
        public void ReadRows_EmptyOrHeaderOnlyReturnsEmptyArray()
        {
            Assert.Empty(CsvCodec.ReadRows(string.Empty));
            Assert.Empty(CsvCodec.ReadRows("   \r\n\r\n"));
            Assert.Empty(CsvCodec.ReadRows("element_id,Mark\r\n"));
        }

        [Theory]
        [InlineData("element_id,Mark\r\n1,\"unterminated\r\n2,W2", "Unterminated quoted field")]
        [InlineData("element_id,Mark\r\n\"1\"extra,W1", "Unexpected character after closing quote")]
        [InlineData("element_id,Mark\r\n1\"2,W1", "Unexpected quote in unquoted CSV field")]
        [InlineData("element_id,Mark,mark\r\n1,A,B", "Duplicate CSV header")]
        [InlineData("element_id,,Mark\r\n1,A,B", "empty column name")]
        [InlineData("element_id,Mark\r\n1,A,extra", "exceeding header count")]
        [InlineData("element_id,Mark,Comments\r\n1,A", "fewer than header count")]
        [InlineData("element_id,Mark,Comments\r\n1,A,note\r\n2", "CSV row 2 has 1 column(s), fewer than header count 3")]
        public void ReadRows_RejectsMalformedCsv(string csv, string expectedError)
        {
            var ex = Assert.Throws<FormatException>(() => CsvCodec.ReadRows(csv));
            Assert.Contains(expectedError, ex.Message);
        }

        [Theory]
        [InlineData("=1+1", "'=1+1")]
        [InlineData("=CMD|' /C calc'!A0", "'=CMD|' /C calc'!A0")]
        [InlineData("@SUM(1+1)*cmd|' /C calc'!A0", "'@SUM(1+1)*cmd|' /C calc'!A0")]
        [InlineData("+CMD|' /C calc'!A0", "'+CMD|' /C calc'!A0")]
        [InlineData("-2+3+cmd|' /C calc'!A0", "'-2+3+cmd|' /C calc'!A0")]
        [InlineData("-1+1", "'-1+1")]
        [InlineData("+1+1", "'+1+1")]
        [InlineData("-A1", "'-A1")]
        [InlineData("+", "'+")]
        [InlineData("-", "'-")]
        [InlineData("  =1+1", "'  =1+1")]
        [InlineData("\t=1+1", "'\t=1+1")]
        [InlineData("\r\n=1+1", "'\r\n=1+1")]
        [InlineData("\t+CMD|'/C calc'!A0", "'\t+CMD|'/C calc'!A0")]
        [InlineData("\0=1+1", "'\0=1+1")]
        [InlineData("\uFEFF=1+1", "'\uFEFF=1+1")]
        [InlineData("\uFEFF-3500", "'\uFEFF-3500")]
        [InlineData("\t-3500", "'\t-3500")]
        [InlineData("-Infinity", "'-Infinity")]
        [InlineData("+Infinity", "'+Infinity")]
        [InlineData("-NaN", "'-NaN")]
        [InlineData("-1e309", "'-1e309")]
        public void NeutralizeFormula_PrefixesSpreadsheetFormulas(string input, string expected)
        {
            Assert.Equal(expected, CsvCodec.NeutralizeFormula(input));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("0")]
        [InlineData("-3500")]
        [InlineData("+3.6")]
        [InlineData("+3.600")]
        [InlineData("-0.05")]
        [InlineData("-1.5e3")]
        [InlineData("-1.5E-3")]
        [InlineData("  -3500  ")]
        [InlineData("W-01")]
        [InlineData("Wall 200mm + Finish")]
        [InlineData("Note = ok")]
        [InlineData("Line 1\n=not formula on line 2")]
        public void NeutralizeFormula_PreservesValidNumbersAndOrdinaryText(string input)
        {
            Assert.Equal(input, CsvCodec.NeutralizeFormula(input));
        }

        [Fact]
        public void Write_NeutralizesFormulasInBothHeadersAndDataWhilePreservingSignedNumbers()
        {
            var columns = new List<string> { "id", "Elevation", "Slope", "=BadHeader", "Comments" };
            var rows = new List<Dictionary<string, object>>
            {
                new Dictionary<string, object>
                {
                    ["id"] = 42L,
                    ["Elevation"] = -3500.5,
                    ["Slope"] = "+3.600",
                    ["=BadHeader"] = true,
                    ["Comments"] = "=CMD|' /C calc'!A0"
                }
            };

            var csv = CsvCodec.Write(columns, rows);
            var parsed = CsvCodec.ReadRows(csv);

            var row = Assert.Single(parsed);
            Assert.Equal("42", row.Value<string>("id"));
            Assert.Equal("-3500.5", row.Value<string>("Elevation"));
            Assert.Equal("+3.600", row.Value<string>("Slope"));
            Assert.Equal("true", row.Value<string>("'=BadHeader"));
            Assert.Equal("'=CMD|' /C calc'!A0", row.Value<string>("Comments"));
        }

        [Fact]
        public void Write_UsesInvariantCultureForNumericJValuesUnderCommaDecimalLocale()
        {
            var previousCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                var rows = new JArray
                {
                    new JObject
                    {
                        ["element_id"] = 10,
                        ["Height"] = 3000.25,
                        ["Offset"] = -12.5
                    }
                };

                var csv = CsvCodec.Write(rows, new[] { "element_id", "Height", "Offset" });
                Assert.Contains("10,3000.25,-12.5\r\n", csv);

                var parsed = CsvCodec.ReadRows(csv);
                Assert.Equal("3000.25", parsed[0]!.Value<string>("Height"));
                Assert.Equal("-12.5", parsed[0]!.Value<string>("Offset"));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previousCulture;
            }
        }

        [Fact]
        public void ReadRowsFromFile_RoundtripsMultiLineUtf8WithBom()
        {
            var tempPath = Path.Combine(Path.GetTempPath(), "rvtmcp-csv-test-" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                var rows = new JArray
                {
                    new JObject
                    {
                        ["element_id"] = 501,
                        ["Comments"] = "Tầng 1\r\n502,Injected"
                    }
                };
                var csv = CsvCodec.Write(rows, new[] { "element_id", "Comments" });
                // Simulate Excel "CSV UTF-8" saving with BOM.
                File.WriteAllText(tempPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                var readBack = CsvCodec.ReadRowsFromFile(tempPath);
                var row = Assert.Single(readBack);
                Assert.Equal("501", row.Value<string>("element_id"));
                Assert.Equal("Tầng 1\r\n502,Injected", row.Value<string>("Comments"));
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        [Fact]
        public void WorkflowRoundtripValidator_EnforcesCategoryAndRejectsElementTypesAndDuplicates()
        {
            const long wallsCategoryId = -2000011;
            const long doorsCategoryId = -2000023;

            // Matching instance in requested category passes.
            Assert.Null(WorkflowRoundtripValidator.ValidateTargetElement(
                rowIndex: 0,
                elementId: 1001,
                isElementType: false,
                elementCategoryId: wallsCategoryId,
                elementCategoryName: "Walls",
                expectedCategoryId: wallsCategoryId,
                expectedCategoryName: "Walls"));

            // Cross-category instance is rejected.
            var wrongCat = WorkflowRoundtripValidator.ValidateTargetElement(
                rowIndex: 1,
                elementId: 2001,
                isElementType: false,
                elementCategoryId: doorsCategoryId,
                elementCategoryName: "Doors",
                expectedCategoryId: wallsCategoryId,
                expectedCategoryName: "Walls");
            Assert.NotNull(wrongCat);
            Assert.Contains("Doors", wrongCat);
            Assert.Contains("Walls", wrongCat);

            // Null-category element is rejected.
            var nullCat = WorkflowRoundtripValidator.ValidateTargetElement(
                rowIndex: 2,
                elementId: 3001,
                isElementType: false,
                elementCategoryId: null,
                elementCategoryName: null,
                expectedCategoryId: wallsCategoryId,
                expectedCategoryName: "Walls");
            Assert.NotNull(nullCat);
            Assert.Contains("(none)", nullCat);

            // ElementType of the SAME category is rejected.
            var typeErr = WorkflowRoundtripValidator.ValidateTargetElement(
                rowIndex: 3,
                elementId: 4001,
                isElementType: true,
                elementCategoryId: wallsCategoryId,
                elementCategoryName: "Walls",
                expectedCategoryId: wallsCategoryId,
                expectedCategoryName: "Walls");
            Assert.NotNull(typeErr);
            Assert.Contains("ElementType", typeErr);

            // Duplicate canonical element ID across aliased keys (e.g. "1001" and "01001") is rejected.
            var seen = new HashSet<long>();
            Assert.Null(WorkflowRoundtripValidator.ValidateUniqueTargetElementId(0, 1001, "1001", seen));
            var dupErr = WorkflowRoundtripValidator.ValidateUniqueTargetElementId(1, 1001, "01001", seen);
            Assert.NotNull(dupErr);
            Assert.Contains("duplicate target element 1001", dupErr);
        }

        [Fact]
        public void WorkflowRoundtripValidator_ReconcilesNeutralizedCsvValuesHeadersAndValidatesKeys()
        {
            // Untouched BIM values neutralized on CSV export must be recognized as unchanged on CSV re-import.
            Assert.True(WorkflowRoundtripValidator.IsUnchangedValue("@200 c/c", "'@200 c/c", isCsvImport: true));
            Assert.True(WorkflowRoundtripValidator.IsUnchangedValue("-01 Basement", "'-01 Basement", isCsvImport: true));
            Assert.True(WorkflowRoundtripValidator.IsUnchangedValue("+/- 5mm", "'+/- 5mm", isCsvImport: true));
            Assert.True(WorkflowRoundtripValidator.IsUnchangedValue("=note", "'=note", isCsvImport: true));
            // Also unchanged if spreadsheet stripped the leading apostrophe.
            Assert.True(WorkflowRoundtripValidator.IsUnchangedValue("@200 c/c", "@200 c/c", isCsvImport: true));
            // Genuine edit must NOT be skipped.
            Assert.False(WorkflowRoundtripValidator.IsUnchangedValue("@200 c/c", "@150 c/c", isCsvImport: true));
            // JSON import does not neutralize formulas, so literal leading ' is treated as a real change.
            Assert.False(WorkflowRoundtripValidator.IsUnchangedValue("@200 c/c", "'@200 c/c", isCsvImport: false));

            // Neutralized CSV header lookup (+Offset exported as '+Offset) reconciles in both explicit and inferred modes.
            var csvRow = new JObject { ["'+Offset"] = "250", ["Mark"] = "W-01" };
            Assert.True(WorkflowRoundtripValidator.TryGetImportCellValue(csvRow, "+Offset", isCsvImport: true, out var cellToken));
            Assert.Equal("250", cellToken.Value<string>());
            Assert.False(WorkflowRoundtripValidator.TryGetImportCellValue(csvRow, "+Offset", isCsvImport: false, out _));

            Assert.Equal("+Offset", WorkflowRoundtripValidator.ResolveImportParameterName(
                "'+Offset",
                isCsvImport: true,
                name => name == "+Offset"));
            Assert.Equal("'+Offset", WorkflowRoundtripValidator.ResolveImportParameterName(
                "'+Offset",
                isCsvImport: true,
                name => name == "'+Offset"));

            // Non-scalar JSON keys are rejected instead of being stringified.
            Assert.NotNull(WorkflowRoundtripValidator.ValidateImportKeyToken(0, "element_id", new JObject { ["a"] = 1 }, out _));
            Assert.NotNull(WorkflowRoundtripValidator.ValidateImportKeyToken(0, "element_id", new JArray(1, 2), out _));
            Assert.NotNull(WorkflowRoundtripValidator.ValidateImportKeyToken(0, "element_id", new JValue(true), out _));
            Assert.Null(WorkflowRoundtripValidator.ValidateImportKeyToken(0, "element_id", new JValue(1001L), out var intKey));
            Assert.Equal("1001", intKey);
            Assert.Null(WorkflowRoundtripValidator.ValidateImportKeyToken(0, "unique_id", new JValue("  guid-1  "), out var strKey));
            Assert.Equal("guid-1", strKey);
        }

        [Fact]
        public void CsvCodec_HandlesEmptyColumnsNestedJsonNeutralizeOffCrOnlyBomQuotedHeaderAndSizeCap()
        {
            Assert.Equal(string.Empty, CsvCodec.Write(new JArray(), Array.Empty<string>()));
            Assert.Equal(string.Empty, CsvCodec.Write(Array.Empty<string>(), new List<Dictionary<string, object>>()));

            // Nested JObject compacts cleanly without embedded newlines; neutralizeFormulas: false preserves raw =.
            var nested = new JArray { new JObject { ["meta"] = new JObject { ["k"] = 1 }, ["expr"] = "=1+1" } };
            var rawCsv = CsvCodec.Write(nested, new[] { "meta", "expr" }, neutralizeFormulas: false);
            var rawParsed = CsvCodec.ReadRows(rawCsv);
            Assert.Equal("{\"k\":1}", rawParsed[0]!.Value<string>("meta"));
            Assert.Equal("=1+1", rawParsed[0]!.Value<string>("expr"));

            // CR-only line endings + BOM before quoted header.
            var crCsv = "\uFEFF\"element_id\",Mark\r10,W1\r20,W2\r";
            var crParsed = CsvCodec.ReadRows(crCsv);
            Assert.Equal(2, crParsed.Count);
            Assert.Equal("10", crParsed[0]!.Value<string>("element_id"));
            Assert.Equal("W2", crParsed[1]!.Value<string>("Mark"));

            // ReadRowsFromFile enforces maxFileBytes.
            var tempPath = Path.Combine(Path.GetTempPath(), "rvtmcp-csv-cap-" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                File.WriteAllText(tempPath, "element_id,Mark\r\n1,W1\r\n", new UTF8Encoding(false));
                var ex = Assert.Throws<InvalidOperationException>(() => CsvCodec.ReadRowsFromFile(tempPath, maxFileBytes: 8));
                Assert.Contains("maximum supported size", ex.Message);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
    }
}
