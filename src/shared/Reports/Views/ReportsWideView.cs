using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Views;

namespace RvtMcp.Plugin.Reports.Views
{
    // The plugin shells also compile RvtMcp.Plugin.Reports.Binding; name the WPF type explicitly.
    using Binding = System.Windows.Data.Binding;

    /// <summary>Wide mode: report list with elastic GlassLens filter on the left, selected report detail on the right.</summary>
    internal sealed class ReportsWideView : Grid, IDisposable
    {
        private readonly ReportsViewModel _vm;
        private readonly ReportsPalette _palette;
        private readonly Action<bool> _changesExpandedChanged;
        private readonly ToggleButton _activeFilter, _allFilter;
        private readonly Grid _filterGrid;
        private readonly Border _filterLens;
        private readonly ListBox _list;
        private readonly TextBlock _empty, _selectHint, _summary, _changesScope;
        private readonly DockPanel _detail;
        private readonly WrapPanel _meta, _changesHeader;
        private readonly ToggleButton _quickPreview;
        private readonly Button _share, _delete, _import;
        private readonly ReportRebindBanner _banner;
        private readonly Border _noteHost;
        private readonly ScrollViewer _scroll;
        private readonly ReportBodyView _body;
        private readonly ReportImagesStrip _images;
        private readonly ReportHistoryView _history;
        private readonly Expander _changes;
        private readonly Border _changesContent;
        private ReportDetailViewModel _shownDetail;
        private ReportListItemViewModel _shownSelection;
        private bool _disposed;
        private bool _readingCaptured;

        public ReportsWideView(ReportsViewModel viewModel, bool changesExpanded, Action<bool> changesExpandedChanged,
            ReportsPalette palette = null, ReportBitmapCache bitmapCache = null)
        {
            _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _palette = palette ?? ReportsPalette.Light;
            _changesExpandedChanged = changesExpandedChanged;
            var dict = ReportsStyles.DictionaryFor(_palette);

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left column: elastic GlassLens segmented filter + virtualized card list.
            _activeFilter = FilterButton(L.T("reports.filter.activeModel"), ReportFilter.ActiveModel, dict);
            _allFilter = FilterButton(L.T("reports.filter.all"), ReportFilter.All, dict);
            _filterLens = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(4),
                Background = _palette.LensSurfaceBrush,
                BorderBrush = _palette.LensBorder,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                RenderTransform = new TranslateTransform()
            };
            _filterGrid = new Grid();
            _filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SetColumnSpan(_filterLens, 2);
            SetColumn(_activeFilter, 0);
            SetColumn(_allFilter, 1);
            _filterGrid.Children.Add(_filterLens);
            _filterGrid.Children.Add(_activeFilter);
            _filterGrid.Children.Add(_allFilter);
            _filterGrid.Loaded += (s, e) => SyncFilterLens(animate: false);
            _filterGrid.SizeChanged += (s, e) => SyncFilterLens(animate: false);

            var segmented = new Border
            {
                BorderBrush = _palette.LensTrackBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(2),
                Background = _palette.LensTrackBackground,
                Child = _filterGrid
            };
            AutomationProperties.SetName(segmented, L.T("reports.filter.label"));
            _import = ReportShareViews.ImportButton(_vm.ImportCommand, _palette);
            var filterRow = new DockPanel();
            DockPanel.SetDock(_import, Dock.Right);
            filterRow.Children.Add(_import);
            filterRow.Children.Add(segmented);
            var filterBar = new Border
            {
                Padding = new Thickness(8),
                BorderBrush = _palette.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = filterRow
            };
            DockPanel.SetDock(filterBar, Dock.Top);

            var rowFactory = new FrameworkElementFactory(typeof(ReportListRow));
            rowFactory.SetValue(ReportListRow.PaletteProperty, _palette);
            _list = new ListBox
            {
                ItemsSource = _vm.Reports, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                ItemContainerStyle = (Style)dict[ReportsStyles.ListItemKey],
                ItemTemplate = new DataTemplate { VisualTree = rowFactory },
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
            _list.Padding = new Thickness(0, 2, 0, 6);
            AutomationProperties.SetName(_list, L.T("reports.list.label"));
            _list.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(ReportsViewModel.SelectedReport)) { Source = _vm, Mode = BindingMode.TwoWay });
            _empty = EmptyText(_palette);
            var listArea = new Grid();
            listArea.Children.Add(ReportsScrolling.Smooth(_list, 0.5));
            listArea.Children.Add(_empty);
            var side = new DockPanel { Background = _palette.Side };
            side.Children.Add(filterBar);
            side.Children.Add(listArea);
            Children.Add(new Border { BorderBrush = _palette.BorderBrush, BorderThickness = new Thickness(0, 0, 1, 0), Child = side });

            // Right column: two-line summary with Quick Preview toggle + Delete, meta wrap, scrollable body + history + changes.
            _summary = new TextBlock
            {
                FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 19, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 38, Foreground = _palette.Text,
                VerticalAlignment = VerticalAlignment.Center
            };
            _meta = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            _quickPreview = ReportsStyles.QuickPreviewButton(_vm, _palette);
            _delete = ReportsStyles.DeleteButton(_vm.DeleteCommand);
            _share = ReportShareViews.ShareButton(_vm.ShareCommand, _palette);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, -2, 0, 0) };
            buttons.Children.Add(_share);
            buttons.Children.Add(_quickPreview);
            buttons.Children.Add(_delete);
            DockPanel.SetDock(buttons, Dock.Right);
            var titleRow = new DockPanel();
            titleRow.Children.Add(buttons);
            titleRow.Children.Add(_summary);
            var headerStack = new StackPanel();
            headerStack.Children.Add(titleRow);
            headerStack.Children.Add(_meta);
            var header = new Border
            {
                Padding = new Thickness(16, 10, 16, 8),
                Background = _palette.Header,
                BorderBrush = _palette.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = headerStack
            };
            DockPanel.SetDock(header, Dock.Top);

            _body = new ReportBodyView(_palette);
            _images = new ReportImagesStrip(bitmapCache, _palette, compact: false, () => _vm.IsWindowVisible, _vm.MediaRuntime);
            _changesHeader = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            _changesContent = new Border { Padding = new Thickness(12, 0, 12, 10) };
            _changes = new Expander
            {
                Style = (Style)dict[ReportsStyles.ExpanderKey],
                Header = _changesHeader,
                Content = _changesContent,
                IsExpanded = changesExpanded,
                Tag = L.T("reports.changes.title")
            };
            _changes.Expanded += OnChangesToggled;
            _changes.Collapsed += OnChangesToggled;
            var scrolled = new StackPanel();
            _banner = new ReportRebindBanner(_vm, _palette);
            _noteHost = new Border();
            scrolled.Children.Add(_banner);
            scrolled.Children.Add(_noteHost);
            scrolled.Children.Add(_body);
            scrolled.Children.Add(_images);
            _history = new ReportHistoryView(_vm, _palette);
            scrolled.Children.Add(_history);
            _changesScope = new TextBlock
            {
                Foreground = _palette.TextSecondary, FontSize = 12,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Tag = "ChangesScope"
            };
            scrolled.Children.Add(_changesScope);
            scrolled.Children.Add(new Border
            {
                BorderBrush = _palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Background = _palette.CardBackground, Margin = new Thickness(0, 12, 0, 0), Child = _changes
            });
            _scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(16, 10, 16, 14), Content = scrolled, Focusable = false
            };
            _detail = new DockPanel { Background = _palette.Surface };
            _detail.Children.Add(header);
            _detail.Children.Add(ReportsScrolling.Smooth(_scroll, 0.26));
            _selectHint = new TextBlock
            {
                Text = L.T("reports.detail.selectHint"), Margin = new Thickness(16, 24, 16, 16), Foreground = _palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            };
            var main = new Grid { Background = _palette.Surface };
            main.Children.Add(_detail);
            main.Children.Add(_selectHint);
            SetColumn(main, 1);
            Children.Add(main);

            _vm.PropertyChanged += OnViewModelChanged;
            _vm.Reports.CollectionChanged += OnReportsChanged;
            Loaded += OnLoaded;
            SyncFilter(animateLens: false);
            SyncDelete();
            SyncList();
            SyncDetail(animateSwap: false);
        }

        internal ListBox List => _list;
        internal ScrollViewer DetailScroll => _scroll;
        internal ReportBodyView Body => _body;
        internal ReportImagesStrip Images => _images;
        internal Expander Changes => _changes;
        internal ToggleButton QuickPreviewButton => _quickPreview;
        internal Button DeleteButton => _delete;
        internal Button ShareButton => _share;
        internal Button ImportButton => _import;
        internal ReportRebindBanner RebindBanner => _banner;
        internal ReportHistoryView History => _history;
        internal Border SharedNoteHost => _noteHost;
        internal ToggleButton ActiveFilterButton => _activeFilter;
        internal ToggleButton AllFilterButton => _allFilter;
        internal Border FilterLens => _filterLens;
        internal TextBlock EmptyTextBlock => _empty;
        internal TextBlock SelectHint => _selectHint;
        internal TextBlock SummaryText => _summary;
        internal WrapPanel Meta => _meta;

        internal void CaptureReadingPosition()
        {
            if (_disposed) return;
            _vm.WideReadingPosition = new ReportReadingPosition { SelectedId = _shownDetail?.Report.ReportId,
                Offset = _scroll.VerticalOffset, ListOffset = HistoryChrome.FindScrollViewer(_list)?.VerticalOffset ?? 0 };
            _readingCaptured = true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (!_readingCaptured) CaptureReadingPosition();
            _disposed = true;
            _vm.PropertyChanged -= OnViewModelChanged;
            _vm.Reports.CollectionChanged -= OnReportsChanged;
            Loaded -= OnLoaded;
            _changes.Expanded -= OnChangesToggled;
            _changes.Collapsed -= OnChangesToggled;
            BindingOperations.ClearAllBindings(_list);
            _list.ItemsSource = null;
            (_quickPreview as IDisposable)?.Dispose();
            _delete.Command = null;
            _share.Command = null;
            _import.Command = null;
            _banner.Dispose();
            _images.Dispose();
            _history.Dispose();
        }

        private ToggleButton FilterButton(string text, ReportFilter filter, ResourceDictionary dict)
        {
            var button = new ToggleButton { Style = (Style)dict[ReportsStyles.FilterButtonKey], Content = text };
            button.Click += (s, e) => { _vm.Filter = filter; SyncFilter(animateLens: true); };
            return button;
        }

        private static TextBlock EmptyText(ReportsPalette palette) => new TextBlock
        {
            Margin = new Thickness(16, 24, 16, 16), Foreground = palette.TextSecondary, TextWrapping = TextWrapping.Wrap, FontSize = 12.5
        };

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var saved = _vm.WideReadingPosition;
            if (saved == null || saved.SelectedId != _vm.SelectedReport?.ReportId) { ScrollToSelection(true); return; }
            _scroll.ScrollToVerticalOffset(saved.Offset);
            HistoryChrome.FindScrollViewer(_list)?.ScrollToVerticalOffset(saved.ListOffset);
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            switch (e.PropertyName)
            {
                case nameof(ReportsViewModel.Filter): SyncFilter(animateLens: true); break;
                case nameof(ReportsViewModel.EmptyText): SyncList(); break;
                case nameof(ReportsViewModel.SelectedReport): ScrollToSelection(false); SyncDetail(animateSwap: true); break;
                case nameof(ReportsViewModel.SelectedDetail): SyncDetail(animateSwap: true); break;
                case nameof(ReportsViewModel.IsDeleteConfirmationPending):
                case nameof(ReportsViewModel.DeleteLabel): SyncDelete(); break;
            }
        }

        private void OnReportsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (!_disposed) { SyncList(); SyncDetail(animateSwap: false); }
        }

        private void OnChangesToggled(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, _changes)) _changesExpandedChanged?.Invoke(_changes.IsExpanded);
        }

        private void SyncFilter(bool animateLens = true)
        {
            _activeFilter.IsChecked = _vm.Filter == ReportFilter.ActiveModel;
            _allFilter.IsChecked = _vm.Filter == ReportFilter.All;
            SyncFilterLens(animateLens);
        }

        private void SyncFilterLens(bool animate)
        {
            var target = _vm.Filter == ReportFilter.All ? _allFilter : _activeFilter;
            if (!target.IsLoaded || target.ActualWidth <= 0) return;
            var x = target.TranslatePoint(new Point(0, 0), _filterGrid).X;
            ReportMotion.SlideLens(_filterLens, x, target.ActualWidth, animate);
        }

        private void SyncDelete() => ReportsStyles.SyncDeleteButton(_delete, _vm.IsDeleteConfirmationPending, _vm.DeleteLabel, _palette);

        private void SyncList()
        {
            var empty = _vm.Reports.Count == 0;
            _empty.Text = empty ? _vm.EmptyText : "";
            _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            _list.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Rebuilds the detail only for a different detail object; a reload that keeps it keeps the scroll offset.</summary>
        private void SyncDetail(bool animateSwap = true)
        {
            var detail = _vm.SelectedDetail;
            _detail.Visibility = detail != null ? Visibility.Visible : Visibility.Collapsed;
            _selectHint.Visibility = detail == null && _vm.Reports.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (ReferenceEquals(detail, _shownDetail)) return;
            var keepPosition = detail != null && detail.Report.ReportId == _shownDetail?.Report.ReportId;
            var offset = _scroll.VerticalOffset;
            _shownDetail = detail;
            _body.SetDetail(detail);
            _images.SetDetail(detail);
            _history.SetDetail(detail);
            // Imported reports have no History on this machine (RC-UI-03).
            _history.Visibility = detail?.IsImported == true ? Visibility.Collapsed : Visibility.Visible;
            _noteHost.Child = ReportShareViews.NoteBox(detail, _palette);
            _meta.Children.Clear();
            _changesHeader.Children.Clear();
            _changesContent.Child = null;
            _changesScope.Text = detail?.Changes.ScopeText ?? "";
            _changesScope.Visibility = string.IsNullOrEmpty(_changesScope.Text) ? Visibility.Collapsed : Visibility.Visible;
            if (detail == null) return;
            _summary.Text = detail.Summary ?? "";
            _meta.Children.Add(Spaced(ReportsStyles.Pill(detail.Outcome, detail.OutcomeLabel, _palette)));
            AddMeta(detail.TimeText, false);
            AddMeta(detail.ModelName, false);
            AddMeta(detail.TaskId, true);
            var selfReported = ReportsStyles.SelfReportedChip(L.T("reports.detail.unverifiedShort"), _palette);
            selfReported.ToolTip = L.T("reports.detail.unverified");
            _meta.Children.Add(Spaced(selfReported));
            foreach (var chip in ReportShareViews.Chips(detail, _palette)) _meta.Children.Add(Spaced(chip));
            _changesHeader.Children.Add(new TextBlock
            {
                Text = L.T("reports.changes.title"), FontWeight = FontWeights.SemiBold, Foreground = _palette.Text,
                Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
            });
            foreach (var badge in ReportChangesView.Badges(detail.Changes, _palette)) _changesHeader.Children.Add(badge);
            _changesContent.Child = new ReportChangesView(detail.Changes, _palette);
            if (!keepPosition)
            {
                _scroll.ScrollToTop();
                if (animateSwap) ReportMotion.GlassSwap(_detail);
            }
            else
            {
                HistoryChrome.StopWheel(_scroll);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (!_disposed && ReferenceEquals(_shownDetail, detail)) _scroll.ScrollToVerticalOffset(offset);
                }));
            }
        }

        private void AddMeta(string text, bool mono)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (_meta.Children.Count > 1)
                _meta.Children.Add(Spaced(new TextBlock { Text = "·", Foreground = _palette.Muted, VerticalAlignment = VerticalAlignment.Center }));
            var block = new TextBlock { Text = text, Foreground = _palette.TextSecondary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            if (mono) { block.FontFamily = ReportsStyles.Mono; block.FontSize = 11.5; }
            _meta.Children.Add(Spaced(block));
        }

        private static FrameworkElement Spaced(FrameworkElement element)
        {
            element.Margin = new Thickness(0, 2, 8, 2);
            return element;
        }

        /// <summary>Scrolls to a newly selected report (ShowReport, keyboard, mode switch), not to a reload that kept it.</summary>
        private void ScrollToSelection(bool force)
        {
            var selected = _vm.SelectedReport;
            if (!force && ReferenceEquals(selected, _shownSelection)) return;
            _shownSelection = selected;
            if (selected == null || !IsLoaded) return;
            _list.ScrollIntoView(selected);
        }
    }

    /// <summary>One wide-mode list row; binds to <see cref="ReportListItemViewModel"/>.</summary>
    internal sealed class ReportListRow : Grid
    {
        public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
            nameof(Palette), typeof(ReportsPalette), typeof(ReportListRow),
            new PropertyMetadata(ReportsPalette.Light, OnPaletteChanged));

        private readonly Ellipse _dot;
        private readonly TextBlock _summary, _time, _sep, _model, _otherText;
        private readonly Border _other;

        public ReportListRow()
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 5, 0, 0) };
            _dot.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(ReportListItemViewModel.OutcomeLabel)));
            Children.Add(_dot);

            _summary = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 17, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 34 };
            _summary.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.Summary)));

            var meta = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            _time = MetaText();
            _time.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.TimeText)));
            _sep = new TextBlock { Text = "·", FontSize = 11.5, Margin = new Thickness(0, 0, 4, 0) };
            _model = MetaText();
            _model.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.ModelName)));
            _otherText = new TextBlock { Text = L.T("reports.list.otherModel"), FontSize = 10 };
            _other = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Tag = "OtherModel",
                Child = _otherText };
            _other.SetBinding(VisibilityProperty, new Binding(nameof(ReportListItemViewModel.IsOtherModel)) { Converter = new BooleanToVisibilityConverter() });
            meta.Children.Add(_time);
            meta.Children.Add(_sep);
            meta.Children.Add(_model);
            meta.Children.Add(_other);

            var text = new StackPanel();
            text.Children.Add(_summary);
            text.Children.Add(meta);
            SetColumn(text, 1);
            Children.Add(text);
            ApplyPalette(ReportsPalette.Light);
        }

        public ReportsPalette Palette
        {
            get => (ReportsPalette)GetValue(PaletteProperty);
            set => SetValue(PaletteProperty, value);
        }

        private static void OnPaletteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ReportListRow row) row.ApplyPalette(e.NewValue as ReportsPalette ?? ReportsPalette.Light);
        }

        private void ApplyPalette(ReportsPalette p)
        {
            _dot.SetBinding(Shape.FillProperty, new Binding(nameof(ReportListItemViewModel.Outcome))
                { Converter = OutcomeDotConverter.Instance, ConverterParameter = p });
            _summary.Foreground = p.Text;
            _time.Foreground = p.TextSecondary;
            _sep.Foreground = p.Muted;
            _model.Foreground = p.TextSecondary;
            _other.BorderBrush = p.BorderStrongBrush;
            _other.Background = p.SelfChipBackground;
            _otherText.Foreground = p.TextSecondary;
        }

        private static TextBlock MetaText() => new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 0, 4, 0),
            TextTrimming = TextTrimming.CharacterEllipsis };
    }
}
