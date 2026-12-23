using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Views.Toast;

/// <summary>
/// Interactive production-window harness for testing Optical Glass, Dynamic Island, Light/Dark theme,
/// 50-100% opacity, multi-monitor drag, mid-drag tool bursts, capture thumbnail ratios, and report rows
/// without opening Revit.
/// </summary>
internal sealed class ToastPreview : Window
{
    private readonly ActivityAggregator _activity = new ActivityAggregator(() => 60);
    private readonly McpToastManager _manager;
    private readonly DispatcherTimer _sequence = new DispatcherTimer();
    private readonly DispatcherTimer _focusSteal = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    private readonly TextBlock _state = new TextBlock { Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium };
    private readonly ListBox _log = new ListBox { Height = 175 };
    private readonly Button _resetPosButton;
    private readonly ComboBox _cornerCombo;
    private readonly CheckBox _dragCheck;
    private readonly CheckBox _brandCheck;
    private readonly ComboBox _themeCombo;
    private readonly Slider _opacitySlider;
    private readonly TextBlock _opacityValue;

    private ToastPositionOptions _position = new ToastPositionOptions(right: false, bottom: false, dragEnabled: true);
    private string _toastTheme = PreferenceValues.DefaultToastTheme;
    private int _glassOpacity = PreferenceValues.DefaultToastOpacityPercent;
    private bool _showBranding = true;
    private bool _paused;
    private bool _syncingUi;
    private int _index;
    private int _captureVariant;
    private int _identityIndex;
    private int _streamRemaining;
    private bool _streamMode;
    private int _reportSeq;

    // Several hosts, to check that their cards are told apart at a glance.
    private readonly string[] _identities =
    {
        "Revit 2022 · Claude",
        "AutoCAD 2024 · Codex",
        "Navisworks 2025 · Claude",
        "Inventor 2026 · Antigravity",
        "Revit 2027 · Codex"
    };

    private readonly (string Name, bool Success, int? CaptureKind, bool IsReport)[] _commands =
    {
        ("Get Current View Info", true, null, false),
        ("List Levels", true, null, false),
        ("List Rooms", true, null, false),
        ("Capture View (16:9)", true, 0, false),
        ("Set Parameter", true, null, false),
        ("Create Wall", true, null, false),
        ("Set Element Phase", false, null, false),
        ("Capture View (3:4 Portrait)", true, 3, false),
        ("Move Elements", true, null, false),
        ("Agent sent a report", true, null, true)
    };

    internal static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new ToastPreview());
    }

    private ToastPreview()
    {
        _manager = new McpToastManager(Dispatcher, _activity,
            onOpenReport: id => Log("Report row clicked -> reportId=" + id + " (simulated ReportsWindow)."),
            showBranding: () => _showBranding,
            instanceIdentity: () => _identities[_identityIndex],
            motionEnabled: () => true,
            positionOptions: () => _position,
            positionChanged: saved =>
            {
                _position = saved;
                SyncPositionUi();
                Log(saved.HasOffset
                    ? $"Drag saved -> offset=({saved.OffsetX:0.#}, {saved.OffsetY:0.#}) DIP"
                    : "Position offset cleared.");
            },
            isPaused: () => _paused,
            setPaused: next =>
            {
                _paused = next;
                Log("Toast pause toggled from card -> " + (_paused ? "PAUSED" : "ACTIVE"));
                return _paused;
            },
            glassOpacity: () => _glassOpacity,
            darkTheme: () => PreferenceValues.ResolveToastDark(_toastTheme),
            onOpenSettings: () =>
            {
                Activate();
                Log("Settings gear clicked on toast footer -> focused preview controls.");
            });

        Title = "rvt-mcp — Interactive Toast Sandbox";
        Width = 720;
        Height = 680;
        MinWidth = 640;
        MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = McpToastTheme.UiFont;
        FontSize = 13;
        Background = McpToastTheme.Background;

        var root = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var panel = new StackPanel { Margin = new Thickness(20) };
        root.Content = panel;

        panel.Children.Add(new TextBlock
        {
            Text = "rvt-mcp Interactive Toast Sandbox",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Drives the real production WPF McpToastWindow and McpToastManager without Revit. " +
                   "Drag the toast across monitors, start \"Tool stream (12s)\" while dragging, switch Light/Dark, " +
                   "adjust Glass opacity (50-100%), or compare 16:9, 4:3, 1:1 and 3:4 capture frames.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = McpToastTheme.TextSecondary,
            Margin = new Thickness(0, 6, 0, 12)
        });

        // Row 1: Appearance & Placement controls
        var settingsRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        settingsRow.Children.Add(LabelText("Theme:"));
        _themeCombo = new ComboBox { Width = 96, Margin = new Thickness(4, 0, 14, 6), SelectedValuePath = "Tag" };
        _themeCombo.Items.Add(new ComboBoxItem { Content = "Light", Tag = PreferenceValues.ToastThemeLight });
        _themeCombo.Items.Add(new ComboBoxItem { Content = "Dark", Tag = PreferenceValues.ToastThemeDark });
        _themeCombo.SelectedValue = _toastTheme;
        _themeCombo.SelectionChanged += (_, __) =>
        {
            if (_syncingUi || !(_themeCombo.SelectedValue is string theme)) return;
            _toastTheme = PreferenceValues.ToastTheme(theme);
            _manager.ApplyDarkTheme();
            EnsureVisiblePreview("Appearance", _toastTheme == PreferenceValues.ToastThemeDark ? "Dark" : "Light");
            Log("Theme -> " + _toastTheme);
        };
        settingsRow.Children.Add(_themeCombo);

        settingsRow.Children.Add(LabelText("Glass opacity:"));
        _opacitySlider = new Slider
        {
            Minimum = PreferenceValues.MinToastOpacityPercent,
            Maximum = PreferenceValues.MaxToastOpacityPercent,
            TickFrequency = PreferenceValues.ToastOpacityStepPercent,
            SmallChange = PreferenceValues.ToastOpacityStepPercent,
            LargeChange = 10,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            Width = 120,
            Value = _glassOpacity,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 4, 6)
        };
        _opacityValue = new TextBlock
        {
            Text = _glassOpacity + "%",
            Width = 38,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 6)
        };
        _opacitySlider.ValueChanged += (_, __) =>
        {
            var pct = PreferenceValues.ToastOpacityPercent((int)Math.Round(_opacitySlider.Value));
            _glassOpacity = pct;
            _opacityValue.Text = pct + "%";
            _manager.ApplyGlassOpacity();
            EnsureVisiblePreview("Glass opacity", pct + "%");
        };
        settingsRow.Children.Add(_opacitySlider);
        settingsRow.Children.Add(_opacityValue);

        settingsRow.Children.Add(LabelText("Corner:"));
        _cornerCombo = new ComboBox { Width = 120, Margin = new Thickness(4, 0, 10, 6) };
        _cornerCombo.Items.Add("Top-Left");
        _cornerCombo.Items.Add("Top-Right");
        _cornerCombo.Items.Add("Bottom-Left");
        _cornerCombo.Items.Add("Bottom-Right");
        _cornerCombo.SelectedIndex = 0;
        _cornerCombo.SelectionChanged += (_, __) =>
        {
            if (_syncingUi) return;
            var idx = _cornerCombo.SelectedIndex;
            _position = _position.WithCorner(right: idx == 1 || idx == 3, bottom: idx == 2 || idx == 3);
            _manager.ApplyPosition();
            SyncPositionUi();
            Log("Corner -> " + _cornerCombo.SelectedItem);
        };
        settingsRow.Children.Add(_cornerCombo);
        panel.Children.Add(settingsRow);

        var toggleRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        _dragCheck = new CheckBox { Content = "Allow dragging", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 6) };
        _dragCheck.Checked += (_, __) => ApplyDragToggle(true);
        _dragCheck.Unchecked += (_, __) => ApplyDragToggle(false);
        toggleRow.Children.Add(_dragCheck);

        _brandCheck = new CheckBox { Content = "Show branding on hover", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 6) };
        _brandCheck.Checked += (_, __) => { _showBranding = true; _manager.ApplyShowBranding(); };
        _brandCheck.Unchecked += (_, __) => { _showBranding = false; _manager.ApplyShowBranding(); };
        toggleRow.Children.Add(_brandCheck);

        _resetPosButton = new Button { Content = "Reset position", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 6), IsEnabled = false };
        _resetPosButton.Click += (_, __) =>
        {
            _position = _position.WithOffset(null, null);
            _manager.ApplyPosition();
            SyncPositionUi();
            Log("Position reset to corner anchor.");
        };
        toggleRow.Children.Add(_resetPosButton);
        panel.Children.Add(toggleRow);

        // Row 2: Tool activity & drag-stress triggers
        panel.Children.Add(SectionLabel("Activity & Drag Stress Tests"));
        var actions = new WrapPanel();
        AddButton(actions, "Fresh open", () =>
        {
            Reset();
            Deliver("List Sheets", true, null, false);
        });
        AddButton(actions, "Switch app (new card)", () =>
        {
            _identityIndex = (_identityIndex + 1) % _identities.Length;
            Reset();
            Log("Host identity -> " + _identities[_identityIndex]);
            Deliver("List Sheets", true, null, false);
        });
        AddButton(actions, "Tool stream (12s) — drag me!", StartDragStressStream);
        AddButton(actions, "Steal focus in 2s (mid-drag)", () =>
        {
            _focusSteal.Stop();
            _focusSteal.Start();
            Log("Armed focus steal in 2s — start dragging the toast now!");
            _state.Text = "Focus steal armed (2s): grab and drag the toast now to verify commit-not-snap-back.";
        });
        AddButton(actions, "Replay 10", () => StartSequence(1000));
        AddButton(actions, "Burst 10", () => StartSequence(110));
        AddButton(actions, "+1 Success", () => Deliver("List Rooms", true, null, false));
        AddButton(actions, "+1 Error", () => Deliver("Set Parameter", false, null, false));
        AddButton(actions, "+1 Agent Report", () => Deliver("Agent sent a report", true, null, true));
        AddButton(actions, "Status card", () =>
        {
            StopSequence();
            _manager.DismissAllImmediate();
            _activity.Reset();
            _activity.ShowStatus("Agent connected", "rvt-mcp 2027 is ready (simulated)", 60);
            _manager.Render();
            Log("Showed status card (try dragging it while firing +1 Success to test deferred CardId switch).");
        });
        AddButton(actions, "Switch app (same card)", () =>
        {
            _identityIndex = (_identityIndex + 1) % _identities.Length;
            Log("Agent identity -> " + _identities[_identityIndex]);
            Deliver("Get Active View", true, null, false);
        });
        AddButton(actions, "Reset card", Reset);
        panel.Children.Add(actions);

        // Row 3: Thumbnail ratio triggers
        panel.Children.Add(SectionLabel("Capture Thumbnail Aspect Ratios (156 DIP transparent slot, tight hairline border)"));
        var captures = new WrapPanel();
        AddButton(captures, "Capture 16:9 (1280×720)", () => Deliver("Capture View (16:9)", true, 0, false));
        AddButton(captures, "Capture 4:3 (1024×768)", () => Deliver("Capture View (4:3)", true, 1, false));
        AddButton(captures, "Capture 1:1 (800×800)", () => Deliver("Capture View (1:1)", true, 2, false));
        AddButton(captures, "Capture 3:4 Portrait (600×800)", () => Deliver("Capture View (3:4)", true, 3, false));
        AddButton(captures, "Cycle next ratio", () => Deliver("Capture View", true, _captureVariant++ % 4, false));
        panel.Children.Add(captures);

        panel.Children.Add(_state);
        panel.Children.Add(_log);
        Content = root;

        _sequence.Tick += (_, __) =>
        {
            if (_streamMode)
            {
                if (_streamRemaining-- <= 0)
                {
                    _sequence.Stop();
                    _streamMode = false;
                    _state.Text = "Tool stream complete.";
                    return;
                }
                var step = _commands[_index++ % _commands.Length];
                Deliver(step.Name, step.Success, step.CaptureKind, step.IsReport);
                return;
            }
            var command = _commands[_index++];
            Deliver(command.Name, command.Success, command.CaptureKind, command.IsReport);
            if (_index == _commands.Length) _sequence.Stop();
        };

        _focusSteal.Tick += (_, __) =>
        {
            _focusSteal.Stop();
            Activate();
            Focus();
            Log("Focus/activation stolen by host window (simulated Revit tool dialog/view activation).");
            Deliver("Activate View", true, null, false);
        };

        Loaded += (_, __) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                _manager.SetOwnerHandle(hwnd);
            Deliver("List Sheets", true, null, false);
            _state.Text = "Ready — click 'Fresh open (test intro)' or 'Switch year & fresh open' to watch the compact host intro roll, or hover to expand.";
        };
        Closed += (_, __) =>
        {
            StopSequence();
            _focusSteal.Stop();
            _manager.DismissAllImmediate();
            _manager.Dispose();
        };
    }

    private static TextBlock LabelText(string text) => new TextBlock
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 2, 6)
    };

    private static TextBlock SectionLabel(string text) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = McpToastTheme.TextSecondary,
        Margin = new Thickness(0, 6, 0, 6)
    };

    private static void AddButton(Panel panel, string title, Action action)
    {
        var button = new Button { Content = title, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 8) };
        button.Click += (_, __) => action();
        panel.Children.Add(button);
    }

    private void ApplyDragToggle(bool enabled)
    {
        if (_syncingUi) return;
        _position = _position.WithDrag(enabled);
        _manager.ApplyPosition();
        SyncPositionUi();
        Log("Allow dragging -> " + enabled);
    }

    private void SyncPositionUi()
    {
        _syncingUi = true;
        try
        {
            _cornerCombo.SelectedIndex = (_position.Bottom ? 2 : 0) + (_position.Right ? 1 : 0);
            _dragCheck.IsChecked = _position.DragEnabled;
            _resetPosButton.IsEnabled = _position.HasOffset;
        }
        finally { _syncingUi = false; }
    }

    private void EnsureVisiblePreview(string title, string body)
    {
        if (_activity.IsShowingStatus)
        {
            if (_activity.UpdateVisibleStatus(title, body, 60))
                _manager.Render();
            return;
        }
        if (_activity.HasVisibleCard)
        {
            _activity.RearmVisible();
            return;
        }
        if (_activity.ShowStatus(title, body, 60))
            _manager.Render();
    }

    private void StartSequence(int interval)
    {
        Reset();
        _streamMode = false;
        _sequence.Interval = TimeSpan.FromMilliseconds(interval);
        _sequence.Start();
    }

    private void StartDragStressStream()
    {
        StopSequence();
        _streamMode = true;
        _streamRemaining = 26; // ~12 seconds at 450 ms
        _sequence.Interval = TimeSpan.FromMilliseconds(450);
        _sequence.Start();
        Deliver("List Elements", true, null, false);
        _state.Text = "Tool stream running (12s) — grab the toast header and drag freely across monitors!";
        Log("Started 12s tool stream for live drag stress testing.");
    }

    private void StopSequence()
    {
        _sequence.Stop();
        _streamMode = false;
    }

    private void Reset()
    {
        StopSequence();
        _focusSteal.Stop();
        _manager.DismissAllImmediate();
        _activity.Reset();
        _index = 0;
        _log.Items.Clear();
        _state.Text = "Cleared.";
    }

    private void Deliver(string name, bool success, int? captureKind, bool isReport)
    {
        string imagePath = captureKind.HasValue ? PreviewPng(captureKind.Value) : null;
        string reportId = isReport ? $"demo-report-{++_reportSeq:D3}" : null;
        string body = !success
            ? "Parameter is read-only (simulated)"
            : isReport
                ? "Completed 14 checks — click this row to open Reports"
                : captureKind.HasValue
                    ? "Saved view capture · Click thumbnail to open"
                    : "Completed cleanly (simulated)";
        _activity.RecordResult(name, body, success, imagePath, frameUsable: true, durationMs: 84, reportId: reportId);
        _manager.Render();
        Log($"MOCK {name} -> {(success ? "OK" : "ERROR")}{(captureKind.HasValue ? " + CAPTURE" : "")}{(isReport ? " + REPORT" : "")}");
        _state.Text = $"Latest: {name}" + (_position.HasOffset ? $" · offset ({_position.OffsetX:0.#}, {_position.OffsetY:0.#})" : "");
    }

    /// <summary>Generates crisp architectural mock captures in %TEMP% across 4 real aspect ratios.</summary>
    private static string PreviewPng(int variant)
    {
        string fileName;
        int width, height;
        string label;
        Color bg, accent;
        switch (variant % 4)
        {
            case 0:
                fileName = "rvtmcp-sandbox-16x9.png";
                width = 1280; height = 720; label = "3D Perspective · 16:9 (1280×720)";
                bg = Color.FromRgb(0xF6, 0xF8, 0xFB); accent = Color.FromRgb(0x1E, 0x5B, 0x99);
                break;
            case 1:
                fileName = "rvtmcp-sandbox-4x3.png";
                width = 1024; height = 768; label = "South Elevation · 4:3 (1024×768)";
                bg = Color.FromRgb(0xF8, 0xFA, 0xFC); accent = Color.FromRgb(0x2F, 0x7A, 0x4E);
                break;
            case 2:
                fileName = "rvtmcp-sandbox-1x1.png";
                width = 800; height = 800; label = "Cropped Floor Plan · 1:1 (800×800)";
                bg = Color.FromRgb(0xFA, 0xFB, 0xFD); accent = Color.FromRgb(0x7C, 0x3A, 0xED);
                break;
            default:
                fileName = "rvtmcp-sandbox-3x4.png";
                width = 600; height = 800; label = "Core Section · 3:4 Portrait (600×800)";
                bg = Color.FromRgb(0xF7, 0xF9, 0xFC); accent = Color.FromRgb(0xB4, 0x53, 0x09);
                break;
        }

        var path = Path.Combine(Path.GetTempPath(), fileName);
        if (File.Exists(path))
            return path;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, width, height));
            var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(0xDC, 0xE3, 0xEC)), 1.5);
            for (var x = 80; x < width; x += 120)
                dc.DrawLine(gridPen, new Point(x, 40), new Point(x, height - 40));
            for (var y = 80; y < height; y += 120)
                dc.DrawLine(gridPen, new Point(40, y), new Point(width - 40, y));

            var wallBrush = new SolidColorBrush(Color.FromArgb(0x2A, accent.R, accent.G, accent.B));
            var wallPen = new Pen(new SolidColorBrush(accent), 4);
            var padX = width * 0.14;
            var padY = height * 0.22;
            dc.DrawRectangle(wallBrush, wallPen, new Rect(padX, padY, width - 2 * padX, height - 2 * padY));
            dc.DrawLine(wallPen, new Point(padX, height * 0.55), new Point(width - padX, height * 0.55));
            dc.DrawLine(wallPen, new Point(width * 0.52, padY), new Point(width * 0.52, height - padY));

            dc.DrawRectangle(new SolidColorBrush(accent), null, new Rect(0, 0, width, 46));
            dc.DrawText(new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 22, Brushes.White, 1.0), new Point(18, 8));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path))
            encoder.Save(stream);
        return path;
    }

    private void Log(string message)
    {
        var line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
        _log.Items.Add(line);
        _log.ScrollIntoView(line);
        Console.WriteLine(line);
    }
}
