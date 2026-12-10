using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RvtMcp.Plugin.Reports.Views
{
    internal static class ReportMotion
    {
        internal static bool? EnabledForTests { get; set; }
        internal static bool Enabled => EnabledForTests ?? SystemParameters.ClientAreaAnimation;

        internal static void FadeIn(UIElement element)
        {
            if (element == null) return;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            if (!Enabled || !element.IsVisible) return;
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.65, 1, TimeSpan.FromMilliseconds(140))
                { FillBehavior = FillBehavior.Stop, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }

        /// <summary>Subtle Optical Glass detail-switch settle: opacity 0.55 → 1 and micro-slide Y 4 → 0 (160 ms).</summary>
        internal static void GlassSwap(UIElement element)
        {
            if (element == null) return;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            var translate = element.RenderTransform as TranslateTransform;
            if (translate != null)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
            }
            if (!Enabled || !element.IsVisible) return;
            if (translate == null)
            {
                translate = new TranslateTransform();
                element.RenderTransform = translate;
            }
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(160);
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.55, 1, duration)
                { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(4, 0, duration)
                { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
        }

        /// <summary>
        /// Interruptible show/hide: opacity and a small horizontal slide animate from their current values, so a quick
        /// hover in and out reverses smoothly instead of jumping. Without motion (or while hidden) the end state is set at once.
        /// </summary>
        internal static void Reveal(UIElement element, bool visible, double hiddenOffsetX, bool animate)
        {
            if (element == null) return;
            var translate = element.RenderTransform as TranslateTransform;
            if (translate == null || translate.IsFrozen)
            {
                translate = new TranslateTransform();
                element.RenderTransform = translate;
            }
            var opacity = visible ? 1.0 : 0.0;
            var x = visible ? 0.0 : hiddenOffsetX;
            if (!animate || !Enabled || !element.IsVisible)
            {
                element.BeginAnimation(UIElement.OpacityProperty, null);
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                element.Opacity = opacity;
                translate.X = x;
                return;
            }
            // The outgoing layer clears faster than the incoming one arrives, so a crossfade never stacks two legible texts.
            var duration = TimeSpan.FromMilliseconds(visible ? 220 : 150);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(opacity, duration) { EasingFunction = ease });
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, duration) { EasingFunction = ease });
        }

        /// <summary>Slides an elastic GlassLens horizontally to exact measured target bounds (safe across all 15 locales).</summary>
        internal static void SlideLens(FrameworkElement lens, double targetX, double targetWidth, bool animate)
        {
            if (lens == null || targetWidth <= 0 || double.IsNaN(targetX) || double.IsNaN(targetWidth)) return;
            var translate = lens.RenderTransform as TranslateTransform;
            if (translate == null)
            {
                translate = new TranslateTransform(targetX, 0);
                lens.RenderTransform = translate;
            }
            if (!animate || !Enabled || !lens.IsVisible || double.IsNaN(lens.Width) || lens.Width <= 0)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                lens.BeginAnimation(FrameworkElement.WidthProperty, null);
                translate.X = targetX;
                lens.Width = targetWidth;
                return;
            }
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(220);
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, duration) { EasingFunction = ease });
            lens.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(targetWidth, duration) { EasingFunction = ease });
        }

        /// <summary>Fades out an element cleanly (used by the 10-second status message auto-hide).</summary>
        internal static void FadeOut(UIElement element, Action onCompleted = null)
        {
            if (element == null) return;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            if (!Enabled || !element.IsVisible)
            {
                element.Opacity = 0;
                onCompleted?.Invoke();
                return;
            }
            var anim = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            if (onCompleted != null)
            {
                anim.Completed += (s, e) =>
                {
                    if (element.Opacity <= 0.01) onCompleted();
                };
            }
            element.BeginAnimation(UIElement.OpacityProperty, anim);
        }
    }
}
