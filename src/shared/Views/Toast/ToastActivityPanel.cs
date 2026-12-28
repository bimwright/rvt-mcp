using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>Three-row live view: follow the tail, or preserve the reader's older-call scroll position.</summary>
    internal sealed class ToastActivityPanel : Border
    {
        internal const int VisibleEntryCount = 3;
        internal const double EntryHeight = 42;

        private static readonly CubicEase EaseOutCubic = FreezeEase(new CubicEase { EasingMode = EasingMode.EaseOut });
        private static readonly QuadraticEase EaseOutQuad = FreezeEase(new QuadraticEase { EasingMode = EasingMode.EaseOut });
        private static readonly BackEase EaseOutBack = FreezeEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.8 });
        private static readonly CornerRadius SuccessDotRadius = new CornerRadius(4);
        private static readonly CornerRadius FailureDotRadius = new CornerRadius(1.5);
        private static readonly CornerRadius CardCornerRadius = new CornerRadius(McpToastTheme.ActivityCardCornerRadius);

        [ThreadStatic] private static Style _cachedContainerStyle;
        [ThreadStatic] private static DataTemplate _cachedRowTemplate;

        private readonly ListBox _list;
        private readonly ActivityListAdapter _items = new ActivityListAdapter();
        private readonly TextBlock _heading;
        private readonly Func<bool> _motionEnabled;
        private ToastPalette _palette;
        private readonly string[] _outcomeLabels = new string[6];
        private ScrollViewer _scrollViewer;
        private ScrollBar _verticalBar;
        private DispatcherTimer _scrollFadeTimer;
        private bool _scrollExpanded;
        private int _scrollFadeGeneration;
        private int _arrivalGeneration;
        private readonly List<FrameworkElement> _arrivalTargets = new List<FrameworkElement>();
        private Border _arrivalDot;
        private Border _pressedReportCard;
        private ToastActivityEntry _pressedReport;
        private int _lastHeadingCount = -1;

        /// <summary>
        /// A report row was clicked (pressed and released on the same row). Only report rows are clickable;
        /// the value is that row's report id.
        /// </summary>
        internal event Action<string> ReportOpened;

        /// <summary>True while a newly arrived row is still sliding/fading in.</summary>
        internal bool IsArrivalAnimating { get; private set; }

        internal ToastPalette CurrentPalette => _palette;

        public ToastActivityPanel(Func<bool> motionEnabled = null, bool isDark = false)
        {
            _motionEnabled = motionEnabled ?? McpToastWindow.DefaultMotionEnabled;
            _palette = ToastPalette.For(isDark);
            CacheOutcomeLabels();
            BorderBrush = _palette.HairlineBorder;
            SetHeaderBelow(false);
            Cursor = Cursors.Arrow;
            Focusable = false;
            var content = new StackPanel();
            _heading = new TextBlock
            {
                FontSize = 10, FontWeight = FontWeights.SemiBold,
                Foreground = _palette.TextSecondary, Margin = new Thickness(0, 0, 0, 4)
            };
            content.Children.Add(_heading);
            var styles = ToastScrollBarStyles.Create();
            _list = new ListBox
            {
                Style = (Style)styles["ToastActivityList"], Height = 0,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ItemContainerStyle = GetContainerStyle(),
                ItemTemplate = GetRowTemplate(),
                ItemsSource = _items,
                Tag = this
            };
            _list.Resources.MergedDictionaries.Add(styles);
            _list.ItemContainerGenerator.StatusChanged += OnContainerStatusChanged;
            content.Children.Add(_list);
            Child = content;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            PreviewMouseMove += OnPointerMove;
            PreviewMouseWheel += OnMouseWheel;
            _list.PreviewMouseLeftButtonDown += OnReportRowPressed;
            _list.PreviewMouseLeftButtonUp += OnReportRowReleased;
            _list.MouseLeave += (_, __) => ReleaseReportRow();
        }

        /// <summary>Puts the gap and the divider on the side of the card's header.</summary>
        internal void SetHeaderBelow(bool below)
        {
            Margin = Padding = below ? new Thickness(0, 0, 0, 6) : new Thickness(0, 6, 0, 0);
            BorderThickness = below ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0);
        }

        private void CacheOutcomeLabels()
        {
            _outcomeLabels[0] = L.T("toast.activity.success");
            _outcomeLabels[1] = L.T("toast.activity.failed");
            _outcomeLabels[2] = L.T("toast.activity.capture");
            _outcomeLabels[3] = L.T("toast.activity.report");
            _outcomeLabels[4] = L.T("toast.activity.waiting");
            _outcomeLabels[5] = L.T("toast.activity.cancelled");
        }

        internal string GetOutcomeLabel(ToastActivityEntry entry)
        {
            var idx = entry.IsError ? 1
                : entry.IsWaiting ? 4
                : entry.IsCancelled ? 5
                : entry.IsReport ? 3
                : entry.IsCapture ? 2 : 0;
            return _outcomeLabels[idx];
        }

        private static Border OutcomeCardAt(object source)
        {
            for (var node = source as DependencyObject; node != null;
                 node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            {
                if (node is Border border && Equals(border.Tag, "OutcomeCard"))
                    return border;
            }
            return null;
        }

        private void OnReportRowPressed(object sender, MouseButtonEventArgs e)
        {
            ReleaseReportRow();
            var card = OutcomeCardAt(e.OriginalSource);
            if (!(card?.DataContext is ToastActivityEntry entry) || !entry.IsReport)
                return;
            _pressedReportCard = card;
            _pressedReport = entry;
            card.RenderTransformOrigin = new Point(0.5, 0.5);
            card.RenderTransform = new ScaleTransform(0.985, 0.985); // pressed: the row sinks slightly
            e.Handled = true;
        }

        private void OnReportRowReleased(object sender, MouseButtonEventArgs e)
        {
            var entry = _pressedReport;
            var card = OutcomeCardAt(e.OriginalSource);
            ReleaseReportRow();
            if (entry == null || card == null || !ReferenceEquals(card.DataContext, entry))
                return;
            e.Handled = true;
            ReportOpened?.Invoke(entry.ReportId);
        }

        private void ReleaseReportRow()
        {
            if (_pressedReportCard != null)
                _pressedReportCard.RenderTransform = Transform.Identity;
            _pressedReportCard = null;
            _pressedReport = null;
        }

        private static readonly DependencyProperty EntriesProperty = DependencyProperty.Register(
            nameof(Entries), typeof(IReadOnlyList<ToastActivityEntry>), typeof(ToastActivityPanel),
            new PropertyMetadata(ToastActivityLog.Freeze(null)));
        public IReadOnlyList<ToastActivityEntry> Entries
        {
            get => (IReadOnlyList<ToastActivityEntry>)GetValue(EntriesProperty);
            private set => SetValue(EntriesProperty, value);
        }

        // "Activity · 1 calls" read wrong; one call has its own string.
        internal static string HeadingText(int count)
            => L.T(count == 1 ? "toast.activity.recent.one" : "toast.activity.recent", ("count", count));

        private void UpdateHeading(int count, bool force = false)
        {
            if (!force && count == _lastHeadingCount)
                return;
            _lastHeadingCount = count;
            _heading.Text = HeadingText(count);
        }

        internal void SetEntries(IReadOnlyList<ToastActivityEntry> entries)
        {
            CancelArrival();
            var list = entries ?? ToastActivityLog.Freeze(null);
            Entries = list;
            UpdateHeading(list.Count);
            _items.Replace(list);
            var targetHeight = Math.Min(VisibleEntryCount, list.Count) * EntryHeight;
            if (Math.Abs(_list.Height - targetHeight) > 0.1)
            {
                _list.Height = targetHeight;
                InvalidateMeasure();
            }
            if (list.Count == 0)
                StopScrollCue();
            else
                SyncVisibleRails();
        }

        internal void RefreshLocalization()
        {
            CacheOutcomeLabels();
            UpdateHeading(Entries.Count, force: true);
            RefreshRealizedRows(themeChanged: false);
        }

        internal void SetDarkTheme(bool isDark)
        {
            var palette = ToastPalette.For(isDark);
            if (ReferenceEquals(_palette, palette))
                return;
            _palette = palette;
            BorderBrush = palette.HairlineBorder;
            _heading.Foreground = palette.TextSecondary;
            RefreshRealizedRows(themeChanged: true);
        }

        private void RefreshRealizedRows(bool themeChanged)
        {
            WalkRows(_list, row =>
            {
                if (themeChanged)
                    row.ApplyTheme(_palette);
                else
                    row.RefreshLocalization(this);
            });
        }

        private static void WalkRows(DependencyObject root, Action<ToastActivityRow> visit)
        {
            if (root == null) return;
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ToastActivityRow row)
                    visit(row);
                else
                    WalkRows(child, visit);
            }
        }

        internal void UpdateEntries(IReadOnlyList<ToastActivityEntry> entries)
        {
            var list = entries ?? ToastActivityLog.Freeze(null);
            if (_items.IsSameSnapshot(list))
                return;
            EnsureScrollViewer();
            // Commit any pending wheel/thumb command only when layout is actually dirty.
            if (!_list.IsMeasureValid || !_list.IsArrangeValid)
                _list.UpdateLayout();
            var offset = _scrollViewer?.VerticalOffset ?? 0;
            var followTail = _scrollViewer == null || _scrollViewer.ScrollableHeight - offset <= 0.5;
            var oldHeight = _list.Height;
            var newHeight = Math.Min(VisibleEntryCount, list.Count) * EntryHeight;
            var heightChanged = Math.Abs(newHeight - oldHeight) > 0.1;

            var arrivalRunning = IsArrivalAnimating;
            if (!followTail || !arrivalRunning || list.Count == 0)
                CancelArrival();
            Entries = list;
            UpdateHeading(list.Count);
            var appended = _items.TryAppend(list);
            if (!appended)
                _items.Replace(list);
            if (heightChanged)
            {
                _list.Height = newHeight;
                InvalidateMeasure();
            }

            if (list.Count == 0)
            {
                StopScrollCue();
                return;
            }

            if (followTail)
            {
                EnsureScrollViewer();
                _scrollViewer?.ScrollToEnd();
                // During rapid bursts while an arrival animation is already in flight (or when reduced motion is active
                // with stable height), skip synchronous UpdateLayout() and clock restarts — WPF's next frame lays out
                // the recycled visible rows once per frame instead of synchronously on every tool call.
                if (IsVisible && _motionEnabled() && !arrivalRunning)
                {
                    _list.UpdateLayout();
                    SyncVisibleRails();
                    PlayArrival((_scrollViewer?.VerticalOffset ?? 0) - offset);
                }
                else if (heightChanged)
                {
                    _list.UpdateLayout();
                    SyncVisibleRails();
                }
            }
            else
            {
                if (!appended)
                {
                    _scrollViewer.ScrollToVerticalOffset(offset);
                    _list.UpdateLayout();
                }
                SyncVisibleRails();
                // The reader keeps their place; only hint, through the scroll bar, that the list grew.
                RevealScrollCue();
            }
        }

        /// <summary>
        /// A new result follows the tail: the rows glide up by the distance the list just scrolled,
        /// and the new row fades in while its outcome dot pops. Nothing here changes layout, the
        /// scroll offset or the card size, so it is purely a transform/opacity overlay that is
        /// removed when it ends or when anything else touches the list.
        /// </summary>
        private void PlayArrival(double scrolled)
        {
            if (!_motionEnabled() || !IsVisible || _items.Count == 0)
                return;
            var count = _items.Count;
            var last = _list.ItemContainerGenerator.ContainerFromIndex(count - 1) as FrameworkElement;
            if (last == null)
                return;

            var generation = ++_arrivalGeneration;
            var shift = Math.Min(Math.Max(scrolled, 0), EntryHeight * VisibleEntryCount);
            var duration = TimeSpan.FromMilliseconds(200);
            IsArrivalAnimating = true;

            var start = Math.Max(0, count - VisibleEntryCount - 4);
            for (var i = start; i < count; i++)
            {
                var row = _list.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                if (row == null)
                    continue;
                var isNew = ReferenceEquals(row, last);
                var from = isNew ? (shift > 0.5 ? shift : 10) : shift;
                if (from < 0.5)
                    continue;
                var move = new TranslateTransform(0, from);
                row.RenderTransform = move;
                _arrivalTargets.Add(row);
                var slide = new DoubleAnimation(from, 0, duration) { EasingFunction = EaseOutCubic, FillBehavior = FillBehavior.Stop };
                if (isNew)
                {
                    slide.Completed += (_, __) =>
                    {
                        if (generation == _arrivalGeneration)
                            CancelArrival();
                    };
                    row.Opacity = 0;
                    row.BeginAnimation(OpacityProperty,
                        new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutCubic, FillBehavior = FillBehavior.Stop });
                }
                move.BeginAnimation(TranslateTransform.YProperty, slide);
            }

            // Outcome dot: direct field lookup (zero recursive visual tree walk).
            var visualRow = RowOf(last);
            var dot = visualRow?.Dot;
            if (dot != null)
            {
                var scale = new ScaleTransform(0.3, 0.3);
                dot.RenderTransformOrigin = new Point(0.5, 0.5);
                dot.RenderTransform = scale;
                _arrivalDot = dot;
                var pop = new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = EaseOutBack,
                    FillBehavior = FillBehavior.Stop
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }

        /// <summary>Remove every arrival transform/clock and restore the resting state.</summary>
        internal void CancelArrival()
        {
            ++_arrivalGeneration;
            foreach (var row in _arrivalTargets)
            {
                row.BeginAnimation(OpacityProperty, null);
                row.Opacity = 1;
                if (row.RenderTransform is TranslateTransform move)
                    move.BeginAnimation(TranslateTransform.YProperty, null);
                row.RenderTransform = Transform.Identity;
            }
            _arrivalTargets.Clear();
            if (_arrivalDot != null)
            {
                if (_arrivalDot.RenderTransform is ScaleTransform scale)
                {
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }
                _arrivalDot.RenderTransform = Transform.Identity;
                _arrivalDot = null;
            }
            IsArrivalAnimating = false;
        }

        private void OnContainerStatusChanged(object sender, EventArgs e)
        {
            if (_list.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
                SyncVisibleRails();
        }

        /// <summary>
        /// Updates TimelineTopRail and TimelineBottomRail visibility in O(visible) with direct field access.
        /// Covers the realized viewport plus index 0 and the tail endpoints so recycled containers never show stale rails.
        /// </summary>
        private void SyncVisibleRails()
        {
            var count = _items.Count;
            if (count == 0)
                return;
            int first, last;
            if (_scrollViewer != null)
            {
                first = Math.Max(0, (int)Math.Floor(_scrollViewer.VerticalOffset / EntryHeight) - 2);
                var span = Math.Max(_list.Height, EntryHeight * VisibleEntryCount);
                last = Math.Min(count - 1, (int)Math.Ceiling((_scrollViewer.VerticalOffset + span) / EntryHeight) + 2);
            }
            else
            {
                first = 0;
                last = Math.Min(count - 1, VisibleEntryCount + 2);
            }
            for (var i = first; i <= last; i++)
                ApplyRailVisibility(i, count);
            if (first > 0)
                ApplyRailVisibility(0, count);
            if (last < count - 1)
                ApplyRailVisibility(count - 1, count);
            if (count >= 2 && (count - 2 < first || count - 2 > last))
                ApplyRailVisibility(count - 2, count);
        }

        private void ApplyRailVisibility(int index, int count)
        {
            if (!(_list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem container))
                return;
            var row = RowOf(container);
            if (row == null)
                return;
            row.SetRails(isFirst: index == 0, isLast: index == count - 1);
        }

        private static ToastActivityRow RowOf(DependencyObject container)
        {
            if (container == null || VisualTreeHelper.GetChildrenCount(container) == 0)
                return null;
            var presenter = VisualTreeHelper.GetChild(container, 0);
            if (presenter == null || VisualTreeHelper.GetChildrenCount(presenter) == 0)
                return null;
            return VisualTreeHelper.GetChild(presenter, 0) as ToastActivityRow;
        }

        /// <summary>Start a new hover at the tail, or continue following after new results.</summary>
        internal void ScrollToLatest()
        {
            if (_items.Count == 0) return;
            EnsureScrollViewer();
            _scrollViewer?.ScrollToEnd();
            _list.UpdateLayout();
            SyncVisibleRails();
        }

        internal void StopScrollCue()
        {
            _scrollFadeTimer?.Stop();
            _scrollFadeTimer = null;
            _scrollFadeGeneration++;
            _scrollExpanded = false;
            if (_verticalBar != null)
            {
                _verticalBar.BeginAnimation(OpacityProperty, null);
                _verticalBar.Opacity = 0.22;
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            EnsureScrollViewer();
            SyncVisibleRails();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            CancelArrival();
            StopScrollCue();
            if (_scrollViewer != null) _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer = null;
            _verticalBar = null;
        }

        private void EnsureScrollViewer()
        {
            if (_scrollViewer != null) return;
            _list.ApplyTemplate();
            _scrollViewer = Find<ScrollViewer>(_list);
            if (_scrollViewer == null) return;
            _scrollViewer.ApplyTemplate();
            _verticalBar = Find<ScrollBar>(_scrollViewer);
            _scrollViewer.ScrollChanged += OnScrollChanged;
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange != 0 || e.ExtentHeightChange != 0)
            {
                SyncVisibleRails();
                if (e.VerticalChange != 0 && _items.Count > VisibleEntryCount)
                    RevealScrollCue();
            }
        }
        private void OnMouseWheel(object sender, MouseWheelEventArgs e) => RevealScrollCue();
        private void OnPointerMove(object sender, MouseEventArgs e)
        {
            // Same 28 DIP proximity zone as RVT Settings/History, not generic card hover.
            if (_list.IsMouseOver && e.GetPosition(_list).X >= _list.ActualWidth - 28)
                RevealScrollCue();
        }

        private void RevealScrollCue()
        {
            if (_items.Count <= VisibleEntryCount || _verticalBar == null) return;
            FadeScrollBar(true);
            if (_scrollFadeTimer == null)
            {
                _scrollFadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                _scrollFadeTimer.Tick += (_, __) =>
                {
                    if (_verticalBar != null && (_verticalBar.IsMouseCaptureWithin
                        || (_list.IsMouseOver && Mouse.GetPosition(_list).X >= _list.ActualWidth - 28)))
                        return;
                    _scrollFadeTimer.Stop();
                    FadeScrollBar(false);
                };
            }
            _scrollFadeTimer.Stop();
            _scrollFadeTimer.Start();
        }

        private void FadeScrollBar(bool expanded)
        {
            if (_verticalBar == null || _scrollExpanded == expanded) return;
            _scrollExpanded = expanded;
            var bar = _verticalBar;
            var target = expanded ? 1.0 : 0.22;
            var generation = ++_scrollFadeGeneration;
            if (!_motionEnabled())
            {
                bar.BeginAnimation(OpacityProperty, null);
                bar.Opacity = target;
                return;
            }
            var fade = new DoubleAnimation(bar.Opacity, target, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = EaseOutQuad
            };
            fade.Completed += (_, __) =>
            {
                if (generation != _scrollFadeGeneration) return;
                bar.BeginAnimation(OpacityProperty, null);
                bar.Opacity = target;
            };
            bar.BeginAnimation(OpacityProperty, fade);
        }

        private static Style GetContainerStyle()
        {
            if (_cachedContainerStyle != null)
                return _cachedContainerStyle;
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(FocusableProperty, false));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetBinding(ContentPresenter.ContentProperty, new Binding());
            presenter.SetBinding(ContentPresenter.ContentTemplateProperty,
                new Binding("ContentTemplate") { RelativeSource = RelativeSource.TemplatedParent });
            style.Setters.Add(new Setter(Control.TemplateProperty,
                new ControlTemplate(typeof(ListBoxItem)) { VisualTree = presenter }));
            style.Seal();
            _cachedContainerStyle = style;
            return style;
        }

        private static DataTemplate GetRowTemplate()
        {
            if (_cachedRowTemplate != null)
                return _cachedRowTemplate;
            var template = new DataTemplate(typeof(ToastActivityEntry))
            {
                VisualTree = new FrameworkElementFactory(typeof(ToastActivityRow))
            };
            template.Seal();
            _cachedRowTemplate = template;
            return template;
        }

        private static T FreezeEase<T>(T ease) where T : Freezable
        {
            ease.Freeze();
            return ease;
        }

        /// <summary>
        /// Zero-binding, zero-reflection activity row element. Updates all fields directly in C# when
        /// VirtualizingStackPanel recycles the container, eliminating 13 WPF Bindings + 2 DataTriggers per row.
        /// </summary>
        internal sealed class ToastActivityRow : Grid
        {
            private readonly Border _topRail;
            private readonly Border _bottomRail;
            internal readonly Border Dot;
            private readonly Border _card;
            private readonly TextBlock _time;
            private readonly TextBlock _title;
            private readonly TextBlock _body;
            private ToastActivityPanel _owner;
            private ToastPalette _palette = ToastPalette.Light;
            private ToastActivityEntry _entry;

            public ToastActivityRow()
            {
                Height = EntryHeight;
                _topRail = CreateRail("TimelineTopRail", VerticalAlignment.Top, _palette.ActivityBorder);
                _bottomRail = CreateRail("TimelineBottomRail", VerticalAlignment.Bottom, _palette.ActivityBorder);
                Children.Add(_topRail);
                Children.Add(_bottomRail);

                Dot = new Border
                {
                    Tag = "OutcomeNode",
                    Width = 7.0,
                    Height = 7.0,
                    Margin = new Thickness(4, 16, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    CornerRadius = SuccessDotRadius,
                    Background = _palette.DotSuccess
                };
                Children.Add(Dot);

                _time = new TextBlock
                {
                    FontSize = 10,
                    Foreground = _palette.TextSecondary,
                    Margin = new Thickness(6, 1, 0, 0)
                };
                DockPanel.SetDock(_time, Dock.Right);
                Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);

                _title = new TextBlock
                {
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _palette.Text,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                var line = new DockPanel();
                line.Children.Add(_time);
                line.Children.Add(_title);

                _body = new TextBlock
                {
                    FontSize = 11,
                    Foreground = _palette.TextSecondary,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 16.0,
                    Margin = new Thickness(0, 1, 0, 0)
                };

                var content = new StackPanel();
                content.Children.Add(line);
                content.Children.Add(_body);

                _card = new Border
                {
                    Tag = "OutcomeCard",
                    Height = 38.0,
                    Margin = new Thickness(16, 0, 0, 4),
                    Padding = new Thickness(7, 2, 7, 2),
                    CornerRadius = CardCornerRadius,
                    BorderThickness = new Thickness(1),
                    BorderBrush = _palette.ActivityBorder,
                    Background = _palette.ActivityCardBackground,
                    Child = content
                };
                _card.MouseEnter += OnCardMouseEnter;
                _card.MouseLeave += OnCardMouseLeave;
                Children.Add(_card);

                DataContextChanged += OnDataContextChanged;
                Loaded += OnRowLoaded;
            }

            private static Border CreateRail(string tag, VerticalAlignment align, Brush brush) => new Border
            {
                Tag = tag,
                Width = 1.0,
                Height = 21.0,
                Margin = new Thickness(7, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = align,
                Background = brush
            };

            private void OnRowLoaded(object sender, RoutedEventArgs e)
            {
                ResolveOwner();
                if (_owner != null && !ReferenceEquals(_palette, _owner.CurrentPalette))
                    ApplyTheme(_owner.CurrentPalette);
            }

            private void ResolveOwner()
            {
                if (_owner != null) return;
                for (DependencyObject node = this; node != null; node = VisualTreeHelper.GetParent(node))
                {
                    if (node is ListBox lb && lb.Tag is ToastActivityPanel panel)
                    {
                        _owner = panel;
                        return;
                    }
                }
            }

            private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
            {
                if (!(e.NewValue is ToastActivityEntry entry))
                {
                    _entry = null;
                    return;
                }
                if (ReferenceEquals(entry, _entry))
                    return;
                _entry = entry;
                ResolveOwner();
                if (_owner != null && !ReferenceEquals(_palette, _owner.CurrentPalette))
                    ApplyThemePaletteOnly(_owner.CurrentPalette);
                BindEntry(entry);
            }

            private void BindEntry(ToastActivityEntry entry)
            {
                var p = _palette;
                _title.Text = entry.Title;
                _body.Text = entry.Body;
                _time.Text = entry.LocalTimeText;

                var tip = entry.TooltipText;
                _card.ToolTip = tip;
                _title.ToolTip = tip;
                _body.ToolTip = tip;
                AutomationProperties.SetName(_card, entry.Title);
                AutomationProperties.SetHelpText(_card, entry.Body);

                var radius = entry.IsError ? FailureDotRadius : SuccessDotRadius;
                if (Dot.CornerRadius != radius) Dot.CornerRadius = radius;
                var dotBrush = entry.IsError ? p.DotError
                    : entry.IsWaiting ? p.DotWaiting
                    : entry.IsCancelled ? p.DotNeutral
                    : entry.IsReport ? p.DotReport
                    : entry.IsCapture ? p.DotCapture
                    : p.DotSuccess;
                if (!ReferenceEquals(Dot.Background, dotBrush)) Dot.Background = dotBrush;

                var label = _owner != null ? _owner.GetOutcomeLabel(entry) : FallbackLabel(entry);
                Dot.ToolTip = label;
                AutomationProperties.SetName(Dot, label);

                var cursor = entry.IsReport ? Cursors.Hand : null;
                if (_card.Cursor != cursor) _card.Cursor = cursor;
                var border = entry.IsReport && _card.IsMouseOver ? p.DotReport : p.ActivityBorder;
                if (!ReferenceEquals(_card.BorderBrush, border)) _card.BorderBrush = border;
            }

            internal void SetRails(bool isFirst, bool isLast)
            {
                var topVis = isFirst ? Visibility.Collapsed : Visibility.Visible;
                var botVis = isLast ? Visibility.Collapsed : Visibility.Visible;
                if (_topRail.Visibility != topVis) _topRail.Visibility = topVis;
                if (_bottomRail.Visibility != botVis) _bottomRail.Visibility = botVis;
            }

            internal void ApplyTheme(ToastPalette palette)
            {
                ApplyThemePaletteOnly(palette);
                if (_entry != null)
                    BindEntry(_entry);
            }

            private void ApplyThemePaletteOnly(ToastPalette p)
            {
                _palette = p;
                _topRail.Background = p.ActivityBorder;
                _bottomRail.Background = p.ActivityBorder;
                _card.Background = p.ActivityCardBackground;
                _card.BorderBrush = (_entry != null && _entry.IsReport && _card.IsMouseOver) ? p.DotReport : p.ActivityBorder;
                _time.Foreground = p.TextSecondary;
                _title.Foreground = p.Text;
                _body.Foreground = p.TextSecondary;
            }

            internal void RefreshLocalization(ToastActivityPanel owner)
            {
                _owner = owner;
                if (_entry == null) return;
                var label = owner.GetOutcomeLabel(_entry);
                Dot.ToolTip = label;
                AutomationProperties.SetName(Dot, label);
            }

            private void OnCardMouseEnter(object sender, MouseEventArgs e)
            {
                if (_entry != null && _entry.IsReport)
                    _card.BorderBrush = _palette.DotReport;
            }

            private void OnCardMouseLeave(object sender, MouseEventArgs e)
            {
                _card.BorderBrush = _palette.ActivityBorder;
            }

            private static string FallbackLabel(ToastActivityEntry entry) =>
                entry.IsError ? L.T("toast.activity.failed")
                : entry.IsWaiting ? L.T("toast.activity.waiting")
                : entry.IsCancelled ? L.T("toast.activity.cancelled")
                : entry.IsReport ? L.T("toast.activity.report")
                : entry.IsCapture ? L.T("toast.activity.capture")
                : L.T("toast.activity.success");
        }

        /// <summary>
        /// Zero-copy IList + INotifyCollectionChanged view over an immutable/append-only list so live
        /// single-call updates emit Add without tearing down virtualized ListBox containers.
        /// </summary>
        private sealed class ActivityListAdapter : IList, IReadOnlyList<ToastActivityEntry>, INotifyCollectionChanged
        {
            private IReadOnlyList<ToastActivityEntry> _backing = ToastActivityLog.Freeze(null);
            private int _count;
            private ToastActivityEntry _first;
            private ToastActivityEntry _last;

            public event NotifyCollectionChangedEventHandler CollectionChanged;

            public int Count => _count;
            public bool IsReadOnly => true;
            public bool IsFixedSize => false;
            public bool IsSynchronized => false;
            public object SyncRoot => this;

            public ToastActivityEntry this[int index] => _backing[index];

            object IList.this[int index]
            {
                get => _backing[index];
                set => throw new NotSupportedException();
            }

            internal bool IsSameSnapshot(IReadOnlyList<ToastActivityEntry> entries)
            {
                if (entries.Count != _count) return false;
                if (_count == 0) return true;
                return ReferenceEquals(entries[_count - 1], _last) && ReferenceEquals(entries[0], _first);
            }

            internal bool TryAppend(IReadOnlyList<ToastActivityEntry> entries)
            {
                var newCount = entries.Count;
                if (_count == 0 || newCount <= _count)
                    return false;
                var delta = newCount - _count;
                if (delta > 4)
                    return false;
                if (!ReferenceEquals(entries[0], _first) || !ReferenceEquals(entries[_count - 1], _last))
                    return false;

                _backing = entries;
                for (var k = 0; k < delta; k++)
                {
                    var index = _count;
                    var added = entries[index];
                    _count++;
                    _last = added;
                    CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added, index));
                }
                return true;
            }

            internal void Replace(IReadOnlyList<ToastActivityEntry> entries)
            {
                _backing = entries ?? ToastActivityLog.Freeze(null);
                _count = _backing.Count;
                _first = _count > 0 ? _backing[0] : null;
                _last = _count > 0 ? _backing[_count - 1] : null;
                CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }

            public int IndexOf(object value)
            {
                if (!(value is ToastActivityEntry entry)) return -1;
                for (var i = _count - 1; i >= 0; i--)
                    if (ReferenceEquals(_backing[i], entry)) return i;
                return -1;
            }

            public bool Contains(object value) => IndexOf(value) >= 0;

            public void CopyTo(Array array, int index)
            {
                for (var i = 0; i < _count; i++)
                    array.SetValue(_backing[i], index + i);
            }

            public IEnumerator<ToastActivityEntry> GetEnumerator()
            {
                for (var i = 0; i < _count; i++)
                    yield return _backing[i];
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            public int Add(object value) => throw new NotSupportedException();
            public void Clear() => throw new NotSupportedException();
            public void Insert(int index, object value) => throw new NotSupportedException();
            public void Remove(object value) => throw new NotSupportedException();
            public void RemoveAt(int index) => throw new NotSupportedException();
        }

        private static T Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) return match;
                var found = Find<T>(child);
                if (found != null) return found;
            }
            return null;
        }
    }
}
