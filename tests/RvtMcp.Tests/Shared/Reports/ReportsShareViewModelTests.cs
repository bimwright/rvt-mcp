using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using Xunit;

namespace RvtMcp.Tests.Shared.Reports
{
    /// <summary>BW-REPORT-001: Share, Import and the agent hand-off in the Reports view model.</summary>
    [Collection("L10n")]
    public class ReportsShareViewModelTests : IDisposable
    {
        public ReportsShareViewModelTests()
        {
            L.InitializeForTests(StringTable.Build("en", new Dictionary<string, string>
            {
                ["reports.status.imported"] = "Imported", ["reports.status.importUpdated"] = "Updated imported",
                ["reports.status.importedMany"] = "Imported {imported} ({skipped} skipped)",
                ["reports.status.loadFailed"] = "Load failed",
                ["reports.status.exported"] = "Exported {file}", ["reports.status.exportFailed"] = "Export failed",
                ["reports.status.exportTooLargeWithChanges"] = "Too large; drop changes",
                ["reports.status.exportTooLarge"] = "Export too large",
                ["reports.status.exportInvalid"] = "Export invalid",
                ["reports.import.error.wrongProduct"] = "Made in {host}", ["reports.import.error.tooLarge"] = "Too large",
                ["reports.import.error.newerVersion"] = "Newer", ["reports.import.error.invalidFormat"] = "Bad format",
                ["reports.agent.banner"] = "Belongs to {report}; open is {active}", ["reports.agent.prompt"] = "Use {skill} on {path}",
                ["reports.agent.promptCopied"] = "Prompt copied", ["reports.agent.copyFailed"] = "Prompt copy failed",
                ["reports.shared.createdOn"] = "Created on Revit {year}", ["reports.navigation.elementsGone"] = "Elements gone",
                ["reports.navigation.viewActivated"] = "Opened {view}"
            }, null, null));
        }

        public void Dispose() { L.ResetForTests(); }

        private static AgentReport Local(string id, string token) => new AgentReport
        {
            ReportId = id, TaskId = "task-" + id, Summary = id, Outcome = "completed", CreatedUtc = "2026-10-28T09:00:00Z",
            Documents = { new ReportDocument { Ref = "d0", Token = token, Title = "Synthetic " + token } }
        };

        private static AgentReport Imported(string id, string matchName, string importedUtc = "2026-10-28T10:00:00.0000000Z", bool withLink = true)
        {
            var report = new AgentReport
            {
                ReportId = id, TaskId = "task-" + id, Summary = id, Outcome = "completed", CreatedUtc = "2026-10-28T09:00:00Z",
                Source = new ReportSource { HostYear = 2024 },
                Documents = { new ReportDocument { Ref = "d0", Title = matchName + "_jdoe", MatchName = matchName } },
                Share = new ReportShare { SourceProduct = "rvt-mcp", SourceReportId = "source-" + id, SharedBy = "Nguyen Van A",
                    SharedNote = "Check level 3", ImportedUtc = importedUtc }
            };
            if (withLink)
            {
                report.Body = "Check [duct](revit:#0).";
                report.Links.Add(new ReportLink { Label = "duct", Doc = "d0", Elements = { new ReportElement { Id = 101, UniqueId = "uid-101" } } });
            }
            return report;
        }

        // RC-UI-02, RC-UI-04: the file is read off the caller's thread; the imported report opens and the filter moves to All.
        [Fact]
        public async Task Import_runs_in_the_background_and_opens_the_imported_report_under_All()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "a", MatchName = "Local" },
                Reports = new[] { Local("one", "a") }
            };
            using (var gate = new ManualResetEventSlim())
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                runtime.Importer = path =>
                {
                    gate.Wait(TimeSpan.FromSeconds(5));
                    runtime.Reports = new[] { Local("one", "a"), Imported("imp", "Other") };
                    return new ReportImportOutcome { ReportId = "imp" };
                };
                var import = vm.ImportAsync(new[] { @"C:\Synthetic\a.bwreport" });
                Assert.False(import.IsCompleted);
                gate.Set();
                await import.WaitAsync(TimeSpan.FromSeconds(5));
                await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));

                Assert.Equal("imp", vm.SelectedReport.ReportId);
                Assert.Equal(ReportFilter.All, vm.Filter);
                Assert.Equal("Imported", vm.StatusText);
                Assert.Equal(ReportStatusTone.Success, vm.StatusTone);
                Assert.True(vm.SelectedDetail.IsImported);
                Assert.Equal("Created on Revit 2024", vm.SelectedDetail.CreatedOnText);
                Assert.Equal("Check level 3", vm.SelectedDetail.SharedNote);
            }
        }

        // RC-UI-02: at most 20 files per import; the rest and the refused ones are counted as skipped.
        [Fact]
        public async Task Import_reads_at_most_20_files_and_reports_a_summary()
        {
            var runtime = new FakeReportsRuntime();
            runtime.Importer = path => path.EndsWith("bad", StringComparison.Ordinal)
                ? new ReportImportOutcome { Error = ReportShareError.InvalidFormat }
                : new ReportImportOutcome { ReportId = "id-" + path };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                var paths = Enumerable.Range(0, 20).Select(i => i < 2 ? "file" + i + ".bad" : "file" + i).ToList();
                paths.Add("file20"); paths.Add("file21");
                await vm.ImportAsync(paths);

                Assert.Equal(20, runtime.ImportedPaths.Count);
                Assert.Equal("Imported 18 (4 skipped)", vm.StatusText);
                Assert.Equal(ReportStatusTone.Warning, vm.StatusTone);
            }
        }

        // RC-SHR-05, RC-AGT-01: a refused file says why and does not offer the agent prompt.
        [Theory]
        [InlineData(ReportShareError.WrongProduct, "Made in AutoCAD")]
        [InlineData(ReportShareError.TooLarge, "Too large")]
        [InlineData(ReportShareError.NewerVersion, "Newer")]
        [InlineData(ReportShareError.InvalidFormat, "Bad format")]
        public async Task A_refused_file_explains_itself_without_an_agent_prompt(ReportShareError error, string expected)
        {
            var runtime = new FakeReportsRuntime { Importer = path => new ReportImportOutcome { Error = error, SourceHost = "AutoCAD" } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.ImportAsync(new[] { "x.bwreport" });
                Assert.Equal(expected, vm.StatusText);
                Assert.Equal(ReportStatusTone.Error, vm.StatusTone);
                Assert.False(vm.StatusOffersAgentPrompt);
                Assert.Null(vm.SelectedReport);
            }
        }

        // RC-SHR-04: a re-import with the same id replaces the open detail instead of keeping the stale one.
        [Fact]
        public async Task Reimport_with_a_new_import_time_rebuilds_the_detail()
        {
            var runtime = new FakeReportsRuntime { Reports = new[] { Imported("imp", "Other") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                vm.Filter = ReportFilter.All;
                await vm.RefreshAsync();
                var first = vm.SelectedDetail;
                var again = Imported("imp", "Other", "2026-10-28T11:00:00.0000000Z");
                again.Share.SharedNote = "Second note";
                runtime.Reports = new[] { again };
                runtime.Importer = path => new ReportImportOutcome { ReportId = "imp", Replaced = true };
                await vm.ImportAsync(new[] { "x.bwreport" });
                await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));

                Assert.NotSame(first, vm.SelectedDetail);
                Assert.Equal("Second note", vm.SelectedDetail.SharedNote);
                Assert.Equal("Updated imported", vm.StatusText);
            }
        }

        // RC-UI-01, RC-UI-04: export runs off the caller's thread, remembers "From" and names the file.
        [Fact]
        public async Task Export_writes_the_selected_report_and_remembers_the_sender()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Local("one", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                Assert.True(vm.ShareCommand.CanExecute(null));
                await vm.ExportAsync(@"C:\Synthetic\out\2026-10-28_one.bwreport", "Nguyen Van A", "Check", false);

                var export = Assert.Single(runtime.Exports);
                Assert.Equal("one", export.Report.ReportId);
                Assert.Equal("Nguyen Van A", export.SharedBy);
                Assert.Equal("Check", export.Note);
                Assert.False(export.IncludeChanges);
                Assert.Equal("Nguyen Van A", vm.SharedBy);
                Assert.Equal("Exported 2026-10-28_one.bwreport", vm.StatusText);

                runtime.ExportResult = ReportShareError.WriteFailed;
                await vm.ExportAsync(@"C:\Synthetic\out\again.bwreport", "Should Not Save", "", true);
                Assert.Equal("Export failed", vm.StatusText);
                Assert.Equal("Nguyen Van A", vm.SharedBy);

                // RC-SHR-03: TooLarge with includeChanges suggests dropping changes; without it explains the 2 MB cap.
                runtime.ExportResult = ReportShareError.TooLarge;
                await vm.ExportAsync(@"C:\Synthetic\out\big1.bwreport", "", "", true);
                Assert.Equal("Too large; drop changes", vm.StatusText);
                await vm.ExportAsync(@"C:\Synthetic\out\big2.bwreport", "", "", false);
                Assert.Equal("Export too large", vm.StatusText);

                runtime.ExportResult = ReportShareError.Invalid;
                await vm.ExportAsync(@"C:\Synthetic\out\bad.bwreport", "", "", false);
                Assert.Equal("Export invalid", vm.StatusText);
            }
        }

        // RC-UI-01: exporting a report snapshot pinned by the Share dialog ignores later selection changes.
        [Fact]
        public async Task Export_with_pinned_report_exports_that_report_even_after_selection_changes()
        {
            var first = Local("one", "a");
            var second = Local("two", "a");
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { first, second } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == "two");
                await vm.ExportAsync(first, @"C:\Synthetic\out\pinned.bwreport", "", "", false);

                var export = Assert.Single(runtime.Exports);
                Assert.Equal("one", export.Report.ReportId);
            }
        }

        // RC-AGT-01: an imported report with no links has nothing to re-link, so banner, command and status prompt stay off.
        [Fact]
        public async Task Banner_is_hidden_when_imported_report_has_no_links()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "a", MatchName = "MEP_TowerB" },
                Reports = new[] { Imported("imp", "MEP_TowerA", withLink: false) }
            };
            var nav = new FakeNavigation();
            using (var vm = new ReportsViewModel(runtime, nav, DisplayMode.Wide))
            {
                vm.Filter = ReportFilter.All;
                await vm.RefreshAsync();
                Assert.Null(vm.RebindBannerText);
                Assert.False(vm.CopyAgentPromptCommand.CanExecute(null));

                nav.Navigate(new ReportNavigationRequest());
                nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.ElementsGone });
                Assert.False(vm.StatusOffersAgentPrompt);
            }
        }

        // RC-UI-02: _revealKeepsStatus resets on a failed refresh or ShowReport so stale status text never sticks.
        [Fact]
        public async Task Reveal_status_flag_resets_after_failed_refresh_and_show_report()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "a" },
                Reports = new[] { Local("one", "a"), Local("two", "a") },
                Importer = path => new ReportImportOutcome { ReportId = "imp" }
            };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                runtime.LoadError = new System.IO.IOException("disk busy");
                await vm.ImportAsync(new[] { "x.bwreport" });
                await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("Load failed", vm.StatusText);

                vm.ShowReport("two");
                Assert.Equal("two", vm.SelectedReport.ReportId);
                Assert.Equal("", vm.StatusText);
            }
        }

        // RC-UI-02: if an import's post-refresh does not find the target, manual selection still clears status normally.
        [Fact]
        public async Task Manual_selection_clears_status_even_if_import_target_was_missing_from_refresh()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "a" },
                Reports = new[] { Local("one", "a"), Local("two", "a") },
                Importer = path => new ReportImportOutcome { ReportId = "vanished" }
            };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                await vm.ImportAsync(new[] { "x.bwreport" });
                await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("Imported", vm.StatusText);

                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == "two");
                Assert.Equal("", vm.StatusText);
            }
        }

        // RC-AGT-01: the banner shows only for an imported report whose model name is not the open one.
        [Fact]
        public async Task Banner_shows_only_for_an_imported_report_with_another_model_name()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "a", MatchName = "MEP_TowerB" },
                Reports = new[] { Imported("imp", "MEP_TowerA"), Local("one", "a") }
            };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                vm.Filter = ReportFilter.All;
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == "imp");
                Assert.Equal("Belongs to MEP_TowerA; open is MEP_TowerB", vm.RebindBannerText);

                var raised = new List<string>();
                vm.PropertyChanged += (s, e) => raised.Add(e.PropertyName);
                runtime.ActiveDocument = new ActiveDocumentIdentity { Token = "b", MatchName = "mep_towera" };
                runtime.RaiseActiveChanged();
                Assert.Contains(nameof(ReportsViewModel.RebindBannerText), raised);
                Assert.Null(vm.RebindBannerText);

                runtime.ActiveDocument = new ActiveDocumentIdentity { Token = "a", MatchName = "Other" };
                runtime.RaiseActiveChanged();
                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == "one");
                Assert.Null(vm.RebindBannerText);
                Assert.False(vm.CopyAgentPromptCommand.CanExecute(null));
            }
        }

        // RC-AGT-01: the prompt names the bundled skill and the full path of the imported file, untranslated.
        [Fact]
        public async Task Copy_prompt_names_the_skill_and_the_imported_file()
        {
            var runtime = new FakeReportsRuntime { Reports = new[] { Imported("imp", "MEP_TowerA") } };
            runtime.ImportedFiles["imp"] = @"C:\Users\someone\AppData\Local\Bimwright\rvt-mcp\reports\imported\20261028T100000000Z-imp.json";
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                vm.Filter = ReportFilter.All;
                await vm.RefreshAsync();
                Assert.True(vm.CopyAgentPromptCommand.CanExecute(null));
                vm.CopyAgentPromptCommand.Execute(null);

                Assert.Equal("Use revit-rebind-shared-report on " + runtime.ImportedFiles["imp"], runtime.Copied);
                Assert.Equal("Prompt copied", vm.StatusText);

                runtime.CopyResult = false;
                vm.CopyAgentPromptCommand.Execute(null);
                Assert.Equal("Prompt copy failed", vm.StatusText);
            }
        }

        // RC-AGT-01: elements not found from an imported report offer the prompt on the status line; a local report does not.
        [Fact]
        public async Task Missing_elements_offer_the_prompt_only_for_an_imported_report()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "a", MatchName = "MEP_TowerA" },
                Reports = new[] { Imported("imp", "MEP_TowerA"), Local("one", "a") }
            };
            var nav = new FakeNavigation();
            using (var vm = new ReportsViewModel(runtime, nav, DisplayMode.Wide))
            {
                vm.Filter = ReportFilter.All;
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == "imp");
                nav.Navigate(new ReportNavigationRequest());
                nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.ElementsGone });
                Assert.Equal("Elements gone", vm.StatusText);
                Assert.True(vm.StatusOffersAgentPrompt);

                nav.Navigate(new ReportNavigationRequest());
                nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.ViewActivated, ViewName = "L3" });
                Assert.False(vm.StatusOffersAgentPrompt);

                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == "one");
                nav.Navigate(new ReportNavigationRequest());
                nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.ElementsGone });
                Assert.False(vm.StatusOffersAgentPrompt);
            }
        }
    }
}
