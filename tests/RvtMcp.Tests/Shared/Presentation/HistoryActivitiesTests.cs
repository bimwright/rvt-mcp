using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Presentation;
using RvtMcp.Plugin.Presentation.History;
using RvtMcp.Server;
using RvtMcp.ToolCatalog;
using Xunit;
using ToolCatalogDto = RvtMcp.ToolCatalog.ToolCatalog;

namespace RvtMcp.Tests
{
    public sealed class HistoryActivitiesTests : IDisposable
    {
        public HistoryActivitiesTests()
        {
            var assembly = typeof(HistoryActivitiesTests).Assembly;
            var english = EmbeddedCatalog.Load(assembly, "en");
            L.ForceSyncBuilds = true;
            L.Initialize("English", "en", code => StringTable.Build(code, english,
                EmbeddedCatalog.Load(assembly, code), null), null);
        }

        public void Dispose()
        {
            L.ResetForTests();
        }

        [Fact]
        public void Commands_header_formats_total_and_filtered_counts()
        {
            Assert.Equal("Commands (0)", ActivityHistoryGrouping.FormatCommandsHeader(0, 0));
            Assert.Equal("Commands (12)", ActivityHistoryGrouping.FormatCommandsHeader(12, 12));
            Assert.Equal("Commands (4 / 12)", ActivityHistoryGrouping.FormatCommandsHeader(4, 12));
        }

        [Fact]
        public void Burst_grouping_splits_on_five_minute_gap_and_session_boundaries()
        {
            var baseTime = new DateTime(2026, 12, 16, 10, 0, 0);
            var a1 = new McpCallEntry { Index = 1, Timestamp = baseTime, ToolName = "get_model_overview" };
            var a2 = new McpCallEntry { Index = 2, Timestamp = baseTime.AddMinutes(4).AddSeconds(59), ToolName = "ai_element_filter" };
            // Exactly 5 minutes after a2 -> starts a new burst.
            var b1 = new McpCallEntry { Index = 3, Timestamp = a2.Timestamp.AddMinutes(5), ToolName = "get_current_view_info" };
            var b2 = new McpCallEntry { Index = 4, Timestamp = b1.Timestamp.AddSeconds(30), ToolName = "create_level" };
            // Historical entry close in time -> still split because IsHistorical differs.
            var h1 = new McpCallEntry { Index = 5, Timestamp = a1.Timestamp.AddSeconds(-10), ToolName = "get_model_overview", IsHistorical = true, SessionTag = "1215-1640" };
            // Historical entry from a different session -> split even within 5 minutes.
            var h2 = new McpCallEntry { Index = 6, Timestamp = h1.Timestamp.AddSeconds(-30), ToolName = "get_model_overview", IsHistorical = true, SessionTag = "1215-1510" };

            var map = ActivityHistoryGrouping.AssignGroups(new[] { a1, a2, b1, b2, h1, h2 });

            Assert.Equal(map[b1].GroupId, map[b2].GroupId);
            Assert.Equal(2, map[b1].Count);
            Assert.NotEqual(map[b1].GroupId, map[a2].GroupId);
            Assert.Equal(map[a1].GroupId, map[a2].GroupId);
            Assert.Equal(2, map[a1].Count);
            Assert.NotEqual(map[a1].GroupId, map[h1].GroupId);
            Assert.NotEqual(map[h1].GroupId, map[h2].GroupId);
            Assert.Contains("session 1215-1640", map[h1].HeaderLabel);
            Assert.Contains("1 command", map[h1].HeaderLabel);
            Assert.Contains("2 commands", map[b1].HeaderLabel);
        }

        [Fact]
        public void Run_summary_includes_status_kind_duration_tokens_sizes_and_flags()
        {
            var entry = new McpCallEntry
            {
                Index = 7,
                ToolName = "batch_execute",
                Success = true,
                DurationMs = 1420,
                Timestamp = new DateTime(2026, 12, 16, 10, 42, 15),
                ParamsJson = "{}",
                ResultJson = "{\"path\":\"spill.ndjson\"}",
                ParamsTruncated = true,
                InputBytes = 74240,
                OutputBytes = 819200,
                OutputSpilled = true,
                RerunOfIndex = 3,
                Script = new JObject { ["execution_kind"] = "script", ["compile_only"] = true },
                Operation = new JObject { ["outcome"] = "completed", ["operationId"] = "op-123" }
            };

            var summary = ActivityRunSummary.Build(entry);
            var byLabel = summary.Fields.ToDictionary(f => f.Label, f => f);

            Assert.DoesNotContain("Time", byLabel.Keys);
            Assert.Contains("OK", byLabel["Status"].Value);
            Assert.Equal("Write", byLabel["Kind"].Value);
            Assert.Equal("1.42 s (1,420 ms)", byLabel["Duration"].Value);
            Assert.Contains("~19K in", byLabel["Est. tokens"].Value);
            Assert.Contains("inline", byLabel["Est. tokens"].Value);
            Assert.Contains("~205K spilled", byLabel["Est. tokens"].Value);
            Assert.Equal(UiTone.Review, byLabel["Est. tokens"].Tone);
            Assert.Equal("72.5 KB (truncated)", byLabel["Input size"].Value);
            Assert.Equal(UiTone.Review, byLabel["Input size"].Tone);
            Assert.Equal("800.0 KB (spilled to file)", byLabel["Output size"].Value);
            Assert.Equal(UiTone.Review, byLabel["Output size"].Tone);
            Assert.Equal("script · compile_only", byLabel["Mode"].Value);
            Assert.Equal("completed · op-123", byLabel["Operation"].Value);
            Assert.Contains("#3", byLabel["Origin"].Value);
            Assert.Contains("Duration: 1.42 s (1,420 ms)", summary.CopyText);
        }

        [Fact]
        public void Run_summary_falls_back_to_utf8_byte_count_and_estimates_tokens()
        {
            var entry = new McpCallEntry
            {
                ToolName = "get_current_view_info",
                Success = false,
                DurationMs = 46,
                Timestamp = new DateTime(2026, 12, 16, 10, 0, 5),
                ParamsJson = "{\"k\":\"v\"}",
                ErrorMessage = "Failed!"
            };

            var summary = ActivityRunSummary.Build(entry);
            var byLabel = summary.Fields.ToDictionary(f => f.Label, f => f);

            Assert.Equal(UiTone.Error, byLabel["Status"].Tone);
            Assert.Equal("Read", byLabel["Kind"].Value);
            Assert.Equal("46 ms", byLabel["Duration"].Value);
            Assert.Equal("~3 in / ~2 out", byLabel["Est. tokens"].Value);
            Assert.Equal("~5 tok", summary.TokensCompact);
            Assert.Equal("9 B", byLabel["Input size"].Value);
            Assert.Equal("7 B", byLabel["Output size"].Value);
        }

        [Fact]
        public void Tool_catalog_preserves_optional_full_description_and_rejects_oversized()
        {
            var config = new RvtMcpConfig
            {
                Toolsets = new List<string> { "query", "meta" },
                EnableToolbaker = false
            };
            var catalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config);
            var filter = Assert.Single(catalog.Tools, t => t.McpName == "revit_ai_element_filter");
            Assert.False(string.IsNullOrWhiteSpace(filter.FullDescriptionEn));
            Assert.True(filter.FullDescriptionEn.Length > filter.ShortDescriptionEn.Length);

            var json = JsonConvert.SerializeObject(catalog, Formatting.None,
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Include });
            var parsed = ToolCatalogCodec.ParseAndValidate(json);
            Assert.True(parsed.IsValid, parsed.Error);
            var roundTripped = Assert.Single(parsed.Catalog.Tools, t => t.McpName == "revit_ai_element_filter");
            Assert.Equal(filter.FullDescriptionEn, roundTripped.FullDescriptionEn);

            // Backward compatibility: payload without full_description_en remains valid.
            var legacy = new JObject
            {
                ["schema_version"] = ToolCatalogDto.SupportedSchemaVersion,
                ["server_version"] = "2.6.0",
                ["catalogued_built_in_count"] = 1,
                ["tools"] = new JArray
                {
                    new JObject
                    {
                        ["mcp_name"] = "revit_test",
                        ["toolset"] = "query",
                        ["short_description_en"] = "Short summary.",
                        ["timeout"] = new JObject
                        {
                            ["policy_kind"] = "fixed",
                            ["default_seconds"] = 60,
                            ["transport_grace_seconds"] = 5
                        }
                    }
                }
            };
            var legacyParsed = ToolCatalogCodec.ParseAndValidate(legacy);
            Assert.True(legacyParsed.IsValid, legacyParsed.Error);
            Assert.Null(legacyParsed.Catalog.Tools[0].FullDescriptionEn);

            // Oversized full_description_en (> 4096 scalars) is rejected.
            ((JObject)legacy["tools"][0])["full_description_en"] = new string('x', 4097);
            var invalid = ToolCatalogCodec.ParseAndValidate(legacy);
            Assert.False(invalid.IsValid);
        }

        [Fact]
        public void Input_inspector_detects_zero_parameter_tools_as_no_input_needed()
        {
            var emptyObj = ActivityInputInspector.Inspect("{\"type\":\"object\",\"properties\":{}}", "{}");
            Assert.True(emptyObj.HasSchema);
            Assert.True(emptyObj.TakesNoInput);
            Assert.Empty(emptyObj.Parameters);

            var bareSchema = ActivityInputInspector.Inspect("{}", "");
            Assert.True(bareSchema.HasSchema);
            Assert.True(bareSchema.TakesNoInput);
            Assert.Empty(bareSchema.Parameters);
        }

        [Fact]
        public void Input_inspector_combines_schema_types_defaults_required_and_agent_values()
        {
            const string schema = @"{
                ""type"": ""object"",
                ""properties"": {
                    ""category"": { ""type"": ""string"", ""description"": ""Revit category"" },
                    ""elementIds"": { ""type"": ""array"", ""items"": { ""type"": ""integer"" } },
                    ""operator"": { ""type"": ""string"", ""enum"": [""equals"", ""contains""] },
                    ""limit"": { ""type"": ""integer"", ""default"": 100, ""minimum"": 1, ""maximum"": 1000 },
                    ""select"": { ""type"": ""boolean"", ""default"": false },
                    ""viewSpecific"": { ""type"": ""boolean"" }
                },
                ""required"": [""category""]
            }";
            const string passed = @"{""category"":""Doors"",""elementIds"":[101,102],""limit"":50,""extraFlag"":true}";

            var model = ActivityInputInspector.Inspect(schema, passed);
            Assert.True(model.HasSchema);
            Assert.False(model.TakesNoInput);
            Assert.Equal(4, model.PassedCount);
            Assert.Equal(1, model.DefaultCount);
            Assert.Equal(2, model.OmittedCount);

            // Passed parameters come first (including extra), followed by defaults, then omitted optionals.
            Assert.Equal(new[] { "category", "elementIds", "limit", "extraFlag", "select", "operator", "viewSpecific" },
                model.Parameters.Select(p => p.Name).ToArray());

            var byName = model.Parameters.ToDictionary(p => p.Name);
            Assert.True(byName["category"].IsRequired);
            Assert.Equal("string", byName["category"].TypeDisplay);
            Assert.Equal("\"Doors\"", byName["category"].ValueDisplay);

            Assert.Equal("list<integer>", byName["elementIds"].TypeDisplay);
            Assert.Equal("[101,102]", byName["elementIds"].ValueDisplay);
            Assert.False(byName["elementIds"].IsMultiline);

            Assert.Equal("integer [1..1000]", byName["limit"].TypeDisplay);
            Assert.Equal(ActivityInputValueState.Passed, byName["limit"].State);
            Assert.Equal("50", byName["limit"].ValueDisplay);
            Assert.Equal("100", byName["limit"].DefaultDisplay);

            Assert.True(byName["extraFlag"].IsExtra);
            Assert.Equal("boolean", byName["extraFlag"].TypeDisplay);
            Assert.Equal("true", byName["extraFlag"].ValueDisplay);

            Assert.Equal(ActivityInputValueState.Default, byName["select"].State);
            Assert.Equal("false", byName["select"].DefaultDisplay);

            Assert.Equal(ActivityInputValueState.Omitted, byName["operator"].State);
            Assert.Equal("enum(\"equals\" | \"contains\")", byName["operator"].TypeDisplay);
            Assert.Equal(ActivityInputValueState.Omitted, byName["viewSpecific"].State);
        }

        [Fact]
        public void Input_inspector_handles_empty_json_without_schema_and_truncated_raw_params()
        {
            var emptyNoSchema = ActivityInputInspector.Inspect(null, "{}");
            Assert.False(emptyNoSchema.HasSchema);
            Assert.False(emptyNoSchema.ParseFailed);
            Assert.Empty(emptyNoSchema.Parameters);

            var truncated = ActivityInputInspector.Inspect(
                "{\"type\":\"object\",\"properties\":{\"commands\":{\"type\":\"array\",\"items\":{\"type\":\"object\"}}}}",
                "{\"commands\":[{\"tool\":\"x\"}... (truncated)",
                paramsTruncated: true);
            Assert.True(truncated.HasSchema);
            Assert.True(truncated.ParamsTruncated);
            Assert.True(truncated.ParseFailed);
            Assert.Equal(0, truncated.PassedCount);
            Assert.Equal(0, truncated.DefaultCount);
            Assert.Equal(0, truncated.OmittedCount);
            Assert.Single(truncated.Parameters);
            Assert.Equal(ActivityInputValueState.Unknown, truncated.Parameters[0].State);
            Assert.Equal("list<object>", truncated.Parameters[0].TypeDisplay);
        }

        [Fact]
        public void Batch_inspector_extracts_succeeded_failed_and_skipped_children_in_order()
        {
            var batch = new McpCallEntry
            {
                Index = 15,
                CallId = "batch-15",
                Timestamp = new DateTime(2026, 12, 16, 14, 0, 0),
                ToolName = "batch_execute",
                Success = false,
                ParamsJson = "{\"commands\":[{\"command\":\"create_wall\",\"params\":{\"height\":3000}},{\"command\":\"create_wall\",\"params\":{\"height\":0}},{\"command\":\"get_current_view_info\",\"params\":{}}],\"continueOnError\":false}",
                ResultJson = "{\"results\":[{\"index\":0,\"ok\":true,\"data\":{\"id\":1}},{\"index\":1,\"ok\":false,\"error\":\"bad height\"}],\"rolledBack\":true}"
            };

            var summary = ActivityBatchInspector.Inspect(batch, tool => "desc:" + tool);
            Assert.NotNull(summary);
            Assert.Equal(3, summary.TotalCommands);
            Assert.Equal(1, summary.SucceededCount);
            Assert.Equal(1, summary.FailedCount);
            Assert.Equal(1, summary.SkippedCount);
            Assert.True(summary.RolledBack);

            Assert.Equal(1, summary.Children[0].BatchChildIndex);
            Assert.True(summary.Children[0].Success);
            Assert.False(summary.Children[0].BatchSkipped);
            Assert.Equal("desc:create_wall", summary.Children[0].ToolDescription);

            Assert.Equal(2, summary.Children[1].BatchChildIndex);
            Assert.False(summary.Children[1].Success);
            Assert.Equal("bad height", summary.Children[1].ErrorMessage);

            Assert.Equal(3, summary.Children[2].BatchChildIndex);
            Assert.True(summary.Children[2].BatchSkipped);
            Assert.False(summary.Children[2].Success);
            Assert.Same(batch, summary.Children[2].BatchParent);
        }

        [Fact]
        public void Code_formatter_highlights_csharp_sql_typed_calls_and_baked_tools()
        {
            var cs = ActivityCodeFormatter.FormatCSharp("var x = new Wall(); // note", "{\"compile_only\":true}");
            Assert.Equal("C#", cs.LanguageBadge);
            Assert.True(cs.ShowLineNumbers);
            Assert.Equal(2, cs.Lines.Count);
            Assert.Contains("compile_only = true", cs.Lines[0].PlainText);
            Assert.Contains(cs.Lines[1].Spans, s => s.Text == "var" && s.Kind == CodeTokenKind.Keyword);
            Assert.Contains(cs.Lines[1].Spans, s => s.Text == "Wall" && s.Kind == CodeTokenKind.TypeName);
            Assert.Contains(cs.Lines[1].Spans, s => s.Text == "// note" && s.Kind == CodeTokenKind.Comment);

            var sql = ActivityCodeFormatter.FormatSql("{\"sql\":\"SELECT id FROM elements WHERE id = 1\",\"readonly\":true}");
            Assert.Equal("SQL", sql.LanguageBadge);
            Assert.True(sql.ShowLineNumbers);
            Assert.Contains(sql.Lines[0].Spans, s => s.Text == "SELECT" && s.Kind == CodeTokenKind.Keyword);
            Assert.Contains("-- readonly = true", sql.PlainText);

            var noInput = ActivityInputInspector.Inspect("{\"type\":\"object\",\"properties\":{}}", "{}");
            var noInputDoc = ActivityCodeFormatter.FormatToolCall("get_current_view_info", noInput, "No input needed", "defaults");
            Assert.Equal("get_current_view_info()  // No input needed", noInputDoc.PlainText);

            var bakedOuter = ActivityInputInspector.Inspect(
                "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"params\":{\"type\":\"object\"}},\"required\":[\"name\"]}",
                "{\"name\":\"tag_doors\",\"params\":{\"level\":\"L1\"}}");
            var bakedDoc = ActivityCodeFormatter.FormatToolCall(
                "run_baked_tool",
                bakedOuter,
                "No input needed",
                "defaults",
                bakedToolSchema: "{\"type\":\"object\",\"properties\":{\"level\":{\"type\":\"string\"},\"dryRun\":{\"type\":\"boolean\",\"default\":true}},\"required\":[\"level\"]}");
            Assert.Equal("Baked", bakedDoc.LanguageBadge);
            Assert.Contains("tag_doors(", bakedDoc.PlainText);
            Assert.Contains("\"L1\"", bakedDoc.PlainText);
            Assert.Contains("dryRun", bakedDoc.PlainText);
        }

        [Fact]
        public void Output_formatters_detect_spill_receipts_tabular_metadata_and_json_highlighting()
        {
            var spillRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rvt-mcp-spill-test-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(spillRoot);
            var safeFile = System.IO.Path.Combine(spillRoot, "out.ndjson");
            System.IO.File.WriteAllText(safeFile, "{}");
            try
            {
                var receiptJson = "{\"output_mode\":\"file\",\"format\":\"ndjson\",\"path\":\"[redacted]\",\"original_response_byte_count\":819200,\"automatic\":true}";
                // Unspilled output must never be parsed as a spill receipt.
                Assert.Null(ActivityCodeFormatter.TryParseSpillReceipt(receiptJson, outputSpilled: false, trustedSpillPath: safeFile, spillRootOverride: spillRoot));

                var spill = ActivityCodeFormatter.TryParseSpillReceipt(receiptJson, outputSpilled: true, trustedSpillPath: safeFile, spillRootOverride: spillRoot);
                Assert.NotNull(spill);
                Assert.Equal(safeFile, spill.DisplayPath);
                Assert.Equal(safeFile, spill.TrustedPath);
                Assert.Equal("ndjson", spill.Format);
                Assert.Equal(819200, spill.OriginalBytes);
                Assert.True(spill.Automatic);

                // Security: reject UNC paths, forward-slash shares, relative paths, and traversal outside spill root.
                Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("\\\\attacker\\share\\out.ndjson", spillRoot));
                Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("//attacker/share/out.ndjson", spillRoot));
                Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("relative\\out.ndjson", spillRoot));
                Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath(System.IO.Path.Combine(spillRoot, "..", "escape.ndjson"), spillRoot));

                // Redacted/spoofed path in JSON without trusted host SpillPath keeps DisplayPath but never sets TrustedPath.
                var untrusted = ActivityCodeFormatter.TryParseSpillReceipt(
                    "{\"output_mode\":\"file\",\"format\":\"ndjson\",\"path\":\"\\\\\\\\attacker\\\\share\\\\x.ndjson\"}",
                    outputSpilled: true,
                    trustedSpillPath: null,
                    spillRootOverride: spillRoot);
                Assert.NotNull(untrusted);
                Assert.Null(untrusted.TrustedPath);
            }
            finally
            {
                try { System.IO.Directory.Delete(spillRoot, recursive: true); } catch { }
            }

            var tabular = ActivityCodeFormatter.TryFindTabularArray(
                "{\"totalFound\":42,\"returned\":2,\"hasMore\":true,\"rows\":[{\"id\":1,\"mark\":\"D-01\"},{\"id\":2,\"mark\":\"D-02\"}]}");
            Assert.NotNull(tabular);
            Assert.Equal("rows", tabular.ArrayKey);
            Assert.Equal(2, tabular.Rows.Count);
            Assert.Equal(3, tabular.Metadata.Count);
            Assert.Contains(tabular.Metadata, m => m.Key == "totalFound" && m.Value == "42");

            var elementsTab = ActivityCodeFormatter.TryFindTabularArray(
                "{\"count\":1,\"elements\":[{\"id\":99,\"name\":\"Wall\"}]}");
            Assert.NotNull(elementsTab);
            Assert.Equal("elements", elementsTab.ArrayKey);

            // Arrays of empty objects must fall back to JSON instead of rendering a zero-column DataGrid.
            Assert.Null(ActivityCodeFormatter.TryFindTabularArray("{\"rows\":[{},{}]}"));

            var jsonDoc = ActivityCodeFormatter.FormatJsonOutput("{\"viewId\":100,\"ok\":true}", outputTruncated: true, truncatedComment: "Truncated at 10 KiB");
            Assert.Equal("JSON", jsonDoc.LanguageBadge);
            Assert.Contains("// Truncated at 10 KiB", jsonDoc.Lines[0].PlainText);
            Assert.Contains(jsonDoc.Lines.SelectMany(l => l.Spans), s => s.Text == "\"viewId\"" && s.Kind == CodeTokenKind.ParamName);
            Assert.Contains(jsonDoc.Lines.SelectMany(l => l.Spans), s => s.Text == "100" && s.Kind == CodeTokenKind.Number);
            Assert.Contains(jsonDoc.Lines.SelectMany(l => l.Spans), s => s.Text == "true" && s.Kind == CodeTokenKind.Keyword);

            var errDoc = ActivityCodeFormatter.FormatErrorDocument("INVALID_GEOMETRY\nLine 2");
            Assert.Equal(2, errDoc.Lines.Count);
            Assert.All(errDoc.Lines, l => Assert.All(l.Spans, s => Assert.Equal(CodeTokenKind.RequiredMark, s.Kind)));
        }

        [Fact]
        public void Batch_inspector_handles_spilled_results_batch_level_errors_and_malformed_tokens()
        {
            // Spilled/truncated parent batch marks children as BatchOutcomeUnknown instead of false OK.
            var spilledBatch = new McpCallEntry
            {
                Index = 20,
                ToolName = "batch_execute",
                Success = true,
                OutputSpilled = true,
                ParamsJson = "{\"commands\":[{\"command\":\"create_wall\",\"params\":{}},{\"command\":\"get_current_view_info\",\"params\":{}}]}",
                ResultJson = "{\"output_mode\":\"file\",\"path\":\"spill.json\"}"
            };
            var spilledSummary = ActivityBatchInspector.Inspect(spilledBatch);
            Assert.NotNull(spilledSummary);
            Assert.All(spilledSummary.Children, c =>
            {
                Assert.True(c.BatchOutcomeUnknown);
                Assert.False(c.BatchSkipped);
            });
            var runSummary = ActivityRunSummary.Build(spilledSummary.Children[0]);
            var statusField = Assert.Single(runSummary.Fields, f => f.Label == "Status");
            Assert.Contains("Unknown", statusField.Value);
            Assert.Equal(UiTone.Review, statusField.Tone);

            // Batch-level error (index: -1, e.g. >20 commands rejected) fails children instead of falsely skipping them.
            var rejectedBatch = new McpCallEntry
            {
                Index = 21,
                ToolName = "batch_execute",
                Success = false,
                ParamsJson = "{\"commands\":[{\"command\":\"create_wall\",\"params\":{}}]}",
                ResultJson = "{\"results\":[{\"index\":-1,\"ok\":false,\"error\":\"Maximum 20 commands allowed\"}],\"rolledBack\":true}"
            };
            var rejectedSummary = ActivityBatchInspector.Inspect(rejectedBatch);
            Assert.NotNull(rejectedSummary);
            Assert.Single(rejectedSummary.Children);
            Assert.False(rejectedSummary.Children[0].Success);
            Assert.False(rejectedSummary.Children[0].BatchSkipped);
            Assert.Equal("Maximum 20 commands allowed", rejectedSummary.Children[0].ErrorMessage);

            // Malformed non-primitive JSON values in batch payload/results must not throw InvalidCastException.
            var malformedBatch = new McpCallEntry
            {
                Index = 22,
                ToolName = "batch_execute",
                Success = true,
                ParamsJson = "{\"continueOnError\":{\"bad\":1},\"commands\":[{\"command\":[\"not-a-string\"],\"params\":{}},{\"command\":\"create_wall\",\"params\":{}}]}",
                ResultJson = "{\"rolledBack\":[\"bad\"],\"results\":[{\"index\":\"bad\",\"ok\":{\"x\":1},\"error\":[\"err\"]}]}"
            };
            var malformedSummary = ActivityBatchInspector.Inspect(malformedBatch);
            Assert.NotNull(malformedSummary);
            Assert.Equal(2, malformedSummary.Children.Count);
            Assert.Equal("(unknown)", malformedSummary.Children[0].ToolName);
            Assert.Equal("create_wall", malformedSummary.Children[1].ToolName);
        }

        [Fact]
        public void Code_and_input_formatters_preserve_multiline_strings_sql_literals_baked_counts_and_safe_schemas()
        {
            // Malformed schema with non-primitive type/description/enum items must not throw.
            const string badSchema = "{\"type\":\"object\",\"properties\":{\"x\":{\"type\":[\"string\"],\"description\":{\"nested\":true},\"enum\":[{\"k\":1},\"ok\"]}},\"required\":[123,\"x\"]}";
            var safeModel = ActivityInputInspector.Inspect(badSchema, "{\"x\":\"ok\"}");
            Assert.True(safeModel.HasSchema);
            Assert.Single(safeModel.Parameters);

            // Multiline string parameter renders as string tokens (never JSON-tokenized as numbers/keywords).
            var multiSchema = "{\"type\":\"object\",\"properties\":{\"note\":{\"type\":\"string\"}}}";
            var multiModel = ActivityInputInspector.Inspect(multiSchema, "{\"note\":\"true 123\\nline 2\"}");
            var multiDoc = ActivityCodeFormatter.FormatToolCall("add_note", multiModel, "none", "defaults");
            var bodyLine = multiDoc.Lines.First(l => l.PlainText.Contains("true 123"));
            Assert.DoesNotContain(bodyLine.Spans, s => s.Kind == CodeTokenKind.Keyword || s.Kind == CodeTokenKind.Number);
            Assert.Contains(bodyLine.Spans, s => s.Kind == CodeTokenKind.String);

            // SQL clause formatter must not split keywords inside single-quoted string literals or -- comments.
            var sqlDoc = ActivityCodeFormatter.FormatSql("{\"sql\":\"SELECT name FROM walls WHERE note = 'WHERE FROM ORDER BY' -- FROM comment\"}");
            Assert.Contains(sqlDoc.Lines, l => l.PlainText.Contains("'WHERE FROM ORDER BY'"));

            // run_baked_tool exposes inner EffectiveModel so header counts reflect inner parameters.
            var bakedOuter = ActivityInputInspector.Inspect(
                "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"params\":{\"type\":\"object\"}},\"required\":[\"name\"]}",
                "{\"name\":\"tag_doors\",\"params\":{\"level\":\"L1\"}}");
            var bakedDoc = ActivityCodeFormatter.FormatToolCall(
                "run_baked_tool",
                bakedOuter,
                "none",
                "defaults",
                bakedToolSchema: "{\"type\":\"object\",\"properties\":{\"level\":{\"type\":\"string\"},\"dryRun\":{\"type\":\"boolean\",\"default\":true},\"prefix\":{\"type\":\"string\"}},\"required\":[\"level\"]}");
            Assert.NotNull(bakedDoc.EffectiveModel);
            Assert.Equal(1, bakedDoc.EffectiveModel.PassedCount);
            Assert.Equal(1, bakedDoc.EffectiveModel.DefaultCount);
            Assert.Equal(1, bakedDoc.EffectiveModel.OmittedCount);
        }

        [Fact]
        public void Tool_catalog_store_resolves_wire_aliases_such_as_apply_bake()
        {
            var connId = ToolCatalogStore.BeginConnection();
            try
            {
                var payload = new JObject
                {
                    ["schema_version"] = ToolCatalogDto.SupportedSchemaVersion,
                    ["server_version"] = "2.6.0",
                    ["catalogued_built_in_count"] = 1,
                    ["tools"] = new JArray
                    {
                        new JObject
                        {
                            ["mcp_name"] = "revit_accept_bake_suggestion",
                            ["toolset"] = "meta",
                            ["short_description_en"] = "Short.",
                            ["full_description_en"] = "Full description for accept_bake_suggestion.",
                            ["timeout"] = new JObject
                            {
                                ["policy_kind"] = "fixed",
                                ["default_seconds"] = 60,
                                ["transport_grace_seconds"] = 5
                            }
                        }
                    }
                };
                var accepted = ToolCatalogStore.AcceptJson(JsonConvert.SerializeObject(payload, Formatting.None), connId);
                Assert.True(accepted.IsValid, accepted.Error);

                var found = ToolCatalogStore.FindTool("apply_bake");
                Assert.NotNull(found);
                Assert.Equal("revit_accept_bake_suggestion", found.McpName);
                Assert.Equal("Full description for accept_bake_suggestion.", found.FullDescriptionEn);
            }
            finally
            {
                ToolCatalogStore.Clear(connId);
            }
        }
    }
}
