using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Views;

namespace RvtMcp.Plugin.Reports.Views
{
    // The plugin shells also compile RvtMcp.Plugin.Reports.Binding; name the WPF type explicitly.
    using Binding = System.Windows.Data.Binding;

    /// <summary>
    /// Compact mode: one column of optical glass report cards; the selected card opens in place. Only the open card
    /// has a body, and that body is kept for its detail object so scrolling it out of view and back does not rebuild it.
    /// </summary>
    internal sealed class ReportsCompactView : DockPanel, IDisposable
    {
        public static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached("Owner", typeof(ReportsCompactView),
            typeof(ReportsCompactView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

        private readonly ReportsViewModel _vm;
        private readonly ReportsPalette _palette;
        private readonly ReportBitmapCache _bitmapCache;
        private readonly ComboBox _filter;
        private readonly Button _import;
        private readonly TextBlock _count, _empty;
        private readonly ListBox _feed;
        private readonly Button _newReportsButton;
        private readonly DispatcherTimer _calendarTimer;
        private readonly HashSet<string> _newReports = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<ReportCard> _cards = new HashSet<ReportCard>();
        private CompactCardBody _body;
        private ReadingPosition _reading;
        private HashSet<string> _beforeIds;
        private int _restoreVersion;
        private bool _syncingFilter, _disposed;

        private sealed class ReadingPosition
        {
            public string Id;
            public double Top, Offset;
            public bool AtTop, Body;
            public List<string> Neighbours;
            public IInputElement Focused;
            public string FocusedReport;
        }

        public ReportsCompactView(ReportsViewModel viewModel, ReportsPalette palette = null, ReportBitmapCache bitmapCache = null)
        {
            _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _palette = palette ?? ReportsPalette.Light;
            _bitmapCache = bitmapCache ?? new ReportBitmapCache();
            var dict = ReportsStyles.DictionaryFor(_palette);

            _filter = new ComboBox { FontSize = 12, MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
            _filter.Items.Add(L.T("reports.filter.activeModel"));
            _filter.Items.Add(L.T("reports.filter.all"));
            AutomationProperties.SetName(_filter, L.T("reports.filter.label"));
            _filter.SelectionChanged += OnFilterSelected;
            _count = new TextBlock { FontSize = 11.5, Foreground = _palette.TextSecondary, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0) };
            SetDock(_count, Dock.Right);
            _import = ReportShareViews.ImportButton(_vm.ImportCommand, _palette);
            SetDock(_import, Dock.Right);
            var headPanel = new DockPanel();
            headPanel.Children.Add(_import);
            headPanel.Children.Add(_count);
            headPanel.Children.Add(new Border { Child = _filter, HorizontalAlignment = HorizontalAlignment.Left });
            var head = new Border { Padding = new Thickness(10, 8, 10, 8), Background = _palette.Side, BorderBrush = _palette.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1), Child = headPanel };
            SetDock(head, Dock.Top);
            Children.Add(head);

            var template = new FrameworkElementFactory(typeof(StackPanel));
            var dayFactory = new FrameworkElementFactory(typeof(ReportDayHeader));
            dayFactory.SetValue(ReportDayHeader.PaletteProperty, _palette);
            var cardFactory = new FrameworkElementFactory(typeof(ReportCard));
            cardFactory.SetValue(ReportCard.PaletteProperty, _palette);
            template.AppendChild(dayFactory);
            template.AppendChild(cardFactory);
            _feed = new ListBox
            {
                ItemsSource = _vm.Reports, Background = _palette.Feed, BorderThickness = new Thickness(0), Padding = new Thickness(8),
                ItemContainerStyle = (Style)dict[ReportsStyles.FeedItemKey],
                ItemTemplate = new DataTemplate { VisualTree = template },
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_feed, ScrollBarVisibility.Disabled);
            ScrollViewer.SetCanContentScroll(_feed, true);
            VirtualizingPanel.SetIsVirtualizing(_feed, true);
            VirtualizingPanel.SetScrollUnit(_feed, ScrollUnit.Pixel);
            KeyboardNavigation.SetTabNavigation(_feed, KeyboardNavigationMode.Continue);
            AutomationProperties.SetName(_feed, L.T("reports.list.label"));
            _feed.SetValue(OwnerProperty, this);
            _empty = new TextBlock { Margin = new Thickness(16, 24, 16, 16), Foreground = _palette.TextSecondary, TextWrapping = TextWrapping.Wrap };
            var feedArea = new Grid { Background = _palette.Feed };
            feedArea.Children.Add(ReportsScrolling.Smooth(_feed, 0.5));
            feedArea.Children.Add(_empty);
            _newReportsButton = new Button
            {
                Style = (Style)dict[ReportsStyles.ChipButtonKey],
                Background = _palette.NewPillBackground,
                BorderBrush = _palette.NewPillBorder,
                Foreground = _palette.NewPillForeground,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 6, 8, 0),
                Visibility = Visibility.Collapsed,
                Tag = "NewReportsButton",
                Effect = new DropShadowEffect { Color = _palette.ShadowColor, Direction = 270, ShadowDepth = 2, BlurRadius = 10, Opacity = _palette.ShadowOpacity }
            };
            _newReportsButton.Click += OnNewReportsClicked;
            // Overlay the feed: showing the notice must not resize the reading viewport.
            feedArea.Children.Add(_newReportsButton);
            Children.Add(feedArea);

            _vm.PropertyChanged += OnViewModelChanged;
            _vm.Reports.CollectionChanged += OnReportsChanged;
            _vm.ListUpdating += OnListUpdating;
            _vm.ListUpdated += OnListUpdated;
            _vm.RevealRequested += OnRevealRequested;
            _feed.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
            _calendarTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _calendarTimer.Tick += OnCalendarTick;
            Loaded += OnLoaded;
            IsVisibleChanged += OnVisibleChanged;
            SyncFilter();
            SyncList();
        }

        internal ReportsViewModel ViewModel => _vm;
        internal ReportsPalette Palette => _palette;
        internal bool IsRestoringReading => _reading != null;
        internal ComboBox Filter => _filter;
        internal Button ImportButton => _import;
        internal ListBox Feed => _feed;
        internal TextBlock CountText => _count;
        internal TextBlock EmptyTextBlock => _empty;
        internal CompactCardBody OpenBody => _body;

        internal void CaptureReadingPosition()
        {
            if (_disposed) return;
            if (IsLoaded && _reading == null) OnListUpdating(this, new ReportListUpdateEventArgs(false));
            if (_reading != null)
                _vm.CompactReadingPosition = new ReportReadingPosition { SelectedId = _body?.Detail.Report.ReportId,
                    AnchorId = _reading.Id, Top = _reading.Top, Offset = _reading.Offset, Body = _reading.Body,
                    AtTop = _reading.AtTop, Neighbours = _reading.Neighbours.ToList() };
        }

        public void Dispose()
        {
            if (_disposed) return;
            CaptureReadingPosition();
            _disposed = true;
            _vm.PropertyChanged -= OnViewModelChanged;
            _vm.Reports.CollectionChanged -= OnReportsChanged;
            _vm.ListUpdating -= OnListUpdating;
            _vm.ListUpdated -= OnListUpdated;
            _vm.RevealRequested -= OnRevealRequested;
            _calendarTimer.Stop();
            _calendarTimer.Tick -= OnCalendarTick;
            _newReportsButton.Click -= OnNewReportsClicked;
            _feed.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
            _restoreVersion++;
            _filter.SelectionChanged -= OnFilterSelected;
            _import.Command = null;
            Loaded -= OnLoaded;
            IsVisibleChanged -= OnVisibleChanged;
            _feed.ItemsSource = null;
            _feed.ClearValue(OwnerProperty);
            _cards.Clear();
            _body?.Dispose();
            _body = null;
        }

        internal void Register(ReportCard card) { _cards.Add(card); }
        internal void Unregister(ReportCard card) { _cards.Remove(card); }
        internal void Toggle(ReportListItemViewModel item) { if (!_disposed) _vm.SelectReport(item); }

        /// <summary>One open body at a time, reused as long as the same detail stays selected.</summary>
        internal CompactCardBody BodyFor(ReportDetailViewModel detail)
        {
            if (detail == null) return null;
            if (_body != null && ReferenceEquals(_body.Detail, detail)) return _body;
            _body?.Dispose();
            _body = new CompactCardBody(_vm, detail, _palette, _bitmapCache);
            return _body;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _calendarTimer.Start();
            var saved = _vm.CompactReadingPosition;
            _vm.CompactReadingPosition = null;
            if (saved != null && saved.SelectedId == _vm.SelectedReport?.ReportId)
            {
                _reading = new ReadingPosition { Id = saved.AnchorId, AtTop = saved.AtTop, Offset = saved.Offset,
                    Body = saved.Body, Top = saved.Top, Neighbours = saved.Neighbours };
                QueueRestore();
                return;
            }
            if (_reading != null) QueueRestore();
            else ScrollToSelection();
        }

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible)
            {
                _calendarTimer.Start();
                _vm.RefreshDates();
                if (_reading != null) QueueRestore();
            }
            else _calendarTimer.Stop();
        }

        private void OnCalendarTick(object sender, EventArgs e) { if (!_disposed && IsVisible) _vm.RefreshDates(); }

        private void OnFilterSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_disposed || _syncingFilter) return;
            _vm.Filter = _filter.SelectedIndex == 1 ? ReportFilter.All : ReportFilter.ActiveModel;
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            switch (e.PropertyName)
            {
                case nameof(ReportsViewModel.Filter): SyncFilter(); break;
                case nameof(ReportsViewModel.EmptyText): SyncList(); break;
                case nameof(ReportsViewModel.SelectedReport):
                case nameof(ReportsViewModel.SelectedDetail): RefreshCards(); break;
                case nameof(ReportsViewModel.CompactChangesExpanded):
                case nameof(ReportsViewModel.IsDeleteConfirmationPending):
                case nameof(ReportsViewModel.DeleteLabel): _body?.Sync(); break;
            }
        }

        private void OnRevealRequested(object sender, EventArgs e) { if (!_disposed) ScrollToSelection(); }

        private void OnReportsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (!_disposed) SyncList();
        }

        private void SyncFilter()
        {
            _syncingFilter = true;
            _filter.SelectedIndex = _vm.Filter == ReportFilter.All ? 1 : 0;
            _syncingFilter = false;
        }

        private void SyncList()
        {
            var empty = _vm.Reports.Count == 0;
            _count.Text = L.T("reports.list.count", ("count", _vm.Reports.Count));
            _empty.Text = empty ? _vm.EmptyText : "";
            _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            _feed.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshCards()
        {
            foreach (var card in new List<ReportCard>(_cards)) card.Refresh();
            if (_vm.SelectedDetail == null && _body != null)
            {
                _body.Dispose();
                _body = null;
            }
        }

        private void OnListUpdating(object sender, ReportListUpdateEventArgs e)
        {
            if (_disposed || !IsLoaded) return;
            _beforeIds = new HashSet<string>(_vm.Reports.Select(r => r.ReportId), StringComparer.Ordinal);
            if (_reading != null) return;
            var viewer = HistoryChrome.FindScrollViewer(_feed);
            if (viewer == null) return;
            HistoryChrome.StopWheel(viewer);
            var card = _cards.Where(c => c.IsLoaded && c.ActualHeight > 0)
                .Select(c => new { Card = c, Top = c.TranslatePoint(new Point(), viewer).Y })
                .Where(c => c.Top < viewer.ViewportHeight && c.Top + c.Card.ActualHeight > 0)
                .OrderBy(c => c.Top).FirstOrDefault()?.Card;
            var item = card?.DataContext as ReportListItemViewModel;
            var body = item != null && ReferenceEquals(item, _vm.SelectedReport) && _body != null;
            FrameworkElement anchor = body ? (FrameworkElement)_body.Body : card;
            var index = item == null ? 0 : _vm.Reports.IndexOf(item);
            _reading = new ReadingPosition { Id = item?.ReportId, AtTop = viewer.VerticalOffset < 0.5,
                Offset = viewer.VerticalOffset, Body = body, Top = anchor?.TranslatePoint(new Point(), viewer).Y ?? 0,
                Neighbours = _vm.Reports.Skip(index).Concat(_vm.Reports.Take(index).Reverse()).Select(r => r.ReportId).ToList(),
                Focused = _feed.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null,
                FocusedReport = (_cards.FirstOrDefault(c => c.IsKeyboardFocusWithin)?.DataContext as ReportListItemViewModel)?.ReportId };
        }

        private void OnListUpdated(object sender, ReportListUpdateEventArgs e)
        {
            if (_disposed || _reading == null) return;
            var ids = new HashSet<string>(_vm.Reports.Select(r => r.ReportId), StringComparer.Ordinal);
            _newReports.RemoveWhere(id => !ids.Contains(id));
            if (_reading.AtTop) _newReports.Clear();
            else if (e.FromRefresh && _beforeIds?.Count > 0)
                foreach (var id in ids) if (!_beforeIds.Contains(id)) _newReports.Add(id);
            SyncNewReports();
            if (IsVisible) QueueRestore();
        }

        private void QueueRestore()
        {
            var version = ++_restoreVersion;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => RestoreReading(version)));
        }

        private void RestoreReading(int version)
        {
            if (_disposed || !IsVisible || version != _restoreVersion || _reading == null) return;
            var position = _reading;
            var viewer = HistoryChrome.FindScrollViewer(_feed);
            if (viewer == null) { _reading = null; return; }
            HistoryChrome.StopWheel(viewer);
            var item = position.Neighbours.Select(id => _vm.Reports.FirstOrDefault(r => r.ReportId == id)).FirstOrDefault(r => r != null);
            if (position.AtTop)
            {
                _feed.UpdateLayout();
                RestoreFocus(position);
                viewer.ScrollToTop();
            }
            else if (item != null)
            {
                _feed.ScrollIntoView(item);
                _feed.UpdateLayout();
                FindCard(item)?.Refresh();
                _feed.UpdateLayout();
                RestoreFocus(position);
                for (var pass = 0; pass < 3; pass++)
                {
                    var card = FindCard(item);
                    FrameworkElement anchor = position.Body && item.ReportId == position.Id && card?.IsOpen == true ? _body?.Body : card;
                    if (anchor == null) break;
                    var delta = anchor.TranslatePoint(new Point(), viewer).Y - (item.ReportId == position.Id ? position.Top : 0);
                    if (Math.Abs(delta) < 0.5) break;
                    viewer.ScrollToVerticalOffset(viewer.VerticalOffset + delta);
                    _feed.UpdateLayout();
                }
            }
            else viewer.ScrollToVerticalOffset(position.Offset);
            _feed.UpdateLayout();
            _reading = null;
        }

        private ReportCard FindCard(ReportListItemViewModel item) => item == null ? null
            : Descendant<ReportCard>(_feed.ItemContainerGenerator.ContainerFromItem(item));

        private void RestoreFocus(ReadingPosition position)
        {
            if (position.Focused == null || !IsVisible) return;
            var card = FindCard(_vm.Reports.FirstOrDefault(r => r.ReportId == (position.FocusedReport ?? position.Id)));
            card?.Refresh();
            if (card == null || card.IsKeyboardFocusWithin) return;
            if (BelongsTo(position.Focused as DependencyObject, card)) Keyboard.Focus(position.Focused);
            else card.Header.Focus();
        }

        private static bool BelongsTo(DependencyObject element, DependencyObject parent)
        {
            while (element != null)
            {
                if (ReferenceEquals(element, parent)) return true;
                element = element is Visual ? VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        private static T Descendant<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent is T match) return match;
            if (parent == null) return null;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = Descendant<T>(VisualTreeHelper.GetChild(parent, i));
                if (child != null) return child;
            }
            return null;
        }

        private void SyncNewReports()
        {
            var wasVisible = _newReportsButton.Visibility == Visibility.Visible;
            var text = L.T("reports.newReports", ("count", _newReports.Count));
            _newReportsButton.Content = text;
            _newReportsButton.ToolTip = text;
            AutomationProperties.SetName(_newReportsButton, text);
            _newReportsButton.Visibility = _newReports.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!wasVisible && _newReports.Count > 0) ReportMotion.FadeIn(_newReportsButton);
        }

        private void OnNewReportsClicked(object sender, RoutedEventArgs e)
        {
            _restoreVersion++;
            _reading = null;
            _newReports.Clear();
            SyncNewReports();
            var viewer = HistoryChrome.FindScrollViewer(_feed);
            HistoryChrome.StopWheel(viewer);
            viewer?.ScrollToTop();
            _feed.UpdateLayout();
            FindCard(_vm.Reports.FirstOrDefault())?.Header.Focus();
            viewer?.ScrollToTop();
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_reading == null && _newReports.Count > 0 && HistoryChrome.FindScrollViewer(_feed)?.VerticalOffset < 0.5)
            {
                _newReports.Clear();
                SyncNewReports();
            }
        }

        private void ScrollToSelection()
        {
            var selected = _vm.SelectedReport;
            if (selected == null || !IsLoaded) return;
            var version = ++_restoreVersion;
            _reading = null;
            HistoryChrome.StopWheel(HistoryChrome.FindScrollViewer(_feed));
            _feed.ScrollIntoView(selected);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_disposed || version != _restoreVersion || !ReferenceEquals(_vm.SelectedReport, selected)) return;
                foreach (var card in _cards)
                    if (ReferenceEquals(card.DataContext, selected)) { card.Header.BringIntoView(); break; }
            }));
        }
    }

    internal sealed class ReportDayHeader : Border
    {
        public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
            nameof(Palette), typeof(ReportsPalette), typeof(ReportDayHeader),
            new PropertyMetadata(ReportsPalette.Light, OnPaletteChanged));

        private readonly TextBlock _label;

        public ReportDayHeader()
        {
            Padding = new Thickness(3, 7, 3, 5);
            Margin = new Thickness(0, 2, 0, 5);
            BorderThickness = new Thickness(0, 0, 0, 1);
            IsHitTestVisible = false;
            Focusable = false;
            _label = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, Tag = "ReportDayHeader", IsHitTestVisible = false };
            _label.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.DayHeading)));
            Child = _label;
            SetBinding(VisibilityProperty, new Binding(nameof(ReportListItemViewModel.HasDayHeading)) { Converter = new BooleanToVisibilityConverter() });
            SetBinding(AutomationProperties.NameProperty, new Binding(nameof(ReportListItemViewModel.DayHeading)));
            ApplyPalette(ReportsPalette.Light);
        }

        public ReportsPalette Palette
        {
            get => (ReportsPalette)GetValue(PaletteProperty);
            set => SetValue(PaletteProperty, value);
        }

        private static void OnPaletteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ReportDayHeader h) h.ApplyPalette(e.NewValue as ReportsPalette ?? ReportsPalette.Light);
        }

        private void ApplyPalette(ReportsPalette p)
        {
            BorderBrush = p.BorderBrush;
            _label.Foreground = p.TextSecondary;
        }
    }

    /// <summary>One compact-mode optical glass card; binds to <see cref="ReportListItemViewModel"/> and asks the view for its open body.</summary>
    internal sealed class ReportCard : Border
    {
        public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
            nameof(Palette), typeof(ReportsPalette), typeof(ReportCard),
            new PropertyMetadata(ReportsPalette.Light, OnPaletteChanged));

        private readonly Button _header;
        private readonly Border _bodyHost, _topHighlight;
        private readonly Ellipse _dot;
        private readonly TextBlock _summary, _time, _sub, _updated;
        private ReportsCompactView _owner;
        private ReportsPalette _palette = ReportsPalette.Light;

        public ReportCard()
        {
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(7);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 5, 0, 0) };
            grid.Children.Add(_dot);
            _summary = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            _summary.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.Summary)));
            Grid.SetColumn(_summary, 1);
            grid.Children.Add(_summary);
            _time = new TextBlock { FontSize = 11, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            _time.Tag = "ReportCardTime";
            _time.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.CompactTimeText)));
            _time.SetBinding(ToolTipProperty, new Binding(nameof(ReportListItemViewModel.TimeTooltip)));
            Grid.SetColumn(_time, 2);
            grid.Children.Add(_time);
            _sub = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0), Tag = "OtherModelLine",
                TextTrimming = TextTrimming.CharacterEllipsis };
            _sub.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.ModelName))
                { StringFormat = "{0} · " + L.T("reports.list.otherModel").Replace("{", "{{").Replace("}", "}}") });
            _sub.SetBinding(VisibilityProperty, new Binding(nameof(ReportListItemViewModel.IsOtherModel)) { Converter = new BooleanToVisibilityConverter() });
            Grid.SetRow(_sub, 1);
            Grid.SetColumn(_sub, 1);
            Grid.SetColumnSpan(_sub, 2);
            grid.Children.Add(_sub);
            _updated = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, Tag = "ReportUpdated" };
            _updated.SetBinding(TextBlock.TextProperty, new Binding(nameof(ReportListItemViewModel.UpdatedText)));
            _updated.SetBinding(VisibilityProperty, new Binding(nameof(ReportListItemViewModel.IsUpdated)) { Converter = new BooleanToVisibilityConverter() });
            _updated.SetBinding(ToolTipProperty, new Binding(nameof(ReportListItemViewModel.UpdatedText)));
            Grid.SetRow(_updated, 2);
            Grid.SetColumn(_updated, 1);
            Grid.SetColumnSpan(_updated, 2);
            grid.Children.Add(_updated);

            _header = new Button { Content = grid };
            _header.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(ReportListItemViewModel.Summary)));
            _header.Click += (s, e) => _owner?.Toggle(DataContext as ReportListItemViewModel);
            _bodyHost = new Border();
            _topHighlight = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 0, 6, 0), IsHitTestVisible = false };

            var stack = new StackPanel();
            stack.Children.Add(_header);
            stack.Children.Add(_bodyHost);
            var layer = new Grid();
            layer.Children.Add(stack);
            layer.Children.Add(_topHighlight);
            Child = layer;

            ApplyPalette(ReportsPalette.Light);

            Loaded += (s, e) =>
            {
                _owner = (ReportsCompactView)GetValue(ReportsCompactView.OwnerProperty);
                _owner?.Register(this);
                Refresh();
            };
            Unloaded += (s, e) =>
            {
                _owner?.Unregister(this);
                _owner = null;
                if (_bodyHost.Child != null) _bodyHost.Child = null;
            };
            DataContextChanged += (s, e) => Refresh();
        }

        public ReportsPalette Palette
        {
            get => (ReportsPalette)GetValue(PaletteProperty);
            set => SetValue(PaletteProperty, value);
        }

        internal Button Header => _header;
        internal bool IsOpen => _bodyHost.Child != null;

        private static void OnPaletteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ReportCard card) card.ApplyPalette(e.NewValue as ReportsPalette ?? ReportsPalette.Light);
        }

        private void ApplyPalette(ReportsPalette p)
        {
            _palette = p;
            Background = p.CardBackground;
            BorderBrush = IsOpen ? p.CardOpenBorder : p.BorderBrush;
            _topHighlight.Background = p.GlassInnerTopHighlight;
            _header.Style = (Style)ReportsStyles.DictionaryFor(p)[ReportsStyles.CardHeaderKey];
            _dot.SetBinding(Shape.FillProperty, new Binding(nameof(ReportListItemViewModel.Outcome))
                { Converter = OutcomeDotConverter.Instance, ConverterParameter = p });
            _summary.Foreground = p.Text;
            _time.Foreground = p.TextSecondary;
            _sub.Foreground = p.TextSecondary;
            _updated.Foreground = p.TextSecondary;
        }

        internal void Refresh()
        {
            if (_owner == null) _owner = GetValue(ReportsCompactView.OwnerProperty) as ReportsCompactView;
            var item = DataContext as ReportListItemViewModel;
            var vm = _owner?.ViewModel;
            var open = vm != null && item != null && ReferenceEquals(item, vm.SelectedReport);
            BorderBrush = open ? _palette.CardOpenBorder : _palette.BorderBrush;
            var body = open ? _owner.BodyFor(vm.SelectedDetail) : null;
            if (ReferenceEquals(_bodyHost.Child, body)) return;
            if (body != null && body.Parent is Border previous && !ReferenceEquals(previous, _bodyHost)) previous.Child = null;
            _bodyHost.Child = body;
            if (body != null && _owner != null && !_owner.IsRestoringReading) ReportMotion.FadeIn(body);
        }
    }

    /// <summary>Open card content: meta with Quick Preview / Delete at its right, then body, history, changes chip and list.</summary>
    internal sealed class CompactCardBody : StackPanel, IDisposable
    {
        private readonly ReportsViewModel _vm;
        private readonly ReportsPalette _palette;
        private readonly ReportBodyView _body;
        private readonly ReportImagesStrip _images;
        private readonly ReportHistoryView _history;
        private readonly ToggleButton _quickPreview;
        private readonly Button _chip, _delete, _share;
        private readonly ReportRebindBanner _banner;
        private readonly TextBlock _arrow;
        private readonly Border _changesHost;
        private bool _disposed;

        public CompactCardBody(ReportsViewModel viewModel, ReportDetailViewModel detail, ReportsPalette palette = null, ReportBitmapCache bitmapCache = null)
        {
            _vm = viewModel;
            _palette = palette ?? ReportsPalette.Light;
            var dict = ReportsStyles.DictionaryFor(_palette);
            Detail = detail;
            Margin = new Thickness(26, 0, 10, 10);

            var meta = new WrapPanel();
            meta.Children.Add(Spaced(ReportsStyles.Pill(detail.Outcome, detail.OutcomeLabel, _palette)));
            if (!string.IsNullOrEmpty(detail.ModelName))
                meta.Children.Add(Spaced(new TextBlock { Text = detail.ModelName, FontSize = 11.5, Foreground = _palette.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center }));
            meta.Children.Add(Spaced(ReportsStyles.SelfReportedChip(L.T("reports.detail.unverifiedShort"), _palette)));
            foreach (var chip in ReportShareViews.Chips(detail, _palette)) meta.Children.Add(Spaced(chip));
            _quickPreview = ReportsStyles.QuickPreviewButton(_vm, _palette);
            _quickPreview.Width = _quickPreview.MinWidth = _quickPreview.Height = 24;
            _delete = ReportsStyles.DeleteButton(_vm.DeleteCommand);
            _share = ReportShareViews.ShareButton(_vm.ShareCommand, _palette);
            _share.Width = _share.MinWidth = _share.Height = 24;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 0, 0) };
            actions.Children.Add(_share);
            actions.Children.Add(_quickPreview);
            actions.Children.Add(_delete);
            DockPanel.SetDock(actions, Dock.Right);
            var top = new DockPanel();
            top.Children.Add(actions);
            top.Children.Add(meta);
            Children.Add(top);

            _banner = new ReportRebindBanner(_vm, _palette) { Margin = new Thickness(0, 8, 0, 0) };
            Children.Add(_banner);
            var note = ReportShareViews.NoteBox(detail, _palette);
            if (note != null) { note.Margin = new Thickness(0, 8, 0, 0); Children.Add(note); }
            _body = new ReportBodyView(_palette) { Margin = new Thickness(0, 8, 0, 0) };
            _body.SetDetail(detail);
            Children.Add(_body);
            _images = new ReportImagesStrip(bitmapCache, _palette, compact: true, () => _vm.IsWindowVisible, _vm.MediaRuntime);
            _images.SetDetail(detail);
            Children.Add(_images);
            _history = new ReportHistoryView(_vm, _palette);
            _history.SetDetail(detail);
            // Imported reports have no History on this machine (RC-UI-03).
            if (detail.IsImported) _history.Visibility = Visibility.Collapsed;
            Children.Add(_history);

            var changes = detail.Changes;
            if (!string.IsNullOrEmpty(changes.ScopeText))
            {
                var scope = Note(changes.ScopeText, _palette.TextSecondary);
                scope.Tag = "ChangesScope";
                Children.Add(scope);
            }
            _changesHost = new Border { BorderBrush = _palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 6, 0, 0), Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            if (changes.HasData && ReportChangesView.Total(changes) > 0)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new TextBlock { Text = L.T("reports.changes.chipTitle"), Foreground = _palette.Text, Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center });
                foreach (var badge in ReportChangesView.Badges(changes, _palette)) content.Children.Add(badge);
                _arrow = new TextBlock { Foreground = _palette.TextSecondary, VerticalAlignment = VerticalAlignment.Center };
                content.Children.Add(_arrow);
                _chip = new Button { Style = (Style)dict[ReportsStyles.ChipButtonKey], Content = content, Margin = new Thickness(0, 8, 0, 0) };
                AutomationProperties.SetName(_chip, changes.ChipText);
                _chip.Click += (s, e) => _vm.CompactChangesExpanded = !_vm.CompactChangesExpanded;
                Children.Add(_chip);
                Children.Add(_changesHost);
            }
            else
            {
                Children.Add(Note(changes.NoteText, _palette.TextSecondary));
                if (!string.IsNullOrEmpty(changes.IncompleteText)) Children.Add(Note(changes.IncompleteText, _palette.WarningText));
                if (!string.IsNullOrEmpty(changes.TruncatedText)) Children.Add(Note(changes.TruncatedText, _palette.TextSecondary));
            }
            Sync();
        }

        public ReportDetailViewModel Detail { get; }
        internal ReportBodyView Body => _body;
        internal ReportImagesStrip Images => _images;
        internal Button Chip => _chip;
        internal ToggleButton QuickPreviewButton => _quickPreview;
        internal Button DeleteButton => _delete;
        internal Button ShareButton => _share;
        internal ReportRebindBanner RebindBanner => _banner;
        internal ReportHistoryView History => _history;
        internal ReportChangesView ChangesView => _changesHost.Child as ReportChangesView;
        internal bool ChangesVisible => _changesHost.Visibility == Visibility.Visible;

        internal void Sync()
        {
            if (_disposed) return;
            if (_chip != null)
            {
                var expanded = _vm.CompactChangesExpanded;
                _arrow.Text = expanded ? "▴" : "▾";
                if (expanded && _changesHost.Child == null) _changesHost.Child = new ReportChangesView(Detail.Changes, _palette);
                _changesHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            }
            var pending = _vm.IsDeleteConfirmationPending;
            ReportsStyles.SyncDeleteButton(_delete, pending, _vm.DeleteLabel, _palette);
            _delete.Height = 24;
            if (pending)
            {
                _delete.ClearValue(WidthProperty);
                _delete.ClearValue(MinWidthProperty);
                _delete.FontSize = 11.5;
                _delete.Padding = new Thickness(8, 1, 8, 1);
            }
            else
            {
                _delete.Width = _delete.MinWidth = 24;
                _delete.FontSize = 12;
                _delete.ClearValue(Control.PaddingProperty);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            (_quickPreview as IDisposable)?.Dispose();
            _delete.Command = null;
            _share.Command = null;
            _banner.Dispose();
            _images.Dispose();
            _history.Dispose();
            if (Parent is Border host) host.Child = null;
        }

        private static TextBlock Note(string text, Brush foreground) => new TextBlock
        {
            Text = text, FontSize = 12, Foreground = foreground, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Tag = "ChangesNote"
        };

        private static FrameworkElement Spaced(FrameworkElement element)
        {
            element.Margin = new Thickness(0, 2, 8, 2);
            element.VerticalAlignment = VerticalAlignment.Center;
            return element;
        }
    }
}
