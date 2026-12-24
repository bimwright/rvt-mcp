using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>One PDF per view or sheet under names from <see cref="PdfFileNames"/>, each checked on disk. Shared by export_pdf and batch_export_sheets.</summary>
    internal static class PdfPerViewExport
    {
        public sealed class Result
        {
            public List<string> Files = new List<string>();
            public List<object> Failed = new List<object>();
            public string FirstError;
        }

        public static Result Run(Document doc, string folder, IReadOnlyList<ElementId> viewIds, string baseName)
        {
            var items = viewIds.Select(id =>
            {
                var view = (View)doc.GetElement(id);
                return new PdfFileNames.Item
                {
                    Id = RevitCompat.GetId(id),
                    Prefix = view is ViewSheet sheet ? sheet.SheetNumber : view.ViewType.ToString(),
                    Name = view.Name
                };
            }).ToList();
            var names = PdfFileNames.Plan(items, baseName);

            var result = new Result();
            for (int i = 0; i < items.Count; i++)
            {
                var path = Path.Combine(folder, names[i] + ".pdf");
                string error = null;
                DateTime? before = null;
                try
                {
                    before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : (DateTime?)null;
                    // Combine is what makes Revit use FileName; with one view it gives that view's PDF.
                    var options = new PDFExportOptions { Combine = true, FileName = names[i] };
                    if (!doc.Export(folder, new List<ElementId> { viewIds[i] }, options)) error = "Revit did not export it.";
                    else if (!File.Exists(path)) error = "Revit reported success but the file is not there.";
                    else if (before.HasValue && File.GetLastWriteTimeUtc(path) == before.Value) error = "Revit did not replace the existing file.";
                }
                catch (Exception ex) { error = ex.Message; }

                if (error == null) { result.Files.Add(path); continue; }
                error += PdfFileNames.OlderFileNote(path, before);
                if (result.FirstError == null) result.FirstError = error;
                result.Failed.Add(new { view_id = items[i].Id, file = path, error });
            }
            return result;
        }
    }
}
