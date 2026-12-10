using System.Windows;
using System.Windows.Media;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Views;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>
    /// Immutable frozen brush &amp; color token set for Agent Reports (Sculpted Light Glass and Dark Smoked Glass),
    /// synchronized with the Dynamic Island Toast palette.
    /// </summary>
    internal sealed class ReportsPalette
    {
        public bool IsDark { get; }

        // Window & Chrome
        public SolidColorBrush Surface { get; }
        public SolidColorBrush Header { get; }
        public Brush TitleBarBrush { get; }
        public SolidColorBrush Side { get; }
        public SolidColorBrush Feed { get; }
        public SolidColorBrush BorderBrush { get; }
        public SolidColorBrush BorderStrongBrush { get; }
        public SolidColorBrush ItemDivider { get; }
        public SolidColorBrush GlassInnerTopHighlight { get; }

        // Cards, Rows & Elastic GlassLens
        public SolidColorBrush CardBackground { get; }
        public SolidColorBrush CardHoverBackground { get; }
        public SolidColorBrush CardSelectedBackground { get; }
        public SolidColorBrush CardOpenBorder { get; }
        public SolidColorBrush LensTrackBackground { get; }
        public SolidColorBrush LensTrackBorder { get; }
        public Brush LensSurfaceBrush { get; }
        public SolidColorBrush LensBorder { get; }

        // Typography & Brand
        public SolidColorBrush Text { get; }
        public SolidColorBrush TextSecondary { get; }
        public SolidColorBrush Muted { get; }
        public SolidColorBrush BrandBim { get; }
        public SolidColorBrush BrandWright { get; }

        // Links, Code & Tables
        public SolidColorBrush Primary { get; }
        public SolidColorBrush PrimaryHover { get; }
        public SolidColorBrush PrimarySoft { get; }
        public SolidColorBrush PrimaryBorder { get; }
        public SolidColorBrush LiveLink { get; }
        public SolidColorBrush DimLink { get; }
        public SolidColorBrush LiveLinkUnderlineBrush { get; }
        public SolidColorBrush DimLinkUnderlineBrush { get; }
        public SolidColorBrush CodeBackground { get; }
        public SolidColorBrush CodeBorder { get; }
        public SolidColorBrush TableHeader { get; }
        public SolidColorBrush HistoryCardBackground { get; }

        // Semantic Controls
        public SolidColorBrush WarningText { get; }
        public SolidColorBrush DangerText { get; }
        public SolidColorBrush DangerBorder { get; }
        public SolidColorBrush DangerBackground { get; }
        public SolidColorBrush SelfChipBackground { get; }
        public SolidColorBrush SelfChipBorder { get; }
        public SolidColorBrush SelfChipIconBackground { get; }
        public SolidColorBrush TooltipBackground { get; }
        public SolidColorBrush TooltipBorder { get; }
        public SolidColorBrush NewPillBackground { get; }
        public SolidColorBrush NewPillBorder { get; }
        public SolidColorBrush NewPillForeground { get; }
        public Color ShadowColor { get; }
        public double ShadowOpacity { get; }

        // Badges, Outcomes & Status Tones
        public ReportsStyles.ToneColors AddedBadge { get; }
        public ReportsStyles.ToneColors ModifiedBadge { get; }
        public ReportsStyles.ToneColors DeletedBadge { get; }
        public ReportsStyles.ToneColors NeutralBadge { get; }

        public ReportsStyles.ToneColors Completed { get; }
        public ReportsStyles.ToneColors Failed { get; }
        public ReportsStyles.ToneColors Cancelled { get; }

        public ReportsStyles.ToneColors NeutralStatus { get; }
        public ReportsStyles.ToneColors SuccessStatus { get; }
        public ReportsStyles.ToneColors WarningStatus { get; }
        public ReportsStyles.ToneColors ErrorStatus { get; }

        // Hex strings for XAML ControlTemplate generation
        public string HexText { get; }
        public string HexTextSecondary { get; }
        public string HexMuted { get; }
        public string HexSurface { get; }
        public string HexCardBackground { get; }
        public string HexCardHover { get; }
        public string HexCardSelected { get; }
        public string HexBorder { get; }
        public string HexBorderStrong { get; }
        public string HexHoverBorder { get; }
        public string HexSelectedBorder { get; }
        public string HexHoverBackground { get; }
        public string HexPressedBackground { get; }
        public string HexPrimary { get; }
        public string HexPrimaryHover { get; }
        public string HexPrimarySoft { get; }
        public string HexPrimaryBorder { get; }
        public string HexChipBackground { get; }
        public string HexTooltipBackground { get; }
        public string HexTooltipBorder { get; }
        public string HexArrowFill { get; }
        public string HexDangerHoverBorder { get; }
        public string HexShadowColor { get; }

        public static readonly ReportsPalette Light = CreateLight();
        public static readonly ReportsPalette Dark = CreateDark();

        public static ReportsPalette For(bool isDark) => isDark ? Dark : Light;

        public ReportsStyles.ToneColors Outcome(string outcome) =>
            outcome == "completed" ? Completed : outcome == "failed" ? Failed : Cancelled;

        public ReportsStyles.ToneColors Status(ReportStatusTone tone) =>
            tone == ReportStatusTone.Success ? SuccessStatus : tone == ReportStatusTone.Warning ? WarningStatus
            : tone == ReportStatusTone.Error ? ErrorStatus : NeutralStatus;

        private ReportsPalette(
            bool isDark,
            SolidColorBrush surface, SolidColorBrush header, Brush titleBarBrush, SolidColorBrush side, SolidColorBrush feed,
            SolidColorBrush borderBrush, SolidColorBrush borderStrongBrush, SolidColorBrush itemDivider, SolidColorBrush glassInnerTopHighlight,
            SolidColorBrush cardBackground, SolidColorBrush cardHoverBackground, SolidColorBrush cardSelectedBackground, SolidColorBrush cardOpenBorder,
            SolidColorBrush lensTrackBackground, SolidColorBrush lensTrackBorder, Brush lensSurfaceBrush, SolidColorBrush lensBorder,
            SolidColorBrush text, SolidColorBrush textSecondary, SolidColorBrush muted, SolidColorBrush brandBim, SolidColorBrush brandWright,
            SolidColorBrush primary, SolidColorBrush primaryHover, SolidColorBrush primarySoft, SolidColorBrush primaryBorder,
            SolidColorBrush liveLink, SolidColorBrush dimLink, SolidColorBrush liveLinkUnderlineBrush, SolidColorBrush dimLinkUnderlineBrush,
            SolidColorBrush codeBackground, SolidColorBrush codeBorder, SolidColorBrush tableHeader, SolidColorBrush historyCardBackground,
            SolidColorBrush warningText, SolidColorBrush dangerText, SolidColorBrush dangerBorder, SolidColorBrush dangerBackground,
            SolidColorBrush selfChipBackground, SolidColorBrush selfChipBorder, SolidColorBrush selfChipIconBackground,
            SolidColorBrush tooltipBackground, SolidColorBrush tooltipBorder,
            SolidColorBrush newPillBackground, SolidColorBrush newPillBorder, SolidColorBrush newPillForeground,
            Color shadowColor, double shadowOpacity,
            ReportsStyles.ToneColors addedBadge, ReportsStyles.ToneColors modifiedBadge, ReportsStyles.ToneColors deletedBadge, ReportsStyles.ToneColors neutralBadge,
            ReportsStyles.ToneColors completed, ReportsStyles.ToneColors failed, ReportsStyles.ToneColors cancelled,
            ReportsStyles.ToneColors neutralStatus, ReportsStyles.ToneColors successStatus, ReportsStyles.ToneColors warningStatus, ReportsStyles.ToneColors errorStatus,
            string hexText, string hexTextSecondary, string hexMuted, string hexSurface, string hexCardBackground, string hexCardHover, string hexCardSelected,
            string hexBorder, string hexBorderStrong, string hexHoverBorder, string hexSelectedBorder,
            string hexHoverBackground, string hexPressedBackground, string hexPrimary, string hexPrimaryHover, string hexPrimarySoft, string hexPrimaryBorder,
            string hexChipBackground, string hexTooltipBackground, string hexTooltipBorder, string hexArrowFill, string hexDangerHoverBorder, string hexShadowColor)
        {
            IsDark = isDark;
            Surface = surface; Header = header; TitleBarBrush = titleBarBrush; Side = side; Feed = feed;
            BorderBrush = borderBrush; BorderStrongBrush = borderStrongBrush; ItemDivider = itemDivider; GlassInnerTopHighlight = glassInnerTopHighlight;
            CardBackground = cardBackground; CardHoverBackground = cardHoverBackground; CardSelectedBackground = cardSelectedBackground; CardOpenBorder = cardOpenBorder;
            LensTrackBackground = lensTrackBackground; LensTrackBorder = lensTrackBorder; LensSurfaceBrush = lensSurfaceBrush; LensBorder = lensBorder;
            Text = text; TextSecondary = textSecondary; Muted = muted; BrandBim = brandBim; BrandWright = brandWright;
            Primary = primary; PrimaryHover = primaryHover; PrimarySoft = primarySoft; PrimaryBorder = primaryBorder;
            LiveLink = liveLink; DimLink = dimLink; LiveLinkUnderlineBrush = liveLinkUnderlineBrush; DimLinkUnderlineBrush = dimLinkUnderlineBrush;
            CodeBackground = codeBackground; CodeBorder = codeBorder; TableHeader = tableHeader; HistoryCardBackground = historyCardBackground;
            WarningText = warningText; DangerText = dangerText; DangerBorder = dangerBorder; DangerBackground = dangerBackground;
            SelfChipBackground = selfChipBackground; SelfChipBorder = selfChipBorder; SelfChipIconBackground = selfChipIconBackground;
            TooltipBackground = tooltipBackground; TooltipBorder = tooltipBorder;
            NewPillBackground = newPillBackground; NewPillBorder = newPillBorder; NewPillForeground = newPillForeground;
            ShadowColor = shadowColor; ShadowOpacity = shadowOpacity;
            AddedBadge = addedBadge; ModifiedBadge = modifiedBadge; DeletedBadge = deletedBadge; NeutralBadge = neutralBadge;
            Completed = completed; Failed = failed; Cancelled = cancelled;
            NeutralStatus = neutralStatus; SuccessStatus = successStatus; WarningStatus = warningStatus; ErrorStatus = errorStatus;
            HexText = hexText; HexTextSecondary = hexTextSecondary; HexMuted = hexMuted; HexSurface = hexSurface;
            HexCardBackground = hexCardBackground; HexCardHover = hexCardHover; HexCardSelected = hexCardSelected;
            HexBorder = hexBorder; HexBorderStrong = hexBorderStrong; HexHoverBorder = hexHoverBorder; HexSelectedBorder = hexSelectedBorder;
            HexHoverBackground = hexHoverBackground; HexPressedBackground = hexPressedBackground; HexPrimary = hexPrimary; HexPrimaryHover = hexPrimaryHover;
            HexPrimarySoft = hexPrimarySoft; HexPrimaryBorder = hexPrimaryBorder; HexChipBackground = hexChipBackground;
            HexTooltipBackground = hexTooltipBackground; HexTooltipBorder = hexTooltipBorder; HexArrowFill = hexArrowFill;
            HexDangerHoverBorder = hexDangerHoverBorder; HexShadowColor = hexShadowColor;
        }

        private static ReportsPalette CreateLight()
        {
            var titleGrad = new LinearGradientBrush(
                Color.FromRgb(0xFB, 0xFC, 0xFE),
                Color.FromRgb(0xF1, 0xF5, 0xFA),
                new Point(0, 0), new Point(0, 1));
            titleGrad.Freeze();

            var lensGrad = new LinearGradientBrush(
                Color.FromRgb(0xFF, 0xFF, 0xFF),
                Color.FromRgb(0xF5, 0xF8, 0xFC),
                new Point(0, 0), new Point(0, 1));
            lensGrad.Freeze();

            var primary = Brush(0xFF007ACC);
            var muted = Brush(0xFF94A3B8);
            return new ReportsPalette(
                isDark: false,
                surface: Brush(0xFFFFFFFF),
                header: Brush(0xFFF7F8FA),
                titleBarBrush: titleGrad,
                side: Brush(0xFFF3F6FA),
                feed: Brush(0xFFEDF2F8),
                borderBrush: Brush(0xFFDCE3EC),
                borderStrongBrush: Brush(0xFFC2CDD9),
                itemDivider: Brush(0xFFE8EEF5),
                glassInnerTopHighlight: Brush(0xF2FFFFFF),
                cardBackground: Brush(0xFFFFFFFF),
                cardHoverBackground: Brush(0xFFF7FAFD),
                cardSelectedBackground: Brush(0xFFEAF4FC),
                cardOpenBorder: Brush(0xFF7FB6E0),
                lensTrackBackground: Brush(0xFFE6ECF4),
                lensTrackBorder: Brush(0xFFD2DCE8),
                lensSurfaceBrush: lensGrad,
                lensBorder: Brush(0xFFCBD6E2),
                text: Brush(0xFF1E293B),
                textSecondary: Brush(0xFF64748B),
                muted: muted,
                brandBim: ReportAssets.Navy,
                brandWright: ReportAssets.Green,
                primary: primary,
                primaryHover: Brush(0xFF005A9E),
                primarySoft: Brush(0xFFE3F0FA),
                primaryBorder: Brush(0xFF8CC4EC),
                liveLink: primary,
                dimLink: muted,
                liveLinkUnderlineBrush: Brush(0x59007ACC),
                dimLinkUnderlineBrush: Brush(0xFFCBD5E1),
                codeBackground: Brush(0xFFF1F5F9),
                codeBorder: Brush(0xFFDCE4EE),
                tableHeader: Brush(0xFFF4F7FB),
                historyCardBackground: Brush(0xFFF6F9FC),
                warningText: Brush(0xFF92400E),
                dangerText: Brush(0xFFB91C1C),
                dangerBorder: Brush(0xFFF3A9A9),
                dangerBackground: Brush(0xFFFFF5F5),
                selfChipBackground: Brush(0xFFF1F5F9),
                selfChipBorder: Brush(0xFFD5DFEA),
                selfChipIconBackground: Brush(0xFFDDE5EE),
                tooltipBackground: Brush(0xFFFFFFFF),
                tooltipBorder: Brush(0xFFD8E1EC),
                newPillBackground: Brush(0xFF007ACC),
                newPillBorder: Brush(0xFF4AA8E8),
                newPillForeground: Brush(0xFFFFFFFF),
                shadowColor: Color.FromArgb(0x24, 0x0F, 0x17, 0x2A),
                shadowOpacity: 0.32,
                addedBadge: new ReportsStyles.ToneColors(0xFF166534, 0xFFDCFCE7, 0, 0xFFBBF7D0),
                modifiedBadge: new ReportsStyles.ToneColors(0xFF00548C, 0xFFE0EFFA, 0, 0xFFBAE0FA),
                deletedBadge: new ReportsStyles.ToneColors(0xFF991B1B, 0xFFFEE2E2, 0, 0xFFFECACA),
                neutralBadge: new ReportsStyles.ToneColors(0xFF475569, 0xFFE8EEF5, 0, 0xFFD5DFEA),
                completed: new ReportsStyles.ToneColors(0xFF166534, 0xFFDCFCE7, 0xFF16A34A, 0xFFBBF7D0),
                failed: new ReportsStyles.ToneColors(0xFFB91C1C, 0xFFFEE2E2, 0xFFDC2626, 0xFFFECACA),
                cancelled: new ReportsStyles.ToneColors(0xFF475569, 0xFFE8EEF5, 0xFF94A3B8, 0xFFD5DFEA),
                // Keep exact Light status colors for compatibility with existing ReportsChecks assertions
                neutralStatus: new ReportsStyles.ToneColors(0xFF64748B, 0xFFF7F8FA, 0xFF94A3B8),
                successStatus: new ReportsStyles.ToneColors(0xFF00548C, 0xFFF7F8FA, 0xFF007ACC),
                warningStatus: new ReportsStyles.ToneColors(0xFF92400E, 0xFFFFFBEB, 0xFFD97706),
                errorStatus: new ReportsStyles.ToneColors(0xFFB91C1C, 0xFFFEF2F2, 0xFFDC2626),
                hexText: "#FF1E293B", hexTextSecondary: "#FF64748B", hexMuted: "#FF94A3B8", hexSurface: "#FFFFFFFF",
                hexCardBackground: "#FFFFFFFF", hexCardHover: "#FFF7FAFD", hexCardSelected: "#FFEAF4FC",
                hexBorder: "#FFDCE3EC", hexBorderStrong: "#FFC2CDD9", hexHoverBorder: "#FFA3CBEB", hexSelectedBorder: "#FF6DAEE0",
                hexHoverBackground: "#FFEBF1F7", hexPressedBackground: "#FFD5E0EC",
                hexPrimary: "#FF007ACC", hexPrimaryHover: "#FF005A9E", hexPrimarySoft: "#FFE3F0FA", hexPrimaryBorder: "#FF8CC4EC",
                hexChipBackground: "#FFF6F9FC", hexTooltipBackground: "#FFFFFFFF", hexTooltipBorder: "#FFD8E1EC",
                hexArrowFill: "#FF64748B", hexDangerHoverBorder: "#FFDC2626", hexShadowColor: "#240F172A");
        }

        private static ReportsPalette CreateDark()
        {
            var titleGrad = new LinearGradientBrush(
                Color.FromRgb(0x16, 0x20, 0x33),
                Color.FromRgb(0x10, 0x18, 0x27),
                new Point(0, 0), new Point(0, 1));
            titleGrad.Freeze();

            var lensGrad = new LinearGradientBrush(
                Color.FromRgb(0x24, 0x33, 0x4E),
                Color.FromRgb(0x1B, 0x27, 0x3D),
                new Point(0, 0), new Point(0, 1));
            lensGrad.Freeze();

            var primary = Brush(0xFF38BDF8);
            var muted = Brush(0xFF64748B);
            return new ReportsPalette(
                isDark: true,
                surface: Brush(0xFF101725),
                header: Brush(0xFF131C2D),
                titleBarBrush: titleGrad,
                side: Brush(0xFF0C121E),
                feed: Brush(0xFF090E18),
                borderBrush: Brush(0xFF233047),
                borderStrongBrush: Brush(0xFF334461),
                itemDivider: Brush(0xFF1C273B),
                glassInnerTopHighlight: Brush(0x22FFFFFF),
                cardBackground: Brush(0xFF151F32),
                cardHoverBackground: Brush(0xFF1B273E),
                cardSelectedBackground: Brush(0xFF1B2E48),
                cardOpenBorder: Brush(0xFF38BDF8),
                lensTrackBackground: Brush(0xFF0B111C),
                lensTrackBorder: Brush(0xFF223047),
                lensSurfaceBrush: lensGrad,
                lensBorder: Brush(0xFF3B4F70),
                text: Brush(0xFFF1F5F9),
                textSecondary: Brush(0xFF94A3B8),
                muted: muted,
                brandBim: Brush(0xFFCBD5E1),
                brandWright: Brush(0xFF34D399),
                primary: primary,
                primaryHover: Brush(0xFF7DD3FC),
                primarySoft: Brush(0x2638BDF8),
                primaryBorder: Brush(0x6638BDF8),
                liveLink: primary,
                dimLink: muted,
                liveLinkUnderlineBrush: Brush(0x6638BDF8),
                dimLinkUnderlineBrush: Brush(0xFF475569),
                codeBackground: Brush(0xFF0B111D),
                codeBorder: Brush(0xFF24324A),
                tableHeader: Brush(0xFF182438),
                historyCardBackground: Brush(0xFF0C1320),
                warningText: Brush(0xFFFBBF24),
                dangerText: Brush(0xFFFCA5A5),
                dangerBorder: Brush(0x99F87171),
                dangerBackground: Brush(0x33EF4444),
                selfChipBackground: Brush(0xFF1A2538),
                selfChipBorder: Brush(0xFF2C3C57),
                selfChipIconBackground: Brush(0xFF2B3B56),
                tooltipBackground: Brush(0xFF172235),
                tooltipBorder: Brush(0xFF314361),
                newPillBackground: Brush(0xFF0284C7),
                newPillBorder: Brush(0xFF38BDF8),
                newPillForeground: Brush(0xFFFFFFFF),
                shadowColor: Color.FromArgb(0x80, 0x00, 0x00, 0x00),
                shadowOpacity: 0.55,
                addedBadge: new ReportsStyles.ToneColors(0xFF34D399, 0x2610B981, 0, 0x5534D399),
                modifiedBadge: new ReportsStyles.ToneColors(0xFF38BDF8, 0x2638BDF8, 0, 0x5538BDF8),
                deletedBadge: new ReportsStyles.ToneColors(0xFFF87171, 0x26EF4444, 0, 0x55F87171),
                neutralBadge: new ReportsStyles.ToneColors(0xFF94A3B8, 0x2494A3B8, 0, 0x4494A3B8),
                completed: new ReportsStyles.ToneColors(0xFF34D399, 0x2610B981, 0xFF34D399, 0x5534D399),
                failed: new ReportsStyles.ToneColors(0xFFF87171, 0x26EF4444, 0xFFF87171, 0x55F87171),
                cancelled: new ReportsStyles.ToneColors(0xFFFBBF24, 0x26F59E0B, 0xFFFBBF24, 0x55FBBF24),
                neutralStatus: new ReportsStyles.ToneColors(0xFF94A3B8, 0xFF131C2D, 0xFF64748B),
                successStatus: new ReportsStyles.ToneColors(0xFF34D399, 0xFF102422, 0xFF34D399),
                warningStatus: new ReportsStyles.ToneColors(0xFFFBBF24, 0xFF261E11, 0xFFFBBF24),
                errorStatus: new ReportsStyles.ToneColors(0xFFF87171, 0xFF291419, 0xFFF87171),
                hexText: "#FFF1F5F9", hexTextSecondary: "#FF94A3B8", hexMuted: "#FF64748B", hexSurface: "#FF101725",
                hexCardBackground: "#FF151F32", hexCardHover: "#FF1B273E", hexCardSelected: "#FF1B2E48",
                hexBorder: "#FF233047", hexBorderStrong: "#FF334461", hexHoverBorder: "#FF3C577A", hexSelectedBorder: "#FF38BDF8",
                hexHoverBackground: "#FF1E2C44", hexPressedBackground: "#FF263754",
                hexPrimary: "#FF38BDF8", hexPrimaryHover: "#FF7DD3FC", hexPrimarySoft: "#2638BDF8", hexPrimaryBorder: "#6638BDF8",
                hexChipBackground: "#FF172235", hexTooltipBackground: "#FF172235", hexTooltipBorder: "#FF314361",
                hexArrowFill: "#FF94A3B8", hexDangerHoverBorder: "#FFF87171", hexShadowColor: "#80000000");
        }

        private static SolidColorBrush Brush(uint argb)
        {
            var brush = new SolidColorBrush(Color.FromArgb(
                (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            brush.Freeze();
            return brush;
        }
    }
}
