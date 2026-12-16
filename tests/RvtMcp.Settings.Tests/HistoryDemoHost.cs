using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Presentation.History;
using RvtMcp.Plugin.Views;

/// <summary>
/// Standalone preview and PNG snapshot host for the production HistoryWindow.
/// Synthetic data only; never touches Revit, user config, or disk logs.
/// </summary>
internal static class HistoryDemoHost
{
    internal static int RunDemo(string language)
    {
        InitializeLocalization(language);
        try
        {
            var runtime = new DemoHistoryRuntime();
            var dialogs = new DemoHistoryDialogs();
            var window = new HistoryWindow(runtime, dialogs)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            window.Title += " (preview)";
            // HistoryWindow hides on normal Close(); exit the preview app cleanly after OnClosing returns.
            window.IsVisibleChanged += (s, e) =>
            {
                if (!window.IsVisible)
                    window.Dispatcher.BeginInvoke(new Action(window.CloseForShutdown));
            };
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Run(window);
            return 0;
        }
        finally
        {
            L.ResetForTests();
        }
    }

    internal static int RunSnapshot(string directory, string language, Action<Window, string> savePng)
    {
        Directory.CreateDirectory(directory);
        InitializeLocalization(language);
        try
        {
            var runtime = new DemoHistoryRuntime();
            var window = new HistoryWindow(runtime, new DemoHistoryDialogs())
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            window.Show();
            try
            {
                Pump();
                var shell = (HistoryShellViewModel)window.DataContext;
                var samples = new (string File, Func<McpCallEntry, bool> Pick)[]
                {
                    ("01-normal-read.png", e => e.ToolName == "get_current_view_info"),
                    ("02-table-output.png", e => e.ToolName == "ai_element_filter"),
                    ("03-send-code-plain.png", e => e.ToolName == "send_code_to_revit" && !string.IsNullOrEmpty(e.CodeSnippet) && e.Script == null),
                    ("04-send-code-script.png", e => e.ToolName == "send_code_to_revit" && e.Script != null),
                    ("05-params-truncated.png", e => e.ParamsTruncated),
                    ("05b-batch-expandable.png", e => e.ToolName == "batch_execute" && !e.ParamsTruncated),
                    ("05c-baked-tool.png", e => e.ToolName == "run_baked_tool"),
                    ("05d-sql-preview.png", e => e.ToolName == "query_sqlite_preview"),
                    ("06-send-code-redacted-journal.png", e => e.ToolName == "send_code_to_revit" && string.IsNullOrEmpty(e.CodeSnippet) && (e.ParamsJson?.Contains("demo-journal-1") ?? false)),
                    ("07-send-code-redacted-none.png", e => e.ToolName == "send_code_to_revit" && string.IsNullOrEmpty(e.CodeSnippet) && (e.ParamsJson?.Contains("demo-missing") ?? false)),
                    ("08-failed-write.png", e => !e.Success),
                };
                foreach (var sample in samples)
                {
                    var match = runtime.Entries.FirstOrDefault(sample.Pick);
                    if (match == null) continue;
                    shell.Activities.SelectedEntry = match;
                    Pump();
                    savePng(window, Path.Combine(directory, sample.File));
                }
                var scriptSample = runtime.Entries.FirstOrDefault(e => e.ToolName == "send_code_to_revit" && e.Script != null);
                if (scriptSample != null)
                {
                    shell.Activities.SelectedEntry = scriptSample;
                    shell.Activities.ShowServerDescription = true;
                    Pump();
                    savePng(window, Path.Combine(directory, "04b-send-code-server-mode.png"));
                    shell.Activities.ShowServerDescription = false;
                }
                var batchSample = runtime.Entries.FirstOrDefault(e => e.ToolName == "batch_execute" && !e.ParamsTruncated);
                if (batchSample != null)
                {
                    var viewField = typeof(HistoryWindow).GetField("_activitiesView", BindingFlags.NonPublic | BindingFlags.Instance);
                    var actView = (ActivityHistoryView)viewField.GetValue(window);
                    actView.ToggleBatchExpanded(batchSample);
                    Pump();
                    var batchInfo = ActivityBatchInspector.Inspect(batchSample, runtime.Description, runtime.ServerDescription);
                    var firstChild = batchInfo?.Children.FirstOrDefault();
                    if (firstChild != null)
                    {
                        var gridField = typeof(ActivityHistoryView).GetField("_grid", BindingFlags.NonPublic | BindingFlags.Instance);
                        var grid = (DataGrid)gridField.GetValue(actView);
                        var matchChild = grid.Items.OfType<McpCallEntry>().FirstOrDefault(e => e.IsBatchChild && e.BatchParent == batchSample);
                        if (matchChild != null)
                        {
                            grid.SelectedItem = matchChild;
                            Pump();
                            savePng(window, Path.Combine(directory, "05e-batch-child-selected.png"));
                        }
                    }
                }
                shell.Activities.LoadPastCommand.Execute(null);
                var historical = runtime.Entries.FirstOrDefault(e => e.IsHistorical);
                if (historical != null)
                {
                    shell.Activities.SelectedEntry = historical;
                    Pump();
                    savePng(window, Path.Combine(directory, "09-historical.png"));
                }
                Console.WriteLine("Saved History preview snapshots to " + directory);
                return 0;
            }
            finally
            {
                window.CloseForShutdown();
            }
        }
        finally
        {
            L.ResetForTests();
        }
    }

    private static void InitializeLocalization(string language)
    {
        var locale = string.IsNullOrWhiteSpace(language) ? "en" : language.Trim();
        var assembly = typeof(HistoryDemoHost).Assembly;
        var english = EmbeddedCatalog.Load(assembly, "en");
        L.ForceSyncBuilds = true;
        L.Initialize(locale, locale, code => StringTable.Build(code, english,
            EmbeddedCatalog.Load(assembly, code), null), null);
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private sealed class DemoHistoryDialogs : IHistoryDialogs
    {
        public bool ConfirmNewSession() => MessageBox.Show(
            L.T("history.newSession.confirm"), L.T("history.newSession.title"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

        public bool ConfirmRerun(bool redacted) => MessageBox.Show(
            L.T(redacted ? "security.send_code.rerunConfirmRedacted" : "security.send_code.rerunConfirm"),
            L.T("security.send_code.rerunConfirmTitle"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private sealed class DemoHistoryRuntime : IHistoryRuntime
    {
        private readonly Dictionary<string, string> _descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["get_current_view_info"] = "Get current active view info",
            ["ai_element_filter"] = "Filter elements by category, parameter name, value, and comparison operator. Numeric values are in millimeters (auto-converted from Revit internal units).",
            ["send_code_to_revit"] = "Send C# code to Revit to compile and execute dynamically",
            ["create_wall"] = "Create a wall segment between start and end coordinates on a target level.",
            ["batch_execute"] = "Run multiple MCP commands in one Revit TransactionGroup (one undo step).",
            ["run_baked_tool"] = "Execute a baked tool by name",
            ["batch_tag_doors_by_level"] = "Baked tool: tag untagged doors on a target level with sequential marks.",
            ["set_element_parameter_values"] = "Set one or more parameter values on target elements.",
            ["query_sqlite_preview"] = "Preview fixture for SQL syntax highlighting (reserved for future SQL/SQLite tools).",
            ["query_elements"] = "Query placed elements by scope, category, and structured filters.",
            ["get_model_overview"] = "Summarize active document levels, categories, counts, views, and sheets.",
            ["get_element_details"] = "Read element metadata, geometry summary, and selected parameter values."
        };

        private readonly Dictionary<string, string> _serverDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["get_current_view_info"] = "Read the active view's viewName, viewType (FloorPlan/Section/3D/Sheet), level, scale, detailLevel and displayStyle. Call before creating elements to know the active level.",
            ["ai_element_filter"] = "Filter elements by category + parameter. Numeric values in mm (auto-converted). category uses human name ('Pipes', NOT 'OST_Pipes'). Operators: equals/contains/startswith/greaterthan/lessthan. select=true highlights results. limit caps the returned elements; with a parameter or viewSpecific filter every element of the category is still tested so totalFound is exact.",
            ["send_code_to_revit"] = "Full-trust C# on Revit's UI thread; prefer typed tools and confirm edits. Hidden by --read-only or --disable-send-code. Call revit_survey_change_impact before editing existing elements and read back the result. Use SafeFailuresPreprocessor for writes; see code for context. Use data, modules and compile_only. Inspect _task/_operation/_failure before retrying. Output over ~700 KiB auto-spills to a local file (36 h default); never rerun writes to recover it.",
            ["batch_execute"] = "Run up to 20 MCP commands atomically inside one Revit TransactionGroup (single undo on success); subcommands may also overwrite files or shared parameter data that Revit Undo cannot restore, so back up affected files first. send_code_to_revit and run_baked_tool must be called directly, outside a batch. On any failure the whole group rolls back unless continueOnError=true.",
            ["query_elements"] = "Query placed elements by scope, category, and structured parameter/metadata filters with deterministic paging and canonical units (mm, m2, m3, deg). Does not change view or selection.",
            ["get_model_overview"] = "Return project title, levels, element category counts, view counts, and sheet counts for the active Revit document."
        };

        private readonly Dictionary<string, string> _schemas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["get_current_view_info"] = "{\"type\":\"object\",\"properties\":{}}",
            ["get_model_overview"] = "{\"type\":\"object\",\"properties\":{}}",
            ["ai_element_filter"] = "{\"type\":\"object\",\"properties\":{\"category\":{\"type\":\"string\",\"description\":\"Revit category name (e.g. Doors, Walls, Pipes)\"},\"parameterName\":{\"type\":\"string\",\"description\":\"Parameter display name to filter by\"},\"parameterValue\":{\"type\":\"string\",\"description\":\"Target value (numeric lengths in mm)\"},\"operator\":{\"type\":\"string\",\"enum\":[\"equals\",\"contains\",\"startswith\",\"greaterthan\",\"lessthan\"],\"default\":\"equals\"},\"limit\":{\"type\":\"integer\",\"default\":100,\"minimum\":1,\"maximum\":1000},\"select\":{\"type\":\"boolean\",\"default\":false,\"description\":\"Highlight matching elements in Revit\"},\"viewSpecific\":{\"type\":\"boolean\",\"default\":false}},\"required\":[\"category\"]}",
            ["query_elements"] = "{\"type\":\"object\",\"properties\":{\"category\":{\"type\":\"string\",\"description\":\"Target Revit category\"},\"scope\":{\"type\":\"object\",\"description\":\"Document, active view, or selection scope\"},\"where\":{\"type\":\"array\",\"items\":{\"type\":\"object\"},\"description\":\"Structured filter predicates\"},\"fields\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"Columns to project in each row\"},\"limit\":{\"type\":\"integer\",\"default\":100,\"minimum\":1,\"maximum\":500},\"offset\":{\"type\":\"integer\",\"default\":0,\"minimum\":0}},\"required\":[\"category\"]}",
            ["create_wall"] = "{\"type\":\"object\",\"properties\":{\"startPoint\":{\"type\":\"array\",\"items\":{\"type\":\"number\"},\"description\":\"Start [x, y, z] in mm\"},\"endPoint\":{\"type\":\"array\",\"items\":{\"type\":\"number\"},\"description\":\"End [x, y, z] in mm\"},\"wallType\":{\"type\":\"string\",\"description\":\"Wall type name\"},\"levelName\":{\"type\":\"string\",\"description\":\"Base constraint level name\"},\"height\":{\"type\":\"number\",\"default\":3000,\"minimum\":100,\"description\":\"Unconnected height in mm\"},\"structural\":{\"type\":\"boolean\",\"default\":false}},\"required\":[\"startPoint\",\"endPoint\",\"levelName\"]}",
            ["batch_execute"] = "{\"type\":\"object\",\"properties\":{\"commands\":{\"type\":\"array\",\"items\":{\"type\":\"object\"},\"description\":\"Up to 20 subcommands executed in one TransactionGroup\"},\"continueOnError\":{\"type\":\"boolean\",\"default\":false}},\"required\":[\"commands\"]}",
            ["run_baked_tool"] = "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"params\":{\"type\":\"object\"},\"output\":{\"type\":\"string\",\"enum\":[\"inline\",\"file\"],\"default\":\"inline\"}},\"required\":[\"name\"]}",
            ["batch_tag_doors_by_level"] = "{\"type\":\"object\",\"properties\":{\"levelName\":{\"type\":\"string\",\"description\":\"Target level name\"},\"prefix\":{\"type\":\"string\",\"default\":\"D-\",\"description\":\"Mark prefix\"},\"includeCurtainDoors\":{\"type\":\"boolean\",\"default\":false},\"dryRun\":{\"type\":\"boolean\",\"default\":true}},\"required\":[\"levelName\"]}",
            ["set_element_parameter_values"] = "{\"type\":\"object\",\"properties\":{\"elementIds\":{\"type\":\"array\",\"items\":{\"type\":\"integer\"}},\"parameterName\":{\"type\":\"string\"},\"value\":{\"type\":\"string\"}},\"required\":[\"elementIds\",\"parameterName\",\"value\"]}",
            ["get_element_details"] = "{\"type\":\"object\",\"properties\":{\"elementIds\":{\"type\":\"array\",\"items\":{\"type\":\"integer\"},\"description\":\"Element IDs to inspect\"},\"includeGeometry\":{\"type\":\"boolean\",\"default\":false}},\"required\":[\"elementIds\"]}"
        };

        private int _nextIndex = 1;
        private bool _pastLoaded;
        private bool _disposed;

        public DemoHistoryRuntime()
        {
            SeedLiveEntries();
        }

        public ObservableCollection<McpCallEntry> Entries { get; } = new ObservableCollection<McpCallEntry>();
        public event EventHandler LanguageChanged;
        public int LanguageVersion => L.Version;

        public void Activate() { L.Changed += OnLocaleChanged; }
        public void Deactivate() { L.Changed -= OnLocaleChanged; }
        private void OnLocaleChanged(object sender, EventArgs e) => LanguageChanged?.Invoke(this, EventArgs.Empty);

        public void RefreshSummaries() { }
        public string Description(string toolName) =>
            toolName != null && _descriptions.TryGetValue(toolName, out var desc) ? desc : "";
        public string ServerDescription(string toolName) =>
            toolName != null && _serverDescriptions.TryGetValue(toolName, out var desc) ? desc : null;
        public string ParametersSchema(string toolName) =>
            toolName != null && _schemas.TryGetValue(toolName, out var schema) ? schema : null;

        public string FindCode(string hash) =>
            hash == "demo-journal-1"
                ? "// Recovered from journal (bake-redacted)\nvar count = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Doors).WhereElementIsNotElementType().GetElementCount();\nreturn new { doors = count, path = \"<REDACTED_PATH>\" };"
                : null;

        public void OpenLogs()
        {
            MessageBox.Show("Preview mode: Open logs does not open disk folders.", "History Preview", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        public void ClearSession()
        {
            Entries.Clear();
            _pastLoaded = false;
        }

        public int LoadPastSessions()
        {
            if (!_pastLoaded)
            {
                _pastLoaded = true;
                var pastBase = DateTime.Now.AddHours(-3);
                AddEntry(new McpCallEntry
                {
                    Timestamp = pastBase,
                    ToolName = "get_model_overview",
                    Success = true,
                    DurationMs = 145,
                    ParamsJson = "{}",
                    ResultJson = "{\"title\":\"Sample_Building.rvt\",\"levels\":6,\"views\":42,\"sheets\":18}",
                    IsHistorical = true,
                    SessionTag = "1215-1640"
                });
                AddEntry(new McpCallEntry
                {
                    Timestamp = pastBase.AddSeconds(18),
                    ToolName = "get_element_details",
                    Success = true,
                    DurationMs = 82,
                    ParamsJson = "{\"elementIds\":[104512,104518,104521]}",
                    ResultJson = "{\"count\":3,\"category\":\"Windows\",\"level\":\"Level 02\"}",
                    IsHistorical = true,
                    SessionTag = "1215-1640"
                });
                AddEntry(new McpCallEntry
                {
                    Timestamp = pastBase.AddMinutes(-14),
                    ToolName = "create_wall",
                    Success = false,
                    DurationMs = 310,
                    ParamsJson = "{\"startPoint\":[0,0,0],\"endPoint\":[5000,0,0],\"levelName\":\"Level 99\"}",
                    ErrorMessage = "Level 'Level 99' was not found in the active document.",
                    IsHistorical = true,
                    SessionTag = "1215-1510"
                });
            }
            return Entries.Count;
        }

        public async Task<HistoryRerunOutput> Rerun(HistoryRerunRequest request)
        {
            await Task.Delay(220);
            var rerunResult = new JObject
            {
                ["totalFound"] = 44,
                ["returned"] = 10,
                ["status"] = "rerun_preview_ok",
                ["tool"] = request.ToolName
            };
            var entry = new McpCallEntry
            {
                Timestamp = DateTime.Now,
                ToolName = request.ToolName,
                ToolDescription = Description(request.ToolName),
                Success = true,
                DurationMs = 218,
                ParamsJson = request.ParamsJson,
                ResultJson = rerunResult.ToString(Newtonsoft.Json.Formatting.None),
                RerunOfIndex = request.OriginalIndex
            };
            AddEntry(entry);
            return new HistoryRerunOutput
            {
                Entry = entry,
                OriginalIndex = request.OriginalIndex,
                OriginalResultJson = request.OriginalResultJson,
                CompletedAt = DateTime.Now
            };
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Deactivate();
        }

        private void AddEntry(McpCallEntry entry)
        {
            entry.Index = _nextIndex++;
            entry.CallId = "demo-" + entry.Index;
            if (string.IsNullOrEmpty(entry.ToolDescription))
                entry.ToolDescription = Description(entry.ToolName);
            Entries.Add(entry);
        }

        private void SeedLiveEntries()
        {
            var now = DateTime.Now;

            // Burst 1 (older, ~28 minutes ago — separated from Burst 2 by ~13 minutes)
            var b1 = now.AddMinutes(-28);
            AddEntry(new McpCallEntry
            {
                Timestamp = b1,
                ToolName = "get_model_overview",
                Success = true,
                DurationMs = 132,
                ParamsJson = "",
                ResultJson = "{\"documentTitle\":\"Sample_Tower_2027.rvt\",\"levels\":8,\"categories\":46,\"views\":64,\"sheets\":22}"
            });
            AddEntry(new McpCallEntry
            {
                Timestamp = b1.AddSeconds(14),
                ToolName = "query_elements",
                Success = true,
                DurationMs = 248,
                ParamsJson = "{\"category\":\"Windows\",\"scope\":{\"kind\":\"document\"},\"where\":[{\"field\":\"width\",\"op\":\"gte\",\"value\":1200},{\"field\":\"levelName\",\"op\":\"eq\",\"value\":\"Level 02\"}],\"fields\":[\"familyName\",\"typeName\",\"levelName\",\"width\",\"height\",\"mark\"],\"limit\":50}",
                ResultJson = "{\"totalMatched\":42,\"returned\":2,\"hasMore\":true,\"nextOffset\":2,\"rows\":[{\"elementId\":401201,\"familyName\":\"M_Fixed\",\"typeName\":\"1200 x 1500mm\",\"levelName\":\"Level 02\",\"width\":1200,\"height\":1500,\"mark\":\"W-201\"},{\"elementId\":401202,\"familyName\":\"M_Fixed\",\"typeName\":\"1500 x 1500mm\",\"levelName\":\"Level 02\",\"width\":1500,\"height\":1500,\"mark\":\"W-202\"}]}"
            });

            AddEntry(new McpCallEntry
            {
                Timestamp = b1.AddSeconds(26),
                ToolName = "run_baked_tool",
                Success = true,
                DurationMs = 412,
                ParamsJson = "{\"name\":\"batch_tag_doors_by_level\",\"params\":{\"levelName\":\"Level 01\",\"prefix\":\"D-L1-\",\"dryRun\":false}}",
                ResultJson = "{\"tool_name\":\"batch_tag_doors_by_level\",\"revit_version\":\"2027\",\"result\":{\"tagged\":18,\"skipped\":2}}"
            });
            AddEntry(new McpCallEntry
            {
                Timestamp = b1.AddSeconds(38),
                ToolName = "query_sqlite_preview",
                Success = true,
                DurationMs = 34,
                ParamsJson = "{\"sql\":\"SELECT e.element_id, e.category, p.param_value FROM elements e INNER JOIN parameters p ON p.element_id = e.element_id WHERE e.level_name = 'Level 02' AND p.param_name = 'Fire Rating' ORDER BY e.element_id LIMIT 50\",\"readonly\":true}",
                ResultJson = "{\"rowCount\":12,\"elapsedMs\":14}"
            });

            // Burst 2 (~14 minutes ago — separated from Burst 3 by ~10 minutes)
            var b2 = now.AddMinutes(-14);
            AddEntry(new McpCallEntry
            {
                Timestamp = b2.AddSeconds(-18),
                ToolName = "batch_execute",
                Success = false,
                DurationMs = 528,
                ParamsJson = "{\"commands\":[{\"command\":\"create_wall\",\"params\":{\"startPoint\":[0,0,0],\"endPoint\":[4500,0,0],\"levelName\":\"Level 01\",\"height\":3200}},{\"command\":\"set_element_parameter_values\",\"params\":{\"elementIds\":[401201,401202],\"parameterName\":\"Comments\",\"value\":\"Batch synced\"}},{\"command\":\"create_wall\",\"params\":{\"startPoint\":[0,0,0],\"endPoint\":[0,0,0],\"levelName\":\"Level 01\"}},{\"command\":\"get_current_view_info\",\"params\":{}}],\"continueOnError\":false}",
                ResultJson = "{\"results\":[{\"index\":0,\"ok\":true,\"data\":{\"elementId\":512001,\"lengthMm\":4500}},{\"index\":1,\"ok\":true,\"data\":{\"updated\":2}},{\"index\":2,\"ok\":false,\"error\":\"INVALID_GEOMETRY: Start point and end point must be at least 1 mm apart.\"}],\"rolledBack\":true}",
                ErrorMessage = "Batch rolled back after command #3 failed (continueOnError=false)."
            });
            AddEntry(new McpCallEntry
            {
                Timestamp = b2,
                ToolName = "batch_execute",
                Success = true,
                DurationMs = 1420,
                ParamsJson = "{\"commands\":[{\"command\":\"set_element_parameter_values\",\"params\":{\"elementIds\":[501001],\"parameterName\":\"Comments\",\"value\":\"Checked\"}}]}... (truncated)",
                ParamsTruncated = true,
                InputBytes = 74240,
                OutputBytes = 819200,
                OutputSpilled = true,
                ResultJson = "{\"output_mode\":\"file\",\"format\":\"ndjson\",\"path\":\"C:\\\\Users\\\\Demo\\\\AppData\\\\Local\\\\Bimwright\\\\rvt-mcp\\\\spill\\\\batch_execute-demo.ndjson\",\"original_response_byte_count\":819200,\"automatic\":true,\"executed\":20,\"succeeded\":20,\"rolledBack\":false}"
            });
            AddEntry(new McpCallEntry
            {
                Timestamp = b2.AddSeconds(22),
                ToolName = "send_code_to_revit",
                Success = true,
                DurationMs = 640,
                ParamsJson = "{\"code_hash\":\"demo-journal-1\"}",
                CodeSnippet = null,
                ResultJson = "{\"executed\":true,\"result\":{\"doors\":38}}"
            });
            AddEntry(new McpCallEntry
            {
                Timestamp = b2.AddSeconds(41),
                ToolName = "send_code_to_revit",
                Success = true,
                DurationMs = 590,
                ParamsJson = "{\"code_hash\":\"demo-missing\"}",
                CodeSnippet = null,
                ResultJson = "{\"executed\":true,\"result\":{\"rooms\":19}}"
            });

            // Burst 3 (most recent, ~2 minutes ago)
            var b3 = now.AddMinutes(-2);
            AddEntry(new McpCallEntry
            {
                Timestamp = b3,
                ToolName = "create_wall",
                Success = false,
                DurationMs = 184,
                ParamsJson = "{\"startPoint\":[0,0,0],\"endPoint\":[0,0,0],\"wallType\":\"Generic - 200mm\",\"levelName\":\"Level 01\"}",
                ErrorMessage = "INVALID_GEOMETRY: Start point and end point must be at least 1 mm apart.\nCheck coordinates (expected in millimeters)."
            });
            AddEntry(new McpCallEntry
            {
                Timestamp = b3.AddSeconds(12),
                ToolName = "send_code_to_revit",
                Success = true,
                DurationMs = 715,
                ParamsJson = "{\"data_hash\":\"abc123\",\"compile_only\":true}",
                CodeSnippet = "var tag = data?[\"tag\"]?.ToString() ?? \"none\";\nvar walls = new FilteredElementCollector(doc)\n    .OfClass(typeof(Wall))\n    .WhereElementIsNotElementType()\n    .GetElementCount();\nreturn new { tag, walls };",
                Script = new JObject { ["execution_kind"] = "script", ["compile_only"] = true },
                ResultJson = "{\"compiled\":true,\"compile_only\":true,\"executed\":false,\"diagnostics\":[]}"
            });
            var longCode = string.Join("\n", Enumerable.Range(1, 18).Select(i =>
                i == 1 ? "// Inspect active level walls (read-only sample)"
                : i == 18 ? "return new { totalFound = summary.Count, level = levelName };"
                : $"var step{i:D2} = \"Synthetic inspection step #{i:D2} for preview\";"));
            AddEntry(new McpCallEntry
            {
                Timestamp = b3.AddSeconds(28),
                ToolName = "send_code_to_revit",
                Success = true,
                DurationMs = 890,
                ParamsJson = "{}",
                CodeSnippet = longCode,
                ResultJson = "{\"executed\":true,\"totalFound\":42,\"level\":\"Level 01\"}"
            });

            var rows = new JArray();
            for (var i = 1; i <= 14; i++)
            {
                rows.Add(new JObject
                {
                    ["elementId"] = 310000 + i,
                    ["family"] = "M_Single-Flush",
                    ["type"] = i % 2 == 0 ? "0915 x 2134mm" : "0813 x 2134mm",
                    ["level"] = i <= 7 ? "Level 01" : "Level 02",
                    ["mark"] = $"D-{i:D3}"
                });
            }
            AddEntry(new McpCallEntry
            {
                Timestamp = b3.AddSeconds(45),
                ToolName = "ai_element_filter",
                Success = true,
                DurationMs = 312,
                ParamsJson = "{\"category\":\"Doors\",\"parameterName\":\"Fire Rating\",\"parameterValue\":\"60 min\",\"limit\":50}",
                ResultJson = new JObject
                {
                    ["totalFound"] = 42,
                    ["returned"] = 14,
                    ["rows"] = rows
                }.ToString(Newtonsoft.Json.Formatting.None)
            });
            AddEntry(new McpCallEntry
            {
                Timestamp = b3.AddSeconds(58),
                ToolName = "get_current_view_info",
                Success = true,
                DurationMs = 46,
                ParamsJson = "{}",
                ResultJson = "{\"viewId\":1420963,\"viewName\":\"L01 - Floor Plan\",\"viewType\":\"FloorPlan\",\"levelName\":\"Level 01\",\"scale\":100,\"detailLevel\":\"Medium\",\"displayStyle\":\"HLR\"}"
            });
        }
    }
}
