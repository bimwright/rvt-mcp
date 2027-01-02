using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using Xunit;

namespace RvtMcp.Tests.Shared.Reports
{
    [Collection("L10n")]
    public class ReportsViewModelTests : IDisposable
    {
        public ReportsViewModelTests()
        {
            L.InitializeForTests(StringTable.Build("en", new Dictionary<string, string> {
                ["reports.empty.noActiveDocument"] = "No active model", ["reports.empty.noModelReports"] = "No reports for model; choose All",
                ["reports.empty.noReports"] = "No reports", ["reports.delete.button"] = "Delete", ["reports.delete.confirm"] = "Confirm delete",
                ["reports.status.deleted"] = "Deleted", ["reports.status.deleteFailed"] = "Delete failed", ["reports.status.loadFailed"] = "Load failed",
                ["reports.navigation.selected"] = "Selected {selected} in {view}", ["reports.navigation.selectedSome"] = "Selected {selected}; missing {missing} of {total} in {view}",
                ["reports.navigation.viewActivated"] = "Opened {view}", ["reports.navigation.elementsGone"] = "Elements gone",
                ["reports.navigation.noGraphics"] = "No graphics", ["reports.navigation.noViewFound"] = "No view", ["reports.navigation.failed"] = "Navigation failed",
                ["reports.navigation.pending"] = "Navigating in Revit"
            }, null, null));
        }
        public void Dispose() { L.ResetForTests(); }

        [Fact]
        public void Navigation_shows_pending_until_completion_and_unsubscribes_on_dispose()
        {
            var nav = new FakeNavigation();
            var vm = new ReportsViewModel(new FakeReportsRuntime(), nav, DisplayMode.Wide);
            nav.Navigate(new ReportNavigationRequest());
            Assert.Equal("Navigating in Revit", vm.StatusText);
            nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.ViewActivated, ViewName = "P201" });
            Assert.Equal("Opened P201", vm.StatusText);
            nav.Navigate(new ReportNavigationRequest());
            nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.NotMatched });
            Assert.Equal("", vm.StatusText);
            vm.Dispose();
            Assert.Equal(0, nav.StartedSubscriberCount);
            Assert.Equal(0, nav.SubscriberCount);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Is_loading_until_the_first_load_ends_even_when_it_fails(bool fails)
        {
            var runtime = new FakeReportsRuntime { LoadError = fails ? new IOException("synthetic") : null };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                var changes = 0;
                vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(ReportsViewModel.IsLoading)) changes++; };
                Assert.True(vm.IsLoading);
                await vm.RefreshAsync();
                Assert.False(vm.IsLoading);
                runtime.LoadError = null;
                runtime.Loader = _ => { Assert.False(vm.IsLoading); return new AgentReport[0]; };
                await vm.RefreshAsync();
                Assert.False(vm.IsLoading);
                Assert.Equal(1, changes);
            }
        }

        [Fact]
        public async Task Filter_matches_any_document_updates_live_state_and_empty_messages()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "project" } };
            var multi = Report("multi", "family", "project");
            multi.Body = "[link](revit:#0)";
            multi.Links.Add(new ReportLink { Doc = "d1", Label = "link" });
            runtime.Reports = new[] { multi, Report("other", "other") };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                Assert.Equal("multi", Assert.Single(vm.Reports).ReportId);
                Assert.True(vm.SelectedDetail.Links[0].IsLive);
                vm.Filter = ReportFilter.All;
                var other = vm.Reports.Single(r => r.ReportId == "other");
                Assert.True(other.IsOtherModel);
                runtime.ActiveDocument = new ActiveDocumentIdentity { Token = "other" };
                runtime.RaiseActiveChanged();
                Assert.False(other.IsOtherModel);
                Assert.False(vm.SelectedDetail.Links[0].IsLive);
                vm.Filter = ReportFilter.ActiveModel;
                Assert.Equal("other", Assert.Single(vm.Reports).ReportId);
                Assert.Equal("other", vm.SelectedReport.ReportId);
                runtime.ActiveDocument = null;
                runtime.RaiseActiveChanged();
                Assert.Empty(vm.Reports);
                Assert.Equal("No active model", vm.EmptyText);
                runtime.ActiveDocument = new ActiveDocumentIdentity { Token = "absent" };
                runtime.RaiseActiveChanged();
                Assert.Equal("No reports for model; choose All", vm.EmptyText);
                vm.Filter = ReportFilter.All;
                runtime.Reports = new AgentReport[0];
                await vm.RefreshAsync();
                Assert.Equal("No reports", vm.EmptyText);
            }
        }

        [Fact]
        public async Task Modes_keep_filter_and_selection_and_compact_can_collapse()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports[1];
                vm.Filter = ReportFilter.All;
                vm.Mode = DisplayMode.Compact;
                Assert.Equal("two", vm.SelectedReport.ReportId);
                Assert.Equal(ReportFilter.All, vm.Filter);
                vm.CompactChangesExpanded = true;
                vm.SelectReport(vm.SelectedReport);
                Assert.Null(vm.SelectedReport);
                Assert.False(vm.CompactChangesExpanded);
                vm.Mode = DisplayMode.Wide;
                Assert.Equal("one", vm.SelectedReport.ReportId);
            }
        }

        [Fact]
        public async Task Refresh_preserves_id_and_updates_detail_and_removal_selection_follows_mode()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports[1];
                var replacement = Report("two", "a"); replacement.Summary = "Updated"; replacement.UpdatedUtc = "2026-10-28T10:00:00Z";
                runtime.Reports = new[] { Report("one", "a"), replacement };
                await vm.RefreshAsync();
                Assert.Equal("two", vm.SelectedReport.ReportId);
                Assert.Equal("Updated", vm.SelectedDetail.Summary);
                runtime.Reports = new[] { Report("one", "a") };
                await vm.RefreshAsync();
                Assert.Equal("one", vm.SelectedReport.ReportId);
                vm.Mode = DisplayMode.Compact;
                runtime.Reports = new AgentReport[0];
                await vm.RefreshAsync();
                Assert.Null(vm.SelectedReport);
            }
        }

        [Fact]
        public async Task Refresh_keeps_unchanged_reports_and_the_open_detail_without_resetting_the_list()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports[1];
                var item = vm.SelectedReport;
                var detail = vm.SelectedDetail;
                var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
                vm.Reports.CollectionChanged += (s, e) => actions.Add(e.Action);
                runtime.Reports = new[] { Report("new", "a"), Report("one", "a"), Report("two", "a") };
                await vm.RefreshAsync();
                Assert.Same(item, vm.SelectedReport);
                Assert.Same(detail, vm.SelectedDetail);
                Assert.Equal(new[] { "new", "one", "two" }, vm.Reports.Select(r => r.ReportId));
                Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, actions);
            }
        }

        [Fact]
        public async Task Show_report_switches_filter_and_reloads_missing_report()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "b") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Compact))
            {
                await vm.RefreshAsync();
                vm.ShowReport("one");
                Assert.Equal("one", vm.SelectedReport.ReportId);
                vm.ShowReport("two");
                Assert.Equal(ReportFilter.All, vm.Filter);
                Assert.Equal("two", vm.SelectedReport.ReportId);
                runtime.Reports = new[] { Report("later", "b") };
                vm.ShowReport("later");
                await vm.RefreshAsync();
                Assert.Equal("later", vm.SelectedReport.ReportId);
            }
        }

        [Fact]
        public async Task Show_report_keeps_pending_id_until_a_later_watcher_refresh_finds_it()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.ShowReport("later");
                await vm.RefreshAsync();
                Assert.Equal("one", vm.SelectedReport.ReportId);
                runtime.Reports = new[] { Report("one", "a"), Report("later", "b") };
                runtime.RaiseReportsChanged();
                await vm.RefreshAsync();
                Assert.Equal("later", vm.SelectedReport.ReportId);
                Assert.Equal(ReportFilter.All, vm.Filter);
            }
        }

        [Fact]
        public async Task Delete_requires_confirmation_cancels_on_selection_mode_and_filter_and_preserves_on_error()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.DeleteCommand.Execute(null);
                Assert.Equal("Confirm delete", vm.DeleteLabel);
                Assert.Empty(runtime.Deleted);
                vm.SelectedReport = vm.Reports[1];
                Assert.False(vm.IsDeleteConfirmationPending);
                vm.DeleteCommand.Execute(null); vm.Mode = DisplayMode.Compact;
                Assert.False(vm.IsDeleteConfirmationPending);
                vm.DeleteCommand.Execute(null); vm.Filter = ReportFilter.All;
                Assert.False(vm.IsDeleteConfirmationPending);
                vm.DeleteCommand.Execute(null);
                runtime.DeleteError = new IOException("synthetic");
                vm.DeleteCommand.Execute(null);
                await vm.PendingDelete.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("Delete failed", vm.StatusText);
                Assert.Equal(2, vm.Reports.Count);
                runtime.DeleteError = null;
                vm.DeleteCommand.Execute(null); vm.DeleteCommand.Execute(null);
                await vm.PendingDelete.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("two", Assert.Single(runtime.Deleted));
                Assert.Single(vm.Reports);
                Assert.Equal("Deleted", vm.StatusText);
            }
        }

        // RC-PRF-02: a hidden window does not reload on folder or model events; showing it reloads once.
        [Fact]
        public async Task Hidden_window_skips_reloads_and_showing_it_reloads_once()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "b") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                Assert.Equal("one", Assert.Single(vm.Reports).ReportId);
                var loads = runtime.LoadCount;
                vm.SetWindowVisible(false);
                for (var i = 0; i < 10; i++) runtime.RaiseReportsChanged();
                runtime.ActiveDocument = new ActiveDocumentIdentity { Token = "b" };
                runtime.RaiseActiveChanged();
                Assert.Equal(loads, runtime.LoadCount);
                Assert.Equal("one", Assert.Single(vm.Reports).ReportId);

                vm.SetWindowVisible(true);
                await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(loads + 1, runtime.LoadCount);
                Assert.Equal("two", Assert.Single(vm.Reports).ReportId);
            }
        }

        // RC-PRF-02: exactly one load when the window is shown again after events while hidden.
        [Fact]
        public async Task Showing_a_hidden_window_loads_reports_exactly_once()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                vm.SetWindowVisible(false);
                for (var i = 0; i < 10; i++) runtime.RaiseReportsChanged();
                Assert.Equal(0, runtime.LoadCount);
                vm.SetWindowVisible(true);
                await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(1, runtime.LoadCount);
            }
        }

        // RC-PRF-06a: a refresh ends when the dispatcher refuses the post instead of waiting forever.
        [Fact]
        public async Task Refresh_ends_when_the_dispatcher_refuses_the_post()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") }, RefusePosts = true };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(vm.Reports);
                runtime.RefusePosts = false;
                await vm.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("one", Assert.Single(vm.Reports).ReportId);
            }
        }

        // RC-PRF-06a: a post the dispatcher dropped during shutdown does not keep the refresh waiting after Dispose.
        [Fact]
        public async Task Dispose_ends_a_refresh_whose_post_never_runs()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") },
                PostAction = action => { } };
            var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);
            var refresh = vm.RefreshAsync();
            while (runtime.LoadCount == 0) await Task.Delay(10);
            vm.Dispose();
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(vm.Reports);
        }

        // RC-PRF-03: the file delete runs off the caller's thread; the list updates after it finishes.
        [Fact]
        public async Task Delete_runs_the_file_delete_off_the_calling_thread()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                var caller = Environment.CurrentManagedThreadId;
                var deleteThread = 0;
                runtime.OnDelete = () => deleteThread = Environment.CurrentManagedThreadId;
                vm.DeleteCommand.Execute(null); vm.DeleteCommand.Execute(null);
                await vm.PendingDelete.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.NotEqual(caller, deleteThread);
                Assert.Empty(vm.Reports);
                Assert.Equal("Deleted", vm.StatusText);
            }
        }

        [Theory]
        [InlineData(ReportNavigationOutcome.Selected, "Selected 2 in View A", ReportStatusTone.Success)]
        [InlineData(ReportNavigationOutcome.ViewActivated, "Opened View A", ReportStatusTone.Success)]
        [InlineData(ReportNavigationOutcome.ElementsGone, "Elements gone", ReportStatusTone.Warning)]
        [InlineData(ReportNavigationOutcome.NoGraphics, "No graphics", ReportStatusTone.Warning)]
        [InlineData(ReportNavigationOutcome.NoViewFound, "No view", ReportStatusTone.Warning)]
        [InlineData(ReportNavigationOutcome.Failed, "Navigation failed", ReportStatusTone.Error)]
        public void Navigation_results_update_status(ReportNavigationOutcome outcome, string expected, ReportStatusTone tone)
        {
            var nav = new FakeNavigation();
            using (var vm = new ReportsViewModel(new FakeReportsRuntime(), nav, DisplayMode.Wide))
            {
                nav.Complete(new ReportNavigationResult { Outcome = outcome, SelectedCount = 2, ViewName = "View A" });
                Assert.Equal(expected, vm.StatusText);
                Assert.Equal(tone, vm.StatusTone);
                nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.NotMatched });
                Assert.Equal(expected, vm.StatusText);
                Assert.Equal(tone, vm.StatusTone);
            }
        }

        [Fact]
        public async Task Failed_load_keeps_existing_list_and_dispose_unsubscribes()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") } };
            var nav = new FakeNavigation();
            var vm = new ReportsViewModel(runtime, nav, DisplayMode.Wide);
            await vm.RefreshAsync();
            runtime.LoadError = new IOException("synthetic");
            await vm.RefreshAsync();
            Assert.Equal("one", Assert.Single(vm.Reports).ReportId);
            Assert.Equal("Load failed", vm.StatusText);
            vm.Dispose();
            var loads = runtime.LoadCount;
            runtime.RaiseReportsChanged(); runtime.RaiseActiveChanged();
            nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.Failed });
            Assert.Equal(loads, runtime.LoadCount);
            Assert.Equal("Load failed", vm.StatusText);
            Assert.Equal(0, runtime.SubscriberCount);
            Assert.Equal(0, nav.SubscriberCount);
        }

        [Fact]
        public async Task Failed_delete_keeps_report_even_for_unexpected_runtime_exception()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") }, DeleteError = new InvalidOperationException("synthetic") };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.DeleteCommand.Execute(null);
                vm.DeleteCommand.Execute(null);
                await vm.PendingDelete.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Single(vm.Reports);
                Assert.Equal("Delete failed", vm.StatusText);
            }
        }

        [Fact]
        public async Task Refresh_preserves_selection_and_status_when_collection_reset_clears_bound_selection()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "a") } };
            var nav = new FakeNavigation();
            using (var vm = new ReportsViewModel(runtime, nav, DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports[1];
                nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.NoGraphics });
                vm.Reports.CollectionChanged += (s, e) => { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) vm.SelectedReport = null; };
                runtime.Reports = new[] { Report("one", "a"), Report("two", "a") };
                await vm.RefreshAsync();
                Assert.Equal("two", vm.SelectedReport.ReportId);
                Assert.Equal("No graphics", vm.StatusText);
            }
        }

        [Fact]
        public async Task Filter_republishes_retained_selection_after_collection_reset()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a"), Report("two", "a") } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports[1];
                var notified = false;
                vm.Reports.CollectionChanged += (s, e) => { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) vm.SelectedReport = null; };
                vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(vm.SelectedReport)) notified = true; };
                vm.Filter = ReportFilter.All;
                Assert.Equal("two", vm.SelectedReport.ReportId);
                Assert.True(notified);
            }
        }

        [Fact]
        public async Task Refresh_applies_only_through_post_and_discards_a_stale_queued_callback()
        {
            var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            var firstPost = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondPost = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var count = 0;
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" },
                Loader = n => new[] { Report(n == 1 ? "old" : "new", "a") },
                PostAction = action => { posted.Enqueue(action); if (Interlocked.Increment(ref count) == 1) firstPost.TrySetResult(true); else secondPost.TrySetResult(true); } };
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                var task = vm.RefreshAsync();
                await firstPost.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(vm.Reports);
                runtime.RaiseReportsChanged();
                Assert.True(posted.TryDequeue(out var old)); old();
                await secondPost.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(vm.Reports);
                Assert.True(posted.TryDequeue(out var latest)); latest();
                await task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("new", Assert.Single(vm.Reports).ReportId);
            }
        }

        [Fact]
        public async Task Delete_during_a_load_prevents_the_old_result_restoring_the_deleted_report()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" }, Reports = new[] { Report("one", "a") } };
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var release = new ManualResetEventSlim())
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
            {
                await vm.RefreshAsync();
                runtime.Loader = n =>
                {
                    if (n == 2) { started.TrySetResult(true); release.Wait(TimeSpan.FromSeconds(10)); return new[] { Report("one", "a") }; }
                    return runtime.Reports;
                };
                try
                {
                    var loading = vm.RefreshAsync();
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    vm.DeleteCommand.Execute(null); vm.DeleteCommand.Execute(null);
                    await vm.PendingDelete.WaitAsync(TimeSpan.FromSeconds(5));
                    runtime.Reports = new AgentReport[0];
                    release.Set();
                    await loading.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Empty(vm.Reports);
                    Assert.Equal("Deleted", vm.StatusText);
                }
                finally { release.Set(); }
            }
        }

        [Fact]
        public async Task Disposing_during_a_load_prevents_late_results_from_being_applied()
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var release = new ManualResetEventSlim())
            {
                var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" },
                    Loader = n => { started.TrySetResult(true); release.Wait(TimeSpan.FromSeconds(10)); return new[] { Report("late", "a") }; } };
                var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);
                try
                {
                    var loading = vm.RefreshAsync();
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    vm.Dispose();
                    release.Set();
                    await loading.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Empty(vm.Reports);
                    Assert.Null(vm.SelectedReport);
                }
                finally { release.Set(); vm.Dispose(); }
            }
        }

        [Fact]
        public void Partial_navigation_reports_missing_and_selected_counts()
        {
            var nav = new FakeNavigation();
            using (var vm = new ReportsViewModel(new FakeReportsRuntime(), nav, DisplayMode.Wide))
            {
                nav.Complete(new ReportNavigationResult { Outcome = ReportNavigationOutcome.Selected, SelectedCount = 2, MissingCount = 3, ViewName = "View A" });
                Assert.Equal("Selected 2; missing 3 of 5 in View A", vm.StatusText);
                Assert.Equal(ReportStatusTone.Warning, vm.StatusTone);
            }
        }

        [Fact]
        public async Task Concurrent_refresh_coalesces_requests_and_discards_old_results()
        {
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a" } };
            var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var releaseFirst = new ManualResetEventSlim())
            using (var releaseSecond = new ManualResetEventSlim())
            {
                runtime.Loader = call =>
                {
                    if (call == 1) { firstStarted.TrySetResult(true); releaseFirst.Wait(TimeSpan.FromSeconds(10)); return new[] { Report("old", "a") }; }
                    secondStarted.TrySetResult(true); releaseSecond.Wait(TimeSpan.FromSeconds(10)); return new[] { Report("new", "a") };
                };
                using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide))
                {
                    try
                    {
                        var refresh = vm.RefreshAsync();
                        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        runtime.RaiseReportsChanged(); runtime.RaiseReportsChanged();
                        releaseFirst.Set();
                        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        Assert.Empty(vm.Reports);
                        releaseSecond.Set();
                        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
                        Assert.Equal(2, runtime.LoadCount);
                        Assert.Equal("new", Assert.Single(vm.Reports).ReportId);
                    }
                    finally { releaseFirst.Set(); releaseSecond.Set(); }
                }
            }
        }

        [Fact]
        public async Task Activity_callback_records_user_interactions_and_link_context_without_leaking_imported_text()
        {
            var activities = new List<ReportActivityEvent>();
            var nav = new FakeNavigation();
            var runtime = new FakeReportsRuntime { ActiveDocument = new ActiveDocumentIdentity { Token = "a", MatchName = "Synthetic a" } };
            var local = Report("0123456789abcdef0123456789abcdef", "a");
            local.Summary = "Local summary";
            local.Body = "[Group 1](revit:#0)";
            local.Links.Add(new ReportLink
            {
                Doc = "d0", Label = "Group 1",
                Elements = new List<ReportElement> { new ReportElement { Id = 1103609, UniqueId = "u-1", Kind = ReportElementKinds.Element } }
            });
            local.Changes = new ReportChanges
            {
                Complete = true,
                Documents = new List<ReportDocumentChanges>
                {
                    new ReportDocumentChanges
                    {
                        Doc = "d0",
                        Added = new List<ReportChangedElement> { new ReportChangedElement { Id = 1103609, UniqueId = "u-1", Category = "Model Groups" } }
                    }
                }
            };
            var imported = Report("fedcba9876543210fedcba9876543210", "a");
            imported.Summary = "Untrusted imported summary";
            imported.Share = new ReportShare { SharedBy = "External", SharedNote = "Note" };
            imported.Body = "[Untrusted link](revit:#0)";
            imported.Links.Add(new ReportLink
            {
                Doc = "d0", Label = "Untrusted link",
                Elements = new List<ReportElement> { new ReportElement { Id = 42, UniqueId = "u-42", Kind = ReportElementKinds.Element } }
            });
            runtime.Reports = new[] { local, imported };
            runtime.ImportedFiles[imported.ReportId] = @"C:\temp\shared.bwreport";

            using (var vm = new ReportsViewModel(runtime, nav, DisplayMode.Wide, activities.Add))
            {
                await vm.RefreshAsync();
                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == imported.ReportId);
                var importedSelect = Assert.Single(activities, a => a.Action == "report_selected");
                Assert.True(importedSelect.IsImported);
                Assert.Null(importedSelect.Summary);

                // Clicking an imported link must omit its label
                vm.SelectedDetail.Links[0].OpenCommand.Execute(null);
                Assert.True(nav.LastRequest.IsImported);
                Assert.Null(nav.LastRequest.Label);
                Assert.Equal(imported.ReportId, nav.LastRequest.ReportId);
                Assert.Equal("body_link", nav.LastRequest.Source);

                // Copy prompt emits activity
                vm.CopyAgentPromptCommand.Execute(null);
                Assert.Contains(activities, a => a.Action == "rebind_prompt_copied" && a.Success == true);

                // Select local report and test body link, actual change link, filter, mode, history, export, delete
                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == local.ReportId);
                Assert.Contains(activities, a => a.Action == "report_selected" && a.ReportId == local.ReportId && a.Summary == "Local summary");

                vm.SelectedDetail.Links[0].OpenCommand.Execute(null);
                Assert.False(nav.LastRequest.IsImported);
                Assert.Equal("Group 1", nav.LastRequest.Label);
                Assert.Equal("body_link", nav.LastRequest.Source);

                vm.SelectedDetail.Changes.Documents[0].Added[0].OpenCommand.Execute(null);
                Assert.Equal("actual_change", nav.LastRequest.Source);
                Assert.Equal(local.ReportId, nav.LastRequest.ReportId);

                vm.Filter = ReportFilter.All;
                vm.Mode = DisplayMode.Compact;
                vm.InitializeZoomPercent(75);
                Assert.DoesNotContain(activities, a => a.Action == "zoom_changed");
                vm.ZoomPercent = 140;
                vm.ZoomPercent = 140; // unchanged value does not emit duplicate event
                vm.LoadHistory(local.ReportId, 0, 0);
                await vm.ExportAsync(@"C:\temp\out.bwreport", "Khoa", "Note", true);
                vm.DeleteCommand.Execute(null);
                vm.DeleteCommand.Execute(null);
                await vm.PendingDelete;

                Assert.Contains(activities, a => a.Action == "filter_changed" && a.Filter == "All");
                Assert.Contains(activities, a => a.Action == "mode_changed" && a.Mode == "Compact");
                var zoomEv = Assert.Single(activities, a => a.Action == "zoom_changed");
                Assert.Equal(140, zoomEv.ZoomPercent);
                Assert.Contains(activities, a => a.Action == "history_loaded" && a.ReportId == local.ReportId && a.Status == "no_provenance");
                Assert.Contains(activities, a => a.Action == "report_exported" && a.ReportId == local.ReportId && a.Outcome == "None");
                Assert.Contains(activities, a => a.Action == "report_deleted" && a.ReportId == local.ReportId && a.Success == true);
            }
        }

        // P2-02: OpenLightboxById closes any previously open Lightbox when target attachment_id is missing.
        [Fact]
        public async Task P2_02_OpenLightboxById_closes_stale_lightbox_when_attachment_id_is_missing()
        {
            const string docToken = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            var report = Report("0123456789abcdef0123456789abcdef", docToken);
            report.Attachments = new List<ReportAttachment>
            {
                new ReportAttachment { Id = "shot_a", File = "shot_a-11111111.png", ThumbFile = "shot_a-11111111.thumb.jpg" },
                new ReportAttachment { Id = "shot_b", File = "shot_b-22222222.png", ThumbFile = "shot_b-22222222.thumb.jpg" }
            };
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = docToken, Title = "Synthetic A" },
                Reports = new[] { report }
            };
            var activities = new List<ReportActivityEvent>();
            using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide, activities.Add))
            {
                await vm.RefreshAsync();
                vm.OpenLightboxById("shot_a", "user");
                Assert.True(vm.IsLightboxOpen);
                Assert.Equal("shot_a", vm.LightboxAttachment?.Id);

                // Calling OpenLightboxById with a missing ID MUST close the previously open Lightbox!
                vm.OpenLightboxById("missing_shot", "show_report");
                Assert.False(vm.IsLightboxOpen);
                Assert.Null(vm.LightboxAttachment);
                Assert.Equal(-1, vm.LightboxIndex);
                Assert.Contains(activities, a => a.Action == "lightbox_closed"
                    && a.ReportId == report.ReportId
                    && a.AttachmentId == "shot_a"
                    && a.Trigger == "attachment_not_found");
            }
        }

        private static AgentReport Report(string id, params string[] tokens)
        {
            return new AgentReport { ReportId = id, TaskId = "task-" + id, Summary = id, Outcome = "completed", CreatedUtc = "2026-10-28T09:00:00Z",
                Documents = tokens.Select((token, index) => new ReportDocument { Ref = "d" + index, Token = token, Title = "Synthetic " + token }).ToList() };
        }
    }

    internal sealed class FakeReportsRuntime : IReportsRuntime
    {
        private EventHandler _reportsChanged, _activeChanged;
        private int _loadCount;
        public IReadOnlyList<AgentReport> Reports { get; set; } = new AgentReport[0];
        public Func<int, IReadOnlyList<AgentReport>> Loader { get; set; }
        public Exception LoadError { get; set; }
        public Exception DeleteError { get; set; }
        public int LoadCount => _loadCount;
        public List<string> Deleted { get; } = new List<string>();
        public int SubscriberCount => (_reportsChanged?.GetInvocationList().Length ?? 0) + (_activeChanged?.GetInvocationList().Length ?? 0);
        public IReadOnlyList<AgentReport> LoadReports() { var n = Interlocked.Increment(ref _loadCount); if (LoadError != null) throw LoadError; return Loader != null ? Loader(n) : Reports; }
        public Newtonsoft.Json.Linq.JObject LoadHistory(string reportId, int callOffset, int elementOffset) => new Newtonsoft.Json.Linq.JObject { ["status"] = "no_provenance", ["calls"] = new Newtonsoft.Json.Linq.JArray() };
        public Action OnDelete { get; set; }
        public void DeleteReport(string reportId) { OnDelete?.Invoke(); if (DeleteError != null) throw DeleteError; lock (Deleted) Deleted.Add(reportId); }
        public event EventHandler ReportsChanged { add { _reportsChanged += value; } remove { _reportsChanged -= value; } }
        public ActiveDocumentIdentity ActiveDocument { get; set; }
        public event EventHandler ActiveDocumentChanged { add { _activeChanged += value; } remove { _activeChanged -= value; } }
        public Action<Action> PostAction { get; set; }
        public bool RefusePosts { get; set; }
        public bool Post(Action action) { if (RefusePosts) return false; if (PostAction != null) PostAction(action); else action(); return true; }
        public bool CopyResult { get; set; } = true;
        public string Copied { get; private set; }
        public bool CopyText(string text) { Copied = text; return CopyResult; }
        public DateTime Now { get; set; } = new DateTime(2026, 10, 28, 12, 0, 0, DateTimeKind.Local);
        public TimeZoneInfo LocalTimeZone { get; set; } = TimeZoneInfo.Local;
        public ReportHostStatus HostStatus { get; set; } = new ReportHostStatus(123, false, null);
        public event EventHandler HostStatusChanged;
        public void RaiseHostChanged() => HostStatusChanged?.Invoke(this, EventArgs.Empty);
        public void RaiseReportsChanged() { _reportsChanged?.Invoke(this, EventArgs.Empty); }
        public void RaiseActiveChanged() { _activeChanged?.Invoke(this, EventArgs.Empty); }
        public Func<string, ReportImportOutcome> Importer { get; set; }
        public List<string> ImportedPaths { get; } = new List<string>();
        public int ImportThreadId { get; private set; }
        public ReportImportOutcome ImportReport(string path)
        {
            ImportThreadId = Environment.CurrentManagedThreadId;
            lock (ImportedPaths) ImportedPaths.Add(path);
            return Importer?.Invoke(path) ?? new ReportImportOutcome { Error = ReportShareError.ReadFailed };
        }
        public ReportShareError ExportResult { get; set; }
        public List<(AgentReport Report, string SharedBy, string Note, bool IncludeChanges, string Path)> Exports { get; } =
            new List<(AgentReport, string, string, bool, string)>();
        public int ExportThreadId { get; private set; }
        public ReportShareError ExportReport(AgentReport report, string sharedBy, string note, bool includeChanges, string path)
        {
            ExportThreadId = Environment.CurrentManagedThreadId;
            Exports.Add((report, sharedBy, note, includeChanges, path));
            return ExportResult;
        }
        public string ShareFileName(AgentReport report) => "2026-10-28_" + report?.Summary + ".bwreport";
        public Dictionary<string, string> ImportedFiles { get; } = new Dictionary<string, string>();
        public string ImportedReportPath(string reportId) => reportId != null && ImportedFiles.TryGetValue(reportId, out var path) ? path : null;
        public string SharedBy { get; set; } = "";
        public void RememberSharedBy(string name) => SharedBy = name;
    }
}
