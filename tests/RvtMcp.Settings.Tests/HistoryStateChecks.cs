using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Presentation;
using RvtMcp.Plugin.Presentation.History;
using RvtMcp.Plugin.Views;

internal static class HistoryStateChecks
{
    internal static void Run()
    {
        var runtime = new Runtime();
        var dialogs = new Dialogs();
        using (var vm = new ActivityHistoryViewModel(runtime, dialogs))
        {
            var first = new McpCallEntry { Index = 1, ToolName = "create_level", ParamsJson = "{\"name\":\"first\"}", Success = true };
            var second = new McpCallEntry { Index = 2, ToolName = "get_current_view_info", ParamsJson = "{}", ErrorMessage = "fixture", Success = false };
            runtime.Entries.Add(first); runtime.Entries.Add(second);
            vm.SearchText = "FIRST";
            Expect(vm.Matches(first) && !vm.Matches(second), "search matches raw params without case sensitivity");
            vm.SearchText = ""; vm.ResultFilter = "failed";
            Expect(!vm.Matches(first) && vm.Matches(second), "result filtering");
            vm.ResultFilter = "all"; vm.KindFilter = "write";
            Expect(vm.Matches(first) && !vm.Matches(second), "read/write filtering");
            vm.KindFilter = "all";
            vm.SelectedEntry = first;
            var task = vm.RerunCommand.ExecuteAsync();
            Expect(runtime.Requests == 1 && vm.RerunCommand.IsRunning && !vm.RerunCommand.CanExecute(null), "one request enters busy state");
            vm.SelectedEntry = second;
            vm.RerunCommand.Execute(null);
            Expect(runtime.Requests == 1 && runtime.LastRequest.ToolName == "create_level" && runtime.LastRequest.ParamsJson.Contains("first"), "busy/selection changes cannot replace frozen request");
            runtime.Complete(); PumpUntil(task);
            Expect(!vm.RerunCommand.IsRunning && vm.RerunOutput == null && vm.RerunError == null,
                "completing rerun after switching to row B must not overwrite row B's RUN/OUTPUT state");
            vm.SelectedEntry = first;
            runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
            task = vm.RerunCommand.ExecuteAsync();
            runtime.Complete(); PumpUntil(task);
            Expect(!vm.RerunCommand.IsRunning && vm.RerunOutput?.OriginalIndex == 1, "completion on active row reports original row");
            vm.SelectedEntry = first;
            runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
            task = vm.RerunCommand.ExecuteAsync();
            runtime.Next.SetException(new InvalidOperationException("fixture dispatch error")); PumpUntil(task);
            Expect(!vm.RerunCommand.IsRunning && vm.RerunError != null && runtime.Requests == 3, "failure is observed without retry");
            vm.SelectedEntry = new McpCallEntry { ToolName = "send_code_to_revit", CodeSnippet = "return 1;", ParamsJson = "{}" };
            dialogs.Accept = false;
            PumpUntil(vm.RerunCommand.ExecuteAsync());
            Expect(dialogs.RerunConfirms == 1 && runtime.Requests == 3, "cancelled send-code confirmation dispatches nothing");
            vm.SelectedEntry = new McpCallEntry { ToolName = "send_code_to_revit", ParamsJson = "{\"code_hash\":\"fixture\"}" };
            Expect(vm.CanRerun(vm.SelectedEntry), "redacted code is resolved through journal boundary");
            dialogs.Accept = true;
            runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
            task = vm.RerunCommand.ExecuteAsync();
            Expect(dialogs.LastRedacted && runtime.LastRequest.ParamsJson.Contains("return 2;"), "redacted rerun passes recovered code after confirmation");
            runtime.Complete(); PumpUntil(task);
            Expect(!vm.CanRerun(new McpCallEntry { IsHistorical = true }) && !vm.CanRerun(new McpCallEntry { ParamsTruncated = true }), "historical/truncated records are never runnable");
            Expect(!vm.CanRerun(new McpCallEntry { ToolName = "send_code_to_revit", CodeSnippet = "return 7;",
                Script = new Newtonsoft.Json.Linq.JObject { ["mode"] = "execute" } }),
                "script receipts cannot replay without a new input and gateway identity");
            vm.LoadPastCommand.Execute(null); vm.LoadPastCommand.Execute(null);
            Expect(runtime.Loads == 2 && vm.LoadPastCommand.CanExecute(null), "latest history stays refreshable");
            dialogs.Accept = false; vm.NewSessionCommand.Execute(null);
            Expect(runtime.Clears == 0, "new-session cancellation preserves entries");
            dialogs.Accept = true; vm.NewSessionCommand.Execute(null);
            Expect(runtime.Clears == 1 && vm.SelectedEntry == null, "confirmed new session clears selection");
        }
        var lateRuntime = new Runtime();
        var lateVm = new ActivityHistoryViewModel(lateRuntime, dialogs);
        lateVm.SelectedEntry = new McpCallEntry { ToolName = "create_level", ParamsJson = "{}" };
        var late = lateVm.RerunCommand.ExecuteAsync();
        lateVm.Dispose();
        lateRuntime.Complete(); PumpUntil(late);
        Expect(lateRuntime.Requests == 1 && lateVm.RerunOutput == null && lateRuntime.Disposals == 1, "disposing UI does not replay or present an already-sent operation");

        var windowRuntime = new Runtime();
        windowRuntime.Entries.Add(new McpCallEntry { Index = 1, ToolName = "create_level", ToolDescription = "Create a level.", ParamsJson = "{}", Success = true });
        var window = new HistoryWindow(windowRuntime, dialogs);
        try
        {
            window.Show(); Pump();
            var shell = (HistoryShellViewModel)window.DataContext;
            var view = Field<ActivityHistoryView>(window, "_activitiesView");
            var button = Field<Button>(view, "_rerunButton");
            Expect(button.IsEnabled && shell.Activities.SelectedEntry != null, "real activity selection enables rerun command");
            var status = Field<TextBlock>(window, "_shellStatus");
            Expect(status.Text == shell.Activities.StatusText, "Activities status reaches shell");
            var scriptEntry = new McpCallEntry { Index = 3, ToolName = "send_code_to_revit", CodeSnippet = "return data;",
                ParamsJson = "{\"data_hash\":\"fixture\"}", Success = false, ErrorMessage = "TASK_FAILED",
                Script = new Newtonsoft.Json.Linq.JObject { ["execution_kind"] = "script" } };
            windowRuntime.Entries.Add(scriptEntry);
            var activityGrid = Field<DataGrid>(view, "_grid"); activityGrid.SelectedItem = scriptEntry; Pump();
            Expect(!button.IsEnabled, "real History disables enhanced rerun even with a source display copy");
            var warningLabel = Field<TextBlock>(view, "_warningLabel");
            Expect(warningLabel.TextWrapping == System.Windows.TextWrapping.Wrap, "WHAT warning label must wrap long messages");
            Expect(warningLabel.Text.Replace("\u200B", "") == RvtMcp.Plugin.Localization.L.T("script.history.freshInputs"),
                "real History explains that fresh inputs and module identity are required");
            // Left group header shows Commands (N) and filtered count.
            var activityGroup = Field<GroupBox>(view, "_activityGroup");
            Expect(Equals(activityGroup.Header, RvtMcp.Plugin.Localization.L.T("history.group.commands", ("count", 2))),
                "left panel header uses Commands (N), got: " + activityGroup.Header);
            // WHAT Server description appends above Plugin description when tool name is clicked,
            // is selectable (read-only TextBox without U+200B), and explains LLM context via tooltip.
            activityGrid.SelectedItem = windowRuntime.Entries[0]; Pump();
            var whatName = Field<TextBlock>(view, "_whatName");
            var whatDesc = Field<TextBox>(view, "_whatDesc");
            var serverRow = Field<Grid>(view, "_serverDescRow");
            var serverDescBox = Field<TextBox>(view, "_serverDescBox");
            var serverBadge = Field<Border>(view, "_serverBadge");
            Expect(!shell.Activities.ShowServerDescription && serverRow.Visibility == System.Windows.Visibility.Collapsed,
                "WHAT starts with Server description collapsed");
            Expect(whatDesc.IsReadOnly && whatDesc.Text == (windowRuntime.Entries[0].ToolDescription ?? ""),
                "Plugin description renders in a selectable read-only TextBox");
            var clickArgs = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            {
                RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent
            };
            whatName.RaiseEvent(clickArgs); Pump();
            Expect(shell.Activities.ShowServerDescription && serverRow.Visibility == System.Windows.Visibility.Visible,
                "clicking tool name appends Server description row");
            Expect(serverDescBox.IsReadOnly && serverDescBox.Text == "Full server description for revit_create_level.",
                "Server description is selectable without invisible soft-wrap characters");
            Expect(whatDesc.Visibility == System.Windows.Visibility.Visible && whatDesc.Text == (windowRuntime.Entries[0].ToolDescription ?? ""),
                "Plugin description remains visible below Server description (append, not replace)");
            Expect(serverDescBox.FontStyle == whatDesc.FontStyle && Math.Abs(serverDescBox.FontSize - whatDesc.FontSize) < 0.01,
                "Server description keeps the exact same font style and size as Plugin description");
            Expect(serverBadge.ToolTip is ToolTip badgeTip && serverDescBox.ToolTip is ToolTip descTip
                && Plain((TextBlock)badgeTip.Content) == RvtMcp.Plugin.Localization.L.T("history.what.serverTooltip")
                && Plain((TextBlock)descTip.Content) == RvtMcp.Plugin.Localization.L.T("history.what.serverTooltip"),
                "Server badge and description carry the LLM-context tooltip");
            activityGrid.SelectedItem = scriptEntry; Pump();
            Expect(serverDescBox.Text == RvtMcp.Plugin.Localization.L.T("history.what.serverUnavailable"),
                "Server row displays fallback when server catalog lacks the tool");
            whatName.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            {
                RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent
            }); Pump();
            Expect(!shell.Activities.ShowServerDescription && serverRow.Visibility == System.Windows.Visibility.Collapsed,
                "clicking tool name again hides Server description row");
            // Each section card (WHAT, INPUT, RUN, OUTPUT) can collapse and re-expand independently.
            foreach (var sectionField in new[] { "_whatCardSection", "_inputCardSection", "_runCardSection", "_outputCardSection" })
            {
                var sec = view.GetType().GetField(sectionField, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(view);
                var toggle = (Button)sec.GetType().GetField("Toggle").GetValue(sec);
                var content = (Border)sec.GetType().GetField("Content").GetValue(sec);
                Expect(content.Visibility == System.Windows.Visibility.Visible, sectionField + " starts expanded");
                typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(toggle, null); Pump();
                Expect(content.Visibility == System.Windows.Visibility.Collapsed, sectionField + " collapses on toggle click");
                typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(toggle, null); Pump();
                Expect(content.Visibility == System.Windows.Visibility.Visible, sectionField + " expands again on second toggle click");
            }
            // RUN card sits between INPUT and OUTPUT and populates execution metrics.
            var runCard = Field<Border>(view, "_runCard");
            var runGrid = Field<Grid>(view, "_runGrid");
            Expect(runCard.Visibility == System.Windows.Visibility.Visible && runGrid.Children.Count >= 12,
                "RUN card is visible with execution metric rows");
            // Burst grouping splits calls separated by >= 5 minutes.
            var olderBurst = new McpCallEntry { Index = 4, ToolName = "get_current_view_info", ParamsJson = "{}", Success = true, Timestamp = DateTime.Now.AddMinutes(-10) };
            windowRuntime.Entries[0].Timestamp = DateTime.Now;
            scriptEntry.Timestamp = DateTime.Now.AddSeconds(5);
            windowRuntime.Entries.Add(olderBurst); Pump();
            var viewSource = Field<System.Windows.Data.CollectionViewSource>(view, "_viewSource");
            Expect(viewSource.View.Groups != null && viewSource.View.Groups.Count == 2,
                "burst grouping splits entries >= 5 minutes apart into 2 groups, got: " + (viewSource.View.Groups?.Count ?? 0));
            // Time column sorts by Timestamp (not formatted TimeLabel) so sorting away and back restores burst grouping.
            var colTime = Field<DataGridColumn>(view, "_colTime");
            Expect(colTime.SortMemberPath == nameof(McpCallEntry.Timestamp), "Time column must sort by Timestamp");
            viewSource.View.SortDescriptions.Clear();
            viewSource.View.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(McpCallEntry.ToolName), System.ComponentModel.ListSortDirection.Ascending));
            typeof(ActivityHistoryView).GetMethod("RefreshViewWithGrouping", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null); Pump();
            Expect(viewSource.View.Groups == null || viewSource.View.Groups.Count == 0, "sorting by non-time column temporarily clears burst groups");
            viewSource.View.SortDescriptions.Clear();
            viewSource.View.SortDescriptions.Add(new System.ComponentModel.SortDescription(colTime.SortMemberPath, System.ComponentModel.ListSortDirection.Descending));
            typeof(ActivityHistoryView).GetMethod("RefreshViewWithGrouping", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null); Pump();
            Expect(viewSource.View.Groups != null && viewSource.View.Groups.Count == 2, "sorting back by Time column restores burst groups");
            // Structured INPUT shows "No input needed" for zero-parameter tools and typed signature + defaults for schema tools.
            activityGrid.SelectedItem = olderBurst; Pump();
            var noInputText = CollectText(Field<ContentControl>(view, "_inputContent").Content as System.Windows.DependencyObject);
            Expect(noInputText.Contains(RvtMcp.Plugin.Localization.L.T("history.input.noInputNeeded")),
                "zero-parameter schema tool renders no-input-needed message, got: " + noInputText);
            var levelCall = new McpCallEntry { Index = 5, ToolName = "create_level", ParamsJson = "{\"name\":\"Level 02\"}", Success = true, Timestamp = DateTime.Now.AddSeconds(10) };
            windowRuntime.Entries.Add(levelCall); Pump();
            activityGrid.SelectedItem = levelCall; Pump();
            var levelInputText = CollectText(Field<ContentControl>(view, "_inputContent").Content as System.Windows.DependencyObject);
            Expect(levelInputText.Contains("name") && levelInputText.Contains("\"Level 02\"") && levelInputText.Contains("elevation") && levelInputText.Contains("0"),
                "schema INPUT renders passed value and omitted default, got: " + levelInputText);
            // Adding a live entry while displaying Re-run output must not wipe SelectedEntry or RerunOutput.
            windowRuntime.Next = new TaskCompletionSource<HistoryRerunOutput>();
            var liveRerunTask = shell.Activities.RerunCommand.ExecuteAsync();
            windowRuntime.Complete(); PumpUntil(liveRerunTask);
            Expect(shell.Activities.RerunOutput != null && Field<bool>(view, "_detailShowsRerun"), "rerun displays output before new entry arrives");
            windowRuntime.Entries.Add(new McpCallEntry { Index = 6, ToolName = "create_level", ParamsJson = "{\"name\":\"Level 02\"}", Success = true, Timestamp = DateTime.Now.AddSeconds(12) });
            Pump();
            Expect(ReferenceEquals(shell.Activities.SelectedEntry, levelCall) && shell.Activities.RerunOutput != null && Field<bool>(view, "_detailShowsRerun"),
                "live Entries.Add refresh must preserve SelectedEntry and RerunOutput");

            // Regression (P2): throwing rerun right after a successful rerun on the same entry must clear RerunOutput, green header, and stale RUN metadata.
            windowRuntime.Next = new TaskCompletionSource<HistoryRerunOutput>();
            var throwingRerunTask = shell.Activities.RerunCommand.ExecuteAsync();
            windowRuntime.Next.SetException(new InvalidOperationException("fixture rerun exception"));
            PumpUntil(throwingRerunTask);
            var crimson = System.Windows.Media.Color.FromRgb(0xC5, 0x30, 0x30);
            var roseBg = System.Windows.Media.Color.FromRgb(0xFE, 0xF2, 0xF2);
            var greenBg = System.Windows.Media.Color.FromRgb(0xEC, 0xFD, 0xF5);
            var runCardSec = view.GetType().GetField("_runCardSection", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(view);
            var outCardSec = view.GetType().GetField("_outputCardSection", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(view);
            var runAccent = (System.Windows.Media.SolidColorBrush)((Border)runCardSec.GetType().GetField("AccentBar").GetValue(runCardSec)).BorderBrush;
            var outAccent = (System.Windows.Media.SolidColorBrush)((Border)outCardSec.GetType().GetField("AccentBar").GetValue(outCardSec)).BorderBrush;
            var runMeta = ((TextBlock)runCardSec.GetType().GetField("Meta").GetValue(runCardSec)).Text;
            var outMeta = ((TextBlock)outCardSec.GetType().GetField("Meta").GetValue(outCardSec)).Text;
            var failText = RvtMcp.Plugin.Localization.L.T("history.footer.fail");
            var expectedRerunError = RvtMcp.Plugin.Localization.L.T("history.rerun.failed", ("message", "fixture rerun exception"));
            Expect(shell.Activities.RerunOutput == null && shell.Activities.RerunError == expectedRerunError,
                $"throwing rerun must clear RerunOutput and record RerunError (RerunOutput={(shell.Activities.RerunOutput == null ? "null" : "set")}, RerunError={shell.Activities.RerunError ?? "null"})");
            Expect(shell.Activities.StatusTone == UiTone.Error && shell.Activities.StatusText == shell.Activities.RerunError,
                "throwing rerun must update footer StatusTone and StatusText to Error");
            Expect(runAccent.Color == crimson && outAccent.Color == crimson,
                "throwing rerun must turn RUN and OUTPUT AccentBar crimson");
            Expect(runMeta.Contains(failText) && !runMeta.Contains(RvtMcp.Plugin.Localization.L.T("history.footer.ok")) && outMeta == failText,
                "throwing rerun must replace stale OK metadata with FAIL");
            var errOutputText = CollectText(Field<StackPanel>(view, "_outputContainer"));
            var expectedHeaderPrefix = RvtMcp.Plugin.Localization.L.T("history.rerun.resultHeader", ("time", "__TIME__"))
                .Split(new[] { "__TIME__" }, StringSplitOptions.None)[0];
            Expect(!errOutputText.Contains(expectedHeaderPrefix) && errOutputText.Contains(expectedRerunError),
                "throwing rerun output must remove previous green Re-run result header, got: " + errOutputText);

            // Tab roundtrip while RerunError is active must retain error chrome instead of reviving stale RerunOutput.
            window.ShowIssues(); Pump();
            shell.SelectedTab = HistoryTab.Activities; Pump();
            outMeta = ((TextBlock)outCardSec.GetType().GetField("Meta").GetValue(outCardSec)).Text;
            Expect(outMeta == failText && CollectText(Field<StackPanel>(view, "_outputContainer")).Contains(expectedRerunError),
                "tab roundtrip must keep RerunError active and OUTPUT meta FAIL");

            // Language refresh while RerunError is active must preserve RerunError and error status.
            windowRuntime.RaiseLanguageChanged(); Pump();
            Expect(shell.Activities.RerunError == expectedRerunError
                && shell.Activities.StatusTone == UiTone.Error && shell.Activities.StatusText == shell.Activities.RerunError,
                "language refresh must preserve active RerunError and error status");

            // Language refresh on a failed historical/script entry must preserve its recorded error details.
            activityGrid.SelectedItem = scriptEntry; Pump();
            windowRuntime.RaiseLanguageChanged(); Pump();
            var scriptOutText = CollectText(Field<StackPanel>(view, "_outputContainer"));
            Expect(scriptOutText.Contains("TASK_FAILED"),
                "language refresh on failed entry must preserve recorded error details, got: " + scriptOutText);

            // Non-throwing failed rerun (Success = false) must render rose Re-run result pill instead of green.
            activityGrid.SelectedItem = levelCall; Pump();
            windowRuntime.Next = new TaskCompletionSource<HistoryRerunOutput>();
            var softFailRerunTask = shell.Activities.RerunCommand.ExecuteAsync();
            windowRuntime.CompleteFailed("command failed");
            PumpUntil(softFailRerunTask);
            var rerunPill = Field<StackPanel>(view, "_outputContainer").Children.OfType<WrapPanel>().FirstOrDefault()?.Children.OfType<Border>().FirstOrDefault();
            var rerunPillColor = (rerunPill?.Background as System.Windows.Media.SolidColorBrush)?.Color;
            Expect(rerunPill != null && rerunPillColor == roseBg && rerunPillColor != greenBg,
                "failed non-throwing rerun pill must use rose background, not green");

            // Restore clean selection before continuing batch checks.
            activityGrid.SelectedItem = levelCall; Pump();
            // Expanding batch_execute shows numbered sub-commands (e.g. 1.1, 1.2) and selecting a child shows its own schema INPUT.
            var batchCall = new McpCallEntry
            {
                Index = 7,
                ToolName = "batch_execute",
                ParamsJson = "{\"commands\":[{\"command\":\"create_level\",\"params\":{\"name\":\"L3\"}},{\"command\":\"get_current_view_info\",\"params\":{}}]}",
                ResultJson = "{\"results\":[{\"index\":0,\"ok\":true,\"data\":{\"id\":901}},{\"index\":1,\"ok\":true,\"data\":{\"viewName\":\"3D\"}}],\"rolledBack\":false}",
                Success = true,
                Timestamp = DateTime.Now.AddSeconds(20)
            };
            windowRuntime.Entries.Add(batchCall); Pump();
            view.ToggleBatchExpanded(batchCall); Pump();
            var batchChildren = activityGrid.Items.OfType<McpCallEntry>().Where(e => e.IsBatchChild && e.BatchParent == batchCall).ToList();
            Expect(batchChildren.Count == 2, "expanding batch_execute adds 2 child rows in the grid");
            var rowLabels = Field<System.Collections.Generic.Dictionary<McpCallEntry, string>>(view, "_rowNumberLabels");
            Expect(rowLabels[batchCall] == "1" && rowLabels[batchChildren[0]] == "1.1" && rowLabels[batchChildren[1]] == "1.2",
                "batch parent and children receive hierarchical 1 / 1.1 / 1.2 numbering");
            activityGrid.SelectedItem = batchChildren[0]; Pump();
            Expect(!shell.Activities.CanRerun(batchChildren[0]) && Field<Button>(view, "_backToBatchButton").Visibility == System.Windows.Visibility.Visible,
                "selecting a batch child disables rerun and shows back-to-batch button");
            Expect(!shell.Activities.StatusText.Contains("0ms"),
                "batch child status footer omits misleading 0ms duration, got: " + shell.Activities.StatusText);
            var childInputText = CollectText(Field<ContentControl>(view, "_inputContent").Content as System.Windows.DependencyObject);
            Expect(childInputText.Contains("create_level") && childInputText.Contains("\"L3\"") && childInputText.Contains("elevation"),
                "batch child INPUT renders typed code view with its own schema, got: " + childInputText);
            view.ToggleBatchExpanded(batchCall); Pump();

            // Regression: tabular output keys containing brackets, commas, and underscores bind cleanly without WPF path errors or access-key stripping.
            using (var tableBindings = new WpfBindingErrors())
            {
                var specialKeysEntry = new McpCallEntry
                {
                    Index = 8,
                    ToolName = "query_elements",
                    ParamsJson = "{}",
                    ResultJson = "{\"rows\":[{\"Area [m²]\":\"42.5\",\"Cost, Total\":\"1000\",\"element_id\":77}]}",
                    Success = true,
                    Timestamp = DateTime.Now.AddSeconds(22)
                };
                windowRuntime.Entries.Add(specialKeysEntry); Pump();
                activityGrid.SelectedItem = specialKeysEntry; Pump();
                var outContainer = Field<StackPanel>(view, "_outputContainer");
                var outGrid = FindVisualDescendant<DataGrid>(outContainer);
                Expect(outGrid != null && outGrid.Columns.Count == 3, "special-key tabular output renders 3 DataGrid columns");
                Expect(outGrid.Columns[2].Header is TextBlock hdr && hdr.Text == "element_id",
                    "DataGrid column header uses literal TextBlock so underscores are not parsed as access keys");
                tableBindings.AssertClean();
            }

            // Regression: expanded batch_execute(continueOnError=true) with a failed child under ResultFilter="failed" keeps parent visible (no orphan 0.x).
            var mixedBatch = new McpCallEntry
            {
                Index = 9,
                ToolName = "batch_execute",
                ParamsJson = "{\"commands\":[{\"command\":\"create_level\",\"params\":{\"name\":\"Ok\"}},{\"command\":\"create_level\",\"params\":{\"name\":\"Bad\"}}],\"continueOnError\":true}",
                ResultJson = "{\"results\":[{\"index\":0,\"ok\":true,\"data\":{\"id\":1}},{\"index\":1,\"ok\":false,\"error\":\"boom\"}],\"rolledBack\":false}",
                Success = true,
                Timestamp = DateTime.Now.AddSeconds(25)
            };
            windowRuntime.Entries.Add(mixedBatch); Pump();
            view.ToggleBatchExpanded(mixedBatch); Pump();
            shell.Activities.ResultFilter = "failed"; Pump();
            var visibleUnderFailed = activityGrid.Items.OfType<McpCallEntry>().ToList();
            Expect(visibleUnderFailed.Contains(mixedBatch), "expanded batch parent stays visible when a child matches failed filter");
            var failedChild = visibleUnderFailed.FirstOrDefault(e => e.IsBatchChild && e.BatchParent == mixedBatch);
            Expect(failedChild != null && !failedChild.Success, "matching failed batch child stays visible");
            var failedLabels = Field<System.Collections.Generic.Dictionary<McpCallEntry, string>>(view, "_rowNumberLabels");
            Expect(!failedLabels[failedChild].StartsWith("0.", StringComparison.Ordinal),
                "filtered batch child must inherit parent row number, got: " + failedLabels[failedChild]);
            activityGrid.SelectedItem = failedChild; Pump();
            typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Field<Button>(view, "_backToBatchButton"), null); Pump();
            Expect(ReferenceEquals(activityGrid.SelectedItem, mixedBatch), "Back to batch_execute selects parent batch even under failed filter");
            shell.Activities.ResultFilter = "all"; Pump();
            view.ToggleBatchExpanded(mixedBatch); Pump();

            // Regression: clicking a batch jump chip when sorted by non-time column restores Time sort and selects the child.
            activityGrid.SelectedItem = mixedBatch; Pump();
            viewSource.View.SortDescriptions.Clear();
            viewSource.View.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(McpCallEntry.ToolName), System.ComponentModel.ListSortDirection.Ascending));
            typeof(ActivityHistoryView).GetMethod("RefreshViewWithGrouping", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null); Pump();
            var firstChip = FindVisualDescendant<Button>(Field<ContentControl>(view, "_inputContent"));
            Expect(firstChip != null, "batch INPUT exposes clickable sub-command jump chips");
            typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(firstChip, null); Pump();
            Expect(activityGrid.SelectedItem is McpCallEntry jumpedChild && jumpedChild.IsBatchChild && jumpedChild.BatchParent == mixedBatch,
                "clicking batch jump chip while sorted by ToolName restores Time sort and selects child");
            Expect(viewSource.View.SortDescriptions.Count == 3
                && viewSource.View.SortDescriptions[0].PropertyName == nameof(McpCallEntry.Timestamp)
                && viewSource.View.SortDescriptions[1].PropertyName == nameof(McpCallEntry.Index)
                && viewSource.View.SortDescriptions[2].PropertyName == nameof(McpCallEntry.BatchChildOrder),
                "Time sort preserves Timestamp -> Index -> BatchChildOrder ordering");

            // Regression: sorting by Time column keeps Index tie-breaker before BatchChildOrder on identical timestamps.
            var sameTs = DateTime.Now.AddSeconds(40);
            var sameTsBatchA = new McpCallEntry
            {
                Index = 10,
                ToolName = "batch_execute",
                ParamsJson = "{\"commands\":[{\"command\":\"get_current_view_info\",\"params\":{}}]}",
                ResultJson = "{\"results\":[{\"index\":0,\"ok\":true,\"data\":{}}],\"rolledBack\":false}",
                Success = true,
                Timestamp = sameTs
            };
            var sameTsBatchB = new McpCallEntry
            {
                Index = 11,
                ToolName = "batch_execute",
                ParamsJson = "{\"commands\":[{\"command\":\"get_current_view_info\",\"params\":{}}]}",
                ResultJson = "{\"results\":[{\"index\":0,\"ok\":true,\"data\":{}}],\"rolledBack\":false}",
                Success = true,
                Timestamp = sameTs
            };
            windowRuntime.Entries.Add(sameTsBatchA);
            windowRuntime.Entries.Add(sameTsBatchB); Pump();
            view.ToggleBatchExpanded(sameTsBatchA);
            view.ToggleBatchExpanded(sameTsBatchB); Pump();
            viewSource.View.SortDescriptions.Clear();
            viewSource.View.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(McpCallEntry.Timestamp), System.ComponentModel.ListSortDirection.Descending));
            typeof(ActivityHistoryView).GetMethod("RefreshViewWithGrouping", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null); Pump();
            var orderedSameTs = activityGrid.Items.OfType<McpCallEntry>().Where(e => e.Timestamp == sameTs).ToList();
            Expect(orderedSameTs.Count == 4 && ReferenceEquals(orderedSameTs[0], sameTsBatchB) && ReferenceEquals(orderedSameTs[1].BatchParent, sameTsBatchB)
                && ReferenceEquals(orderedSameTs[2], sameTsBatchA) && ReferenceEquals(orderedSameTs[3].BatchParent, sameTsBatchA),
                "equal-timestamp batches keep their children grouped directly under their own parent via Index tie-breaker");

            activityGrid.SelectedItem = windowRuntime.Entries[0]; Pump();
            window.ShowIssues(); Pump();
            Expect(shell.SelectedTab == HistoryTab.Issues, "host entry selects Issues tab");
            var issueStatus = status.Text;
            shell.Activities.SelectedEntry = new McpCallEntry { Index = 2, Success = false };
            Pump();
            Expect(status.Text == issueStatus, "hidden Activities status cannot overwrite Issues status");
            shell.SelectedTab = HistoryTab.Activities; Pump();
            Expect(status.Text == shell.Activities.StatusText, "returning to Activities restores its own status");
            window.Close(); Pump();
            Expect(!window.IsVisible && windowRuntime.Deactivations > 0, "normal close hides and deactivates observations");
            window.Show(); Pump();
            Expect(windowRuntime.Activations == 2, "reopen reactivates once");
        }
        finally { window.CloseForShutdown(); }
        Expect(windowRuntime.Disposals == 1 && windowRuntime.Subscribers == 0, "terminal close disposes the shell and child runtime once");

        // Regression: real HistoryRuntime.Rerun redacts send_code_to_revit result payloads via BakeRedactor.
        var realLog = new McpSessionLog();
        var realHandler = new McpEventHandler();
        PendingRequest capturedPending = null;
        realHandler.OnEnqueue = p => capturedPending = p;
        var fakeEvent = new Autodesk.Revit.UI.ExternalEvent
        {
            OnRaise = () => capturedPending.Tcs.TrySetResult("{\"success\":true,\"data\":{\"result\":\"secret_output_text\",\"stdout\":\"user C:\\\\Users\\\\Alice\\\\secret.rvt\"}}")
        };
        using (var realRuntime = new RvtMcp.Plugin.Infrastructure.UI.HistoryRuntime(realLog, new CommandDispatcher(), realHandler, fakeEvent))
        {
            var rerunTask = realRuntime.Rerun(new HistoryRerunRequest
            {
                OriginalIndex = 1,
                ToolName = "send_code_to_revit",
                ParamsJson = "{\"code\":\"return 1;\"}"
            });
            PumpUntil(rerunTask);
            var rerunOut = rerunTask.GetAwaiter().GetResult();
            Expect(rerunOut.Entry.ResultJson != null
                && !rerunOut.Entry.ResultJson.Contains("secret_output_text")
                && !rerunOut.Entry.ResultJson.Contains("Alice"),
                "HistoryRuntime.Rerun must redact send_code_to_revit result fields and paths, got: " + rerunOut.Entry.ResultJson);
        }

        Console.WriteLine("PASS: History VM filters, frozen/single rerun, confirmation, error, late completion and real tab/status/lifetime wiring");
    }

    internal static void RunHiddenSelectionChecks()
    {
        foreach (var completion in new[] { "success", "failure", "pending" })
        {
            using var bindings = new WpfBindingErrors();
            var runtime = new Runtime();
            var first = new McpCallEntry { Index = 1, ToolName = "create_level", ParamsJson = "{\"name\":\"A\"}", Success = true, Timestamp = DateTime.Now };
            var next = new McpCallEntry { Index = 2, ToolName = "get_current_view_info", ParamsJson = "{\"name\":\"B\"}", Success = true, Timestamp = DateTime.Now.AddSeconds(1) };
            runtime.Entries.Add(first); runtime.Entries.Add(next);
            var window = new HistoryWindow(runtime, new Dialogs());
            try
            {
                window.Show(); Pump();
                var shell = (HistoryShellViewModel)window.DataContext;
                var vm = shell.Activities;
                var view = Field<ActivityHistoryView>(window, "_activitiesView");
                var grid = Field<DataGrid>(view, "_grid");
                grid.SelectedItem = first; Pump();
                var task = vm.RerunCommand.ExecuteAsync();
                window.ShowIssues(); Pump();
                // McpSessionLog evicts the oldest live row at its cap while this tab can be unloaded.
                runtime.Entries.Remove(first); Pump();
                Expect(ReferenceEquals(vm.SelectedEntry, next), "hidden eviction selects the remaining row");
                if (completion == "success") { runtime.Complete(); PumpUntil(task); }
                else if (completion == "failure") { runtime.Next.SetException(new InvalidOperationException("fixture rerun failure")); PumpUntil(task); }
                shell.SelectedTab = HistoryTab.Activities; Pump();
                Expect(Field<TextBlock>(view, "_whatName").Text == next.ToolName,
                    "WHAT agrees with current selection after hidden eviction / " + completion);
                var displayedInput = CollectText(Field<ContentControl>(view, "_inputContent").Content as System.Windows.DependencyObject);
                Expect(displayedInput.Contains("name") && displayedInput.Contains("\"B\""),
                    "INPUT agrees with current selection after hidden eviction / " + completion + ", got: " + displayedInput);
                if (completion == "pending") { runtime.Complete(); PumpUntil(task); }
                // Since first was evicted and selection moved to next, first's rerun must not overwrite next's output/error.
                Expect(vm.RerunOutput == null && vm.RerunError == null,
                    "hidden eviction rerun completion for evicted row must not clobber newly selected row / " + completion);
                runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
                task = vm.RerunCommand.ExecuteAsync();
                Expect(runtime.Requests == 2 && runtime.LastRequest.ToolName == next.ToolName && runtime.LastRequest.ParamsJson == next.ParamsJson,
                    "next rerun dispatch agrees with displayed selected input");
                runtime.Complete(); PumpUntil(task);
            }
            finally { window.CloseForShutdown(); Pump(); }
            bindings.AssertClean();
            Console.WriteLine("PASS: hidden History selection, displayed input, rerun isolation and next request / " + completion);
        }

        // Verify hidden tab completion retains RerunOutput / RerunError when the original row stays selected across tab switch.
        foreach (var outcome in new[] { "success", "failure" })
        {
            using var bindings = new WpfBindingErrors();
            var runtime = new Runtime();
            var entry = new McpCallEntry { Index = 10, ToolName = "create_level", ParamsJson = "{\"name\":\"Stay\"}", Success = true, Timestamp = DateTime.Now };
            runtime.Entries.Add(entry);
            var window = new HistoryWindow(runtime, new Dialogs());
            try
            {
                window.Show(); Pump();
                var shell = (HistoryShellViewModel)window.DataContext;
                var vm = shell.Activities;
                var view = Field<ActivityHistoryView>(window, "_activitiesView");
                vm.SelectedEntry = entry; Pump();
                var task = vm.RerunCommand.ExecuteAsync();
                window.ShowIssues(); Pump();
                if (outcome == "success") { runtime.Complete(); PumpUntil(task); }
                else { runtime.Next.SetException(new InvalidOperationException("hidden reload failure")); PumpUntil(task); }
                shell.SelectedTab = HistoryTab.Activities; Pump();
                if (outcome == "failure")
                    Expect(vm.RerunError != null && Field<StackPanel>(view, "_outputContainer").Children.OfType<TextBlock>()
                        .Any(text => text.Text.Replace("\u200B", "") == vm.RerunError), "reload retains failed rerun output when row stays selected");
                else
                    Expect(vm.RerunOutput?.OriginalIndex == entry.Index && Field<StackPanel>(view, "_outputContainer").Children.Count > 0,
                        "reload retains successful rerun output when row stays selected");
            }
            finally { window.CloseForShutdown(); Pump(); }
            bindings.AssertClean();
        }
    }

    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(value);
    private static string Plain(TextBlock text) => string.Concat(text.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
    private static T FindVisualDescendant<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        if (root == null) return null;
        if (root is T match) return match;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root))
        {
            if (child is System.Windows.DependencyObject dep)
            {
                var found = FindVisualDescendant<T>(dep);
                if (found != null) return found;
            }
        }
        if (root is System.Windows.Media.Visual)
        {
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var found = FindVisualDescendant<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
        }
        return null;
    }

    private static string CollectText(System.Windows.DependencyObject root)
    {
        if (root == null) return string.Empty;
        var parts = new System.Collections.Generic.List<string>();
        void Walk(System.Windows.DependencyObject node)
        {
            if (node == null) return;
            if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) parts.Add(tb.Text);
            else if (node is TextBox box && !string.IsNullOrEmpty(box.Text)) parts.Add(box.Text);
            else if (node is RichTextBox rtb && rtb.Document != null)
            {
                var text = new System.Windows.Documents.TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text.Trim();
                if (!string.IsNullOrEmpty(text)) parts.Add(text);
            }
            foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(node))
                if (child is System.Windows.DependencyObject dep) Walk(dep);
        }
        Walk(root);
        return string.Join(" | ", parts);
    }
    private static void Expect(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void PumpUntil(Task task)
    {
        var timer = Stopwatch.StartNew();
        while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(5)) Pump();
        Expect(task.IsCompleted, "async fixture completed within timeout");
        task.GetAwaiter().GetResult();
    }
    private sealed class Dialogs : IHistoryDialogs
    {
        public bool Accept = true, LastRedacted;
        public int RerunConfirms;
        public bool ConfirmNewSession() => Accept;
        public bool ConfirmRerun(bool redacted) { LastRedacted = redacted; RerunConfirms++; return Accept; }
    }
    internal sealed class Runtime : IHistoryRuntime
    {
        public ObservableCollection<McpCallEntry> Entries { get; } = new ObservableCollection<McpCallEntry>();
        public event EventHandler LanguageChanged;
        public int Subscribers => LanguageChanged?.GetInvocationList().Length ?? 0;
        public int LanguageVersion { get; private set; } = 1;
        public int Requests, Loads, Clears, Disposals, Activations, Deactivations;
        public HistoryRerunRequest LastRequest;
        public TaskCompletionSource<HistoryRerunOutput> Next = new TaskCompletionSource<HistoryRerunOutput>();
        public Task<HistoryRerunOutput> Rerun(HistoryRerunRequest request) { Requests++; LastRequest = request; return Next.Task; }
        public void Complete() => Next.SetResult(new HistoryRerunOutput { OriginalIndex = LastRequest.OriginalIndex,
            Entry = new McpCallEntry { Success = true, ToolName = LastRequest.ToolName, ResultJson = "{}" }, CompletedAt = DateTime.Now });
        public void CompleteFailed(string error) => Next.SetResult(new HistoryRerunOutput { OriginalIndex = LastRequest.OriginalIndex,
            Entry = new McpCallEntry { Success = false, ToolName = LastRequest.ToolName, ErrorMessage = error }, CompletedAt = DateTime.Now });
        public void RaiseLanguageChanged() { LanguageVersion++; LanguageChanged?.Invoke(this, EventArgs.Empty); }
        public void Activate() { Activations++; }
        public void Deactivate() { Deactivations++; }
        public int LoadPastSessions() { Loads++; return 0; }
        public void ClearSession() { Clears++; Entries.Clear(); }
        public void RefreshSummaries() { }
        public string Description(string tool) => tool;
        public string ServerDescription(string tool) => tool == "create_level" ? "Full server description for revit_create_level." : null;
        public string ParametersSchema(string tool) => tool == "get_current_view_info"
            ? "{\"type\":\"object\",\"properties\":{}}"
            : tool == "create_level"
                ? "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"elevation\":{\"type\":\"number\",\"default\":0},\"createPlanView\":{\"type\":\"boolean\"}},\"required\":[\"name\"]}"
                : null;
        public string FindCode(string hash) => hash == "fixture" ? "return 2;" : null;
        public void OpenLogs() { }
        public void Dispose() { Disposals++; }
    }
}
