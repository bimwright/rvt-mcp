using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Builds human-readable toast copy from MCP call data (richer than session-log Summary).
    /// </summary>
    public static class ToastContentBuilder
    {
        private const string ReportToolName = "report_task_result";

        public static McpToastViewModel BuildCompleted(
            string toolName,
            string paramsJson,
            string resultJson,
            bool success,
            string errorMessage,
            long durationMs,
            string toolDescription)
        {
            if (string.IsNullOrEmpty(toolName))
                toolName = "unknown";

            var kind = ToolActivityClassifier.Classify(toolName);
            // Parse once and share it: this runs on Revit's UI thread and a result can be hundreds of KB.
            JObject result = null;
            try { if (!string.IsNullOrEmpty(resultJson)) result = JObject.Parse(resultJson); } catch { }
            var content = success
                ? BuildSuccessContent(toolName, paramsJson, result, kind)
                : BuildFailureContent(toolName, errorMessage, toolDescription);
            var scriptLabel = RvtMcp.Scripting.ScriptPresentation.Label(result?["_script"] as JObject, result?["_operation"] as JObject, key => L.T(key));

            var title = success && toolName == ReportToolName ? L.T("toast.report.title") : ToolNameFormatter.Format(toolName);

            return new McpToastViewModel
            {
                CommandName = toolName,
                Title = scriptLabel ?? title,
                CategoryLabel = content.CategoryLabel,
                Summary = content.Summary,
                Detail = content.Detail,
                ThumbnailPath = content.ThumbnailPath,
                Kind = kind,
                Success = success,
                DurationMs = durationMs
            };
        }

        private static ToastContent BuildSuccessContent(string toolName, string paramsJson, JObject result, ToolActivityKind kind)
        {
            JObject parms = null;
            try { if (!string.IsNullOrEmpty(paramsJson)) parms = JObject.Parse(paramsJson); } catch { }

            var category = CategoryFor(kind, toolName);

            try
            {
                switch (toolName)
                {
                    case "capture_view_image":
                        return BuildCaptureImageSuccess(category, result);
                    case "get_current_view_info":
                        return BuildCurrentViewSuccess(category, result);
                    case "list_rooms":
                        return BuildListRoomsSuccess(category, result, parms);
                    case "list_sheets":
                        return BuildListSheetsSuccess(category, result);
                    case "list_worksets":
                        return BuildListWorksetsSuccess(category, result);
                    case "ai_element_filter":
                        return BuildAiFilterSuccess(category, result);
                    case "get_selected_elements":
                        return BuildSelectedSuccess(category, result);
                    case "survey_change_impact":
                        return BuildSurveySuccess(category, result);
                    case "send_code_to_revit":
                        return BuildSendCodeSuccess(category, result);
                    case "save_sync":
                        return BuildSaveSyncSuccess(category, result, parms);
                    case ReportToolName:
                        return BuildReportSuccess(category, parms);
                    default:
                        return BuildGenericSuccess(category, toolName, result);
                }
            }
            catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException)
            {
                // Result fields are untyped tool/script JSON. A field of an unexpected
                // type must not keep the call out of the toast and History.
                return new ToastContent(category, L.T("toast.generic.completed"), ToolNameFormatter.Format(toolName));
            }
        }

        private static ToastContent BuildFailureContent(string toolName, string errorMessage, string toolDescription)
        {
            var category = L.T("toast.category.failed");
            var summary = Truncate(errorMessage ?? L.T("toast.failed.default"), 120);
            var detail = !string.IsNullOrWhiteSpace(toolDescription)
                ? Truncate(toolDescription, 100)
                : ToolNameFormatter.Format(toolName);
            return new ToastContent(category, summary, detail);
        }

        private static ToastContent BuildCaptureImageSuccess(string category, JObject result)
        {
            var savedPath = ReadString(result, "saved_path");
            var pixelSize = ReadInt(result, "pixel_size");
            var format = (ReadString(result, "image_format") ?? "png").ToUpperInvariant();
            var viewId = ReadLong(result, "view_id");

            var fileName = GetFileNameSafe(savedPath, L.T("toast.capture.imageFallback"));
            var summary = pixelSize.HasValue
                ? L.T("toast.capture.savedPx", ("fileName", fileName), ("pixelSize", pixelSize.Value), ("format", format))
                : L.T("toast.capture.saved", ("fileName", fileName));

            var thumb = IsSafeImagePath(savedPath) ? savedPath : null;
            var detailParts = new System.Collections.Generic.List<string>();
            if (viewId.HasValue)
                detailParts.Add(L.T("toast.capture.viewId", ("viewId", viewId.Value)));
            var detail = string.Join(" · ", detailParts);
            return new ToastContent(category, summary, detail, thumb);
        }

        private static ToastContent BuildCurrentViewSuccess(string category, JObject result)
        {
            var viewName = ReadString(result, "viewName") ?? ReadString(result, "view_name") ?? L.T("toast.currentView.active");
            var viewType = ReadString(result, "viewType") ?? ReadString(result, "view_type");
            var scale = ReadInt(result, "scale");
            var level = ReadString(result, "levelName") ?? ReadString(result, "level_name");

            var summary = viewType != null ? $"{viewName} · {viewType}" : viewName;
            var detailParts = new System.Collections.Generic.List<string>();
            if (scale.HasValue && scale.Value > 0)
                detailParts.Add(L.T("toast.currentView.scale", ("scale", scale.Value)));
            if (!string.IsNullOrWhiteSpace(level))
                detailParts.Add(level);
            return new ToastContent(category, summary, string.Join(" · ", detailParts));
        }

        private static ToastContent BuildListRoomsSuccess(string category, JObject result, JObject parms)
        {
            var total = ReadInt(result, "total");
            var returned = ReadInt(result, "returned");
            var counts = result?["counts"] as JObject;
            var placed = ReadInt(counts, "placed");
            var unplaced = ReadInt(counts, "unplaced");

            var count = total ?? returned;
            var summary = count.HasValue
                ? (count.Value == 0 ? L.T("toast.rooms.none") : L.T("toast.rooms.found", ("count", count.Value)))
                : L.T("toast.rooms.complete");

            var detail = DescribeRoomFilters(parms);
            if (placed.HasValue || unplaced.HasValue)
            {
                var stats = L.T("toast.rooms.placedStats", ("placed", placed ?? 0), ("unplaced", unplaced ?? 0));
                detail = string.IsNullOrEmpty(detail) ? stats : $"{detail} · {stats}";
            }

            return new ToastContent(category, summary, detail);
        }

        private static ToastContent BuildListSheetsSuccess(string category, JObject result)
        {
            var total = ReadInt(result, "total") ?? ReadInt(result, "returned");
            var summary = total.HasValue
                ? (total.Value == 0 ? L.T("toast.sheets.none") : L.T("toast.sheets.found", ("count", total.Value)))
                : L.T("toast.sheets.ready");

            string detail = null;
            var sheets = result?["sheets"] as JArray;
            if (sheets != null && sheets.Count > 0)
            {
                var first = sheets[0] as JObject;
                var num = ReadString(first, "sheet_number");
                var name = ReadString(first, "sheet_name");
                if (!string.IsNullOrWhiteSpace(num) || !string.IsNullOrWhiteSpace(name))
                    detail = L.T("toast.sheets.first", ("number", num), ("name", name)).Trim();
                if (sheets.Count > 1)
                    detail = (detail ?? L.T("toast.sheets.fallback")) + " " + L.T("toast.sheets.more", ("count", sheets.Count - 1));
            }

            return new ToastContent(category, summary, detail);
        }

        private static ToastContent BuildListWorksetsSuccess(string category, JObject result)
        {
            var isShared = ReadBool(result, "isWorkshared");
            if (isShared == false)
                return new ToastContent(category, L.T("toast.worksets.notWorkshared"), L.T("toast.worksets.none"));

            var count = ReadInt(result, "count");
            var active = ReadString(result, "activeWorksetName") ?? ReadString(result, "active_workset_name");
            var summary = count.HasValue
                ? L.T("toast.worksets.found", ("count", count.Value))
                : L.T("toast.worksets.complete");
            var detail = !string.IsNullOrWhiteSpace(active) ? L.T("toast.worksets.active", ("name", active)) : null;
            return new ToastContent(category, summary, detail);
        }

        private static ToastContent BuildAiFilterSuccess(string category, JObject result)
        {
            var count = ReadInt(result, "count");
            var categoryName = ReadString(result, "category");
            var summary = count.HasValue
                ? L.T("toast.filter.matched", ("count", count.Value), ("category", categoryName ?? L.T("toast.filter.elementsFallback")))
                : L.T("toast.filter.complete");
            return new ToastContent(category, summary, null);
        }

        private static ToastContent BuildSelectedSuccess(string category, JObject result)
        {
            var count = ReadInt(result, "count");
            var summary = count.HasValue
                ? L.T("toast.selected.count", ("count", count.Value))
                : L.T("toast.selected.done");
            return new ToastContent(category, summary, null);
        }

        private static ToastContent BuildSendCodeSuccess(string category, JObject result)
        {
            var value = result?["result"];
            var text = value is JObject obj ? L.T("toast.generic.fields", ("count", obj.Count))
                : value is JArray array ? L.T("toast.generic.items", ("count", array.Count))
                : value is JValue scalar && scalar.Type != JTokenType.Null ? scalar.Value<string>()
                : null;
            var summary = string.IsNullOrWhiteSpace(text) ? L.T("toast.sendCode.finished")
                : Truncate(FirstLine(ToastActivityEntry.Redact(text)), 100);
            return new ToastContent(category, summary, L.T("toast.sendCode.detail"));
        }

        private static ToastContent BuildReportSuccess(string category, JObject parms)
        {
            // The store keeps the masked summary, so the card masks it the same way.
            var summary = Truncate(SecretMasker.Mask(ReadString(parms, "summary") ?? string.Empty), 120);
            string detail;
            switch (ReadString(parms, "outcome"))
            {
                case "completed": detail = L.T("reports.outcome.completed"); break;
                case "failed": detail = L.T("reports.outcome.failed"); break;
                case "cancelled": detail = L.T("reports.outcome.cancelled"); break;
                default: detail = string.Empty; break;
            }
            return new ToastContent(category, summary, detail);
        }

        private static ToastContent BuildSaveSyncSuccess(string category, JObject result, JObject parms)
        {
            var action = ReadString(result, "action") ?? ReadString(parms, "action") ?? "save";
            var saved = ReadBool(result, "saved");
            var synced = ReadBool(result, "synced") == true;
            var reason = ReadString(result, "reason");

            if (saved == false || string.Equals(reason, "no_changes", StringComparison.OrdinalIgnoreCase))
                return new ToastContent(category, L.T("toast.saveSync.noChanges"), ToolNameFormatter.Format("save_sync"));
            if (synced || string.Equals(action, "sync", StringComparison.OrdinalIgnoreCase))
                return new ToastContent(category, L.T("toast.saveSync.synced"), ToolNameFormatter.Format("save_sync"));
            if (string.Equals(action, "save_as", StringComparison.OrdinalIgnoreCase))
            {
                var fileName = GetFileNameSafe(ReadString(result, "path"), null)
                    ?? GetFileNameSafe(ReadString(parms, "save_as_path"), null);
                var summary = !string.IsNullOrWhiteSpace(fileName)
                    ? L.T("toast.saveSync.savedAs", ("fileName", fileName))
                    : L.T("toast.saveSync.saved");
                return new ToastContent(category, summary, ToolNameFormatter.Format("save_sync"));
            }
            return new ToastContent(category, L.T("toast.saveSync.saved"), ToolNameFormatter.Format("save_sync"));
        }

        private static ToastContent BuildSurveySuccess(string category, JObject result)
        {
            var relations = result?["relations"] as JArray;
            // Missing/truncated fields are not proof that the supported checks completed.
            var complete = ReadBool(result, "complete") == true && relations?.Count == 10
                && relations.All(relation => relation is JObject obj && ReadString(obj, "coverage") == "complete");
            return new ToastContent(category, L.T(complete ? "toast.survey.complete" : "toast.survey.partial"),
                L.T("toast.survey.review"));
        }

        private static ToastContent BuildGenericSuccess(string category, string toolName, JObject result)
        {
            if (result == null)
                return new ToastContent(category, L.T("toast.generic.completed"), ToolNameFormatter.Format(toolName));

            var total = ReadInt(result, "total");
            var returned = ReadInt(result, "returned");
            var count = ReadInt(result, "count");
            var rowCount = ReadInt(result, "rowCount");
            var viewName = ReadString(result, "viewName") ?? ReadString(result, "view_name");
            var savedPath = ReadString(result, "saved_path") ?? ReadString(result, "path");

            if (total.HasValue || returned.HasValue)
            {
                var n = total ?? returned;
                return new ToastContent(category, L.T("toast.generic.results", ("count", n.Value)), ToolNameFormatter.Format(toolName));
            }
            if (count.HasValue)
                return new ToastContent(category, L.T("toast.generic.items", ("count", count.Value)), ToolNameFormatter.Format(toolName));
            if (rowCount.HasValue)
                return new ToastContent(category, L.T("toast.generic.rows", ("count", rowCount.Value)), ToolNameFormatter.Format(toolName));
            if (!string.IsNullOrWhiteSpace(viewName))
                return new ToastContent(category, viewName, ToolNameFormatter.Format(toolName));
            if (!string.IsNullOrWhiteSpace(savedPath))
            {
                var thumb = IsSafeImagePath(savedPath) ? savedPath : null;
                return new ToastContent(category, GetFileNameSafe(savedPath, L.T("toast.generic.fileFallback")), ToolNameFormatter.Format(toolName), thumb);
            }

            var message = ReadString(result, "message") ?? ReadString(result, "summary");
            if (!string.IsNullOrWhiteSpace(message))
                return new ToastContent(category, Truncate(message, 100), ToolNameFormatter.Format(toolName));

            return new ToastContent(category, L.T("toast.generic.completed"), ToolNameFormatter.Format(toolName));
        }

        private static string CategoryFor(ToolActivityKind kind, string toolName)
        {
            if (toolName == "send_code_to_revit" || toolName == "batch_execute" || toolName == "run_baked_tool")
                return L.T("toast.category.script");
            if (toolName != null && toolName.StartsWith("export_", StringComparison.OrdinalIgnoreCase))
                return L.T("toast.category.export");
            if (toolName == "capture_view_image")
                return L.T("toast.category.snapshot");

            if (kind == ToolActivityKind.Write)
                return L.T("toast.category.modified");
            return L.T("toast.category.query");
        }

        private static string DescribeRoomFilters(JObject parms)
        {
            if (parms == null)
                return L.T("toast.filters.allLevelsPhases");

            var level = ReadString(parms, "level_name");
            var phase = ReadString(parms, "phase_name");
            var status = ReadString(parms, "status");
            var parts = new System.Collections.Generic.List<string>();
            parts.Add(string.IsNullOrWhiteSpace(level) ? L.T("toast.filters.allLevels") : L.T("toast.filters.level", ("level", level)));
            parts.Add(string.IsNullOrWhiteSpace(phase) ? L.T("toast.filters.allPhases") : L.T("toast.filters.phase", ("phase", phase)));
            if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
                parts.Add(L.T("toast.filters.status", ("status", status)));
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// The capture folders the owner allowed (captureRoots). The add-in sets it when the toast starts, so this file
        /// does not load the configuration itself and stays usable without it (the toast harness).
        /// </summary>
        internal static Func<System.Collections.Generic.IReadOnlyList<string>> CaptureRootsProvider { get; set; }

        internal static bool IsSafeImagePath(string path, string tempDirectory = null, string capturesDirectory = null,
            System.Collections.Generic.IReadOnlyList<string> extraRoots = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                if (!File.Exists(path))
                    return false;

                var full = Path.GetFullPath(path);
                var ext = Path.GetExtension(full);
                if (ext == null)
                    return false;
                ext = ext.ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg")
                    return false;

                if (PathAllowlist.IsUnderTempOrCaptures(full, tempDirectory ?? PathAllowlist.TempDirectory,
                    capturesDirectory ?? PathAllowlist.CapturesDirectory))
                    return true;
                if (tempDirectory == null && PathAllowlist.IsUnderRoot(full, PathAllowlist.UserTempDirectory))
                    return true;

                // A capture written to a folder the owner allowed shows its thumbnail too.
                if (extraRoots == null && tempDirectory == null && capturesDirectory == null)
                    extraRoots = CaptureRootsProvider?.Invoke();
                if (extraRoots != null)
                    foreach (var root in extraRoots)
                        if (PathAllowlist.IsUnderRoot(full, root)) return true;
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static string ReadString(JObject obj, string key)
            => obj?[key] is JValue v && v.Type == JTokenType.String ? (string)v.Value : null;

        private static int? ReadInt(JObject obj, string key)
        {
            if (obj?[key] is JValue v && v.Type == JTokenType.Integer)
            {
                try { return Convert.ToInt32(v.Value, System.Globalization.CultureInfo.InvariantCulture); }
                catch (OverflowException) { return null; }
            }
            return null;
        }

        private static long? ReadLong(JObject obj, string key)
        {
            if (obj?[key] is JValue v && v.Type == JTokenType.Integer)
            {
                try { return Convert.ToInt64(v.Value, System.Globalization.CultureInfo.InvariantCulture); }
                catch (OverflowException) { return null; }
            }
            return null;
        }

        private static bool? ReadBool(JObject obj, string key)
            => obj?[key] is JValue v && v.Type == JTokenType.Boolean ? (bool?)v.Value : null;

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;
            var idx = text.IndexOf('\n');
            return idx < 0 ? text : text.Substring(0, idx);
        }

        private static string Truncate(string text, int max) => ToastActivityEntry.Compact(text, max);

        private readonly struct ToastContent
        {
            public string CategoryLabel { get; }
            public string Summary { get; }
            public string Detail { get; }
            public string ThumbnailPath { get; }

            public ToastContent(string categoryLabel, string summary, string detail, string thumbnailPath = null)
            {
                CategoryLabel = categoryLabel ?? string.Empty;
                Summary = summary ?? string.Empty;
                Detail = detail ?? string.Empty;
                ThumbnailPath = thumbnailPath;
            }
        }

        private static string GetFileNameSafe(string path, string fallback)
        {
            if (string.IsNullOrEmpty(path))
                return fallback;
            if (path.Contains("<") || path.Contains(">") || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return fallback;
            try
            {
                return Path.GetFileName(path);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
