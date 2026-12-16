using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Presentation;
using RvtMcp.Plugin.Views.Toast;
using RvtMcp.Plugin.Presentation.History;

namespace RvtMcp.Plugin.Views
{
    public sealed class ActivityHistoryView : UserControl, IDisposable
    {
        private readonly ActivityHistoryViewModel _vm;
        private bool _observing;
        private bool _disposed;
        private bool _rowNumbersQueued;
        private bool _groupingRefreshQueued;
        private readonly DataGrid _grid;
        private TextBox _searchBox;
        private ComboBox _filterCombo;
        private ComboBox _kindCombo;
        private readonly CollectionViewSource _viewSource;
        private readonly ObservableCollection<McpCallEntry> _displayItems = new ObservableCollection<McpCallEntry>();
        private readonly HashSet<McpCallEntry> _expandedBatches = new HashSet<McpCallEntry>();
        private readonly Dictionary<McpCallEntry, ActivityBatchSummary> _batchCache = new Dictionary<McpCallEntry, ActivityBatchSummary>();
        private readonly BurstGroupDescription _burstGroupDescription;
        private Dictionary<McpCallEntry, ActivityBurstGroup> _burstGroups = new Dictionary<McpCallEntry, ActivityBurstGroup>();
        private Dictionary<McpCallEntry, string> _rowNumberLabels = new Dictionary<McpCallEntry, string>();

        // Detail panel fields
        private readonly Grid _detailPanel;
        private readonly TextBlock _whatName;
        private readonly TextBox _whatDesc;
        private readonly Grid _serverDescRow;
        private readonly Border _serverBadge;
        private readonly TextBlock _serverBadgeText;
        private readonly TextBox _serverDescBox;
        private readonly Button _backToBatchButton;
        private readonly TextBlock _warningLabel;
        private readonly ContentControl _inputContent;
        private readonly Grid _runGrid;
        private readonly StackPanel _outputContainer;
        private readonly Button _rerunButton;
        private readonly Button _copyWhat;
        private readonly Button _copyInput;
        private readonly Button _copyRun;
        private readonly Button _copyOutput;
        private readonly CollapsibleSection _whatCardSection;
        private readonly CollapsibleSection _inputCardSection;
        private readonly CollapsibleSection _runCardSection;
        private readonly CollapsibleSection _outputCardSection;
        private string _whatText;
        private string _inputText;
        private string _runText;
        private string _outputText;
        private Button _loadHistoryButton;
        private McpCallEntry _selectedEntry => _vm.SelectedEntry;

        // Relocalizable chrome (ApplyLocalization rewrites these on L.Changed)
        private readonly DataGridColumn _colTime;
        private readonly DataGridColumn _colTool;
        private readonly DataGridColumn _colKind;
        private readonly DataGridColumn _colSeconds;
        private readonly DataGridColumn _colStatus;
        private TextBlock _searchPrompt;
        private GroupBox _activityGroup;
        private GroupBox _detailGroup;
        private TextBlock _whatSection;
        private TextBlock _inputSection;
        private TextBlock _runSection;
        private TextBlock _outputSection;
        private Border _inputCard;
        private Border _runCard;
        private Border _outputCard;
        private Button _logsButton;
        private Button _newSessionButton;
        private bool _rerunInProgress => _vm.RerunCommand.IsRunning;
        private bool _detailShowsRerun;
        private int _lastSeenL10nVersion = -1;

        private static readonly Dictionary<string, string> FilterKeys = new Dictionary<string, string>
        {
            ["all"] = "history.filter.all",
            ["success"] = "history.filter.success",
            ["failed"] = "history.filter.failed"
        };
        private static readonly Dictionary<string, string> KindKeys = new Dictionary<string, string>
        {
            ["all"] = "history.filter.all",
            ["read"] = "history.kind.read",
            ["write"] = "history.kind.write"
        };

        public ActivityHistoryView(ActivityHistoryViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            DataContext = vm;
            Resources.MergedDictionaries.Add(BimwrightStyles.Dictionary);
            ScrollBarFadeBehavior.SetIsEnabled(this, true);
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var toolbar = CreateToolbar();
            Grid.SetRow(toolbar, 0);
            mainGrid.Children.Add(toolbar);

            // Row 1: DataGrid
            _burstGroupDescription = new BurstGroupDescription(ResolveBurstGroup);
            SyncDisplayItems();
            _viewSource = new CollectionViewSource { Source = _displayItems };
            _viewSource.Filter += OnFilter;
            _viewSource.SortDescriptions.Add(new SortDescription(nameof(McpCallEntry.Timestamp), ListSortDirection.Descending));
            _viewSource.SortDescriptions.Add(new SortDescription(nameof(McpCallEntry.Index), ListSortDirection.Descending));
            _viewSource.SortDescriptions.Add(new SortDescription(nameof(McpCallEntry.BatchChildOrder), ListSortDirection.Ascending));
            RebuildBurstGroups();
            _viewSource.GroupDescriptions.Add(_burstGroupDescription);

            _grid = new DataGrid
            {
                IsReadOnly = true,
                AutoGenerateColumns = false,
                SelectionMode = DataGridSelectionMode.Single,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                ItemsSource = _viewSource.View,
                Margin = new Thickness(0)
            };
            _grid.GroupStyle.Add(CreateBurstGroupStyle());
            VirtualizingPanel.SetIsVirtualizingWhenGrouping(_grid, true);
            BimwrightStyles.KeepSelectionHighlight(_grid);
            var batchChildRowStyle = new Style(typeof(DataGridRow), _grid.RowStyle);
            var batchChildTrigger = new DataTrigger { Binding = new Binding(nameof(McpCallEntry.IsBatchChild)), Value = true };
            batchChildTrigger.Setters.Add(new Setter(Control.BackgroundProperty, FrozenBrush(0xF8, 0xFA, 0xFC)));
            batchChildRowStyle.Triggers.Add(batchChildTrigger);
            _grid.RowStyle = batchChildRowStyle;
            _grid.LoadingRow += OnLoadingRow;
            _grid.Sorting += OnGridSorting;
            ((INotifyCollectionChanged)_vm.Entries).CollectionChanged += OnEntriesChanged;
            ((INotifyCollectionChanged)_grid.Items).CollectionChanged += OnGridItemsChanged;
            // Pixel units: HistoryChrome.Wheel steps in pixels; the DataGrid default (Item) would turn one notch into ~31 rows.
            VirtualizingPanel.SetScrollUnit(_grid, ScrollUnit.Pixel);
            _grid.PreviewMouseWheel += (s, e) =>
            {
                var viewer = HistoryChrome.FindScrollViewer(_grid);
                if (viewer != null) HistoryChrome.Wheel(viewer, e, 0.5);
            };
            var headerStyle = new Style(typeof(DataGridColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
            headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
            _grid.ColumnHeaderStyle = headerStyle;

            var centerCell = new Style(typeof(TextBlock));
            centerCell.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));

            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "#",
                Binding = new Binding(nameof(DataGridRow.Header))
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1)
                },
                CanUserSort = false,
                Width = new DataGridLength(0.5, DataGridLengthUnitType.Star),
                MinWidth = 40,
                ElementStyle = centerCell
            });
            _colTime = new DataGridTextColumn
            {
                Binding = new Binding("TimeLabel"),
                SortMemberPath = nameof(McpCallEntry.Timestamp),
                Width = new DataGridLength(1.3, DataGridLengthUnitType.Star),
                MinWidth = 96,
                ElementStyle = centerCell
            };
            _grid.Columns.Add(_colTime);
            _colTool = new DataGridTemplateColumn
            {
                SortMemberPath = nameof(McpCallEntry.ToolName),
                Width = new DataGridLength(2.4, DataGridLengthUnitType.Star),
                MinWidth = 120,
                CellTemplate = CreateToolCellTemplate()
            };
            _grid.Columns.Add(_colTool);
            _colKind = new DataGridTextColumn
            {
                Binding = new Binding("ToolName") { Converter = new ActivityKindConverter() },
                Width = new DataGridLength(0.8, DataGridLengthUnitType.Star),
                MinWidth = 64,
                ElementStyle = centerCell
            };
            _grid.Columns.Add(_colKind);
            _colSeconds = new DataGridTextColumn
            {
                Binding = new Binding(".") { Converter = new DurationSecondsConverter() },
                SortMemberPath = nameof(McpCallEntry.DurationMs),
                Width = new DataGridLength(0.7, DataGridLengthUnitType.Star),
                MinWidth = 48,
                ElementStyle = centerCell
            };
            _grid.Columns.Add(_colSeconds);
            // Status: ✓ green / ✗ red / – amber-muted (skipped in batch)
            var statusCell = new Style(typeof(TextBlock));
            statusCell.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
            statusCell.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            statusCell.Setters.Add(new Setter(TextBlock.ForegroundProperty, FrozenBrush(0x38, 0xA1, 0x69)));
            var statusFail = new DataTrigger { Binding = new Binding("Success"), Value = false };
            statusFail.Setters.Add(new Setter(TextBlock.ForegroundProperty, FrozenBrush(0xE5, 0x3E, 0x3E)));
            statusCell.Triggers.Add(statusFail);
            var statusSkipped = new DataTrigger { Binding = new Binding(nameof(McpCallEntry.BatchSkipped)), Value = true };
            statusSkipped.Setters.Add(new Setter(TextBlock.ForegroundProperty, FrozenBrush(0x94, 0xA3, 0xB8)));
            statusCell.Triggers.Add(statusSkipped);
            var statusUnknown = new DataTrigger { Binding = new Binding(nameof(McpCallEntry.BatchOutcomeUnknown)), Value = true };
            statusUnknown.Setters.Add(new Setter(TextBlock.ForegroundProperty, FrozenBrush(0xD9, 0x77, 0x06)));
            statusCell.Triggers.Add(statusUnknown);

            _colStatus = new DataGridTextColumn
            {
                Binding = new Binding(".") { Converter = new BoolToStatusConverter() },
                SortMemberPath = nameof(McpCallEntry.Success),
                Width = new DataGridLength(0.7, DataGridLengthUnitType.Star),
                MinWidth = 56,
                ElementStyle = statusCell
            };
            _grid.Columns.Add(_colStatus);

            // Same inset and 5:6 split as FailureIssuesView, so the grid and detail match the Issues tab.
            var body = new Grid { Margin = new Thickness(8, 0, 8, 0) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star), MinWidth = 360 });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star), MinWidth = 420 });
            _activityGroup = new GroupBox { Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(8), Content = _grid };
            Grid.SetColumn(_activityGroup, 0);
            body.Children.Add(_activityGroup);
            var detailScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            detailScroll.PreviewMouseWheel += (s, e) =>
            {
                if (InnerScrollViewerCanScroll(e.OriginalSource as DependencyObject, detailScroll, e.Delta))
                    return;
                HistoryChrome.Wheel(detailScroll, e, 0.26);
            };
            var sectionHeader = FrozenBrush(0xF6, 0xF8, 0xFA);
            var sectionRule = FrozenBrush(0xD0, 0xD7, 0xDE);
            var sectionLabel = FrozenBrush(0x1E, 0x29, 0x3B);
            var sectionMetaBrush = FrozenBrush(0x64, 0x74, 0x8B);
            CollapsibleSection SectionCard(TextBlock label, Button copy, UIElement sectionBody, Thickness margin, Brush accentBrush)
            {
                label.FontWeight = FontWeights.Bold;
                label.FontSize = 11;
                label.Foreground = sectionLabel;
                label.Margin = new Thickness(0);
                label.VerticalAlignment = VerticalAlignment.Center;

                var meta = new TextBlock
                {
                    FontSize = 10.5,
                    Foreground = sectionMetaBrush,
                    Margin = new Thickness(8, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                var toggle = new Button
                {
                    Content = "\uE70E",
                    Style = (Style)FindResource(BimwrightStyles.IconButtonKey),
                    Width = 22,
                    MinWidth = 22,
                    Height = 22,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                };
                copy.Width = 22;
                copy.MinWidth = 22;
                copy.Height = 22;
                copy.FontSize = 11;
                copy.Margin = new Thickness(0, 0, 4, 0);

                var heading = new DockPanel();
                DockPanel.SetDock(toggle, Dock.Right);
                heading.Children.Add(toggle);
                DockPanel.SetDock(copy, Dock.Right);
                heading.Children.Add(copy);
                DockPanel.SetDock(label, Dock.Left);
                heading.Children.Add(label);
                heading.Children.Add(meta);

                var header = new Border
                {
                    Background = sectionHeader,
                    BorderBrush = sectionRule,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(8, 5, 8, 5),
                    Cursor = Cursors.Hand,
                    Child = heading
                };
                var content = new Border { Padding = new Thickness(8, 7, 8, 8), Child = sectionBody };
                var stack = new StackPanel();
                stack.Children.Add(header);
                stack.Children.Add(content);

                // Bold top + left colored accent with clean rounded top-left corner inside a crisp neutral frame.
                var accentFrame = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = accentBrush,
                    BorderThickness = new Thickness(3, 2.5, 0, 0),
                    CornerRadius = new CornerRadius(5, 4, 0, 4),
                    SnapsToDevicePixels = true,
                    ClipToBounds = true,
                    Child = stack
                };

                var card = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = sectionRule,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    CornerRadius = new CornerRadius(5, 4, 4, 4),
                    SnapsToDevicePixels = true,
                    ClipToBounds = true,
                    Margin = margin,
                    Child = accentFrame
                };
                var section = new CollapsibleSection
                {
                    Card = card,
                    AccentBar = accentFrame,
                    Header = header,
                    Content = content,
                    Toggle = toggle,
                    Label = label,
                    Meta = meta
                };
                toggle.Click += (s, e) => { SetSectionExpanded(section, !section.IsExpanded); e.Handled = true; };
                header.MouseLeftButtonUp += (s, e) =>
                {
                    if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
                    SetSectionExpanded(section, !section.IsExpanded);
                    e.Handled = true;
                };
                return section;
            }

            TextBox CreateSelectableDescriptionBox(Thickness margin) => new TextBox
            {
                IsReadOnly = true,
                IsTabStop = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Margin = margin,
                FontStyle = FontStyles.Italic,
                Foreground = Brushes.Gray,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            _detailPanel = new Grid();
            var sections = new StackPanel();
            _detailPanel.Children.Add(sections);

            _whatName = new TextBlock
            {
                FontWeight = FontWeights.Bold,
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                Cursor = Cursors.Hand
            };
            _whatName.MouseLeftButtonUp += OnWhatNameClicked;
            _whatName.MouseEnter += (s, e) => { if (_selectedEntry != null) _whatName.TextDecorations = TextDecorations.Underline; };
            _whatName.MouseLeave += (s, e) => _whatName.TextDecorations = null;

            _serverBadgeText = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrush(0x00, 0x5A, 0x9E),
                VerticalAlignment = VerticalAlignment.Center
            };
            _serverBadge = new Border
            {
                Background = FrozenBrush(0xE8, 0xF4, 0xFD),
                BorderBrush = FrozenBrush(0x60, 0xA5, 0xFA),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 1, 6, 0),
                VerticalAlignment = VerticalAlignment.Top,
                SnapsToDevicePixels = true,
                Child = _serverBadgeText
            };
            _serverDescBox = CreateSelectableDescriptionBox(new Thickness(-2, 0, 0, 0));
            _serverDescRow = new Grid { Margin = new Thickness(0, 4, 0, 2), Visibility = Visibility.Collapsed };
            _serverDescRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _serverDescRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_serverBadge, 0);
            Grid.SetColumn(_serverDescBox, 1);
            _serverDescRow.Children.Add(_serverBadge);
            _serverDescRow.Children.Add(_serverDescBox);

            _whatDesc = CreateSelectableDescriptionBox(new Thickness(-2, 3, 0, 0));

            _backToBatchButton = new Button
            {
                Style = (Style)FindResource(BimwrightStyles.ToolbarButtonKey),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 4),
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 11,
                Visibility = Visibility.Collapsed
            };
            _backToBatchButton.Click += (s, e) =>
            {
                var parent = _selectedEntry?.BatchParent;
                if (parent != null)
                {
                    _grid.SelectedItem = parent;
                    _grid.ScrollIntoView(parent);
                }
            };

            _warningLabel = new TextBlock { Foreground = Brushes.OrangeRed, FontSize = 11, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var whatBody = new StackPanel();
            whatBody.Children.Add(_backToBatchButton);
            whatBody.Children.Add(_whatName);
            whatBody.Children.Add(_serverDescRow);
            whatBody.Children.Add(_whatDesc);
            whatBody.Children.Add(_warningLabel);
            _whatSection = new TextBlock();
            _copyWhat = CreateCopyButton(() => _whatText);
            _whatCardSection = SectionCard(_whatSection, _copyWhat, whatBody, new Thickness(0, 0, 0, 10), FrozenBrush(0x00, 0x78, 0xD4));
            sections.Children.Add(_whatCardSection.Card);

            _inputContent = new ContentControl();
            _inputSection = new TextBlock();
            _copyInput = CreateCopyButton(() => _inputText);
            _inputCardSection = SectionCard(_inputSection, _copyInput, _inputContent, new Thickness(0, 0, 0, 10), FrozenBrush(0x4F, 0x46, 0xE5));
            _inputCard = _inputCardSection.Card;
            sections.Children.Add(_inputCard);

            _runGrid = new Grid();
            _runGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 76 });
            _runGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _runGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 76 });
            _runGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _runSection = new TextBlock();
            _copyRun = CreateCopyButton(() => _runText);
            _runCardSection = SectionCard(_runSection, _copyRun, _runGrid, new Thickness(0, 0, 0, 10), FrozenBrush(0x47, 0x55, 0x69));
            _runCard = _runCardSection.Card;
            sections.Children.Add(_runCard);

            _outputContainer = new StackPanel();
            _outputSection = new TextBlock();
            _copyOutput = CreateCopyButton(() => _outputText);
            _outputCardSection = SectionCard(_outputSection, _copyOutput, _outputContainer, new Thickness(0), FrozenBrush(0x15, 0x80, 0x3D));
            _outputCard = _outputCardSection.Card;
            sections.Children.Add(_outputCard);
            _rerunButton = new Button
            {
                Style = (Style)FindResource(BimwrightStyles.PrimaryButtonKey),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };
            _rerunButton.Command = _vm.RerunCommand;
            sections.Children.Add(_rerunButton);

            detailScroll.Content = _detailPanel;
            _detailGroup = new GroupBox
            {
                Margin = new Thickness(4, 0, 0, 4),
                Padding = new Thickness(8),
                Content = detailScroll
            };
            Grid.SetColumn(_detailGroup, 1);
            body.Children.Add(_detailGroup);
            Grid.SetRow(body, 1);
            mainGrid.Children.Add(body);

            Content = mainGrid;
            _grid.SetBinding(DataGrid.SelectedItemProperty, new Binding(nameof(ActivityHistoryViewModel.SelectedEntry)) { Source = vm, Mode = BindingMode.TwoWay });
            _searchBox.SetBinding(TextBox.TextProperty, new Binding(nameof(ActivityHistoryViewModel.SearchText)) { Source = vm, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            _filterCombo.SelectedValuePath = _kindCombo.SelectedValuePath = "Tag";
            _filterCombo.SetBinding(ComboBox.SelectedValueProperty, new Binding(nameof(ActivityHistoryViewModel.ResultFilter)) { Source = vm, Mode = BindingMode.TwoWay });
            _kindCombo.SetBinding(ComboBox.SelectedValueProperty, new Binding(nameof(ActivityHistoryViewModel.KindFilter)) { Source = vm, Mode = BindingMode.TwoWay });
            _loadHistoryButton.SetBinding(ContentControl.ContentProperty, new Binding(nameof(ActivityHistoryViewModel.LoadPastLabel)) { Source = vm });
            _rerunButton.SetBinding(ContentControl.ContentProperty, new Binding(nameof(ActivityHistoryViewModel.RerunLabel)) { Source = vm });
            _lastSeenL10nVersion = L.Version;
            ApplyLocalization();
            if (_grid.SelectedItem == null)
                _grid.SelectedItem = _viewSource.View.Cast<object>().FirstOrDefault();
        }

        /// <summary>
        /// Re-apply every localized string after an L.Changed swap: chrome labels,
        /// combo contents (stable Tag survives), the summary column (recomputed
        /// from in-memory ParamsJson/ResultJson), and the open detail pane.
        /// </summary>
        private void ApplyLocalization(bool restoreSelection = false)
        {
            var version = L.Version;
            var localeChanged = version != _lastSeenL10nVersion;
            _lastSeenL10nVersion = version;
            _detailGroup.Header = L.T("history.group.detail");
            _colTime.Header = L.T("history.col.time");
            _colTool.Header = L.T("history.col.tool");
            _colKind.Header = L.T("history.col.kind");
            _colSeconds.Header = L.T("history.col.seconds");
            _colStatus.Header = L.T("history.col.status");
            _searchPrompt.Text = L.T("history.search.placeholder");
            _logsButton.Content = L.T("history.toolbar.openLogs");
            _newSessionButton.Content = L.T("history.toolbar.newSession");
            foreach (ComboBoxItem item in _filterCombo.Items)
                item.Content = L.T(FilterKeys[(string)item.Tag]);
            foreach (ComboBoxItem item in _kindCombo.Items)
                item.Content = L.T(KindKeys[(string)item.Tag]);
            _whatSection.Text = L.T("history.section.what");
            _inputSection.Text = L.T("history.section.input");
            _runSection.Text = L.T("history.section.run");
            _outputSection.Text = L.T("history.section.output");
            LocalizeCopyButton(_copyWhat, _whatSection.Text);
            LocalizeCopyButton(_copyInput, _inputSection.Text);
            LocalizeCopyButton(_copyRun, _runSection.Text);
            LocalizeCopyButton(_copyOutput, _outputSection.Text);
            LocalizeSectionToggle(_whatCardSection);
            LocalizeSectionToggle(_inputCardSection);
            LocalizeSectionToggle(_runCardSection);
            LocalizeSectionToggle(_outputCardSection);
            UpdateWhatModeButton();
            // Regenerating 1000 summaries parses JSON + runs regex — only worth it
            // when the table actually changed, and PreserveSummary entries are skipped.
            if (localeChanged)
            {
                RefreshViewWithGrouping();
            }
            UpdateCommandsHeader();
            // Re-run results live in _outputContainer — a locale swap must not wipe them.
            if (restoreSelection || (!_rerunInProgress && !_detailShowsRerun))
                ShowEntry(_selectedEntry);
            else if (_detailShowsRerun && _vm.RerunError != null)
                RenderRerunError();
            else if (_detailShowsRerun && _vm.RerunOutput != null)
                RenderRerun();
        }

        private DockPanel CreateToolbar()
        {
            var panel = new DockPanel { LastChildFill = false, Margin = new Thickness(8, 6, 8, 6) };
            var toolbarStyle = (Style)FindResource(BimwrightStyles.ToolbarButtonKey);
            var sessionActions = new StackPanel { Orientation = Orientation.Horizontal };

            _logsButton = new Button { Style = toolbarStyle };
            _logsButton.Command = _vm.OpenLogsCommand;
            sessionActions.Children.Add(_logsButton);

            _loadHistoryButton = new Button { Style = toolbarStyle };
            _loadHistoryButton.Command = _vm.LoadPastCommand;
            sessionActions.Children.Add(_loadHistoryButton);

            _newSessionButton = new Button { Style = toolbarStyle };
            _newSessionButton.Command = _vm.NewSessionCommand;
            sessionActions.Children.Add(_newSessionButton);
            DockPanel.SetDock(sessionActions, Dock.Right);
            panel.Children.Add(sessionActions);

            var filters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var searchHost = new Grid { Width = 220, Margin = new Thickness(0, 0, 8, 0) };
            _searchBox = new TextBox
            {
                Height = 28,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0)
            };
            _searchPrompt = new TextBlock
            {
                Style = (Style)BimwrightStyles.Dictionary[BimwrightStyles.PlaceholderTextKey],
                Margin = new Thickness(8, 0, 4, 0)
            };
            _searchBox.TextChanged += (s, e) =>
            {
                _searchPrompt.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            };
            searchHost.Children.Add(_searchBox);
            searchHost.Children.Add(_searchPrompt);
            filters.Children.Add(searchHost);

            // Items carry a stable Tag — display text is localized, filter
            // logic compares the tag, never the translated string.
            _kindCombo = new ComboBox { MinWidth = 110, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
            foreach (var tag in new[] { "all", "read", "write" })
                _kindCombo.Items.Add(new ComboBoxItem { Tag = tag });
            _kindCombo.SelectedIndex = 0;
            filters.Children.Add(_kindCombo);

            _filterCombo = new ComboBox { MinWidth = 120, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
            foreach (var tag in new[] { "all", "success", "failed" })
                _filterCombo.Items.Add(new ComboBoxItem { Tag = tag });
            _filterCombo.SelectedIndex = 0;
            filters.Children.Add(_filterCombo);
            DockPanel.SetDock(filters, Dock.Left);
            panel.Children.Add(filters);
            return panel;
        }

        private bool ParentMatchesOrHasMatchingChild(McpCallEntry parent)
        {
            if (parent == null) return false;
            if (_vm.Matches(parent)) return true;
            if (!_expandedBatches.Contains(parent)) return false;
            var batch = GetBatchSummary(parent);
            return batch != null && batch.Children.Any(_vm.Matches);
        }

        private void OnFilter(object sender, FilterEventArgs e)
        {
            var entry = e.Item as McpCallEntry;
            if (entry == null) { e.Accepted = false; return; }
            if (entry.IsBatchChild)
            {
                var parent = entry.BatchParent;
                e.Accepted = parent != null
                    && ParentMatchesOrHasMatchingChild(parent)
                    && (_vm.Matches(entry) || _vm.Matches(parent));
                return;
            }
            e.Accepted = ParentMatchesOrHasMatchingChild(entry);
        }

        private Button CreateCopyButton(Func<string> text)
        {
            var button = new Button
            {
                Content = "\uE8C8", Style = (Style)FindResource(BimwrightStyles.IconButtonKey),
                VerticalAlignment = VerticalAlignment.Center
            };
            button.Click += (s, e) =>
            {
                var value = text();
                if (string.IsNullOrEmpty(value)) return;
                try
                {
                    Clipboard.SetText(value);
                    HistoryChrome.Guide(button, L.T("settings.footer.copied"));
                }
                catch (System.Runtime.InteropServices.ExternalException ex)
                {
                    HistoryChrome.Guide(button, ex.Message);
                }
            };
            return button;
        }

        private static void LocalizeCopyButton(Button button, string section)
        {
            var label = L.T("failure.copy") + " — " + section;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            HistoryChrome.Guide(button, label);
        }

        private void UpdateCopyButtons()
        {
            _copyWhat.IsEnabled = !string.IsNullOrEmpty(_whatText);
            _copyInput.IsEnabled = !string.IsNullOrEmpty(_inputText);
            _copyRun.IsEnabled = !string.IsNullOrEmpty(_runText);
            _copyOutput.IsEnabled = !string.IsNullOrEmpty(_outputText);
        }

        private static bool IsInsideButton(DependencyObject source)
        {
            while (source != null)
            {
                if (source is Button) return true;
                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }
            return false;
        }

        private static void SetSectionExpanded(CollapsibleSection section, bool expanded)
        {
            if (section == null) return;
            section.IsExpanded = expanded;
            section.Content.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            section.Header.BorderThickness = expanded ? new Thickness(0, 0, 0, 1) : new Thickness(0);
            section.Toggle.Content = expanded ? "\uE70E" : "\uE70D";
            LocalizeSectionToggle(section);
        }

        private static void LocalizeSectionToggle(CollapsibleSection section)
        {
            if (section == null) return;
            var action = L.T(section.IsExpanded ? "failure.group.collapse" : "failure.group.record");
            var label = action + " — " + section.Label.Text;
            System.Windows.Automation.AutomationProperties.SetName(section.Toggle, label);
            HistoryChrome.Guide(section.Toggle, label);
        }

        private void OnWhatNameClicked(object sender, MouseButtonEventArgs e)
        {
            if (_disposed || _selectedEntry == null) return;
            _vm.ShowServerDescription = !_vm.ShowServerDescription;
            e.Handled = true;
        }

        private void UpdateWhatModeButton()
        {
            _serverBadgeText.Text = L.T("history.what.mode.server");
            HistoryChrome.Guide(_whatName, L.T("history.what.mode.tooltip"));
            var serverTip = L.T("history.what.serverTooltip");
            HistoryChrome.Guide(_serverBadge, serverTip);
            HistoryChrome.Guide(_serverDescBox, serverTip);
        }

        private void UpdateWhatDescription(McpCallEntry entry)
        {
            if (entry == null)
            {
                _whatText = null;
                _serverDescRow.Visibility = Visibility.Collapsed;
                _serverDescBox.Text = "";
                _whatDesc.Text = L.T("history.detail.selectPrompt");
                _whatDesc.Visibility = Visibility.Visible;
                UpdateCopyButtons();
                return;
            }

            var pluginDesc = entry.ToolDescription ?? "";
            _whatDesc.Text = pluginDesc;
            _whatDesc.Visibility = string.IsNullOrEmpty(pluginDesc) && _vm.ShowServerDescription
                ? Visibility.Collapsed
                : Visibility.Visible;

            string serverCopy = null;
            if (_vm.ShowServerDescription)
            {
                _serverDescRow.Visibility = Visibility.Visible;
                var serverDesc = _vm.ServerDescription(entry);
                if (!string.IsNullOrWhiteSpace(serverDesc))
                {
                    serverCopy = serverDesc;
                    _serverDescBox.Text = serverDesc;
                }
                else
                {
                    _serverDescBox.Text = L.T("history.what.serverUnavailable");
                }
            }
            else
            {
                _serverDescRow.Visibility = Visibility.Collapsed;
                _serverDescBox.Text = "";
            }

            var sb = new System.Text.StringBuilder(entry.ToolName ?? "");
            if (!string.IsNullOrEmpty(serverCopy))
                sb.AppendLine().Append('[').Append(L.T("history.what.mode.server")).Append("] ").Append(serverCopy);
            if (!string.IsNullOrEmpty(pluginDesc))
                sb.AppendLine().Append(pluginDesc);
            _whatText = sb.ToString();
            UpdateCopyButtons();
        }

        private void RenderRun(McpCallEntry entry)
        {
            _runGrid.Children.Clear();
            _runGrid.RowDefinitions.Clear();
            if (entry == null)
            {
                _runText = null;
                UpdateCopyButtons();
                return;
            }

            var summary = ActivityRunSummary.Build(entry);
            _runText = summary.CopyText;
            var labelBrush = FrozenBrush(0x64, 0x74, 0x8B);
            var valueBrush = FrozenBrush(0x1E, 0x29, 0x3B);
            var okBrush = FrozenBrush(0x2F, 0x85, 0x5A);
            var errorBrush = FrozenBrush(0xC5, 0x30, 0x30);
            var reviewBrush = FrozenBrush(0x9A, 0x34, 0x12);

            for (var i = 0; i < summary.Fields.Count; i++)
            {
                var field = summary.Fields[i];
                var row = i / 2;
                var colPair = i % 2;
                if (colPair == 0)
                    _runGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var topMargin = row == 0 ? 0 : 5;
                var leftLabelMargin = colPair == 1 ? 16 : 0;

                var labelBlock = new TextBlock
                {
                    Text = field.Label,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = labelBrush,
                    Margin = new Thickness(leftLabelMargin, topMargin, 8, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetRow(labelBlock, row);
                Grid.SetColumn(labelBlock, colPair * 2);
                _runGrid.Children.Add(labelBlock);

                var brush = field.Tone == UiTone.Error
                    ? errorBrush
                    : field.Tone == UiTone.Review
                        ? reviewBrush
                        : field.Emphasize ? okBrush : valueBrush;

                var valueBlock = new TextBlock
                {
                    Text = SoftWrap(field.Value),
                    FontSize = 11.5,
                    FontWeight = field.Emphasize ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = brush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, topMargin, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                if (!string.IsNullOrEmpty(field.Tooltip))
                {
                    HistoryChrome.Guide(labelBlock, field.Tooltip);
                    HistoryChrome.Guide(valueBlock, field.Tooltip);
                }
                Grid.SetRow(valueBlock, row);
                Grid.SetColumn(valueBlock, colPair * 2 + 1);
                _runGrid.Children.Add(valueBlock);
            }
            _runCardSection.AccentBar.BorderBrush = entry.BatchSkipped || entry.BatchOutcomeUnknown
                ? FrozenBrush(0xD9, 0x77, 0x06)
                : entry.Success ? FrozenBrush(0x47, 0x55, 0x69) : FrozenBrush(0xC5, 0x30, 0x30);
            var runMetaStatus = entry.BatchOutcomeUnknown
                ? "? " + L.T("history.batch.outcomeUnknown")
                : entry.BatchSkipped
                    ? "– " + L.T("history.batch.skipped")
                    : entry.Success ? "✓ " + L.T("history.footer.ok") : "✗ " + L.T("history.footer.fail");
            var runMetaParts = new List<string> { runMetaStatus };
            if (!entry.IsBatchChild)
                runMetaParts.Add(ActivityRunSummary.FormatDuration(entry.DurationMs));
            runMetaParts.Add(summary.TokensCompact);
            _runCardSection.Meta.Text = string.Join(" · ", runMetaParts);
            UpdateCopyButtons();
        }

        private void ShowEntry(McpCallEntry entry)
        {
            _detailShowsRerun = false;
            _inputText = entry == null ? null :
                entry.ToolName == "send_code_to_revit" && !string.IsNullOrEmpty(entry.CodeSnippet)
                    ? entry.CodeSnippet : entry.ParamsJson;
            _outputText = entry == null ? null : entry.Success ? entry.ResultJson : entry.ErrorMessage;
            if (entry == null)
            {
                _whatName.Text = "";
                _whatCardSection.Meta.Text = "";
                _inputCardSection.Meta.Text = "";
                _runCardSection.Meta.Text = "";
                _outputCardSection.Meta.Text = "";
                _backToBatchButton.Visibility = Visibility.Collapsed;
                UpdateWhatDescription(null);
                _warningLabel.Visibility = Visibility.Collapsed;
                _inputContent.Content = null;
                RenderRun(null);
                _outputContainer.Children.Clear();
                _inputCard.Visibility = Visibility.Collapsed;
                _runCard.Visibility = Visibility.Collapsed;
                _outputCard.Visibility = Visibility.Collapsed;
                return;
            }

            _inputCard.Visibility = Visibility.Visible;
            _runCard.Visibility = Visibility.Visible;
            _outputCard.Visibility = Visibility.Visible;

            // WHAT
            _whatName.Text = SoftWrap(entry.ToolName);
            var entryKind = ToolActivityClassifier.Classify(entry.ToolName);
            var whatMeta = L.T(entryKind == ToolActivityKind.Write ? "history.kind.write" : "history.kind.read");
            if (entry.IsBatchChild)
            {
                var label = _rowNumberLabels.TryGetValue(entry, out var rowLabel) ? rowLabel : "#" + entry.BatchChildIndex;
                whatMeta += " · " + L.T("history.batch.childTag", ("index", label));
                _backToBatchButton.Content = "← " + L.T("history.batch.backToParent");
                _backToBatchButton.Visibility = Visibility.Visible;
            }
            else
            {
                _backToBatchButton.Visibility = Visibility.Collapsed;
            }
            _whatCardSection.Meta.Text = whatMeta;
            UpdateWhatDescription(entry);
            _warningLabel.Foreground = Brushes.OrangeRed;
            if (entry.IsBatchChild)
            {
                _warningLabel.Text = SoftWrap(L.T("history.batch.childNote"));
                _warningLabel.Foreground = FrozenBrush(0x64, 0x74, 0x8B);
                _warningLabel.Visibility = Visibility.Visible;
            }
            else if (entry.IsHistorical)
            {
                _warningLabel.Text = SoftWrap(L.T("history.detail.historicalNote"));
                _warningLabel.Foreground = Brushes.Gray;
                _warningLabel.Visibility = Visibility.Visible;
            }
            else if (entry.Script != null)
            {
                _warningLabel.Text = SoftWrap(L.T("script.history.freshInputs"));
                _warningLabel.Visibility = Visibility.Visible;
            }
            else if (entry.ToolName == "send_code_to_revit" && string.IsNullOrEmpty(entry.CodeSnippet))
            {
                _warningLabel.Text = SoftWrap(_vm.CanRerun(entry)
                    ? L.T("security.send_code.journal_redacted_rerun")
                    : L.T("security.send_code.redacted_no_rerun"));
                _warningLabel.Visibility = Visibility.Visible;
            }
            else if (entry.ParamsTruncated)
            {
                _warningLabel.Text = SoftWrap(L.T("security.send_code.params_truncated"));
                _warningLabel.Visibility = Visibility.Visible;
            }
            else if (entry.ToolName == "send_code_to_revit")
            {
                _warningLabel.Text = SoftWrap(L.T("security.send_code.execute_warning"));
                _warningLabel.Visibility = Visibility.Visible;
            }
            else
            {
                _warningLabel.Visibility = Visibility.Collapsed;
            }

            // INPUT
            _inputContent.Content = BuildInputControl(entry);

            // RUN
            RenderRun(entry);

            // OUTPUT
            _outputContainer.Children.Clear();
            FormatOutput(entry, _outputContainer);
            UpdateOutputCardChrome(entry);
        }

        private void UpdateOutputCardChrome(McpCallEntry entry)
        {
            if (entry == null) return;
            _outputCardSection.AccentBar.BorderBrush = entry.BatchSkipped || entry.BatchOutcomeUnknown
                ? FrozenBrush(0xD9, 0x77, 0x06)
                : entry.Success ? FrozenBrush(0x15, 0x80, 0x3D) : FrozenBrush(0xC5, 0x30, 0x30);

            if (entry.BatchOutcomeUnknown)
            {
                _outputCardSection.Meta.Text = L.T("history.batch.outcomeUnknown");
                return;
            }
            if (entry.BatchSkipped)
            {
                _outputCardSection.Meta.Text = L.T("history.batch.skipped");
                return;
            }
            if (!entry.Success)
            {
                _outputCardSection.Meta.Text = L.T("history.footer.fail");
                return;
            }
            if (string.IsNullOrEmpty(entry.ResultJson))
            {
                _outputCardSection.Meta.Text = L.T("history.output.noOutput");
                return;
            }
            var spill = ActivityCodeFormatter.TryParseSpillReceipt(entry.ResultJson, entry.OutputSpilled, entry.SpillPath);
            if (spill != null)
            {
                var fmt = string.IsNullOrWhiteSpace(spill.Format) ? "file" : spill.Format.ToUpperInvariant();
                _outputCardSection.Meta.Text = L.T("history.run.spilled") + " · " + fmt;
                return;
            }
            var tabular = ActivityCodeFormatter.TryFindTabularArray(entry.ResultJson);
            if (tabular != null)
            {
                _outputCardSection.Meta.Text = $"{tabular.ArrayKey}: {tabular.Rows.Count}";
                return;
            }
            try
            {
                var token = JToken.Parse(entry.ResultJson);
                if (token is JObject obj)
                    _outputCardSection.Meta.Text = "JSON · " + L.T("history.output.fieldsCount", ("count", obj.Count));
                else if (token is JArray arr)
                    _outputCardSection.Meta.Text = "JSON · " + L.T("history.output.itemsCount", ("count", arr.Count));
                else
                    _outputCardSection.Meta.Text = "JSON";
            }
            catch
            {
                _outputCardSection.Meta.Text = entry.OutputTruncated ? "Text · " + L.T("history.run.truncated") : "Text";
            }
        }

        internal UIElement BuildInputControl(McpCallEntry entry)
        {
            if (entry == null) return null;

            // 1. C# code view for send_code_to_revit
            if (entry.ToolName == "send_code_to_revit" && !string.IsNullOrEmpty(entry.CodeSnippet))
            {
                var doc = ActivityCodeFormatter.FormatCSharp(entry.CodeSnippet, entry.ParamsJson);
                _inputCardSection.Meta.Text = "C# · " + L.T("history.input.codeLines", ("lines", doc.Lines.Count));
                var codeView = RenderCodeDocument(doc, maxHeight: doc.Lines.Count > 15 ? 300 : 250);
                if (doc.Lines.Count > 15)
                {
                    return new Expander
                    {
                        Header = L.T("history.input.codeLines", ("lines", doc.Lines.Count)),
                        IsExpanded = false,
                        Content = codeView
                    };
                }
                return codeView;
            }

            // 2. SQL code view (kept ready for future SQL / SQLite tools)
            if (HasLongSqlParameter(entry.ParamsJson))
            {
                var doc = ActivityCodeFormatter.FormatSql(entry.ParamsJson);
                _inputCardSection.Meta.Text = "SQL · " + L.T("history.input.codeLines", ("lines", doc.Lines.Count));
                return RenderCodeDocument(doc, maxHeight: 220);
            }

            // 3. Batch call view (clickable sub-commands + call overview)
            if (ActivityBatchInspector.IsBatchCall(entry) && !entry.ParamsTruncated)
            {
                var batch = GetBatchSummary(entry);
                if (batch != null)
                {
                    _inputCardSection.Meta.Text = L.T("history.batch.summary", ("count", batch.TotalCommands))
                        + (batch.RolledBack ? " · " + L.T("history.batch.rolledBack") : "");
                    return BuildBatchInputControl(entry, batch);
                }
            }

            // 4. Typed function-call code view (schema + payload, including run_baked_tool)
            var schemaJson = _vm.ParametersSchema(entry.ToolName);
            var model = ActivityInputInspector.Inspect(schemaJson, entry.ParamsJson, entry.ParamsTruncated);

            string bakedSchema = null;
            if (string.Equals(entry.ToolName, "run_baked_tool", StringComparison.OrdinalIgnoreCase) && !model.ParseFailed)
            {
                var bakedName = model.Parameters
                    .FirstOrDefault(p => p.Name == "name" && p.State == ActivityInputValueState.Passed)?
                    .ValueDisplay?.Trim('"');
                if (!string.IsNullOrWhiteSpace(bakedName))
                    bakedSchema = _vm.ParametersSchema(bakedName);
            }

            var noInputComment = model.TakesNoInput
                ? L.T("history.input.noInputNeeded")
                : L.T("history.input.noParams");
            var defaultsDivider = L.T("history.input.defaultsDivider");
            var callDoc = ActivityCodeFormatter.FormatToolCall(entry.ToolName, model, noInputComment, defaultsDivider, bakedSchema);

            _inputCardSection.Meta.Text = BuildInputHeaderMeta(entry, callDoc.EffectiveModel ?? model, callDoc.LanguageBadge);
            return RenderCodeDocument(callDoc, maxHeight: 280);
        }

        private string BuildInputHeaderMeta(McpCallEntry entry, ActivityInputModel model, string languageBadge)
        {
            var parts = new List<string>();
            if (string.Equals(languageBadge, "Baked", StringComparison.Ordinal))
                parts.Add("Baked");
            if (model.TakesNoInput && model.Parameters.Count == 0 && !model.ParseFailed)
            {
                parts.Add(L.T("history.input.noInputShort"));
                return string.Join(" · ", parts);
            }
            if (model.PassedCount > 0) parts.Add(L.T("history.input.summaryPassed", ("count", model.PassedCount)));
            if (model.DefaultCount > 0) parts.Add(L.T("history.input.summaryDefault", ("count", model.DefaultCount)));
            if (model.OmittedCount > 0) parts.Add(L.T("history.input.summaryOmitted", ("count", model.OmittedCount)));
            if (model.ParamsTruncated) parts.Add(L.T("history.run.truncated"));
            if (parts.Count == 0) parts.Add(L.T("history.input.noParams"));
            return string.Join(" · ", parts);
        }

        private UIElement BuildBatchInputControl(McpCallEntry parent, ActivityBatchSummary batch)
        {
            var root = new StackPanel();
            var doc = ActivityCodeFormatter.FormatBatchCall(batch);
            root.Children.Add(RenderCodeDocument(doc, maxHeight: 220));

            var chipsLabel = new TextBlock
            {
                Text = L.T("history.batch.inspectSubcommands"),
                FontSize = 10.5,
                Foreground = FrozenBrush(0x64, 0x74, 0x8B),
                Margin = new Thickness(0, 7, 0, 4)
            };
            root.Children.Add(chipsLabel);

            var chips = new WrapPanel { Orientation = Orientation.Horizontal };
            if (!_rowNumberLabels.ContainsKey(parent)) RebuildRowNumberLabels();
            var parentRowNum = _rowNumberLabels.TryGetValue(parent, out var num) ? num : parent.Index.ToString(CultureInfo.InvariantCulture);
            for (var i = 0; i < batch.Children.Count; i++)
            {
                var child = batch.Children[i];
                var statusGlyph = child.BatchOutcomeUnknown ? "?" : child.BatchSkipped ? "–" : child.Success ? "✓" : "✗";
                var statusBrush = child.BatchOutcomeUnknown
                    ? FrozenBrush(0xD9, 0x77, 0x06)
                    : child.BatchSkipped
                        ? FrozenBrush(0x94, 0xA3, 0xB8)
                        : child.Success ? FrozenBrush(0x2F, 0x85, 0x5A) : FrozenBrush(0xC5, 0x30, 0x30);

                var btnContent = new StackPanel { Orientation = Orientation.Horizontal };
                btnContent.Children.Add(new TextBlock
                {
                    Text = $"{parentRowNum}.{child.BatchChildIndex} ",
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = FrozenBrush(0x4F, 0x46, 0xE5),
                    VerticalAlignment = VerticalAlignment.Center
                });
                btnContent.Children.Add(new TextBlock
                {
                    Text = child.ToolName + " ",
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10.5,
                    Foreground = FrozenBrush(0x1E, 0x29, 0x3B),
                    VerticalAlignment = VerticalAlignment.Center
                });
                btnContent.Children.Add(new TextBlock
                {
                    Text = statusGlyph,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = statusBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });

                var chip = new Button
                {
                    Content = btnContent,
                    Style = CreateFlatChipButtonStyle(),
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(0, 0, 5, 5),
                    Background = FrozenBrush(0xF8, 0xFA, 0xFC),
                    BorderBrush = FrozenBrush(0xCB, 0xD5, 0xE1),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                var targetChild = child;
                chip.Click += (s, e) => SelectBatchChild(parent, targetChild);
                chips.Children.Add(chip);
            }
            root.Children.Add(chips);
            return root;
        }

        private static bool HasLongSqlParameter(string paramsJson)
        {
            if (string.IsNullOrWhiteSpace(paramsJson)) return false;
            try
            {
                var obj = JObject.Parse(paramsJson);
                var sql = obj["sql"];
                return sql != null && sql.Type == JTokenType.String && (sql.Value<string>()?.Length ?? 0) > 40;
            }
            catch
            {
                return false;
            }
        }

        private static FrameworkElement RenderCodeDocument(
            FormattedCodeDocument formatted,
            double maxHeight,
            Brush background = null,
            Brush borderBrush = null)
        {
            var mono = new FontFamily("Consolas");
            const double fontSize = 11.5;
            const double lineHeight = 17.5;

            var flow = new FlowDocument
            {
                FontFamily = mono,
                FontSize = fontSize,
                PagePadding = new Thickness(0),
                LineHeight = lineHeight
            };

            double maxVisualWidth = 320;
            for (var i = 0; i < formatted.Lines.Count; i++)
            {
                var line = formatted.Lines[i];
                var lineWidth = EstimateVisualLineWidth(line.PlainText);
                if (lineWidth > maxVisualWidth) maxVisualWidth = lineWidth;

                var para = new Paragraph
                {
                    Margin = new Thickness(0),
                    LineHeight = lineHeight,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                };
                if (line.Spans.Count == 0)
                {
                    para.Inlines.Add(new Run(string.Empty));
                }
                else
                {
                    for (var s = 0; s < line.Spans.Count; s++)
                    {
                        var span = line.Spans[s];
                        var run = new Run(span.Text)
                        {
                            Foreground = BrushForToken(span.Kind),
                            FontWeight = span.Bold ? FontWeights.SemiBold : FontWeights.Normal
                        };
                        if (span.Kind == CodeTokenKind.Comment)
                            run.FontStyle = FontStyles.Italic;
                        para.Inlines.Add(run);
                    }
                }
                flow.Blocks.Add(para);
            }

            // Wrap unparsed raw fallback lines to viewport; keep non-wrapping bounded width for code/gutter alignment.
            flow.PageWidth = formatted.AllowWrap && !formatted.ShowLineNumbers
                ? double.NaN
                : Math.Min(16000, Math.Max(420, maxVisualWidth + 48));

            var rtb = new RichTextBox
            {
                Document = flow,
                IsReadOnly = true,
                IsDocumentEnabled = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                FontFamily = mono,
                FontSize = fontSize
            };

            UIElement inner;
            if (formatted.ShowLineNumbers)
            {
                var gutterSb = new System.Text.StringBuilder();
                for (var i = 0; i < formatted.Lines.Count; i++)
                {
                    if (i > 0) gutterSb.Append('\n');
                    gutterSb.Append((i + 1).ToString(CultureInfo.InvariantCulture));
                }
                var gutter = new Border
                {
                    Background = FrozenBrush(0xF1, 0xF5, 0xF9),
                    BorderBrush = FrozenBrush(0xE2, 0xE8, 0xF0),
                    BorderThickness = new Thickness(0, 0, 1, 0),
                    Padding = new Thickness(8, 6, 8, 6),
                    Child = new TextBlock
                    {
                        Text = gutterSb.ToString(),
                        FontFamily = mono,
                        FontSize = fontSize,
                        LineHeight = lineHeight,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        Foreground = FrozenBrush(0x94, 0xA3, 0xB8),
                        TextAlignment = TextAlignment.Right,
                        IsHitTestVisible = false
                    }
                };
                var codeGrid = new Grid();
                codeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                codeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(gutter, 0);
                Grid.SetColumn(rtb, 1);
                codeGrid.Children.Add(gutter);
                codeGrid.Children.Add(rtb);
                inner = codeGrid;
            }
            else
            {
                inner = rtb;
            }

            var scroller = new ScrollViewer
            {
                Content = inner,
                MaxHeight = maxHeight,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                CanContentScroll = false
            };

            return new Border
            {
                Background = background ?? FrozenBrush(0xFA, 0xFB, 0xFC),
                BorderBrush = borderBrush ?? FrozenBrush(0xD0, 0xD7, 0xDE),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                SnapsToDevicePixels = true,
                Child = scroller
            };
        }

        private static SolidColorBrush BrushForToken(CodeTokenKind kind)
        {
            switch (kind)
            {
                case CodeTokenKind.Keyword: return FrozenBrush(0x05, 0x50, 0xAE);      // IDE blue
                case CodeTokenKind.TypeName: return FrozenBrush(0x0F, 0x76, 0x6E);     // teal
                case CodeTokenKind.FunctionName: return FrozenBrush(0x66, 0x39, 0xBA); // purple
                case CodeTokenKind.ParamName: return FrozenBrush(0x0F, 0x17, 0x2A);    // dark slate
                case CodeTokenKind.String: return FrozenBrush(0xA3, 0x15, 0x15);       // rust red
                case CodeTokenKind.Number: return FrozenBrush(0x09, 0x69, 0xDA);       // cobalt
                case CodeTokenKind.Comment: return FrozenBrush(0x57, 0x7A, 0x5B);      // muted IDE green
                case CodeTokenKind.Punctuation: return FrozenBrush(0x47, 0x55, 0x69);  // slate
                case CodeTokenKind.Muted: return FrozenBrush(0x94, 0xA3, 0xB8);        // light slate
                case CodeTokenKind.MutedParam: return FrozenBrush(0x64, 0x74, 0x8B);   // medium-muted slate
                case CodeTokenKind.RequiredMark: return FrozenBrush(0xC5, 0x30, 0x30); // crimson
                case CodeTokenKind.ExtraMark: return FrozenBrush(0xB4, 0x53, 0x09);    // amber
                default: return FrozenBrush(0x1E, 0x29, 0x3B);
            }
        }

        internal void FormatOutput(McpCallEntry entry, StackPanel container)
        {
            if (entry == null) return;

            // 1. Batch child whose outcome is unknown (parent batch output was spilled or truncated)
            if (entry.BatchOutcomeUnknown)
            {
                var unknownDoc = new FormattedCodeDocument("Info", showLineNumbers: false, new[]
                {
                    new CodeLine(new[] { new CodeSpan("// " + L.T("history.batch.outcomeUnknownNote"), CodeTokenKind.Muted) })
                }, allowWrap: true);
                container.Children.Add(RenderCodeDocument(unknownDoc, maxHeight: 120));
                return;
            }

            // 2. Skipped batch sub-command (neutral, never alarming red)
            if (entry.BatchSkipped)
            {
                var skippedDoc = new FormattedCodeDocument("Info", showLineNumbers: false, new[]
                {
                    new CodeLine(new[] { new CodeSpan("// " + (entry.ErrorMessage ?? L.T("history.batch.skipped")), CodeTokenKind.Muted) })
                }, allowWrap: true);
                container.Children.Add(RenderCodeDocument(skippedDoc, maxHeight: 100));
                return;
            }

            // 3. Error output (selectable rose-tinted code box + optional structured error payload below)
            if (!entry.Success)
            {
                var errDoc = ActivityCodeFormatter.FormatErrorDocument(entry.ErrorMessage ?? L.T("history.output.unknownError"));
                container.Children.Add(RenderCodeDocument(
                    errDoc,
                    maxHeight: 200,
                    background: FrozenBrush(0xFE, 0xF2, 0xF2),
                    borderBrush: FrozenBrush(0xFE, 0xCA, 0xCA)));

                if (!string.IsNullOrWhiteSpace(entry.ResultJson))
                {
                    container.Children.Add(new TextBlock
                    {
                        Text = L.T("history.output.errorPayload"),
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = FrozenBrush(0x64, 0x74, 0x8B),
                        Margin = new Thickness(0, 8, 0, 4)
                    });
                    AppendSuccessPayload(entry.ResultJson, entry.OutputTruncated, entry.OutputSpilled, entry.SpillPath, container);
                }
                return;
            }

            if (string.IsNullOrEmpty(entry.ResultJson))
            {
                var emptyDoc = new FormattedCodeDocument("JSON", showLineNumbers: false, new[]
                {
                    new CodeLine(new[] { new CodeSpan("// " + L.T("history.output.noOutput"), CodeTokenKind.Muted) })
                });
                container.Children.Add(RenderCodeDocument(emptyDoc, maxHeight: 80));
                return;
            }

            AppendSuccessPayload(entry.ResultJson, entry.OutputTruncated, entry.OutputSpilled, entry.SpillPath, container);
        }

        private void AppendSuccessPayload(string resultJson, bool outputTruncated, bool outputSpilled, string spillPath, StackPanel container)
        {
            // 4. Spilled file receipt banner + inline JSON envelope
            var spill = ActivityCodeFormatter.TryParseSpillReceipt(resultJson, outputSpilled, spillPath);
            if (spill != null)
            {
                container.Children.Add(BuildSpillBanner(spill));
                var spillDoc = ActivityCodeFormatter.FormatJsonOutput(resultJson, outputTruncated, L.T("history.output.truncatedNote"));
                var codeBox = RenderCodeDocument(spillDoc, maxHeight: 220);
                codeBox.Margin = new Thickness(0, 6, 0, 0);
                container.Children.Add(codeBox);
                return;
            }

            // 5. Tabular array result with metadata bar + Table / JSON toggle
            var tabular = ActivityCodeFormatter.TryFindTabularArray(resultJson);
            if (tabular != null)
            {
                container.Children.Add(BuildTabularOutputView(tabular, resultJson, outputTruncated));
                return;
            }

            // 6. General JSON / raw output in unified syntax-highlighted code view
            var jsonDoc = ActivityCodeFormatter.FormatJsonOutput(resultJson, outputTruncated, L.T("history.output.truncatedNote"));
            container.Children.Add(RenderCodeDocument(jsonDoc, maxHeight: 260));
        }

        private FrameworkElement BuildSpillBanner(ActivityCodeFormatter.SpillReceiptInfo spill)
        {
            var banner = new Border
            {
                Background = FrozenBrush(0xFF, 0xFB, 0xEB),
                BorderBrush = FrozenBrush(0xFD, 0xE6, 0x8A),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8, 6, 8, 6),
                SnapsToDevicePixels = true
            };

            var stack = new StackPanel();
            var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

            var copyPathBtn = new Button
            {
                Content = L.T("history.output.copyPath"),
                Style = CreateFlatChipButtonStyle(),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(6, 0, 0, 0),
                FontSize = 10.5,
                Background = Brushes.White,
                BorderBrush = FrozenBrush(0xD9, 0x77, 0x06),
                BorderThickness = new Thickness(1),
                Foreground = FrozenBrush(0x92, 0x40, 0x0E),
                Cursor = Cursors.Hand
            };
            copyPathBtn.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(spill.DisplayPath);
                    HistoryChrome.Guide(copyPathBtn, L.T("settings.footer.copied"));
                }
                catch { }
            };
            DockPanel.SetDock(copyPathBtn, Dock.Right);
            topRow.Children.Add(copyPathBtn);

            if (!string.IsNullOrEmpty(spill.TrustedPath) && System.IO.File.Exists(spill.TrustedPath))
            {
                var trustedPath = spill.TrustedPath;
                var openBtn = new Button
                {
                    Content = L.T("history.output.openFolder"),
                    Style = CreateFlatChipButtonStyle(),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(6, 0, 0, 0),
                    FontSize = 10.5,
                    Background = Brushes.White,
                    BorderBrush = FrozenBrush(0xCB, 0xD5, 0xE1),
                    BorderThickness = new Thickness(1),
                    Foreground = FrozenBrush(0x1E, 0x29, 0x3B),
                    Cursor = Cursors.Hand
                };
                openBtn.Click += (s, e) =>
                {
                    try
                    {
                        var dir = System.IO.Path.GetDirectoryName(trustedPath);
                        if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
                    }
                    catch { }
                };
                DockPanel.SetDock(openBtn, Dock.Right);
                topRow.Children.Add(openBtn);
            }

            var metaParts = new List<string> { L.T("history.output.spilledBanner") };
            if (!string.IsNullOrWhiteSpace(spill.Format)) metaParts.Add(spill.Format.ToUpperInvariant());
            if (spill.OriginalBytes.HasValue)
                metaParts.Add(ActivityRunSummary.FormatBytes(spill.OriginalBytes.Value) + " (~" + ActivityRunSummary.FormatTokens(ActivityRunSummary.EstimateTokens(spill.OriginalBytes.Value)) + " tok)");
            topRow.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", metaParts),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrush(0x92, 0x40, 0x0E),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(topRow);

            stack.Children.Add(new TextBox
            {
                Text = spill.DisplayPath,
                IsReadOnly = true,
                IsTabStop = false,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = FrozenBrush(0x78, 0x35, 0x0F),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                TextWrapping = TextWrapping.Wrap
            });

            banner.Child = stack;
            return banner;
        }

        private FrameworkElement BuildTabularOutputView(
            ActivityCodeFormatter.TabularOutputInfo tabular,
            string rawJson,
            bool outputTruncated)
        {
            var root = new StackPanel();
            var headerRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

            var modeHost = new ContentControl();
            var showingTable = true;
            var tableContent = BuildOutputTableElement(tabular);
            FrameworkElement jsonContent = null;

            var tableBtn = new Button
            {
                Content = L.T("history.output.viewTable"),
                Style = CreateFlatChipButtonStyle(),
                Padding = new Thickness(7, 2, 7, 2),
                FontSize = 10.5,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            var jsonBtn = new Button
            {
                Content = L.T("history.output.viewJson"),
                Style = CreateFlatChipButtonStyle(),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(4, 0, 0, 0),
                FontSize = 10.5,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };

            void SyncToggleVisuals()
            {
                var activeBg = FrozenBrush(0xEF, 0xF6, 0xFF);
                var activeBorder = FrozenBrush(0x3B, 0x82, 0xF6);
                var activeFg = FrozenBrush(0x1D, 0x4E, 0xD8);
                var idleBg = FrozenBrush(0xF8, 0xFA, 0xFC);
                var idleBorder = FrozenBrush(0xCB, 0xD5, 0xE1);
                var idleFg = FrozenBrush(0x47, 0x55, 0x69);

                tableBtn.Background = showingTable ? activeBg : idleBg;
                tableBtn.BorderBrush = showingTable ? activeBorder : idleBorder;
                tableBtn.Foreground = showingTable ? activeFg : idleFg;
                tableBtn.FontWeight = showingTable ? FontWeights.SemiBold : FontWeights.Normal;

                jsonBtn.Background = !showingTable ? activeBg : idleBg;
                jsonBtn.BorderBrush = !showingTable ? activeBorder : idleBorder;
                jsonBtn.Foreground = !showingTable ? activeFg : idleFg;
                jsonBtn.FontWeight = !showingTable ? FontWeights.SemiBold : FontWeights.Normal;
            }

            tableBtn.Click += (s, e) =>
            {
                showingTable = true;
                modeHost.Content = tableContent;
                SyncToggleVisuals();
            };
            jsonBtn.Click += (s, e) =>
            {
                showingTable = false;
                if (jsonContent == null)
                {
                    var doc = ActivityCodeFormatter.FormatJsonOutput(rawJson, outputTruncated, L.T("history.output.truncatedNote"));
                    jsonContent = RenderCodeDocument(doc, maxHeight: 260);
                }
                modeHost.Content = jsonContent;
                SyncToggleVisuals();
            };

            var toggleGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            toggleGroup.Children.Add(tableBtn);
            toggleGroup.Children.Add(jsonBtn);
            DockPanel.SetDock(toggleGroup, Dock.Right);
            headerRow.Children.Add(toggleGroup);

            // Metadata summary strip (totalFound, returned, hasMore, rolledBack...)
            var metaWrap = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var keyBrush = FrozenBrush(0x64, 0x74, 0x8B);
            var valBrush = FrozenBrush(0x0F, 0x17, 0x2A);
            for (var i = 0; i < tabular.Metadata.Count; i++)
            {
                var item = tabular.Metadata[i];
                var chip = new Border
                {
                    Background = FrozenBrush(0xF8, 0xFA, 0xFC),
                    BorderBrush = FrozenBrush(0xE2, 0xE8, 0xF0),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 2),
                    Margin = new Thickness(0, 0, 5, 3),
                    Child = new TextBlock
                    {
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 10.5,
                        Inlines =
                        {
                            new Run(item.Key + ": ") { Foreground = keyBrush },
                            new Run(item.Value) { Foreground = valBrush, FontWeight = FontWeights.SemiBold }
                        }
                    }
                };
                metaWrap.Children.Add(chip);
            }
            if (tabular.Metadata.Count == 0)
            {
                metaWrap.Children.Add(new TextBlock
                {
                    Text = $"{tabular.ArrayKey} ({tabular.Rows.Count})",
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10.5,
                    Foreground = keyBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            headerRow.Children.Add(metaWrap);

            SyncToggleVisuals();
            modeHost.Content = tableContent;
            root.Children.Add(headerRow);
            root.Children.Add(modeHost);
            return root;
        }

        private static FrameworkElement BuildOutputTableElement(ActivityCodeFormatter.TabularOutputInfo tabular)
        {
            var stack = new StackPanel();
            var rows = tabular.Rows;
            var tableGrid = new DataGrid
            {
                IsReadOnly = true,
                AutoGenerateColumns = false,
                MaxHeight = 210,
                FontSize = 11,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = FrozenBrush(0xE2, 0xE8, 0xF0),
                BorderBrush = FrozenBrush(0xD0, 0xD7, 0xDE),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                RowBackground = Brushes.White,
                AlternatingRowBackground = FrozenBrush(0xFA, 0xFB, 0xFC),
                CanUserResizeColumns = true,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            var colHeaderStyle = new Style(typeof(DataGridColumnHeader));
            colHeaderStyle.Setters.Add(new Setter(Control.BackgroundProperty, FrozenBrush(0xF6, 0xF8, 0xFA)));
            colHeaderStyle.Setters.Add(new Setter(Control.ForegroundProperty, FrozenBrush(0x47, 0x55, 0x69)));
            colHeaderStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            colHeaderStyle.Setters.Add(new Setter(Control.FontSizeProperty, 11.0));
            colHeaderStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 4, 6, 4)));
            colHeaderStyle.Setters.Add(new Setter(Control.BorderBrushProperty, FrozenBrush(0xE2, 0xE8, 0xF0)));
            colHeaderStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            tableGrid.ColumnHeaderStyle = colHeaderStyle;

            // Collect union of keys across the displayed rows so sparse objects (like batch results ok/data/error) show every column.
            var maxRows = Math.Min(rows.Count, 12);
            var colNames = new List<string>();
            var seenCols = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < maxRows; i++)
            {
                if (!(rows[i] is JObject r)) continue;
                foreach (var prop in r.Properties())
                {
                    if (seenCols.Add(prop.Name))
                        colNames.Add(prop.Name);
                }
            }

            foreach (var colName in colNames)
            {
                var keyConverter = new DictionaryKeyConverter(colName);
                var binding = new Binding(".") { Converter = keyConverter };
                var column = new DataGridTextColumn
                {
                    Header = new TextBlock { Text = colName },
                    Binding = binding,
                    MaxWidth = 240
                };
                var cellStyle = new Style(typeof(TextBlock));
                cellStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new FontFamily("Consolas")));
                cellStyle.Setters.Add(new Setter(TextBlock.FontSizeProperty, 11.0));
                cellStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, FrozenBrush(0x1E, 0x29, 0x3B)));
                cellStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(4, 2, 4, 2)));
                cellStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
                cellStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(".") { Converter = keyConverter }));
                column.ElementStyle = cellStyle;
                tableGrid.Columns.Add(column);
            }

            var items = new List<Dictionary<string, string>>(maxRows);
            for (var i = 0; i < maxRows; i++)
            {
                if (!(rows[i] is JObject row)) continue;
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var colName in colNames)
                {
                    var val = row[colName];
                    if (val == null || val.Type == JTokenType.Null)
                        dict[colName] = "";
                    else if (val.Type == JTokenType.Object || val.Type == JTokenType.Array)
                        dict[colName] = Truncate(Newtonsoft.Json.JsonConvert.SerializeObject(val, Newtonsoft.Json.Formatting.None), 120);
                    else
                        dict[colName] = val.ToString();
                }
                items.Add(dict);
            }
            tableGrid.ItemsSource = items;
            stack.Children.Add(tableGrid);

            if (rows.Count > maxRows)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = L.T("history.output.showingRows", ("shown", maxRows), ("total", rows.Count)),
                    Foreground = FrozenBrush(0x64, 0x74, 0x8B),
                    FontSize = 10.5,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            return stack;
        }

        private void RenderRerun()
        {
            _detailShowsRerun = true;
            var output = _vm.RerunOutput;
            if (output == null) return;
            RenderRun(output.Entry);
            _outputText = output.Entry.Success ? output.Entry.ResultJson : output.Entry.ErrorMessage;
            UpdateCopyButtons();

            _outputContainer.Children.Clear();
            var headerBar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var rerunSucceeded = output.Entry.Success;
            headerBar.Children.Add(new Border
            {
                Background = rerunSucceeded ? FrozenBrush(0xEC, 0xFD, 0xF5) : FrozenBrush(0xFE, 0xF2, 0xF2),
                BorderBrush = rerunSucceeded ? FrozenBrush(0xA7, 0xF3, 0xD0) : FrozenBrush(0xFE, 0xCA, 0xCA),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 6, 2),
                Child = new TextBlock
                {
                    Text = L.T("history.rerun.resultHeader", ("time", output.CompletedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture))),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 10.5,
                    Foreground = rerunSucceeded ? FrozenBrush(0x06, 0x5F, 0x46) : FrozenBrush(0x99, 0x1B, 0x1B)
                }
            });

            // Diff badges for integer fields that changed between original run and re-run
            if (output.OriginalResultJson != null && output.Entry.ResultJson != null)
            {
                try
                {
                    var oldResult = JObject.Parse(output.OriginalResultJson);
                    var newResult = JObject.Parse(output.Entry.ResultJson);
                    foreach (var prop in newResult.Properties())
                    {
                        if (prop.Value.Type == JTokenType.Integer &&
                            oldResult[prop.Name]?.Type == JTokenType.Integer)
                        {
                            var oldVal = oldResult[prop.Name].Value<long>();
                            var newVal = prop.Value.Value<long>();
                            if (oldVal != newVal)
                            {
                                var delta = newVal - oldVal;
                                var sign = delta > 0 ? "+" : "";
                                headerBar.Children.Add(new Border
                                {
                                    Background = FrozenBrush(0xE0, 0xF2, 0xFE),
                                    BorderBrush = FrozenBrush(0x7D, 0xD3, 0xFC),
                                    BorderThickness = new Thickness(1),
                                    CornerRadius = new CornerRadius(4),
                                    Padding = new Thickness(6, 2, 6, 2),
                                    Margin = new Thickness(0, 0, 6, 2),
                                    Child = new TextBlock
                                    {
                                        Text = SoftWrap(L.T("history.rerun.diffLine",
                                            ("name", prop.Name), ("value", newVal),
                                            ("old", oldVal), ("delta", sign + delta.ToString()))),
                                        Foreground = FrozenBrush(0x03, 0x69, 0xA1),
                                        FontFamily = new FontFamily("Consolas"),
                                        FontSize = 10.5
                                    }
                                });
                            }
                        }
                    }
                }
                catch { }
            }
            _outputContainer.Children.Add(headerBar);

            var rerunEntry = new McpCallEntry
            {
                Success = output.Entry.Success,
                ResultJson = output.Entry.ResultJson,
                ErrorMessage = output.Entry.ErrorMessage,
                ToolName = output.Entry.ToolName,
                OutputTruncated = output.Entry.OutputTruncated,
                OutputSpilled = output.Entry.OutputSpilled,
                SpillPath = output.Entry.SpillPath
            };
            FormatOutput(rerunEntry, _outputContainer);
            UpdateOutputCardChrome(rerunEntry);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_disposed || _observing) return;
            _observing = true;
            _vm.PropertyChanged += OnViewModelChanged;
            _detailShowsRerun = _vm.RerunOutput != null || _vm.RerunError != null;
            // Selection can change through collection eviction while this renderer is detached.
            ApplyLocalization(restoreSelection: true);
            if (_vm.RerunError != null) RenderRerunError();
            else if (_vm.RerunOutput != null) RenderRerun();
        }
        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (!_observing) return;
            _observing = false;
            _vm.PropertyChanged -= OnViewModelChanged;
        }
        private void RenderRerunError()
        {
            _detailShowsRerun = true;
            var failText = L.T("history.footer.fail");
            var errorBrush = FrozenBrush(0xC5, 0x30, 0x30);

            // Replace any stale RUN card metadata from a prior rerun with the current error state.
            _runGrid.Children.Clear();
            _runGrid.RowDefinitions.Clear();
            _runGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var statusLabel = new TextBlock
            {
                Text = L.T("history.run.status"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrush(0x64, 0x74, 0x8B),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetRow(statusLabel, 0);
            Grid.SetColumn(statusLabel, 0);
            _runGrid.Children.Add(statusLabel);

            var statusValue = new TextBlock
            {
                Text = "✗ " + failText,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = errorBrush,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetRow(statusValue, 0);
            Grid.SetColumn(statusValue, 1);
            _runGrid.Children.Add(statusValue);

            if (_selectedEntry != null)
            {
                var kind = ToolActivityClassifier.Classify(_selectedEntry.ToolName);
                var kindText = L.T(kind == ToolActivityKind.Write ? "history.kind.write" : "history.kind.read");
                var kindLabel = new TextBlock
                {
                    Text = L.T("history.run.kind"),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = FrozenBrush(0x64, 0x74, 0x8B),
                    Margin = new Thickness(16, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetRow(kindLabel, 0);
                Grid.SetColumn(kindLabel, 2);
                _runGrid.Children.Add(kindLabel);

                var kindValue = new TextBlock
                {
                    Text = kindText,
                    FontSize = 11.5,
                    Foreground = FrozenBrush(0x1E, 0x29, 0x3B),
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetRow(kindValue, 0);
                Grid.SetColumn(kindValue, 3);
                _runGrid.Children.Add(kindValue);
            }

            _runCardSection.AccentBar.BorderBrush = errorBrush;
            _runCardSection.Meta.Text = "✗ " + failText;
            _runText = L.T("history.run.status") + ": ✗ " + failText + Environment.NewLine + (_vm.RerunError ?? "");

            _outputCardSection.AccentBar.BorderBrush = errorBrush;
            _outputCardSection.Meta.Text = failText;
            _outputText = _vm.RerunError;
            UpdateCopyButtons();

            _outputContainer.Children.Clear();
            _outputContainer.Children.Add(new Border
            {
                Background = FrozenBrush(0xFE, 0xF2, 0xF2),
                BorderBrush = FrozenBrush(0xFE, 0xCA, 0xCA),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = "✗ " + failText,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 10.5,
                    Foreground = FrozenBrush(0x99, 0x1B, 0x1B)
                }
            });
            _outputContainer.Children.Add(new TextBlock
            {
                Text = SoftWrap(_vm.RerunError),
                Foreground = errorBrush,
                TextWrapping = TextWrapping.Wrap
            });
        }
        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.PropertyName == nameof(ActivityHistoryViewModel.SelectedEntry)) ShowEntry(_vm.SelectedEntry);
            else if (e.PropertyName == nameof(ActivityHistoryViewModel.ShowServerDescription))
            {
                UpdateWhatModeButton();
                UpdateWhatDescription(_selectedEntry);
            }
            else if (e.PropertyName == nameof(ActivityHistoryViewModel.SearchText)
                || e.PropertyName == nameof(ActivityHistoryViewModel.ResultFilter) || e.PropertyName == nameof(ActivityHistoryViewModel.KindFilter))
            {
                RefreshViewWithGrouping();
            }
            else if (e.PropertyName == nameof(ActivityHistoryViewModel.LanguageVersion)) ApplyLocalization();
            else if (e.PropertyName == nameof(ActivityHistoryViewModel.RerunOutput)) RenderRerun();
            else if (e.PropertyName == nameof(ActivityHistoryViewModel.RerunError))
            {
                RenderRerunError();
            }
        }

        private ActivityBatchSummary GetBatchSummary(McpCallEntry entry)
        {
            if (!ActivityBatchInspector.IsBatchCall(entry)) return null;
            if (_batchCache.TryGetValue(entry, out var cached)) return cached;
            var summary = ActivityBatchInspector.Inspect(entry, _vm.Description, tool => _vm.ServerDescription(new McpCallEntry { ToolName = tool }));
            _batchCache[entry] = summary;
            return summary;
        }

        internal void ToggleBatchExpanded(McpCallEntry parent)
        {
            if (parent == null || GetBatchSummary(parent) == null) return;
            if (_expandedBatches.Contains(parent))
                _expandedBatches.Remove(parent);
            else
                _expandedBatches.Add(parent);
            SyncDisplayItems();
            RefreshViewWithGrouping();
        }

        private void SelectBatchChild(McpCallEntry parent, McpCallEntry child)
        {
            if (parent == null || child == null) return;
            var changed = false;
            if (!IsTimeSorted() && _viewSource?.View != null)
            {
                var sorts = _viewSource.View.SortDescriptions;
                sorts.Clear();
                sorts.Add(new SortDescription(nameof(McpCallEntry.Timestamp), ListSortDirection.Descending));
                sorts.Add(new SortDescription(nameof(McpCallEntry.Index), ListSortDirection.Descending));
                sorts.Add(new SortDescription(nameof(McpCallEntry.BatchChildOrder), ListSortDirection.Ascending));
                changed = true;
            }
            if (_expandedBatches.Add(parent))
                changed = true;
            if (changed)
            {
                SyncDisplayItems();
                RefreshViewWithGrouping();
            }
            _grid.SelectedItem = child;
            _grid.ScrollIntoView(child);
        }

        private void SyncDisplayItems()
        {
            var allowChildren = IsTimeSorted();
            var desired = new List<McpCallEntry>(_vm.Entries.Count + 20);
            var activeParents = new HashSet<McpCallEntry>(_vm.Entries);

            _expandedBatches.RemoveWhere(p => !activeParents.Contains(p));
            foreach (var key in _batchCache.Keys.Where(k => !activeParents.Contains(k)).ToArray())
                _batchCache.Remove(key);

            for (var i = 0; i < _vm.Entries.Count; i++)
            {
                var entry = _vm.Entries[i];
                desired.Add(entry);
                if (allowChildren && _expandedBatches.Contains(entry))
                {
                    var batch = GetBatchSummary(entry);
                    if (batch != null)
                        desired.AddRange(batch.Children);
                }
            }

            var desiredSet = new HashSet<McpCallEntry>(desired);
            for (var i = _displayItems.Count - 1; i >= 0; i--)
            {
                if (!desiredSet.Contains(_displayItems[i]))
                    _displayItems.RemoveAt(i);
            }
            var currentSet = new HashSet<McpCallEntry>(_displayItems);
            for (var i = 0; i < desired.Count; i++)
            {
                if (!currentSet.Contains(desired[i]))
                    _displayItems.Add(desired[i]);
            }
        }

        private DataTemplate CreateToolCellTemplate()
        {
            var template = new DataTemplate(typeof(McpCallEntry));
            var panelFactory = new FrameworkElementFactory(typeof(DockPanel));
            panelFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var toggleFactory = new FrameworkElementFactory(typeof(Button));
            toggleFactory.SetValue(DockPanel.DockProperty, Dock.Left);
            toggleFactory.SetValue(FrameworkElement.StyleProperty, CreateTransparentGlyphButtonStyle());
            toggleFactory.SetValue(FrameworkElement.WidthProperty, 18.0);
            toggleFactory.SetValue(FrameworkElement.MinWidthProperty, 18.0);
            toggleFactory.SetValue(FrameworkElement.HeightProperty, 18.0);
            toggleFactory.SetValue(FrameworkElement.MinHeightProperty, 18.0);
            toggleFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
            toggleFactory.SetValue(Control.PaddingProperty, new Thickness(0));
            toggleFactory.SetValue(Control.FontSizeProperty, 11.0);
            toggleFactory.SetValue(FrameworkElement.CursorProperty, Cursors.Hand);
            toggleFactory.SetValue(UIElement.FocusableProperty, false);
            toggleFactory.SetBinding(ContentControl.ContentProperty, new Binding(".")
            {
                Converter = new BatchToggleGlyphConverter(this)
            });
            toggleFactory.SetBinding(UIElement.VisibilityProperty, new Binding(".")
            {
                Converter = new BatchToggleVisibilityConverter(this)
            });
            toggleFactory.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if (s is Button btn && btn.DataContext is McpCallEntry entry)
                {
                    ToggleBatchExpanded(entry);
                    e.Handled = true;
                }
            }));
            panelFactory.AppendChild(toggleFactory);

            var textFactory = new FrameworkElementFactory(typeof(TextBlock));
            textFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            textFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            textFactory.SetBinding(TextBlock.TextProperty, new Binding(".")
            {
                Converter = new ToolDisplayNameConverter(this)
            });
            textFactory.SetBinding(FrameworkElement.MarginProperty, new Binding(nameof(McpCallEntry.IsBatchChild))
            {
                Converter = new BatchChildIndentConverter()
            });
            panelFactory.AppendChild(textFactory);

            template.VisualTree = panelFactory;
            return template;
        }

        private bool IsTimeSorted()
        {
            var sorts = _viewSource?.View?.SortDescriptions;
            if (sorts == null || sorts.Count == 0) return true;
            return string.Equals(sorts[0].PropertyName, nameof(McpCallEntry.Timestamp), StringComparison.Ordinal);
        }

        private void RebuildBurstGroups()
        {
            var topGroups = ActivityHistoryGrouping.AssignGroups(_vm.Entries.Where(ParentMatchesOrHasMatchingChild));
            var allGroups = new Dictionary<McpCallEntry, ActivityBurstGroup>(topGroups);
            foreach (var parent in _expandedBatches)
            {
                if (!topGroups.TryGetValue(parent, out var parentGroup)) continue;
                var batch = GetBatchSummary(parent);
                if (batch == null) continue;
                foreach (var child in batch.Children)
                    allGroups[child] = parentGroup;
            }
            _burstGroups = allGroups;
        }

        private object ResolveBurstGroup(object item)
        {
            if (!(item is McpCallEntry entry)) return null;
            if (_burstGroups.TryGetValue(entry, out var group)) return group;
            if (entry.BatchParent != null && _burstGroups.TryGetValue(entry.BatchParent, out var parentGroup)) return parentGroup;
            var label = ActivityHistoryGrouping.FormatBurstHeader(
                entry.Timestamp, entry.Timestamp, 1, entry.IsHistorical, entry.SessionTag);
            return new ActivityBurstGroup(0, entry.Timestamp, entry.Timestamp, 1, entry.IsHistorical, entry.SessionTag, label);
        }

        private void RefreshViewWithGrouping()
        {
            if (_disposed || _viewSource?.View == null) return;
            var selected = _vm.SelectedEntry;
            var useGrouping = IsTimeSorted();
            SyncDisplayItems();
            var keepSelection = selected != null
                && _displayItems.Contains(selected)
                && (selected.IsBatchChild
                    ? (_vm.Matches(selected) || _vm.Matches(selected.BatchParent))
                    : ParentMatchesOrHasMatchingChild(selected));
            void ApplyRefresh()
            {
                if (useGrouping)
                {
                    EnsureBatchOrderSort();
                    RebuildBurstGroups();
                    if (!_viewSource.GroupDescriptions.Contains(_burstGroupDescription))
                        _viewSource.GroupDescriptions.Add(_burstGroupDescription);
                }
                else
                {
                    _viewSource.GroupDescriptions.Clear();
                }
                _viewSource.View.Refresh();
                if (keepSelection)
                    _grid.SelectedItem = selected;
            }
            if (keepSelection)
                _vm.RunPreservingSelection(ApplyRefresh);
            else
                ApplyRefresh();
            RebuildRowNumberLabels();
            UpdateCommandsHeader();
        }

        private void EnsureBatchOrderSort()
        {
            var sorts = _viewSource?.View?.SortDescriptions;
            if (sorts == null || !IsTimeSorted()) return;
            var dir = sorts.Count > 0 ? sorts[0].Direction : ListSortDirection.Descending;
            if (sorts.Count == 3
                && string.Equals(sorts[0].PropertyName, nameof(McpCallEntry.Timestamp), StringComparison.Ordinal)
                && sorts[0].Direction == dir
                && string.Equals(sorts[1].PropertyName, nameof(McpCallEntry.Index), StringComparison.Ordinal)
                && sorts[1].Direction == dir
                && string.Equals(sorts[2].PropertyName, nameof(McpCallEntry.BatchChildOrder), StringComparison.Ordinal)
                && sorts[2].Direction == ListSortDirection.Ascending)
            {
                return;
            }
            sorts.Clear();
            sorts.Add(new SortDescription(nameof(McpCallEntry.Timestamp), dir));
            sorts.Add(new SortDescription(nameof(McpCallEntry.Index), dir));
            sorts.Add(new SortDescription(nameof(McpCallEntry.BatchChildOrder), ListSortDirection.Ascending));
        }

        private void QueueGroupingRefresh()
        {
            if (_disposed || _groupingRefreshQueued) return;
            _groupingRefreshQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _groupingRefreshQueued = false;
                if (_disposed) return;
                RefreshViewWithGrouping();
            }), System.Windows.Threading.DispatcherPriority.DataBind);
        }

        private void UpdateCommandsHeader()
        {
            if (_activityGroup == null || _viewSource?.View == null) return;
            var shown = 0;
            for (var i = 0; i < _grid.Items.Count; i++)
            {
                if (_grid.Items[i] is McpCallEntry e && !e.IsBatchChild) shown++;
            }
            var total = _vm.Entries.Count;
            _activityGroup.Header = ActivityHistoryGrouping.FormatCommandsHeader(shown, total);
        }

        private void OnEntriesChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
            {
                foreach (var obj in e.NewItems)
                {
                    if (obj is McpCallEntry entry && !_displayItems.Contains(entry))
                        _displayItems.Add(entry);
                }
            }
            else if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems != null)
            {
                foreach (var obj in e.OldItems)
                {
                    if (!(obj is McpCallEntry entry)) continue;
                    _displayItems.Remove(entry);
                    if (_expandedBatches.Remove(entry) && _batchCache.TryGetValue(entry, out var batch) && batch != null)
                    {
                        foreach (var child in batch.Children)
                            _displayItems.Remove(child);
                    }
                    _batchCache.Remove(entry);
                }
            }
            else
            {
                SyncDisplayItems();
            }
            QueueGroupingRefresh();
        }

        private void OnGridSorting(object sender, DataGridSortingEventArgs e)
        {
            if (_disposed) return;
            QueueGroupingRefresh();
        }

        private static GroupStyle CreateBurstGroupStyle()
        {
            const string xaml = @"<GroupStyle
    xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
    <GroupStyle.ContainerStyle>
        <Style TargetType=""{x:Type GroupItem}"">
            <Setter Property=""IsTabStop"" Value=""False""/>
            <Setter Property=""Focusable"" Value=""False""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""{x:Type GroupItem}"">
                        <StackPanel>
                            <Border Background=""#FFF8FAFC"" BorderBrush=""#FFE2E8F0"" BorderThickness=""0,1,0,1""
                                    Margin=""0,4,0,2"" Padding=""8,3,8,3"" SnapsToDevicePixels=""True"">
                                <Grid>
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width=""Auto""/>
                                        <ColumnDefinition Width=""*""/>
                                    </Grid.ColumnDefinitions>
                                    <TextBlock Grid.Column=""0"" Text=""{Binding Name.HeaderLabel}""
                                               FontFamily=""Segoe UI"" FontSize=""10.5"" FontWeight=""SemiBold""
                                               Foreground=""#FF64748B"" VerticalAlignment=""Center""/>
                                    <Border Grid.Column=""1"" Height=""1"" Background=""#FFE2E8F0""
                                            Margin=""8,1,0,0"" VerticalAlignment=""Center"" SnapsToDevicePixels=""True""/>
                                </Grid>
                            </Border>
                            <ItemsPresenter/>
                        </StackPanel>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </GroupStyle.ContainerStyle>
</GroupStyle>";
            return (GroupStyle)XamlReader.Parse(xaml);
        }

        private static string SoftWrap(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length < 24) return text;
            var sb = new System.Text.StringBuilder(text.Length + 8);
            var run = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                sb.Append(c);
                if (char.IsWhiteSpace(c)) { run = 0; continue; }
                run++;
                if (run >= 24 || c == '_' || c == '/' || c == '\\' || c == '.' || c == ',' || c == ';' || c == ':' || c == '-' || c == '|')
                {
                    sb.Append('\u200B');
                    run = 0;
                }
            }
            return sb.ToString();
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max) return text;
            return text.Substring(0, max - 3) + "...";
        }

        private static Style CreateTrimStyle()
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            return style;
        }

        private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        [ThreadStatic] private static Style _flatChipButtonStyle;
        [ThreadStatic] private static Style _transparentGlyphButtonStyle;

        private static bool InnerScrollViewerCanScroll(DependencyObject source, ScrollViewer outer, int delta)
        {
            var current = source;
            while (current != null && !ReferenceEquals(current, outer))
            {
                if (current is ScrollViewer sv && sv.ScrollableHeight > 0.5)
                {
                    if (delta > 0 && sv.VerticalOffset > 0.5) return true;
                    if (delta < 0 && sv.VerticalOffset < sv.ScrollableHeight - 0.5) return true;
                }
                if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                    current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
                else
                    current = LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private static double EstimateVisualLineWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            double width = 0;
            for (var i = 0; i < text.Length; i++)
                width += text[i] > 0x2E7F ? 14.5 : 7.8;
            return width;
        }

        private static Style CreateFlatChipButtonStyle()
        {
            if (_flatChipButtonStyle != null) return _flatChipButtonStyle;
            const string xaml = @"<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
       xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
       TargetType=""{x:Type Button}"">
    <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
    <Setter Property=""UseLayoutRounding"" Value=""True""/>
    <Setter Property=""Template"">
        <Setter.Value>
            <ControlTemplate TargetType=""{x:Type Button}"">
                <Border x:Name=""ChipBorder""
                        Background=""{TemplateBinding Background}""
                        BorderBrush=""{TemplateBinding BorderBrush}""
                        BorderThickness=""{TemplateBinding BorderThickness}""
                        CornerRadius=""4""
                        SnapsToDevicePixels=""True"">
                    <ContentPresenter HorizontalAlignment=""Center""
                                      VerticalAlignment=""Center""
                                      Margin=""{TemplateBinding Padding}""/>
                </Border>
                <ControlTemplate.Triggers>
                    <Trigger Property=""IsMouseOver"" Value=""True"">
                        <Setter TargetName=""ChipBorder"" Property=""Background"" Value=""#FFEFF6FF""/>
                        <Setter TargetName=""ChipBorder"" Property=""BorderBrush"" Value=""#FF3B82F6""/>
                    </Trigger>
                    <Trigger Property=""IsPressed"" Value=""True"">
                        <Setter TargetName=""ChipBorder"" Property=""Background"" Value=""#FFDBEAFE""/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>";
            var style = (Style)XamlReader.Parse(xaml);
            style.Seal();
            _flatChipButtonStyle = style;
            return style;
        }

        private static Style CreateTransparentGlyphButtonStyle()
        {
            if (_transparentGlyphButtonStyle != null) return _transparentGlyphButtonStyle;
            const string xaml = @"<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
       xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
       TargetType=""{x:Type Button}"">
    <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
    <Setter Property=""UseLayoutRounding"" Value=""True""/>
    <Setter Property=""Foreground"" Value=""{Binding Foreground, RelativeSource={RelativeSource AncestorType=DataGridCell}}""/>
    <Setter Property=""Template"">
        <Setter.Value>
            <ControlTemplate TargetType=""{x:Type Button}"">
                <Border x:Name=""Bg"" Background=""Transparent"" CornerRadius=""3"">
                    <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                </Border>
                <ControlTemplate.Triggers>
                    <Trigger Property=""IsMouseOver"" Value=""True"">
                        <Setter TargetName=""Bg"" Property=""Background"" Value=""#20000000""/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>";
            var style = (Style)XamlReader.Parse(xaml);
            style.Seal();
            _transparentGlyphButtonStyle = style;
            return style;
        }

        private void RebuildRowNumberLabels()
        {
            var labels = new Dictionary<McpCallEntry, string>();
            var topNum = 0;
            for (var i = 0; i < _grid.Items.Count; i++)
            {
                if (!(_grid.Items[i] is McpCallEntry entry)) continue;
                if (!entry.IsBatchChild)
                {
                    topNum++;
                    labels[entry] = topNum.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    var parentLabel = entry.BatchParent != null && labels.TryGetValue(entry.BatchParent, out var pl)
                        ? pl
                        : topNum.ToString(CultureInfo.InvariantCulture);
                    labels[entry] = parentLabel + "." + entry.BatchChildIndex.ToString(CultureInfo.InvariantCulture);
                }
            }
            _rowNumberLabels = labels;
            for (var i = 0; i < _grid.Items.Count; i++)
            {
                if (_grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow row && _grid.Items[i] is McpCallEntry e)
                    row.Header = _rowNumberLabels.TryGetValue(e, out var lbl) ? lbl : (i + 1).ToString(CultureInfo.InvariantCulture);
            }
        }

        private void OnLoadingRow(object sender, DataGridRowEventArgs e)
        {
            if (e.Row.Item is McpCallEntry entry && _rowNumberLabels.TryGetValue(entry, out var lbl))
                e.Row.Header = lbl;
            else
                e.Row.Header = (e.Row.GetIndex() + 1).ToString(CultureInfo.InvariantCulture);
        }

        private void OnGridItemsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (_disposed || _rowNumbersQueued) return;
            _rowNumbersQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _rowNumbersQueued = false;
                if (_disposed) return;
                RebuildRowNumberLabels();
            }), System.Windows.Threading.DispatcherPriority.DataBind);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            OnUnloaded(this, null);
            _whatName.MouseLeftButtonUp -= OnWhatNameClicked;
            _grid.LoadingRow -= OnLoadingRow;
            _grid.Sorting -= OnGridSorting;
            ((INotifyCollectionChanged)_vm.Entries).CollectionChanged -= OnEntriesChanged;
            ((INotifyCollectionChanged)_grid.Items).CollectionChanged -= OnGridItemsChanged;
            _viewSource.Filter -= OnFilter;
            _viewSource.GroupDescriptions.Clear();
            _viewSource.Source = null;
            _displayItems.Clear();
            _expandedBatches.Clear();
            _batchCache.Clear();
            foreach (var control in new FrameworkElement[] { _grid, _searchBox, _filterCombo, _kindCombo, _loadHistoryButton, _rerunButton }) BindingOperations.ClearAllBindings(control);
            _rerunButton.Command = _loadHistoryButton.Command = _logsButton.Command = _newSessionButton.Command = null;
            DataContext = null;
        }

        private sealed class CollapsibleSection
        {
            public Border Card;
            public Border AccentBar;
            public Border Header;
            public Border Content;
            public Button Toggle;
            public TextBlock Label;
            public TextBlock Meta;
            public bool IsExpanded = true;
        }

        private sealed class BatchToggleGlyphConverter : IValueConverter
        {
            private readonly ActivityHistoryView _owner;
            public BatchToggleGlyphConverter(ActivityHistoryView owner) { _owner = owner; }
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is McpCallEntry e && _owner._expandedBatches.Contains(e) ? "▾" : "▸";
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotImplementedException();
        }

        private sealed class BatchToggleVisibilityConverter : IValueConverter
        {
            private readonly ActivityHistoryView _owner;
            public BatchToggleVisibilityConverter(ActivityHistoryView owner) { _owner = owner; }
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is McpCallEntry e && _owner.IsTimeSorted() && _owner.GetBatchSummary(e) != null
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotImplementedException();
        }

        private sealed class ToolDisplayNameConverter : IValueConverter
        {
            private readonly ActivityHistoryView _owner;
            public ToolDisplayNameConverter(ActivityHistoryView owner) { _owner = owner; }
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                if (!(value is McpCallEntry e)) return string.Empty;
                if (e.IsBatchChild) return e.ToolName;
                var batch = _owner.GetBatchSummary(e);
                return batch != null ? $"{e.ToolName} ({batch.TotalCommands})" : e.ToolName;
            }
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotImplementedException();
        }

        private sealed class DictionaryKeyConverter : IValueConverter
        {
            private readonly string _key;
            public DictionaryKeyConverter(string key) { _key = key; }
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is IDictionary<string, string> dict && dict.TryGetValue(_key, out var val) ? val : string.Empty;
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotImplementedException();
        }

        private sealed class BatchChildIndentConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is bool isChild && isChild ? new Thickness(16, 0, 0, 0) : new Thickness(0);
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotImplementedException();
        }
    }

    internal sealed class BurstGroupDescription : GroupDescription
    {
        private readonly Func<object, object> _selector;
        public BurstGroupDescription(Func<object, object> selector) { _selector = selector; }
        public override object GroupNameFromItem(object item, int level, CultureInfo culture) => _selector(item);
        public override bool NamesMatch(object groupName, object itemName) => Equals(groupName, itemName);
    }

    internal class BoolToStatusConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is McpCallEntry entry)
                return entry.BatchOutcomeUnknown ? "?" : entry.BatchSkipped ? "–" : entry.Success ? "✓" : "✗";
            return value is bool b && b ? "✓" : "✗";
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotImplementedException();
    }

    internal class ActivityKindConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            var kind = ToolActivityClassifier.Classify(value as string);
            return L.T(kind == ToolActivityKind.Write ? "history.kind.write" : "history.kind.read");
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotImplementedException();
    }

    internal class DurationSecondsConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is McpCallEntry entry)
            {
                if (entry.IsBatchChild) return "—";
                return (entry.DurationMs / 1000d).ToString("0.0", culture ?? System.Globalization.CultureInfo.CurrentCulture);
            }
            var ms = value is long l ? l : 0L;
            return (ms / 1000d).ToString("0.0", culture ?? System.Globalization.CultureInfo.CurrentCulture);
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotImplementedException();
    }
}
