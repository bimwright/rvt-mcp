using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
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
using System.Windows.Shapes;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Views.Toast
{
    internal sealed class McpToastWindow : Window
    {
        private const double CardWidth = 324;
        // 12 DIP transparent margin around the card keeps the lightweight 0-shader elevation layers
        // inside the layered HWND with zero edge clipping while cutting layered surface pixels by ~30%.
        private const double CardShadowMargin = 12;
        // Full-width counter dock inside the Dynamic Island body: card minus rim (3), inner bevel (2) and horizontal padding (22).
        private const double CounterRowWidth = CardWidth - 27;
        // Resting 1-row Dynamic Island expands identity (16) + 4-column counter dock (41) smoothly on hover.
        private const double IdentityRowHeight = 16;
        private const double DockExpandRowHeight = 41;
        // The capture sits in a fixed-height transparent slot with each image framed tightly by its own
        // hairline border, so 16:9 captures fill the card cleanly while 4:3/portrait captures show zero side bars
        // and the card never changes size between captures of different shapes.
        private const double ThumbnailFrameHeight = 156;
        private const double ThumbnailGap = 6;
        private const double ThumbnailRowHeight = ThumbnailGap + ThumbnailFrameHeight;
        private const int ThumbnailOpenMs = 190;
        private const int ThumbnailCloseMs = 150;
        private const int ThumbnailFadeMs = 180;
        private const int DockSlideMs = 200;
        internal static readonly TimeSpan DefaultEventFeedbackIdleGap = TimeSpan.FromMilliseconds(220);
        internal static TimeSpan? EventFeedbackIdleGapForTests { get; set; }
        internal static Func<bool> RemoteSessionDetectorForTests { get; set; }
        internal static Func<string, BitmapSource> ThumbnailLoaderForTests { get; set; }
        internal static Action<string> ThumbnailOpenHandlerForTests { get; set; }

        /// <summary>True when Revit runs inside a Remote Desktop / Citrix / Terminal Services session.</summary>
        internal static bool IsRemoteSession()
        {
            var overrideDetector = RemoteSessionDetectorForTests;
            if (overrideDetector != null)
                return overrideDetector();
            try { return GetSystemMetrics(SmRemoteSession) != 0; }
            catch { return false; }
        }

        /// <summary>Respects Windows reduced motion and automatically switches to crisp instant updates over Remote Desktop.</summary>
        internal static bool DefaultMotionEnabled() =>
            SystemParameters.ClientAreaAnimation && !IsRemoteSession();
        private const int OrbRippleMs = 240;
        private const int OrbPopMs = 160;
        private const int GlassSwapMs = 140;
        private const int HostIntroHoldMs = 850;
        private const int HostIntroRollMs = 220;
        private const double HostIntroSlideDip = 16.0;
        internal static TimeSpan? HostIntroHoldForTests { get; set; }
        private const int GlassDrawMs = 180;
        private const double GlassDrawDashLength = 24.0;
        private const double BrandSettleOpacity = 0.8;
        // Unified hover intent delay (140ms) opens brand + PID + details smoothly inside 1 locked HWND resize.
        private const int BrandRevealDelayMs = 140;
        private const int BrandRevealDurationMs = 200;
        private const int BrandHideDurationMs = 150;
        private const int DetailsRevealDelayMs = 140;
        private const int DetailsLeaveDelayMs = 120;
        private const int DetailsOpenMs = 200;
        private const int DetailsCloseMs = 170;
        // Height the expansion adds: identity + dock + recent-results panel (+ pause row when shown).
        private const double DetailsExpansionHeight = 157;
        private const double SnoozeRowHeight = 24;
        private const int GwlExStyle = -20;
        private const int SmRemoteSession = 0x1000;
        private const long WsExNoActivate = 0x08000000L;
        private const long WsExToolWindow = 0x00000080L;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        private static readonly Geometry SuccessIconGeometry = ParseFrozenGeometry("M 2.4,7.3 L 5.8,10.6 L 11.8,3.6");
        private static readonly Geometry FailureIconGeometry = ParseFrozenGeometry("M 3.2,3.2 L 10.8,10.8 M 10.8,3.2 L 3.2,10.8");
        private static readonly string CachedPidSuffix = InitPidSuffix();
        private static readonly CubicEase EaseOutCubic = FreezeEase(new CubicEase { EasingMode = EasingMode.EaseOut });
        private static readonly CubicEase EaseInOutCubic = FreezeEase(new CubicEase { EasingMode = EasingMode.EaseInOut });
        private static readonly QuadraticEase EaseOutQuad = FreezeEase(new QuadraticEase { EasingMode = EasingMode.EaseOut });
        private static readonly QuadraticEase EaseInQuad = FreezeEase(new QuadraticEase { EasingMode = EasingMode.EaseIn });
        private static readonly SineEase EaseInOutSine = FreezeEase(new SineEase { EasingMode = EasingMode.EaseInOut });
        private static readonly BackEase EaseOutBack = FreezeEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 });

        private ToastPalette _palette;
        private bool _isDark;
        private readonly Border _shadowOuter;
        private readonly Border _shadowInner;
        private readonly TextBlock _iconText;
        private readonly System.Windows.Shapes.Path _iconPath;
        private int _iconDrawGeneration;
        private readonly Border _orbBorder;
        private readonly ScaleTransform _orbScale = new ScaleTransform(1, 1);
        private readonly Border _orbPulseRing;
        private readonly ScaleTransform _orbPulseScale = new ScaleTransform(1, 1);
        private int _orbEffectGeneration;
        private bool _orbFeedbackRunning;
        private ToastEventKind _orbFeedbackKind;
        private long _orbFeedbackLastRequest;
        private readonly Border _identityRow;
        private readonly TextBlock _titleText;
        // Title = identity ("rvt-mcp 2027 · Claude") + PID. The PID is always laid out, so revealing it never moves
        // the card; its brush fades in on a deliberate hover.
        private readonly Run _titleIdentityRun = new Run();
        private readonly Run _titlePidRun;
        private readonly SolidColorBrush _pidBrush;
        private DispatcherTimer _pidRevealTimer;
        private bool _pidShown;
        private readonly DockPanel _detailsBody;
        private readonly Grid _detailsFooterRow;
        private readonly Border _snoozeButton;
        private readonly TextBlock _snoozeTextBlock;
        private readonly Border _settingsButton;
        private readonly TextBlock _settingsGlyph;
        // Pause toggles in place: the card stays open and the button offers Resume, so a mis-click is undone at once.
        private readonly Func<bool> _isPaused;
        private readonly Func<bool, bool> _setPaused;
        private Action _openSettings;
        private readonly Run _pauseIcon = new Run();
        private readonly Run _pauseText = new Run();
        private bool _pauseShown;
        private MouseButtonEventHandler _snoozeUpHandler;
        private MouseEventHandler _snoozeEnterHandler;
        private MouseEventHandler _snoozeLeaveHandler;
        private MouseButtonEventHandler _settingsUpHandler;
        private MouseEventHandler _settingsEnterHandler;
        private MouseEventHandler _settingsLeaveHandler;
        private readonly Grid _toolSlot;
        private readonly TextBlock _introIdentityText;
        private readonly TranslateTransform _introIdentityTransform = new TranslateTransform(0, 0);
        private DispatcherTimer _hostIntroTimer;
        private bool _hostIntroActive;
        private bool _hostIntroRolling;
        private int _hostIntroGeneration;
        private readonly TextBlock _toolText;
        private readonly TranslateTransform _toolSwapTransform = new TranslateTransform(0, 0);
        private int _glassSwapGeneration;
        private bool _glassSwapRunning;
        private long _glassSwapLastRequest;
        private string _lastRenderedTitle;
        private readonly Border _miniPill;
        private readonly Border _miniSuccessDot;
        private readonly TextBlock _miniSuccessText;
        private readonly StackPanel _miniFailGroup;
        private readonly Border _miniFailDot;
        private readonly TextBlock _miniFailText;
        private readonly StackPanel _miniCaptureGroup;
        private readonly Border _miniCaptureDot;
        private readonly TextBlock _miniCaptureText;
        private readonly StackPanel _miniReportGroup;
        private readonly Border _miniReportDot;
        private readonly TextBlock _miniReportText;
        private readonly Border _miniStatusPill;
        private readonly TextBlock _bodyText;
        private readonly Border _dockExpandRow;
        private readonly Viewbox _counterRow;
        private readonly Border _counterDock;
        private readonly Grid _dockGrid;
        // Dock columns: success, failed, capture, report. Each counter is also a filter for the activity list.
        private const int DockColumnCount = 4;
        private const int ReportDockColumn = 3;
        private const double DockFilterDimOpacity = 0.45;
        private readonly Grid[] _dockCells = new Grid[DockColumnCount];
        private readonly Border[] _dockDots = new Border[DockColumnCount];
        private readonly MouseButtonEventHandler[] _dockCellUpHandlers = new MouseButtonEventHandler[DockColumnCount];
        private readonly MouseButtonEventHandler _dockUpHandler;
        private readonly Action<string> _reportOpenedHandler;
        // The lens marks the active filter, or else the column of the latest result.
        private int _eventDockColumn;
        private int _filterColumn = -1;
        private int _filteredCacheColumn = -1;
        private IReadOnlyList<ToastActivityEntry> _filteredSource;
        private int _filteredSourceCount;
        private readonly List<ToastActivityEntry> _filteredBuffer = new List<ToastActivityEntry>();
        private IReadOnlyList<ToastActivityEntry> _filteredReadOnly;
        private readonly Border _dockSlider;
        private readonly TranslateTransform _dockSliderShift = new TranslateTransform();
        private readonly ScaleTransform _dockSliderScale = new ScaleTransform(1, 1);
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
        private int _lastReports;
        private bool _lastLatestSuccess = true;
        private readonly RollingToastNumber _successCount = new RollingToastNumber();
        private readonly RollingToastNumber _failedCount = new RollingToastNumber();
        private readonly RollingToastNumber _captureCount = new RollingToastNumber();
        private readonly RollingToastNumber _reportCount = new RollingToastNumber();
        private readonly TextBlock _successLabel;
        private readonly TextBlock _failedLabel;
        private readonly TextBlock _captureLabel;
        private readonly TextBlock _reportLabel;
        private readonly TextBlock _brandText;
        private readonly Run _brandBimRun;
        private readonly Run _brandWrightRun;
        private readonly Grid _brandRow;
        private readonly Grid _brandCell;
        private readonly ToastCardViewModel _card;
        private readonly Border _detailsRow;
        private readonly ToastActivityPanel _detailsPanel;
        private readonly TranslateTransform _detailsShift = new TranslateTransform(0, -4);
        private DispatcherTimer _detailsRevealTimer;
        private DispatcherTimer _detailsHideTimer;
        private bool _islandExpanded;
        private bool _detailsRevealed;
        private bool _detailsHiding;
        private double _lastDetailsTargetHeight;
        private int _detailsGeneration;
        private MouseButtonEventHandler _detailsUpHandler;
        private readonly Border _thumbnailRow;
        private readonly Border _thumbnailHost;
        private readonly Border _thumbnailImageFrame;
        private readonly Border _thumbnailBackFrame;
        private readonly Image _thumbnailImage;
        private readonly Image _thumbnailBack;
        private string _requestedThumbnailPath;
        private string _displayedThumbnailPath;
        private bool _thumbnailShown;
        private bool _thumbnailSwapping;
        private bool _thumbnailDeferredDuringDrag;
        private int _thumbnailLoadGeneration;
        private int _thumbnailStateGeneration;
        private int _thumbnailSwapGeneration;
        private readonly Grid _windowHost;
        private readonly Grid _cardStack;
        private readonly Border _glassBody;
        private readonly Func<Point> _cursorPosition;
        private readonly bool _usesNativeCursor;
        private readonly Func<bool> _motionEnabled;
        private bool _detailsHeightAnimating;
        private bool _thumbnailHeightAnimating;
        private bool _windowHeightLocked;
        private readonly Border _root;
        private readonly TranslateTransform _slideTransform;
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
        private bool _showBranding;
        private int _glassOpacityPercent;
        private DockPanel _dragHeader;
        private bool _dragEnabled = true;
        private bool _alignRight;
        private bool _growUp;
        private bool _dragPending;
        private bool _dragStarted;
        private bool _dragUseDevicePixels;
        private Point _dragPointerStart;
        private Point _dragWindowStart;
        private Point _dragWindowStartPx;
        private int _lastDragDeviceX = int.MinValue;
        private int _lastDragDeviceY = int.MinValue;
        private int _positionGeneration;
        internal double CompactHeight { get; private set; }
        internal bool IsDragging => _dragPending;
        internal bool HasExpandedRows => _islandExpanded || _detailsRevealed || _thumbnailShown;
        internal string DisplayedThumbnailPath => _displayedThumbnailPath;
        internal bool IsThumbnailClickable => _thumbnailShown && !_thumbnailSwapping && !_isClosing && !_closedCallbackRaised
            && !string.IsNullOrEmpty(_displayedThumbnailPath);
        internal bool IsPositionAnimating { get; private set; }
        internal Action<double> PrepareExpansion { get; set; }
        internal Action DragStarted { get; set; }
        internal Func<Point, Point> ConstrainDrag { get; set; }
        internal Func<Point, Point, Point> ConstrainDragPixels { get; set; }
        internal Action<Point> DragCompleted { get; set; }
        internal Action DragEnded { get; set; }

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
            Action<string> onOpenReport,
            Action<long> onPointerEntered,
            Action<long> onPointerLeft,
            Func<Point> cursorPosition = null,
            Func<bool> motionEnabled = null,
            string instanceIdentity = null,
            Func<bool> isPaused = null,
            Func<bool, bool> setPaused = null,
            Action onOpenSettings = null,
            bool isDark = false,
            int glassOpacity = PreferenceValues.DefaultToastOpacityPercent,
            bool showBranding = true)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            _isDark = isDark;
            _palette = ToastPalette.For(isDark);
            _glassOpacityPercent = PreferenceValues.ToastOpacityPercent(glassOpacity);
            _showBranding = showBranding;

            var identityTitle = string.IsNullOrWhiteSpace(instanceIdentity) ? BrandAssets.ProductName : instanceIdentity;
            // This window runs inside Revit; never take its PID from a gateway or report payload.
            _titlePidRun = new Run(CachedPidSuffix);
            _pidBrush = new SolidColorBrush(_palette.TextSecondary.Color) { Opacity = 0 };
            _titlePidRun.Foreground = _pidBrush;
            _isPaused = isPaused;
            _setPaused = setPaused;
            _openSettings = onOpenSettings;
            _card = new ToastCardViewModel(snapshot, identityTitle, onDismiss, onOpenReport);
            DataContext = _card;
            _activityClosed = onClosed;
            _activityPointerEntered = onPointerEntered;
            _activityPointerLeft = onPointerLeft;
            _cursorPosition = cursorPosition ?? ReadCursorPosition;
            _usesNativeCursor = cursorPosition == null;
            _motionEnabled = motionEnabled ?? DefaultMotionEnabled;

            FontFamily = McpToastTheme.UiFont;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            // Keep the transparent margin non-hit-testable so hover enter/leave matches _root's visible rim.
            Background = null;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Width = CardWidth + CardShadowMargin * 2;
            Opacity = 0;

            _slideTransform = new TranslateTransform(-16, 0);

            // Lightweight 0-shader two-layer elevation behind _root: zero DropShadowEffect software rasterization.
            _shadowOuter = new Border
            {
                Margin = new Thickness(CardShadowMargin - 2.5, CardShadowMargin - 1.0, CardShadowMargin - 2.5, CardShadowMargin - 5.0),
                CornerRadius = new CornerRadius(McpToastTheme.RestingOuterCornerRadius + 2.5),
                Background = _palette.ShadowOuterBrush,
                IsHitTestVisible = false
            };
            _shadowInner = new Border
            {
                Margin = new Thickness(CardShadowMargin - 1.0, CardShadowMargin - 0.5, CardShadowMargin - 1.0, CardShadowMargin - 2.5),
                CornerRadius = new CornerRadius(McpToastTheme.RestingOuterCornerRadius + 1.0),
                Background = _palette.ShadowInnerBrush,
                IsHitTestVisible = false
            };

            _root = new Border
            {
                Width = CardWidth,
                Margin = new Thickness(CardShadowMargin),
                Padding = new Thickness(McpToastTheme.RimThickness),
                CornerRadius = new CornerRadius(McpToastTheme.RestingOuterCornerRadius),
                Background = _palette.OpticalRimBrush,
                BorderThickness = new Thickness(0)
            };

            var content = new Grid { Margin = new Thickness(11, 8.5, 11, 8.5) };
            // Row 0: 1-row resting Dynamic Island capsule (orb + title + mini live count pill + close).
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row 1: hover-expanded 3-column recessed counter dock (Height = 0 at rest while staying laid out).
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row 2: hover-revealed recent activity timeline + pause row.
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row 3: auto-revealed latest capture thumbnail preview.
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row 4: hover-revealed BIMwright wordmark.
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new DockPanel { LastChildFill = true };
            _dragHeader = header;
            _root.PreviewMouseLeftButtonDown += OnHeaderMouseDown;
            PreviewMouseMove += OnDragMouseMove;
            PreviewMouseLeftButtonUp += OnDragMouseUp;
            LostMouseCapture += OnDragCaptureLost;

            // Hidden bound glyph keeps ToastCardViewModel.Icon wired while _iconPath renders GlassDraw vector strokes.
            _iconText = new TextBlock
            {
                FontFamily = McpToastTheme.IconFont,
                FontSize = 13,
                Visibility = Visibility.Collapsed
            };
            _iconPath = new System.Windows.Shapes.Path
            {
                Width = 14,
                Height = 14,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeDashArray = new DoubleCollection { GlassDrawDashLength, GlassDrawDashLength },
                StrokeDashOffset = 0,
                Data = SuccessIconGeometry,
                Stroke = _palette.Success
            };
            var orbContent = new Grid();
            orbContent.Children.Add(_iconText);
            orbContent.Children.Add(_iconPath);

            _orbBorder = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = _palette.OrbSurfaceBrush,
                BorderBrush = _palette.OrbBorder,
                BorderThickness = new Thickness(1),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _orbScale,
                Child = orbContent
            };
            _orbPulseRing = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                BorderBrush = _palette.RippleNeutral,
                BorderThickness = new Thickness(1.5),
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _orbPulseScale
            };
            var orbHost = new Grid
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            orbHost.Children.Add(_orbPulseRing);
            orbHost.Children.Add(_orbBorder);
            DockPanel.SetDock(orbHost, Dock.Left);
            header.Children.Add(orbHost);

            var closeHost = _closeHost = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            var closeGlyph = _closeGlyph = new TextBlock
            {
                Text = "\uE711",
                FontFamily = McpToastTheme.IconFont,
                FontSize = 9,
                Foreground = _palette.CloseIcon,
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
                closeHost.Background = _palette.CloseHoverBackground;
                closeHost.BorderBrush = _palette.CloseHoverBorder;
                closeGlyph.Foreground = _palette.Text;
            };
            _closeHostMouseLeaveHandler = (_, __) =>
            {
                closeHost.Background = Brushes.Transparent;
                closeHost.BorderBrush = Brushes.Transparent;
                closeGlyph.Foreground = _palette.CloseIcon;
            };
            closeHost.MouseLeftButtonUp += _closeHostMouseUpHandler;
            closeHost.MouseEnter += _closeHostMouseEnterHandler;
            closeHost.MouseLeave += _closeHostMouseLeaveHandler;
            DockPanel.SetDock(closeHost, Dock.Right);
            header.Children.Add(closeHost);

            // Resting compact 3-dot count chip (green / red / blue) with explicit radius <= height/2
            // so WPF draws a flat-edged stadium pill rather than an ellipse.
            _miniSuccessDot = CreateMiniDot(_palette.DotSuccess);
            _miniSuccessText = CreateMiniCountText(_palette.Text);
            _miniFailDot = CreateMiniDot(_palette.DotError);
            _miniFailText = CreateMiniCountText(_palette.TextSecondary);
            _miniFailGroup = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _miniFailGroup.Children.Add(_miniFailDot);
            _miniFailGroup.Children.Add(_miniFailText);

            _miniCaptureDot = CreateMiniDot(_palette.DotCapture);
            _miniCaptureText = CreateMiniCountText(_palette.TextSecondary);
            _miniCaptureGroup = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _miniCaptureGroup.Children.Add(_miniCaptureDot);
            _miniCaptureGroup.Children.Add(_miniCaptureText);

            // The report count joins the resting chip only once the card holds a report.
            _miniReportDot = CreateMiniDot(_palette.DotReport);
            _miniReportText = CreateMiniCountText(_palette.Text);
            _miniReportGroup = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _miniReportGroup.Children.Add(_miniReportDot);
            _miniReportGroup.Children.Add(_miniReportText);

            var miniCounts = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            miniCounts.Children.Add(_miniSuccessDot);
            miniCounts.Children.Add(_miniSuccessText);
            miniCounts.Children.Add(_miniFailGroup);
            miniCounts.Children.Add(_miniCaptureGroup);
            miniCounts.Children.Add(_miniReportGroup);

            _miniPill = new Border
            {
                Height = 20,
                Margin = new Thickness(6, 0, 5, 0),
                Padding = new Thickness(7, 0, 7, 0),
                CornerRadius = new CornerRadius(McpToastTheme.MiniPillCornerRadius),
                Background = _palette.MiniPillBackground,
                BorderBrush = _palette.MiniPillBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = miniCounts
            };
            DockPanel.SetDock(_miniPill, Dock.Right);
            header.Children.Add(_miniPill);

            // Status summary pill sits on Row 0 for status capsules (e.g. "Glass opacity · 80%").
            _bodyText = new TextBlock
            {
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = _palette.TextSecondary,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 124,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(_bodyText, FontNumeralAlignment.Tabular);
            _miniStatusPill = new Border
            {
                Height = 20,
                Margin = new Thickness(6, 0, 5, 0),
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(McpToastTheme.MiniPillCornerRadius),
                Background = _palette.MiniPillBackground,
                BorderBrush = _palette.MiniPillBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _bodyText
            };
            DockPanel.SetDock(_miniStatusPill, Dock.Right);
            header.Children.Add(_miniStatusPill);

            _titleText = new TextBlock
            {
                FontWeight = FontWeights.Medium,
                FontSize = 10.5,
                Foreground = _palette.TextSecondary,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 4, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            _titleText.Inlines.Add(_titleIdentityRun);
            _titleText.Inlines.Add(_titlePidRun);
            SetIdentityTitle(identityTitle);

            // Clipped to 0 DIP at rest while staying laid out so PID reveal never shifts the title.
            var identityStack = new StackPanel();
            identityStack.Children.Add(_titleText);
            _identityRow = new Border
            {
                Height = 0,
                ClipToBounds = true,
                Child = identityStack
            };

            _toolText = new TextBlock
            {
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.Text,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _toolSwapTransform
            };

            _introIdentityText = new TextBlock
            {
                Text = ExtractHostIdentity(identityTitle),
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.Text,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransform = _introIdentityTransform
            };

            _toolSlot = new Grid { ClipToBounds = false };
            _toolSlot.Children.Add(_toolText);
            _toolSlot.Children.Add(_introIdentityText);

            var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            headerText.Children.Add(_identityRow);
            headerText.Children.Add(_toolSlot);
            header.Children.Add(headerText);

            Grid.SetRow(header, 0);
            content.Children.Add(header);

            // Unified recessed glass counter dock: three star columns with an elastic sliding specular lens
            // tracked directly against the target column's laid-out Offset and ActualWidth.
            _dockGrid = new Grid { MinWidth = CounterRowWidth - 8 };
            for (var i = 0; i < DockColumnCount; i++)
                _dockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var lensTransform = new TransformGroup();
            lensTransform.Children.Add(_dockSliderScale);
            lensTransform.Children.Add(_dockSliderShift);

            _dockSlider = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                CornerRadius = new CornerRadius(McpToastTheme.DockLensCornerRadius),
                Background = _palette.DockLensBrush,
                BorderBrush = _palette.DockLensBorder,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = lensTransform
            };
            Grid.SetColumn(_dockSlider, 0);
            Grid.SetColumnSpan(_dockSlider, DockColumnCount);
            _dockGrid.Children.Add(_dockSlider);
            _dockGrid.SizeChanged += OnDockLayoutSizeChanged;

            _successLabel = AddDockCounter(_dockGrid, 0, _palette.DotSuccess, _successCount, out _dockCells[0], out _dockDots[0]);
            _failedLabel = AddDockCounter(_dockGrid, 1, _palette.DotError, _failedCount, out _dockCells[1], out _dockDots[1]);
            _captureLabel = AddDockCounter(_dockGrid, 2, _palette.DotCapture, _captureCount, out _dockCells[2], out _dockDots[2]);
            _reportLabel = AddDockCounter(_dockGrid, ReportDockColumn, _palette.DotReport, _reportCount, out _dockCells[3], out _dockDots[3]);
            for (var i = 0; i < DockColumnCount; i++)
            {
                var column = i;
                _dockCells[i].SizeChanged += OnDockLayoutSizeChanged;
                _dockCells[i].Background = Brushes.Transparent; // the whole cell takes the click, not only its text
                _dockCellUpHandlers[i] = (_, e) =>
                {
                    e.Handled = true;
                    ToggleDockFilter(column);
                };
                _dockCells[i].MouseLeftButtonUp += _dockCellUpHandlers[i];
            }

            _counterDock = new Border
            {
                MinWidth = CounterRowWidth,
                Padding = new Thickness(3),
                CornerRadius = new CornerRadius(McpToastTheme.DockCornerRadius),
                Background = _palette.DockTrackBackground,
                BorderBrush = _palette.DockTrackBorder,
                BorderThickness = new Thickness(1),
                Child = _dockGrid
            };
            // Long translations and large counts shrink within the same row; card width never changes.
            _counterRow = new Viewbox
            {
                Margin = new Thickness(0, 8, 0, 0),
                Height = 33,
                Child = _counterDock,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            // Keep the dock collapsed in the resting 1-row pill so WPF skips 100% of Viewbox/odometer
            // layout & text-shaping passes during compact tool bursts; expanded once on deliberate hover.
            var dockStack = new StackPanel();
            dockStack.Children.Add(_counterRow);
            _dockExpandRow = new Border
            {
                Height = 0,
                Visibility = Visibility.Collapsed,
                ClipToBounds = true,
                Child = dockStack,
                Cursor = Cursors.Arrow
            };
            // The dock is a filter strip: a click on it never acts as a click on the card.
            _dockUpHandler = (_, e) => e.Handled = true;
            _dockExpandRow.MouseLeftButtonUp += _dockUpHandler;
            Grid.SetRow(_dockExpandRow, 1);
            content.Children.Add(_dockExpandRow);

            _detailsPanel = new ToastActivityPanel(_motionEnabled, _isDark)
            {
                Opacity = 0, RenderTransform = _detailsShift
            };
            // A report row is the one place on the card that opens something: that row's report.
            _reportOpenedHandler = reportId =>
            {
                if (!_isClosing) _card.OpenReport(reportId);
            };
            _detailsPanel.ReportOpened += _reportOpenedHandler;
            _snoozeButton = CreateSnoozeButton(out _snoozeTextBlock);
            _settingsButton = CreateSettingsButton(out _settingsGlyph);
            _detailsFooterRow = CreateDetailsFooterRow(_snoozeButton, _settingsButton);
            // DockPanel, not StackPanel: the panel keeps the row's finite height as its constraint, so the explicit
            // re-measure on each reveal sees its new entries.
            _detailsBody = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_detailsFooterRow, Dock.Bottom);
            _detailsBody.Children.Add(_detailsFooterRow);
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
            _thumbnailImageFrame = CreateThumbnailFrame(_thumbnailImage);
            _thumbnailBackFrame = CreateThumbnailFrame(_thumbnailBack);
            _thumbnailBackFrame.Visibility = Visibility.Collapsed;
            var thumbnailStack = new Grid();
            thumbnailStack.Children.Add(_thumbnailBackFrame);
            thumbnailStack.Children.Add(_thumbnailImageFrame);
            _thumbnailHost = new Border
            {
                Margin = new Thickness(0, ThumbnailGap, 0, 0),
                Height = ThumbnailFrameHeight,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Child = thumbnailStack,
                Cursor = null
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

            _brandRow = new Grid { ClipToBounds = true };
            _brandBimRun = new Run(BrandAssets.WordmarkLeft) { Foreground = _palette.BrandBim };
            _brandWrightRun = new Run(BrandAssets.WordmarkRight) { Foreground = _palette.BrandWright };

            _brandText = new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = BrandAssets.ProductTag,
                Inlines = { _brandBimRun, _brandWrightRun }
            };

            _brandCell = new Grid
            {
                Margin = new Thickness(0, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Opacity = 0
            };
            _brandCell.Children.Add(_brandText);
            _brandRow.Children.Add(_brandCell);

            Grid.SetRow(_brandRow, 4);
            content.Children.Add(_brandRow);
            ParkBrandRow();

            _glassBody = new Border
            {
                CornerRadius = new CornerRadius(McpToastTheme.RestingInnerCornerRadius),
                Background = McpToastTheme.BuildGlassSurfaceBrush(_glassOpacityPercent, _isDark),
                BorderBrush = _palette.GlassInnerBevelBrush,
                BorderThickness = new Thickness(1),
                Child = content
            };

            _root.Child = _glassBody;

            // Wrap card + 2-layer zero-shader shadows in _cardStack anchored to the fixed expansion edge so
            // Window.Height stays locked during open/close height morphs (0 intermediate HWND resizes).
            _cardStack = new Grid { VerticalAlignment = VerticalAlignment.Top };
            _cardStack.Children.Add(_shadowOuter);
            _cardStack.Children.Add(_shadowInner);
            _cardStack.Children.Add(_root);

            // Leave Background = null so clicks in the transparent shadow/morph margin pass through to Revit.
            _windowHost = new Grid
            {
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _slideTransform
            };
            _windowHost.Children.Add(_cardStack);
            Content = _windowHost;

            // Measure the 1-row resting capsule before RenderCard opens any thumbnail so CompactHeight stays pure.
            _windowHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            CompactHeight = _windowHost.DesiredSize.Height;

            RenderCard();

            BindCard();

            _mouseEnterHandler = (_, __) =>
            {
                var moved = PointerPositionChanged();
                if (moved)
                    _activityPointerEntered?.Invoke(CardId);
                _brandPointerOver = true;
                CancelDetailsHideTimer();
                if (moved)
                {
                    _brandPointerMoved = true;
                    ScheduleHoverReveal();
                }
            };
            // A card that opens under a still cursor ignores that enter. The first
            // real movement while the pointer remains inside is the hover; subsequent
            // MouseMove events return immediately with zero allocations or redraws.
            _mouseMoveHandler = (_, __) =>
            {
                if (_dragPending || !_brandPointerOver || _brandPointerMoved)
                    return;
                if (!PointerPositionChanged())
                    return;
                _activityPointerEntered?.Invoke(CardId);
                _brandPointerMoved = true;
                ScheduleHoverReveal();
            };
            _mouseLeaveHandler = (_, __) =>
            {
                if (_dragPending)
                    return;
                var moved = PointerPositionChanged();
                // Never swallow MouseLeave while hover or expanded UI is active: on Windows, WM_MOUSEMOVE
                // can read the live GetCursorPos() already outside the card before WM_MOUSELEAVE arrives
                // at the exact same coordinates, which would leave the expanded card stuck open forever.
                if (!moved && !_brandPointerOver && !_brandPointerMoved
                    && !_islandExpanded && !_detailsRevealed && !_brandRevealed && !_pidShown)
                    return;
                HandlePointerLeft(notifyHost: moved || _brandPointerMoved);
            };
            // The card body takes no clicks: only a report row of the expanded list opens something.
            MouseEnter += _mouseEnterHandler;
            MouseMove += _mouseMoveHandler;
            MouseLeave += _mouseLeaveHandler;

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
                Opacity = 1;
                SettleGlassDraw();
                FinishHostIntroImmediate();
                return;
            }
            var duration = TimeSpan.FromMilliseconds(180);

            _slideTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(_alignRight ? 16 : -16, 0, duration) { EasingFunction = EaseOutCubic });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOutCubic });
            PlayGlassDraw();
            if (!_card.IsStatus)
            {
                StartHostIntro();
                PlayEventFeedback(!_card.LatestSuccess ? ToastEventKind.Error
                    : _card.Reports > 0 ? ToastEventKind.Report
                    : _card.Images > 0 ? ToastEventKind.Capture : ToastEventKind.Success, skipGlassDraw: true);
            }
        }

        internal void SetPositionPreferences(bool dragEnabled, bool alignRight, bool growUp)
        {
            _dragEnabled = dragEnabled;
            _alignRight = alignRight;
            _growUp = growUp;
            _cardStack.VerticalAlignment = growUp ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            _windowHost.RenderTransformOrigin = new Point(alignRight ? 1 : 0, growUp ? 1 : 0);
            // Keep the cursor unchanged during hover/drag-move (never switch to Cursors.SizeAll).
            if (!dragEnabled) CancelHeaderDrag();
        }

        internal void MoveTo(double top, double left)
        {
            var fromTop = Top;
            var fromLeft = Left;
            SetPosition(top, left);
            if (!_motionEnabled() || !IsVisible) return;
            _orbEffectGeneration++;
            SettleOrbFeedback();
            var generation = ++_positionGeneration;
            IsPositionAnimating = true;
            var duration = TimeSpan.FromMilliseconds(200);
            var move = new DoubleAnimation(fromTop, top, duration) { EasingFunction = EaseOutCubic, FillBehavior = FillBehavior.Stop };
            move.Completed += (_, __) =>
            {
                if (generation != _positionGeneration) return;
                IsPositionAnimating = false;
                // WPF writes each rendered frame's rounded window position back into Top/Left, so once the clocks
                // stop the card would stay where the last rendered frame left it; set the target again.
                Top = top;
                Left = left;
            };
            BeginAnimation(TopProperty, move);
            BeginAnimation(LeftProperty, new DoubleAnimation(fromLeft, left, duration) { EasingFunction = EaseOutCubic, FillBehavior = FillBehavior.Stop });
        }

        public void SetPosition(double top, double left)
        {
            if (double.IsNaN(top) || double.IsInfinity(top) || double.IsNaN(left) || double.IsInfinity(left)) return;
            ++_positionGeneration;
            if (IsPositionAnimating || HasAnimatedProperties)
            {
                IsPositionAnimating = false;
                BeginAnimation(TopProperty, null);
                BeginAnimation(LeftProperty, null);
            }
            Top = top;
            Left = left;
        }

        internal void SetPositionPixels(int leftPx, int topPx)
        {
            ++_positionGeneration;
            if (IsPositionAnimating || HasAnimatedProperties)
            {
                IsPositionAnimating = false;
                BeginAnimation(TopProperty, null);
                BeginAnimation(LeftProperty, null);
            }
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                if (GetWindowRect(hwnd, out var current) && current.Left == leftPx && current.Top == topPx)
                    return;
                if (SetWindowPos(hwnd, IntPtr.Zero, leftPx, topPx, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate))
                    return;
            }
            var source = hwnd != IntPtr.Zero ? PresentationSource.FromVisual(this) : null;
            if (source?.CompositionTarget != null)
            {
                var dip = source.CompositionTarget.TransformFromDevice.Transform(new Point(leftPx, topPx));
                Top = dip.Y;
                Left = dip.X;
            }
        }

        internal bool TryGetWindowDeviceRect(out Point topLeftPx, out Size sizePx)
        {
            topLeftPx = default(Point);
            sizePx = default(Size);
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect))
                return false;
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
                return false;
            topLeftPx = new Point(rect.Left, rect.Top);
            sizePx = new Size(width, height);
            return true;
        }

        private void MoveWindowDuringDragPixels(int leftPx, int topPx)
        {
            if (leftPx == _lastDragDeviceX && topPx == _lastDragDeviceY)
                return;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && SetWindowPos(hwnd, IntPtr.Zero, leftPx, topPx, 0, 0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate))
            {
                _lastDragDeviceX = leftPx;
                _lastDragDeviceY = topPx;
                return;
            }
            var source = hwnd != IntPtr.Zero ? PresentationSource.FromVisual(this) : null;
            if (source?.CompositionTarget != null)
            {
                var dip = source.CompositionTarget.TransformFromDevice.Transform(new Point(leftPx, topPx));
                Top = dip.Y;
                Left = dip.X;
            }
        }

        /// <summary>
        /// Moves the layered HWND in one atomic Win32 SetWindowPos call during dragging (skipping sub-pixel jitter)
        /// so 1000 Hz mouse packets do not trigger dual Top+Left relayouts or stutter glass effects.
        /// </summary>
        private void MoveWindowDuringDrag(double top, double left)
        {
            if (double.IsNaN(top) || double.IsInfinity(top) || double.IsNaN(left) || double.IsInfinity(left))
                return;
            if (Math.Abs(Top - top) < 0.5 && Math.Abs(Left - left) < 0.5)
                return;
            var hwnd = new WindowInteropHelper(this).Handle;
            var source = hwnd != IntPtr.Zero ? PresentationSource.FromVisual(this) : null;
            if (hwnd != IntPtr.Zero && source?.CompositionTarget != null)
            {
                var device = source.CompositionTarget.TransformToDevice.Transform(new Point(left, top));
                if (SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(device.X), (int)Math.Round(device.Y), 0, 0,
                    SwpNoSize | SwpNoZOrder | SwpNoActivate))
                    return;
            }
            Top = top;
            Left = left;
        }

        private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (!_dragEnabled || _isClosing
                || IsWithin(source, _closeHost)
                || IsWithin(source, _detailsRow)
                || IsWithin(source, _dockExpandRow)
                || IsWithin(source, _thumbnailHost))
                return;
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
            _dragUseDevicePixels = ConstrainDragPixels != null && TryGetWindowDeviceRect(out _dragWindowStartPx, out _);
            _lastDragDeviceX = int.MinValue;
            _lastDragDeviceY = int.MinValue;
            if (!CaptureMouse()) return;
            _dragPending = true;
            _dragStarted = false;
            _orbEffectGeneration++;
            SettleOrbFeedback();
            CancelBrandRevealTimer();
            CancelPidRevealTimer();
            CancelDetailsRevealTimer();
            CancelDetailsHideTimer();
            FinishHostIntroImmediate();
            DragStarted?.Invoke();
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
                // Header (Row 0) is always at the top of the card, even when _growUp is true; collapsing the
                // hover rows below it keeps Top fixed and keeps the header directly under the pointer.
                HideDetails(immediate: true);
                HideBrand(immediate: true);
                HidePid(immediate: true);
                UpdateLayout();
            }
            if (_dragUseDevicePixels && ConstrainDragPixels != null)
            {
                var rawPx = new Point(
                    _dragWindowStartPx.X + (screenPoint.X - _dragPointerStart.X),
                    _dragWindowStartPx.Y + (screenPoint.Y - _dragPointerStart.Y));
                var clampedPx = ConstrainDragPixels(rawPx, screenPoint);
                MoveWindowDuringDragPixels((int)Math.Round(clampedPx.X), (int)Math.Round(clampedPx.Y));
                return;
            }
            var point = new Point(_dragWindowStart.X + delta.X, _dragWindowStart.Y + delta.Y);
            if (ConstrainDrag != null) point = ConstrainDrag(point);
            MoveWindowDuringDrag(point.Y, point.X);
        }

        private void OnDragMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragPending) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                if (_dragStarted) FinishHeaderDrag();
                else CancelHeaderDrag();
                return;
            }
            ContinueHeaderDrag(_cursorPosition());
            e.Handled = true;
        }

        internal bool FinishHeaderDrag()
        {
            if (!_dragPending) return false;
            var dragged = _dragStarted;
            _dragPending = _dragStarted = false;
            _dragUseDevicePixels = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (dragged) DragCompleted?.Invoke(new Point(Left, Top));
            FlushDeferredThumbnail();
            DragEnded?.Invoke();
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
            _dragUseDevicePixels = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (!_isClosing && !_handlersDetached)
            {
                FlushDeferredThumbnail();
                DragEnded?.Invoke();
                ReconcileDragPointer();
            }
        }

        private void OnDragCaptureLost(object sender, MouseEventArgs e)
        {
            // A host tool taking focus/capture mid-drag must commit where the card sits instead of snapping back.
            if (_dragStarted) FinishHeaderDrag();
            else CancelHeaderDrag();
        }

        private void FlushDeferredThumbnail()
        {
            if (!_thumbnailDeferredDuringDrag || _isClosing || _closedCallbackRaised)
                return;
            _thumbnailDeferredDuringDrag = false;
            ApplyThumbnail(_card.IsStatus ? null : _card.ThumbnailPath, IsVisible && _motionEnabled());
        }

        private void ReconcileDragPointer()
        {
            if (!IsMouseOver)
            {
                _brandPointerOver = false;
                _brandPointerMoved = false;
                _activityPointerLeft?.Invoke(CardId);
            }
            else
            {
                _brandPointerOver = _brandPointerMoved = true;
                ScheduleHoverReveal();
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
        /// Arm or remove the hover wordmark. Turning it on leaves the resting Dynamic Island compact
        /// until the pointer moves onto it. Turning it off removes the wordmark immediately.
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
        /// Updates only the frosted glass background alpha (50-100%, step 2) in place so
        /// text, icons and the optical rim stay crisp with zero flicker or relayout.
        /// </summary>
        public void SetGlassOpacity(int opacityPercent)
        {
            var normalized = PreferenceValues.ToastOpacityPercent(opacityPercent);
            if (_glassOpacityPercent == normalized || _closedCallbackRaised)
                return;
            _glassOpacityPercent = normalized;
            _glassBody.Background = McpToastTheme.BuildGlassSurfaceBrush(normalized, _isDark);
        }

        /// <summary>
        /// Switches between Dark Smoked Glass and Sculpted Light Glass in place with zero flicker or relayout.
        /// </summary>
        public void SetDarkTheme(bool isDark)
        {
            if (_isDark == isDark || _closedCallbackRaised)
                return;
            _isDark = isDark;
            _palette = ToastPalette.For(isDark);
            ApplyThemePalette();
        }

        private void ApplyThemePalette()
        {
            var p = _palette;
            _root.Background = p.OpticalRimBrush;
            _shadowOuter.Background = p.ShadowOuterBrush;
            _shadowInner.Background = p.ShadowInnerBrush;
            _glassBody.Background = McpToastTheme.BuildGlassSurfaceBrush(_glassOpacityPercent, _isDark);
            _glassBody.BorderBrush = p.GlassInnerBevelBrush;
            if (_orbFeedbackRunning)
                _orbPulseRing.BorderBrush = McpToastTheme.OrbRippleBrush(p, _orbFeedbackKind);

            _orbBorder.Background = p.OrbSurfaceBrush;
            _orbBorder.BorderBrush = p.OrbBorder;
            var iconBrush = _card.LatestSuccess ? p.Success : p.Error;
            _iconText.Foreground = iconBrush;
            _iconPath.Stroke = iconBrush;

            _titleText.Foreground = p.TextSecondary;
            _pidBrush.Color = p.TextSecondary.Color;
            _toolText.Foreground = p.Text;
            _introIdentityText.Foreground = p.Text;
            _bodyText.Foreground = p.TextSecondary;

            _miniPill.Background = p.MiniPillBackground;
            _miniPill.BorderBrush = p.MiniPillBorder;
            _miniSuccessDot.Background = p.DotSuccess;
            _miniSuccessText.Foreground = _card.Succeeded > 0 ? p.Text : p.TextSecondary;
            _miniFailDot.Background = p.DotError;
            _miniFailText.Foreground = _card.Failed > 0 ? p.Error : p.TextSecondary;
            _miniCaptureDot.Background = p.DotCapture;
            _miniCaptureText.Foreground = _card.Images > 0 ? p.Text : p.TextSecondary;
            _miniReportDot.Background = p.DotReport;
            _miniReportText.Foreground = p.Text;
            _miniStatusPill.Background = p.MiniPillBackground;
            _miniStatusPill.BorderBrush = p.MiniPillBorder;

            if (_closeHost.IsMouseOver)
            {
                _closeHost.Background = p.CloseHoverBackground;
                _closeHost.BorderBrush = p.CloseHoverBorder;
                _closeGlyph.Foreground = p.Text;
            }
            else
            {
                _closeGlyph.Foreground = p.CloseIcon;
            }

            _counterDock.Background = p.DockTrackBackground;
            _counterDock.BorderBrush = p.DockTrackBorder;
            _dockSlider.Background = p.DockLensBrush;
            _dockSlider.BorderBrush = p.DockLensBorder;
            _dockDots[0].Background = p.DotSuccess;
            _dockDots[1].Background = p.DotError;
            _dockDots[2].Background = p.DotCapture;
            _dockDots[3].Background = p.DotReport;
            _successLabel.Foreground = p.TextSecondary;
            _failedLabel.Foreground = p.TextSecondary;
            _captureLabel.Foreground = p.TextSecondary;
            _reportLabel.Foreground = p.TextSecondary;
            _successCount.SetValue(_card.Succeeded, p.Text, animate: false, deferVisual: !_islandExpanded);
            _failedCount.SetValue(_card.Failed, _card.Failed > 0 ? p.Error : p.TextSecondary, animate: false, deferVisual: !_islandExpanded);
            _captureCount.SetValue(_card.Images, p.Text, animate: false, deferVisual: !_islandExpanded);
            _reportCount.SetValue(_card.Reports, p.Text, animate: false, deferVisual: !_islandExpanded);

            _thumbnailImageFrame.BorderBrush = p.HairlineBorder;
            _thumbnailBackFrame.BorderBrush = p.HairlineBorder;
            _detailsPanel.SetDarkTheme(_isDark);
            if (_snoozeButton.IsMouseOver)
            {
                _snoozeButton.Background = p.CloseHoverBackground;
                _snoozeButton.BorderBrush = p.CloseHoverBorder;
                _snoozeTextBlock.Foreground = p.Text;
            }
            else
            {
                _snoozeTextBlock.Foreground = p.TextSecondary;
            }
            if (_settingsButton.IsMouseOver)
            {
                _settingsButton.Background = p.CloseHoverBackground;
                _settingsButton.BorderBrush = p.CloseHoverBorder;
                _settingsGlyph.Foreground = p.Text;
            }
            else
            {
                _settingsGlyph.Foreground = p.TextSecondary;
            }
            _brandBimRun.Foreground = p.BrandBim;
            _brandWrightRun.Foreground = p.BrandWright;
        }

        private void UpdateCornerRadii()
        {
            if (_glassBody == null)
                return;
            var expanded = HasExpandedRows;
            var outer = expanded ? McpToastTheme.ExpandedOuterCornerRadius : McpToastTheme.RestingOuterCornerRadius;
            var inner = expanded ? McpToastTheme.ExpandedInnerCornerRadius : McpToastTheme.RestingInnerCornerRadius;
            _root.CornerRadius = new CornerRadius(outer);
            _shadowOuter.CornerRadius = new CornerRadius(outer + 2.5);
            _shadowInner.CornerRadius = new CornerRadius(outer + 1.0);
            _glassBody.CornerRadius = new CornerRadius(inner);
        }

        public void RefreshLocalization()
        {
            if (_closedCallbackRaised)
                return;

            _card.RefreshLocalization();
            ApplyLocalizedChrome();
            RenderCard(preserveSnapshot: true);
            _detailsPanel.RefreshLocalization();
            ShowPauseState(_snoozeButton, _pauseShown);
            RefreshSettingsButtonCopy();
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
        /// A timer for the pointer delays. The default Background priority waits until the UI thread is idle, so on a
        /// busy machine the card opened up to seconds after the pointer arrived. Input priority still yields to rendering.
        /// </summary>
        private static DispatcherTimer HoverTimer(int milliseconds) =>
            new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(milliseconds) };

        /// <summary>
        /// Single shared hover-intent scheduler so brand, PID, and expanded details all open together in one
        /// layout pass and one HWND resize (instead of three separate timers and multiple layered-window resizes).
        /// </summary>
        private void ScheduleHoverReveal()
        {
            CancelDetailsHideTimer();
            if (_dragPending || !_brandPointerOver || !_brandPointerMoved || _closedCallbackRaised || _isClosing)
                return;

            // If details are already expanded (or reversing from a close), apply immediately without waiting again.
            if (_islandExpanded)
            {
                if (_showBranding && (!_brandRevealed || _brandHiding))
                {
                    if (_motionEnabled()) BeginBrandReveal(deferHeightToDetails: !_card.IsStatus);
                    else ShowBrandSettled();
                }
                if (_detailsHiding || (!_detailsRevealed && _card.RecentEntries.Count > 0))
                    BeginDetailsReveal();
                if (!_pidShown)
                    FadePid(show: true, immediate: !_motionEnabled());
                return;
            }

            if (!_motionEnabled())
            {
                if (_showBranding && !_brandRevealed) ShowBrandSettled();
                if (!_pidShown) FadePid(show: true, immediate: true);
                if (!_card.IsStatus) ScheduleDetailsReveal();
                return;
            }

            if (_detailsRevealTimer != null)
                return;

            _detailsRevealTimer = HoverTimer(DetailsRevealDelayMs);
            _detailsRevealTimer.Tick += (_, __) =>
            {
                CancelDetailsRevealTimer();
                if (_dragPending || !_brandPointerOver || !_brandPointerMoved || _isClosing || _closedCallbackRaised)
                    return;
                // Stage brand visibility before measuring the locked HWND height so brand + details morph
                // together smoothly inside a single layered-window resize.
                if (_showBranding && (!_brandRevealed || _brandHiding))
                {
                    if (_brandHiding) ParkBrandRow();
                    BeginBrandReveal(deferHeightToDetails: !_card.IsStatus);
                }
                if (!_card.IsStatus)
                    BeginDetailsReveal();
                if (!_pidShown)
                    FadePid(show: true, immediate: false);
            };
            _detailsRevealTimer.Start();
        }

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
            if (_islandExpanded)
            {
                BeginBrandReveal();
                return;
            }
            if (_brandRevealTimer != null)
                return;

            _brandRevealTimer = HoverTimer(BrandRevealDelayMs);
            _brandRevealTimer.Tick += (_, __) =>
            {
                CancelBrandRevealTimer();
                if (_dragPending || !_showBranding || !_brandPointerOver || _closedCallbackRaised || _isClosing)
                    return;
                BeginBrandReveal();
            };
            _brandRevealTimer.Start();
        }

        internal void SetIdentityTitle(string identity)
        {
            var title = string.IsNullOrWhiteSpace(identity) ? BrandAssets.ProductName : identity;
            if (_titleIdentityRun.Text != title) _titleIdentityRun.Text = title;
            _titleText.ToolTip = title + _titlePidRun.Text;
            if (_introIdentityText != null)
            {
                var host = ExtractHostIdentity(title);
                if (_introIdentityText.Text != host) _introIdentityText.Text = host;
            }
        }

        internal static string ExtractHostIdentity(string identity)
        {
            var trimmed = string.IsNullOrWhiteSpace(identity) ? BrandAssets.ProductName : identity.Trim();
            var sep = trimmed.IndexOf(" · ", StringComparison.Ordinal);
            if (sep < 0) sep = trimmed.IndexOf('·');
            if (sep >= 0) trimmed = trimmed.Substring(0, sep).Trim();
            return string.IsNullOrWhiteSpace(trimmed) ? BrandAssets.ProductName : trimmed;
        }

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
            _pidRevealTimer = HoverTimer(BrandRevealDelayMs);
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
                EasingFunction = show ? EaseOutQuad : EaseInQuad
            };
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

        private Border CreateSnoozeButton(out TextBlock textBlock)
        {
            var text = textBlock = new TextBlock { FontSize = 11, Foreground = _palette.TextSecondary, VerticalAlignment = VerticalAlignment.Center };
            _pauseIcon.FontFamily = McpToastTheme.IconFont;
            _pauseIcon.FontSize = 11;
            text.Inlines.Add(_pauseIcon);
            text.Inlines.Add(_pauseText);
            var button = new Border
            {
                Height = SnoozeRowHeight - 4,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Child = text,
                Visibility = _setPaused == null ? Visibility.Collapsed : Visibility.Visible
            };
            ShowPauseState(button, paused: false);
            if (_setPaused != null)
            {
                _snoozeUpHandler = (_, e) =>
                {
                    e.Handled = true;
                    if (!_isClosing && !_closedCallbackRaised) ShowPauseState(button, _setPaused(!_pauseShown));
                };
                _snoozeEnterHandler = (_, __) =>
                {
                    button.Background = _palette.CloseHoverBackground;
                    button.BorderBrush = _palette.CloseHoverBorder;
                    text.Foreground = _palette.Text;
                };
                _snoozeLeaveHandler = (_, __) =>
                {
                    button.Background = Brushes.Transparent;
                    button.BorderBrush = Brushes.Transparent;
                    text.Foreground = _palette.TextSecondary;
                };
                button.MouseLeftButtonUp += _snoozeUpHandler;
                button.MouseEnter += _snoozeEnterHandler;
                button.MouseLeave += _snoozeLeaveHandler;
            }
            return button;
        }

        private Border CreateSettingsButton(out TextBlock glyphText)
        {
            var glyph = glyphText = new TextBlock
            {
                Text = "\uE713",
                FontFamily = McpToastTheme.IconFont,
                FontSize = 11.5,
                Foreground = _palette.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var button = new Border
            {
                Width = 22,
                Height = SnoozeRowHeight - 4,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Child = glyph,
                Visibility = _openSettings == null ? Visibility.Collapsed : Visibility.Visible
            };
            ApplySettingsButtonCopy(button);
            if (_openSettings != null)
            {
                _settingsUpHandler = (_, e) =>
                {
                    e.Handled = true;
                    if (!_isClosing && !_closedCallbackRaised) _openSettings?.Invoke();
                };
                _settingsEnterHandler = (_, __) =>
                {
                    button.Background = _palette.CloseHoverBackground;
                    button.BorderBrush = _palette.CloseHoverBorder;
                    glyph.Foreground = _palette.Text;
                };
                _settingsLeaveHandler = (_, __) =>
                {
                    button.Background = Brushes.Transparent;
                    button.BorderBrush = Brushes.Transparent;
                    glyph.Foreground = _palette.TextSecondary;
                };
                button.MouseLeftButtonUp += _settingsUpHandler;
                button.MouseEnter += _settingsEnterHandler;
                button.MouseLeave += _settingsLeaveHandler;
            }
            return button;
        }

        private Grid CreateDetailsFooterRow(Border snoozeButton, Border settingsButton)
        {
            var footer = new Grid
            {
                Height = SnoozeRowHeight - 4,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = (_setPaused != null || _openSettings != null) ? Visibility.Visible : Visibility.Collapsed
            };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(snoozeButton, 0);
            Grid.SetColumn(settingsButton, 1);
            footer.Children.Add(snoozeButton);
            footer.Children.Add(settingsButton);
            return footer;
        }

        private void RefreshSettingsButtonCopy()
        {
            if (_settingsButton != null)
                ApplySettingsButtonCopy(_settingsButton);
        }

        private static void ApplySettingsButtonCopy(Border button)
        {
            var label = Localized("ribbon.settings.text", "Settings") + " · " + Localized("settings.tab.toast", "Toast");
            button.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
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

        private void ScheduleDetailsReveal()
        {
            CancelDetailsHideTimer();
            if (_dragPending || !_brandPointerOver || !_brandPointerMoved || _closedCallbackRaised || _isClosing
                || _card.IsStatus)
                return;
            if (_islandExpanded)
            {
                if (_detailsHiding)
                    BeginDetailsReveal();
                else if (!_detailsRevealed && _card.RecentEntries.Count > 0)
                    BeginDetailsReveal();
                return;
            }
            if (_detailsRevealTimer != null)
                return;
            _detailsRevealTimer = HoverTimer(DetailsRevealDelayMs);
            _detailsRevealTimer.Tick += (_, __) =>
            {
                CancelDetailsRevealTimer();
                if (!_dragPending && _brandPointerOver && _brandPointerMoved && !_isClosing && !_closedCallbackRaised)
                    BeginDetailsReveal();
            };
            _detailsRevealTimer.Start();
        }

        /// <summary>
        /// Holds _windowHost.MinHeight at the expanded envelope while inner card rows morph smoothly, so WPF's
        /// SizeToContent sees a constant window height during open/close animations (0 intermediate HWND resizes)
        /// and releases with bit-exact height continuity on settle.
        /// </summary>
        private double MeasureCardStackTargetHeight(params UIElement[] changedLeaves)
        {
            foreach (var leaf in changedLeaves)
            {
                for (DependencyObject cur = leaf; cur != null; cur = VisualTreeHelper.GetParent(cur))
                {
                    if (cur is UIElement el)
                        el.InvalidateMeasure();
                    if (ReferenceEquals(cur, _cardStack))
                        break;
                }
            }
            _cardStack.InvalidateMeasure();
            _cardStack.Measure(new Size(Width, double.PositiveInfinity));
            return _cardStack.DesiredSize.Height;
        }

        private void LockWindowHeightForMorph(double targetHeight)
        {
            if (!IsVisible || targetHeight <= 0 || double.IsNaN(targetHeight) || double.IsInfinity(targetHeight))
                return;
            var lockH = Math.Max(_windowHost.ActualHeight > 0 ? _windowHost.ActualHeight : ActualHeight, targetHeight);
            if (!_windowHeightLocked || Math.Abs(_windowHost.MinHeight - lockH) > 0.1)
            {
                _windowHeightLocked = true;
                _windowHost.MinHeight = lockH;
            }
        }

        private void TryReleaseWindowHeightLock()
        {
            if (_detailsHeightAnimating || _thumbnailHeightAnimating || !_windowHeightLocked)
                return;
            _windowHeightLocked = false;
            _windowHost.MinHeight = 0;
        }

        private void BeginDetailsReveal()
        {
            if (_card.IsStatus)
                return;
            // Expanding the card exposes the full identity row above the tool line; end any compact host intro immediately.
            FinishHostIntroImmediate();
            var hasRecent = _card.RecentEntries.Count > 0;
            var newIsland = !_islandExpanded;
            var newReading = hasRecent && !_detailsRevealed;

            if (newIsland)
            {
                var extra = IdentityRowHeight + DockExpandRowHeight
                    + (hasRecent ? DetailsExpansionHeight + (_detailsFooterRow.Visibility == Visibility.Visible ? SnoozeRowHeight : 0) : 0);
                PrepareExpansion?.Invoke(extra);
            }
            var wasHiding = _detailsHiding;
            if (newReading)
            {
                _detailsShift.Y = _growUp ? 4 : -4;
                _detailsPanel.SetEntries(VisibleEntries());
                if (_isPaused != null && _setPaused != null) ShowPauseState(_snoozeButton, _isPaused());
            }

            // Capture current animated heights BEFORE clearing clocks so mid-flight retargets/reversals stay seamless.
            var fromIdentity = _identityRow.Height;
            var fromDock = _dockExpandRow.Visibility == Visibility.Visible ? _dockExpandRow.Height : 0;
            var fromDetails = _detailsRow.Visibility == Visibility.Visible ? _detailsRow.Height : 0;
            var animateBrand = _brandRevealed && _brandRow.Visibility == Visibility.Visible;
            var fromBrand = animateBrand
                ? (double.IsNaN(_brandRow.Height) ? _brandRow.ActualHeight : _brandRow.Height)
                : 0;
            var midOpenMotion = _detailsHeightAnimating || _detailsPanel.HasAnimatedProperties || _dockExpandRow.HasAnimatedProperties;

            _islandExpanded = true;
            if (hasRecent) _detailsRevealed = true;
            _detailsHiding = false;
            UpdateCornerRadii();
            var generation = ++_detailsGeneration;

            double detailsHeight = 0;
            if (hasRecent)
            {
                _detailsBody.Measure(new Size(CardWidth - 28, double.PositiveInfinity));
                detailsHeight = _detailsBody.DesiredSize.Height;
                _detailsRow.Visibility = Visibility.Visible;
                if (newReading)
                    _detailsPanel.ScrollToLatest();
            }

            // Clear height clocks and set target heights briefly to measure the exact target window envelope once.
            _identityRow.BeginAnimation(HeightProperty, null);
            _dockExpandRow.BeginAnimation(HeightProperty, null);
            _detailsRow.BeginAnimation(HeightProperty, null);
            if (animateBrand)
                _brandRow.BeginAnimation(HeightProperty, null);

            _identityRow.Height = IdentityRowHeight;
            _dockExpandRow.Visibility = Visibility.Visible;
            _dockExpandRow.Height = DockExpandRowHeight;
            if (newIsland)
            {
                _successCount.FlushVisual();
                _failedCount.FlushVisual();
                _captureCount.FlushVisual();
                _reportCount.FlushVisual();
                UpdateDockFilterState();
                MoveDockSlider(_filterColumn >= 0 ? _filterColumn : _eventDockColumn, animate: false);
            }
            var detailsHeightChanged = hasRecent && Math.Abs(fromDetails - detailsHeight) > 0.5;
            var detailsTargetGrew = hasRecent && !wasHiding && detailsHeight > _lastDetailsTargetHeight + 0.5;
            if (hasRecent)
            {
                _detailsRow.Height = detailsHeight;
                _lastDetailsTargetHeight = detailsHeight;
            }
            double targetBrandHeight = 0;
            if (animateBrand)
            {
                _brandRow.ClearValue(HeightProperty);
                _brandCell.Measure(new Size(CardWidth - 28, double.PositiveInfinity));
                targetBrandHeight = _brandCell.DesiredSize.Height;
            }
            if (detailsTargetGrew && !newReading)
            {
                // Row target height grew (e.g. 1 -> 3 rows while already open): clear any stale arrival shift
                // and align the enlarged viewport cleanly to the latest rows without disturbing close reversals.
                _detailsPanel.CancelArrival();
                _detailsPanel.ScrollToLatest();
            }

            if (!_motionEnabled() || !IsVisible
                || (!newIsland && !newReading && !wasHiding && !detailsHeightChanged && !midOpenMotion))
            {
                SettleDetailsOpen(hasRecent, detailsHeight);
                return;
            }

            var targetWindowHeight = MeasureCardStackTargetHeight(_identityRow, _dockExpandRow, _detailsRow, _brandRow);
            _detailsHeightAnimating = true;
            LockWindowHeightForMorph(targetWindowHeight);

            if (newIsland)
            {
                _identityRow.Opacity = 0;
                _dockExpandRow.Opacity = 0;
            }
            if (newReading)
            {
                _detailsPanel.Opacity = 0;
                _detailsFooterRow.Opacity = 0;
            }

            var duration = TimeSpan.FromMilliseconds(DetailsOpenMs);
            var openDock = new DoubleAnimation(fromDock, DockExpandRowHeight, duration) { EasingFunction = EaseOutCubic };
            openDock.Completed += (_, __) =>
            {
                if (generation == _detailsGeneration && !_closedCallbackRaised)
                    SettleDetailsOpen(hasRecent, detailsHeight);
            };
            _identityRow.BeginAnimation(HeightProperty,
                new DoubleAnimation(fromIdentity, IdentityRowHeight, duration) { EasingFunction = EaseOutCubic });
            _dockExpandRow.BeginAnimation(HeightProperty, openDock);
            _identityRow.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_identityRow.Opacity, 1, duration) { EasingFunction = EaseOutCubic });
            _dockExpandRow.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_dockExpandRow.Opacity, 1, duration) { EasingFunction = EaseOutCubic });
            _miniPill.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_miniPill.Opacity, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseOutCubic });

            if (hasRecent)
            {
                _detailsRow.BeginAnimation(HeightProperty,
                    new DoubleAnimation(fromDetails, detailsHeight, duration) { EasingFunction = EaseOutCubic });
                _detailsPanel.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(_detailsPanel.Opacity, 1, duration) { EasingFunction = EaseOutCubic });
                _detailsFooterRow.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(_detailsFooterRow.Opacity, 1, duration) { EasingFunction = EaseOutCubic });
                _detailsShift.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(_detailsShift.Y, 0, duration) { EasingFunction = EaseOutCubic });
            }
            if (animateBrand && targetBrandHeight > 0.5 && Math.Abs(fromBrand - targetBrandHeight) > 0.5)
            {
                _brandRow.BeginAnimation(HeightProperty,
                    new DoubleAnimation(fromBrand, targetBrandHeight, duration) { EasingFunction = EaseOutCubic });
            }
        }

        private void SettleDetailsOpen(bool hasRecent, double detailsHeight)
        {
            _identityRow.BeginAnimation(HeightProperty, null);
            _dockExpandRow.BeginAnimation(HeightProperty, null);
            _identityRow.BeginAnimation(OpacityProperty, null);
            _dockExpandRow.BeginAnimation(OpacityProperty, null);
            _miniPill.BeginAnimation(OpacityProperty, null);
            _identityRow.Height = IdentityRowHeight;
            _dockExpandRow.Height = DockExpandRowHeight;
            _identityRow.Opacity = 1;
            _dockExpandRow.Opacity = 1;
            _miniPill.Opacity = 0;

            _detailsRow.BeginAnimation(HeightProperty, null);
            _detailsPanel.BeginAnimation(OpacityProperty, null);
            _detailsFooterRow.BeginAnimation(OpacityProperty, null);
            _detailsShift.BeginAnimation(TranslateTransform.YProperty, null);
            if (hasRecent)
            {
                _detailsRow.Height = detailsHeight;
                _detailsPanel.Opacity = 1;
                _detailsFooterRow.Opacity = 1;
                _detailsShift.Y = 0;
            }
            _brandRow.BeginAnimation(HeightProperty, null);
            if (_brandRevealed && _brandRow.Visibility == Visibility.Visible)
                _brandRow.ClearValue(HeightProperty);

            _detailsHeightAnimating = false;
            TryReleaseWindowHeightLock();
        }

        private void ScheduleDetailsHide()
        {
            CancelDetailsRevealTimer();
            if ((!_islandExpanded && !_detailsRevealed) || _detailsHideTimer != null)
                return;
            _detailsHideTimer = HoverTimer(DetailsLeaveDelayMs);
            _detailsHideTimer.Tick += (_, __) =>
            {
                CancelDetailsHideTimer();
                if (!_brandPointerOver)
                {
                    HideBrand(immediate: false);
                    HidePid(immediate: false);
                    HideDetails(immediate: false);
                }
            };
            _detailsHideTimer.Start();
        }

        private void HideDetails(bool immediate)
        {
            CancelDetailsRevealTimer();
            CancelDetailsHideTimer();
            var generation = ++_detailsGeneration;
            if (immediate || !_motionEnabled() || !IsVisible || (!_islandExpanded && !_detailsRevealed))
            {
                SettleDetailsClosed();
                return;
            }
            _detailsHiding = true;
            _detailsHeightAnimating = true;

            var fromIdentity = _identityRow.Height;
            var fromDock = _dockExpandRow.Visibility == Visibility.Visible ? _dockExpandRow.Height : 0;
            var fromDetails = _detailsRevealed && _detailsRow.Visibility == Visibility.Visible ? _detailsRow.Height : 0;
            var collapseBrand = _brandRevealed && _brandRow.Visibility == Visibility.Visible;
            var fromBrand = collapseBrand
                ? (double.IsNaN(_brandRow.Height) ? _brandRow.ActualHeight : _brandRow.Height)
                : 0;

            // Keep Window.Height locked during the smooth collapse morph, then snap HWND down once in SettleDetailsClosed.
            LockWindowHeightForMorph(ActualHeight);

            var duration = TimeSpan.FromMilliseconds(DetailsCloseMs);
            var fadeDuration = TimeSpan.FromMilliseconds(Math.Max(80, DetailsCloseMs - 40));

            var closeDock = new DoubleAnimation(fromDock, 0, duration) { EasingFunction = EaseInOutCubic };
            closeDock.Completed += (_, __) =>
            {
                if (generation == _detailsGeneration)
                    SettleDetailsClosed();
            };
            _identityRow.BeginAnimation(HeightProperty,
                new DoubleAnimation(fromIdentity, 0, duration) { EasingFunction = EaseInOutCubic });
            _dockExpandRow.BeginAnimation(HeightProperty, closeDock);
            _identityRow.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_identityRow.Opacity, 0, fadeDuration) { EasingFunction = EaseInQuad });
            _dockExpandRow.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_dockExpandRow.Opacity, 0, fadeDuration) { EasingFunction = EaseInQuad });
            _miniPill.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_miniPill.Opacity, 1, duration) { EasingFunction = EaseOutCubic });

            if (_detailsRevealed)
            {
                _detailsRow.BeginAnimation(HeightProperty,
                    new DoubleAnimation(fromDetails, 0, duration) { EasingFunction = EaseInOutCubic });
                _detailsPanel.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(_detailsPanel.Opacity, 0, fadeDuration) { EasingFunction = EaseInQuad });
                _detailsFooterRow.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(_detailsFooterRow.Opacity, 0, fadeDuration) { EasingFunction = EaseInQuad });
                _detailsShift.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(_detailsShift.Y, _growUp ? 4 : -4, duration) { EasingFunction = EaseInQuad });
            }
            if (collapseBrand && fromBrand > 0.5)
            {
                _brandRow.BeginAnimation(HeightProperty,
                    new DoubleAnimation(fromBrand, 0, duration) { EasingFunction = EaseInOutCubic });
            }
        }

        private void SettleDetailsClosed()
        {
            _identityRow.BeginAnimation(HeightProperty, null);
            _dockExpandRow.BeginAnimation(HeightProperty, null);
            _identityRow.BeginAnimation(OpacityProperty, null);
            _dockExpandRow.BeginAnimation(OpacityProperty, null);
            _miniPill.BeginAnimation(OpacityProperty, null);
            _identityRow.Height = 0;
            _dockExpandRow.Height = 0;
            _dockExpandRow.Visibility = Visibility.Collapsed;
            _identityRow.Opacity = 1;
            _dockExpandRow.Opacity = 1;
            _miniPill.Opacity = 1;

            _detailsRow.BeginAnimation(HeightProperty, null);
            _detailsPanel.BeginAnimation(OpacityProperty, null);
            _detailsFooterRow.BeginAnimation(OpacityProperty, null);
            _detailsShift.BeginAnimation(TranslateTransform.YProperty, null);
            _detailsRow.Height = 0;
            _detailsRow.Visibility = Visibility.Collapsed;
            _detailsPanel.Opacity = 0;
            _detailsFooterRow.Opacity = 1;
            _detailsPanel.SetEntries(ToastActivityLog.Freeze(null));
            _detailsShift.Y = _growUp ? 4 : -4;
            _brandRow.BeginAnimation(HeightProperty, null);
            // Collapse brand in the same layout pass so expand+collapse uses exactly 2 HWND resizes total.
            if (!_brandPointerOver && _brandRevealed)
                ParkBrandRow();
            _islandExpanded = _detailsRevealed = _detailsHiding = false;
            _lastDetailsTargetHeight = 0;
            // Every hover starts unfiltered.
            if (_filterColumn >= 0)
            {
                _filterColumn = -1;
                InvalidateFilterCache();
                UpdateDockFilterState();
                MoveDockSlider(_eventDockColumn, animate: false);
            }
            UpdateCornerRadii();
            _detailsHeightAnimating = false;
            TryReleaseWindowHeightLock();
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

        private void BeginBrandReveal(bool deferHeightToDetails = false)
        {
            var generation = ++_brandHideGeneration;
            var wasRevealed = _brandRevealed && _brandRow.Visibility == Visibility.Visible;
            _brandHiding = false;
            var fromOpacity = wasRevealed ? _brandCell.Opacity : 0;
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            _brandCell.Opacity = fromOpacity;
            _brandRow.Visibility = Visibility.Visible;
            if (deferHeightToDetails)
            {
                if (!wasRevealed)
                {
                    _brandRow.BeginAnimation(HeightProperty, null);
                    _brandRow.Height = 0;
                }
            }
            else
            {
                _brandRow.BeginAnimation(HeightProperty, null);
                _brandRow.ClearValue(HeightProperty);
            }
            _brandRevealed = true;
            var fade = new DoubleAnimation(fromOpacity, BrandSettleOpacity, TimeSpan.FromMilliseconds(BrandRevealDurationMs))
            {
                EasingFunction = EaseOutQuad
            };
            fade.Completed += (_, __) =>
            {
                if (generation != _brandHideGeneration || _closedCallbackRaised)
                    return;
                _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
                _brandCell.Opacity = BrandSettleOpacity;
            };
            _brandCell.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void ShowBrandSettled()
        {
            _brandHideGeneration++;
            _brandHiding = false;
            CancelBrandRevealTimer();
            _brandRow.BeginAnimation(HeightProperty, null);
            _brandRow.ClearValue(HeightProperty);
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            _brandCell.Opacity = BrandSettleOpacity;
            _brandRow.Visibility = Visibility.Visible;
            _brandRevealed = true;
        }

        private void HideBrand(bool immediate)
        {
            CancelBrandRevealTimer();
            if (immediate || !_motionEnabled() || !_brandRevealed)
            {
                ParkBrandRow();
                return;
            }

            _brandHiding = true;
            var generation = ++_brandHideGeneration;
            var fade = new DoubleAnimation(_brandCell.Opacity, 0, TimeSpan.FromMilliseconds(BrandHideDurationMs))
            {
                EasingFunction = EaseInQuad
            };
            fade.Completed += (_, __) =>
            {
                if (generation != _brandHideGeneration)
                    return;
                if (_detailsHiding)
                {
                    _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
                    _brandCell.Opacity = 0;
                    return;
                }
                ParkBrandRow();
            };
            _brandCell.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>
        /// In the 1-row Dynamic Island capsule, the brand row stays collapsed at rest so the resting pill
        /// stays symmetric and compact; deliberate hover fades in the wordmark when branding is on.
        /// </summary>
        private void ParkBrandRow()
        {
            _brandHideGeneration++;
            _brandHiding = false;
            _brandRevealed = false;
            CancelBrandRevealTimer();
            _brandRow.BeginAnimation(HeightProperty, null);
            _brandRow.ClearValue(HeightProperty);
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            _brandCell.Opacity = 0;
            _brandRow.Visibility = Visibility.Collapsed;
        }

        private void CancelBrandRevealTimer()
        {
            if (_brandRevealTimer == null)
                return;
            _brandRevealTimer.Stop();
            _brandRevealTimer = null;
        }

        private static Border CreateMiniDot(Brush brush)
        {
            return new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = brush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
        }

        private static TextBlock CreateMiniCountText(Brush brush)
        {
            var tb = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = brush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        private TextBlock AddDockCounter(Grid dockGrid, int column, Brush dotBrush, RollingToastNumber number, out Grid cell, out Border dot)
        {
            var group = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 1, 5, 1)
            };
            dot = new Border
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
            var label = new TextBlock
            {
                FontSize = 11.5,
                Foreground = _palette.TextSecondary,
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
                AnimateDockSlider(targetX, targetWidth, remainingMs, elasticStretch: false);
                return;
            }
            SettleDockSlider(targetX, targetWidth);
        }

        private int DockCount(int column) =>
            column == 0 ? _card.Succeeded : column == 1 ? _card.Failed : column == 2 ? _card.Images
            : column == ReportDockColumn ? _card.Reports : 0;

        private static bool MatchesDockColumn(ToastActivityEntry entry, int column) =>
            column == 0 ? entry.Success : column == 1 ? !entry.Success : column == 2 ? entry.IsCapture
            : column == ReportDockColumn ? entry.IsReport : true;

        /// <summary>The card's results for the activity list: all of them, or only the filtered column's (incrementally cached).</summary>
        internal IReadOnlyList<ToastActivityEntry> VisibleEntries()
        {
            var all = _card.RecentEntries;
            if (_filterColumn < 0)
                return all;
            if (_filteredReadOnly == null)
                _filteredReadOnly = _filteredBuffer.AsReadOnly();
            var canAppend = _filteredCacheColumn == _filterColumn
                && _filteredSource != null
                && all.Count >= _filteredSourceCount
                && (_filteredSourceCount == 0 || (all.Count > 0 && ReferenceEquals(all[0], _filteredSource[0])));
            if (!canAppend)
            {
                _filteredBuffer.Clear();
                _filteredSourceCount = 0;
                _filteredCacheColumn = _filterColumn;
            }
            for (var i = _filteredSourceCount; i < all.Count; i++)
            {
                var entry = all[i];
                if (MatchesDockColumn(entry, _filterColumn))
                    _filteredBuffer.Add(entry);
            }
            _filteredSource = all;
            _filteredSourceCount = all.Count;
            return _filteredReadOnly;
        }

        private void InvalidateFilterCache()
        {
            _filteredCacheColumn = -1;
            _filteredSource = null;
            _filteredSourceCount = 0;
            _filteredBuffer.Clear();
        }

        /// <summary>A click on a counter shows only that column's results; a second click shows all again.</summary>
        internal void ToggleDockFilter(int column)
        {
            if (_isClosing || _card.IsStatus || column < 0 || column >= DockColumnCount
                || (column != _filterColumn && DockCount(column) == 0))
                return;
            _filterColumn = _filterColumn == column ? -1 : column;
            InvalidateFilterCache();
            UpdateDockFilterState();
            MoveDockSlider(_filterColumn >= 0 ? _filterColumn : _eventDockColumn, IsVisible && _islandExpanded && _motionEnabled());
            if (!_detailsRevealed || _detailsHiding)
                return;
            var previousRows = Math.Min(ToastActivityPanel.VisibleEntryCount, _detailsPanel.Entries.Count);
            _detailsPanel.SetEntries(VisibleEntries());
            _detailsPanel.ScrollToLatest();
            var currentRows = Math.Min(ToastActivityPanel.VisibleEntryCount, _detailsPanel.Entries.Count);
            if (previousRows != currentRows)
                BeginDetailsReveal();
        }

        /// <summary>Counters with results take clicks; with a filter on, the other counters dim.</summary>
        private void UpdateDockFilterState()
        {
            for (var i = 0; i < DockColumnCount; i++)
            {
                var clickable = !_card.IsStatus && (DockCount(i) > 0 || i == _filterColumn);
                var cursor = clickable ? Cursors.Hand : null;
                if (_dockCells[i].Cursor != cursor) _dockCells[i].Cursor = cursor;
                var tip = clickable ? _card.FilterHint : null;
                if (!ReferenceEquals(_dockCells[i].ToolTip, tip)) _dockCells[i].ToolTip = tip;
                var opacity = _filterColumn < 0 || _filterColumn == i ? 1.0 : DockFilterDimOpacity;
                if (Math.Abs(_dockCells[i].Opacity - opacity) > 0.001) _dockCells[i].Opacity = opacity;
            }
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
            var travel = Math.Abs(targetX - _dockSliderShift.X);
            var alreadyMoving = _dockSliderAnimating;
            _dockSlideEndUtc = DateTime.UtcNow.AddMilliseconds(DockSlideMs);
            AnimateDockSlider(targetX, targetWidth, DockSlideMs, elasticStretch: !alreadyMoving && travel > 2.0);
        }

        private void AnimateDockSlider(double targetX, double targetWidth, double durationMs, bool elasticStretch)
        {
            _dockTargetX = targetX;
            _dockTargetWidth = targetWidth;
            _dockSliderAnimating = true;
            var generation = ++_dockSlideGeneration;
            var duration = TimeSpan.FromMilliseconds(durationMs);
            var slide = new DoubleAnimation(targetX, duration) { EasingFunction = EaseOutCubic };
            var resize = new DoubleAnimation(targetWidth, duration) { EasingFunction = EaseOutCubic };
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

            if (elasticStretch)
            {
                var stretchX = new DoubleAnimationUsingKeyFrames();
                stretchX.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
                stretchX.KeyFrames.Add(new EasingDoubleKeyFrame(1.07, KeyTime.FromPercent(0.40), EaseOutCubic));
                stretchX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), EaseOutCubic));
                stretchX.Duration = duration;

                var stretchY = new DoubleAnimationUsingKeyFrames();
                stretchY.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
                stretchY.KeyFrames.Add(new EasingDoubleKeyFrame(0.97, KeyTime.FromPercent(0.40), EaseOutCubic));
                stretchY.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), EaseOutCubic));
                stretchY.Duration = duration;

                _dockSliderScale.BeginAnimation(ScaleTransform.ScaleXProperty, stretchX);
                _dockSliderScale.BeginAnimation(ScaleTransform.ScaleYProperty, stretchY);
            }
        }

        private void SettleDockSlider(double offset, double width)
        {
            _dockSliderAnimating = false;
            _dockTargetX = offset;
            _dockTargetWidth = width;
            _dockSliderShift.BeginAnimation(TranslateTransform.XProperty, null);
            _dockSlider.BeginAnimation(WidthProperty, null);
            _dockSliderScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _dockSliderScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _dockSliderShift.X = offset;
            _dockSlider.Width = width;
            _dockSliderScale.ScaleX = 1;
            _dockSliderScale.ScaleY = 1;
        }

        /// <summary>
        /// Lightweight GlassSwap micro-interaction: pure transform + opacity rise on incoming tool titles
        /// with zero BlurEffect so typography stays ClearType razor sharp at every frame.
        /// </summary>
        private void PlayGlassSwap()
        {
            if (!_motionEnabled() || _closedCallbackRaised)
            {
                SettleGlassSwap();
                return;
            }
            var now = Stopwatch.GetTimestamp();
            var cooldownTicks = (long)(0.16 * Stopwatch.Frequency);
            if (_glassSwapRunning || (_glassSwapLastRequest != 0 && now - _glassSwapLastRequest < cooldownTicks))
                return;
            _glassSwapLastRequest = now;
            _glassSwapRunning = true;
            var generation = ++_glassSwapGeneration;
            _toolSwapTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _toolText.BeginAnimation(OpacityProperty, null);

            var duration = TimeSpan.FromMilliseconds(GlassSwapMs);
            var rise = new DoubleAnimation(4.0, 0.0, duration) { EasingFunction = EaseOutCubic };
            var fade = new DoubleAnimation(0.25, 1.0, duration) { EasingFunction = EaseOutCubic };
            rise.Completed += (_, __) =>
            {
                if (generation == _glassSwapGeneration && !_closedCallbackRaised)
                    SettleGlassSwap();
            };
            _toolSwapTransform.BeginAnimation(TranslateTransform.YProperty, rise);
            _toolText.BeginAnimation(OpacityProperty, fade);
        }

        private void SettleGlassSwap()
        {
            _glassSwapRunning = false;
            _toolSwapTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _toolText.BeginAnimation(OpacityProperty, null);
            _toolSwapTransform.Y = 0;
            _toolText.Opacity = 1;
        }

        /// <summary>
        /// Compact host-identity intro: when a new activity card opens (fresh or after auto-dismiss), briefly shows
        /// the host identity ("rvt-mcp 2027", without agent or PID) on the single compact line, then rolls it upward
        /// out of the clipped slot as the latest tool title glides in from below.
        /// </summary>
        private void StartHostIntro()
        {
            if (!_motionEnabled() || _card.IsStatus || _closedCallbackRaised || _isClosing || _dragPending || _islandExpanded)
            {
                FinishHostIntroImmediate();
                return;
            }
            var host = ExtractHostIdentity(_titleIdentityRun.Text);
            if (string.IsNullOrWhiteSpace(host))
            {
                FinishHostIntroImmediate();
                return;
            }

            CancelHostIntroTimer();
            var generation = ++_hostIntroGeneration;
            _glassSwapGeneration++;
            _hostIntroActive = true;
            _hostIntroRolling = false;

            _toolSwapTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _toolText.BeginAnimation(OpacityProperty, null);
            _introIdentityTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _introIdentityText.BeginAnimation(OpacityProperty, null);

            _introIdentityText.Text = host;
            _introIdentityText.Visibility = Visibility.Visible;
            _introIdentityText.Opacity = 1;
            _introIdentityTransform.Y = 0;
            _toolText.Opacity = 0;
            _toolSwapTransform.Y = HostIntroSlideDip;
            _toolSlot.ClipToBounds = true;

            var hold = HostIntroHoldForTests ?? TimeSpan.FromMilliseconds(HostIntroHoldMs);
            if (hold <= TimeSpan.Zero)
            {
                BeginHostIntroRoll(generation);
                return;
            }
            _hostIntroTimer = new DispatcherTimer { Interval = hold };
            _hostIntroTimer.Tick += (_, __) =>
            {
                CancelHostIntroTimer();
                if (generation == _hostIntroGeneration && _hostIntroActive && !_closedCallbackRaised && !_isClosing)
                    BeginHostIntroRoll(generation);
            };
            _hostIntroTimer.Start();
        }

        private void BeginHostIntroRoll(int generation)
        {
            if (generation != _hostIntroGeneration || !_hostIntroActive || _closedCallbackRaised || _isClosing)
                return;
            if (!_motionEnabled())
            {
                FinishHostIntroImmediate();
                return;
            }
            _hostIntroRolling = true;
            var duration = TimeSpan.FromMilliseconds(HostIntroRollMs);
            var exitFadeDuration = TimeSpan.FromMilliseconds(HostIntroRollMs - 50);

            var exitSlide = new DoubleAnimation(0, -HostIntroSlideDip, duration) { EasingFunction = EaseOutCubic };
            var exitFade = new DoubleAnimation(1, 0, exitFadeDuration) { EasingFunction = EaseOutCubic };
            var enterSlide = new DoubleAnimation(HostIntroSlideDip, 0, duration) { EasingFunction = EaseOutCubic };
            var enterFade = new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOutCubic };
            enterFade.Completed += (_, __) =>
            {
                if (generation == _hostIntroGeneration && !_closedCallbackRaised)
                    SettleHostIntro();
            };

            _introIdentityTransform.BeginAnimation(TranslateTransform.YProperty, exitSlide);
            _introIdentityText.BeginAnimation(OpacityProperty, exitFade);
            _toolSwapTransform.BeginAnimation(TranslateTransform.YProperty, enterSlide);
            _toolText.BeginAnimation(OpacityProperty, enterFade);
        }

        private void SettleHostIntro()
        {
            CancelHostIntroTimer();
            _hostIntroActive = false;
            _hostIntroRolling = false;
            _introIdentityTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _introIdentityText.BeginAnimation(OpacityProperty, null);
            _introIdentityTransform.Y = 0;
            _introIdentityText.Opacity = 0;
            _introIdentityText.Visibility = Visibility.Collapsed;
            _toolSlot.ClipToBounds = false;
            SettleGlassSwap();
        }

        private void FinishHostIntroImmediate()
        {
            _hostIntroGeneration++;
            if (!_hostIntroActive && !_hostIntroRolling && _hostIntroTimer == null
                && _introIdentityText.Visibility == Visibility.Collapsed)
                return;
            SettleHostIntro();
        }

        private void CancelHostIntroTimer()
        {
            _hostIntroTimer?.Stop();
            _hostIntroTimer = null;
        }

        /// <summary>
        /// GlassDraw micro-interaction: self-draws the vector checkmark or cross inside the frosted status orb.
        /// </summary>
        private void PlayGlassDraw()
        {
            if (!_motionEnabled() || _closedCallbackRaised)
            {
                SettleGlassDraw();
                return;
            }
            var generation = ++_iconDrawGeneration;
            _iconPath.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            _iconPath.StrokeDashOffset = GlassDrawDashLength;
            var draw = new DoubleAnimation(GlassDrawDashLength, 0.0, TimeSpan.FromMilliseconds(GlassDrawMs))
            {
                EasingFunction = EaseOutCubic
            };
            draw.Completed += (_, __) =>
            {
                if (generation == _iconDrawGeneration && !_closedCallbackRaised)
                    SettleGlassDraw();
            };
            _iconPath.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);
        }

        private void SettleGlassDraw()
        {
            _iconPath.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            _iconPath.StrokeDashOffset = 0;
        }

        private static int EventFeedbackRank(ToastEventKind kind) =>
            kind == ToastEventKind.Error ? 2 : kind == ToastEventKind.Report ? 1 : 0;

        /// <summary>
        /// Calm, coalesced 0-shader optical feedback: 4-colour orb ripple + subtle orb pop + GlassDraw.
        /// Bursts of equal/lower rank coalesce without restarting clocks; higher-rank events (Error &gt; Report &gt; Success/Capture)
        /// take over immediately and always show even inside the burst cooldown. Never shakes or blurs.
        /// </summary>
        private void PlayEventFeedback(ToastEventKind kind, bool skipGlassDraw = false)
        {
            var now = Stopwatch.GetTimestamp();
            var gap = EventFeedbackIdleGapForTests ?? DefaultEventFeedbackIdleGap;
            var idle = _orbFeedbackLastRequest == 0
                || now - _orbFeedbackLastRequest >= (long)(gap.TotalSeconds * Stopwatch.Frequency);
            _orbFeedbackLastRequest = now;

            if (!_motionEnabled() || _closedCallbackRaised || _dragPending)
            {
                _orbEffectGeneration++;
                SettleOrbFeedback();
                return;
            }

            var rank = EventFeedbackRank(kind);
            var skip = _orbFeedbackRunning ? rank <= EventFeedbackRank(_orbFeedbackKind) : !idle && rank == 0;
            if (skip)
                return;

            var orbGen = ++_orbEffectGeneration;
            _orbFeedbackRunning = true;
            _orbFeedbackKind = kind;
            _orbPulseRing.BorderBrush = McpToastTheme.OrbRippleBrush(_palette, kind);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseRing.BeginAnimation(OpacityProperty, null);
            _orbPulseScale.ScaleX = _orbPulseScale.ScaleY = 0.92;
            _orbPulseRing.Opacity = 0.72;

            var rippleDuration = TimeSpan.FromMilliseconds(OrbRippleMs);
            var expand = new DoubleAnimation(0.92, 1.50, rippleDuration) { EasingFunction = EaseOutCubic };
            var fadeRing = new DoubleAnimation(0.72, 0, rippleDuration) { EasingFunction = EaseOutCubic };
            fadeRing.Completed += (_, __) =>
            {
                if (orbGen == _orbEffectGeneration && !_closedCallbackRaised)
                    SettleOrbFeedback();
            };
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, expand);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, expand);
            _orbPulseRing.BeginAnimation(OpacityProperty, fadeRing);

            var pop = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(OrbPopMs))
            {
                EasingFunction = EaseOutBack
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
            if (!skipGlassDraw)
                PlayGlassDraw();
        }

        private void SettleOrbFeedback()
        {
            _orbFeedbackRunning = false;
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseRing.BeginAnimation(OpacityProperty, null);
            _orbScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseScale.ScaleX = _orbPulseScale.ScaleY = 1;
            _orbPulseRing.Opacity = 0;
            _orbScale.ScaleX = _orbScale.ScaleY = 1;
        }

        private static Geometry ParseFrozenGeometry(string pathData)
        {
            var geometry = Geometry.Parse(pathData);
            geometry.Freeze();
            return geometry;
        }

        private static T FreezeEase<T>(T ease) where T : Freezable
        {
            ease.Freeze();
            return ease;
        }

        private static string InitPidSuffix()
        {
            using (var process = Process.GetCurrentProcess())
                return " · PID " + process.Id;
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
            UpdateThumbnailInteractivity();
            CancelHostIntroTimer();
            CancelDetailsRevealTimer();
            CancelDetailsHideTimer();
            var duration = TimeSpan.FromMilliseconds(160);
            CancelHeaderDrag();
            _slideTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(_slideTransform.X, _alignRight ? 16 : -16, duration) { EasingFunction = EaseInQuad });
            var fade = new DoubleAnimation(Opacity, 0, duration) { EasingFunction = EaseInQuad };
            fade.Completed += (_, __) =>
            {
                try { Close(); }
                finally { NotifyClosed(); }
            };
            BeginAnimation(OpacityProperty, fade);
        }

        private void BindCard()
        {
            // Keep only the live text bindings wired to _card; immutable status visibilities and
            // locale-only labels are applied directly so OnPropertyChanged(string.Empty) does not
            // re-evaluate 15 reflection bindings on every tool result.
            Bind(_toolText, TextBlock.TextProperty, nameof(ToastCardViewModel.Title));
            Bind(_bodyText, TextBlock.TextProperty, nameof(ToastCardViewModel.Body));
            Bind(_iconText, TextBlock.TextProperty, nameof(ToastCardViewModel.Icon));
            _counterRow.Visibility = _card.ShowCounters ? Visibility.Visible : Visibility.Collapsed;
            _miniPill.Visibility = _card.ShowCounters ? Visibility.Visible : Visibility.Collapsed;
            _miniStatusPill.Visibility = _card.IsStatus ? Visibility.Visible : Visibility.Collapsed;
            _bodyText.Visibility = _card.IsStatus ? Visibility.Visible : Visibility.Collapsed;
            ApplyLocalizedChrome();
        }

        private void ApplyLocalizedChrome()
        {
            _thumbnailHost.ToolTip = _card.OpenImageLabel;
            _successLabel.Text = _card.SuccessLabel;
            _failedLabel.Text = _card.FailedLabel;
            _captureLabel.Text = _card.CaptureLabel;
            _reportLabel.Text = _card.ReportLabel;
            System.Windows.Automation.AutomationProperties.SetName(_counterRow, _card.CounterAutomationText);
        }

        private void Bind(FrameworkElement element, DependencyProperty property, string name) =>
            element.SetBinding(property, new Binding(name) { Source = _card, Mode = BindingMode.OneWay });

        private void RenderCard(bool preserveSnapshot = false)
        {
            if (!_hasRenderedSnapshot || _card.LatestSuccess != _lastLatestSuccess)
            {
                var iconBrush = _card.LatestSuccess ? _palette.Success : _palette.Error;
                _iconText.Foreground = iconBrush;
                _iconPath.Stroke = iconBrush;
                _iconPath.Data = _card.LatestSuccess ? SuccessIconGeometry : FailureIconGeometry;
            }

            var dragging = _dragPending;
            var animate = !preserveSnapshot && !dragging && IsVisible && _motionEnabled();
            var isLiveUpdate = _hasRenderedSnapshot && !preserveSnapshot;
            var failedIncreased = isLiveUpdate && _card.Failed > _lastFailed;
            var imagesIncreased = isLiveUpdate && _card.Images > _lastImages;
            var succeededIncreased = isLiveUpdate && _card.Succeeded > _lastSucceeded;
            var reportsIncreased = isLiveUpdate && _card.Reports > _lastReports;
            var titleChanged = isLiveUpdate && !string.Equals(_card.Title, _lastRenderedTitle, StringComparison.Ordinal);

            if (!ReferenceEquals(_toolText.ToolTip, _card.ToolTip))
                _toolText.ToolTip = _card.ToolTip;

            if (_card.IsStatus)
            {
                if (!ReferenceEquals(_bodyText.ToolTip, _card.Body))
                    _bodyText.ToolTip = _card.Body;
                HideDetails(immediate: true);
                if (dragging)
                {
                    if (_requestedThumbnailPath != null || _displayedThumbnailPath != null)
                        _thumbnailDeferredDuringDrag = true;
                }
                else
                {
                    ApplyThumbnail(null, animate);
                }
            }
            else
            {
                if (!_hasRenderedSnapshot || _card.Succeeded != _lastSucceeded)
                {
                    _miniSuccessText.Text = _card.Succeeded.ToString();
                    _miniSuccessText.Foreground = _card.Succeeded > 0 ? _palette.Text : _palette.TextSecondary;
                }
                if (!_hasRenderedSnapshot || _card.Failed != _lastFailed)
                {
                    _miniFailText.Text = _card.Failed.ToString();
                    _miniFailText.Foreground = _card.Failed > 0 ? _palette.Error : _palette.TextSecondary;
                }
                if (!_hasRenderedSnapshot || _card.Images != _lastImages)
                {
                    _miniCaptureText.Text = _card.Images.ToString();
                    _miniCaptureText.Foreground = _card.Images > 0 ? _palette.Text : _palette.TextSecondary;
                }
                if (!_hasRenderedSnapshot || _card.Reports != _lastReports)
                {
                    _miniReportText.Text = _card.Reports.ToString();
                    _miniReportGroup.Visibility = _card.Reports > 0 ? Visibility.Visible : Visibility.Collapsed;
                }

                if (!_hasRenderedSnapshot)
                    _eventDockColumn = _card.Failed > 0 ? 1 : _card.Reports > 0 ? ReportDockColumn
                        : (_card.Images > 0 && _card.Succeeded == 0 ? 2 : 0);
                else if (failedIncreased)
                    _eventDockColumn = 1;
                else if (reportsIncreased)
                    _eventDockColumn = ReportDockColumn;
                else if (imagesIncreased)
                    _eventDockColumn = 2;
                else if (succeededIncreased)
                    _eventDockColumn = 0;

                // Never animate or touch hidden dock visuals while collapsed in the 1-row resting pill.
                var animateDock = animate && _islandExpanded;
                var deferDock = !_islandExpanded;
                if (_islandExpanded || !_hasRenderedSnapshot)
                    MoveDockSlider(_filterColumn >= 0 ? _filterColumn : _eventDockColumn, animateDock);
                _successCount.SetValue(_card.Succeeded, _palette.Text, animateDock, deferVisual: deferDock);
                _failedCount.SetValue(_card.Failed, _card.Failed > 0 ? _palette.Error : _palette.TextSecondary, animateDock, deferVisual: deferDock);
                _captureCount.SetValue(_card.Images, _palette.Text, animateDock, deferVisual: deferDock);
                _reportCount.SetValue(_card.Reports, _palette.Text, animateDock, deferVisual: deferDock);
                if (_islandExpanded || !_hasRenderedSnapshot)
                    System.Windows.Automation.AutomationProperties.SetName(_counterRow, _card.CounterAutomationText);
                if (_detailsRevealed && !_isClosing && !dragging)
                {
                    var previousRows = Math.Min(ToastActivityPanel.VisibleEntryCount, _detailsPanel.Entries.Count);
                    _detailsPanel.UpdateEntries(VisibleEntries());
                    var currentRows = Math.Min(ToastActivityPanel.VisibleEntryCount, _detailsPanel.Entries.Count);
                    if (previousRows != currentRows && !_detailsHiding) BeginDetailsReveal();
                }
                if (!dragging && _brandPointerOver && _brandPointerMoved) ScheduleDetailsReveal();
                if (dragging)
                {
                    if (!string.Equals(_card.ThumbnailPath, _requestedThumbnailPath, StringComparison.Ordinal))
                        _thumbnailDeferredDuringDrag = true;
                }
                else
                {
                    ApplyThumbnail(_card.ThumbnailPath, animate);
                }
            }

            if (_hostIntroActive)
            {
                if (!animate)
                    FinishHostIntroImmediate();
            }
            else if (titleChanged && animate)
                PlayGlassSwap();

            var anyCounterIncreased = failedIncreased || imagesIncreased || succeededIncreased || reportsIncreased;
            if (isLiveUpdate && animate && anyCounterIncreased)
                PlayEventFeedback(failedIncreased ? ToastEventKind.Error
                    : reportsIncreased ? ToastEventKind.Report
                    : imagesIncreased ? ToastEventKind.Capture : ToastEventKind.Success);
            else if (isLiveUpdate && animate && _card.LatestSuccess != _lastLatestSuccess)
                PlayGlassDraw();

            var countsChanged = !_hasRenderedSnapshot || anyCounterIncreased || preserveSnapshot;
            _hasRenderedSnapshot = true;
            _lastSucceeded = _card.Succeeded;
            _lastFailed = _card.Failed;
            _lastImages = _card.Images;
            _lastReports = _card.Reports;
            _lastLatestSuccess = _card.LatestSuccess;
            if (_islandExpanded || countsChanged)
                UpdateDockFilterState();
            _lastRenderedTitle = _card.Title;
        }

        private void ApplyThumbnail(string path, bool animate)
        {
            if (string.Equals(path, _requestedThumbnailPath, StringComparison.Ordinal))
                return;
            _requestedThumbnailPath = path;
            var loadGen = ++_thumbnailLoadGeneration;

            if (string.IsNullOrWhiteSpace(path))
            {
                HideThumbnail(animate);
                return;
            }

            // Always validate, read, and decode off Revit's UI thread — including initial card creation
            // and reduced-motion / Remote Desktop instant mode. Motion preference only controls visual animation.
            var loader = ThumbnailLoaderForTests ?? LoadThumbnail;
            Task.Run(() => loader(path)).ContinueWith(task =>
            {
                var bitmap = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                try
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                    {
                        if (loadGen != _thumbnailLoadGeneration || _closedCallbackRaised || _isClosing)
                            return;
                        if (_dragPending)
                        {
                            _requestedThumbnailPath = _displayedThumbnailPath;
                            _thumbnailDeferredDuringDrag = true;
                            return;
                        }
                        ApplyLoadedThumbnail(path, bitmap, animate: IsVisible && _motionEnabled());
                    }));
                }
                catch { }
            }, TaskScheduler.Default);
        }

        private void ApplyLoadedThumbnail(string path, BitmapSource bitmap, bool animate)
        {
            if (bitmap == null)
                HideThumbnail(animate);
            else if (_thumbnailShown)
                SwapThumbnail(path, bitmap, animate);
            else
                RevealThumbnail(path, bitmap, animate);
        }

        internal static BitmapSource LoadThumbnail(string path)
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
                    bitmap.DecodePixelWidth = 480;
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

        private Border CreateThumbnailFrame(Image image)
        {
            var frame = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = _palette.HairlineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                SnapsToDevicePixels = true,
                Child = image
            };
            image.SizeChanged += OnThumbnailImageSizeChanged;
            return frame;
        }

        private static void OnThumbnailImageSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Image image && e.NewSize.Width > 0 && e.NewSize.Height > 0)
            {
                var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 7, 7);
                clip.Freeze();
                image.Clip = clip;
            }
        }

        private void UpdateThumbnailInteractivity()
        {
            _thumbnailHost.Cursor = IsThumbnailClickable ? Cursors.Hand : null;
        }

        private void RevealThumbnail(string path, BitmapSource bitmap, bool animate)
        {
            PrepareExpansion?.Invoke(ThumbnailRowHeight);
            var generation = ++_thumbnailStateGeneration;
            _thumbnailShown = true;
            _thumbnailSwapping = false;
            _displayedThumbnailPath = path;
            UpdateThumbnailInteractivity();
            UpdateCornerRadii();
            _thumbnailSwapGeneration++;
            _thumbnailBackFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailBackFrame.Visibility = Visibility.Collapsed;
            _thumbnailBackFrame.Opacity = 1;
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.Source = null;
            _thumbnailImageFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailImageFrame.Opacity = 1;
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.Opacity = 1;
            _thumbnailImage.Source = bitmap;

            var fromThumb = _thumbnailRow.Visibility == Visibility.Visible ? _thumbnailRow.Height : 0;
            _thumbnailRow.BeginAnimation(HeightProperty, null);
            _thumbnailRow.Height = ThumbnailRowHeight;
            _thumbnailRow.Visibility = Visibility.Visible;

            if (!animate || !IsVisible)
            {
                SettleThumbnailOpen();
                return;
            }

            var targetWindowHeight = MeasureCardStackTargetHeight(_thumbnailRow);
            _thumbnailHeightAnimating = true;
            LockWindowHeightForMorph(targetWindowHeight);

            var duration = TimeSpan.FromMilliseconds(ThumbnailOpenMs);
            _thumbnailHost.Opacity = 0;
            var openRow = new DoubleAnimation(fromThumb, ThumbnailRowHeight, duration) { EasingFunction = EaseOutCubic };
            openRow.Completed += (_, __) =>
            {
                if (generation == _thumbnailStateGeneration)
                    SettleThumbnailOpen();
            };
            _thumbnailRow.BeginAnimation(HeightProperty, openRow);
            _thumbnailHost.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOutCubic });
        }

        private void SettleThumbnailOpen()
        {
            _thumbnailRow.BeginAnimation(HeightProperty, null);
            _thumbnailHost.BeginAnimation(OpacityProperty, null);
            _thumbnailRow.Height = ThumbnailRowHeight;
            _thumbnailHost.Opacity = 1;
            _thumbnailHeightAnimating = false;
            TryReleaseWindowHeightLock();
        }

        private void SwapThumbnail(string path, BitmapSource bitmap, bool animate)
        {
            var generation = ++_thumbnailSwapGeneration;
            _displayedThumbnailPath = path;
            _thumbnailBackFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.Source = _thumbnailImage.Source;
            _thumbnailBack.Opacity = 1;
            _thumbnailBackFrame.Opacity = 1;
            _thumbnailBackFrame.Visibility = _thumbnailBack.Source != null ? Visibility.Visible : Visibility.Collapsed;
            _thumbnailImageFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.Source = bitmap;
            _thumbnailImage.Opacity = 1;

            if (!animate)
            {
                SettleThumbnailSwap();
                return;
            }

            // Lock clicks during the 180 ms cross-fade so the user never triggers an ambiguous image open.
            _thumbnailSwapping = true;
            UpdateThumbnailInteractivity();

            _thumbnailImageFrame.Opacity = 0;
            var duration = TimeSpan.FromMilliseconds(ThumbnailFadeMs);
            var incoming = new DoubleAnimation(0, 1, duration)
            {
                EasingFunction = EaseInOutSine
            };
            incoming.Completed += (_, __) =>
            {
                if (generation == _thumbnailSwapGeneration)
                    SettleThumbnailSwap();
            };
            _thumbnailImageFrame.BeginAnimation(OpacityProperty, incoming);
            _thumbnailBackFrame.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, duration)
                {
                    EasingFunction = EaseInQuad
                });
        }

        private void SettleThumbnailSwap()
        {
            _thumbnailSwapping = false;
            _thumbnailImageFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailBackFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailImageFrame.Opacity = 1;
            _thumbnailBackFrame.Opacity = 1;
            _thumbnailBackFrame.Visibility = Visibility.Collapsed;
            _thumbnailImage.Opacity = 1;
            _thumbnailBack.Opacity = 1;
            _thumbnailBack.Source = null;
            UpdateThumbnailInteractivity();
        }

        private void HideThumbnail(bool animate)
        {
            _displayedThumbnailPath = null;
            _thumbnailSwapping = false;
            if (!_thumbnailShown)
            {
                UpdateThumbnailInteractivity();
                return;
            }
            _thumbnailShown = false;
            UpdateThumbnailInteractivity();
            var generation = ++_thumbnailStateGeneration;

            if (!animate || !IsVisible)
            {
                CollapseThumbnail();
                return;
            }

            var fromThumb = _thumbnailRow.Height;
            _thumbnailHeightAnimating = true;
            LockWindowHeightForMorph(ActualHeight);

            var duration = TimeSpan.FromMilliseconds(ThumbnailCloseMs);
            var fadeDuration = TimeSpan.FromMilliseconds(Math.Max(70, ThumbnailCloseMs - 40));
            var closeRow = new DoubleAnimation(fromThumb, 0, duration) { EasingFunction = EaseInOutCubic };
            closeRow.Completed += (_, __) =>
            {
                if (generation == _thumbnailStateGeneration)
                    CollapseThumbnail();
            };
            _thumbnailRow.BeginAnimation(HeightProperty, closeRow);
            _thumbnailHost.BeginAnimation(OpacityProperty,
                new DoubleAnimation(_thumbnailHost.Opacity, 0, fadeDuration) { EasingFunction = EaseInQuad });
        }

        private void CollapseThumbnail()
        {
            _thumbnailSwapGeneration++;
            _displayedThumbnailPath = null;
            _thumbnailSwapping = false;
            _thumbnailRow.BeginAnimation(HeightProperty, null);
            _thumbnailHost.BeginAnimation(OpacityProperty, null);
            _thumbnailImageFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailBackFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailImage.BeginAnimation(OpacityProperty, null);
            _thumbnailBack.BeginAnimation(OpacityProperty, null);
            _thumbnailRow.Height = 0;
            _thumbnailRow.Visibility = Visibility.Collapsed;
            _thumbnailHost.Opacity = 1;
            _thumbnailImageFrame.Opacity = 1;
            _thumbnailBackFrame.Opacity = 1;
            _thumbnailBackFrame.Visibility = Visibility.Collapsed;
            _thumbnailImage.Opacity = 1;
            _thumbnailBack.Opacity = 1;
            _thumbnailImage.Source = null;
            _thumbnailBack.Source = null;
            UpdateThumbnailInteractivity();
            UpdateCornerRadii();
            _thumbnailHeightAnimating = false;
            TryReleaseWindowHeightLock();
        }

        private void OpenThumbnail()
        {
            if (!IsThumbnailClickable)
                return;
            var path = _displayedThumbnailPath;
            if (!ToastContentBuilder.IsSafeImagePath(path))
                return;

            var testHandler = ThumbnailOpenHandlerForTests;
            if (testHandler != null)
            {
                testHandler(path);
            }
            else
            {
                try
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                catch
                {
                    // Best-effort — the card still dismisses.
                }
            }
            _card.DismissCommand.Execute(null);
        }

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
            _root.PreviewMouseLeftButtonDown -= OnHeaderMouseDown;
            PreviewMouseMove -= OnDragMouseMove;
            PreviewMouseLeftButtonUp -= OnDragMouseUp;
            LostMouseCapture -= OnDragCaptureLost;
            PrepareExpansion = null;
            DragStarted = null;
            ConstrainDrag = null;
            ConstrainDragPixels = null;
            DragCompleted = null;
            DragEnded = null;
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
            _dockSliderScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _dockSliderScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _glassSwapGeneration++;
            FinishHostIntroImmediate();
            SettleGlassSwap();
            _iconDrawGeneration++;
            SettleGlassDraw();
            _orbEffectGeneration++;
            SettleOrbFeedback();
            _detailsRow.MouseLeftButtonUp -= _detailsUpHandler;
            _detailsPanel.ReportOpened -= _reportOpenedHandler;
            _dockExpandRow.MouseLeftButtonUp -= _dockUpHandler;
            for (var i = 0; i < DockColumnCount; i++)
                _dockCells[i].MouseLeftButtonUp -= _dockCellUpHandlers[i];
            if (_snoozeUpHandler != null) _snoozeButton.MouseLeftButtonUp -= _snoozeUpHandler;
            if (_snoozeEnterHandler != null) _snoozeButton.MouseEnter -= _snoozeEnterHandler;
            if (_snoozeLeaveHandler != null) _snoozeButton.MouseLeave -= _snoozeLeaveHandler;
            if (_settingsUpHandler != null) _settingsButton.MouseLeftButtonUp -= _settingsUpHandler;
            if (_settingsEnterHandler != null) _settingsButton.MouseEnter -= _settingsEnterHandler;
            if (_settingsLeaveHandler != null) _settingsButton.MouseLeave -= _settingsLeaveHandler;
            _openSettings = null;
            HideDetails(immediate: true);
            _detailsPanel.SetEntries(Array.AsReadOnly(new ToastActivityEntry[0]));
            foreach (var element in new FrameworkElement[] { _titleText, _toolText, _bodyText, _iconText, _successLabel, _failedLabel, _captureLabel, _reportLabel, _counterRow, _miniPill, _miniStatusPill, _thumbnailHost })
                BindingOperations.ClearAllBindings(element);
            DataContext = null;
            _card.Dispose();
            _thumbnailHost.MouseLeftButtonUp -= _thumbnailUpHandler;
            _thumbnailImage.SizeChanged -= OnThumbnailImageSizeChanged;
            _thumbnailBack.SizeChanged -= OnThumbnailImageSizeChanged;
            _thumbnailLoadGeneration++;
            _thumbnailStateGeneration++;
            _thumbnailSwapGeneration++;
            _requestedThumbnailPath = null;
            _displayedThumbnailPath = null;
            _thumbnailSwapping = false;
            UpdateThumbnailInteractivity();
            _thumbnailRow.BeginAnimation(HeightProperty, null);
            _thumbnailHost.BeginAnimation(OpacityProperty, null);
            _thumbnailImageFrame.BeginAnimation(OpacityProperty, null);
            _thumbnailBackFrame.BeginAnimation(OpacityProperty, null);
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
            _brandRow.BeginAnimation(HeightProperty, null);
            _brandCell.BeginAnimation(UIElement.OpacityProperty, null);
            _detailsHeightAnimating = false;
            _thumbnailHeightAnimating = false;
            _windowHeightLocked = false;
            _windowHost.MinHeight = 0;
            SourceInitialized -= _sourceInitializedHandler;
            Closed -= _closedHandler;

            BeginAnimation(OpacityProperty, null);
            _slideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            _successCount.StopAnimation();
            _failedCount.StopAnimation();
            _captureCount.StopAnimation();
            _reportCount.StopAnimation();
            InvalidateFilterCache();
            _activityClosed = null;
            _activityPointerEntered = null;
            _activityPointerLeft = null;
        }

        private void HandlePointerLeft(bool notifyHost)
        {
            if (notifyHost)
                _activityPointerLeft?.Invoke(CardId);
            _brandPointerOver = false;
            _brandPointerMoved = false;
            if (_islandExpanded || _detailsRevealed)
            {
                // Keep brand/PID/details synchronized so collapse triggers one single HWND resize.
                ScheduleDetailsHide();
            }
            else
            {
                CancelDetailsRevealTimer();
                HideBrand(immediate: false);
                HidePid(immediate: false);
            }
        }

        /// <summary>
        /// Self-healing safety net called on manager ticks: if Win32 dropped WM_MOUSELEAVE (for example
        /// across a ToolTip popup or non-activating layered HWND boundary) while the physical cursor has
        /// already left the visible glass card, collapse back to compact cleanly.
        /// </summary>
        internal void ReconcilePointerOutside(bool forceForTests = false)
        {
            if (_dragPending || _isClosing || _closedCallbackRaised || !IsVisible)
                return;
            if (!forceForTests && !_usesNativeCursor)
                return;
            if (!_brandPointerOver && !_brandPointerMoved
                && !_islandExpanded && !_detailsRevealed && !_brandRevealed && !_pidShown)
                return;
            if (!_brandPointerOver && !_brandPointerMoved && (_detailsHideTimer != null || _detailsHiding))
                return;
            var cursorPx = _cursorPosition();
            if (!IsCursorPointValid(cursorPx) || IsScreenPointInsideCard(cursorPx))
                return;
            _hasPointerPosition = true;
            _lastPointerX = (int)cursorPx.X;
            _lastPointerY = (int)cursorPx.Y;
            HandlePointerLeft(notifyHost: _brandPointerMoved || _brandPointerOver);
        }

        private bool IsScreenPointInsideCard(Point cursorPx)
        {
            if (_root == null || _root.ActualWidth <= 0 || _root.ActualHeight <= 0)
                return IsMouseOver;
            try
            {
                var topLeft = _root.PointToScreen(new Point(0, 0));
                var bottomRight = _root.PointToScreen(new Point(_root.ActualWidth, _root.ActualHeight));
                const double tolerancePx = 2.0;
                return cursorPx.X >= topLeft.X - tolerancePx
                    && cursorPx.X <= bottomRight.X + tolerancePx
                    && cursorPx.Y >= topLeft.Y - tolerancePx
                    && cursorPx.Y <= bottomRight.Y + tolerancePx;
            }
            catch
            {
                return IsMouseOver;
            }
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
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }
    }
}
