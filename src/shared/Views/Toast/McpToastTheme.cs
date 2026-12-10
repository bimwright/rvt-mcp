using System;
using System.Windows;
using System.Windows.Media;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Neutral Pure WPF Optical Glass palette — frosted translucency, white/silver refraction edges,
    /// and restrained semantic inks (no coloured card or border gradients).
    /// </summary>
    internal static class McpToastTheme
    {
        public const double OuterCornerRadius = 16.0;
        public const double InnerCornerRadius = 14.5;
        public const double RimThickness = 1.5;
        public const double DockCornerRadius = 10.0;
        public const double DockLensCornerRadius = 7.5;
        public const double SectionCornerRadius = 10.0;
        public const double ActivityCardCornerRadius = 8.0;

        public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable, Segoe UI, Noto Sans, Arial");
        public static readonly FontFamily IconFont = new FontFamily("Segoe MDL2 Assets");

        // Preview/window neutral fallback surface (also used by ToastPreview host window).
        public static readonly SolidColorBrush Background = Brush("#F4F6FA");
        public static readonly SolidColorBrush Text = Brush("#0F172A");
        public static readonly SolidColorBrush TextSecondary = Brush("#526074");
        public static readonly SolidColorBrush CloseIcon = Brush("#64748B");
        public static readonly SolidColorBrush CloseHoverBackground = Brush("#D8FFFFFF");
        public static readonly SolidColorBrush CloseHoverBorder = Brush("#180F172A");
        public static readonly SolidColorBrush Primary = Brush("#0F172A");
        public static readonly SolidColorBrush Success = Brush("#15803D");
        public static readonly SolidColorBrush Error = Brush("#DC2626");
        public static readonly SolidColorBrush Capture = Brush("#0284C7");
        public static readonly SolidColorBrush DotSuccess = Brush("#22C55E");
        public static readonly SolidColorBrush DotError = Brush("#EF4444");
        public static readonly SolidColorBrush DotCapture = Brush("#0284C7");
        public static readonly SolidColorBrush ActivityBorder = Brush("#D8DEE8");
        public static readonly SolidColorBrush ActivityCardBackground = Brush("#CCFFFFFF");
        public static readonly SolidColorBrush MutedAccent = Brush("#94A3B8");
        // Backdrop behind a capture: softly darker frosted well so a white sheet reads as a sheet.
        public static readonly SolidColorBrush ThumbnailBackground = Brush("#DDE5EEF7");
        public static readonly SolidColorBrush HairlineBorder = Brush("#160F172A");
        public static readonly SolidColorBrush GlassInnerTopHighlight = Brush("#F5FFFFFF");
        public static readonly SolidColorBrush DockTrackBackground = Brush("#0C0F172A");
        public static readonly SolidColorBrush DockTrackBorder = Brush("#120F172A");
        public static readonly SolidColorBrush DockLensBorder = Brush("#140F172A");
        public static readonly SolidColorBrush OrbBorder = Brush("#180F172A");
        public static readonly SolidColorBrush RippleNeutral = Brush("#3C0F172A");
        public static readonly SolidColorBrush RippleError = Brush("#78DC2626");
        public static readonly Color ShadowColor = Color.FromRgb(0x0F, 0x17, 0x2A);

        // Brand wordmark colours come from the logo: navy "BIM" + green "wright".
        public static readonly SolidColorBrush BrandBim = Brush("#0C3F76");
        public static readonly SolidColorBrush BrandWright = Brush("#589039");
        // Lighter tints (brand blended 45% toward white) for the glint band that
        // sweeps through the wordmark on the brand reveal.
        public static readonly SolidColorBrush BrandBimShine = Frozen(Lighten(BrandBim.Color, 0.45));
        public static readonly SolidColorBrush BrandWrightShine = Frozen(Lighten(BrandWright.Color, 0.45));

        /// <summary>Neutral white/silver outer optical glass bevel (zero coloured wash).</summary>
        public static readonly Brush OpticalRimBrush = BuildOpticalRimBrush();

        /// <summary>Frosted semi-transparent inner glass surface at the default 88% opacity.</summary>
        public static readonly Brush GlassSurfaceBrush = BuildGlassSurfaceBrush(PreferenceValues.DefaultToastOpacityPercent);

        /// <summary>Soft curved top optical meniscus reflection inside the glass body.</summary>
        public static readonly Brush GlassMeniscusBrush = BuildGlassMeniscusBrush();

        /// <summary>Frosted circular status orb fill.</summary>
        public static readonly Brush OrbSurfaceBrush = BuildOrbSurfaceBrush();

        /// <summary>Sliding frosted lens inside the unified counter dock.</summary>
        public static readonly Brush DockLensBrush = BuildDockLensBrush();

        /// <summary>
        /// Returns the neutral optical glass rim for all outcomes — status is communicated
        /// through crisp semantic icon/dot inks rather than coloured card gradients.
        /// </summary>
        public static Brush BuildAccentBrush(McpToastViewModel vm) => OpticalRimBrush;

        public static Brush BuildIconBrush(McpToastViewModel vm)
        {
            if (vm != null && !vm.Success)
                return Error;
            return Success;
        }

        public static string GetIconGlyph(McpToastViewModel vm)
        {
            return vm != null && !vm.Success ? "\uE783" : "\uE73E";
        }

        /// <summary>Non-frozen radial spotlight updated on MouseMove to illuminate the 1.5 DIP outer glass rim.</summary>
        public static RadialGradientBrush CreateCursorRimBrush()
        {
            return new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                RadiusX = 0.52,
                RadiusY = 0.85,
                Center = new Point(0.5, 0.0),
                GradientOrigin = new Point(0.5, 0.0),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.00),
                    new GradientStop(Color.FromArgb(0x96, 0xFF, 0xFF, 0xFF), 0.34),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00)
                }
            };
        }

        /// <summary>Non-frozen subtle white caustic sheen that tracks the cursor across the inner glass body.</summary>
        public static RadialGradientBrush CreateCursorCausticBrush()
        {
            return new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                RadiusX = 0.55,
                RadiusY = 0.85,
                Center = new Point(0.5, 0.0),
                GradientOrigin = new Point(0.5, 0.0),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF), 0.00),
                    new GradientStop(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), 0.45),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00)
                }
            };
        }

        /// <summary>Pure-white diagonal optical light glint swept across the card on new results.</summary>
        public static LinearGradientBrush CreateEventSheenBrush(TranslateTransform sweep)
        {
            return new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0.32),
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                RelativeTransform = sweep,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.00),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.34),
                    new GradientStop(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF), 0.49),
                    new GradientStop(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF), 0.57),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.72),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00)
                }
            };
        }

        private static Brush BuildOpticalRimBrush()
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF), 0.00));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xBC, 0xCB, 0xD5, 0xE1), 0.44));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0x78, 0x94, 0xA3, 0xB8), 0.78));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xDE, 0xFF, 0xFF, 0xFF), 1.00));
            gradient.Freeze();
            return gradient;
        }

        /// <summary>
        /// Builds the frosted glass inner surface at <paramref name="opacityPercent"/> (70-100%, step 2).
        /// Scales only the glass background alpha so text, icons and the specular rim stay 100% crisp.
        /// </summary>
        public static Brush BuildGlassSurfaceBrush(int opacityPercent)
        {
            var pct = PreferenceValues.ToastOpacityPercent(opacityPercent);
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.15, 0),
                EndPoint = new Point(0.85, 1),
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, 0xEA), 0xFF, 0xFF, 0xFF), 0.00));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, 0xDE), 0xF6, 0xF8, 0xFB), 0.55));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, 0xE6), 0xFC, 0xFD, 0xFF), 1.00));
            gradient.Freeze();
            return gradient;
        }

        private static byte ScaleGlassAlpha(int percent, int alphaAtDefault)
        {
            if (percent >= PreferenceValues.MaxToastOpacityPercent)
                return 0xFF;
            if (percent == PreferenceValues.DefaultToastOpacityPercent)
                return (byte)alphaAtDefault;
            double scaled;
            if (percent > PreferenceValues.DefaultToastOpacityPercent)
            {
                var t = (percent - PreferenceValues.DefaultToastOpacityPercent)
                    / (double)(PreferenceValues.MaxToastOpacityPercent - PreferenceValues.DefaultToastOpacityPercent);
                scaled = alphaAtDefault + (255 - alphaAtDefault) * t;
            }
            else
            {
                scaled = alphaAtDefault * (percent / (double)PreferenceValues.DefaultToastOpacityPercent);
            }
            var rounded = (int)Math.Round(scaled);
            return (byte)(rounded < 0 ? 0 : (rounded > 255 ? 255 : rounded));
        }

        private static Brush BuildGlassMeniscusBrush()
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF), 0.00));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00));
            gradient.Freeze();
            return gradient;
        }

        private static Brush BuildOrbSurfaceBrush()
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF), 0.00));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xD4, 0xEE, 0xF3, 0xF8), 1.00));
            gradient.Freeze();
            return gradient;
        }

        private static Brush BuildDockLensBrush()
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF), 0.00));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0xE6, 0xF8, 0xFA, 0xFC), 1.00));
            gradient.Freeze();
            return gradient;
        }

        private static Color Lighten(Color color, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromArgb(
                color.A,
                (byte)(color.R + (255 - color.R) * amount),
                (byte)(color.G + (255 - color.G) * amount),
                (byte)(color.B + (255 - color.B) * amount));
        }

        private static SolidColorBrush Brush(string hex)
        {
            return Frozen((Color)ColorConverter.ConvertFromString(hex));
        }

        private static SolidColorBrush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
