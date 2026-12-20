using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>Covers the report view until the first list is ready, so a list that is still loading does not read as "no reports".</summary>
    internal sealed class ReportsLoadingCover : Border
    {
        private const double RingSize = 26, RingThickness = 3;
        /// <summary>A short load ends before the ring and text appear, so they do not flash.</summary>
        private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(150);

        private readonly Ellipse _track = Ring(), _arc = Ring();
        private readonly RotateTransform _turn = new RotateTransform();
        private readonly TextBlock _text = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        private readonly StackPanel _content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };

        public ReportsLoadingCover()
        {
            // About three quarters of the ring; dash lengths count in stroke thicknesses.
            _arc.StrokeDashArray = new DoubleCollection { 0.72 * Math.PI * (RingSize - RingThickness) / RingThickness, 100 };
            _arc.StrokeDashCap = PenLineCap.Round;
            _arc.RenderTransformOrigin = new Point(0.5, 0.5);
            _arc.RenderTransform = _turn;
            var ring = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            ring.Children.Add(_track);
            ring.Children.Add(_arc);
            _content.Children.Add(ring);
            _content.Children.Add(_text);
            Child = _content;
            AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
            Loaded += (s, e) =>
            {
                _content.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.Zero) { BeginTime = Delay });
                if (ReportMotion.Enabled)
                    _turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });
            };
            Unloaded += (s, e) => _turn.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        public string Text { get => _text.Text; set => _text.Text = value; }
        internal bool IsSpinning => _turn.HasAnimatedProperties;
        internal bool IsContentShown => _content.Opacity > 0;

        public void ApplyPalette(ReportsPalette palette)
        {
            Background = palette.Surface;
            _track.Stroke = palette.BorderBrush;
            _arc.Stroke = palette.Primary;
            _text.Foreground = palette.TextSecondary;
        }

        private static Ellipse Ring() => new Ellipse { Width = RingSize, Height = RingSize, StrokeThickness = RingThickness };
    }
}
