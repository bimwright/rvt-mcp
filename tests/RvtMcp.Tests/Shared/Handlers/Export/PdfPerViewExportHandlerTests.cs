using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// export_pdf and batch_export_sheets with separate PDFs: two sheets that share a name each get their own file
/// (sheet number - sheet name) instead of one overwriting the other, and a file Revit did not replace is
/// reported in failed with the reason, not counted as exported. Runs the unchanged PdfPerViewExport and
/// PdfFileNames against a seam whose Document.Export writes the file Revit would write.
/// </summary>
public class PdfPerViewExportHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam,
        new[]
        {
            "src/shared/Handlers/Export/PdfPerViewExport.cs",
            "src/shared/Handlers/Export/PdfFileNames.cs"
        }));

    [Fact]
    public void Sheets_that_share_a_name_get_one_PDF_each()
    {
        var result = Probe.Value("same_name");
        var files = result["files"]!.Values<string>().Select(Path.GetFileName).ToArray();
        Assert.Equal(new[] { "A101 - Plan.pdf", "A102 - Plan.pdf", "FloorPlan - Level 1.pdf" }, files);
        Assert.Empty(result["failed"]!);
        // Each file holds the view that was exported into it: nothing was overwritten.
        Assert.Equal(new[] { "1", "2", "3" }, result["contents"]!.Values<string>());
    }

    [Fact]
    public void A_file_Revit_did_not_replace_is_listed_in_failed_as_the_older_version()
    {
        var result = Probe.Value("not_replaced");
        Assert.Equal(new[] { "A102 - Plan.pdf" }, result["files"]!.Values<string>().Select(Path.GetFileName));
        var failed = Assert.Single(result["failed"]!);
        Assert.Equal(1, failed.Value<long>("view_id"));
        Assert.Contains("did not replace the existing file", failed.Value<string>("error"));
        Assert.Contains("older version", failed.Value<string>("error"));
        Assert.Equal("old", result["contents"]![0]!.Value<string>());
    }

    private const string Seam = """
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Autodesk.Revit.DB;

namespace Autodesk.Revit.DB
{
    public class ElementId
    {
        public long Value;
        public ElementId(long id) { Value = id; }
    }
    public enum ViewType { FloorPlan, DrawingSheet }
    public class Element { public ElementId Id; public string Name; }
    public class View : Element { public ViewType ViewType; }
    public class ViewSheet : View { public string SheetNumber; }
    public class PDFExportOptions { public bool Combine; public string FileName; }
    public class Document
    {
        public List<Element> Items = new List<Element>();
        public HashSet<long> NotWritten = new HashSet<long>();
        public Element GetElement(ElementId id) => Items.First(e => e.Id.Value == id.Value);
        public bool Export(string folder, IList<ElementId> ids, PDFExportOptions options)
        {
            if (ids.Count != 1 || !options.Combine) throw new InvalidOperationException("one view per call, by FileName");
            if (!NotWritten.Contains(ids[0].Value))
                File.WriteAllText(Path.Combine(folder, options.FileName + ".pdf"), ids[0].Value.ToString());
            return true;
        }
    }
}

namespace RvtMcp.Plugin
{
    public static class RevitCompat { public static long GetId(ElementId id) => id.Value; }
}

public static class Probe
{
    public static string Run(string scenario)
    {
        var folder = Path.Combine(Path.GetTempPath(), "pdf-per-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var doc = new Document();
            doc.Items.Add(new ViewSheet { Id = new ElementId(1), Name = "Plan", SheetNumber = "A101", ViewType = ViewType.DrawingSheet });
            doc.Items.Add(new ViewSheet { Id = new ElementId(2), Name = "Plan", SheetNumber = "A102", ViewType = ViewType.DrawingSheet });
            var ids = new List<ElementId> { new ElementId(1), new ElementId(2) };
            if (scenario == "same_name")
            {
                doc.Items.Add(new View { Id = new ElementId(3), Name = "Level 1", ViewType = ViewType.FloorPlan });
                ids.Add(new ElementId(3));
            }
            else
            {
                var old = Path.Combine(folder, "A101 - Plan.pdf");
                File.WriteAllText(old, "old");
                File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
                doc.NotWritten.Add(1);
            }

            var result = RvtMcp.Plugin.Handlers.PdfPerViewExport.Run(doc, folder, ids, null);
            var contents = result.Files.Concat(result.Failed.Select(f => (string)JObject.FromObject(f)["file"]))
                .OrderBy(p => p).Select(File.ReadAllText).ToArray();
            return new JObject
            {
                ["files"] = JArray.FromObject(result.Files),
                ["failed"] = JArray.FromObject(result.Failed),
                ["contents"] = JArray.FromObject(contents)
            }.ToString();
        }
        finally { Directory.Delete(folder, true); }
    }
}
""";
}
