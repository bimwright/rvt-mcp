using System;
using System.IO;

namespace RvtMcp.Plugin.Handlers
{
    // API-free: export_image file naming, shared with unit tests.
    public static class ExportFileName
    {
        /// <summary>
        /// Revit names an exported image "&lt;name&gt; - &lt;view type&gt; - &lt;view name&gt;.png" (live Revit 2027,
        /// 2026-12-10). Moves it to the requested path, replacing a file there as the tool documents; on failure
        /// keeps Revit's file and explains why in <paramref name="warning"/>.
        /// </summary>
        public static string MoveToRequested(string produced, string requested, out string warning)
        {
            warning = null;
            var target = Path.GetFullPath(requested);
            if (string.Equals(Path.GetFullPath(produced), target, StringComparison.OrdinalIgnoreCase))
                return target;
            try
            {
                if (File.Exists(target))
                    File.Delete(target);
                File.Move(produced, target);
                return target;
            }
            catch (Exception ex)
            {
                warning = "Revit wrote the image as '" + Path.GetFileName(produced) +
                    "'; it could not be renamed to the requested file name: " + ex.Message;
                return produced;
            }
        }
    }
}
