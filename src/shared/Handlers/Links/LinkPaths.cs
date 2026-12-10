using System.IO;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    internal static class LinkPaths
    {
        /// <summary>
        /// The full path of a linked file. A relative link stores only its path from the host file
        /// ("Site.rvt"); live Revit 2027 (2026-12-10): the Snowdon samples link each other that way, so
        /// list_linked_models showed an empty absolute_path and link_revit_model missed an existing link.
        /// </summary>
        internal static string Absolute(ExternalFileReference reference)
        {
            string path;
            try { path = ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetAbsolutePath()); }
            catch { path = ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetPath()); }
            try { return Path.IsPathRooted(path) ? Path.GetFullPath(path) : path; }
            catch { return path; }
        }
    }
}
