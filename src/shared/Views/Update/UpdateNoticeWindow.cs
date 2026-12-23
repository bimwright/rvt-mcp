using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Update;
using RvtMcp.Plugin.Views.Settings;

namespace RvtMcp.Plugin.Views.Update
{
    /// <summary>
    /// Small modeless "update available" card shown in the bottom-right corner of
    /// the work area. Never modal, never steals focus.
    /// </summary>
    public sealed class UpdateNoticeWindow : Window
    {
        private readonly UpdateInfo _info;
        private readonly string _prompt;
        private readonly Action<string> _skip;
        private bool _promptExpanded; // the prompt itself stays folded until the user wants to read it
        private Button _copy;

        /// <param name="skip">Remembers the skipped version; null writes it to the user's update state.</param>
        public UpdateNoticeWindow(UpdateInfo info, Action<string> skip = null)
        {
            _info = info ?? throw new ArgumentNullException(nameof(info));
            _skip = skip ?? (version => UpdateChecker.SkipVersion(version));
            _prompt = UpdateNoticeText.BuildAgentPrompt(info);

            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;
            Foreground = SettingsStyles.Text;
            Background = SettingsStyles.Background;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Resources.MergedDictionaries.Add(SettingsStyles.Create());
            BuildContent();

            Loaded += (_, __) => PlaceBottomRight();
            SizeChanged += (_, e) => KeepBottomRight(e);
            L.Changed += OnLanguageChanged;
            Closed += (_, __) => L.Changed -= OnLanguageChanged;
        }

        /// <summary>May run on a background thread. The card is built again in the new language and keeps its place.</summary>
        private void OnLanguageChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(BuildContent));

        private void BuildContent()
        {
            Title = T("update.title", "rvt-mcp update available");
            var root = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };

            // Header: version badge on the left; what is new is read on the release page.
            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pillText = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            pillText.Children.Add(new TextBlock
            {
                Text = _info.CurrentVersion,
                Foreground = SettingsStyles.Secondary,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            });
            pillText.Children.Add(new TextBlock
            {
                Text = " → ",
                Foreground = SettingsStyles.Secondary,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            });
            pillText.Children.Add(new TextBlock
            {
                Text = _info.LatestVersion,
                Foreground = SettingsStyles.Blue,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var versionPill = new Border
            {
                Background = SettingsStyles.NeutralFill,
                BorderBrush = SettingsStyles.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 3, 9, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = pillText,
            };
            Grid.SetColumn(versionPill, 0);
            header.Children.Add(versionPill);

            var openLink = new Button
            {
                Content = T("update.whatsNew", "What's new") + " ↗",
                Style = (Style)FindResource("Link"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            openLink.Click += (_, __) => OpenUrl(_info.ReleaseUrl);
            Grid.SetColumn(openLink, 1);
            header.Children.Add(openLink);
            root.Children.Add(header);

            root.Children.Add(new TextBlock
            {
                Text = T("update.message",
                    "A new version of rvt-mcp is available ({latest}). Copy the prompt below and paste it to your AI agent to update.",
                    ("latest", _info.LatestVersion)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });

            var promptLabel = T("update.previewPrompt", "Preview agent update prompt");
            var promptBox = new Border
            {
                Background = SettingsStyles.Surface,
                BorderBrush = SettingsStyles.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 4, 0, 10),
                Visibility = _promptExpanded ? Visibility.Visible : Visibility.Collapsed,
                Child = new TextBox
                {
                    Text = _prompt,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Foreground = SettingsStyles.Text,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    Padding = new Thickness(8, 6, 8, 6),
                },
            };
            var promptToggle = new Button
            {
                Content = (_promptExpanded ? "▾ " : "▸ ") + promptLabel,
                Style = (Style)FindResource("Link"),
                Foreground = SettingsStyles.Secondary,
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, _promptExpanded ? 0 : 8),
            };
            promptToggle.Click += (_, __) =>
            {
                _promptExpanded = !_promptExpanded;
                promptToggle.Content = (_promptExpanded ? "▾ " : "▸ ") + promptLabel;
                promptToggle.Margin = new Thickness(0, 0, 0, _promptExpanded ? 0 : 8);
                promptBox.Visibility = _promptExpanded ? Visibility.Visible : Visibility.Collapsed;
            };
            root.Children.Add(promptToggle);
            root.Children.Add(promptBox);

            // Footer: single guaranteed row — Skip link on left, primary Copy + Close on right.
            var footerDivider = new Border
            {
                BorderBrush = SettingsStyles.Line,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 10, 0, 0),
            };
            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var skipLink = new Button
            {
                Content = T("update.skip", "Skip this version"),
                Style = (Style)FindResource("Link"),
                Foreground = SettingsStyles.Secondary,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0),
            };
            skipLink.Click += (_, __) => { _skip(_info.LatestVersion); Close(); };
            Grid.SetColumn(skipLink, 0);
            footer.Children.Add(skipLink);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            _copy = new Button
            {
                Content = T("update.copyPrompt", "Copy prompt"),
                Style = (Style)FindResource("Primary"),
                Margin = new Thickness(0, 0, 8, 0),
                MinWidth = 92,
            };
            _copy.Click += (_, __) => CopyPrompt();
            var close = new Button
            {
                Content = T("update.close", "Close"),
                IsCancel = true,
                MinWidth = 64,
            };
            close.Click += (_, __) => Close();
            actions.Children.Add(_copy);
            actions.Children.Add(close);
            Grid.SetColumn(actions, 1);
            footer.Children.Add(actions);

            footerDivider.Child = footer;
            root.Children.Add(footerDivider);
            Content = root;

            // Longer languages get as much more width as their button row needs.
            footer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Width = Math.Max(336, footer.DesiredSize.Width);
        }

        // SettingsText falls back to the raw English text without filling placeholders.
        private static string T(string key, string fallback, params (string Name, object Value)[] args)
        {
            var text = SettingsText.Text(key, fallback, args);
            foreach (var (name, value) in args)
                text = text.Replace("{" + name + "}", Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
            return text;
        }

        private void CopyPrompt()
        {
            try
            {
                Clipboard.SetText(_prompt);
                _copy.Content = T("update.copied", "Copied ✓");
            }
            catch { }
        }

        private void PlaceBottomRight()
        {
            try
            {
                var area = SystemParameters.WorkArea;
                Left = area.Right - ActualWidth - 16;
                Top = area.Bottom - ActualHeight - 16;
            }
            catch { }
        }

        /// <summary>The prompt or another language changes the size: the corner the card sits in stays where it is.</summary>
        private void KeepBottomRight(SizeChangedEventArgs e)
        {
            if (!IsLoaded) return;
            Left += e.PreviousSize.Width - e.NewSize.Width;
            Top += e.PreviousSize.Height - e.NewSize.Height;
        }

        private static void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
    }
}
