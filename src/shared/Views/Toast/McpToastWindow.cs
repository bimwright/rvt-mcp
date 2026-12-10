using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Data;
using RvtMcp.Plugin.Presentation.Toast;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Views.Toast
{
    internal sealed class McpToastWindow : Window
    {
        private const double CardWidth = 324;
        private const double CardShadowMargin = 10;
        // Left inset aligning body, thumbnail and brand rows with the title column next to the 32 DIP orb (+ 10 gap).
        private const double ContentIndent = 42;
        // Counter dock width: the card minus the optical rim (3), content padding (26) and orb column (42).
        private const double CounterRowWidth = CardWidth - 71;
        // The capture sits in a fixed frame with the image centred on both axes, so the card never
        // changes size between captures of different shapes and only opens or closes as a whole.
        private const double ThumbnailFrameHeight = 120;
        private const double ThumbnailGap = 6;
        private const double ThumbnailRowHeight = ThumbnailGap + ThumbnailFrameHeight;
        private const int ThumbnailOpenMs = 260;
        private const int ThumbnailCloseMs = 240;
        private const int ThumbnailFadeMs = 300;
        private const int DockSlideMs = 300;
        private const int EventSheenMs = 620;
        private const int OrbRippleMs = 520;
        private const int OrbPopMs = 320;
        private const int SpotlightFadeMs = 200;
        private const double BrandSettleOpacity = 0.8;
        private const int BrandRevealDelayMs = 100;
        private const int BrandRevealDurationMs = 500;
        private const int BrandHideDurationMs = 200;
        private const int DetailsRevealDelayMs = 200;
        private const int DetailsLeaveDelayMs = 120;
        private const int DetailsOpenMs = 260;
        private const int DetailsCloseMs = 220;
        // Height the expansion adds: the recent-results panel, plus the pause row when it is shown.
        private const double DetailsExpansionHeight = 157;
        private const double SnoozeRowHeight = 24;
        private const int GwlExStyle = -20;
        private const long WsExNoActivate = 0x08000000L;
        private const long WsExToolWindow = 0x00000080L;

        private readonly TextBlock _iconText;
        private readonly Border _orbBorder;
        private readonly ScaleTransform _orbScale = new ScaleTransform(1, 1);
        private readonly Border _orbPulseRing;
        private readonly ScaleTransform _orbPulseScale = new ScaleTransform(1, 1);
        private int _orbEffectGeneration;
        private readonly TextBlock _titleText;
        // Title = identity ("rvt-mcp 2027 · Claude") + PID. The PID is always laid out, so revealing it never moves
        // the card; its brush fades in on a deliberate hover.
        private readonly Run _titleIdentityRun = new Run();
        private readonly Run _titlePidRun;
        private readonly SolidColorBrush _pidBrush;
        private DispatcherTimer _pidRevealTimer;
        private bool _pidShown;
        private readonly DockPanel _detailsBody;
        private readonly Border _snoozeButton;
        // Pause toggles in place: the card stays open and the button offers Resume, so a mis-click is undone at once.
        private readonly Func<bool> _isPaused;
        private readonly Func<bool, bool> _setPaused;
        private readonly Run _pauseIcon = new Run();
        private readonly Run _pauseText = new Run();
        private bool _pauseShown;
        private MouseButtonEventHandler _snoozeUpHandler;
        private readonly TextBlock _toolText;
        private readonly TextBlock _bodyText;
        private readonly Viewbox _counterRow;
        private readonly Border _counterDock;
        private readonly Grid _dockGrid;
        private readonly Grid[] _dockCells = new Grid[3];
        private readonly Border _dockSlider;
        private readonly TranslateTransform _dockSliderShift = new TranslateTransform();
        private int _activeDockColumn;
        private int _dockSlideGeneration;
        private bool _dockSliderAnimating;
        private DateTime _dockSlideEndUtc;
        private double _dockTargetX;
        private double _dockTargetWidth;
        private bool _hasRenderedSnapshot;
        private int _lastSucceeded;
        private int _lastFailed;
        private int _lastImages;
        private readonly RollingToastNumber _successCount = new RollingToastNumber();
        private readonly RollingToastNumber _failedCount = new RollingToastNumber();
        private readonly RollingToastNumber _captureCount = new RollingToastNumber();
        private readonly TextBlock _successLabel;
        private readonly TextBlock _failedLabel;
        private readonly TextBlock _captureLabel;
        private readonly TextBlock _brandText;
        private readonly TextBlock _brandShine;
        private readonly Grid _brandRow;
        private readonly Grid _brandCell;
        private readonly ToastCardViewModel _card;
        private readonly Border _detailsRow;
        private readonly ToastActivityPanel _detailsPanel;
        private readonly TranslateTransform _detailsShift = new TranslateTransform(0, -6);
        private DispatcherTimer _detailsRevealTimer;
        private DispatcherTimer _detailsHideTimer;
        private bool _detailsRevealed;
        private bool _detailsHiding;
        private int _detailsGeneration;
        private MouseButtonEventHandler _detailsUpHandler;
        private readonly Border _thumbnailRow;
        private readonly Border _thumbnailHost;
        private readonly Image _thumbnailImage;
        private readonly Image _thumbnailBack;
        private string _thumbnailPath;
        private bool _thumbnailShown;
        private int _thumbnailStateGeneration;
        private int _thumbnailSwapGeneration;
        private readonly TranslateTransform _brandSweep = new TranslateTransform(-0.75, 0);
        private readonly TranslateTransform _shineSweep = new TranslateTransform(-0.75, 0);
        private readonly RadialGradientBrush _cursorRimBrush;
        private readonly RadialGradientBrush _cursorCausticBrush;
        private readonly Border _cursorRimOverlay;
        private readonly Border _cursorCausticLayer;
        private bool _spotlightVisible;
        private int _spotlightGeneration;
        private readonly TranslateTransform _eventSheenSweep = new TranslateTransform(-1.2, 0);
        private readonly Border _eventSheenLayer;
        private int _eventSheenGeneration;
        private readonly Border _glassBody;
        private readonly Func<Point> _cursorPosition;
        private readonly Func<bool> _motionEnabled;
        private readonly Border _root;
        private readonly TranslateTransform _slideTransform;
        private readonly ScaleTransform _scaleTransform;
        private Border _closeHost;
        private TextBlock _closeGlyph;
        private MouseButtonEventHandler _closeHostMouseUpHandler;
        private MouseEventHandler _closeHostMouseEnterHandler;
        private MouseEventHandler _closeHostMouseLeaveHandler;
        private MouseEventHandler _mouseEnterHandler;
        private MouseEventHandler _mouseMoveHandler;
        private MouseEventHandler _mouseLeaveHandler;
        private DispatcherTimer _brandRevealTimer;
        private int _brandHideGeneration;
        private bool _brandPointerOver;
        private bool _brandPointerMoved;
        private bool _brandRevealed;
        private bool _brandHiding;
        private MouseButtonEventHandler _mouseUpHandler;
        private MouseButtonEventHandler _thumbnailUpHandler;
        private EventHandler _sourceInitializedHandler;
        private EventHandler _closedHandler;
        private bool _isClosing;
        private Action<McpToastWindow, long> _activityClosed;
        private Action<long> _activityPointerEntered;
        private Action<long> _activityPointerLeft;
        private bool _hasPointerPosition;
        private int _lastPointerX;
        private int _lastPointerY;
        private bool _closedCallbackRaised;
        private bool _handlersDetached;
        private bool _showBranding = true;
        private int _glassOpacityPercent = PreferenceValues.DefaultToastOpacityPercent;
        private DockPanel _dragHeader;
        private bool _dragEnabled;
        private bool _alignRight;
        private bool _growUp;
        private bool _dragPending;
        private bool _dragStarted;
        private Point _dragPointerStart;
        private Point _dragWindowStart;
        private int _positionGeneration;
        internal bool IsDragging => _dragPending;
        internal bool HasExpandedRows => _detailsRevealed || _thumbnailShown;
        internal bool IsPositionAnimating { get; private set; }
        internal Action<double> PrepareExpansion { get; set; }
        internal Func<Point, Point> ConstrainDrag { get; set; }
        internal Action<Point> DragCompleted { get; set; }

        public McpToastViewModel ViewModel => _card.Payload;

        public long CardId => _card.CardId;

        /// <summary>
        /// Activity-card constructor. The manager owns timing and lifecycle; this
        /// window only renders the snapshot and reports user/window events.
        /// </summary>
        public McpToastWindow(
            ActivitySnapshot snapshot,
            Action<McpToastWindow, long> onClosed,
            Action<long> onDismiss,
            Action<long> onClick,
            Action<long> onPointerEntered,
            Action<long> onPointerLeft,
            Func<Point> cursorPosition = null,
            Func<bool> motionEnabled = null,
            string instanceIdentity = null,
            Func<bool> isPaused = null,
            Func<bool, bool> setPaused = null)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var identityTitle = string.IsNullOrWhiteSpace(instanceIdentity) ? BrandAssets.ProductName : instanceIdentity;
            // This window runs inside Revit; never take its PID from a gateway or report payload.
            using (var process = Process.GetCurrentProcess()) _titlePidRun = new Run(" · PID " + process.Id);
            _pidBrush = new SolidColorBrush(McpToastTheme.TextSecondary.Color) { Opacity = 0 };
            _titlePidRun.Foreground = _pidBrush;
            _isPaused = isPaused;
            _setPaused = setPaused;
            _card = new ToastCardViewModel(snapshot, identityTitle, onDismiss, onClick);
            DataContext = _card;
            _activityClosed = onClosed;
            _activityPointerEntered = onPointerEntered;
            _activityPointerLeft = onPointerLeft;
            _cursorPosition = cursorPosition ?? ReadCursorPosition;
            _motionEnabled = motionEnabled ?? (() => SystemParameters.ClientAreaAnimation);

            FontFamily = McpToastTheme.UiFont;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Width = CardWidth + CardShadowMargin * 2;
            Opacity = 0;

            _slideTransform = new TranslateTransform(-24, 0);
            _scaleTransform = new ScaleTransform(0.96, 0.96);

            var transformGroup = new TransformGroup();
            transformGroup.Children.Add(_scaleTransform);
            transformGroup.Children.Add(_slideTransform);

            _cursorRimBrush = McpToastTheme.CreateCursorRimBrush();
            _cursorCausticBrush = McpToastTheme.CreateCursorCausticBrush();

            _root = new Border
            {
                Width = CardWidth,
                Margin = new Thickness(CardShadowMargin),
                Padding = new Thickness(McpToastTheme.RimThickness),
                CornerRadius = new CornerRadius(McpToastTheme.OuterCornerRadius),
                Background = McpToastTheme.OpticalRimBrush,
                BorderThickness = new Thickness(0),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = transformGroup,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 22,
                    ShadowDepth = 6,
                    Opacity = 0.16,
                    Color = McpToastTheme.ShadowColor
                }
            };

            // Optical rim spotlight sits over _root's 1.5 DIP bevel and tracks the cursor in pure white light.
            _cursorRimOverlay = new Border
            {
                Margin = new Thickness(-McpToastTheme.RimThickness),
                CornerRadius = new CornerRadius(McpToastTheme.OuterCornerRadius),
                BorderThickness = new Thickness(McpToastTheme.RimThickness),
                BorderBrush = _cursorRimBrush,
                Opacity = 0,
                IsHitTestVisible = false
            };

            var meniscus = new Border
            {
                Height = 24,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(McpToastTheme.InnerCornerRadius, McpToastTheme.InnerCornerRadius, 0, 0),
                Background = McpToastTheme.GlassMeniscusBrush,
                IsHitTestVisible = false
            };

            _cursorCausticLayer = new Border
            {
                CornerRadius = new CornerRadius(McpToastTheme.InnerCornerRadius),
                Background = _cursorCausticBrush,
                Opacity = 0,
                IsHitTestVisible = false
            };

            _eventSheenLayer = new Border
            {
                CornerRadius = new CornerRadius(McpToastTheme.InnerCornerRadius),
                Background = McpToastTheme.CreateEventSheenBrush(_eventSheenSweep),
                Opacity = 0,
                IsHitTestVisible = false
            };

            var content = new Grid { Margin = new Thickness(13, 12, 13, 12) };
            // Row 0: orb + identity/PID + latest tool title + close control.
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row 1: unified recessed counter dock (or status summary) in one fixed-height row (8 top margin + 33 natural dock height = 1:1 crisp rendering).
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(41) });
            // Row 2: hover-revealed recent activity timeline + pause row.
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row 3: latest capture thumbnail preview.
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row 4: hover-revealed BIMwright wordmark.
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new DockPanel { LastChildFill = true };
            _dragHeader = header;
            header.PreviewMouseLeftButtonDown += OnHeaderMouseDown;
            PreviewMouseMove += OnDragMouseMove;
            PreviewMouseLeftButtonUp += OnDragMouseUp;
            LostMouseCapture += OnDragCaptureLost;

            _iconText = new TextBlock
            {
                FontFamily = McpToastTheme.IconFont,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _orbBorder = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Background = McpToastTheme.OrbSurfaceBrush,
                BorderBrush = McpToastTheme.OrbBorder,
                BorderThickness = new Thickness(1),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _orbScale,
                Child = _iconText
            };
            _orbPulseRing = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                BorderBrush = McpToastTheme.RippleNeutral,
                BorderThickness = new Thickness(1.5),
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _orbPulseScale
            };
            var orbHost = new Grid
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 1, 10, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            orbHost.Children.Add(_orbPulseRing);
            orbHost.Children.Add(_orbBorder);
            DockPanel.SetDock(orbHost, Dock.Left);
            header.Children.Add(orbHost);

            var closeHost = _closeHost = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Top
            };
            var closeGlyph = _closeGlyph = new TextBlock
            {
                Text = "\uE711",
                FontFamily = McpToastTheme.IconFont,
                FontSize = 9.5,
                Foreground = McpToastTheme.CloseIcon,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            closeHost.Child = closeGlyph;
            _closeHostMouseUpHandler = (_, e) =>
            {
                e.Handled = true;
                _card.DismissCommand.Execute(null);
            };
            _closeHostMouseEnterHandler = (_, __) =>
            {
                closeHost.Background = McpToastTheme.CloseHoverBackground;
                closeHost.BorderBrush = McpToastTheme.CloseHoverBorder;
                closeGlyph.Foreground = McpToastTheme.Text;
            };
            _closeHostMouseLeaveHandler = (_, __) =>
            {
                closeHost.Background = Brushes.Transparent;
                closeHost.BorderBrush = Brushes.Transparent;
                closeGlyph.Foreground = McpToastTheme.CloseIcon;
            };
            closeHost.MouseLeftButtonUp += _closeHostMouseUpHandler;
            closeHost.MouseEnter += _closeHostMouseEnterHandler;
            closeHost.MouseLeave += _closeHostMouseLeaveHandler;
            DockPanel.SetDock(closeHost, Dock.Right);
            header.Children.Add(closeHost);

            _titleText = new TextBlock
            {
                FontWeight = FontWeights.Medium,
                FontSize = 11,
                Foreground = McpToastTheme.TextSecondary,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            _titleText.Inlines.Add(_titleIdentityRun);
            _titleText.Inlines.Add(_titlePidRun);
            SetIdentityTitle(identityTitle);

            _toolText = new TextBlock
            {
                Margin = new Thickness(0, 1, 4, 0),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = McpToastTheme.Text,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            headerText.Children.Add(_titleText);
            headerText.Children.Add(_toolText);
            header.Children.Add(headerText);

            Grid.SetRow(header, 0);
            content.Children.Add(header);

            var body = new Grid { Margin = new Thickness(ContentIndent, 8, 0, 0) };
            // Unified recessed glass counter dock: three star columns with a sliding specular lens
            // tracked directly against the target column's laid-out Offset and ActualWidth.
            _dockGrid = new Grid { MinWidth = CounterRowWidth - 8 };
            for (var i = 0; i < 3; i++)
                _dockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _dockSlider = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                CornerRadius = new CornerRadius(McpToastTheme.DockLensCornerRadius),
                Background = McpToastTheme.DockLensBrush,
                BorderBrush = McpToastTheme.DockLensBorder,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                RenderTransform = _dockSliderShift
            };
            Grid.SetColumn(_dockSlider, 0);
            Grid.SetColumnSpan(_dockSlider, 3);
            _dockGrid.Children.Add(_dockSlider);
            _dockGrid.SizeChanged += OnDockLayoutSizeChanged;

            _successLabel = AddDockCounter(_dockGrid, 0, McpToastTheme.DotSuccess, _successCount, out _dockCells[0]);
            _failedLabel = AddDockCounter(_dockGrid, 1, McpToastTheme.DotError, _failedCount, out _dockCells[1]);
            _captureLabel = AddDockCounter(_dockGrid, 2, McpToastTheme.DotCapture, _captureCount, out _dockCells[2]);
            foreach (var cell in _dockCells)
                cell.SizeChanged += OnDockLayoutSizeChanged;

            _counterDock = new Border
            {
                MinWidth = CounterRowWidth,
                Padding = new Thickness(3),
                CornerRadius = new CornerRadius(McpToastTheme.DockCornerRadius),
                Background = McpToastTheme.DockTrackBackground,
                BorderBrush = McpToastTheme.DockTrackBorder,
                BorderThickness = new Thickness(1),
                Child = _dockGrid
            };
            // Long translations and large counts shrink within the same row; card size never changes.
            _counterRow = new Viewbox
            {
                Child = _counterDock,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            body.Children.Add(_counterRow);
            _bodyText = new TextBlock
            {
                FontSize = 12,
                Foreground = McpToastTheme.TextSecondary,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            body.Children.Add(_bodyText);
            Grid.SetRow(body, 1);
            content.Children.Add(body);

            _detailsPanel = new ToastActivityPanel(_motionEnabled)
            {
                Opacity = 0, RenderTransform = _detailsShift
            };
            _snoozeButton = CreateSnoozeButton();
            // DockPanel, not StackPanel: the panel keeps the row's finite height as its constraint, so the explicit
            // re-measure on each reveal sees its new entries.
            _detailsBody = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_snoozeButton, Dock.Bottom);
            _detailsBody.Children.Add(_snoozeButton);
            _detailsBody.Children.Add(_detailsPanel);
            _detailsRow = new Border
            {
                Height = 0, ClipToBounds = true, Visibility = Visibility.Collapsed,
                Child = _detailsBody, Cursor = Cursors.Arrow
            };
            // Reading/scrolling the preview must not invoke the card's dismiss action.
            _detailsUpHandler = (_, e) => e.Handled = true;
            _detailsRow.MouseLeftButtonUp += _detailsUpHandler;
            Grid.SetRow(_detailsRow, 2);
            content.Children.Add(_detailsRow);

            _thumbnailImage = CreateThumbnailImage();
            _thumbnailBack = CreateThumbnailImage();
            var thumbnailStack = new Grid();
            thumbnailStack.Children.Add(_thumbnailBack);
            thumbnailStack.Children.Add(_thumbnailImage);
            _thumbnailHost = new Border
            {
                Margin = new Thickness(ContentIndent, ThumbnailGap, 0, 0),
                Height = ThumbnailFrameHeight,
                Padding = new Thickness(3),
                CornerRadius = new CornerRadius(McpToastTheme.SectionCornerRadius),
                BorderBrush = McpToastTheme.HairlineBorder,
                BorderThickness = new Thickness(1),
                Background = McpToastTheme.ThumbnailBackground,
                Child = thumbnailStack,
                Cursor = Cursors.Hand
            };
            _thumbnailUpHandler = (_, e) =>
            {
                e.Handled = true;
                OpenThumbnail();
            };
            _thumbnailHost.MouseLeftButtonUp += _thumbnailUpHandler;
            // The row clips the frame while it opens and closes; its height is what the card follows.
            _thumbnailRow = new Border
            {
                Height = 0,
                ClipToBounds = true,
                Child = _thumbnailHost,
                Visibility = Visibility.Collapsed
            };
            Grid.SetRow(_thumbnailRow, 3);
            content.Children.Add(_thumbnailRow);

            _brandRow = new Grid { Margin = new Thickness(ContentIndent, 6, 0, 0) };

            _brandText = new TextBlock
            {
                // Hidden until a real hover. The reveal mask samples fully transparent
                // while the sweep sits at -0.75, so a collapsed row that is shown early
                // still draws no letters.
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = BrandAssets.ProductTag,
                OpacityMask = BuildBrandRevealMask(_brandSweep),
                Inlines =
                {
                    new Run(BrandAssets.WordmarkLeft) { Foreground = McpToastTheme.BrandBim },
                    new Run(BrandAssets.WordmarkRight) { Foreground = McpToastTheme.BrandWright }
                }
            };

            _brandShine = new TextBlock
            {
                // The wordmark again in lighter tints, masked to a narrow band that sweeps
                // with the wipe — the wave passes inside the letterforms.
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                OpacityMask = BuildShineMask(_shineSweep),
                Inlines =
                {
                    new Run(BrandAssets.WordmarkLeft) { Foreground = McpToastTheme.BrandBimShine },
                    new Run(BrandAssets.WordmarkRight) { Foreground = McpToastTheme.BrandWrightShine }
                }
            };

            _brandCell = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            _brandCell.Children.Add(_brandText);
            _brandCell.Children.Add(_brandShine);
            _brandRow.Children.Add(_brandCell);

            Grid.SetRow(_brandRow, 4);
            content.Children.Add(_brandRow);
            ParkBrandRow();

            RenderCard();

            BindCard();

            var glassLayers = new Grid();
            glassLayers.Children.Add(meniscus);
            glassLayers.Children.Add(_cursorCausticLayer);
            glassLayers.Children.Add(_eventSheenLayer);
            glassLayers.Children.Add(content);

            _glassBody = new Border
            {
                CornerRadius = new CornerRadius(McpToastTheme.InnerCornerRadius),
                Background = McpToastTheme.GlassSurfaceBrush,
                BorderBrush = McpToastTheme.GlassInnerTopHighlight,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = glassLayers
            };

            var rootLayers = new Grid();
            rootLayers.Children.Add(_glassBody);
            rootLayers.Children.Add(_cursorRimOverlay);

            _root.Child = rootLayers;
            _root.Cursor = Cursors.Hand;
            Content = _root;

            _mouseEnterHandler = (_, e) =>
            {
                var moved = PointerPositionChanged();
                if (moved)
                    _activityPointerEntered?.Invoke(CardId);
                _brandPointerOver = true;
                if (moved)
                {
                    _brandPointerMoved = true;
                    UpdateCursorSpotlight(e.GetPosition(_root));
                    SetSpotlightVisible(true);
                    ScheduleBrandReveal();
                    SchedulePidReveal();
                    ScheduleDetailsReveal();
                }
            };
            // A card that opens under a still cursor ignores that enter. The first
            // real movement while the pointer remains inside is the hover.
            _mouseMoveHandler = (_, e) =>
            {
                if (!_brandPointerOver)
                    return;
                if (_brandPointerMoved)
                    UpdateCursorSpotlight(e.GetPosition(_root));
                if (!PointerPositionChanged())
                    return;
                // The card opened under a still cursor, so MouseEnter did not count.
                // This first real movement is the hover: pause idle as well as reveal the wordmark.
                _activityPointerEntered?.Invoke(CardId);
                _brandPointerMoved = true;
                UpdateCursorSpotlight(e.GetPosition(_root));
                SetSpotlightVisible(true);
                ScheduleBrandReveal();
                SchedulePidReveal();
                ScheduleDetailsReveal();
            };
            _mouseLeaveHandler = (_, __) =>
            {
                if (_dragPending || !PointerPositionChanged())
                    return;
                _activityPointerLeft?.Invoke(CardId);
                _brandPointerOver = false;
                _brandPointerMoved = false;
                SetSpotlightVisible(false);
                HideBrand(immediate: false);
                HidePid(immediate: false);
                ScheduleDetailsHide();
            };
            _mouseUpHandler = (_, e) =>
            {
                if (e.Handled)
                    return;
                if (e.OriginalSource is Border activityCloseBorder && activityCloseBorder == closeHost)
                    return;
                if (_isClosing)
                {
                    e.Handled = true;
                    return;
                }
                _card.ClickCommand.Execute(null);
                e.Handled = true;
            };
            MouseEnter += _mouseEnterHandler;
            MouseMove += _mouseMoveHandler;
            MouseLeave += _mouseLeaveHandler;
            MouseLeftButtonUp += _mouseUpHandler;

            // Also reconcile unexpected native/owner closes. Normal fade and force-close
            // paths call NotifyClosed explicitly, while this event covers a window closed
            // by WPF or the owner before those paths reach their finally block.
            _closedHandler = (_, __) => NotifyClosed();
            Closed += _closedHandler;

            // Without WS_EX_NOACTIVATE each shown toast can steal keyboard focus
            // from Revit mid-typing. Clicks are still delivered; only activation is blocked.
            _sourceInitializedHandler = (_, __) => MakeNoActivate();
            SourceInitialized += _sourceInitializedHandler;
        }

        public void PlayEnterAnimation()
        {
            if (!_motionEnabled())
            {
                _slideTransform.X = 0;
                _scaleTransform.ScaleX = _scaleTransform.ScaleY = 1;
                Opacity = 1;
                return;
            }
            var duration = TimeSpan.FromMilliseconds(280);
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };

            _slideTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(_alignRight ? 24 : -24, 0, duration) { EasingFunction = ease });
            _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
            _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        }

        internal void SetPositionPreferences(bool dragEnabled, bool alignRight, bool growUp)
        {
            _dragEnabled = dragEnabled;
            _alignRight = alignRight;
            _growUp = growUp;
            _root.RenderTransformOrigin = new Point(alignRight ? 1 : 0, growUp ? 1 : 0);
            _dragHeader.Cursor = dragEnabled ? Cursors.SizeAll : Cursors.Hand;
            if (!dragEnabled) CancelHeaderDrag();
        }

        internal void MoveTo(double top, double left)
        {
            var fromTop = Top;
            var fromLeft = Left;
            SetPosition(top, left);
            if (!_motionEnabled() || !IsVisible) return;
            var generation = ++_positionGeneration;
            IsPositionAnimating = true;
            var duration = TimeSpan.FromMilliseconds(260);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var move = new DoubleAnimation(fromTop, top, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
            move.Completed += (_, __) => { if (generation == _positionGeneration) IsPositionAnimating = false; };
            BeginAnimation(TopProperty, move);
            BeginAnimation(LeftProperty, new DoubleAnimation(fromLeft, left, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }

        public void SetPosition(double top, double left)
        {
            if (double.IsNaN(top) || double.IsInfinity(top) || double.IsNaN(left) || double.IsInfinity(left)) return;
            ++_positionGeneration;
            IsPositionAnimating = false;
            // A previous animation's held value must not override a direct reflow.
            BeginAnimation(TopProperty, null);
            BeginAnimation(LeftProperty, null);
            Top = top;
            Left = left;
        }

        private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_dragEnabled || _isClosing || IsWithin(e.OriginalSource as DependencyObject, _closeHost)) return;
            BeginHeaderDrag(_cursorPosition());
            if (_dragPending) e.Handled = true;
        }

        private static bool IsWithin(DependencyObject child, DependencyObject ancestor)
        {
            while (child != null)
            {
                if (ReferenceEquals(child, ancestor)) return true;
                child = child is Visual ? VisualTreeHelper.GetParent(child) : LogicalTreeHelper.GetParent(child);
            }
            return false;
        }

        internal void BeginHeaderDrag(Point screenPoint)
        {
            if (!_dragEnabled || _isClosing || !IsCursorPointValid(screenPoint)) return;
            SetPosition(Top, Left);
            _dragPointerStart = screenPoint;
            _dragWindowStart = new Point(Left, Top);
            // Capture may synchronously route synthetic move/lost-capture events.
            // Do not expose a pending gesture until capture has actually succeeded.
            if (!CaptureMouse()) return;
            _dragPending = true;
            _dragStarted = false;
            CancelDetailsRevealTimer();
            CancelDetailsHideTimer();
            _activityPointerEntered?.Invoke(CardId);
        }

        private Vector ScreenDelta(Point screenPoint)
        {
            var delta = screenPoint - _dragPointerStart;
            var source = PresentationSource.FromVisual(this);
            return source?.CompositionTarget != null ? source.CompositionTarget.TransformFromDevice.Transform(delta) : delta;
        }

        internal void ContinueHeaderDrag(Point screenPoint)
        {
            if (!_dragPending || !IsCursorPointValid(screenPoint)) return;
            var delta = ScreenDelta(screenPoint);
            if (!_dragStarted)
            {
                if (!ToastPlacement.DragThreshold(delta.X, delta.Y,
                    SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance)) return;
                _dragStarted = true;
                HideDetails(immediate: true);
                HideBrand(immediate: true);
                HidePid(immediate: true);
                UpdateLayout();
            }
            var point = new Point(_dragWindowStart.X + delta.X, _dragWindowStart.Y + delta.Y);
            if (ConstrainDrag != null) point = ConstrainDrag(point);
            SetPosition(point.Y, point.X);
        }

        private void OnDragMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragPending) return;
            if (e.LeftButton != MouseButtonState.Pressed) { CancelHeaderDrag(); return; }
            ContinueHeaderDrag(_cursorPosition());
            e.Handled = true;
        }

        internal bool FinishHeaderDrag()
        {
            if (!_dragPending) return false;
            var dragged = _dragStarted;
            _dragPending = _dragStarted = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (dragged) DragCompleted?.Invoke(new Point(Left, Top));
            ReconcileDragPointer();
            return dragged;
        }

        private void OnDragMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (FinishHeaderDrag()) e.Handled = true;
        }

        internal void CancelHeaderDrag()
        {
            if (!_dragPending) return;
            _dragPending = _dragStarted = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            ReconcileDragPointer();
        }

        private void OnDragCaptureLost(object sender, MouseEventArgs e) => CancelHeaderDrag();

        private void ReconcileDragPointer()
        {
            if (!IsMouseOver) _activityPointerLeft?.Invoke(CardId);
            else
            {
                _brandPointerOver = _brandPointerMoved = true;
                ScheduleBrandReveal();
                SchedulePidReveal();
                ScheduleDetailsReveal();
            }
        }

        /// <summary>Reconcile the visible activity card without replaying enter animation.</summary>
        public void Update(ActivitySnapshot snapshot)
        {
            if (_closedCallbackRaised || snapshot == null || snapshot.CardId != CardId)
                return;
            _card.Apply(snapshot);
            RenderCard();
        }

        /// <summary>
        /// Arm or remove the hover wordmark. Turning it on leaves the card clean
        /// until the pointer actually moves onto it. Turning it off removes the
        /// wordmark immediately.
        /// </summary>
        public void SetShowBranding(bool show)
        {
            if (_showBranding == show || _closedCallbackRaised)
                return;
            _showBranding = show;
            if (!show)
            {
                HideBrand(immediate: true);
                return;
            }
            if (!_brandRevealed)
                ParkBrandRow();
            if (_brandPointerOver && _brandPointerMoved)
                ScheduleBrandReveal();
        }

        /// <summary>
        /// Updates only the frosted glass background alpha (70-100%, step 2) in place so
        /// text, icons and the optical rim stay crisp with zero flicker or relayout.
        /// </summary>
        public void SetGlassOpacity(int opacityPercent)
        {
            var normalized = PreferenceValues.ToastOpacityPercent(opacityPercent);
            if (_glassOpacityPercent == normalized || _closedCallbackRaised)
                return;
            _glassOpacityPercent = normalized;
            _glassBody.Background = McpToastTheme.BuildGlassSurfaceBrush(normalized);
        }

        /// <summary>
        /// Re-applies localized chrome to the visible card after an L.Changed swap.
        /// This deliberately does not go through the aggregator: counts, CardId,
        /// deadline and hover state remain untouched. Status cards may provide a
        /// late-bound title/body resolver so their localized copy changes as well.
        /// </summary>
        public void RefreshLocalization()
        {
            if (_closedCallbackRaised)
                return;

            _card.RefreshLocalization();
            RenderCard(preserveSnapshot: true);
            _detailsPanel.RefreshLocalization();
        }

        public void CloseImmediate()
        {
            if (_closedCallbackRaised)
                return;
            _isClosing = true;
            try { Close(); }
            finally { NotifyClosed(); }
        }

        /// <summary>
        /// A real pointer movement while branding is armed. Quick passes cancel
        /// during the delay, so the wordmark never flashes. A second movement
        /// while the letters are already up does not replay the wipe.
        /// </summary>
        private void ScheduleBrandReveal()
        {
            if (_dragPending || !_showBranding || !_brandPointerOver || _closedCallbackRaised || _isClosing)
                return;
            if (_brandRevealed && !_brandHiding)
                return;
            if (_brandHiding)
                ParkBrandRow();
            if (!_motionEnabled())
            {
                ShowBrandSettled();
                return;
            }
            if (_brandRevealTimer != null)
                return;

            _brandRevealTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BrandRevealDelayMs) };
            _brandRevealTimer.Tick += (_, __) =>
            {
                CancelBrandRevealTimer();
                if (!_showBranding || !_brandPointerOver || _closedCallbackRaised || _isClosing)
                    return;
                BeginBrandReveal();
            };
            _brandRevealTimer.Start();
        }

        /// <summary>
        /// "rvt-mcp 2027 · Claude": the manager passes it again on every update, because the latest call may come
        /// from another agent. Null or empty falls back to the product name.
        /// </summary>
        internal void SetIdentityTitle(string identity)
        {
            var title = string.IsNullOrWhiteSpace(identity) ? BrandAssets.ProductName : identity;
            if (_titleIdentityRun.Text != title) _titleIdentityRun.Text = title;
            _titleText.ToolTip = title + _titlePidRun.Text;
        }

        /// <summary>
        /// The PID fades in on a deliberate hover, like the wordmark, but independently of the branding preference.
        /// </summary>
        private void SchedulePidReveal()
        {
            if (_dragPending || !_brandPointerOver || !_brandPointerMoved || _closedCallbackRaised || _isClosing
                || _pidShown || _pidRevealTimer != null)
                return;
            if (!_motionEnabled())
            {
                FadePid(show: true, immediate: true);
                return;
            }
            _pidRevealTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BrandRevealDelayMs) };
            _pidRevealTimer.Tick += (_, __) =>
            {
                CancelPidRevealTimer();
                if (_brandPointerOver && !_dragPending && !_isClosing && !_closedCallbackRaised)
                    FadePid(show: true, immediate: false);
            };
            _pidRevealTimer.Start();
        }

        private void HidePid(bool immediate)
        {
            CancelPidRevealTimer();
            if (_pidShown || immediate)
                FadePid(show: false, immediate: immediate || !_motionEnabled());
        }

        private void FadePid(bool show, bool immediate)
        {
            _pidShown = show;
            var target = show ? 1.0 : 0.0;
            if (immediate)
            {
                _pidBrush.BeginAnimation(Brush.OpacityProperty, null);
                _pidBrush.Opacity = target;
                return;
            }
            var fade = new DoubleAnimation(target, TimeSpan.FromMilliseconds(show ? BrandRevealDurationMs : BrandHideDurationMs))
            {
                EasingFunction = new QuadraticEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            // Settle on the base value so no clock outlives the fade; a reversed fade owns the brush by then.
            fade.Completed += (_, __) =>
            {
                if (_pidShown != show || _closedCallbackRaised) return;
                _pidBrush.BeginAnimation(Brush.OpacityProperty, null);
                _pidBrush.Opacity = target;
            };
            _pidBrush.BeginAnimation(Brush.OpacityProperty, fade);
        }

        private void CancelPidRevealTimer()
        {
            _pidRevealTimer?.Stop();
            _pidRevealTimer = null;
        }

        /// <summary>
        /// "Pause for today" / "Resume" at the foot of the expanded card; absent when no handler was given.
        /// </summary>
        private Border CreateSnoozeButton()
        {
            var text = new TextBlock { FontSize = 11, Foreground = McpToastTheme.TextSecondary, VerticalAlignment = VerticalAlignment.Center };
            _pauseIcon.FontFamily = McpToastTheme.IconFont;
            _pauseIcon.FontSize = 11;
            text.Inlines.Add(_pauseIcon);
            text.Inlines.Add(_pauseText);
            var button = new Border
            {
                Height = SnoozeRowHeight - 4,
                Margin = new Thickness(0, 4, 0, 0),
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Right,
                Cursor = Cursors.Hand,
                Child = text,
                Visibility = _setPaused == null ? Visibility.Collapsed : Visibility.Visible
            };
            ShowPauseState(button, paused: false);
            if (_setPaused != null)
            {
                _snoozeUpHandler = (_, e) =>
                {
                    // The card's own click opens History; this click only pauses or resumes, and the card stays.
                    e.Handled = true;
                    if (!_isClosing && !_closedCallbackRaised) ShowPauseState(button, _setPaused(!_pauseShown));
                };
                button.MouseLeftButtonUp += _snoozeUpHandler;
                button.MouseEnter += (_, __) => button.Background = McpToastTheme.CloseHoverBackground;
                button.MouseLeave += (_, __) => button.Background = Brushes.Transparent;
            }
            return button;
        }

        private void ShowPauseState(Border button, bool paused)
        {
            _pauseShown = paused;
            _pauseIcon.Text = paused ? "\uE768" : "\uE708";
            var label = paused ? Localized("toast.snooze.resume", "Resume") : Localized("toast.snooze.today", "Pause for today");
            _pauseText.Text = "  " + label;
            button.ToolTip = paused
                ? Localized("toast.snooze.resume.help", "Notifications are paused in every Revit until midnight. Click to show them again now.")
                : Localized("toast.snooze.today.help",
                    "Hide activity notifications in every Revit until midnight. Turn them back on in Settings or with the toast button.");
            System.Windows.Automation.AutomationProperties.SetName(button, label);
        }

        private static string Localized(string key, string fallback)
        {
            var value = L.T(key);
            return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
        }

        /// <summary>
        /// Intent delay is independent of branding and reduced motion. A passing pointer
        /// or a card appearing underneath a still pointer never exposes outcome content.
        /// </summary>
        private void ScheduleDetailsReveal()
        {
            CancelDetailsHideTimer();
            if (_dragPending || !_brandPointerOver || !_brandPointerMoved || _closedCallbackRaised || _isClosing
                || _card.IsStatus || _card.RecentEntries.Count == 0)
                return;
            if (_detailsRevealed)
            {
                // Reverse an interrupted close from its current height, without resetting
                // the reader's scroll position or replaying a complete entrance.
                if (_detailsHiding)
                    BeginDetailsReveal();
                return;
            }
            if (_detailsRevealTimer != null)
                return;
            _detailsRevealTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(DetailsRevealDelayMs)
            };
            _detailsRevealTimer.Tick += (_, __) =>
            {
                CancelDetailsRevealTimer();
                if (_brandPointerOver && _brandPointerMoved && !_isClosing && !_closedCallbackRaised)
                    BeginDetailsReveal();
            };
            _detailsRevealTimer.Start();
        }

        private void BeginDetailsReveal()
        {
            if (_card.IsStatus || _card.RecentEntries.Count == 0)
                return;
            var newReading = !_detailsRevealed;
            if (newReading)
            {
                PrepareExpansion?.Invoke(DetailsExpansionHeight + (_snoozeButton.Visibility == Visibility.Visible ? SnoozeRowHeight : 0));
                _detailsShift.Y = _growUp ? 6 : -6;
                _detailsPanel.SetEntries(_card.RecentEntries);
                // A pause set elsewhere (Settings, another Revit) shows as Resume here.
                if (_isPaused != null && _setPaused != null) ShowPauseState(_snoozeButton, _isPaused());
            }
            // New results refresh this view separately. A reversal/height retarget must
            // preserve its scroll position; only a genuinely new hover starts at the tail.
            _detailsRevealed = true;
            _detailsHiding = false;
            var generation = ++_detailsGeneration;
            _detailsBody.Measure(new Size(CardWidth - 30, double.PositiveInfinity));
            var height = _detailsBody.DesiredSize.Height;
            _detailsRow.Visibility = Visibility.Visible;
            if (newReading)
                _detailsPanel.ScrollToLatest();
            if (!_motionEnabled())
            {
                SettleDetailsOpen(height);
                return;
            }
            var duration = TimeSpan.FromMilliseconds(DetailsOpenMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var open = new DoubleAnimation(_detailsRow.Height, height, duration) { EasingFunction = ease };
            open.Completed += (_, __) =>
            {
                if (generation == _detailsGeneration && !_closedCallbackRaised)
                    SettleDetailsOpen(height);
            };
            _detailsRow.BeginAnimation(HeightProperty, open);
            _detailsPanel.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_detailsPanel.Opacity, 1, duration) { EasingFunction = ease });
            _detailsShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(_detailsShift.Y, 0, duration) { EasingFunction = ease });
        }

        private void SettleDetailsOpen(double height)
        {
            _detailsRow.BeginAnimation(HeightProperty, null);
            _detailsPanel.BeginAnimation(OpacityProperty, null);
            _detailsShift.BeginAnimation(TranslateTransform.YProperty, null);
            _detailsRow.Height = height;
            _detailsPanel.Opacity = 1;
            _detailsShift.Y = 0;
        }

        private void ScheduleDetailsHide()
        {
            CancelDetailsRevealTimer();
            if (!_detailsRevealed || _detailsHideTimer != null)
                return;
            // Grace period avoids collapsing when crossing into the newly expanded area.
            _detailsHideTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(DetailsLeaveDelayMs)
            };
            _detailsHideTimer.Tick += (_, __) =>
            {
                CancelDetailsHideTimer();
                if (!_brandPointerOver)
                    HideDetails(immediate: false);
            };
            _detailsHideTimer.Start();
        }

        private void HideDetails(bool immediate)
        {
            CancelDetailsRevealTimer();
            CancelDetailsHideTimer();
            var generation = ++_detailsGeneration;
            if (immediate || !_motionEnabled() || !_detailsRevealed)
            {
                SettleDetailsClosed();
                return;
            }
            _detailsHiding = true;
            var duration = TimeSpan.FromMilliseconds(DetailsCloseMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var close = new DoubleAnimation(_detailsRow.Height, 0, duration) { EasingFunction = ease };
            close.Completed += (_, __) =>
            {
                if (generation == _detailsGeneration)
                    SettleDetailsClosed();
            };
            _detailsRow.BeginAnimation(HeightProperty, close);
            _detailsPanel.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_detailsPanel.Opacity, 0, duration) { EasingFunction = ease });
            _detailsShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(_detailsShift.Y, _growUp ? 6 : -6, duration) { EasingFunction = ease });
        }

        private void SettleDetailsClosed()
        {
            _detailsRow.BeginAnimation(HeightProperty, null);
            _detailsPanel.BeginAnimation(OpacityProperty, null);
            _detailsShift.BeginAnimation(TranslateTransform.YProperty, null);
            _detailsRow.Height = 0;
            _detailsRow.Visibility = Visibility.Collapsed;
            _detailsPanel.Opacity = 0;
            _detailsPanel.SetEntries(ToastActivityLog.Freeze(null));
            _detailsShift.Y = _growUp ? 6 : -6;
            _detailsRevealed = _detailsHiding = false;
        }

        private void CancelDetailsRevealTimer()
        {
            _detailsRevealTimer?.Stop();
            _detailsRevealTimer = null;
        }

        private void CancelDetailsHideTimer()
        {
            _detailsHideTimer?.Stop();
            _detailsHideTimer = null;
        }

        private void BeginBrandReveal()
        {
            _brandHideGeneration++;
            _brandHiding = false;
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            _brandCell.Opacity = 1;
            _brandRow.Visibility = Visibility.Visible;
            _brandRevealed = true;
            _brandText.OpacityMask = BuildBrandRevealMask(_brandSweep);
            _brandShine.OpacityMask = BuildShineMask(_shineSweep);
            StopBrandSweep();
            _brandSweep.X = _shineSweep.X = -0.75;
            var wipe = new DoubleAnimation(-0.75, 0.75, TimeSpan.FromMilliseconds(BrandRevealDurationMs))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            _brandSweep.BeginAnimation(TranslateTransform.XProperty, wipe);
            _shineSweep.BeginAnimation(TranslateTransform.XProperty, wipe);
        }

        private void ShowBrandSettled()
        {
            _brandHideGeneration++;
            _brandHiding = false;
            CancelBrandRevealTimer();
            StopBrandSweep();
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            _brandCell.Opacity = 1;
            _brandRow.Visibility = Visibility.Visible;
            _brandRevealed = true;
            _brandText.OpacityMask = new SolidColorBrush(Dim(BrandSettleOpacity));
            _brandShine.OpacityMask = Brushes.Transparent;
        }

        private void HideBrand(bool immediate)
        {
            CancelBrandRevealTimer();
            StopBrandSweep();
            if (immediate || !_motionEnabled() || !_brandRevealed)
            {
                ParkBrandRow();
                return;
            }

            _brandHiding = true;
            var generation = ++_brandHideGeneration;
            var fade = new DoubleAnimation(_brandCell.Opacity, 0, TimeSpan.FromMilliseconds(BrandHideDurationMs))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            fade.Completed += (_, __) =>
            {
                if (generation != _brandHideGeneration)
                    return;
                ParkBrandRow();
            };
            _brandCell.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>
        /// Branding on reserves the bottom row (hover-revealed wordmark) and
        /// branding off removes it. Wordmark visibility is driven by its opacity
        /// mask, so a visible row still draws no letters until a real hover.
        /// </summary>
        private void ParkBrandRow()
        {
            _brandHideGeneration++;
            _brandHiding = false;
            _brandRevealed = false;
            CancelBrandRevealTimer();
            StopBrandSweep();
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            _brandCell.Opacity = 1;
            // The row stays reserved (Hidden) while branding is on, so park the wipe
            // masks too — a mid-sweep transform or settled solid mask would
            // otherwise keep half-revealed letters on screen.
            _brandSweep.X = _shineSweep.X = -0.75;
            _brandText.OpacityMask = BuildBrandRevealMask(_brandSweep);
            _brandShine.OpacityMask = BuildShineMask(_shineSweep);
            _brandRow.Visibility = _showBranding ? Visibility.Hidden : Visibility.Collapsed;
        }

        private void CancelBrandRevealTimer()
        {
            if (_brandRevealTimer == null)
                return;
            _brandRevealTimer.Stop();
            _brandRevealTimer = null;
        }

        private void StopBrandSweep()
        {
            _brandSweep.BeginAnimation(TranslateTransform.XProperty, null);
            _shineSweep.BeginAnimation(TranslateTransform.XProperty, null);
        }

        /// <summary>
        /// Settled letters on the left, a hole at the crest so the lighter layer
        /// shows through, and fully transparent ahead of the wipe.
        /// </summary>
        private static LinearGradientBrush BuildBrandRevealMask(TranslateTransform sweep)
        {
            return new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                RelativeTransform = sweep,
                GradientStops =
                {
                    new GradientStop(Dim(BrandSettleOpacity), 0.00),
                    new GradientStop(Dim(BrandSettleOpacity), 0.36),
                    new GradientStop(Dim(0.0), 0.44),
                    new GradientStop(Dim(0.0), 0.52),
                    new GradientStop(Dim(0.0), 1.00),
                }
            };
        }

        private static TextBlock AddDockCounter(Grid dockGrid, int column, Brush dotBrush, RollingToastNumber number, out Grid cell)
        {
            var group = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 1, 5, 1)
            };
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = dotBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
            group.Children.Add(dot);
            group.Children.Add(number);
            // Same size as the number, both centred in the slot height, so they share a baseline.
            var label = new TextBlock
            {
                FontSize = 11.5,
                Foreground = McpToastTheme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            group.Children.Add(label);
            cell = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            cell.Children.Add(group);
            Grid.SetColumn(cell, column);
            dockGrid.Children.Add(cell);
            return label;
        }

        internal void UpdateCursorSpotlight(Point relativeToRoot)
        {
            var width = _root.ActualWidth > 0 ? _root.ActualWidth : CardWidth;
            var height = _root.ActualHeight > 0 ? _root.ActualHeight : 100;
            var nx = Clamp01(relativeToRoot.X / width);
            var ny = Clamp01(relativeToRoot.Y / height);
            var point = new Point(nx, ny);
            _cursorRimBrush.Center = point;
            _cursorRimBrush.GradientOrigin = point;
            _cursorCausticBrush.Center = point;
            _cursorCausticBrush.GradientOrigin = point;
        }

        private void SetSpotlightVisible(bool show)
        {
            if (_spotlightVisible == show || _closedCallbackRaised)
                return;
            _spotlightVisible = show;
            var target = show ? 1.0 : 0.0;
            var generation = ++_spotlightGeneration;
            if (!_motionEnabled())
            {
                SettleSpotlight(target);
                return;
            }
            var duration = TimeSpan.FromMilliseconds(SpotlightFadeMs);
            var ease = new QuadraticEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
            var fadeRim = new DoubleAnimation(target, duration) { EasingFunction = ease };
            fadeRim.Completed += (_, __) =>
            {
                if (generation == _spotlightGeneration && !_closedCallbackRaised)
                    SettleSpotlight(target);
            };
            _cursorRimOverlay.BeginAnimation(OpacityProperty, fadeRim);
            _cursorCausticLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(target, duration) { EasingFunction = ease });
        }

        private void SettleSpotlight(double opacity)
        {
            _cursorRimOverlay.BeginAnimation(OpacityProperty, null);
            _cursorCausticLayer.BeginAnimation(OpacityProperty, null);
            _cursorRimOverlay.Opacity = opacity;
            _cursorCausticLayer.Opacity = opacity;
        }

        private bool TryGetDockColumnBounds(int column, out double offset, out double width)
        {
            offset = 0;
            width = 0;
            if (column < 0 || column >= _dockGrid.ColumnDefinitions.Count)
                return false;
            var def = _dockGrid.ColumnDefinitions[column];
            if (def.ActualWidth <= 0)
                return false;
            offset = def.Offset;
            width = def.ActualWidth;
            return true;
        }

        private void OnDockLayoutSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_closedCallbackRaised || !TryGetDockColumnBounds(_activeDockColumn, out var targetX, out var targetWidth))
                return;
            if (_dockSliderAnimating)
            {
                if (Math.Abs(targetX - _dockTargetX) < 0.25 && Math.Abs(targetWidth - _dockTargetWidth) < 0.25)
                    return;
                var remainingMs = Math.Max(60.0, (_dockSlideEndUtc - DateTime.UtcNow).TotalMilliseconds);
                AnimateDockSlider(targetX, targetWidth, remainingMs);
                return;
            }
            SettleDockSlider(targetX, targetWidth);
        }

        private void MoveDockSlider(int column, bool animate)
        {
            _activeDockColumn = column;
            if (!TryGetDockColumnBounds(column, out var targetX, out var targetWidth))
                return;
            if (!animate || _dockSlider.Width <= 0
                || (Math.Abs(_dockSliderShift.X - targetX) < 0.25 && Math.Abs(_dockSlider.Width - targetWidth) < 0.25))
            {
                _dockSlideGeneration++;
                SettleDockSlider(targetX, targetWidth);
                return;
            }
            _dockSlideEndUtc = DateTime.UtcNow.AddMilliseconds(DockSlideMs);
            AnimateDockSlider(targetX, targetWidth, DockSlideMs);
        }

        private void AnimateDockSlider(double targetX, double targetWidth, double durationMs)
        {
            _dockTargetX = targetX;
            _dockTargetWidth = targetWidth;
            _dockSliderAnimating = true;
            var generation = ++_dockSlideGeneration;
            var duration = TimeSpan.FromMilliseconds(durationMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var slide = new DoubleAnimation(targetX, duration) { EasingFunction = ease };
            var resize = new DoubleAnimation(targetWidth, duration) { EasingFunction = ease };
            slide.Completed += (_, __) =>
            {
                if (generation != _dockSlideGeneration || _closedCallbackRaised)
                    return;
                if (TryGetDockColumnBounds(_activeDockColumn, out var finalX, out var finalWidth))
                    SettleDockSlider(finalX, finalWidth);
                else
                    SettleDockSlider(targetX, targetWidth);
            };
            _dockSliderShift.BeginAnimation(TranslateTransform.XProperty, slide);
            _dockSlider.BeginAnimation(WidthProperty, resize);
        }

        private void SettleDockSlider(double offset, double width)
        {
            _dockSliderAnimating = false;
            _dockTargetX = offset;
            _dockTargetWidth = width;
            _dockSliderShift.BeginAnimation(TranslateTransform.XProperty, null);
            _dockSlider.BeginAnimation(WidthProperty, null);
            _dockSliderShift.X = offset;
            _dockSlider.Width = width;
        }

        private void PlayEventFeedback(bool isFailure)
        {
            // Calm optical feedback only: subtle orb ripple + icon pop + white diagonal glass sheen. Never shakes the card.
            var orbGen = ++_orbEffectGeneration;
            _orbPulseRing.BorderBrush = isFailure ? McpToastTheme.RippleError : McpToastTheme.RippleNeutral;
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseRing.BeginAnimation(OpacityProperty, null);
            _orbPulseScale.ScaleX = _orbPulseScale.ScaleY = 0.92;
            _orbPulseRing.Opacity = 0.72;

            var rippleDuration = TimeSpan.FromMilliseconds(OrbRippleMs);
            var rippleEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var expand = new DoubleAnimation(0.92, 1.56, rippleDuration) { EasingFunction = rippleEase };
            var fadeRing = new DoubleAnimation(0.72, 0, rippleDuration) { EasingFunction = rippleEase };
            fadeRing.Completed += (_, __) =>
            {
                if (orbGen == _orbEffectGeneration && !_closedCallbackRaised)
                    SettleOrbFeedback();
            };
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, expand);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, expand);
            _orbPulseRing.BeginAnimation(OpacityProperty, fadeRing);

            var pop = new DoubleAnimation(0.84, 1.0, TimeSpan.FromMilliseconds(OrbPopMs))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 }
            };
            pop.Completed += (_, __) =>
            {
                if (orbGen == _orbEffectGeneration && !_closedCallbackRaised)
                {
                    _orbScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    _orbScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    _orbScale.ScaleX = _orbScale.ScaleY = 1;
                }
            };
            _orbScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            _orbScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

            var sheenGen = ++_eventSheenGeneration;
            _eventSheenSweep.BeginAnimation(TranslateTransform.XProperty, null);
            _eventSheenLayer.BeginAnimation(OpacityProperty, null);
            _eventSheenSweep.X = -1.2;
            _eventSheenLayer.Opacity = 1;
            var sheenDuration = TimeSpan.FromMilliseconds(EventSheenMs);
            var sweep = new DoubleAnimation(-1.2, 1.2, sheenDuration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            sweep.Completed += (_, __) =>
            {
                if (sheenGen == _eventSheenGeneration && !_closedCallbackRaised)
                    SettleEventSheen();
            };
            _eventSheenSweep.BeginAnimation(TranslateTransform.XProperty, sweep);
        }

        private void SettleOrbFeedback()
        {
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseRing.BeginAnimation(OpacityProperty, null);
            _orbScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseScale.ScaleX = _orbPulseScale.ScaleY = 1;
            _orbPulseRing.Opacity = 0;
            _orbScale.ScaleX = _orbScale.ScaleY = 1;
        }

        private void SettleEventSheen()
        {
            _eventSheenSweep.BeginAnimation(TranslateTransform.XProperty, null);
            _eventSheenLayer.BeginAnimation(OpacityProperty, null);
            _eventSheenSweep.X = -1.2;
            _eventSheenLayer.Opacity = 0;
        }

        private static double Clamp01(double value) => value < 0 ? 0 : (value > 1 ? 1 : value);

        /// <summary>Narrow alpha band peaking on the brand front's crest so the glint
        /// and the wipe arrive together.</summary>
        private static LinearGradientBrush BuildShineMask(TranslateTransform sweep)
        {
            return new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                RelativeTransform = sweep,
                GradientStops =
                {
                    new GradientStop(Dim(0.0), 0.00),
                    new GradientStop(Dim(0.0), 0.36),
                    new GradientStop(Dim(1.0), 0.44),
                    new GradientStop(Dim(0.0), 0.52),
                    new GradientStop(Dim(0.0), 1.00),
                }
            };
        }

        private static Color Dim(double alpha)
        {
            return Color.FromArgb((byte)Math.Round(alpha * 255), 0, 0, 0);
        }

        public void BeginClose()
        {
            if (_closedCallbackRaised)
                return;
            if (_isClosing)
                return;
            if (!_motionEnabled())
            {
                CloseImmediate();
                return;
            }
            _isClosing = true;
            CancelDetailsRevealTimer();
            CancelDetailsHideTimer();
            var duration = TimeSpan.FromMilliseconds(220);
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            CancelHeaderDrag();
            _slideTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(_slideTransform.X, _alignRight ? 24 : -24, duration) { EasingFunction = ease });
            var fade = new DoubleAnimation(Opacity, 0, duration) { EasingFunction = ease };
            fade.Completed += (_, __) =>
            {
                try { Close(); }
                finally { NotifyClosed(); }
            };
            BeginAnimation(OpacityProperty, fade);
        }

        private void BindCard()
        {
            Bind(_toolText, TextBlock.TextProperty, nameof(ToastCardViewModel.Title));
            Bind(_toolText, ToolTipProperty, nameof(ToastCardViewModel.ToolTip));
            Bind(_bodyText, TextBlock.TextProperty, nameof(ToastCardViewModel.Body));
            Bind(_bodyText, ToolTipProperty, nameof(ToastCardViewModel.Body));
            Bind(_iconText, TextBlock.TextProperty, nameof(ToastCardViewModel.Icon));
            Bind(_thumbnailHost, ToolTipProperty, nameof(ToastCardViewModel.OpenImageLabel));
            Bind(_successLabel, TextBlock.TextProperty, nameof(ToastCardViewModel.SuccessLabel));
            Bind(_failedLabel, TextBlock.TextProperty, nameof(ToastCardViewModel.FailedLabel));
            Bind(_captureLabel, TextBlock.TextProperty, nameof(ToastCardViewModel.CaptureLabel));
            Bind(_counterRow, System.Windows.Automation.AutomationProperties.NameProperty, nameof(ToastCardViewModel.CounterAutomationText));
            _counterRow.SetBinding(VisibilityProperty, new Binding(nameof(ToastCardViewModel.ShowCounters)) { Source = _card, Converter = new BooleanToVisibilityConverter() });
            _bodyText.SetBinding(VisibilityProperty, new Binding(nameof(ToastCardViewModel.IsStatus)) { Source = _card, Converter = new BooleanToVisibilityConverter() });
        }
        private void Bind(FrameworkElement element, DependencyProperty property, string name) =>
            element.SetBinding(property, new Binding(name) { Source = _card, Mode = BindingMode.OneWay });

        // Custom animated controls consume the same projection; their clocks and reader position belong to the View.
        private void RenderCard(bool preserveSnapshot = false)
        {
            _root.Background = McpToastTheme.BuildAccentBrush(new McpToastViewModel { Success = !_card.HasFailure });
            _iconText.Foreground = _card.HasFailure ? McpToastTheme.Error : McpToastTheme.Success;
            var animate = !preserveSnapshot && IsVisible && _motionEnabled();
            var isLiveUpdate = _hasRenderedSnapshot && !preserveSnapshot;
            var failedIncreased = isLiveUpdate && _card.Failed > _lastFailed;
            var imagesIncreased = isLiveUpdate && _card.Images > _lastImages;
            var succeededIncreased = isLiveUpdate && _card.Succeeded > _lastSucceeded;

            if (_card.IsStatus)
            {
                HideDetails(immediate: true);
                ApplyThumbnail(null, animate);
            }
            else
            {
                var targetColumn = _activeDockColumn;
                if (!_hasRenderedSnapshot)
                    targetColumn = _card.Failed > 0 ? 1 : (_card.Images > 0 && _card.Succeeded == 0 ? 2 : 0);
                else if (failedIncreased)
                    targetColumn = 1;
                else if (imagesIncreased)
                    targetColumn = 2;
                else if (succeededIncreased)
                    targetColumn = 0;

                MoveDockSlider(targetColumn, animate);
                _successCount.SetValue(_card.Succeeded, McpToastTheme.Text, animate);
                _failedCount.SetValue(_card.Failed, _card.Failed > 0 ? McpToastTheme.Error : McpToastTheme.TextSecondary, animate);
                _captureCount.SetValue(_card.Images, McpToastTheme.Text, animate);
                if (_detailsRevealed && !_isClosing)
                {
                    var previousRows = Math.Min(ToastActivityPanel.VisibleEntryCount, _detailsPanel.Entries.Count);
                    _detailsPanel.UpdateEntries(_card.RecentEntries);
                    var currentRows = Math.Min(ToastActivityPanel.VisibleEntryCount, _detailsPanel.Entries.Count);
                    if (previousRows != currentRows && !_detailsHiding) BeginDetailsReveal();
                }
                if (_brandPointerOver && _brandPointerMoved) ScheduleDetailsReveal();
                ApplyThumbnail(_card.ThumbnailPath, animate);
            }

            var anyCounterIncreased = failedIncreased || imagesIncreased || succeededIncreased;
            if (isLiveUpdate && animate && anyCounterIncreased)
                PlayEventFeedback(failedIncreased);

            _hasRenderedSnapshot = true;
            _lastSucceeded = _card.Succeeded;
            _lastFailed = _card.Failed;
            _lastImages = _card.Images;
            _titleText.TextWrapping = TextWrapping.NoWrap;
            _titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        }

        /// <summary>
        /// Shows a small preview of the held capture between the counter row and the
        /// footer. Only runs when the path changed — a counter-only update keeps the
        /// already-decoded bitmap instead of reloading the file on every result.
        /// The frame opens and closes with the card following it, and a new capture
        /// replaces the old one with a cross-fade.
        /// </summary>
        private void ApplyThumbnail(string path, bool animate)
        {
            if (string.Equals(path, _thumbnailPath, StringComparison.Ordinal))
                return;
            _thumbnailPath = path;

            var bitmap = LoadThumbnail(path);
            if (bitmap == null)
                HideThumbnail(animate);
            else if (_thumbnailShown)
                SwapThumbnail(bitmap, animate);
            else
                RevealThumbnail(bitmap, animate);
        }

        private static BitmapSource LoadThumbnail(string path)
        {
            if (string.IsNullOrEmpty(path) || !ToastContentBuilder.IsSafeImagePath(path))
                return null;

            var bytes = ToastThumbnailLoader.TryLoadBytes(path, 8 * 1024 * 1024);
            if (bytes == null)
                return null;

            try
            {
                using (var stream = new MemoryStream(bytes))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 300;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch
            {
                return null;
            }
        }

        private static Image CreateThumbnailImage()
        {
            var image = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }

        /// <summary>No capture → capture: the frame grows from nothing while it fades in.</summary>
        private void RevealThumbnail(BitmapSource bitmap, bool animate)
        {
            PrepareExpansion?.Invoke(ThumbnailRowHeight);
            var generation = ++_thumbnailStateGeneration;
            _thumbnailShown = true;
            _thumbnailSwapGeneration++;
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.Source = null;
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.Opacity = 1;
            _thumbnailImage.Source = bitmap;

            if (_thumbnailRow.Visibility != Visibility.Visible)
            {
                _thumbnailRow.Height = 0;
                _thumbnailHost.Opacity = 0;
                _thumbnailRow.Visibility = Visibility.Visible;
            }

            if (!animate)
            {
                SettleThumbnailOpen();
                return;
            }

            var open = new DoubleAnimation(ThumbnailRowHeight, TimeSpan.FromMilliseconds(ThumbnailOpenMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            open.Completed += (_, __) =>
            {
                if (generation == _thumbnailStateGeneration)
                    SettleThumbnailOpen();
            };
            _thumbnailRow.BeginAnimation(HeightProperty, open);
            _thumbnailHost.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, TimeSpan.FromMilliseconds(ThumbnailOpenMs - 40))
                {
                    BeginTime = TimeSpan.FromMilliseconds(50),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
        }

        private void SettleThumbnailOpen()
        {
            _thumbnailRow.BeginAnimation(HeightProperty, null);
            _thumbnailHost.BeginAnimation(OpacityProperty, null);
            _thumbnailRow.Height = ThumbnailRowHeight;
            _thumbnailHost.Opacity = 1;
        }

        /// <summary>Capture → capture: the new one fades in over the old one, which fades out.</summary>
        private void SwapThumbnail(BitmapSource bitmap, bool animate)
        {
            var generation = ++_thumbnailSwapGeneration;
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.Source = _thumbnailImage.Source;
            _thumbnailBack.Opacity = 1;
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.Source = bitmap;

            if (!animate)
            {
                SettleThumbnailSwap();
                return;
            }

            _thumbnailImage.Opacity = 0;
            var duration = TimeSpan.FromMilliseconds(ThumbnailFadeMs);
            var incoming = new DoubleAnimation(0, 1, duration)
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            incoming.Completed += (_, __) =>
            {
                if (generation == _thumbnailSwapGeneration)
                    SettleThumbnailSwap();
            };
            _thumbnailImage.BeginAnimation(OpacityProperty, incoming);
            _thumbnailBack.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, duration)
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                });
        }

        private void SettleThumbnailSwap()
        {
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.Opacity = 1;
            _thumbnailBack.Opacity = 1;
            _thumbnailBack.Source = null;
        }

        /// <summary>Capture → none: the frame fades out, then the card closes up around the gap.</summary>
        private void HideThumbnail(bool animate)
        {
            if (!_thumbnailShown)
                return;
            _thumbnailShown = false;
            var generation = ++_thumbnailStateGeneration;

            if (!animate)
            {
                CollapseThumbnail();
                return;
            }

            _thumbnailHost.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(ThumbnailCloseMs - 90))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                });
            var close = new DoubleAnimation(0, TimeSpan.FromMilliseconds(ThumbnailCloseMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(70),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            close.Completed += (_, __) =>
            {
                if (generation == _thumbnailStateGeneration)
                    CollapseThumbnail();
            };
            _thumbnailRow.BeginAnimation(HeightProperty, close);
        }

        private void CollapseThumbnail()
        {
            _thumbnailSwapGeneration++;
            _thumbnailRow.BeginAnimation(HeightProperty, null);
            _thumbnailHost.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailRow.Height = 0;
            _thumbnailRow.Visibility = Visibility.Collapsed;
            _thumbnailHost.Opacity = 1;
            _thumbnailImage.Opacity = 1;
            _thumbnailBack.Opacity = 1;
            _thumbnailImage.Source = null;
            _thumbnailBack.Source = null;
        }

        /// <summary>Click on the thumbnail opens the capture in the default viewer,
        /// then dismisses the card — the same click-through the per-toast card had.</summary>
        private void OpenThumbnail()
        {
            var path = _thumbnailPath;
            if (_isClosing || !ToastContentBuilder.IsSafeImagePath(path))
                return;

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
                // Best-effort — the card still dismisses.
            }
            _card.DismissCommand.Execute(null);
        }

        /// <summary>
        /// Captures the pointer location immediately before <see cref="Window.Show"/>.
        /// WPF may raise MouseEnter for a stationary cursor when the HWND appears; that
        /// synthetic event must not pause the aggregator's idle deadline.
        /// </summary>
        public void CapturePointerBaseline()
        {
            var point = _cursorPosition();
            if (IsCursorPointValid(point))
            {
                _hasPointerPosition = true;
                _lastPointerX = (int)point.X;
                _lastPointerY = (int)point.Y;
            }
        }

        private void NotifyClosed()
        {
            if (_closedCallbackRaised)
                return;
            _closedCallbackRaised = true;
            var activityClosed = _activityClosed;
            DetachHandlers();
            activityClosed?.Invoke(this, CardId);
        }

        private void DetachHandlers()
        {
            if (_handlersDetached)
                return;
            _handlersDetached = true;
            CancelHeaderDrag();
            _dragHeader.PreviewMouseLeftButtonDown -= OnHeaderMouseDown;
            PreviewMouseMove -= OnDragMouseMove;
            PreviewMouseLeftButtonUp -= OnDragMouseUp;
            LostMouseCapture -= OnDragCaptureLost;
            PrepareExpansion = null;
            ConstrainDrag = null;
            DragCompleted = null;
            BeginAnimation(TopProperty, null);
            BeginAnimation(LeftProperty, null);
            IsPositionAnimating = false;
            ++_positionGeneration;

            if (_closeHost != null)
            {
                _closeHost.MouseLeftButtonUp -= _closeHostMouseUpHandler;
                _closeHost.MouseEnter -= _closeHostMouseEnterHandler;
                _closeHost.MouseLeave -= _closeHostMouseLeaveHandler;
            }
            _dockGrid.SizeChanged -= OnDockLayoutSizeChanged;
            foreach (var cell in _dockCells)
                if (cell != null) cell.SizeChanged -= OnDockLayoutSizeChanged;
            _dockSlideGeneration++;
            _dockSliderAnimating = false;
            _dockSliderShift.BeginAnimation(TranslateTransform.XProperty, null);
            _dockSlider.BeginAnimation(WidthProperty, null);
            _orbEffectGeneration++;
            SettleOrbFeedback();
            _eventSheenGeneration++;
            SettleEventSheen();
            _spotlightGeneration++;
            SettleSpotlight(0);
            _detailsRow.MouseLeftButtonUp -= _detailsUpHandler;
            if (_snoozeUpHandler != null) _snoozeButton.MouseLeftButtonUp -= _snoozeUpHandler;
            HideDetails(immediate: true);
            _detailsPanel.SetEntries(Array.AsReadOnly(new ToastActivityEntry[0]));
            foreach (var element in new FrameworkElement[] { _titleText, _toolText, _bodyText, _iconText, _successLabel, _failedLabel, _captureLabel, _counterRow, _thumbnailHost })
                BindingOperations.ClearAllBindings(element);
            DataContext = null;
            _card.Dispose();
            _thumbnailHost.MouseLeftButtonUp -= _thumbnailUpHandler;
            _thumbnailStateGeneration++;
            _thumbnailSwapGeneration++;
            _thumbnailRow.BeginAnimation(HeightProperty, null);
            _thumbnailHost.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.Source = null;
            _thumbnailBack.Source = null;

            MouseEnter -= _mouseEnterHandler;
            MouseMove -= _mouseMoveHandler;
            MouseLeave -= _mouseLeaveHandler;
            CancelBrandRevealTimer();
            CancelPidRevealTimer();
            _pidBrush.BeginAnimation(Brush.OpacityProperty, null);
            _brandHideGeneration++;
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            MouseLeftButtonUp -= _mouseUpHandler;
            SourceInitialized -= _sourceInitializedHandler;
            Closed -= _closedHandler;

            // Stop any pending visual clocks before releasing callbacks. This prevents a
            // late animation completion from retaining a closed window or re-entering the
            // manager after a force-close.
            BeginAnimation(OpacityProperty, null);
            _slideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _brandSweep.BeginAnimation(TranslateTransform.XProperty, null);
            _shineSweep.BeginAnimation(TranslateTransform.XProperty, null);
            _successCount.StopAnimation();
            _failedCount.StopAnimation();
            _captureCount.StopAnimation();
            _activityClosed = null;
            _activityPointerEntered = null;
            _activityPointerLeft = null;
        }

        private bool PointerPositionChanged()
        {
            var point = _cursorPosition();
            if (!IsCursorPointValid(point))
                return true;
            var x = (int)point.X;
            var y = (int)point.Y;
            if (_hasPointerPosition && x == _lastPointerX && y == _lastPointerY)
                return false;
            _hasPointerPosition = true;
            _lastPointerX = x;
            _lastPointerY = y;
            return true;
        }

        private static Point ReadCursorPosition()
        {
            return GetCursorPos(out var point)
                ? new Point(point.X, point.Y)
                : new Point(double.NaN, double.NaN);
        }

        private static bool IsCursorPointValid(Point point) =>
            !double.IsNaN(point.X) && !double.IsInfinity(point.X)
            && !double.IsNaN(point.Y) && !double.IsInfinity(point.Y);

        private void MakeNoActivate()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero)
                    return;
                var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64()
                              | WsExNoActivate | WsExToolWindow;
                SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(exStyle));
            }
            catch
            {
                // Best-effort — toast still works without the style.
            }
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }
    }
}
