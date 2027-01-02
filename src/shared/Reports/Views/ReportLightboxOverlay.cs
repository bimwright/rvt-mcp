using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Views;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>
    /// Full-window Lightbox overlay mounted in <see cref="ReportsWindow"/>'s root grid (BW-REPORT-002 RV-UI-01, RV-PRF-01/02).
    /// Retains at most 1 decoded full-resolution <see cref="BitmapSource"/> and sets
    /// <see cref="Image.Source"/> to null immediately on close or window hide.
    /// </summary>
    internal sealed class ReportLightboxOverlay : Grid, IDisposable
    {
        private static readonly SolidColorBrush BackdropBrush = ReportsStyles.Brush(0xCC0B111E);

        private readonly ReportsViewModel _vm;
        private ReportsPalette _palette;
        private readonly Border _backdrop;
        private readonly Border _card;
        private readonly Border _headerBorder;
        private readonly Border _footerBorder;
        private readonly Border _viewport;
        private readonly Border _kindBadge;
        private readonly TextBlock _kindBadgeText;
        private readonly TextBlock _captionText;
        private readonly TextBlock _viewNameText;
        private readonly TextBlock _counterText;
        private readonly TextBlock _statusText;
        private readonly Image _image;
        private readonly Button _prevButton;
        private readonly Button _nextButton;
        private readonly Button _openExternalButton;
        private readonly Button _closeButton;
        private CancellationTokenSource _cts;
        private long _generation;
        private long _openSession;
        private int _pendingDecodes;
        private bool _shownOpen;
        private ReportAttachmentViewModel _shownAttachment;
        private string _shownPath;
        private IInputElement _previousFocus;
        private volatile bool _disposed;

        public ReportLightboxOverlay(ReportsViewModel viewModel, ReportsPalette palette = null)
        {
            _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _palette = palette ?? ReportsPalette.Light;

            Tag = "ReportLightboxOverlay";
            Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(this, L.T("reports.lightbox.label"));

            _backdrop = new Border
            {
                Background = BackdropBrush,
                Tag = "LightboxBackdrop"
            };
            _backdrop.MouseLeftButtonDown += OnBackdropMouseDown;

            _captionText = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            _kindBadgeText = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold };
            _kindBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = _kindBadgeText
            };
            _viewNameText = new TextBlock
            {
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
                Visibility = Visibility.Collapsed
            };

            var titleLine = new DockPanel();
            DockPanel.SetDock(_kindBadge, Dock.Right);
            titleLine.Children.Add(_kindBadge);
            titleLine.Children.Add(_captionText);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(titleLine);
            titleStack.Children.Add(_viewNameText);

            _counterText = new TextBlock
            {
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 10, 0)
            };
            _closeButton = new Button
            {
                Content = "\uE711",
                Command = _vm.LightboxCloseCommand,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = "LightboxCloseButton"
            };

            var headerRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headerRight.Children.Add(_counterText);
            headerRight.Children.Add(_closeButton);

            var headerRow = new DockPanel();
            DockPanel.SetDock(headerRight, Dock.Right);
            headerRow.Children.Add(headerRight);
            headerRow.Children.Add(titleStack);

            _headerBorder = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 8, 10, 8),
                Child = headerRow
            };
            DockPanel.SetDock(_headerBorder, Dock.Top);

            _prevButton = new Button
            {
                Content = "\uE76B",
                Command = _vm.LightboxPrevCommand,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = "LightboxPrevButton"
            };
            _nextButton = new Button
            {
                Content = "\uE76C",
                Command = _vm.LightboxNextCommand,
                Tag = "LightboxNextButton"
            };
            var navButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            navButtons.Children.Add(_prevButton);
            navButtons.Children.Add(_nextButton);

            _openExternalButton = new Button
            {
                VerticalAlignment = VerticalAlignment.Center,
                Tag = "LightboxOpenExternalButton"
            };
            var footerRow = new DockPanel();
            DockPanel.SetDock(_openExternalButton, Dock.Right);
            footerRow.Children.Add(_openExternalButton);
            footerRow.Children.Add(navButtons);

            _footerBorder = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 8, 12, 8),
                Child = footerRow
            };
            DockPanel.SetDock(_footerBorder, Dock.Bottom);

            _image = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };
            // Static Lightbox preview uses HighQuality scaling (BW-REPORT-002 RV-PRF-01).
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

            _statusText = new TextBlock
            {
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(20),
                Visibility = Visibility.Collapsed,
                Tag = "LightboxStatusText"
            };

            var stage = new Grid { ClipToBounds = true };
            stage.Children.Add(_image);
            stage.Children.Add(_statusText);

            _viewport = new Border
            {
                Margin = new Thickness(12),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Child = stage
            };

            var layout = new DockPanel();
            layout.Children.Add(_headerBorder);
            layout.Children.Add(_footerBorder);
            layout.Children.Add(_viewport);

            _card = new Border
            {
                Margin = new Thickness(24, 16, 24, 16),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Child = layout
            };
            _card.MouseLeftButtonDown += (s, e) => e.Handled = true;
            KeyboardNavigation.SetTabNavigation(_card, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(_card, KeyboardNavigationMode.Contained);

            Children.Add(_backdrop);
            Children.Add(_card);

            ApplyPalette(_palette);
            ApplyLocalization();
            _vm.PropertyChanged += OnViewModelChanged;
            SyncState();
        }

        internal Image PreviewImage => _image;
        internal TextBlock CaptionText => _captionText;
        internal TextBlock ViewNameText => _viewNameText;
        internal TextBlock CounterText => _counterText;
        internal TextBlock StatusMessageText => _statusText;
        internal Button PrevButton => _prevButton;
        internal Button NextButton => _nextButton;
        internal Button OpenExternalButton => _openExternalButton;
        internal Button CloseButton => _closeButton;
        internal Border Backdrop => _backdrop;
        internal Border Card => _card;
        internal bool HasPendingDecode => Volatile.Read(ref _pendingDecodes) > 0;

        public void ApplyPalette(ReportsPalette palette)
        {
            _palette = palette ?? ReportsPalette.Light;
            var dict = ReportsStyles.DictionaryFor(_palette);
            var iconStyle = (Style)dict[BimwrightStyles.IconButtonKey];
            var toolbarStyle = (Style)dict[BimwrightStyles.ToolbarButtonKey];

            _card.Background = _palette.Surface;
            _card.BorderBrush = _palette.BorderStrongBrush;
            _card.Effect = (RenderCapability.Tier >> 16) > 0
                ? new DropShadowEffect
                {
                    Color = _palette.ShadowColor,
                    Direction = 270,
                    ShadowDepth = 4,
                    BlurRadius = 18,
                    Opacity = _palette.ShadowOpacity
                }
                : null;
            _headerBorder.Background = _palette.Header;
            _headerBorder.BorderBrush = _palette.BorderBrush;
            _footerBorder.Background = _palette.Header;
            _footerBorder.BorderBrush = _palette.BorderBrush;
            _viewport.Background = _palette.CodeBackground;
            _viewport.BorderBrush = _palette.BorderBrush;

            _captionText.Foreground = _palette.Text;
            _viewNameText.Foreground = _palette.TextSecondary;
            _counterText.Foreground = _palette.TextSecondary;
            _statusText.Foreground = _palette.TextSecondary;
            _kindBadge.Background = _palette.PrimarySoft;
            _kindBadge.BorderBrush = _palette.PrimaryBorder;
            _kindBadgeText.Foreground = _palette.PrimaryHover;

            _prevButton.Style = iconStyle;
            _nextButton.Style = iconStyle;
            _closeButton.Style = iconStyle;
            _openExternalButton.Style = toolbarStyle;
        }

        public void ApplyLocalization()
        {
            AutomationProperties.SetName(this, L.T("reports.lightbox.label"));
            Describe(_prevButton, L.T("reports.lightbox.previous"));
            Describe(_nextButton, L.T("reports.lightbox.next"));
            Describe(_closeButton, L.T("reports.lightbox.close"));
            var openText = L.T("reports.lightbox.openExternal");
            _openExternalButton.Content = openText;
            Describe(_openExternalButton, openText);
            if (_vm.IsLightboxOpen) SyncMetadata(_vm.LightboxAttachment);
        }

        /// <summary>Cancels any in-flight decode and immediately clears <see cref="Image.Source"/>.</summary>
        public void ClearSource()
        {
            CancelPending();
            Interlocked.Increment(ref _generation);
            Interlocked.Increment(ref _openSession);
            _image.Source = null;
            _openExternalButton.Command = null;
            _shownOpen = false;
            _shownAttachment = null;
            _shownPath = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _vm.PropertyChanged -= OnViewModelChanged;
            _backdrop.MouseLeftButtonDown -= OnBackdropMouseDown;
            _prevButton.Command = null;
            _nextButton.Command = null;
            _closeButton.Command = null;
            _previousFocus = null;
            ClearSource();
        }

        private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_disposed && _vm.IsLightboxOpen)
            {
                e.Handled = true;
                _vm.CloseLightbox("backdrop");
            }
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.PropertyName == nameof(ReportsViewModel.IsLightboxOpen)
                || e.PropertyName == nameof(ReportsViewModel.LightboxAttachment)
                || e.PropertyName == nameof(ReportsViewModel.LightboxIndex)
                || e.PropertyName == nameof(ReportsViewModel.LightboxCount))
            {
                SyncState();
            }
        }

        private void SyncState()
        {
            if (_disposed) return;
            if (!_vm.IsLightboxOpen || _vm.LightboxAttachment == null)
            {
                var previousFocus = _previousFocus;
                _previousFocus = null;
                if (_shownOpen || _image.Source != null || Visibility == Visibility.Visible)
                {
                    ClearSource();
                    _statusText.Visibility = Visibility.Collapsed;
                    Visibility = Visibility.Collapsed;
                    if (previousFocus != null && CanRestoreFocus(previousFocus))
                        Keyboard.Focus(previousFocus);
                }
                return;
            }

            var wasOpen = _shownOpen;
            if (!wasOpen)
            {
                var focused = Keyboard.FocusedElement;
                _previousFocus = focused != null && !IsDescendantOf(focused as DependencyObject, this) ? focused : null;
            }

            Visibility = Visibility.Visible;
            var att = _vm.LightboxAttachment;
            SyncMetadata(att);
            _openExternalButton.Command = att.OpenExternalCommand;

            if (!wasOpen)
            {
                var session = Interlocked.Increment(ref _openSession);
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (_disposed || !_vm.IsLightboxOpen || Volatile.Read(ref _openSession) != session) return;
                    if (!_card.IsKeyboardFocusWithin && _closeButton.IsVisible && _closeButton.Focusable)
                    {
                        _closeButton.Focus();
                        Keyboard.Focus(_closeButton);
                    }
                }));
            }

            var path = att.PreferredLightboxPath;
            if (_shownOpen
                && ReferenceEquals(_shownAttachment, att)
                && (att.IsResolved ? string.Equals(_shownPath, path, StringComparison.Ordinal) : _cts != null))
            {
                return;
            }

            CancelPending();
            var gen = Interlocked.Increment(ref _generation);
            _image.Source = null;
            _shownOpen = true;
            _shownAttachment = att;
            _shownPath = path;

            if (att.IsResolved && (att.Status != ReportMediaState.Available || string.IsNullOrEmpty(path)))
            {
                _statusText.Text = att.StatusDetailText ?? L.T("reports.media.status.unavailable");
                _statusText.Visibility = Visibility.Visible;
                return;
            }

            _statusText.Visibility = Visibility.Collapsed;
            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = LoadImageAsync(att, gen, cts.Token);
        }

        private void SyncMetadata(ReportAttachmentViewModel att)
        {
            if (att == null) return;
            _captionText.Text = att.DisplayCaption;
            if (!string.IsNullOrEmpty(att.KindBadgeText))
            {
                _kindBadgeText.Text = att.KindBadgeText;
                _kindBadge.Visibility = Visibility.Visible;
            }
            else
            {
                _kindBadge.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(att.ViewName))
            {
                _viewNameText.Text = att.ViewName;
                _viewNameText.Visibility = Visibility.Visible;
            }
            else
            {
                _viewNameText.Text = "";
                _viewNameText.Visibility = Visibility.Collapsed;
            }

            var total = Math.Max(1, _vm.LightboxCount);
            var index = Math.Max(1, Math.Min(total, _vm.LightboxIndex + 1));
            _counterText.Text = L.T("reports.lightbox.counter", ("index", index), ("total", total));
        }

        private async Task LoadImageAsync(ReportAttachmentViewModel att, long generation, CancellationToken ct)
        {
            Interlocked.Increment(ref _pendingDecodes);
            var handedToDispatcher = false;
            try
            {
                var work = await Task.Run(() => ResolveAndDecodeLightbox(att, ct), ct).ConfigureAwait(false);

                if (_disposed || Volatile.Read(ref _generation) != generation || ct.IsCancellationRequested)
                    return;

                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    return;

                handedToDispatcher = true;
                var op = Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_disposed || Volatile.Read(ref _generation) != generation || ct.IsCancellationRequested || !_vm.IsLightboxOpen)
                            return;

                        if (work.Snapshot != null)
                        {
                            att.ApplyResolution(work.Snapshot);
                            _shownPath = att.PreferredLightboxPath;
                        }

                        if (work.Bitmap != null)
                        {
                            _image.Source = work.Bitmap;
                            _statusText.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            _statusText.Text = att.StatusDetailText ?? L.T("reports.media.status.unavailable");
                            _statusText.Visibility = Visibility.Visible;
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _pendingDecodes);
                    }
                }));

                if (op.Status == DispatcherOperationStatus.Aborted)
                    handedToDispatcher = false;
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                if (!handedToDispatcher && !_disposed && Volatile.Read(ref _generation) == generation
                    && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                {
                    handedToDispatcher = true;
                    var op = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (_disposed || Volatile.Read(ref _generation) != generation || !_vm.IsLightboxOpen) return;
                            _statusText.Text = att.StatusDetailText ?? L.T("reports.media.status.unavailable");
                            _statusText.Visibility = Visibility.Visible;
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _pendingDecodes);
                        }
                    }));
                    if (op.Status == DispatcherOperationStatus.Aborted)
                        handedToDispatcher = false;
                }
            }
            finally
            {
                if (!handedToDispatcher)
                    Interlocked.Decrement(ref _pendingDecodes);
            }
        }

        private LightboxDecodeWork ResolveAndDecodeLightbox(ReportAttachmentViewModel att, CancellationToken ct)
        {
            if (_disposed || ct.IsCancellationRequested) return default;

            // Always compute fresh attachment resolution off-thread (zero UI-thread I/O, no stale paths).
            var snapshot = att.ComputeResolution();
            if (_disposed || ct.IsCancellationRequested) return default;

            var path = snapshot.PreferredLightboxPath;
            if (snapshot.Status != ReportMediaState.Available || string.IsNullOrEmpty(path))
                return new LightboxDecodeWork(snapshot, null);

            var decoded = ReportImageDecoder.DecodeCore(
                path,
                ReportImageDecoder.LightboxMaxEdgePx,
                ReportImageDecoder.LightboxMaxDecodedPixels,
                ct,
                _vm.MediaRuntime,
                snapshot.TrustedRoot);

            return new LightboxDecodeWork(snapshot, decoded.Bitmap);
        }

        private void CancelPending()
        {
            var cts = _cts;
            _cts = null;
            if (cts == null) return;
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }

        private static bool CanRestoreFocus(IInputElement element)
        {
            if (element is FrameworkElement fe)
                return fe.IsLoaded && fe.Focusable && fe.IsEnabled && fe.IsVisible;
            if (element is FrameworkContentElement fce)
                return fce.IsLoaded && fce.Focusable && fce.IsEnabled;
            return false;
        }

        private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
        {
            while (element != null)
            {
                if (ReferenceEquals(element, ancestor)) return true;
                element = element is Visual
                    ? VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        private static void Describe(FrameworkElement element, string text)
        {
            element.ToolTip = text;
            AutomationProperties.SetName(element, text);
        }

        private readonly struct LightboxDecodeWork
        {
            public LightboxDecodeWork(AttachmentResolutionSnapshot snapshot, BitmapSource bitmap)
            {
                Snapshot = snapshot;
                Bitmap = bitmap;
            }

            public AttachmentResolutionSnapshot Snapshot { get; }
            public BitmapSource Bitmap { get; }
        }
    }
}
