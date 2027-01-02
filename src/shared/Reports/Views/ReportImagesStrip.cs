using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Views
{
    // The plugin shells also compile RvtMcp.Plugin.Reports.Binding; name the WPF type explicitly.
    using Binding = System.Windows.Data.Binding;

    /// <summary>
    /// Dedicated fixed-tile thumbnail strip mounted outside <see cref="ReportBodyView"/> (BW-REPORT-002 RV-UI-01, RV-PRF-01/02).
    /// Tiles use fixed DIP dimensions (120x84 Wide, 88x64 Compact) for zero layout reflow during async background decoding.
    /// </summary>
    internal sealed class ReportImagesStrip : Border, IDisposable
    {
        internal const double WideTileWidth = 120;
        internal const double WideTileHeight = 84;
        internal const double CompactTileWidth = 88;
        internal const double CompactTileHeight = 64;

        private static readonly SolidColorBrush BadgeBackdrop = ReportsStyles.Brush(0xC20F172A);
        private static readonly SolidColorBrush CaptionBackdrop = ReportsStyles.Brush(0xB80F172A);
        private static readonly SolidColorBrush OverlayWhite = ReportsStyles.Brush(0xFFFFFFFF);

        private readonly ReportBitmapCache _cache;
        private readonly ReportsPalette _palette;
        private readonly bool _compact;
        private readonly Func<bool> _isWindowVisible;
        private readonly IReportMediaRuntime _mediaRuntime;
        private readonly WrapPanel _tiles;
        private readonly List<TileSlot> _slots = new List<TileSlot>();
        private readonly List<Button> _tileButtons = new List<Button>();
        private readonly List<Image> _tileImages = new List<Image>();
        private ReportDetailViewModel _detail;
        private CancellationTokenSource _cts;
        private long _generation;
        private int _pendingDecodes;
        private bool _clearedForHide;
        private bool _reloadOnLoad;
        private volatile bool _disposed;

        public ReportImagesStrip(
            ReportBitmapCache bitmapCache,
            ReportsPalette palette,
            bool compact,
            Func<bool> isWindowVisible = null,
            IReportMediaRuntime mediaRuntime = null)
        {
            _cache = bitmapCache ?? new ReportBitmapCache();
            _palette = palette ?? ReportsPalette.Light;
            _compact = compact;
            _isWindowVisible = isWindowVisible;
            _mediaRuntime = mediaRuntime;

            Tag = "ReportImagesStrip";
            Margin = new Thickness(0, 6, 0, 2);
            Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(this, L.T("reports.media.stripLabel"));

            _tiles = new WrapPanel { Orientation = Orientation.Horizontal };
            Child = _tiles;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        internal IReadOnlyList<Button> Tiles => _tileButtons;
        internal IReadOnlyList<Image> TileImages => _tileImages;
        internal bool HasPendingDecodes => Volatile.Read(ref _pendingDecodes) > 0;
        internal double TileWidth => _compact ? CompactTileWidth : WideTileWidth;
        internal double TileHeight => _compact ? CompactTileHeight : WideTileHeight;

        public void SetDetail(ReportDetailViewModel detail)
        {
            if (_disposed) return;
            if (ReferenceEquals(detail, _detail) && !_clearedForHide) return;
            _detail = detail;
            _clearedForHide = false;
            _reloadOnLoad = false;
            RebuildTiles(forceResolve: false);
        }

        /// <summary>Cancels pending decodes and drops every <see cref="Image.Source"/> reference when the window hides.</summary>
        public void ClearImageSources()
        {
            CancelPending();
            Interlocked.Increment(ref _generation);
            _clearedForHide = true;
            _reloadOnLoad = false;
            for (var i = 0; i < _tileImages.Count; i++)
                _tileImages[i].Source = null;
        }

        /// <summary>Restores thumbnails when the window becomes visible again after hiding, re-resolving paths off-thread.</summary>
        public void ReloadIfCleared()
        {
            if (_disposed || !_clearedForHide) return;
            if (_isWindowVisible != null && !_isWindowVisible()) return;
            _clearedForHide = false;
            _reloadOnLoad = false;
            RebuildTiles(forceResolve: true);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Loaded -= OnLoaded;
            Unloaded -= OnUnloaded;
            CancelPending();
            Interlocked.Increment(ref _generation);
            ClearTileControls();
            _detail = null;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_disposed) return;
            if (_isWindowVisible != null && !_isWindowVisible()) return;
            if (_clearedForHide)
            {
                ReloadIfCleared();
                return;
            }
            if (!_reloadOnLoad) return;
            _reloadOnLoad = false;
            ReloadMissingSlots();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_disposed) return;
            if (HasPendingDecodes || _cts != null || AnyAvailableSlotMissingImage())
                _reloadOnLoad = true;
            CancelPending();
            Interlocked.Increment(ref _generation);
        }

        private void RebuildTiles(bool forceResolve)
        {
            CancelPending();
            var gen = Interlocked.Increment(ref _generation);
            _reloadOnLoad = false;
            ClearTileControls();

            var attachments = _detail?.Attachments;
            if (attachments == null || attachments.Count == 0)
            {
                _clearedForHide = false;
                Visibility = Visibility.Collapsed;
                return;
            }

            Visibility = Visibility.Visible;
            var hidden = _isWindowVisible != null && !_isWindowVisible();
            var tileW = TileWidth;
            var tileH = TileHeight;
            var buttonTemplate = CreateTileButtonTemplate(_palette);
            var slotsToLoad = hidden ? null : new List<TileSlot>(attachments.Count);

            for (var i = 0; i < attachments.Count; i++)
            {
                var att = attachments[i];
                if (att == null) continue;

                var image = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    SnapsToDevicePixels = true
                };
                // Tier-0 software rendering optimization for thumbnail strip (BW-REPORT-002 RV-PRF-01).
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);

                var knownUnavailable = !forceResolve && att.IsResolved && att.Status != ReportMediaState.Available;
                var fallbackText = new TextBlock
                {
                    Text = knownUnavailable ? (att.StatusText ?? L.T("reports.media.status.unavailable")) : "",
                    FontSize = _compact ? 10 : 10.5,
                    Foreground = _palette.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(4),
                    Tag = "ReportImageTileStatus",
                    Visibility = knownUnavailable ? Visibility.Visible : Visibility.Collapsed
                };

                var content = new Grid { Width = tileW - 2, Height = tileH - 2, ClipToBounds = true };
                content.Children.Add(image);
                content.Children.Add(fallbackText);

                if (!string.IsNullOrEmpty(att.KindBadgeText))
                {
                    content.Children.Add(new Border
                    {
                        Background = BadgeBackdrop,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(4, 1, 4, 1),
                        Margin = new Thickness(4),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        IsHitTestVisible = false,
                        Child = new TextBlock
                        {
                            Text = att.KindBadgeText,
                            FontSize = 9.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = OverlayWhite
                        }
                    });
                }

                if (!_compact && !string.IsNullOrWhiteSpace(att.Caption))
                {
                    content.Children.Add(new Border
                    {
                        Background = CaptionBackdrop,
                        Padding = new Thickness(5, 2, 5, 2),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        IsHitTestVisible = false,
                        Child = new TextBlock
                        {
                            Text = att.Caption,
                            FontSize = 9.5,
                            Foreground = OverlayWhite,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            TextWrapping = TextWrapping.NoWrap
                        }
                    });
                }

                var frame = new Border
                {
                    Width = tileW,
                    Height = tileH,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = _palette.BorderBrush,
                    Background = _palette.CodeBackground,
                    ClipToBounds = true,
                    Child = content
                };

                var captured = att;
                var button = new Button
                {
                    Width = tileW,
                    Height = tileH,
                    Margin = new Thickness(0, 0, 8, 8),
                    Padding = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Content = frame,
                    Template = buttonTemplate,
                    Tag = "ReportImageTile"
                };
                button.SetBinding(
                    FrameworkElement.ToolTipProperty,
                    new Binding(nameof(ReportAttachmentViewModel.TooltipText)) { Source = att, Mode = BindingMode.OneWay });
                AutomationProperties.SetName(button, att.DisplayCaption);
                button.Click += (s, e) =>
                {
                    if (captured.OpenLightboxCommand.CanExecute(null))
                        captured.OpenLightboxCommand.Execute(null);
                };

                var slot = new TileSlot
                {
                    Attachment = att,
                    Button = button,
                    Image = image,
                    FallbackText = fallbackText
                };

                _slots.Add(slot);
                _tileButtons.Add(button);
                _tileImages.Add(image);
                _tiles.Children.Add(button);

                if (slotsToLoad != null && !knownUnavailable)
                    slotsToLoad.Add(slot);
            }

            if (hidden)
            {
                _clearedForHide = true;
                return;
            }

            _clearedForHide = false;
            if (slotsToLoad != null && slotsToLoad.Count > 0)
                QueueSlots(slotsToLoad, gen, forceResolve);
        }

        private void ReloadMissingSlots()
        {
            var missing = new List<TileSlot>();
            for (var i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                if (slot.Image.Source == null
                    && (!slot.Attachment.IsResolved || slot.Attachment.Status == ReportMediaState.Available))
                {
                    missing.Add(slot);
                }
            }
            if (missing.Count == 0) return;

            CancelPending();
            var gen = Interlocked.Increment(ref _generation);
            QueueSlots(missing, gen, forceResolve: false);
        }

        private void QueueSlots(List<TileSlot> slots, long generation, bool forceResolve)
        {
            var cts = new CancellationTokenSource();
            _cts = cts;
            var clearEpoch = _cache.ClearEpoch;
            for (var i = 0; i < slots.Count; i++)
                _ = LoadTileAsync(slots[i], generation, clearEpoch, forceResolve, cts.Token);
        }

        private async Task LoadTileAsync(
            TileSlot slot,
            long generation,
            long clearEpoch,
            bool forceResolve,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _pendingDecodes);
            var handedToDispatcher = false;
            try
            {
                var work = await Task.Run(
                    () => ResolveAndDecodeTile(slot.Attachment, clearEpoch, forceResolve, ct),
                    ct).ConfigureAwait(false);

                if (_disposed || Volatile.Read(ref _generation) != generation || ct.IsCancellationRequested)
                    return;

                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    return;

                handedToDispatcher = true;
                var op = Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_disposed || Volatile.Read(ref _generation) != generation || ct.IsCancellationRequested)
                            return;

                        if (work.Snapshot != null)
                            slot.Attachment.ApplyResolution(work.Snapshot);

                        if (work.Bitmap != null)
                        {
                            slot.Image.Source = work.Bitmap;
                            slot.FallbackText.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            slot.FallbackText.Text = slot.Attachment.StatusText ?? L.T("reports.media.status.unavailable");
                            slot.FallbackText.Visibility = Visibility.Visible;
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _pendingDecodes);
                    }
                }));

                if (op.Status == System.Windows.Threading.DispatcherOperationStatus.Aborted)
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
                            if (_disposed || Volatile.Read(ref _generation) != generation) return;
                            slot.FallbackText.Text = slot.Attachment.StatusText ?? L.T("reports.media.status.unavailable");
                            slot.FallbackText.Visibility = Visibility.Visible;
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _pendingDecodes);
                        }
                    }));
                    if (op.Status == System.Windows.Threading.DispatcherOperationStatus.Aborted)
                        handedToDispatcher = false;
                }
            }
            finally
            {
                if (!handedToDispatcher)
                    Interlocked.Decrement(ref _pendingDecodes);
            }
        }

        private TileDecodeWork ResolveAndDecodeTile(
            ReportAttachmentViewModel att,
            long clearEpoch,
            bool forceResolve,
            CancellationToken ct)
        {
            if (_disposed || ct.IsCancellationRequested) return default;

            var snapshot = (forceResolve || !att.IsResolved)
                ? att.ComputeResolution()
                : att.CaptureCurrentSnapshot();

            if (_disposed || ct.IsCancellationRequested) return default;

            var path = snapshot.PreferredThumbnailPath;
            if (snapshot.Status != ReportMediaState.Available || string.IsNullOrEmpty(path))
                return new TileDecodeWork(snapshot, null);

            var bmp = ReportImageDecoder.DecodeOrGetCached(
                path,
                ReportImageDecoder.ThumbnailMaxEdgePx,
                0L,
                ct,
                _cache,
                clearEpoch,
                _mediaRuntime,
                snapshot.TrustedRoot);

            if (bmp == null && !forceResolve && !ct.IsCancellationRequested)
            {
                // File may have been pruned/deleted since initial resolution; refresh snapshot off-thread.
                snapshot = att.ComputeResolution();
            }

            return new TileDecodeWork(snapshot, bmp);
        }

        private bool AnyAvailableSlotMissingImage()
        {
            for (var i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                if (slot.Image.Source == null
                    && (!slot.Attachment.IsResolved || slot.Attachment.Status == ReportMediaState.Available))
                {
                    return true;
                }
            }
            return false;
        }

        private void ClearTileControls()
        {
            for (var i = 0; i < _tileButtons.Count; i++)
                BindingOperations.ClearAllBindings(_tileButtons[i]);
            for (var i = 0; i < _tileImages.Count; i++)
                _tileImages[i].Source = null;
            _slots.Clear();
            _tileImages.Clear();
            _tileButtons.Clear();
            _tiles.Children.Clear();
        }

        private void CancelPending()
        {
            var cts = _cts;
            _cts = null;
            if (cts == null) return;
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }

        private sealed class TileSlot
        {
            public ReportAttachmentViewModel Attachment;
            public Button Button;
            public Image Image;
            public TextBlock FallbackText;
        }

        private readonly struct TileDecodeWork
        {
            public TileDecodeWork(AttachmentResolutionSnapshot snapshot, BitmapSource bitmap)
            {
                Snapshot = snapshot;
                Bitmap = bitmap;
            }

            public AttachmentResolutionSnapshot Snapshot { get; }
            public BitmapSource Bitmap { get; }
        }

        private static ControlTemplate CreateTileButtonTemplate(ReportsPalette palette)
        {
            var template = new ControlTemplate(typeof(Button));
            var root = new FrameworkElementFactory(typeof(Grid));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            var hoverRing = new FrameworkElementFactory(typeof(Border));
            hoverRing.Name = "HoverRing";
            hoverRing.SetValue(Border.BorderBrushProperty, palette.Primary);
            hoverRing.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            hoverRing.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            hoverRing.SetValue(UIElement.IsHitTestVisibleProperty, false);
            hoverRing.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            root.AppendChild(presenter);
            root.AppendChild(hoverRing);
            template.VisualTree = root;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "HoverRing"));
            template.Triggers.Add(hoverTrigger);

            var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focusTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "HoverRing"));
            template.Triggers.Add(focusTrigger);

            template.Seal();
            return template;
        }
    }
}
