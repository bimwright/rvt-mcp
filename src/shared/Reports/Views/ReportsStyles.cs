using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Views;

namespace RvtMcp.Plugin.Reports.Views
{
    // The plugin shells also compile RvtMcp.Plugin.Reports.Binding; name the WPF type explicitly.
    using Binding = System.Windows.Data.Binding;

    /// <summary>
    /// Reports-only palette and styles (Sculpted Light Glass &amp; Dark Smoked Glass).
    /// Brushes are frozen; each theme dictionary merges <see cref="BimwrightStyles.Dictionary"/> and adds the Reports chrome on top.
    /// </summary>
    internal static class ReportsStyles
    {
        public const string CaptionButtonKey = "ReportsCaptionButton";
        public const string CloseButtonKey = "ReportsCloseButton";
        public const string ModeButtonKey = "ReportsModeButton";
        public const string TitleIconButtonKey = "ReportsTitleIconButton";
        public const string FilterButtonKey = "ReportsFilterButton";
        public const string ListItemKey = "ReportsListItem";
        public const string FeedItemKey = "ReportsFeedItem";
        public const string CardHeaderKey = "ReportsCardHeader";
        public const string ChipButtonKey = "ReportsChipButton";
        public const string DangerButtonKey = "ReportsDangerButton";
        public const string QuickPreviewButtonKey = "ReportsQuickPreviewButton";
        public const string TextButtonKey = "ReportsTextButton";
        public const string ExpanderKey = "ReportsExpander";

        public static readonly FontFamily Ui = new FontFamily("Segoe UI");
        public static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");

        // Light-default static aliases (preserved for backwards-compatible direct callers & existing tests)
        public static SolidColorBrush Text => ReportsPalette.Light.Text;
        public static SolidColorBrush TextSecondary => ReportsPalette.Light.TextSecondary;
        public static SolidColorBrush Muted => ReportsPalette.Light.Muted;
        public static SolidColorBrush BorderBrush => ReportsPalette.Light.BorderBrush;
        public static SolidColorBrush BorderStrongBrush => ReportsPalette.Light.BorderStrongBrush;
        public static SolidColorBrush Surface => ReportsPalette.Light.Surface;
        public static SolidColorBrush Header => ReportsPalette.Light.Header;
        public static SolidColorBrush Side => ReportsPalette.Light.Side;
        public static SolidColorBrush Feed => ReportsPalette.Light.Feed;
        public static SolidColorBrush ItemDivider => ReportsPalette.Light.ItemDivider;
        public static SolidColorBrush CardOpenBorder => ReportsPalette.Light.CardOpenBorder;
        public static SolidColorBrush Primary => ReportsPalette.Light.Primary;
        public static SolidColorBrush PrimaryHover => ReportsPalette.Light.PrimaryHover;
        public static SolidColorBrush PrimarySoft => ReportsPalette.Light.PrimarySoft;
        public static SolidColorBrush CodeBackground => ReportsPalette.Light.CodeBackground;
        public static SolidColorBrush CodeBorder => ReportsPalette.Light.CodeBorder;
        public static SolidColorBrush TableHeader => ReportsPalette.Light.TableHeader;
        public static SolidColorBrush WarningText => ReportsPalette.Light.WarningText;
        public static SolidColorBrush DangerText => ReportsPalette.Light.DangerText;
        public static SolidColorBrush DangerBorder => ReportsPalette.Light.DangerBorder;
        public static SolidColorBrush DangerBackground => ReportsPalette.Light.DangerBackground;

        public static ToneColors AddedBadge => ReportsPalette.Light.AddedBadge;
        public static ToneColors ModifiedBadge => ReportsPalette.Light.ModifiedBadge;
        public static ToneColors DeletedBadge => ReportsPalette.Light.DeletedBadge;
        public static ToneColors NeutralBadge => ReportsPalette.Light.NeutralBadge;

        // One set per thread: a style belongs to the thread that made it, and ReportsWarmUp lays out a window on its own.
        [System.ThreadStatic] private static ResourceDictionary _lightDictionary, _darkDictionary;
        [System.ThreadStatic] private static Style _lightLinkStyle, _darkLinkStyle;
        [System.ThreadStatic] private static Style _lightCountBadgeStyle, _darkCountBadgeStyle;
        [System.ThreadStatic] private static Style _lightTagStyle, _darkTagStyle;

        public static ResourceDictionary Dictionary => DictionaryFor(ReportsPalette.Light);

        public static ResourceDictionary DictionaryFor(ReportsPalette palette)
        {
            var p = palette ?? ReportsPalette.Light;
            return p.IsDark
                ? (_darkDictionary ??= Parse(ReportsPalette.Dark))
                : (_lightDictionary ??= Parse(ReportsPalette.Light));
        }

        /// <summary>Unknown outcomes use the cancelled look.</summary>
        public static ToneColors Outcome(string outcome, ReportsPalette palette = null) =>
            (palette ?? ReportsPalette.Light).Outcome(outcome);

        public static ToneColors Status(ReportStatusTone tone, ReportsPalette palette = null) =>
            (palette ?? ReportsPalette.Light).Status(tone);

        public static Style LinkStyle => LinkStyleFor(ReportsPalette.Light);
        public static Style CountBadgeStyle => CountBadgeStyleFor(ReportsPalette.Light);
        public static Style TagStyle => TagStyleFor(ReportsPalette.Light);

        public static Style LinkStyleFor(ReportsPalette palette)
        {
            var p = palette ?? ReportsPalette.Light;
            return p.IsDark
                ? (_darkLinkStyle ??= CreateLinkStyle(ReportsPalette.Dark))
                : (_lightLinkStyle ??= CreateLinkStyle(ReportsPalette.Light));
        }

        public static Style CountBadgeStyleFor(ReportsPalette palette)
        {
            var p = palette ?? ReportsPalette.Light;
            return p.IsDark
                ? (_darkCountBadgeStyle ??= CreateBadgeStyle(false, ReportsPalette.Dark))
                : (_lightCountBadgeStyle ??= CreateBadgeStyle(false, ReportsPalette.Light));
        }

        public static Style TagStyleFor(ReportsPalette palette)
        {
            var p = palette ?? ReportsPalette.Light;
            return p.IsDark
                ? (_darkTagStyle ??= CreateBadgeStyle(true, ReportsPalette.Dark))
                : (_lightTagStyle ??= CreateBadgeStyle(true, ReportsPalette.Light));
        }

        public static Ellipse Dot(SolidColorBrush fill, double size) =>
            new Ellipse { Width = size, Height = size, Fill = fill, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>Outcome pill: dot, label, optical tinted background with subtle border.</summary>
        public static Border Pill(string outcome, string label, ReportsPalette palette = null)
        {
            var p = palette ?? ReportsPalette.Light;
            var colors = p.Outcome(outcome);
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = colors.Dot,
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                Foreground = colors.Text, VerticalAlignment = VerticalAlignment.Center });
            var pill = new Border
            {
                Background = colors.Background,
                BorderBrush = colors.Border ?? Brushes.Transparent,
                BorderThickness = new Thickness(colors.Border != null ? 1 : 0),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 1, 8, 1),
                Child = panel,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = "OutcomePill"
            };
            AutomationProperties.SetName(pill, label);
            return pill;
        }

        /// <summary>Small rounded count badge for the changes header and chip.</summary>
        public static Border Badge(string text, ToneColors colors) => new Border
        {
            Background = colors.Background,
            BorderBrush = colors.Border ?? Brushes.Transparent,
            BorderThickness = new Thickness(colors.Border != null ? 1 : 0),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(6, 0, 6, 0),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, Foreground = colors.Text, FontSize = 11.5, FontWeight = FontWeights.Medium, LineHeight = 17 }
        };

        /// <summary>"i" chip that marks the report as self-reported by the agent.</summary>
        public static Border SelfReportedChip(string text, ReportsPalette palette = null)
        {
            var p = palette ?? ReportsPalette.Light;
            var mark = new Border
            {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(6),
                Background = p.SelfChipIconBackground,
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "i", FontSize = 8.5, FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic,
                    Foreground = p.TextSecondary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(mark);
            panel.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = p.TextSecondary, VerticalAlignment = VerticalAlignment.Center });
            return new Border
            {
                Background = p.SelfChipBackground,
                BorderBrush = p.SelfChipBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 1, 8, 1),
                Child = panel,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = "SelfReported"
            };
        }

        /// <summary>Quick Preview toggle next to Delete: isolates/restores changed elements in the active Revit view.</summary>
        public static ToggleButton QuickPreviewButton(ReportsViewModel viewModel, ReportsPalette palette = null) =>
            new ReportQuickPreviewButton(viewModel, palette ?? ReportsPalette.Light);

        /// <summary>Delete next to Quick Preview: an "X" icon button; <see cref="SyncDeleteButton"/> sets its two-step state.</summary>
        public static Button DeleteButton(ICommand command) => new Button
        {
            Command = command, ToolTip = L.T("reports.delete.button"), Margin = new Thickness(3, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center
        };

        /// <summary>The "X" icon, or while the delete waits for its second click, the red confirm text in a button as wide as the text.</summary>
        public static void SyncDeleteButton(Button button, bool pending, string label, ReportsPalette palette = null)
        {
            var dict = DictionaryFor(palette);
            button.Style = (Style)dict[pending ? DangerButtonKey : BimwrightStyles.IconButtonKey];
            button.Content = pending ? label : "\uE711";
            AutomationProperties.SetName(button, label);
        }

        public static SolidColorBrush Brush(uint argb)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            brush.Freeze();
            return brush;
        }

        private static TextDecorationCollection Underline(SolidColorBrush brush, bool dotted)
        {
            var pen = new Pen(brush, 1);
            if (dotted) pen.DashStyle = new DashStyle(new double[] { 1, 2 }, 0);
            pen.Freeze();
            var decorations = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, pen, 1,
                TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel) };
            decorations.Freeze();
            return decorations;
        }

        private static Style CreateLinkStyle(ReportsPalette p)
        {
            var liveUnderline = Underline(p.LiveLinkUnderlineBrush, false);
            var dimUnderline = Underline(p.DimLinkUnderlineBrush, true);
            var style = new Style(typeof(Hyperlink));
            style.Setters.Add(new Setter(TextElement.ForegroundProperty, p.DimLink));
            style.Setters.Add(new Setter(Inline.TextDecorationsProperty, dimUnderline));
            style.Setters.Add(new Setter(FrameworkContentElement.CursorProperty, Cursors.Arrow));
            style.Setters.Add(new Setter(FrameworkContentElement.ToolTipProperty, new Binding(nameof(FrameworkContentElement.Tag)) { RelativeSource = RelativeSource.Self }));
            style.Setters.Add(new Setter(AutomationProperties.HelpTextProperty, new Binding(nameof(FrameworkContentElement.Tag)) { RelativeSource = RelativeSource.Self }));
            var live = new DataTrigger { Binding = new Binding(nameof(ReportLinkViewModel.IsLive)), Value = true };
            live.Setters.Add(new Setter(TextElement.ForegroundProperty, p.LiveLink));
            live.Setters.Add(new Setter(Inline.TextDecorationsProperty, liveUnderline));
            live.Setters.Add(new Setter(FrameworkContentElement.CursorProperty, Cursors.Hand));
            live.Setters.Add(new Setter(FrameworkContentElement.ToolTipProperty, null));
            live.Setters.Add(new Setter(AutomationProperties.HelpTextProperty, ""));
            style.Triggers.Add(live);
            var hover = new MultiDataTrigger();
            hover.Conditions.Add(new System.Windows.Condition(new Binding(nameof(ReportLinkViewModel.IsLive)), true));
            hover.Conditions.Add(new System.Windows.Condition(new Binding(nameof(ContentElement.IsMouseOver)) { RelativeSource = RelativeSource.Self }, true));
            hover.Setters.Add(new Setter(TextElement.BackgroundProperty, p.PrimarySoft));
            style.Triggers.Add(hover);
            style.Seal();
            return style;
        }

        private static Style CreateBadgeStyle(bool tag, ReportsPalette p)
        {
            var style = new Style(typeof(Border));
            style.Setters.Add(new Setter(Border.CornerRadiusProperty, new CornerRadius(7)));
            style.Setters.Add(new Setter(Border.PaddingProperty, new Thickness(5, 0, 5, 0)));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4, 0, 0, 0)));
            style.Setters.Add(new Setter(TextElement.FontSizeProperty, 10.0));
            style.Setters.Add(new Setter(TextElement.FontWeightProperty, tag ? FontWeights.Medium : FontWeights.SemiBold));
            style.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(tag ? 1 : 0)));
            style.Setters.Add(new Setter(Border.BorderBrushProperty, p.BorderBrush));
            style.Setters.Add(new Setter(Border.BackgroundProperty, tag ? Brushes.Transparent : p.SelfChipBackground));
            style.Setters.Add(new Setter(TextElement.ForegroundProperty, p.Muted));
            var live = new DataTrigger { Binding = new Binding(nameof(ReportLinkViewModel.IsLive)), Value = true };
            live.Setters.Add(new Setter(TextElement.ForegroundProperty, p.PrimaryHover));
            if (tag) live.Setters.Add(new Setter(Border.BorderBrushProperty, p.PrimaryBorder));
            else live.Setters.Add(new Setter(Border.BackgroundProperty, p.PrimarySoft));
            style.Triggers.Add(live);
            style.Seal();
            return style;
        }

        private static ResourceDictionary Parse(ReportsPalette p)
        {
            var topHighlightHex = p.IsDark ? "#1CFFFFFF" : "#F0FFFFFF";
            var darkControlsXaml = p.IsDark ? $@"
    <Style x:Key=""{BimwrightStyles.IconButtonKey}"" TargetType=""{{x:Type Button}}"">
        <Setter Property=""Width"" Value=""26""/>
        <Setter Property=""Height"" Value=""26""/>
        <Setter Property=""FontFamily"" Value=""Segoe MDL2 Assets""/>
        <Setter Property=""FontSize"" Value=""13""/>
        <Setter Property=""Foreground"" Value=""{p.HexTextSecondary}""/>
        <Setter Property=""Background"" Value=""{p.HexCardBackground}""/>
        <Setter Property=""BorderBrush"" Value=""{p.HexBorderStrong}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Button}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}""
                            BorderThickness=""1"" CornerRadius=""5"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexHoverBackground}""/>
                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexPrimaryBorder}""/>
                            <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.38""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>
    <Style x:Key=""{BimwrightStyles.ToolbarButtonKey}"" TargetType=""{{x:Type Button}}"">
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Padding"" Value=""10,4""/>
        <Setter Property=""Foreground"" Value=""{p.HexText}""/>
        <Setter Property=""Background"" Value=""{p.HexCardBackground}""/>
        <Setter Property=""BorderBrush"" Value=""{p.HexBorderStrong}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Button}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}""
                            BorderThickness=""1"" CornerRadius=""5"" Padding=""{{TemplateBinding Padding}}"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexHoverBackground}""/>
                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexPrimaryBorder}""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.38""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>
    <Style TargetType=""{{x:Type ComboBox}}"">
        <Setter Property=""Foreground"" Value=""{p.HexText}""/>
        <Setter Property=""Background"" Value=""{p.HexCardBackground}""/>
        <Setter Property=""BorderBrush"" Value=""{p.HexBorderStrong}""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Padding"" Value=""8,4""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ComboBox}}"">
                    <Grid>
                        <ToggleButton x:Name=""Toggle"" Focusable=""False"" ClickMode=""Press""
                                      IsChecked=""{{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={{RelativeSource TemplatedParent}}}}"">
                            <ToggleButton.Template>
                                <ControlTemplate TargetType=""{{x:Type ToggleButton}}"">
                                    <Border x:Name=""Chrome"" Background=""{p.HexCardBackground}"" BorderBrush=""{p.HexBorderStrong}""
                                            BorderThickness=""1"" CornerRadius=""5"">
                                        <Grid>
                                            <Grid.ColumnDefinitions>
                                                <ColumnDefinition Width=""*""/>
                                                <ColumnDefinition Width=""22""/>
                                            </Grid.ColumnDefinitions>
                                            <Path Grid.Column=""1"" Data=""M0,0 L4,4 L8,0 Z"" Fill=""{p.HexTextSecondary}""
                                                  HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                                        </Grid>
                                    </Border>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property=""IsMouseOver"" Value=""True"">
                                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexPrimaryBorder}""/>
                                        </Trigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </ToggleButton.Template>
                        </ToggleButton>
                        <ContentPresenter IsHitTestVisible=""False"" Content=""{{TemplateBinding SelectionBoxItem}}""
                                          ContentTemplate=""{{TemplateBinding SelectionBoxItemTemplate}}""
                                          Margin=""8,3,24,3"" VerticalAlignment=""Center"" HorizontalAlignment=""Left""/>
                        <Popup x:Name=""Popup"" Placement=""Bottom"" IsOpen=""{{TemplateBinding IsDropDownOpen}}""
                               AllowsTransparency=""True"" Focusable=""False"" PopupAnimation=""Fade"">
                            <Border MinWidth=""{{TemplateBinding ActualWidth}}"" MaxHeight=""200"" Margin=""0,2,0,0""
                                    Background=""{p.HexTooltipBackground}"" BorderBrush=""{p.HexTooltipBorder}"" BorderThickness=""1""
                                    CornerRadius=""6"" Padding=""2"">
                                <ScrollViewer>
                                    <StackPanel IsItemsHost=""True""/>
                                </ScrollViewer>
                            </Border>
                        </Popup>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
        <Setter Property=""ItemContainerStyle"">
            <Setter.Value>
                <Style TargetType=""{{x:Type ComboBoxItem}}"">
                    <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                    <Setter Property=""Padding"" Value=""8,5""/>
                    <Setter Property=""Cursor"" Value=""Hand""/>
                    <Setter Property=""Template"">
                        <Setter.Value>
                            <ControlTemplate TargetType=""{{x:Type ComboBoxItem}}"">
                                <Border x:Name=""ItemChrome"" Background=""Transparent"" CornerRadius=""4"" Padding=""{{TemplateBinding Padding}}"">
                                    <ContentPresenter/>
                                </Border>
                                <ControlTemplate.Triggers>
                                    <Trigger Property=""IsHighlighted"" Value=""True"">
                                        <Setter TargetName=""ItemChrome"" Property=""Background"" Value=""{p.HexHoverBackground}""/>
                                    </Trigger>
                                    <Trigger Property=""IsSelected"" Value=""True"">
                                        <Setter TargetName=""ItemChrome"" Property=""Background"" Value=""{p.HexPrimarySoft}""/>
                                        <Setter Property=""Foreground"" Value=""{p.HexPrimary}""/>
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
            </Setter.Value>
        </Setter>
    </Style>" : "";

            var xaml = $@"<ResourceDictionary
    xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
    {darkControlsXaml}

    <!-- Caption buttons: flat, hit-testable inside WindowChrome -->
    <Style x:Key=""ReportsCaptionButton"" TargetType=""{{x:Type Button}}"">
        <Setter Property=""Width"" Value=""38""/>
        <Setter Property=""Height"" Value=""31""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Foreground"" Value=""{p.HexTextSecondary}""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Button}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexHoverBackground}""/>
                            <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexPressedBackground}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>
    <Style x:Key=""ReportsCloseButton"" TargetType=""{{x:Type Button}}"" BasedOn=""{{StaticResource ReportsCaptionButton}}"">
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Button}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""#FFE81123""/>
                            <Setter Property=""Foreground"" Value=""#FFFFFFFF""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""#FFF1707A""/>
                            <Setter Property=""Foreground"" Value=""#FFFFFFFF""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Display-mode buttons in the title bar (sits above elastic GlassLens) -->
    <Style x:Key=""ReportsModeButton"" TargetType=""{{x:Type ToggleButton}}"">
        <Setter Property=""Width"" Value=""28""/>
        <Setter Property=""Height"" Value=""22""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Foreground"" Value=""{p.HexTextSecondary}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ToggleButton}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" CornerRadius=""4"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                        </Trigger>
                        <Trigger Property=""IsChecked"" Value=""True"">
                            <Setter Property=""Foreground"" Value=""{p.HexPrimary}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Borderless Optical Glass icon button in the title bar (Report Settings) -->
    <Style x:Key=""ReportsTitleIconButton"" TargetType=""{{x:Type ToggleButton}}"">
        <Setter Property=""Width"" Value=""28""/>
        <Setter Property=""Height"" Value=""24""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""BorderBrush"" Value=""Transparent""/>
        <Setter Property=""Foreground"" Value=""{p.HexTextSecondary}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ToggleButton}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}""
                            BorderThickness=""1"" CornerRadius=""5"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexHoverBackground}""/>
                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexBorder}""/>
                            <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                        </Trigger>
                        <Trigger Property=""IsChecked"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexPrimarySoft}""/>
                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexPrimaryBorder}""/>
                            <Setter Property=""Foreground"" Value=""{p.HexPrimary}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Segmented filter in wide mode (sits above elastic GlassLens) -->
    <Style x:Key=""ReportsFilterButton"" TargetType=""{{x:Type ToggleButton}}"">
        <Setter Property=""Padding"" Value=""6,4""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""FontWeight"" Value=""Medium""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Foreground"" Value=""{p.HexTextSecondary}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ToggleButton}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" CornerRadius=""4"" Padding=""{{TemplateBinding Padding}}"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                        </Trigger>
                        <Trigger Property=""IsChecked"" Value=""True"">
                            <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                            <Setter Property=""FontWeight"" Value=""SemiBold""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Quick preview toggle button (replaces Copy next to Delete) -->
    <Style x:Key=""ReportsQuickPreviewButton"" TargetType=""{{x:Type ToggleButton}}"">
        <Setter Property=""Width"" Value=""26""/>
        <Setter Property=""Height"" Value=""26""/>
        <Setter Property=""Background"" Value=""{p.HexCardBackground}""/>
        <Setter Property=""BorderBrush"" Value=""{p.HexBorderStrong}""/>
        <Setter Property=""Foreground"" Value=""{p.HexTextSecondary}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ToggleButton}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}""
                            BorderThickness=""1"" CornerRadius=""5"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexHoverBackground}""/>
                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexPrimaryBorder}""/>
                            <Setter Property=""Foreground"" Value=""{p.HexText}""/>
                        </Trigger>
                        <Trigger Property=""IsChecked"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexPrimarySoft}""/>
                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexPrimary}""/>
                            <Setter Property=""Foreground"" Value=""{p.HexPrimary}""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Opacity"" Value=""0.36""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Wide list row: optical glass card, tight 6px radius, no left vertical bar -->
    <Style x:Key=""ReportsListItem"" TargetType=""{{x:Type ListBoxItem}}"">
        <Setter Property=""HorizontalContentAlignment"" Value=""Stretch""/>
        <Setter Property=""AutomationProperties.Name"" Value=""{{Binding Summary}}""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ListBoxItem}}"">
                    <Grid Margin=""8,5,8,0"">
                        <Border x:Name=""Chrome"" Background=""{p.HexCardBackground}"" BorderThickness=""1"" CornerRadius=""6"" Padding=""10,8"">
                            <Border.BorderBrush>
                                <SolidColorBrush x:Name=""RowBorder"" Color=""{p.HexBorder}""/>
                            </Border.BorderBrush>
                            <Grid>
                                <Border Height=""1"" VerticalAlignment=""Top"" Margin=""-10,-8,-10,0"" Background=""{topHighlightHex}"" IsHitTestVisible=""False""/>
                                <ContentPresenter/>
                            </Grid>
                        </Border>
                        <Border x:Name=""SelectedRing"" BorderBrush=""{p.HexSelectedBorder}"" BorderThickness=""1"" CornerRadius=""6""
                                IsHitTestVisible=""False"" Visibility=""Collapsed""/>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Trigger.EnterActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <ColorAnimation Storyboard.TargetName=""RowBorder"" Storyboard.TargetProperty=""Color""
                                                        To=""{p.HexHoverBorder}"" Duration=""0:0:0.18""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <BeginStoryboard>
                                    <Storyboard>
                                        <ColorAnimation Storyboard.TargetName=""RowBorder"" Storyboard.TargetProperty=""Color""
                                                        To=""{p.HexBorder}"" Duration=""0:0:0.22""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.ExitActions>
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexCardHover}""/>
                        </Trigger>
                        <Trigger Property=""IsSelected"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexCardSelected}""/>
                            <Setter TargetName=""SelectedRing"" Property=""Visibility"" Value=""Visible""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Tooltips: optical glass card (6 px corners, soft shadow); Light keeps #FFFFFF background -->
    <Style TargetType=""{{x:Type ToolTip}}"">
        <Setter Property=""OverridesDefaultStyle"" Value=""True""/>
        <Setter Property=""FontFamily"" Value=""Segoe UI""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""{p.HexText}""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ToolTip}}"">
                    <Border Margin=""2,2,8,8"" MaxWidth=""360"" Background=""{p.HexTooltipBackground}"" BorderBrush=""{p.HexTooltipBorder}"" BorderThickness=""1""
                            CornerRadius=""6"" Padding=""10,7"" SnapsToDevicePixels=""True"">
                        <Border.Effect>
                            <DropShadowEffect Color=""{p.HexShadowColor}"" Direction=""270"" ShadowDepth=""2"" BlurRadius=""10"" Opacity=""0.35""/>
                        </Border.Effect>
                        <ContentPresenter>
                            <ContentPresenter.Resources>
                                <Style TargetType=""{{x:Type TextBlock}}"">
                                    <Setter Property=""TextWrapping"" Value=""Wrap""/>
                                </Style>
                            </ContentPresenter.Resources>
                        </ContentPresenter>
                    </Border>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Compact feed: the card owns focus and clicks, the container stays inert -->
    <Style x:Key=""ReportsFeedItem"" TargetType=""{{x:Type ListBoxItem}}"">
        <Setter Property=""HorizontalContentAlignment"" Value=""Stretch""/>
        <Setter Property=""Focusable"" Value=""False""/>
        <Setter Property=""Margin"" Value=""0,0,0,6""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type ListBoxItem}}"">
                    <ContentPresenter/>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""ReportsCardHeader"" TargetType=""{{x:Type Button}}"">
        <Setter Property=""HorizontalContentAlignment"" Value=""Stretch""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Foreground"" Value=""{p.HexText}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Button}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" CornerRadius=""6"" Padding=""10,8"">
                        <ContentPresenter HorizontalAlignment=""Stretch""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""Background"" Value=""{p.HexCardHover}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""ReportsChipButton"" TargetType=""{{x:Type Button}}"">
        <Setter Property=""FontSize"" Value=""11.5""/>
        <Setter Property=""Foreground"" Value=""{p.HexText}""/>
        <Setter Property=""Background"" Value=""{p.HexChipBackground}""/>
        <Setter Property=""BorderBrush"" Value=""{p.HexBorderStrong}""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""HorizontalAlignment"" Value=""Left""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Button}}"">
                    <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}""
                            BorderThickness=""1"" CornerRadius=""10"" Padding=""10,2"">
                        <ContentPresenter VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexPrimary}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Delete waiting for its second click -->
    <ControlTemplate x:Key=""ReportsDangerTemplate"" TargetType=""{{x:Type Button}}"">
        <Border x:Name=""Chrome"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}""
                BorderThickness=""1"" CornerRadius=""5"">
            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Margin=""{{TemplateBinding Padding}}""/>
        </Border>
        <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
                <Setter TargetName=""Chrome"" Property=""BorderBrush"" Value=""{p.HexDangerHoverBorder}""/>
            </Trigger>
        </ControlTemplate.Triggers>
    </ControlTemplate>

    <!-- Link-looking button (Show N more) -->
    <Style x:Key=""ReportsTextButton"" TargetType=""{{x:Type Button}}"">
        <Setter Property=""Foreground"" Value=""{p.HexPrimary}""/>
        <Setter Property=""FontSize"" Value=""11.5""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""HorizontalAlignment"" Value=""Left""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Button}}"">
                    <Border Background=""Transparent"" Padding=""0,2"">
                        <ContentPresenter x:Name=""Text""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter Property=""Foreground"" Value=""{p.HexPrimaryHover}""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Changes & History sections -->
    <Style x:Key=""ReportsExpander"" TargetType=""{{x:Type Expander}}"">
        <Setter Property=""Foreground"" Value=""{p.HexText}""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""{{x:Type Expander}}"">
                    <DockPanel>
                        <ToggleButton x:Name=""HeaderToggle"" DockPanel.Dock=""Top"" Cursor=""Hand""
                                      IsChecked=""{{Binding IsExpanded, Mode=TwoWay, RelativeSource={{RelativeSource TemplatedParent}}}}""
                                      Content=""{{TemplateBinding Header}}""
                                      AutomationProperties.Name=""{{Binding Tag, RelativeSource={{RelativeSource TemplatedParent}}}}"">
                            <ToggleButton.Template>
                                <ControlTemplate TargetType=""{{x:Type ToggleButton}}"">
                                    <Border x:Name=""HeadBg"" Background=""Transparent"" CornerRadius=""5"" Padding=""10,7"">
                                        <DockPanel>
                                            <Path x:Name=""Arrow"" DockPanel.Dock=""Left"" Data=""M0,0 L5,4 L0,8 Z"" Fill=""{p.HexArrowFill}""
                                                  Margin=""0,0,8,0"" VerticalAlignment=""Center"" RenderTransformOrigin=""0.5,0.5"">
                                                <Path.RenderTransform><RotateTransform Angle=""0""/></Path.RenderTransform>
                                            </Path>
                                            <ContentPresenter VerticalAlignment=""Center""/>
                                        </DockPanel>
                                    </Border>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property=""IsMouseOver"" Value=""True"">
                                            <Setter TargetName=""HeadBg"" Property=""Background"" Value=""{p.HexCardHover}""/>
                                        </Trigger>
                                        <Trigger Property=""IsChecked"" Value=""True"">
                                            <Setter TargetName=""Arrow"" Property=""RenderTransform"">
                                                <Setter.Value><RotateTransform Angle=""90""/></Setter.Value>
                                            </Setter>
                                        </Trigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </ToggleButton.Template>
                        </ToggleButton>
                        <ContentPresenter x:Name=""Body"" Visibility=""Collapsed""/>
                    </DockPanel>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsExpanded"" Value=""True"">
                            <Setter TargetName=""Body"" Property=""Visibility"" Value=""Visible""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>
</ResourceDictionary>";
            var own = (ResourceDictionary)XamlReader.Parse(xaml);
            var baseToolbar = (Style)(own.Contains(BimwrightStyles.ToolbarButtonKey)
                ? own[BimwrightStyles.ToolbarButtonKey]
                : BimwrightStyles.Dictionary[BimwrightStyles.ToolbarButtonKey]);
            var danger = new Style(typeof(Button), baseToolbar);
            danger.Setters.Add(new Setter(Control.ForegroundProperty, p.DangerText));
            danger.Setters.Add(new Setter(Control.BackgroundProperty, p.DangerBackground));
            danger.Setters.Add(new Setter(Control.BorderBrushProperty, p.DangerBorder));
            danger.Setters.Add(new Setter(Control.TemplateProperty, own["ReportsDangerTemplate"]));
            own.Add(DangerButtonKey, danger);
            var dictionary = new ResourceDictionary();
            dictionary.MergedDictionaries.Add(BimwrightStyles.Dictionary);
            dictionary.MergedDictionaries.Add(own);
            return dictionary;
        }

        internal sealed class ToneColors
        {
            public ToneColors(uint text, uint background, uint dot, uint border = 0)
            {
                Text = Brush(text);
                Background = Brush(background);
                Dot = Brush(dot == 0 ? text : dot);
                Border = border == 0 ? null : Brush(border);
            }
            public SolidColorBrush Text { get; }
            public SolidColorBrush Background { get; }
            public SolidColorBrush Dot { get; }
            public SolidColorBrush Border { get; }
        }
    }

    /// <summary>Outcome string → dot brush for list rows and cards (theme-aware via ConverterParameter).</summary>
    internal sealed class OutcomeDotConverter : IValueConverter
    {
        public static readonly OutcomeDotConverter Instance = new OutcomeDotConverter();
        public object Convert(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            ReportsStyles.Outcome(value as string, parameter as ReportsPalette).Dot;
        public object ConvertBack(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            Binding.DoNothing;
    }
}
