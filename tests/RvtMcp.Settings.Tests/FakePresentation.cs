using System;
using System.Windows.Input;
using RvtMcp.Plugin.Presentation;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using RvtMcp.Plugin.Views.Settings;

/// <summary>In-memory stand-in for the Revit adapter: same staged/immediate split, no disk.</summary>
internal sealed class FakeSettings : ISettingsPresentation
{
    private int _idle = 20;
    private bool _cache;
    private bool _preview;
    private bool _persist;
    private int _hours = 4;
    private string _warningPolicy = "rollback";
    public string SavedWarningPolicy = "rollback";
    public bool IsWarningPolicyWriteDisabled => false;
    public string WarningPolicy { get => _warningPolicy; set { _warningPolicy = value; Changed(); } }

    public FakeSettings()
    {
        ApplyCommand = new RelayCommand(() => Apply(), () => IsDirty);
        DiscardCommand = new RelayCommand(Cancel, () => IsDirty);
        RestartListenerCommand = new RelayCommand(RestartListener, () => IsListenerRunning);
        CopyPortCommand = new RelayCommand(CopyPort, () => CanCopyPort);
        ResetToastPositionCommand = new RelayCommand(() => SetToastPosition(ToastPosition.WithOffset(null, null)), () => ToastEnabled && ToastPosition.HasOffset);
    }
    public ICommand ApplyCommand { get; }
    public ICommand DiscardCommand { get; }
    public ICommand RestartListenerCommand { get; }
    public ICommand CopyPortCommand { get; }
    public ICommand ResetToastPositionCommand { get; }
    public SettingsApplyReport LastApplyReport { get; private set; }
    public string Feedback { get; private set; }
    public bool ToastRight { get => ToastPosition.Right; set => SetToastPosition(ToastPosition.WithCorner(value, ToastBottom)); }
    public bool ToastBottom { get => ToastPosition.Bottom; set => SetToastPosition(ToastPosition.WithCorner(ToastRight, value)); }
    public bool ToastDragEnabled { get => ToastPosition.DragEnabled; set => SetToastPosition(ToastPosition.WithDrag(value)); }
    public int SavedIdle = 20;
    public bool SavedCache;
    public bool SavedPreview;
    public bool SavedPersist;
    public int SavedHours = 4;
    /// <summary>Config key whose Apply write should fail.</summary>
    public string FailApplyKey;
    public int CopyCount;
    public int Port = 49891;
    public bool Disposed;

    public event PropertyChangedEventHandler PropertyChanged;
    public event EventHandler LanguageChanged;

    public int PropertyChangedSubscribers => PropertyChanged?.GetInvocationList().Length ?? 0;
    public int LanguageChangedSubscribers => LanguageChanged?.GetInvocationList().Length ?? 0;

    public SettingsSnapshot Snapshot { get; } = new SettingsSnapshot { LocaleSource = "Saved setting", LocaleEffective = "en" };
    private string _language = "auto";
    public string SelectedLanguage { get => _language; set { if (_language != value) { _language = value; Changed(); } } }
    public string EffectiveLanguage => "en";
    public bool IsLanguageWriteDisabled => false;
    private bool _toast = true;
    public bool ToastEnabled { get => _toast; set { if (_toast != value) { _toast = value; Changed(); } } }
    private bool _branding;
    public bool ShowBranding { get => _branding; set { if (_branding != value) { _branding = value; Changed(); } } }
    private int _toastOpacity = RvtMcp.Plugin.PreferenceValues.DefaultToastOpacityPercent;
    public int ToastOpacity { get => _toastOpacity; set { var n = RvtMcp.Plugin.PreferenceValues.ToastOpacityPercent(value); if (_toastOpacity != n) { _toastOpacity = n; OpacityPreviews++; Changed(); } } }
    public int OpacityPreviews;
    public int OpacityCommits;
    public int SavedToastOpacity = RvtMcp.Plugin.PreferenceValues.DefaultToastOpacityPercent;
    private string _toastTheme = RvtMcp.Plugin.PreferenceValues.DefaultToastTheme;
    public string ToastTheme { get => _toastTheme; set { var n = RvtMcp.Plugin.PreferenceValues.ToastTheme(value); if (_toastTheme != n) { _toastTheme = n; ThemeChanges++; Changed(); } } }
    public int ThemeChanges;
    private bool _snoozed;
    public bool ToastSnoozed { get => _snoozed; set { if (_snoozed != value) { _snoozed = value; Changed(); } } }
    public RvtMcp.Plugin.ToastPositionOptions ToastPosition { get; private set; } = new RvtMcp.Plugin.ToastPositionOptions();
    public int ToastIdleSeconds { get => _idle; set { _idle = value; Changed(); } }
    public bool CacheSendCodeBodies { get => _cache; set { _cache = value; Changed(); } }
    public bool EnablePreviewChanges { get => _preview; set { _preview = value; Changed(); } }
    public bool PersistSendCodeBodies { get => _persist; set { _persist = value; Changed(); } }
    public int PersistSendCodeBodiesHours { get => _hours; set { _hours = value; Changed(); } }
    public bool IsDirty => _idle != SavedIdle || _cache != SavedCache || _preview != SavedPreview || _persist != SavedPersist || _hours != SavedHours || _warningPolicy != SavedWarningPolicy;
    public string ImmediateWarning { get; private set; }
    public string ImmediateWarningKey { get; private set; }
    public string RevitYear { get; set; } = "2024";
    public string TransportKind { get; set; } = "TCP";
    private bool _running = true;
    public bool IsListenerRunning { get => _running; set { if (_running != value) { _running = value; if (!value) IsClientConnected = false; Changed(); } } }
    public bool IsClientConnected { get; set; } = true;
    public string ConnectionState => IsClientConnected ? "Connected" : IsListenerRunning ? "Waiting for MCP client" : "Listener stopped";
    public bool CanCopyPort => TransportKind == "TCP" && IsListenerRunning;
    public string PortText => CanCopyPort ? Port.ToString() : "Not applicable";

    public void SetToastEnabled(bool enabled)
    {
        ToastEnabled = enabled;
        Changed();
    }

    public void SetShowBranding(bool show)
    {
        ShowBranding = show;
        Changed();
    }

    public void CommitToastOpacity()
    {
        if (SavedToastOpacity == _toastOpacity) return;
        SavedToastOpacity = _toastOpacity;
        OpacityCommits++;
        Changed();
    }

    public void SetToastTheme(string theme)
    {
        ToastTheme = theme;
        Changed();
    }

    public void SetToastPosition(RvtMcp.Plugin.ToastPositionOptions options)
    {
        ToastPosition = options;
        Changed();
    }

    /// <summary>Stands in for a drag release saved on the toast thread.</summary>
    public void StoreDraggedOffset(double x, double y)
    {
        ToastPosition = ToastPosition.WithOffset(x, y);
        Changed();
    }

    public void SetLanguage(string language)
    {
        SelectedLanguage = language;
        Changed();
    }

    public void SetListenerRunning(bool running)
    {
        IsListenerRunning = running;
        if (!running) IsClientConnected = false;
        Changed();
    }

    public void RestartListener()
    {
        if (!IsListenerRunning) return;
        Port++;
        IsClientConnected = false;
        Changed();
    }

    public void CopyPort()
    {
        if (CanCopyPort) CopyCount++;
    }

    public SettingsApplyReport Apply()
    {
        var report = new SettingsApplyReport();
        void Commit(string key, Action save)
        {
            if (key == FailApplyKey)
            {
                var message = key + ": could not be saved";
                report.Failed.Add(message);
                report.FieldErrors[key] = message;
                return;
            }
            save();
            report.Applied.Add(key);
        }
        if (_idle != SavedIdle) Commit("toastIdleSeconds", () => SavedIdle = _idle);
        if (_cache != SavedCache) Commit("cacheSendCodeBodies", () => SavedCache = _cache);
        if (_preview != SavedPreview) Commit("enablePreviewChanges", () => SavedPreview = _preview);
        if (_persist != SavedPersist) Commit("persistSendCodeBodies", () => SavedPersist = _persist);
        if (_hours != SavedHours) Commit("persistSendCodeBodiesHours", () => SavedHours = _hours);
        if (_warningPolicy != SavedWarningPolicy) Commit("warningPolicy", () => SavedWarningPolicy = _warningPolicy);
        LastApplyReport = report;
        Feedback = report.Succeeded ? "Applied" : null;
        Changed();
        return report;
    }

    public void Cancel()
    {
        LastApplyReport = null;
        Feedback = null;
        _idle = SavedIdle;
        _cache = SavedCache;
        _preview = SavedPreview;
        _persist = SavedPersist;
        _hours = SavedHours;
        _warningPolicy = SavedWarningPolicy;
        Changed();
    }

    public void SetImmediateWarning(string key, string message)
    {
        ImmediateWarningKey = key;
        ImmediateWarning = message;
        Changed();
    }

    public void RaiseConnectionChanged() => Changed();
    public void RaiseLanguageChanged() => LanguageChanged?.Invoke(this, EventArgs.Empty);

    private void Changed()
    {
        if (IsDirty) Feedback = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        foreach (var command in new[] { ApplyCommand, DiscardCommand, RestartListenerCommand, CopyPortCommand, ResetToastPositionCommand })
            (command as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeTools : ISettingsToolsPresentation
{
    private static readonly (string Name, string Description, string Source, string Timeout)[] Sample =
    {
        ("revit_get_current_view_info", "Read the active view: type, scale, level and crop state.", "Built-in", "60 s"),
        ("revit_ai_element_filter", "Find elements by category, parameter values and spatial bounds.", "Built-in", "60 s"),
        ("revit_create_level", "Create levels at the given elevations in millimetres.", "Built-in", "60 s"),
        ("revit_open_model", "Open a .rvt, .rte or .rfa and make it active, or open it in the background.", "Built-in", "600 s (1–900 s)"),
        ("revit_export_pdf", "Export sheets or views to PDF with the chosen print settings.", "Built-in", "60 s"),
        ("revit_send_code_to_revit", "Run a C# snippet inside Revit as an escape hatch for unsupported workflows.", "Built-in", "60 s"),
        ("revit_switch_target", "Point the server at another running Revit year.", "Built-in", "—"),
        ("revit_tag_all_rooms", "Tag every untagged room in the active view.", "Built-in", "60 s"),
        ("wall_area_report", "Sum wall areas by type and level for the active model.", "Baked", "60 s"),
        ("door_fire_rating_audit", "List doors whose fire rating is missing or inconsistent with the wall.", "Baked", "60 s"),
    };

    public bool Disposed;
    public int RefreshCount;

    public FakeTools()
    {
        RefreshCommand = new RelayCommand(Refresh);
        Rows = new ObservableCollection<ToolRow>();
        SortBy("Name");
    }

    public event PropertyChangedEventHandler PropertyChanged;
    public ObservableCollection<ToolRow> Rows { get; }
    public string CountsText => "Built-in: 230 / 230 · Baked: 2";
    public string StatusText => string.Empty;
    public string StatusHelpText => null;
    public string SortColumn { get; private set; }
    public bool SortAscending { get; private set; } = true;
    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            _searchText = value ?? string.Empty;
            Rebuild();
        }
    }

    private string _selectedName;
    private bool _rebuilding;
    public ICommand RefreshCommand { get; }
    public ToolRow SelectedTool
    {
        get => Rows.FirstOrDefault(row => row.Name == _selectedName);
        set { if (!_rebuilding || value != null) _selectedName = value?.Name; }
    }
    public void Refresh()
    {
        RefreshCount++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountsText)));
    }

    public void SortBy(string column)
    {
        SortAscending = column == SortColumn ? !SortAscending : true;
        SortColumn = column;
        Rebuild();
    }

    private void Rebuild()
    {
        Func<(string Name, string Description, string Source, string Timeout), string> key = SortColumn switch
        {
            "Description" => t => t.Description,
            "Source" => t => t.Source,
            "Timeout" => t => t.Timeout,
            _ => t => t.Name,
        };
        var ordered = SortAscending ? Sample.OrderBy(key, StringComparer.Ordinal) : Sample.OrderByDescending(key, StringComparer.Ordinal);
        _rebuilding = true;
        Rows.Clear();
        var no = 0;
        foreach (var tool in ordered)
        {
            var row = new ToolRow { Name = tool.Name, Description = tool.Description, Source = tool.Source, TimeoutDisplay = tool.Timeout, TimeoutHelpText = "Server budget " + tool.Timeout + "; transport grace 5 s." };
            if (!row.MatchesQuery(_searchText)) continue;
            row.No = ++no;
            Rows.Add(row);
        }
        _rebuilding = false;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Rows)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedTool)));
    }

    public void Dispose() => Disposed = true;
}
