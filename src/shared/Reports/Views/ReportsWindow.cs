using System;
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
using System.Windows.Shell;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Views;
using RvtMcp.Plugin.Views.Toast;

namespace RvtMcp.Plugin.Reports.Views
{
    // The plugin shells also compile RvtMcp.Plugin.Reports.Binding; name the WPF type explicitly.
    using Binding = System.Windows.Data.Binding;

    /// <summary>
    /// Floating Reports window with a drawn Optical Glass title bar (WindowChrome), two display modes,
    /// per-mode bounds, unified Report Settings popover (Text size + Element zoom), and 10-second status auto-fade.
    /// </summary>
    public sealed class ReportsWindow : Window, IDisposable
    {
        private const double CaptionHeight = 32;
        internal static readonly TimeSpan DefaultStatusAutoHideDelay = TimeSpan.FromSeconds(10);
        internal static TimeSpan? StatusAutoHideDelayForTests { get; set; }
        internal static readonly TimeSpan DefaultDeleteConfirmTimeout = TimeSpan.FromSeconds(5);
        internal static TimeSpan? DeleteConfirmTimeoutForTests { get; set; }

        private static readonly Geometry WideIcon = Freeze(new GeometryGroup { Children = {
            new RectangleGeometry(new Rect(1.5, 2.5, 13, 11), 1, 1), new LineGeometry(new Point(6, 2.5), new Point(6, 13.5)) } });
        private static readonly Geometry CompactIcon = Freeze(new GeometryGroup { Children = {
            new RectangleGeometry(new Rect(4.5, 1.5, 7, 13), 1, 1), Geometry.Parse("M6.5,5 H9.5 M6.5,8 H9.5 M6.5,11 H9.5") } });
        private static readonly Geometry SettingsIcon = Freeze(new GeometryGroup { Children = {
            Geometry.Parse("M2,5 H8 M12,5 H14 M2,11 H4 M8,11 H14"),
            new EllipseGeometry(new Point(10, 5), 1.8, 1.8),
            new EllipseGeometry(new Point(6, 11), 1.8, 1.8) } });
        private static readonly Geometry MinimizeIcon = Freeze(Geometry.Parse("M0,5 H10"));
        private static readonly Geometry MaximizeIcon = Freeze(new RectangleGeometry(new Rect(0.5, 0.5, 9, 9)));
        private static readonly Geometry RestoreIcon = Freeze(new GeometryGroup { Children = {
            new RectangleGeometry(new Rect(0.5, 2.5, 7, 7)), Geometry.Parse("M2.5,2.5 V0.5 H9.5 V7.5 H7.5") } });
        private static readonly Geometry CloseIcon = Freeze(Geometry.Parse("M0,0 L10,10 M10,0 L0,10"));

        private readonly ReportsViewModel _vm;
        private readonly Action<ReportsWindowState> _saveState;
        private readonly IReportsScreen _screen;
        private readonly WindowChrome _chrome;
        private readonly Border _frame, _titleBar, _titleTopHighlight, _viewHost, _status;
        private readonly Border _modeTrack, _modeLens, _settingsCard, _settingsDivider;
        private readonly Grid _modeGrid;
        private readonly DockPanel _caption, _statusContent;
        private readonly TextBlock _title, _titleSuffix, _titleHost, _statusText;
        private readonly ColumnDefinition _titleSuffixColumn;
        private readonly TextBlock _textSizeTitle, _textSizeValue;
        private readonly TextBlock _zoomTitle, _zoomValue, _zoomHintWider, _zoomHintTighter;
        private readonly ToggleButton _wideButton, _compactButton, _settingsButton;
        private readonly Popup _settingsPopup;
        private readonly Button _minimizeButton, _maximizeButton, _closeButton, _statusPromptButton;
        private readonly Button _smallerButton, _largerButton, _resetTextSizeButton;
        private readonly Button _zoomWiderButton, _zoomTighterButton, _resetZoomButton;
        private readonly Path _maximizeGlyph;
        private readonly Ellipse _statusDot;
        private readonly DispatcherTimer _statusFadeTimer;
        private readonly DispatcherTimer _deleteConfirmTimer;
        private readonly ReportBitmapCache _bitmapCache = new ReportBitmapCache();
        private readonly ReportLightboxOverlay _lightboxOverlay;
        private ReportsPalette _palette;
        private ReportsWindowState _state;
        private DisplayMode _mode;
        private FrameworkElement _view;
        private ReportsLoadingCover _loadingCover;
        private bool _placed, _wideChangesExpanded = true, _shutdown, _disposed, _captionHovered, _statusFaded;
        private bool? _titleHostShown, _titleSuffixShown;

        public ReportsWindow(ReportsViewModel viewModel, ReportsWindowState state, Action<ReportsWindowState> saveState,
            IReportsScreen screen = null, bool isDarkTheme = false)
        {
            _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _state = state ?? new ReportsWindowState();
            _saveState = saveState;
            _screen = screen ?? new ReportsScreen();
            _palette = ReportsPalette.For(isDarkTheme);
            _mode = _vm.Mode;
            _vm.InitializeZoomPercent(_state.ZoomPercent);

            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = true;
            FontFamily = ReportsStyles.Ui;
            FontSize = 12.5;
            Foreground = _palette.Text;
            Background = _palette.Surface;
            UseLayoutRounding = true;
            _chrome = new WindowChrome
            {
                CaptionHeight = CaptionHeight, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, _chrome);
            Resources.MergedDictionaries.Add(ReportsStyles.DictionaryFor(_palette));
            ScrollBarFadeBehavior.SetIsEnabled(this, true);

            _statusFadeTimer = new DispatcherTimer { Interval = StatusAutoHideDelayForTests ?? DefaultStatusAutoHideDelay };
            _statusFadeTimer.Tick += OnStatusFadeTimerTick;
            _deleteConfirmTimer = new DispatcherTimer { Interval = DeleteConfirmTimeoutForTests ?? DefaultDeleteConfirmTimeout };
            _deleteConfirmTimer.Tick += OnDeleteConfirmTimerTick;

            // Hover reveals host details on the same caption row, without reflowing the reading area.
            Icon = ReportAssets.Report;
            var mark = new Image { Source = ReportAssets.Report, Width = 18, Height = 18,
                Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            // Brand, feature suffix and host details are separate layers: hover only fades/slides the details, so the
            // brand never moves or changes size. Wide appends the details after the suffix; Compact crossfades them over it.
            _title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            _titleSuffix = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis };
            _titleHost = new TextBlock { FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0, RenderTransform = new TranslateTransform() };
            _titleSuffixColumn = new ColumnDefinition { Width = GridLength.Auto };
            var titleRow = new Grid { ClipToBounds = true };
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.ColumnDefinitions.Add(_titleSuffixColumn);
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_titleHost, 2);
            titleRow.Children.Add(_title);
            titleRow.Children.Add(_titleSuffix);
            titleRow.Children.Add(_titleHost);

            // Display mode segmented switch with elastic GlassLens
            _wideButton = ModeButton(WideIcon, DisplayMode.Wide);
            _compactButton = ModeButton(CompactIcon, DisplayMode.Compact);
            _modeLens = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                RenderTransform = new TranslateTransform()
            };
            _modeGrid = new Grid();
            _modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumnSpan(_modeLens, 2);
            Grid.SetColumn(_wideButton, 0);
            Grid.SetColumn(_compactButton, 1);
            _modeGrid.Children.Add(_modeLens);
            _modeGrid.Children.Add(_wideButton);
            _modeGrid.Children.Add(_compactButton);
            _modeGrid.Loaded += (s, e) => SyncModeLens(animate: false);
            _modeGrid.SizeChanged += (s, e) => SyncModeLens(animate: false);
            _modeTrack = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(1.5),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _modeGrid
            };

            _minimizeButton = CaptionButton(MinimizeIcon, ReportsStyles.CaptionButtonKey, out _);
            _maximizeButton = CaptionButton(MaximizeIcon, ReportsStyles.CaptionButtonKey, out _maximizeGlyph);
            _closeButton = CaptionButton(CloseIcon, ReportsStyles.CloseButtonKey, out _);
            _minimizeButton.Click += (s, e) => SystemCommands.MinimizeWindow(this);
            _maximizeButton.Click += (s, e) =>
            {
                if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
                else SystemCommands.MaximizeWindow(this);
            };
            _closeButton.Click += (s, e) => SystemCommands.CloseWindow(this);

            // Report Settings button (gear icon) opening unified popover: Text size + Element zoom
            _settingsButton = new ToggleButton();
            _settingsButton.Content = Glyph(SettingsIcon, _settingsButton, 16, 13.5, 1.35);
            WindowChrome.SetIsHitTestVisibleInChrome(_settingsButton, true);

            _textSizeTitle = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12 };
            _smallerButton = StepButton("\uE738", () => SetTextScale(ReportsTextScale.Smaller(_state.TextScale)));
            _largerButton = StepButton("\uE710", () => SetTextScale(ReportsTextScale.Larger(_state.TextScale)));
            _textSizeValue = new TextBlock { MinWidth = 64, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            var textStepper = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 7) };
            textStepper.Children.Add(_smallerButton);
            textStepper.Children.Add(_textSizeValue);
            textStepper.Children.Add(_largerButton);
            _resetTextSizeButton = new Button { Margin = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch };
            _resetTextSizeButton.Click += (s, e) => SetTextScale(ReportsTextScale.Default);

            _settingsDivider = new Border { Height = 1, Margin = new Thickness(0, 10, 0, 10) };

            _zoomTitle = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12 };
            _zoomWiderButton = StepButton("\uE738", () => SetZoomPercent(ReportsZoomScale.Smaller(_state.ZoomPercent)));
            _zoomTighterButton = StepButton("\uE710", () => SetZoomPercent(ReportsZoomScale.Larger(_state.ZoomPercent)));
            _zoomValue = new TextBlock { MinWidth = 64, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            var zoomStepper = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 4) };
            zoomStepper.Children.Add(_zoomWiderButton);
            zoomStepper.Children.Add(_zoomValue);
            zoomStepper.Children.Add(_zoomTighterButton);
            _zoomHintWider = new TextBlock { FontSize = 10.5 };
            _zoomHintTighter = new TextBlock { FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Right };
            var zoomHints = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            zoomHints.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            zoomHints.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_zoomHintWider, 0);
            Grid.SetColumn(_zoomHintTighter, 1);
            zoomHints.Children.Add(_zoomHintWider);
            zoomHints.Children.Add(_zoomHintTighter);
            _resetZoomButton = new Button { Margin = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch };
            _resetZoomButton.Click += (s, e) => SetZoomPercent(ReportsZoomScale.Default);

            var settingsPanel = new StackPanel { MinWidth = 166 };
            settingsPanel.Children.Add(_textSizeTitle);
            settingsPanel.Children.Add(textStepper);
            settingsPanel.Children.Add(_resetTextSizeButton);
            settingsPanel.Children.Add(_settingsDivider);
            settingsPanel.Children.Add(_zoomTitle);
            settingsPanel.Children.Add(zoomStepper);
            settingsPanel.Children.Add(zoomHints);
            settingsPanel.Children.Add(_resetZoomButton);

            _settingsCard = new Border
            {
                Margin = new Thickness(2, 2, 8, 8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 12),
                Child = settingsPanel
            };
            _settingsCard.KeyDown += (s, e) => { if (e.Key == Key.Escape) _settingsPopup.IsOpen = false; };
            _settingsPopup = new Popup
            {
                PlacementTarget = _settingsButton,
                Placement = PlacementMode.Bottom,
                VerticalOffset = 4,
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = ReportMotion.Enabled ? PopupAnimation.Fade : PopupAnimation.None,
                Child = _settingsCard
            };
            _settingsButton.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Popup.IsOpen)) { Source = _settingsPopup, Mode = BindingMode.TwoWay });
            _settingsPopup.Opened += (s, e) => _settingsButton.IsHitTestVisible = false;
            _settingsPopup.Closed += (s, e) => _settingsButton.IsHitTestVisible = true;

            var settingsHost = new Grid { Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            settingsHost.Children.Add(_settingsButton);
            settingsHost.Children.Add(_settingsPopup);

            var bar = new DockPanel { Height = CaptionHeight, LastChildFill = true };
            foreach (var right in new FrameworkElement[] { _closeButton, _maximizeButton, _minimizeButton, settingsHost, _modeTrack })
            {
                DockPanel.SetDock(right, Dock.Right);
                bar.Children.Add(right);
            }
            _caption = new DockPanel { Background = Brushes.Transparent };
            DockPanel.SetDock(mark, Dock.Left);
            _caption.Children.Add(mark);
            _caption.Children.Add(titleRow);
            WindowChrome.SetIsHitTestVisibleInChrome(_caption, true);
            _caption.MouseLeftButtonDown += OnCaptionMouseLeftButtonDown;
            _caption.MouseRightButtonUp += OnCaptionMouseRightButtonUp;
            _caption.MouseEnter += OnCaptionMouseEnter;
            _caption.MouseLeave += OnCaptionMouseLeave;
            bar.Children.Add(_caption);

            _titleTopHighlight = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
            var titleLayer = new Grid();
            titleLayer.Children.Add(bar);
            titleLayer.Children.Add(_titleTopHighlight);
            _titleBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = titleLayer };

            // Status line: 26 DIP high, 7 DIP dot, auto-fades 10s after an action without shifting layout.
            _statusDot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(10, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            _statusText = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _statusContent = new DockPanel();
            DockPanel.SetDock(_statusDot, Dock.Left);
            _statusContent.Children.Add(_statusDot);
            // RC-AGT-01: an imported report's elements were not found; hand the re-link to the agent.
            _statusPromptButton = new Button { Command = _vm.CopyAgentPromptCommand, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed, Tag = "StatusCopyAgentPrompt" };
            DockPanel.SetDock(_statusPromptButton, Dock.Right);
            _statusContent.Children.Add(_statusPromptButton);
            _statusContent.Children.Add(_statusText);
            _status = new Border { Height = 26, BorderThickness = new Thickness(0, 1, 0, 0), Child = _statusContent };

            _viewHost = new Border();
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_viewHost, 1);
            Grid.SetRow(_status, 2);
            root.Children.Add(_titleBar);
            root.Children.Add(_viewHost);
            if (_vm.IsLoading)
            {
                _loadingCover = new ReportsLoadingCover();
                Grid.SetRow(_loadingCover, 1);
                root.Children.Add(_loadingCover);
            }
            _lightboxOverlay = new ReportLightboxOverlay(_vm, _palette);
            Grid.SetRow(_lightboxOverlay, 1);
            root.Children.Add(_lightboxOverlay);
            root.Children.Add(_status);
            _frame = new Border { BorderThickness = new Thickness(1), Child = root };
            Content = _frame;

            AllowDrop = true;
            PreviewDragEnter += OnPreviewDragOver;
            PreviewDragOver += OnPreviewDragOver;
            DragEnter += OnBubbleDragOver;
            DragOver += OnBubbleDragOver;
            PreviewDrop += OnDrop;

            ApplyDefaultSize(Config(_mode));
            ApplyPaletteToChrome();
            _vm.PropertyChanged += OnViewModelChanged;
            _vm.ShareRequested += OnShareRequested;
            _vm.ImportRequested += OnImportRequested;
            _vm.MediaCacheClearRequested += OnMediaCacheClearRequested;
            L.Changed += OnLanguageChanged;
            IsVisibleChanged += OnVisibleChanged;
            Activated += OnActivated;
            StateChanged += OnFrameChanged;
            SizeChanged += OnFrameChanged;
            ApplyLocalization();
            ShowView();
            SyncModeChrome(animateLens: false);
            SyncStatus();
        }

        internal DisplayMode CurrentMode => _mode;
        internal ReportsWindowState State => _state;
        internal ReportsPalette Palette => _palette;
        internal bool IsDarkTheme => _palette.IsDark;
        internal FrameworkElement View => _view;
        internal ReportsLoadingCover LoadingCover => _loadingCover;
        internal ReportBitmapCache BitmapCache => _bitmapCache;
        internal ReportLightboxOverlay LightboxOverlay => _lightboxOverlay;
        internal ToggleButton WideButton => _wideButton;
        internal ToggleButton CompactButton => _compactButton;
        internal Button MinimizeButton => _minimizeButton;
        internal Button MaximizeButton => _maximizeButton;
        internal Button CloseButton => _closeButton;
        /// <summary>Import in the current view's list header.</summary>
        internal Button ImportButton => (_view as ReportsWideView)?.ImportButton ?? (_view as ReportsCompactView)?.ImportButton;
        internal Button StatusPromptButton => _statusPromptButton;
        internal TextBlock TitleText => _title;
        internal TextBlock TitleSuffixText => _titleSuffix;
        internal TextBlock TitleHostText => _titleHost;
        /// <summary>The caption the user reads once the hover transition settles.</summary>
        internal string CaptionText =>
            string.Concat(_title.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text))
            + (_mode == DisplayMode.Wide || !_captionHovered ? _titleSuffix.Text : "")
            + (_captionHovered ? _titleHost.Text : "");
        internal FrameworkElement CaptionArea => _caption;
        internal string HostDetailsText => AutomationProperties.GetHelpText(this);
        internal Border StatusBar => _status;
        internal FrameworkElement StatusContent => _statusContent;
        internal bool IsStatusMessageFaded => _statusFaded;
        internal Ellipse StatusDot => _statusDot;
        internal TextBlock StatusText => _statusText;
        internal Border Frame => _frame;
        internal ToggleButton SettingsButton => _settingsButton;
        internal Popup SettingsPopup => _settingsPopup;
        internal ToggleButton TextSizeButton => _settingsButton;
        internal Popup TextSizePopup => _settingsPopup;
        internal TextBlock TextSizeValue => _textSizeValue;
        internal Button SmallerButton => _smallerButton;
        internal Button LargerButton => _largerButton;
        internal Button ResetTextSizeButton => _resetTextSizeButton;
        internal TextBlock ZoomValue => _zoomValue;
        internal Button ZoomWiderButton => _zoomWiderButton;
        internal Button ZoomTighterButton => _zoomTighterButton;
        internal Button ResetZoomButton => _resetZoomButton;
        internal double ContentScale => (_viewHost.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;

        /// <summary>Live theme switch (Light Sculpted Glass ↔ Dark Smoked Glass) preserving selection and scroll position.</summary>
        internal void SetDarkTheme(bool isDark)
        {
            if (_disposed || _palette.IsDark == isDark) return;
            _palette = ReportsPalette.For(isDark);
            (_view as ReportsCompactView)?.CaptureReadingPosition();
            (_view as ReportsWideView)?.CaptureReadingPosition();
            Resources.MergedDictionaries.Clear();
            Resources.MergedDictionaries.Add(ReportsStyles.DictionaryFor(_palette));
            ApplyPaletteToChrome();
            ReportsScreen.ApplyThemeChrome(this, isDark);
            SyncHostTitle();
            ShowView();
            SyncModeChrome(animateLens: false);
            SyncStatus(restartTimer: false);
        }

        /// <summary>Saves the state and closes for real; plain Close and Alt+F4 only hide the window.</summary>
        public void CloseForShutdown()
        {
            if (_disposed) return;
            _shutdown = true;
            Close();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _statusFadeTimer.Stop();
            _statusFadeTimer.Tick -= OnStatusFadeTimerTick;
            _deleteConfirmTimer.Stop();
            _deleteConfirmTimer.Tick -= OnDeleteConfirmTimerTick;
            _vm.PropertyChanged -= OnViewModelChanged;
            _vm.ShareRequested -= OnShareRequested;
            _vm.ImportRequested -= OnImportRequested;
            _vm.MediaCacheClearRequested -= OnMediaCacheClearRequested;
            PreviewDragEnter -= OnPreviewDragOver;
            PreviewDragOver -= OnPreviewDragOver;
            DragEnter -= OnBubbleDragOver;
            DragOver -= OnBubbleDragOver;
            PreviewDrop -= OnDrop;
            _statusPromptButton.Command = null;
            L.Changed -= OnLanguageChanged;
            IsVisibleChanged -= OnVisibleChanged;
            Activated -= OnActivated;
            StateChanged -= OnFrameChanged;
            SizeChanged -= OnFrameChanged;
            _caption.MouseLeftButtonDown -= OnCaptionMouseLeftButtonDown;
            _caption.MouseRightButtonUp -= OnCaptionMouseRightButtonUp;
            _caption.MouseEnter -= OnCaptionMouseEnter;
            _caption.MouseLeave -= OnCaptionMouseLeave;
            _lightboxOverlay.Dispose();
            _bitmapCache.Clear();
            (_view as IDisposable)?.Dispose();
            _view = null;
            _viewHost.Child = null;
        }

        /// <summary>The host has set the owner by now: place the window before its first frame.</summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ReportsScreen.RoundCorners(this);
            ReportsScreen.ApplyThemeChrome(this, _palette.IsDark);
            var mode = Config(_mode);
            var saved = _state.BoundsFor(mode);
            Place(mode, saved, saved == null ? (ToastBounds?)null : Rect(saved));
            _placed = true;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            CaptureState();
            SaveState();
            if (!_shutdown)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            Dispose();
        }

        private void ApplyPaletteToChrome()
        {
            var dict = ReportsStyles.DictionaryFor(_palette);
            Foreground = _palette.Text;
            Background = _palette.Surface;
            _frame.Background = _palette.Surface;
            _frame.BorderBrush = _palette.BorderStrongBrush;
            _titleBar.Background = _palette.TitleBarBrush;
            _titleBar.BorderBrush = _palette.BorderBrush;
            _titleTopHighlight.Background = _palette.GlassInnerTopHighlight;
            _status.BorderBrush = _palette.BorderBrush;
            _loadingCover?.ApplyPalette(_palette);
            _lightboxOverlay?.ApplyPalette(_palette);

            _modeTrack.Background = _palette.LensTrackBackground;
            _modeTrack.BorderBrush = _palette.LensTrackBorder;
            _modeLens.Background = _palette.LensSurfaceBrush;
            _modeLens.BorderBrush = _palette.LensBorder;

            _wideButton.Style = (Style)dict[ReportsStyles.ModeButtonKey];
            _compactButton.Style = (Style)dict[ReportsStyles.ModeButtonKey];
            _settingsButton.Style = (Style)dict[ReportsStyles.TitleIconButtonKey];
            _minimizeButton.Style = (Style)dict[ReportsStyles.CaptionButtonKey];
            _maximizeButton.Style = (Style)dict[ReportsStyles.CaptionButtonKey];
            _closeButton.Style = (Style)dict[ReportsStyles.CloseButtonKey];
            _statusPromptButton.Style = (Style)dict[ReportsStyles.TextButtonKey];

            _settingsCard.Background = _palette.TooltipBackground;
            _settingsCard.BorderBrush = _palette.TooltipBorder;
            _settingsCard.Effect = new DropShadowEffect
            {
                Color = _palette.ShadowColor, Direction = 270, ShadowDepth = 2, BlurRadius = 12, Opacity = _palette.ShadowOpacity
            };
            _settingsDivider.Background = _palette.BorderBrush;
            _textSizeTitle.Foreground = _palette.Text;
            _textSizeValue.Foreground = _palette.Text;
            _zoomTitle.Foreground = _palette.Text;
            _zoomValue.Foreground = _palette.Text;
            _zoomHintWider.Foreground = _palette.TextSecondary;
            _zoomHintTighter.Foreground = _palette.TextSecondary;

            var iconStyle = (Style)dict[BimwrightStyles.IconButtonKey];
            var toolbarStyle = (Style)dict[BimwrightStyles.ToolbarButtonKey];
            _smallerButton.Style = iconStyle;
            _largerButton.Style = iconStyle;
            _zoomWiderButton.Style = iconStyle;
            _zoomTighterButton.Style = iconStyle;
            _resetTextSizeButton.Style = toolbarStyle;
            _resetZoomButton.Style = toolbarStyle;
        }

        private ToggleButton ModeButton(Geometry icon, DisplayMode mode)
        {
            var button = new ToggleButton();
            button.Content = Glyph(icon, button, 16, 13.5, 1.35);
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            button.Click += (s, e) =>
            {
                _vm.Mode = mode;
                SyncModeChrome(animateLens: true); // a click on the checked button toggles it off; put it back.
            };
            return button;
        }

        private static Button CaptionButton(Geometry icon, string styleKey, out Path glyph)
        {
            var button = new Button { VerticalAlignment = VerticalAlignment.Top };
            var box = Glyph(icon, button, 10, 10, 1.1);
            glyph = (Path)((Canvas)box.Child).Children[0];
            button.Content = box;
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            return button;
        }

        /// <summary>Icon drawn in a <paramref name="viewBox"/>-unit square, stroked with the button's foreground.</summary>
        private static Viewbox Glyph(Geometry icon, Control owner, double viewBox, double size, double stroke)
        {
            var path = new Path { Data = icon, StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, SnapsToDevicePixels = true };
            path.SetBinding(Shape.StrokeProperty, new Binding(nameof(Control.Foreground)) { Source = owner });
            var canvas = new Canvas { Width = viewBox, Height = viewBox };
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas };
        }

        private void ApplyLocalization()
        {
            SyncHostTitle();
            Describe(_wideButton, L.T("reports.mode.wide"));
            Describe(_compactButton, L.T("reports.mode.compact"));
            Describe(_minimizeButton, L.T("reports.window.minimize"));
            Describe(_closeButton, L.T("reports.window.close"));
            Describe(_settingsButton, L.T("reports.settings.tooltip"));
            _statusPromptButton.Content = L.T("reports.agent.copyPrompt");
            if (_loadingCover != null) _loadingCover.Text = L.T("reports.list.loading");
            Describe(_smallerButton, L.T("reports.textSize.smaller"));
            Describe(_largerButton, L.T("reports.textSize.larger"));
            _textSizeTitle.Text = L.T("reports.textSize.title");
            _resetTextSizeButton.Content = L.T("reports.textSize.reset");
            Describe(_zoomWiderButton, L.T("reports.zoom.wider"));
            Describe(_zoomTighterButton, L.T("reports.zoom.tighter"));
            _zoomTitle.Text = L.T("reports.zoom.title");
            _zoomHintWider.Text = L.T("reports.zoom.hintWider");
            _zoomHintTighter.Text = L.T("reports.zoom.hintTighter");
            _resetZoomButton.Content = L.T("reports.zoom.reset");
            _lightboxOverlay?.ApplyLocalization();
            SyncMaximizeButton();
            SyncTextScale();
            SyncZoomPercent();
        }

        private static Button StepButton(string glyph, Action step)
        {
            var button = new Button { Content = glyph, Margin = new Thickness(0) };
            button.Click += (s, e) => step();
            return button;
        }

        private void SetTextScale(int percent)
        {
            if (_disposed || ReportsTextScale.Normalize(percent) == _state.TextScale) return;
            CaptureState();
            _state = _state.WithTextScale(percent);
            SyncTextScale();
            SaveState();
        }

        private void SetZoomPercent(int percent)
        {
            if (_disposed || ReportsZoomScale.Normalize(percent) == _state.ZoomPercent) return;
            CaptureState();
            _state = _state.WithZoomPercent(percent);
            _vm.ZoomPercent = _state.ZoomPercent;
            SyncZoomPercent();
            SaveState();
        }

        /// <summary>Scales the content area like browser zoom (the title and status bars keep their size) and syncs the card.</summary>
        private void SyncTextScale()
        {
            var percent = _state.TextScale;
            _viewHost.LayoutTransform = percent == ReportsTextScale.Default ? null : new ScaleTransform(percent / 100.0, percent / 100.0);
            _textSizeValue.Text = L.T("reports.textSize.value", ("percent", percent));
            _smallerButton.IsEnabled = percent > ReportsTextScale.Steps[0];
            _largerButton.IsEnabled = percent < ReportsTextScale.Steps[ReportsTextScale.Steps.Count - 1];
            _resetTextSizeButton.IsEnabled = percent != ReportsTextScale.Default;
        }

        private void SyncZoomPercent()
        {
            var percent = _state.ZoomPercent;
            _zoomValue.Text = L.T("reports.zoom.value", ("percent", percent));
            _zoomWiderButton.IsEnabled = percent > ReportsZoomScale.Steps[0];
            _zoomTighterButton.IsEnabled = percent < ReportsZoomScale.Steps[ReportsZoomScale.Steps.Count - 1];
            _resetZoomButton.IsEnabled = percent != ReportsZoomScale.Default;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (!e.Handled && _vm.IsLightboxOpen)
            {
                if (e.Key == Key.Escape)
                {
                    _vm.CloseLightbox("keyboard");
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Left)
                {
                    if (_vm.CanLightboxPrev) _vm.PrevLightbox();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Right)
                {
                    if (_vm.CanLightboxNext) _vm.NextLightbox();
                    e.Handled = true;
                    return;
                }
            }
            if (!e.Handled && TextSizeKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
        }

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            if (!e.Handled && TextSizeWheel(e.Delta, Keyboard.Modifiers)) e.Handled = true;
        }

        /// <summary>Ctrl with = or +, - and 0, on the main row or the number pad; Shift is allowed so Ctrl++ works too.</summary>
        internal bool TextSizeKey(Key key, ModifierKeys modifiers)
        {
            if ((modifiers & ~ModifierKeys.Shift) != ModifierKeys.Control) return false;
            switch (key)
            {
                case Key.OemPlus:
                case Key.Add: SetTextScale(ReportsTextScale.Larger(_state.TextScale)); return true;
                case Key.OemMinus:
                case Key.Subtract: SetTextScale(ReportsTextScale.Smaller(_state.TextScale)); return true;
                case Key.D0:
                case Key.NumPad0: SetTextScale(ReportsTextScale.Default); return true;
                default: return false;
            }
        }

        /// <summary>Ctrl+wheel changes the text size one step instead of scrolling.</summary>
        internal bool TextSizeWheel(int delta, ModifierKeys modifiers)
        {
            if (modifiers != ModifierKeys.Control || delta == 0) return false;
            SetTextScale(delta > 0 ? ReportsTextScale.Larger(_state.TextScale) : ReportsTextScale.Smaller(_state.TextScale));
            return true;
        }

        private static void Describe(FrameworkElement element, string text)
        {
            element.ToolTip = text;
            AutomationProperties.SetName(element, text);
        }

        private void ShowView()
        {
            (_view as IDisposable)?.Dispose();
            _view = _mode == DisplayMode.Compact
                ? (FrameworkElement)new ReportsCompactView(_vm, _palette, _bitmapCache)
                : new ReportsWideView(_vm, _wideChangesExpanded, expanded => _wideChangesExpanded = expanded, _palette, _bitmapCache);
            _viewHost.Child = _view;
        }

        private void SyncModeChrome(bool animateLens = true)
        {
            _wideButton.IsChecked = _mode == DisplayMode.Wide;
            _compactButton.IsChecked = _mode == DisplayMode.Compact;
            SyncHostTitle();
            // Compact is a side column with a maximum width; maximizing it would only pin a narrow window to a corner.
            _maximizeButton.Visibility = _mode == DisplayMode.Compact ? Visibility.Collapsed : Visibility.Visible;
            SyncModeLens(animateLens);
        }

        private void SyncModeLens(bool animate)
        {
            var target = _mode == DisplayMode.Compact ? _compactButton : _wideButton;
            if (!target.IsLoaded || target.ActualWidth <= 0) return;
            var x = target.TranslatePoint(new Point(0, 0), _modeGrid).X;
            ReportMotion.SlideLens(_modeLens, x, target.ActualWidth, animate);
        }

        private void SyncHostTitle() => SyncHostTitle(animate: false);

        private void SyncHostTitle(bool animate)
        {
            var feature = L.T("reports.window.title");
            var status = _vm.HostStatus;
            var host = status.Display;
            Title = BrandAssets.Wordmark + " - " + feature;
            AutomationProperties.SetName(this, Title);
            var details = Title + Environment.NewLine + host;
            AutomationProperties.SetHelpText(this, details);
            AutomationProperties.SetHelpText(_caption, details);
            var compact = _mode == DisplayMode.Compact;
            _title.Inlines.Clear();
            _title.Inlines.Add(new System.Windows.Documents.Run(BrandAssets.WordmarkLeft) { Foreground = _palette.BrandBim });
            _title.Inlines.Add(new System.Windows.Documents.Run(BrandAssets.WordmarkRight) { Foreground = _palette.BrandWright });
            var baseSuffix = " - " + feature;
            _titleSuffix.Text = baseSuffix;
            _titleSuffix.Foreground = _palette.Text;
            var connection = status.Endpoint != null ? status.Transport + ": " + status.Endpoint
                : L.T(status.Running ? "reports.host.unavailable" : "reports.host.stopped");
            var hostSegment = " - PID " + status.Pid + " - " + connection;
            _titleHost.Text = hostSegment;
            _titleHost.Foreground = _palette.TextSecondary;
            _titleHost.FontFamily = compact ? ReportsStyles.Ui : ReportsStyles.Mono;
            _titleHost.FontSize = compact ? 10.5 : 11.0;
            // Wide: suffix keeps its own column and details follow it. Compact: suffix and details share the
            // remaining width, so the details crossfade over the suffix and both trim at the minimum width.
            _titleSuffixColumn.Width = compact ? new GridLength(0) : GridLength.Auto;
            Grid.SetColumn(_titleSuffix, compact ? 2 : 1);
            AutomationProperties.SetName(_caption, !_captionHovered ? BrandAssets.Wordmark + baseSuffix
                : BrandAssets.Wordmark + (compact ? "" : baseSuffix) + hostSegment);
            // Text, theme or host updates keep a running hover transition; only a changed hover or mode moves the layers.
            var showHost = _captionHovered;
            var showSuffix = !(compact && _captionHovered);
            if (!animate && _titleHostShown == showHost && _titleSuffixShown == showSuffix) return;
            _titleHostShown = showHost;
            _titleSuffixShown = showSuffix;
            ReportMotion.Reveal(_titleHost, showHost, hiddenOffsetX: 6, animate);
            ReportMotion.Reveal(_titleSuffix, showSuffix, hiddenOffsetX: -6, animate);
        }

        private void OnCaptionMouseEnter(object sender, MouseEventArgs e)
        {
            if (_disposed || _captionHovered) return;
            _captionHovered = true;
            SyncHostTitle(animate: true);
        }

        private void OnCaptionMouseLeave(object sender, MouseEventArgs e)
        {
            if (_disposed || !_captionHovered) return;
            _captionHovered = false;
            SyncHostTitle(animate: true);
        }

        private void OnCaptionMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                if (_mode == DisplayMode.Wide)
                {
                    if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
                    else SystemCommands.MaximizeWindow(this);
                }
            }
            else if (Mouse.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        private void OnCaptionMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            SystemCommands.ShowSystemMenu(this, PointToScreen(e.GetPosition(this)));
        }

        private void SyncMaximizeButton()
        {
            var maximized = WindowState == WindowState.Maximized;
            _maximizeGlyph.Data = maximized ? RestoreIcon : MaximizeIcon;
            Describe(_maximizeButton, L.T(maximized ? "reports.window.restore" : "reports.window.maximize"));
        }

        private void SyncStatus(bool restartTimer = true)
        {
            var hint = string.IsNullOrEmpty(_vm.StatusText);
            if (!restartTimer && _statusFaded && !hint)
            {
                _status.Background = _palette.Status(ReportStatusTone.Neutral).Background;
                return;
            }
            _statusFadeTimer.Stop();
            _statusFaded = false;
            _statusContent.BeginAnimation(OpacityProperty, null);
            _statusContent.Opacity = 1;
            _statusContent.IsHitTestVisible = true;
            _statusPromptButton.IsHitTestVisible = true;
            _statusPromptButton.IsTabStop = true;

            var colors = _palette.Status(hint ? ReportStatusTone.Neutral : _vm.StatusTone);
            var text = hint ? L.T("reports.status.hint") : _vm.StatusText;
            _status.Background = colors.Background;
            _statusDot.Fill = colors.Dot;
            _statusText.Foreground = colors.Text;
            _statusText.Text = text;
            _statusText.ToolTip = text;
            _statusPromptButton.Visibility = !hint && _vm.StatusOffersAgentPrompt ? Visibility.Visible : Visibility.Collapsed;

            if (!hint && restartTimer)
            {
                _statusFadeTimer.Interval = StatusAutoHideDelayForTests ?? DefaultStatusAutoHideDelay;
                _statusFadeTimer.Start();
            }
        }

        private void OnStatusFadeTimerTick(object sender, EventArgs e)
        {
            _statusFadeTimer.Stop();
            if (_disposed || string.IsNullOrEmpty(_vm.StatusText)) return;
            _statusFaded = true;
            _statusContent.IsHitTestVisible = false;
            _statusPromptButton.IsHitTestVisible = false;
            _statusPromptButton.IsTabStop = false;
            ReportMotion.FadeOut(_statusContent, () =>
            {
                if (!_disposed && _statusFaded)
                {
                    _status.Background = _palette.Status(ReportStatusTone.Neutral).Background;
                    _statusPromptButton.Visibility = Visibility.Collapsed;
                }
            });
        }

        /// <summary>Opens the Share dialog for the selected report (RC-UI-01).</summary>
        private void OnShareRequested(object sender, EventArgs e)
        {
            if (_disposed || _vm.SelectedReport == null) return;
            var dialog = CreateShareDialog();
            dialog.Owner = this;
            dialog.ShowDialog();
        }

        internal ReportShareDialog CreateShareDialog() => new ReportShareDialog(_vm, _palette);

        private void OnImportRequested(object sender, EventArgs e)
        {
            if (_disposed) return;
            var open = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Filter = L.T("reports.share.fileType") + " (*.bwreport)|*.bwreport"
            };
            if (open.ShowDialog(this) == true) _ = _vm.ImportAsync(open.FileNames);
        }

        private static bool HasFileDrop(DragEventArgs e)
        {
            if (e.Data == null) return false;
            try { return e.Data.GetDataPresent(DataFormats.FileDrop); }
            catch (System.Runtime.InteropServices.ExternalException) { return false; }
        }

        private static void OnPreviewDragOver(object sender, DragEventArgs e)
        {
            // Only intercept file drops during tunneling so non-file drags (e.g. text into a future input) still reach children.
            if (!HasFileDrop(e)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        private static void OnBubbleDragOver(object sender, DragEventArgs e)
        {
            if (HasFileDrop(e)) return;
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>Dropped files are imported like the Import button's; the view model reads at most 20 (RC-UI-02).</summary>
        private void OnDrop(object sender, DragEventArgs e)
        {
            if (_disposed || e.Data == null) return;
            string[] files = null;
            try { files = e.Data.GetData(DataFormats.FileDrop) as string[]; }
            catch (System.Runtime.InteropServices.ExternalException) { }
            if (files == null || files.Length == 0) return;
            e.Handled = true;
            _ = _vm.ImportAsync(files);
        }

        private void OnDeleteConfirmTimerTick(object sender, EventArgs e)
        {
            _deleteConfirmTimer.Stop();
            if (!_disposed && _vm.IsDeleteConfirmationPending)
                _vm.CancelDeleteConfirmation();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.PropertyName == nameof(ReportsViewModel.Mode)) SwitchMode(_vm.Mode);
            else if (e.PropertyName == nameof(ReportsViewModel.StatusText)
                || e.PropertyName == nameof(ReportsViewModel.StatusTone)
                || e.PropertyName == nameof(ReportsViewModel.StatusOffersAgentPrompt)
                || e.PropertyName == nameof(ReportsViewModel.StatusSequence))
                SyncStatus();
            else if (e.PropertyName == nameof(ReportsViewModel.HostStatus)) SyncHostTitle();
            else if (e.PropertyName == nameof(ReportsViewModel.IsLoading) && _loadingCover != null)
            {
                ((Panel)_loadingCover.Parent).Children.Remove(_loadingCover);
                _loadingCover = null;
            }
            else if (e.PropertyName == nameof(ReportsViewModel.IsDeleteConfirmationPending))
            {
                _deleteConfirmTimer.Stop();
                if (_vm.IsDeleteConfirmationPending)
                {
                    _deleteConfirmTimer.Interval = DeleteConfirmTimeoutForTests ?? DefaultDeleteConfirmTimeout;
                    _deleteConfirmTimer.Start();
                }
            }
        }

        /// <summary>
        /// Keep the old mode's normal bounds, leave the maximized state, place the new mode, swap the view,
        /// then save once. Selection, filter, link state and status live in the view model.
        /// </summary>
        private void SwitchMode(DisplayMode mode)
        {
            if (mode == _mode) return;
            // Capture before resizing; otherwise the old view reflows at the destination mode's width.
            (_view as ReportsCompactView)?.CaptureReadingPosition();
            (_view as ReportsWideView)?.CaptureReadingPosition();
            var oldMode = Config(_mode);
            var newMode = Config(mode);
            if (_placed)
            {
                var current = CurrentBounds();
                if (current != null) _state = _state.WithBounds(oldMode, current);
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            }
            _mode = mode;
            _state = _state.WithMode(newMode);
            if (_placed)
            {
                var saved = _state.BoundsFor(newMode);
                var bounds = Place(newMode, saved, saved != null ? Rect(saved) : _screen.GetOwnerBounds(this));
                _state = _state.WithBounds(newMode, bounds);
            }
            else ApplyDefaultSize(newMode);
            ShowView();
            SyncModeChrome(animateLens: true);
            SaveState();
        }

        private ReportsWindowBounds Place(ReportsWindowMode mode, ReportsWindowBounds saved, ToastBounds? near)
        {
            var owner = _screen.GetOwnerBounds(this);
            var work = _screen.GetWorkArea(this, near ?? owner);
            var bounds = ReportsWindowPlacement.Restore(mode, saved, owner, work);
            ApplyBounds(mode, bounds);
            return bounds;
        }

        /// <summary>Loosen the limits, set the bounds, then apply the mode's limits, so WPF never clamps the new size to the old mode's.</summary>
        private void ApplyBounds(ReportsWindowMode mode, ReportsWindowBounds bounds)
        {
            MinWidth = Math.Min(ReportsWindowPlacement.WideMinWidth, ReportsWindowPlacement.CompactMinWidth);
            MinHeight = Math.Min(ReportsWindowPlacement.WideMinHeight, ReportsWindowPlacement.CompactMinHeight);
            MaxWidth = double.PositiveInfinity;
            Left = bounds.Left;
            Top = bounds.Top;
            Width = bounds.Width;
            Height = bounds.Height;
            MinWidth = ReportsWindowPlacement.MinWidth(mode);
            MinHeight = ReportsWindowPlacement.MinHeight(mode);
            MaxWidth = ReportsWindowPlacement.MaxWidth(mode);
        }

        private void ApplyDefaultSize(ReportsWindowMode mode)
        {
            var compact = mode == ReportsWindowMode.Compact;
            ApplyBounds(mode, new ReportsWindowBounds(double.IsNaN(Left) ? 0 : Left, double.IsNaN(Top) ? 0 : Top,
                compact ? ReportsWindowPlacement.CompactWidth : ReportsWindowPlacement.WideWidth,
                compact ? ReportsWindowPlacement.CompactHeight : ReportsWindowPlacement.WideHeight));
        }

        /// <summary>Normal bounds; while maximized or minimized, the bounds the window restores to.</summary>
        private ReportsWindowBounds CurrentBounds()
        {
            if (WindowState == WindowState.Normal)
                return new ReportsWindowBounds(Left, Top, double.IsNaN(Width) ? ActualWidth : Width, double.IsNaN(Height) ? ActualHeight : Height);
            var restore = RestoreBounds;
            return restore.IsEmpty ? null : new ReportsWindowBounds(restore.Left, restore.Top, restore.Width, restore.Height);
        }

        private void CaptureState()
        {
            var mode = Config(_mode);
            if (_placed)
            {
                var current = CurrentBounds();
                if (current != null) _state = _state.WithBounds(mode, current);
            }
            _state = _state.WithMode(mode);
        }

        private void SaveState()
        {
            try { _saveState?.Invoke(_state); }
            catch { } // A failed save must never block hiding or closing.
        }

        private void OnMediaCacheClearRequested(object sender, EventArgs e) => ClearRetainedMedia();

        private void ClearRetainedMedia()
        {
            _lightboxOverlay?.ClearSource();
            (_view as ReportsWideView)?.Images?.ClearImageSources();
            (_view as ReportsCompactView)?.OpenBody?.Images?.ClearImageSources();
            _bitmapCache.Clear();
        }

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!_disposed && !IsVisible)
            {
                _captionHovered = false;
                SyncHostTitle();
                _vm.SetWindowVisible(false);
            }
            if (_disposed || !IsVisible) return;
            if (_placed && WindowState == WindowState.Normal)
            {
                // Shown again after a hide: the monitor layout may have changed meanwhile.
                var mode = Config(_mode);
                var current = CurrentBounds();
                Place(mode, current, current == null ? (ToastBounds?)null : Rect(current));
            }
            _vm.SetWindowVisible(true);
            (_view as ReportsWideView)?.Images?.ReloadIfCleared();
            (_view as ReportsCompactView)?.OpenBody?.Images?.ReloadIfCleared();
        }

        private void OnActivated(object sender, EventArgs e) { if (!_disposed) _vm.RefreshDates(); }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(ApplyLanguage));
                return;
            }
            ApplyLanguage();
        }

        private void ApplyLanguage()
        {
            if (_disposed) return;
            ApplyLocalization();
            _vm.RefreshDates();
            ShowView();
            SyncStatus(restartTimer: false);
        }

        /// <summary>
        /// A maximized WindowChrome window overhangs the monitor by the system frame on every side;
        /// inset the content by that much so nothing is cut off, and stretch the caption to match.
        /// </summary>
        private void OnFrameChanged(object sender, EventArgs e)
        {
            if (_disposed) return;
            // Caption double-click, Win+Up and snapping to the top edge still maximize without the button.
            if (_mode == DisplayMode.Compact && WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                return;
            }
            var inset = WindowState == WindowState.Maximized ? ReportsScreen.MaximizedOverhang(this) : new Thickness(0);
            if (_frame.Margin != inset)
            {
                _frame.Margin = inset;
                _frame.BorderThickness = new Thickness(WindowState == WindowState.Maximized ? 0 : 1);
                _chrome.CaptionHeight = CaptionHeight + inset.Top;
            }
            if (e is RoutedEventArgs) return;
            SyncMaximizeButton();
        }

        private static ReportsWindowMode Config(DisplayMode mode) => mode == DisplayMode.Compact ? ReportsWindowMode.Compact : ReportsWindowMode.Wide;

        private static ToastBounds Rect(ReportsWindowBounds bounds) =>
            new ToastBounds(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

        private static Geometry Freeze(Geometry geometry)
        {
            geometry.Freeze();
            return geometry;
        }
    }
}
