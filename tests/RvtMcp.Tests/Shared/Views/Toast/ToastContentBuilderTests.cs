using System;
using System.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Views.Toast;
using Xunit;

namespace RvtMcp.Tests
{
    [Collection("L10n")]
    public class ToastContentBuilderTests : IDisposable
    {
        private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rvt-toast-test-" + Guid.NewGuid().ToString("N"));
        public ToastContentBuilderTests()
        {
            L.ResetForTests();
            var en = EmbeddedCatalog.Load(typeof(ToastContentBuilderTests).Assembly, "en");
            L.InitializeForTests(StringTable.Build("en", en, null, null));
        }

        public void Dispose()
        {
            L.ResetForTests();
            if (System.IO.Directory.Exists(_root)) System.IO.Directory.Delete(_root, true);
        }

        [Fact]
        public void BuildCompleted_get_current_view_info_includes_view_name()
        {
            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "get_current_view_info",
                paramsJson: null,
                resultJson: "{\"viewName\":\"Level 1\",\"viewType\":\"FloorPlan\",\"scale\":100,\"levelName\":\"Level 1\"}",
                success: true,
                errorMessage: null,
                durationMs: 12,
                toolDescription: null
            );

            Assert.Equal("MCP · Query", vm.CategoryLabel);
            Assert.Contains("Level 1", vm.Summary);
            Assert.Contains("FloorPlan", vm.Summary);
            Assert.Contains("Scale 1:100", vm.Detail);
        }

        [Fact]
        public void BuildCompleted_list_rooms_reports_counts()
        {
            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "list_rooms",
                paramsJson: "{\"level_name\":\"L1\"}",
                resultJson: "{\"total\":3,\"returned\":3,\"counts\":{\"placed\":2,\"unplaced\":1}}",
                success: true,
                errorMessage: null,
                durationMs: 40,
                toolDescription: null
            );

            Assert.Equal("Rooms found: 3", vm.Summary);
            Assert.Contains("Level: L1", vm.Detail);
            Assert.Contains("Placed 2", vm.Detail);
        }

        [Fact]
        public void BuildCompleted_capture_view_image_sets_thumbnail_path()
        {
            var capturesDir = System.IO.Path.Combine(_root, "captures");
            System.IO.Directory.CreateDirectory(capturesDir);
            var path = System.IO.Path.Combine(capturesDir, "toast-test-thumb.png");
            System.IO.File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });

            try
            {
                var vm = ToastContentBuilder.BuildCompleted(
                    toolName: "capture_view_image",
                    paramsJson: null,
                    resultJson: $"{{\"saved_path\":\"{path.Replace("\\", "\\\\")}\",\"pixel_size\":800,\"image_format\":\"png\",\"view_id\":19}}",
                    success: true,
                    errorMessage: null,
                    durationMs: 200,
                    toolDescription: null
                );

                Assert.Equal("MCP · Snapshot", vm.CategoryLabel);
                Assert.Contains("toast-test-thumb.png", vm.Summary);
                Assert.Contains("800px PNG", vm.Summary);
                Assert.DoesNotContain("Click to open", vm.Detail);
                Assert.Equal(path, vm.ThumbnailPath);
            }
            finally
            {
                if (System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void BuildCompleted_failure_uses_error_message()
        {
            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "capture_view_image",
                paramsJson: null,
                resultJson: null,
                success: false,
                errorMessage: "output_path is required.",
                durationMs: 0,
                toolDescription: "Export a view to a raster image."
            );

            Assert.Equal("MCP · Failed", vm.CategoryLabel);
            Assert.Contains("output_path", vm.Summary);
            Assert.Contains("raster image", vm.Detail);
            Assert.False(vm.Success);
        }

        [Fact]
        public void BuildCompleted_handles_local_path_placeholder_without_throwing()
        {
            // Verify that redacted <local_path> placeholder does not throw on invalid characters.
            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "capture_view_image",
                paramsJson: null,
                resultJson: "{\"saved_path\":\"<local_path>\",\"pixel_size\":800}",
                success: true,
                errorMessage: null,
                durationMs: 150,
                toolDescription: null
            );

            Assert.Equal("MCP · Snapshot", vm.CategoryLabel);
            Assert.Contains("image", vm.Summary); // Fallback filename "image"
            Assert.Null(vm.ThumbnailPath); // Invalid path is not safe, so null
        }

        [Fact]
        public void BuildCompleted_export_pdf_handles_local_path_placeholder_without_throwing()
        {
            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "export_pdf",
                paramsJson: null,
                resultJson: "{\"saved_path\":\"<local_path>\"}",
                success: true,
                errorMessage: null,
                durationMs: 500,
                toolDescription: null
            );

            Assert.Equal("MCP · Export", vm.CategoryLabel);
            Assert.Equal("file", vm.Summary);
            Assert.Null(vm.ThumbnailPath);
        }

        [Fact]
        public void BuildCompleted_null_result_uses_generic_success_copy()
        {
            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "list_levels",
                paramsJson: null,
                resultJson: null,
                success: true,
                errorMessage: null,
                durationMs: 8,
                toolDescription: null
            );

            Assert.Equal("MCP · Query", vm.CategoryLabel);
            Assert.Equal("Completed successfully", vm.Summary);
            Assert.Equal("List Levels", vm.Detail);
        }

        [Theory]
        [InlineData(@"C:\Windows\System32\cmd.exe")]
        [InlineData(null)]
        [InlineData("<local_path>")]
        public void IsSafeImagePath_rejects_unsafe_paths(string path)
        {
            Assert.False(ToastContentBuilder.IsSafeImagePath(path));
        }

        [Fact]
        public void IsSafeImagePath_rejects_sibling_of_captures_directory()
        {
            var siblingDir = System.IO.Path.Combine(_root, "capturesEvil");
            System.IO.Directory.CreateDirectory(siblingDir);
            var path = System.IO.Path.Combine(siblingDir, "evil.png");
            System.IO.File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });

            try
            {
                Assert.False(ToastContentBuilder.IsSafeImagePath(path, System.IO.Path.Combine(_root, "temp"), System.IO.Path.Combine(_root, "captures")));
            }
            finally
            {
                if (System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
                try { System.IO.Directory.Delete(siblingDir); } catch { }
            }
        }

        [Fact]
        public void IsSafeImagePath_accepts_an_image_under_an_extra_capture_root_only()
        {
            var allowed = System.IO.Path.Combine(_root, "allowed");
            System.IO.Directory.CreateDirectory(allowed);
            var path = System.IO.Path.Combine(allowed, "view.png");
            System.IO.File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            var temp = System.IO.Path.Combine(_root, "temp");
            var captures = System.IO.Path.Combine(_root, "captures");

            try
            {
                Assert.True(ToastContentBuilder.IsSafeImagePath(path, temp, captures, new[] { allowed }));
                Assert.False(ToastContentBuilder.IsSafeImagePath(path, temp, captures));
                Assert.False(ToastContentBuilder.IsSafeImagePath(path, temp, captures, new[] { allowed + "Evil" }));
            }
            finally
            {
                try { System.IO.Directory.Delete(allowed, true); } catch { }
            }
        }

        [Fact]
        public void BuildCompleted_send_code_shows_result_line()
        {
            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "send_code_to_revit",
                paramsJson: null,
                resultJson: "{\"result\":\"Hello from script\\nsecond line\"}",
                success: true,
                errorMessage: null,
                durationMs: 10,
                toolDescription: null
            );

            Assert.Equal("MCP · Script", vm.CategoryLabel);
            Assert.Equal("Hello from script", vm.Summary);
        }

        [Theory]
        [InlineData("{\"result\":{\"marker\":\"probe\"}}", "Fields: 1")]
        [InlineData("{\"result\":{\"items\":[1,null,true]}}", "Fields: 1")]
        [InlineData("{\"result\":[1,2]}", "Items: 2")]
        [InlineData("{\"result\":[{\"name\":\"Cột\"},null]}", "Items: 2")]
        [InlineData("{\"result\":{}}", "Fields: 0")]
        [InlineData("{\"result\":[]}", "Items: 0")]
        [InlineData("{\"result\":42}", "42")]
        [InlineData("{\"result\":true}", "True")]
        [InlineData("{\"result\":null}", "Script finished")]
        [InlineData("{}", "Script finished")]
        [InlineData("{\"result\":\"\"}", "Script finished")]
        public void BuildCompleted_send_code_accepts_json_result_shapes(string resultJson, string expectedSummary)
        {
            var vm = ToastContentBuilder.BuildCompleted(
                "send_code_to_revit", null, resultJson, true, null, 10, null);

            Assert.True(vm.Success);
            Assert.Equal("MCP · Script", vm.CategoryLabel);
            Assert.Equal(expectedSummary, vm.Summary);
            Assert.Equal("Custom C# executed in Revit", vm.Detail);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BuildCompleted_send_code_bounds_structured_result_preview(bool array)
        {
            var value = new string('界', 200);
            var json = array ? "[\"" + value + "\"]" : "{\"text\":\"" + value + "\"}";
            var vm = ToastContentBuilder.BuildCompleted(
                "send_code_to_revit", null, "{\"result\":" + json + "}", true, null, 10, null);

            Assert.True(vm.Success);
            Assert.InRange(vm.Summary.Length, 1, 100);
            Assert.Equal(array ? "Items: 1" : "Fields: 1", vm.Summary);
            Assert.DoesNotContain("界", vm.Summary);
            Assert.DoesNotContain("\n", vm.Summary);
            Assert.DoesNotContain("\r", vm.Summary);
        }

        [Theory]
        [InlineData("{\"complete\":false}")]
        [InlineData("{\"complete\":true}")]
        [InlineData("{}")]
        public void Survey_missing_or_incomplete_coverage_is_explicit_without_claiming_call_failure(string result)
        {
            var vm = ToastContentBuilder.BuildCompleted("survey_change_impact", null, result, true, null, 100, null);
            Assert.True(vm.Success);
            Assert.Equal("Survey: coverage incomplete", vm.Summary);
            Assert.Contains("blind spots", vm.Detail);
        }

        [Fact]
        public void Survey_complete_supported_checks_still_requires_review()
        {
            var relations = new Newtonsoft.Json.Linq.JArray();
            for (var i = 0; i < 10; i++) relations.Add(new Newtonsoft.Json.Linq.JObject { ["coverage"] = "complete" });
            var result = new Newtonsoft.Json.Linq.JObject { ["complete"] = true, ["relations"] = relations };
            var vm = ToastContentBuilder.BuildCompleted("survey_change_impact", null, result.ToString(), true, null, 100, null);
            Assert.Equal("Survey: supported checks complete", vm.Summary);
            Assert.Contains("before changes", vm.Detail);
            relations[4]["coverage"] = "partial";
            vm = ToastContentBuilder.BuildCompleted("survey_change_impact", null, result.ToString(), true, null, 100, null);
            Assert.Equal("Survey: coverage incomplete", vm.Summary);
        }

        [Fact]
        public void Display_redacts_before_truncation_and_does_not_reinterpret_script_values_as_outcomes()
        {
            var error = "password=\"" + new string('x', 160) + " private\"; C:\\private\\project.rvt";
            var vm = ToastContentBuilder.BuildCompleted("query", null, null, false, error, 100, null);
            Assert.DoesNotContain("private", vm.Summary);
            Assert.Contains("<redacted>", vm.Summary);
            Assert.False(vm.Success);
            vm = ToastContentBuilder.BuildCompleted("send_code_to_revit", null, "{\"result\":{\"ok\":false}}", true, null, 100, null);
            Assert.True(vm.Success); // arbitrary returned data is not an execution envelope
            Assert.Equal("Fields: 1", vm.Summary);
        }

        [Fact]
        public void BuildCompleted_uses_active_string_table_but_keeps_data_verbatim()
        {
            var table = StringTable.Build("tt", new System.Collections.Generic.Dictionary<string, string>
            {
                ["toast.category.query"] = "TRUY VẤN",
                ["toast.rooms.found"] = "Tìm thấy phòng: {count:n}",
                ["toast.filters.level"] = "Tầng: {level}",
                ["toast.filters.allPhases"] = "Mọi pha",
            }, null, null);
            L.InitializeForTests(table);

            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "list_rooms",
                paramsJson: "{\"level_name\":\"L1\"}",
                resultJson: "{\"total\":3,\"returned\":3}",
                success: true,
                errorMessage: null,
                durationMs: 40,
                toolDescription: null
            );

            Assert.Equal("TRUY VẤN", vm.CategoryLabel);
            Assert.Equal("Tìm thấy phòng: 3", vm.Summary);
            Assert.Equal("Tầng: L1 · Mọi pha", vm.Detail);
        }

        [Fact]
        public void BuildCompleted_failure_keeps_error_message_verbatim_under_localization()
        {
            var table = StringTable.Build("tt", new System.Collections.Generic.Dictionary<string, string>
            {
                ["toast.category.failed"] = "THẤT BẠI",
                ["toast.failed.default"] = "Lỗi không rõ",
            }, null, null);
            L.InitializeForTests(table);

            var vm = ToastContentBuilder.BuildCompleted(
                toolName: "capture_view_image",
                paramsJson: null,
                resultJson: null,
                success: false,
                errorMessage: "output_path is required.",
                durationMs: 0,
                toolDescription: "Export a view to a raster image."
            );

            Assert.Equal("THẤT BẠI", vm.CategoryLabel);
            Assert.Equal("output_path is required.", vm.Summary);
            Assert.Contains("raster image", vm.Detail);
        }

        [Theory]
        [InlineData("completed", "Completed")]
        [InlineData("failed", "Failed")]
        [InlineData("cancelled", "Cancelled")]
        [InlineData("archived", "")]
        public void Report_task_result_card_shows_the_report_summary_and_outcome(string outcome, string label)
        {
            var vm = ToastContentBuilder.BuildCompleted("report_task_result",
                "{\"task_id\":\"job-1\",\"outcome\":\"" + outcome + "\",\"summary\":\"Moved 6 valves to level 2\",\"body\":\"# Body\"}",
                "{\"report_id\":\"0123456789abcdef0123456789abcdef\",\"replaced\":false}", true, null, 25, null);

            Assert.Equal("Agent sent a report", vm.Title);
            Assert.Equal("Moved 6 valves to level 2", vm.Summary);
            Assert.Equal(label, vm.Detail);
            Assert.True(vm.Success);
        }

        [Fact]
        public void Report_task_result_summary_is_masked_and_truncated()
        {
            var vm = ToastContentBuilder.BuildCompleted("report_task_result",
                "{\"outcome\":\"completed\",\"summary\":\"Used key sk-abcdefghijklmnopqrstuvwxyz for the export\"}", "{}", true, null, 5, null);
            Assert.DoesNotContain("sk-abcdefghij", vm.Summary);
            Assert.Contains("[REDACTED]", vm.Summary);

            var longSummary = new string('a', 150);
            vm = ToastContentBuilder.BuildCompleted("report_task_result",
                "{\"outcome\":\"completed\",\"summary\":\"" + longSummary + "\"}", "{}", true, null, 5, null);
            Assert.Equal(120, vm.Summary.Length);
            Assert.EndsWith("…", vm.Summary);
        }

        [Fact]
        public void Failed_report_task_result_keeps_the_generic_failure_card()
        {
            var vm = ToastContentBuilder.BuildCompleted("report_task_result",
                "{\"outcome\":\"completed\",\"summary\":\"Moved 6 valves\"}", null, false, "The add-in does not support agent reports.", 3, null);

            Assert.Equal(ToolNameFormatter.Format("report_task_result"), vm.Title);
            Assert.Equal("MCP · Failed", vm.CategoryLabel);
            Assert.Equal("The add-in does not support agent reports.", vm.Summary);
            Assert.Equal(ToolNameFormatter.Format("report_task_result"), vm.Detail);
            Assert.False(vm.Success);
        }

        [Theory]
        [InlineData("workflow_model_audit", "{\"summary\":{\"high\":2,\"medium\":5}}")]
        [InlineData("get_model_warnings_summary", "{\"summary\":{\"total\":14,\"groups\":[]}}")]
        [InlineData("list_levels", "{\"total\":{\"model\":3},\"count\":[\"a\"]}")]
        [InlineData("list_levels", "{\"message\":{\"nested\":true},\"summary\":[\"x\"]}")]
        [InlineData("list_levels", "{\"total\":999999999999999}")]
        public void BuildCompleted_unexpected_json_field_types_do_not_throw(string toolName, string resultJson)
        {
            var vm = ToastContentBuilder.BuildCompleted(toolName, null, resultJson, true, null, 15, null);

            Assert.True(vm.Success);
            Assert.Equal("Completed successfully", vm.Summary);
        }

        [Fact]
        public void BuildCompleted_parses_a_large_result_only_once()
        {
            // The card is built on Revit's UI thread. Allocation stands in for time: it does not depend on the machine's load.
            var json = "{\"count\":4000,\"category\":\"Walls\",\"elements\":[" + string.Join(",", Enumerable.Range(0, 4000)
                .Select(i => "{\"id\":" + i + ",\"name\":\"Wall " + i + "\"}")) + "]}";
            long Allocated(Action action)
            {
                action(); // first call: JIT and static setup
                var before = GC.GetAllocatedBytesForCurrentThread();
                action();
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }

            McpToastViewModel vm = null;
            var oneParse = Allocated(() => Newtonsoft.Json.Linq.JObject.Parse(json));
            var card = Allocated(() => vm = ToastContentBuilder.BuildCompleted("ai_element_filter", "{}", json, true, null, 5, null));

            Assert.Equal("Matched 4,000 Walls", vm.Summary);
            Assert.True(card < oneParse * 1.5, $"The card allocated {card} bytes; one parse of the result allocates {oneParse}.");
        }

        [Fact]
        public void BuildCompleted_non_string_message_still_reads_valid_string_summary()
        {
            var vm = ToastContentBuilder.BuildCompleted(
                "list_levels", null, "{\"message\":{\"code\":1},\"summary\":\"Checked 12 levels\"}", true, null, 10, null);

            Assert.True(vm.Success);
            Assert.Equal("Checked 12 levels", vm.Summary);
        }

        [Fact]
        public void BuildCompleted_save_sync_formats_sync_save_save_as_and_no_changes()
        {
            var synced = ToastContentBuilder.BuildCompleted(
                "save_sync", "{\"action\":\"sync\"}", "{\"action\":\"sync\",\"synced\":true}", true, null, 120, null);
            Assert.True(synced.Success);
            Assert.Equal("Synced with central", synced.Summary);

            var saved = ToastContentBuilder.BuildCompleted(
                "save_sync", "{\"action\":\"save\"}", "{\"action\":\"save\",\"saved\":true}", true, null, 45, null);
            Assert.Equal("Saved local copy", saved.Summary);

            var noChanges = ToastContentBuilder.BuildCompleted(
                "save_sync", "{\"action\":\"save\"}", "{\"action\":\"save\",\"saved\":false,\"reason\":\"no_changes\"}", true, null, 10, null);
            Assert.Equal("No unsaved changes", noChanges.Summary);

            var saveAs = ToastContentBuilder.BuildCompleted(
                "save_sync", "{\"action\":\"save_as\",\"save_as_path\":\"C:\\\\Projects\\\\OptionB.rvt\"}",
                "{\"action\":\"save_as\",\"saved\":true,\"path\":\"<local_path>\"}", true, null, 80, null);
            Assert.Equal("Saved as OptionB.rvt", saveAs.Summary);
        }
    }
}
