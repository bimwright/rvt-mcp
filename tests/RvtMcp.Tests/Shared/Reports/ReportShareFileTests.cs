using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Reports.History;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Storage;
using Xunit;

namespace RvtMcp.Tests.Shared.Reports
{
    /// <summary>BW-REPORT-001: the .bwreport file, its import into reports\imported and matching by model name.</summary>
    public class ReportShareFileTests : IDisposable
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
        private readonly string dir = Path.Combine(Path.GetTempPath(), "report-share-tests-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        private static AgentReport LocalReport()
        {
            return new AgentReport
            {
                ReportId = "0123456789abcdef0123456789abcdef",
                TaskId = "clash-review-l3",
                Outcome = "completed",
                Summary = "Found 3 duct-beam clashes on Level 3",
                Body = "## Level 3\n- [3 colliding ducts](revit:#0)",
                CreatedUtc = "2026-12-14T14:10:00.0000000Z",
                UpdatedUtc = "2026-12-14T14:15:00.0000000Z",
                Source = new ReportSource { TargetId = "revit-2026-4242", Pid = 4242, HostYear = 2026, ClientSession = "session-a",
                    CaptureScope = "client", ProcessStartUtc = "2026-12-14T08:00:00Z" },
                Documents = { new ReportDocument { Ref = "d0", Token = "token-a", ModelKey = "key-a", Title = "MEP_TowerA_jdoe",
                    MatchName = "MEP_TowerA", Kind = ReportDocumentKinds.Central } },
                Links = { new ReportLink { Label = "3 colliding ducts", Doc = "d0",
                    Elements = { new ReportElement { Id = 1001, UniqueId = "uid-1001", Kind = "element", Category = "Ducts", Name = "Supply Air" } } } },
                Changes = new ReportChanges
                {
                    Complete = true, CaptureSequence = 7,
                    Calls = new List<ReportCallReference> { new ReportCallReference { CallId = "c1", Session = "session-a", Tool = "revit_move_elements" } },
                    Documents = { new ReportDocumentChanges { Doc = "d0", Modified = { new ReportChangedElement { Id = 1001, UniqueId = "uid-1001", Category = "Ducts" } } } }
                }
            };
        }

        private static JObject Package(AgentReport report = null, bool includeChanges = true, string by = "Nguyen Van A", string note = "Check level 3")
        {
            var result = ReportShareFile.Export(report ?? LocalReport(), by, note, includeChanges, Now);
            Assert.Equal(ReportShareError.None, result.Error);
            using (var reader = new Newtonsoft.Json.JsonTextReader(new StringReader(Encoding.UTF8.GetString(result.Bytes)))
                { DateParseHandling = Newtonsoft.Json.DateParseHandling.None })
                return JObject.Load(reader);
        }

        private static ReportImportResult Import(JObject package) => ReportShareFile.Parse(Encoding.UTF8.GetBytes(package.ToString()), Now);

        // RC-SHR-01, RC-SHR-03: the export keeps what the other machine needs and nothing that names this session.
        [Fact]
        public void Export_removes_session_data_and_keeps_links_and_chosen_changes()
        {
            var json = Package();
            Assert.Equal("bimwright-report", json.Value<string>("format"));
            Assert.Equal(1, json.Value<int>("format_version"));
            Assert.Equal("rvt-mcp", json.Value<string>("product"));
            Assert.Equal("Nguyen Van A", json.Value<string>("shared_by"));
            var report = (JObject)json["report"];
            Assert.Equal(new JObject { ["host_year"] = 2026 }.ToString(), report["source"].ToString());
            var document = (JObject)report["documents"][0];
            Assert.Null(document["token"]);
            Assert.Null(document["model_key"]);
            Assert.Equal("MEP_TowerA", document.Value<string>("match_name"));
            Assert.Equal("uid-1001", report["links"][0]["elements"][0].Value<string>("unique_id"));
            Assert.Null(report["changes"]["calls"]);
            Assert.Null(report["changes"]["capture_sequence"]);
            Assert.Equal("uid-1001", report["changes"]["documents"][0]["modified"][0].Value<string>("unique_id"));
            Assert.Null(report["share"]);
            var text = json.ToString();
            Assert.DoesNotContain("token-a", text);
            Assert.DoesNotContain("key-a", text);
            Assert.DoesNotContain("session-a", text);
            Assert.DoesNotContain("4242", text);
        }

        // RC-SHR-03: without "Include changed elements" the file carries no changes.
        [Fact]
        public void Export_without_changes_drops_them()
        {
            Assert.Equal(JTokenType.Null, Package(includeChanges: false)["report"]["changes"].Type);
        }

        // RC-SHR-03: secrets are masked the way ReportBuilder masks them, without creating link markup.
        [Fact]
        public void Export_masks_secrets_without_creating_a_link()
        {
            var report = LocalReport();
            report.Body = "key sk-abcdefghijklmnopqrstuvwx(revit:#0) end";
            var json = Package(report, note: "token sk-abcdefghijklmnopqrstuvwx");
            var body = json["report"].Value<string>("body");
            Assert.DoesNotContain("sk-abcdefghij", body);
            Assert.Contains(@"\[REDACTED\](", body);
            Assert.DoesNotContain("sk-abcdefghij", json.Value<string>("shared_note"));
        }

        // RC-SHR-02: the file name is safe on Windows.
        [Theory]
        [InlineData("Found 3 clashes", "2026-12-15_Found 3 clashes.bwreport")]
        [InlineData("a/b:c*d?\"e<f>g|h", "2026-12-15_a b c d e f g h.bwreport")]
        [InlineData("  ..trailing dots..  ", "2026-12-15_trailing dots.bwreport")]
        [InlineData("CON", "2026-12-15_agent-report.bwreport")]
        [InlineData("lpt1.txt", "2026-12-15_agent-report.bwreport")]
        [InlineData("", "2026-12-15_agent-report.bwreport")]
        public void File_name_is_a_safe_slug_of_the_summary(string summary, string expected)
        {
            Assert.Equal(expected, ReportShareFile.FileName(summary, new DateTime(2026, 12, 15)));
        }

        [Fact]
        public void File_name_slug_is_at_most_60_characters()
        {
            var name = ReportShareFile.FileName(new string('x', 200), new DateTime(2026, 12, 15));
            Assert.Equal("2026-12-15_".Length + 60 + ".bwreport".Length, name.Length);
        }

        // RC-SHR-02: cutting a long slug at 60 UTF-16 code units must not split a surrogate pair (emoji).
        [Fact]
        public void File_name_slug_does_not_split_surrogate_pair()
        {
            var summary = new string('a', 59) + "\U0001F680" + "tail";
            var name = ReportShareFile.FileName(summary, new DateTime(2026, 12, 15));
            Assert.Equal("2026-12-15_" + new string('a', 59) + ".bwreport", name);
            Assert.DoesNotContain(name, char.IsSurrogate);
        }

        // RC-SHR-02 / RC-SHR-03: secrets in the summary are masked before building the file name.
        [Fact]
        public void File_name_masks_secrets_in_summary()
        {
            var report = LocalReport();
            report.Summary = "Check token sk-abcdefghijklmnopqrstuvwx now";
            var exported = ReportShareFile.Export(report, null, null, false, Now);
            Assert.Equal(ReportShareError.None, exported.Error);
            Assert.DoesNotContain("sk-abcdefghij", exported.FileName);
            Assert.Contains("[REDACTED]", exported.FileName);
            Assert.DoesNotContain("sk-abcdefghij", ReportShareFile.FileName(report.Summary, new DateTime(2026, 12, 15)));
        }

        // RC-SHR-03 / RC-SEC-03: deleted elements have no UniqueId in Revit and must still export and import cleanly.
        [Fact]
        public void Export_and_import_accept_deleted_elements_without_unique_id()
        {
            var report = LocalReport();
            report.Changes.Documents[0].Deleted.Add(new ReportChangedElement { Id = 2002, UniqueId = null, Category = null });

            var exported = ReportShareFile.Export(report, "Lead", "Review deletions", true, Now);
            Assert.Equal(ReportShareError.None, exported.Error);

            var imported = ReportShareFile.Parse(exported.Bytes, Now);
            Assert.Equal(ReportShareError.None, imported.Error);
            var deleted = Assert.Single(imported.Report.Changes.Documents[0].Deleted);
            Assert.Equal(2002, deleted.Id);
            Assert.Null(deleted.UniqueId);
        }

        // RC-SEC-03: when a deleted element carries a non-null unique_id, it must still be valid.
        [Fact]
        public void Import_refuses_deleted_element_with_invalid_non_null_unique_id()
        {
            var package = Package();
            package["report"]["changes"]["documents"][0]["deleted"] = new JArray
            {
                new JObject { ["id"] = 2002, ["unique_id"] = "bad\nuid" }
            };
            Assert.Equal(ReportShareError.Invalid, Import(package).Error);
        }

        // RC-SEC-02: ReportJson itself enforces the same MaxDepth = 32 limit on disk reads.
        [Fact]
        public void ReportJson_refuses_json_nested_deeper_than_32()
        {
            JToken deep = new JObject();
            for (var i = 0; i < 40; i++) deep = new JObject { ["n"] = deep };
            var json = new JObject { ["schema_version"] = 1, ["extra"] = deep }.ToString();
            Assert.False(ReportJson.TryDeserialize(json, out _, out var status));
            Assert.Equal(ReportJsonReadStatus.Corrupt, status);
        }

        // RC-SHR-03 / RC-SEC-03: a report that breaks a limit is not exported.
        [Fact]
        public void Export_refuses_a_report_that_breaks_a_limit()
        {
            var report = LocalReport();
            report.Links[0].Doc = "missing";
            var result = ReportShareFile.Export(report, null, null, true, Now);
            Assert.Equal(ReportShareError.Invalid, result.Error);
            Assert.Null(result.Bytes);
        }

        // RC-SHR-04, RC-SEC-03: an import strips session data whatever the file says and records its source.
        [Fact]
        public void Import_round_trips_the_export_and_records_the_share()
        {
            var package = Package();
            package["report"]["documents"][0]["token"] = "planted-token";
            var result = Import(package);
            Assert.Equal(ReportShareError.None, result.Error);
            var report = result.Report;
            Assert.Null(report.Documents[0].Token);
            Assert.Null(report.Documents[0].ModelKey);
            Assert.Equal("2026-12-14T14:10:00.0000000Z", report.CreatedUtc);
            Assert.Equal(2026, report.Source.HostYear);
            Assert.Equal("rvt-mcp", report.Share.SourceProduct);
            Assert.Equal("0123456789abcdef0123456789abcdef", report.Share.SourceReportId);
            Assert.Equal("Nguyen Van A", report.Share.SharedBy);
            Assert.Equal("Check level 3", report.Share.SharedNote);
            Assert.Equal(ReportJson.FormatUtc(Now), report.Share.ImportedUtc);
        }

        // RC-SHR-05: another product's file is refused and names that product.
        [Fact]
        public void Import_refuses_another_products_file()
        {
            var package = Package();
            package["product"] = "dwg-mcp";
            var result = Import(package);
            Assert.Equal(ReportShareError.WrongProduct, result.Error);
            Assert.Equal("AutoCAD", result.SourceHost);
            Assert.Null(result.Report);
        }

        // RC-SHR-05: a newer format or schema asks for an update.
        [Theory]
        [InlineData("format_version")]
        [InlineData("schema_version")]
        public void Import_refuses_a_newer_version(string field)
        {
            var package = Package();
            if (field == "format_version") package["format_version"] = 2;
            else package["report"]["schema_version"] = 2;
            Assert.Equal(ReportShareError.NewerVersion, Import(package).Error);
        }

        // RC-SHR-05: the host year is shown, never checked.
        [Fact]
        public void Import_accepts_another_host_year()
        {
            var package = Package();
            package["report"]["source"]["host_year"] = 2022;
            Assert.Equal(2022, Import(package).Report.Source.HostYear);
        }

        // RC-SEC-01: a file over 2 MiB is refused before it is read.
        [Fact]
        public void Import_refuses_a_file_over_2_MiB_before_reading_it()
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "big.bwreport");
            using (var stream = new FileStream(path, FileMode.CreateNew)) stream.SetLength(ReportShareFile.MaxBytes + 1);
            Assert.Equal(ReportShareError.TooLarge, ReportShareFile.Read(path, Now).Error);
        }

        // RC-SEC-02: broken JSON, deep nesting and trailing data are an invalid format.
        [Theory]
        [InlineData("{ broken")]
        [InlineData("[1, 2]")]
        [InlineData("{\"format\":\"bimwright-report\"} {}")]
        [InlineData("{\"format\":\"other\",\"format_version\":1,\"product\":\"rvt-mcp\",\"report\":{}}")]
        public void Import_refuses_malformed_json(string text)
        {
            Assert.Equal(ReportShareError.InvalidFormat, ReportShareFile.Parse(Encoding.UTF8.GetBytes(text), Now).Error);
        }

        [Fact]
        public void Import_refuses_json_nested_deeper_than_32()
        {
            var package = Package();
            JToken deep = new JObject();
            for (var i = 0; i < 40; i++) deep = new JObject { ["n"] = deep };
            package["report"]["extra"] = deep;
            Assert.Equal(ReportShareError.InvalidFormat, Import(package).Error);
        }

        // RC-SEC-03: every limit is checked on import.
        [Theory]
        [InlineData("link_doc")]
        [InlineData("unique_id_empty")]
        [InlineData("unique_id_long")]
        [InlineData("change_doc")]
        [InlineData("shared_by")]
        [InlineData("shared_note")]
        [InlineData("documents")]
        [InlineData("summary")]
        [InlineData("report_id")]
        public void Import_refuses_a_report_past_a_limit(string broken)
        {
            var package = Package();
            var report = (JObject)package["report"];
            switch (broken)
            {
                case "link_doc": report["links"][0]["doc"] = "d9"; break;
                case "unique_id_empty": report["links"][0]["elements"][0]["unique_id"] = ""; break;
                case "unique_id_long": report["links"][0]["elements"][0]["unique_id"] = new string('a', 129); break;
                case "change_doc": report["changes"]["documents"][0]["doc"] = "d9"; break;
                case "shared_by": package["shared_by"] = "line one\nline two"; break;
                case "shared_note": package["shared_note"] = new string('n', 501); break;
                case "documents":
                    var documents = new JArray();
                    for (var i = 0; i < 33; i++) documents.Add(new JObject { ["ref"] = "d" + i, ["title"] = "M" + i });
                    report["documents"] = documents;
                    break;
                case "summary": report["summary"] = new string('s', 121); break;
                case "report_id": report["report_id"] = "../../x"; break;
            }
            var result = Import(package);
            Assert.Equal(ReportShareError.Invalid, result.Error);
            Assert.Null(result.Report);
        }

        [Fact]
        public void Import_refuses_more_than_5000_changed_elements_in_one_document()
        {
            var package = Package();
            var added = new JArray();
            for (var i = 0; i < 5001; i++) added.Add(new JObject { ["id"] = i, ["unique_id"] = "u" + i });
            package["report"]["changes"]["documents"][0]["added"] = added;
            Assert.Equal(ReportShareError.Invalid, Import(package).Error);
        }

        // RC-SHR-04: a local report never gets "share": null.
        [Fact]
        public void A_local_report_has_no_share_field()
        {
            Assert.DoesNotContain("\"share\"", ReportJson.Serialize(LocalReport()));
        }

        // RC-SHR-04: imports are saved under reports\imported, listed with local reports and deletable.
        [Fact]
        public void Imported_report_is_listed_and_deleted_with_local_reports()
        {
            var store = new ReportStore(dir);
            store.Save(new AgentReport { TaskId = "local", Outcome = "completed", Summary = "Local" });
            var imported = Import(Package()).Report;
            var saved = store.SaveImported(imported);

            Assert.False(saved.Replaced);
            var path = store.ImportedPath(saved.ReportId);
            Assert.Equal(Path.Combine(dir, "imported"), Path.GetDirectoryName(path));
            Assert.Equal(2, store.LoadNewest().Count);
            Assert.Contains(store.LoadNewest(), r => r.ReportId == saved.ReportId && r.Share != null);

            store.Delete(saved.ReportId);
            Assert.False(File.Exists(path));
            Assert.Equal("Local", Assert.Single(store.LoadNewest()).Summary);
        }

        // RC-SHR-04: importing the same report again replaces it and keeps its ID.
        [Fact]
        public void Importing_the_same_report_again_replaces_it()
        {
            var store = new ReportStore(dir);
            var first = store.SaveImported(Import(Package(note: "first")).Report);
            var again = store.SaveImported(Import(Package(note: "second")).Report);

            Assert.True(again.Replaced);
            Assert.Equal(first.ReportId, again.ReportId);
            var report = Assert.Single(store.LoadNewest());
            Assert.Equal("second", report.Share.SharedNote);
        }

        // RC-SHR-04: re-importing an old imported report refreshes its timestamp filename so it stays in the top 500.
        [Fact]
        public void Reimporting_an_old_report_refreshes_its_filename_so_it_stays_in_top_500()
        {
            var store = new ReportStore(dir);
            var importedDir = Path.Combine(dir, "imported");
            Directory.CreateDirectory(importedDir);
            var oldId = Guid.NewGuid().ToString("N");
            var oldReport = Import(Package(note: "first")).Report;
            oldReport.ReportId = oldId;
            var oldPath = Path.Combine(importedDir, "20250101T000000000Z-" + oldId + ".json");
            File.WriteAllText(oldPath, ReportJson.Serialize(oldReport));

            Directory.CreateDirectory(dir);
            for (var i = 0; i < 500; i++)
            {
                var id = Guid.NewGuid().ToString("N");
                var local = new AgentReport { ReportId = id, TaskId = "t-" + i, Outcome = "completed", Summary = "Local " + i,
                    CreatedUtc = "2026-01-01T00:00:00.0000000Z", UpdatedUtc = "2026-01-01T00:00:00.0000000Z" };
                var localPath = Path.Combine(dir, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i)
                    .ToString("yyyyMMdd'T'HHmmssfff'Z'") + "-" + id + ".json");
                File.WriteAllText(localPath, ReportJson.Serialize(local));
            }
            Assert.DoesNotContain(store.LoadNewest(500), r => r.ReportId == oldId);

            var updated = store.SaveImported(Import(Package(note: "refreshed")).Report);

            Assert.True(updated.Replaced);
            Assert.Equal(oldId, updated.ReportId);
            Assert.False(File.Exists(oldPath));
            Assert.Single(Directory.GetFiles(importedDir, "*.json"));
            var loaded = store.LoadNewest(500).Single(r => r.ReportId == oldId);
            Assert.Equal("refreshed", loaded.Share.SharedNote);
        }

        // RC-SEC-03: duplicate changes.documents[].doc entries are rejected so a file cannot bypass the per-document cap.
        [Fact]
        public void Import_rejects_duplicate_changed_document_refs()
        {
            var pkg = Package();
            var dup = new JObject { ["doc"] = "d0", ["deleted"] = new JArray(new JObject { ["id"] = 7 }) };
            pkg["report"]["changes"] = new JObject { ["documents"] = new JArray(dup, dup.DeepClone()) };
            Assert.Equal(ReportShareError.Invalid, Import(pkg).Error);
        }

        // RC-PRF-01: overwriting the same report path with an equal-length payload invalidates the store cache.
        [Fact]
        public void Same_length_save_overwrite_invalidates_report_store_cache()
        {
            var store = new ReportStore(dir);
            store.Save(new AgentReport { TaskId = "same", Outcome = "completed", Summary = "Alpha" });
            Assert.Equal("Alpha", Assert.Single(store.LoadNewest()).Summary);

            store.Save(new AgentReport { TaskId = "same", Outcome = "completed", Summary = "Bravo" });
            Assert.Equal("Bravo", Assert.Single(store.LoadNewest()).Summary);
        }

        // RC-PRF-03: local saves and background imports use separate gates and remain consistent under concurrency.
        [Fact]
        public async System.Threading.Tasks.Task Concurrent_local_saves_and_imports_remain_consistent()
        {
            var store = new ReportStore(dir);
            var localWriter = System.Threading.Tasks.Task.Run(() =>
            {
                for (var i = 0; i < 25; i++)
                    store.Save(new AgentReport { TaskId = "local-" + i, Outcome = "completed", Summary = "Local " + i });
            });
            var importWriter = System.Threading.Tasks.Task.Run(() =>
            {
                for (var i = 0; i < 15; i++)
                {
                    var pkg = Package(note: "note " + i);
                    pkg["report"]["report_id"] = Guid.NewGuid().ToString("N");
                    store.SaveImported(Import(pkg).Report);
                }
            });
            var reader = System.Threading.Tasks.Task.Run(() =>
            {
                for (var i = 0; i < 20; i++) store.LoadNewest();
            });
            await System.Threading.Tasks.Task.WhenAll(localWriter, importWriter, reader);

            Assert.Equal(40, store.LoadNewest().Count);
        }

        // RC-SHR-04: past 200 imported files the oldest is removed.
        [Fact]
        public void Imported_folder_keeps_the_newest_200()
        {
            var store = new ReportStore(dir);
            var imported = Path.Combine(dir, "imported");
            Directory.CreateDirectory(imported);
            for (var i = 0; i < 200; i++)
            {
                var report = Import(Package()).Report;
                report.ReportId = Guid.NewGuid().ToString("N");
                report.Share.SourceReportId = Guid.NewGuid().ToString("N");
                File.WriteAllText(Path.Combine(imported, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i)
                    .ToString("yyyyMMdd'T'HHmmssfff'Z'") + "-" + report.ReportId + ".json"), ReportJson.Serialize(report));
            }
            var oldest = Directory.GetFiles(imported).OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).First();

            var saved = store.SaveImported(Import(Package()).Report);

            Assert.Equal(200, Directory.GetFiles(imported, "*.json").Length);
            Assert.False(File.Exists(oldest));
            Assert.NotNull(store.ImportedPath(saved.ReportId));
        }

        // RC-SHR-04: report retention cleans reports\ only, never reports\imported.
        [Fact]
        public void Retention_does_not_touch_imported_reports()
        {
            var store = new ReportStore(dir);
            var saved = store.SaveImported(Import(Package()).Report);
            var path = store.ImportedPath(saved.ReportId);
            File.SetLastWriteTimeUtc(path, Now.AddYears(-5));

            ReportRetention.Cleanup(dir, TimeSpan.FromDays(1), Now, null);

            Assert.True(File.Exists(path));
        }

        // RC-SEC-05: the agent's tools do not see imported reports.
        [Fact]
        public void Agent_report_tools_do_not_find_an_imported_report()
        {
            var root = Path.Combine(dir, "root");
            var store = new ReportStore(Path.Combine(root, "reports"));
            var saved = store.SaveImported(Import(Package()).Report);

            Assert.False(store.Exists(saved.ReportId));
            Assert.Throws<IOException>(() => new ReportHistoryLookup(root).Read(saved.ReportId));
        }

        // RC-MAT-01: names compare without case, spaces or a model-file extension.
        [Theory]
        [InlineData("MEP_TowerA", "mep_towera", true)]
        [InlineData(" MEP_TowerA.rvt ", "MEP_TowerA", true)]
        [InlineData("Plan.DWG", "plan", true)]
        [InlineData("MEP_TowerA", "MEP_TowerB", false)]
        [InlineData(null, null, false)]
        [InlineData("", "", false)]
        public void Model_names_compare_after_normalizing(string a, string b, bool same)
        {
            Assert.Equal(same, ReportMatchName.Same(a, b));
        }

        // RC-MAT-01: a central model and its local copy use the central file's name; other models their title.
        [Theory]
        [InlineData("central", "MEP_TowerA_jdoe", @"\\server\projects\MEP_TowerA.rvt", "MEP_TowerA")]
        [InlineData("central", "MEP_TowerA_jdoe", "RSN://server/Tower/MEP_TowerA.rvt", "MEP_TowerA")]
        [InlineData("central", "MEP_TowerA_jdoe", @"C:\", "MEP_TowerA_jdoe")]
        [InlineData("central", "MEP_TowerA_jdoe", @"\\server\", "MEP_TowerA_jdoe")]
        [InlineData("central", "MEP_TowerA_jdoe", "RSN://server/", "MEP_TowerA_jdoe")]
        [InlineData("central", "MEP_TowerA_jdoe", null, "MEP_TowerA_jdoe")]
        [InlineData("file", "House.rvt", @"C:\ignored\Other.rvt", "House")]
        [InlineData("cloud", "Cloud Model", null, "Cloud Model")]
        [InlineData("unsaved", "Project1", null, "Project1")]
        public void Match_name_uses_the_central_file_for_a_central_model(string kind, string title, string central, string expected)
        {
            Assert.Equal(expected, ReportMatchName.ForDocument(kind, title, central));
        }

        // RC-MAT-01: only an imported report (no token, no model key) matches by name.
        [Fact]
        public void Only_an_imported_document_matches_by_name()
        {
            var active = new ActiveDocumentIdentity { Token = "token-b", ModelKey = "key-b", MatchName = "MEP_TowerA" };
            Assert.True(ReportDocumentMatch.Matches(new ReportDocument { MatchName = "mep_towera.rvt" }, active));
            Assert.False(ReportDocumentMatch.Matches(new ReportDocument { Token = "token-a", ModelKey = "key-a", MatchName = "MEP_TowerA" }, active));
            Assert.False(ReportDocumentMatch.Matches(new ReportDocument { MatchName = "Other" }, active));
        }

        // RV-SEC-03: Export omits local attachments, and Parse strips attachments/options/plan* fields from untrusted .bwreport payloads.
        [Fact]
        public void Export_omits_local_attachments_and_Parse_strips_attachments_options_and_plan_fields()
        {
            var report = LocalReport();
            report.Attachments = new List<ReportAttachment>
            {
                new ReportAttachment
                {
                    Id = "plan_1",
                    File = "plan_1-abcdef01.png",
                    ThumbFile = "plan_1-abcdef01.thumb.jpg",
                    MimeType = "image/png",
                    Sha256 = new string('a', 64),
                    ThumbSha256 = new string('b', 64),
                    ByteSize = 1024,
                    ThumbByteSize = 512,
                    Width = 800,
                    Height = 600
                }
            };

            var exported = Package(report);
            var exportedReport = (JObject)exported["report"];
            Assert.Null(exportedReport["attachments"]);
            Assert.Null(exportedReport["options"]);
            Assert.DoesNotContain("plan_1-abcdef01.png", exported.ToString());

            // Inject attachments, options, and plan* properties directly into a crafted .bwreport payload.
            exportedReport["attachments"] = new JArray
            {
                new JObject { ["id"] = "crafted", ["file"] = "crafted-12345678.png", ["mime_type"] = "image/png" }
            };
            exportedReport["options"] = new JArray
            {
                new JObject { ["option_id"] = "opt-a", ["commands"] = new JArray("delete_element") }
            };
            exportedReport["plan"] = new JObject { ["commands"] = new JArray("delete_element") };
            exportedReport["plans"] = new JArray();
            exportedReport["plan_sha256"] = new string('c', 64);
            exportedReport["plan-payload"] = "evil";
            exportedReport["planSha256"] = new string('d', 64);
            exportedReport["planSteps"] = new JArray("move_elements");

            var imported = Import(exported);
            Assert.Equal(ReportShareError.None, imported.Error);
            Assert.NotNull(imported.Report);
            Assert.NotNull(imported.Report.Share);
            Assert.Null(imported.Report.Attachments);

            // Re-serializing the imported report never resurrects stripped attachment/option/plan fields.
            var serialized = ReportJson.Serialize(imported.Report);
            Assert.DoesNotContain("\"attachments\"", serialized);
            Assert.DoesNotContain("\"options\"", serialized);
            Assert.DoesNotContain("\"plan\"", serialized);
            Assert.DoesNotContain("\"plans\"", serialized);
            Assert.DoesNotContain("\"plan_sha256\"", serialized);
            Assert.DoesNotContain("\"plan-payload\"", serialized);
            Assert.DoesNotContain("\"planSha256\"", serialized);
            Assert.DoesNotContain("\"planSteps\"", serialized);
        }
    }
}
