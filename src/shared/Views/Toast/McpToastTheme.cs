using System;
using System.Windows;
using System.Windows.Media;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Immutable frozen brush set for one toast glass theme (Sculpted Light or Dark Smoked).
    /// </summary>
    internal sealed class ToastPalette
    {
        public bool IsDark { get; }
        public SolidColorBrush Background { get; }
        public SolidColorBrush Text { get; }
        public SolidColorBrush TextSecondary { get; }
        public SolidColorBrush CloseIcon { get; }
        public SolidColorBrush CloseHoverBackground { get; }
        public SolidColorBrush CloseHoverBorder { get; }
        public SolidColorBrush Primary { get; }
        public SolidColorBrush Success { get; }
        public SolidColorBrush Error { get; }
        public SolidColorBrush Capture { get; }
        public SolidColorBrush Waiting { get; }
        public SolidColorBrush Neutral { get; }
        public SolidColorBrush DotSuccess { get; }
        public SolidColorBrush DotError { get; }
        public SolidColorBrush DotCapture { get; }
        /// <summary>Agent report: violet, the one hue the success, failure and capture dots do not use.</summary>
        public SolidColorBrush DotReport { get; }
        /// <summary>Awaiting user approval: warm amber.</summary>
        public SolidColorBrush DotWaiting { get; }
        /// <summary>User declined or timed out: cool neutral slate.</summary>
        public SolidColorBrush DotNeutral { get; }
        public SolidColorBrush ActivityBorder { get; }
        public SolidColorBrush ActivityCardBackground { get; }
        public SolidColorBrush MutedAccent { get; }
        public SolidColorBrush ThumbnailBackground { get; }
        public SolidColorBrush HairlineBorder { get; }
        public SolidColorBrush GlassInnerTopHighlight { get; }
        public Brush GlassInnerBevelBrush { get; }
        public SolidColorBrush MiniPillBackground { get; }
        public SolidColorBrush MiniPillBorder { get; }
        public SolidColorBrush DockTrackBackground { get; }
        public SolidColorBrush DockTrackBorder { get; }
        public SolidColorBrush DockLensBorder { get; }
        public SolidColorBrush OrbBorder { get; }
        public SolidColorBrush RippleNeutral { get; }
        public SolidColorBrush RippleError { get; }
        public SolidColorBrush BrandBim { get; }
        public SolidColorBrush BrandWright { get; }
        public SolidColorBrush BrandBimShine { get; }
        public SolidColorBrush BrandWrightShine { get; }
        public Brush OpticalRimBrush { get; }
        public Brush GlassMeniscusBrush { get; }
        public Brush OrbSurfaceBrush { get; }
        public Brush DockLensBrush { get; }
        public Color ShadowColor { get; }
        public SolidColorBrush ShadowOuterBrush { get; }
        public SolidColorBrush ShadowInnerBrush { get; }

        public static readonly ToastPalette Light = CreateLight();
        public static readonly ToastPalette Dark = CreateDark();

        public static ToastPalette For(bool isDark) => isDark ? Dark : Light;

        private ToastPalette(
            bool isDark,
            SolidColorBrush background,
            SolidColorBrush text,
            SolidColorBrush textSecondary,
            SolidColorBrush closeIcon,
            SolidColorBrush closeHoverBackground,
            SolidColorBrush closeHoverBorder,
            SolidColorBrush primary,
            SolidColorBrush success,
            SolidColorBrush error,
            SolidColorBrush capture,
            SolidColorBrush waiting,
            SolidColorBrush neutral,
            SolidColorBrush dotSuccess,
            SolidColorBrush dotError,
            SolidColorBrush dotCapture,
            SolidColorBrush dotReport,
            SolidColorBrush dotWaiting,
            SolidColorBrush dotNeutral,
            SolidColorBrush activityBorder,
            SolidColorBrush activityCardBackground,
            SolidColorBrush mutedAccent,
            SolidColorBrush thumbnailBackground,
            SolidColorBrush hairlineBorder,
            SolidColorBrush glassInnerTopHighlight,
            Brush glassInnerBevelBrush,
            SolidColorBrush miniPillBackground,
            SolidColorBrush miniPillBorder,
            SolidColorBrush dockTrackBackground,
            SolidColorBrush dockTrackBorder,
            SolidColorBrush dockLensBorder,
            SolidColorBrush orbBorder,
            SolidColorBrush rippleNeutral,
            SolidColorBrush rippleError,
            SolidColorBrush brandBim,
            SolidColorBrush brandWright,
            SolidColorBrush brandBimShine,
            SolidColorBrush brandWrightShine,
            Brush opticalRimBrush,
            Brush glassMeniscusBrush,
            Brush orbSurfaceBrush,
            Brush dockLensBrush,
            Color shadowColor,
            SolidColorBrush shadowOuterBrush,
            SolidColorBrush shadowInnerBrush)
        {
            IsDark = isDark;
            Background = background;
            Text = text;
            TextSecondary = textSecondary;
            CloseIcon = closeIcon;
            CloseHoverBackground = closeHoverBackground;
            CloseHoverBorder = closeHoverBorder;
            Primary = primary;
            Success = success;
            Error = error;
            Capture = capture;
            Waiting = waiting;
            Neutral = neutral;
            DotSuccess = dotSuccess;
            DotError = dotError;
            DotCapture = dotCapture;
            DotReport = dotReport;
            DotWaiting = dotWaiting;
            DotNeutral = dotNeutral;
            ActivityBorder = activityBorder;
            ActivityCardBackground = activityCardBackground;
            MutedAccent = mutedAccent;
            ThumbnailBackground = thumbnailBackground;
            HairlineBorder = hairlineBorder;
            GlassInnerTopHighlight = glassInnerTopHighlight;
            GlassInnerBevelBrush = glassInnerBevelBrush;
            MiniPillBackground = miniPillBackground;
            MiniPillBorder = miniPillBorder;
            DockTrackBackground = dockTrackBackground;
            DockTrackBorder = dockTrackBorder;
            DockLensBorder = dockLensBorder;
            OrbBorder = orbBorder;
            RippleNeutral = rippleNeutral;
            RippleError = rippleError;
            BrandBim = brandBim;
            BrandWright = brandWright;
            BrandBimShine = brandBimShine;
            BrandWrightShine = brandWrightShine;
            OpticalRimBrush = opticalRimBrush;
            GlassMeniscusBrush = glassMeniscusBrush;
            OrbSurfaceBrush = orbSurfaceBrush;
            DockLensBrush = dockLensBrush;
            ShadowColor = shadowColor;
            ShadowOuterBrush = shadowOuterBrush;
            ShadowInnerBrush = shadowInnerBrush;
        }

        private static ToastPalette CreateLight()
        {
            var bim = Brush("#0C3F76");
            var wright = Brush("#589039");
            // Pure vertical overhead rim lighting so top and bottom edges stay uniform across the full capsule
            // width (a diagonal gradient dimmed the horizontal waist and made the rounded ends look wider).
            var rim = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0xC2, 0xB6, 0xC4, 0xD6), 0.00),
                new GradientStop(Color.FromArgb(0xAE, 0x9A, 0xA9, 0xBD), 0.50),
                new GradientStop(Color.FromArgb(0xD4, 0x7E, 0x90, 0xA6), 1.00));
            var innerBevel = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0.48),
                new GradientStop(Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF), 1.00));
            var meniscus = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00));
            var orb = Linear(new Point(0, 0), new Point(1, 1),
                new GradientStop(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0xEA, 0xE6, 0xEE, 0xF7), 1.00));
            var lens = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0xFC, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0xF0, 0xF4, 0xF7, 0xFB), 1.00));
            return new ToastPalette(
                isDark: false,
                background: Brush("#F4F6FA"),
                text: Brush("#0F172A"),
                textSecondary: Brush("#526074"),
                closeIcon: Brush("#64748B"),
                closeHoverBackground: Brush("#E6FFFFFF"),
                closeHoverBorder: Brush("#240F172A"),
                primary: Brush("#0F172A"),
                success: Brush("#15803D"),
                error: Brush("#DC2626"),
                capture: Brush("#0284C7"),
                waiting: Brush("#D97706"),
                neutral: Brush("#64748B"),
                dotSuccess: Brush("#16A34A"),
                dotError: Brush("#DC2626"),
                dotCapture: Brush("#0284C7"),
                dotReport: Brush("#7C3AED"),
                dotWaiting: Brush("#D97706"),
                dotNeutral: Brush("#64748B"),
                activityBorder: Brush("#D8DEE8"),
                activityCardBackground: Brush("#D8FFFFFF"),
                mutedAccent: Brush("#94A3B8"),
                thumbnailBackground: Brush("#DDE5EEF7"),
                hairlineBorder: Brush("#1A0F172A"),
                glassInnerTopHighlight: Brush("#DCFFFFFF"),
                glassInnerBevelBrush: innerBevel,
                miniPillBackground: Brush("#100F172A"),
                miniPillBorder: Brush("#1C0F172A"),
                dockTrackBackground: Brush("#0F0F172A"),
                dockTrackBorder: Brush("#180F172A"),
                dockLensBorder: Brush("#1E0F172A"),
                orbBorder: Brush("#240F172A"),
                rippleNeutral: Brush("#440F172A"),
                rippleError: Brush("#78DC2626"),
                brandBim: bim,
                brandWright: wright,
                brandBimShine: Frozen(Lighten(bim.Color, 0.45)),
                brandWrightShine: Frozen(Lighten(wright.Color, 0.45)),
                opticalRimBrush: rim,
                glassMeniscusBrush: meniscus,
                orbSurfaceBrush: orb,
                dockLensBrush: lens,
                shadowColor: Color.FromRgb(0x0F, 0x17, 0x2A),
                shadowOuterBrush: Frozen(Color.FromArgb(0x10, 0x0F, 0x17, 0x2A)),
                shadowInnerBrush: Frozen(Color.FromArgb(0x1E, 0x0F, 0x17, 0x2A)));
        }

        private static ToastPalette CreateDark()
        {
            var bim = Brush("#60A5FA");
            var wright = Brush("#86EFAC");
            // Pure vertical overhead rim lighting around smoked obsidian glass: uniform contrast along the entire
            // straight top and bottom edges so the waist never recedes into the background.
            var rim = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0x58, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0x32, 0xCB, 0xD5, 0xE1), 0.50),
                new GradientStop(Color.FromArgb(0x42, 0xE2, 0xE8, 0xF0), 1.00));
            var innerBevel = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF), 0.48),
                new GradientStop(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 1.00));
            var meniscus = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00));
            var orb = Linear(new Point(0, 0), new Point(1, 1),
                new GradientStop(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF), 1.00));
            var lens = Linear(new Point(0.5, 0), new Point(0.5, 1),
                new GradientStop(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), 0.00),
                new GradientStop(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 1.00));
            return new ToastPalette(
                isDark: true,
                background: Brush("#121622"),
                text: Brush("#F8FAFC"),
                textSecondary: Brush("#94A3B8"),
                closeIcon: Brush("#94A3B8"),
                closeHoverBackground: Brush("#24FFFFFF"),
                closeHoverBorder: Brush("#2EFFFFFF"),
                primary: Brush("#F8FAFC"),
                success: Brush("#4ADE80"),
                error: Brush("#F87171"),
                capture: Brush("#38BDF8"),
                waiting: Brush("#FBBF24"),
                neutral: Brush("#94A3B8"),
                dotSuccess: Brush("#4ADE80"),
                dotError: Brush("#F87171"),
                dotCapture: Brush("#38BDF8"),
                dotReport: Brush("#A78BFA"),
                dotWaiting: Brush("#FBBF24"),
                dotNeutral: Brush("#94A3B8"),
                activityBorder: Brush("#1EFFFFFF"),
                activityCardBackground: Brush("#12FFFFFF"),
                mutedAccent: Brush("#64748B"),
                thumbnailBackground: Brush("#0F131B"),
                hairlineBorder: Brush("#1AFFFFFF"),
                glassInnerTopHighlight: Brush("#32FFFFFF"),
                glassInnerBevelBrush: innerBevel,
                miniPillBackground: Brush("#18FFFFFF"),
                miniPillBorder: Brush("#24FFFFFF"),
                dockTrackBackground: Brush("#52000000"),
                dockTrackBorder: Brush("#1AFFFFFF"),
                dockLensBorder: Brush("#30FFFFFF"),
                orbBorder: Brush("#2EFFFFFF"),
                rippleNeutral: Brush("#72FFFFFF"),
                rippleError: Brush("#96F87171"),
                brandBim: bim,
                brandWright: wright,
                brandBimShine: Frozen(Lighten(bim.Color, 0.45)),
                brandWrightShine: Frozen(Lighten(wright.Color, 0.45)),
                opticalRimBrush: rim,
                glassMeniscusBrush: meniscus,
                orbSurfaceBrush: orb,
                dockLensBrush: lens,
                shadowColor: Color.FromRgb(0x02, 0x06, 0x17),
                shadowOuterBrush: Frozen(Color.FromArgb(0x22, 0x02, 0x06, 0x17)),
                shadowInnerBrush: Frozen(Color.FromArgb(0x3C, 0x02, 0x06, 0x17)));
        }

        private static Brush Linear(Point start, Point end, params GradientStop[] stops)
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = start,
                EndPoint = end,
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            foreach (var stop in stops)
                gradient.GradientStops.Add(stop);
            gradient.Freeze();
            return gradient;
        }

        internal static Color Lighten(Color color, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromArgb(
                color.A,
                (byte)(color.R + (255 - color.R) * amount),
                (byte)(color.G + (255 - color.G) * amount),
                (byte)(color.B + (255 - color.B) * amount));
        }

        private static SolidColorBrush Brush(string hex) => Frozen((Color)ColorConverter.ConvertFromString(hex));

        private static SolidColorBrush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>Visual status kind for the toast orb and ripple. First four match the dock columns; Waiting and Cancelled are non-counting notices.</summary>
    internal enum ToastEventKind { Success, Error, Capture, Report, Waiting, Cancelled }

    /// <summary>
    /// Neutral Pure WPF Optical Glass palette — supports both Sculpted Light Glass and
    /// Dark Smoked Glass with neutral specular rims and restrained semantic inks.
    /// </summary>
    internal static class McpToastTheme
    {
        // Exact half-height stadium caps on the 50 DIP resting pill so the curved ends join the straight edges seamlessly.
        public const double RestingOuterCornerRadius = 25.0;
        public const double RestingInnerCornerRadius = 23.5;
        /// <summary>Corners of the open card's body. The corners at its header keep the resting radius.</summary>
        public const double ExpandedBodyCornerRadius = 18.0;
        public const double OuterCornerRadius = RestingOuterCornerRadius;
        public const double InnerCornerRadius = RestingInnerCornerRadius;
        public const double RimThickness = 1.5;
        public const double MiniPillCornerRadius = 10.0;
        public const double DockCornerRadius = 10.0;
        public const double DockLensCornerRadius = 7.5;
        public const double SectionCornerRadius = 10.0;
        public const double ActivityCardCornerRadius = 8.0;

        public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable, Segoe UI, Noto Sans, Arial");
        public static readonly FontFamily IconFont = new FontFamily("Segoe MDL2 Assets");

        // Static default aliases (Sculpted Light) for previews and tests.
        public static SolidColorBrush Background => ToastPalette.Light.Background;
        public static SolidColorBrush Text => ToastPalette.Light.Text;
        public static SolidColorBrush TextSecondary => ToastPalette.Light.TextSecondary;
        public static SolidColorBrush CloseIcon => ToastPalette.Light.CloseIcon;
        public static SolidColorBrush CloseHoverBackground => ToastPalette.Light.CloseHoverBackground;
        public static SolidColorBrush CloseHoverBorder => ToastPalette.Light.CloseHoverBorder;
        public static SolidColorBrush Primary => ToastPalette.Light.Primary;
        public static SolidColorBrush Success => ToastPalette.Light.Success;
        public static SolidColorBrush Error => ToastPalette.Light.Error;
        public static SolidColorBrush Capture => ToastPalette.Light.Capture;
        public static SolidColorBrush DotSuccess => ToastPalette.Light.DotSuccess;
        public static SolidColorBrush DotError => ToastPalette.Light.DotError;
        public static SolidColorBrush DotCapture => ToastPalette.Light.DotCapture;
        public static SolidColorBrush ActivityBorder => ToastPalette.Light.ActivityBorder;
        public static SolidColorBrush ActivityCardBackground => ToastPalette.Light.ActivityCardBackground;
        public static SolidColorBrush MutedAccent => ToastPalette.Light.MutedAccent;
        public static SolidColorBrush ThumbnailBackground => ToastPalette.Light.ThumbnailBackground;
        public static SolidColorBrush HairlineBorder => ToastPalette.Light.HairlineBorder;
        public static SolidColorBrush GlassInnerTopHighlight => ToastPalette.Light.GlassInnerTopHighlight;
        public static SolidColorBrush DockTrackBackground => ToastPalette.Light.DockTrackBackground;
        public static SolidColorBrush DockTrackBorder => ToastPalette.Light.DockTrackBorder;
        public static SolidColorBrush DockLensBorder => ToastPalette.Light.DockLensBorder;
        public static SolidColorBrush OrbBorder => ToastPalette.Light.OrbBorder;
        public static SolidColorBrush RippleNeutral => ToastPalette.Light.RippleNeutral;
        public static SolidColorBrush RippleError => ToastPalette.Light.RippleError;
        public static Color ShadowColor => ToastPalette.Light.ShadowColor;
        public static SolidColorBrush BrandBim => ToastPalette.Light.BrandBim;
        public static SolidColorBrush BrandWright => ToastPalette.Light.BrandWright;
        public static SolidColorBrush BrandBimShine => ToastPalette.Light.BrandBimShine;
        public static SolidColorBrush BrandWrightShine => ToastPalette.Light.BrandWrightShine;

        private static readonly Brush[,] GlassSurfaceCache = new Brush[2,
            (PreferenceValues.MaxToastOpacityPercent - PreferenceValues.MinToastOpacityPercent) / PreferenceValues.ToastOpacityStepPercent + 1];

        public static Brush OpticalRimBrush => ToastPalette.Light.OpticalRimBrush;
        public static readonly Brush GlassSurfaceBrush = BuildGlassSurfaceBrush(PreferenceValues.DefaultToastOpacityPercent, isDark: false);
        public static Brush GlassMeniscusBrush => ToastPalette.Light.GlassMeniscusBrush;
        public static Brush OrbSurfaceBrush => ToastPalette.Light.OrbSurfaceBrush;
        public static Brush DockLensBrush => ToastPalette.Light.DockLensBrush;

        /// <summary>
        /// Returns the neutral optical glass rim for all outcomes — status is communicated
        /// through crisp semantic icon/dot inks rather than coloured card gradients.
        /// </summary>
        public static Brush BuildAccentBrush(McpToastViewModel vm, bool isDark = false) => ToastPalette.For(isDark).OpticalRimBrush;

        public static Brush BuildIconBrush(McpToastViewModel vm, bool isDark = false)
        {
            var palette = ToastPalette.For(isDark);
            return vm != null && !vm.Success ? palette.Error : palette.Success;
        }

        public static string GetIconGlyph(McpToastViewModel vm)
        {
            return vm != null && !vm.Success ? "\uE783" : "\uE73E";
        }

        /// <summary>
        /// Status colour for an event, taken from the palette's status dots so feedback matches the result rows:
        /// success green, failure red, capture blue, report violet, waiting amber, cancelled slate.
        /// </summary>
        internal static Color EventStatusColor(ToastPalette palette, ToastEventKind kind)
        {
            var brush = kind == ToastEventKind.Error ? palette.DotError
                : kind == ToastEventKind.Waiting ? palette.DotWaiting
                : kind == ToastEventKind.Cancelled ? palette.DotNeutral
                : kind == ToastEventKind.Report ? palette.DotReport
                : kind == ToastEventKind.Capture ? palette.DotCapture
                : palette.DotSuccess;
            return brush.Color;
        }

        /// <summary>Softer pastel tint of the status colour used for orb ripples.</summary>
        internal static Color EventWaveColor(ToastPalette palette, ToastEventKind kind, double pastelBlend = 0.28)
        {
            var baseColor = EventStatusColor(palette, kind);
            return ToastPalette.Lighten(baseColor, pastelBlend);
        }

        /// <summary>Frozen translucent pastel brush for a status tint.</summary>
        internal static SolidColorBrush EventWaveBrush(ToastPalette palette, ToastEventKind kind, byte alpha, double pastelBlend = 0.28)
        {
            var tinted = EventWaveColor(palette, kind, pastelBlend);
            var brush = new SolidColorBrush(Color.FromArgb(alpha, tinted.R, tinted.G, tinted.B));
            brush.Freeze();
            return brush;
        }

        private static readonly SolidColorBrush[,] OrbRippleCache = BuildOrbRippleCache();

        private static SolidColorBrush[,] BuildOrbRippleCache()
        {
            var kindCount = Enum.GetValues(typeof(ToastEventKind)).Length;
            var cache = new SolidColorBrush[2, kindCount];
            for (var theme = 0; theme < 2; theme++)
            {
                var palette = ToastPalette.For(theme == 1);
                var alpha = palette.IsDark ? (byte)0x88 : (byte)0x6C;
                var blend = palette.IsDark ? 0.24 : 0.18;
                for (var k = 0; k < kindCount; k++)
                    cache[theme, k] = EventWaveBrush(palette, (ToastEventKind)k, alpha, blend);
            }
            return cache;
        }

        /// <summary>Cached frozen soft pastel ripple brush for the status orb pulse ring.</summary>
        internal static SolidColorBrush OrbRippleBrush(ToastPalette palette, ToastEventKind kind)
            => OrbRippleCache[palette.IsDark ? 1 : 0, (int)kind];

        /// <summary>
        /// Builds (and caches) the frosted glass inner surface at <paramref name="opacityPercent"/> (50-100%, step 2).
        /// Uses pure vertical lighting (uniform across X) so the capsule never develops an optical waist pinch,
        /// and scales alpha linearly with the actual percentage (80% means ~80% alpha, 100% means 255).
        /// </summary>
        public static Brush BuildGlassSurfaceBrush(int opacityPercent, bool isDark = false)
        {
            var pct = PreferenceValues.ToastOpacityPercent(opacityPercent);
            var themeIndex = isDark ? 1 : 0;
            var slot = (pct - PreferenceValues.MinToastOpacityPercent) / PreferenceValues.ToastOpacityStepPercent;
            var cached = GlassSurfaceCache[themeIndex, slot];
            if (cached != null)
                return cached;
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            if (isDark)
            {
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, +6), 0x20, 0x27, 0x36), 0.00));
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, 0), 0x14, 0x19, 0x25), 0.38));
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, +6), 0x10, 0x14, 0x1E), 1.00));
            }
            else
            {
                // Cool alabaster tint separates Sculpted Light cleanly from pure #FFFFFF Revit drawings.
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, +8), 0xFC, 0xFD, 0xFF), 0.00));
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, 0), 0xF4, 0xF7, 0xFB), 0.38));
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(ScaleGlassAlpha(pct, +4), 0xEC, 0xF1, 0xF8), 1.00));
            }
            gradient.Freeze();
            GlassSurfaceCache[themeIndex, slot] = gradient;
            return gradient;
        }

        private static byte ScaleGlassAlpha(int percent, int delta)
        {
            if (percent >= PreferenceValues.MaxToastOpacityPercent)
                return 0xFF;
            var scaled = (int)Math.Round(255.0 * percent / 100.0) + delta;
            return (byte)(scaled < 0 ? 0 : (scaled > 255 ? 255 : scaled));
        }
    }
}
