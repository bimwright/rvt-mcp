using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Failures;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// A9 3-layer config (aspect #3 §A9). Single POCO read by both processes:
    /// Server consumes <see cref="Target"/> / <see cref="Toolsets"/> / <see cref="ReadOnly"/>;
    /// Plugin consumes <see cref="AllowLanBind"/> / <see cref="EnableToolbaker"/>;
    /// ToolBaker adaptive services consume <see cref="EnableAdaptiveBake"/> /
    /// <see cref="CacheSendCodeBodies"/>.
    ///
    /// Precedence (high → low): CLI args > env vars (BIMWRIGHT_*) > JSON file.
    /// Fields stay nullable so "not set" is distinguishable from "explicitly default-valued";
    /// resolved defaults are exposed via the *OrDefault accessors.
    /// </summary>
    public class RvtMcpConfig
    {
        public const string EnvTarget                    = "BIMWRIGHT_TARGET";
        public const string EnvToolsets                  = "BIMWRIGHT_TOOLSETS";
        public const string EnvReadOnly                  = "BIMWRIGHT_READ_ONLY";
        public const string EnvAllowLanBind              = "BIMWRIGHT_ALLOW_LAN_BIND";
        public const string EnvEnableToolbaker           = "BIMWRIGHT_ENABLE_TOOLBAKER";
        public const string EnvEnableAdaptiveBake        = "BIMWRIGHT_ENABLE_ADAPTIVE_BAKE";
        public const string EnvCacheSendCodeBodies       = "BIMWRIGHT_CACHE_SEND_CODE_BODIES";
        public const string EnvEnablePreviewChanges      = "BIMWRIGHT_ENABLE_PREVIEW_CHANGES";
        public const string EnvEnableToast            = "BIMWRIGHT_ENABLE_TOAST";
        public const string EnvAutoStartTransport        = "BIMWRIGHT_AUTO_START_TRANSPORT";
        public const string EnvPersistSendCodeBodies     = "BIMWRIGHT_PERSIST_SEND_CODE_BODIES";
        public const string EnvPersistSendCodeBodiesTtl  = "BIMWRIGHT_PERSIST_SEND_CODE_BODIES_TTL";
        public const string EnvUiLanguage                = "BIMWRIGHT_UI_LANGUAGE";
        public const string EnvCaptureRoots              = "BIMWRIGHT_CAPTURE_ROOTS";
        public const string EnvEnableSendCode = "BIMWRIGHT_ENABLE_SEND_CODE";
        public const string EnvEnableUserSkills = "BIMWRIGHT_ENABLE_USER_SKILLS";
        public const string EnvEnableCallLog = "BIMWRIGHT_ENABLE_CALL_LOG";
        public const string EnvEnableChangeHistory = "BIMWRIGHT_ENABLE_CHANGE_HISTORY";
        public const string EnvEnableResponseGuard = "BIMWRIGHT_ENABLE_RESPONSE_GUARD";
        public const string EnvResponseWarnBytes = "BIMWRIGHT_RESPONSE_WARN_BYTES";
        public const string EnvResponseStrongWarnBytes = "BIMWRIGHT_RESPONSE_STRONG_WARN_BYTES";
        public const string EnvResponseBudgetBytes = "BIMWRIGHT_RESPONSE_BUDGET_BYTES";
        public const string EnvMaxResponseBytes = "BIMWRIGHT_MAX_RESPONSE_BYTES";
        public const string EnvSpillRetentionHours = "BIMWRIGHT_SPILL_RETENTION_HOURS";
        public const string EnvReportMediaMaxMb = "BIMWRIGHT_REPORT_MEDIA_MAX_MB";
        public const string EnvWarningPolicy = "BIMWRIGHT_WARNING_POLICY";
        public const string EnvFailureElementIndexLimit = "BIMWRIGHT_FAILURE_ELEMENT_INDEX_LIMIT";
        public const string EnvDisableUpdateCheck = "BIMWRIGHT_DISABLE_UPDATE_CHECK";

        public const bool DefaultReadOnly                  = false;
        public const bool DefaultAllowLanBind              = false;
        public const bool DefaultEnableToolbaker           = true;
        public const bool DefaultEnableAdaptiveBake        = false;
        public const bool DefaultCacheSendCodeBodies       = false;
        /// <summary>revit_preview_changes is experimental: registered only when the user turns it on.</summary>
        public const bool DefaultEnablePreviewChanges      = false;
        public const bool DefaultEnableToast               = true;
        public const bool DefaultAutoStartTransport        = true;
        public const bool DefaultShowBranding              = false;
        public const bool DefaultPersistSendCodeBodies     = false;
        public const bool DefaultDisableUpdateCheck        = false;
        public const int DefaultToastIdleSeconds           = PreferenceValues.DefaultToastIdleSeconds;
        public const int DefaultToastOpacity               = PreferenceValues.DefaultToastOpacityPercent;
        public const string DefaultToastTheme              = PreferenceValues.DefaultToastTheme;
        public const int DefaultPersistSendCodeBodiesHours = PreferenceValues.DefaultJournalHours;
        public const int DefaultReportRetentionDays        = 30;
        public const int MaxReportRetentionDays            = 3650;
        public const int DefaultReportMediaMaxMb           = 500;
        public const int MinReportMediaMaxMb               = 50;
        public const int MaxReportMediaMaxMb               = 4096;
        public const int DefaultSpillRetentionHours        = 36;
        public const int MaxSpillRetentionHours            = 24 * 365;
        public const int DefaultFailureElementIndexLimit   = FailureElementIndex.DefaultLimit;
        public const int MinFailureElementIndexLimit       = FailureElementIndex.MinLimit;
        public const int MaxFailureElementIndexLimit       = FailureElementIndex.MaxLimit;

        [JsonProperty("target")]
        public string Target { get; set; }

        [JsonProperty("toolsets")]
        public List<string> Toolsets { get; set; }

        [JsonProperty("readOnly")]
        public bool? ReadOnly { get; set; }

        [JsonProperty("enableSendCode")]
        public bool? EnableSendCode { get; set; }

        // Server only: serve and edit user-saved skills (default on). Not sent to the add-in.
        [JsonProperty("enableUserSkills")]
        public bool? EnableUserSkills { get; set; }

        [JsonProperty("enableCallLog")]
        public bool? EnableCallLog { get; set; }

        [JsonProperty("enableChangeHistory")]
        public bool? EnableChangeHistory { get; set; }

        [JsonProperty("enableResponseGuard")]
        public bool? EnableResponseGuard { get; set; }

        /// <summary>Only an explicit accept-and-log string enables warning acceptance; malformed values stay strict.</summary>
        [JsonProperty("warningPolicy")]
        public JToken WarningPolicy { get; set; }
        [JsonIgnore]
        public string WarningPolicyOrDefault => WarningPolicy?.Type == JTokenType.String
            ? WarningPolicyModes.Normalize(WarningPolicy.Value<string>()) : WarningPolicyModes.Rollback;
        // A gateway's startup JSON must not override later Settings edits. Only explicit env/CLI
        // choices travel; the host rereads the shared JSON at the start of each MCP call.
        [JsonIgnore]
        internal string WarningPolicyRuntimeOverride { get; set; }

        /// <summary>
        /// Maximum host-document element count indexed before MCP writes to classify existing
        /// elements in Revit failure messages (1-5000000, default 200000). Read leniently so
        /// malformed values fall back to the default without discarding other settings.
        /// </summary>
        [JsonProperty("failureElementIndexLimit")]
        public JToken FailureElementIndexLimit { get; set; }
        [JsonIgnore]
        public int FailureElementIndexLimitOrDefault => NormalizeFailureElementIndexLimit(FailureElementIndexLimit);
        // Same host-ownership contract as WarningPolicy: only explicit gateway env/CLI overrides travel.
        [JsonIgnore]
        internal int? FailureElementIndexLimitRuntimeOverride { get; set; }

        [JsonProperty("responseWarnBytes")]
        public int? ResponseWarnBytes { get; set; }

        [JsonProperty("responseStrongWarnBytes")]
        public int? ResponseStrongWarnBytes { get; set; }

        [JsonProperty("responseBudgetBytes")]
        public int? ResponseBudgetBytes { get; set; }

        [JsonProperty("maxResponseBytes")]
        public int? MaxResponseBytes { get; set; }

        [JsonProperty("reportRetentionDays")]
        public JToken ReportRetentionDays { get; set; }

        /// <summary>
        /// Global active quota for <c>report-media\</c> in MiB (50-4096, default 500). Read leniently:
        /// missing, non-numeric, or out-of-range values fall back to the default.
        /// </summary>
        [JsonProperty("reportMediaMaxMb")]
        public JToken ReportMediaMaxMb { get; set; }

        /// <summary>
        /// Hours a spill file is kept after it is written (default 36). Read leniently: a missing,
        /// non-numeric or out-of-range value means the default, so a bad edit never loses a spill.
        /// </summary>
        [JsonProperty("spillRetentionHours")]
        public JToken SpillRetentionHours { get; set; }

        /// <summary>
        /// Extra folders revit_capture_view_image may write into, beside %TEMP% and the captures
        /// folder: an array of absolute folders, or one string separated by ';'. Read by the plugin
        /// only, and leniently: an entry that is not an absolute local folder is dropped.
        /// </summary>
        [JsonProperty("captureRoots")]
        public JToken CaptureRoots { get; set; }

        [JsonIgnore]
        public IReadOnlyList<string> CaptureRootsOrEmpty => ReadCaptureRoots(CaptureRoots);

        internal static IReadOnlyList<string> ReadCaptureRoots(JToken value)
        {
            var roots = new List<string>();
            if (value == null) return roots;
            var entries = new List<string>();
            if (value.Type == JTokenType.String)
                entries.AddRange(((string)value ?? "").Split(';'));
            else if (value.Type == JTokenType.Array)
                foreach (var item in value)
                    if (item.Type == JTokenType.String) entries.Add((string)item);

            foreach (var entry in entries)
            {
                var text = Environment.ExpandEnvironmentVariables((entry ?? "").Trim());
                // A drive-relative ("C:folder"), relative, UNC or still-unexpanded entry is not a folder
                // the owner named unambiguously, so it grants nothing.
                if (text.Length < 3 || text[1] != ':' || (text[2] != '\\' && text[2] != '/') || text.Contains("%"))
                    continue;
                try
                {
                    var full = Path.GetFullPath(text);
                    if (!roots.Exists(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase)))
                        roots.Add(full);
                }
                catch { }
            }
            return roots;
        }

        [JsonProperty("allowLanBind")]
        public bool? AllowLanBind { get; set; }

        [JsonProperty("enableToolbaker")]
        public bool? EnableToolbaker { get; set; }

        [JsonProperty("enableAdaptiveBake")]
        public bool? EnableAdaptiveBake { get; set; }

        [JsonProperty("cacheSendCodeBodies")]
        public bool? CacheSendCodeBodies { get; set; }

        [JsonProperty("enablePreviewChanges")]
        public bool? EnablePreviewChanges { get; set; }

        [JsonProperty("enableToast")]
        public bool? EnableToast { get; set; }

        /// <summary>Startup preference updated by the user's MCP ribbon toggle, not by shutdown.</summary>
        [JsonProperty("autoStartTransport")]
        public bool? AutoStartTransport { get; set; }

        /// <summary>Show the activity-card wordmark and product prefix. Saved across Revit sessions.</summary>
        [JsonProperty("showBranding")]
        public bool? ShowBranding { get; set; }

        /// <summary>
        /// Local date ("yyyy-MM-dd") on which the owner paused activity toasts for the rest of the day. Every Revit on
        /// the machine reads it; toasts return at the next local midnight (ToastSnooze in the add-in).
        /// </summary>
        [JsonProperty("toastSnoozedDate")]
        public string ToastSnoozedDate { get; set; }

        /// <summary>Toast corner, horizontal: "left" (default) or "right". Unknown values mean left.</summary>
        [JsonProperty("toastHorizontalAlign")]
        public JToken ToastHorizontalAlign { get; set; }

        /// <summary>Toast corner, vertical: "top" (default) or "bottom". Unknown values mean top.</summary>
        [JsonProperty("toastVerticalAlign")]
        public JToken ToastVerticalAlign { get; set; }

        /// <summary>Allow dragging the card by its title row. On by default.</summary>
        [JsonProperty("toastDragEnabled")]
        public JToken ToastDragEnabled { get; set; }

        /// <summary>Saved drag offset <c>{ "x", "y" }</c> in DIPs, relative to the chosen corner.</summary>
        [JsonProperty("toastDragOffset")]
        public JToken ToastDragOffset { get; set; }

        /// <summary>Reports window <c>{ "mode", "wide", "compact" }</c>; each bounds is <c>{ left, top, width, height }</c> in DIPs.</summary>
        [JsonProperty("reportsWindow")]
        public JToken ReportsWindow { get; set; }

        /// <summary>The "From" name the Reports window's Share dialog last exported with; empty means none.</summary>
        [JsonProperty("reportsShareFrom")]
        public string ReportsShareFrom { get; set; }

        /// <summary>Idle duration for the single activity toast. Settings accepts 10, 20, 30, or 60 seconds.</summary>
        [JsonProperty("toastIdleSeconds")]
        public int? ToastIdleSeconds { get; set; }

        /// <summary>Frosted glass background opacity percentage (50-100, step 2; default 80).</summary>
        [JsonProperty("toastOpacity")]
        public int? ToastOpacity { get; set; }

        /// <summary>Toast and Reports appearance: "light" (default) or "dark".</summary>
        [JsonProperty("toastTheme")]
        public string ToastTheme { get; set; }

        [JsonProperty("persistSendCodeBodies")]
        public bool? PersistSendCodeBodies { get; set; }

        [JsonProperty("persistSendCodeBodiesUntil")]
        public string PersistSendCodeBodiesUntil { get; set; }

        /// <summary>Journal retention in hours, up to 14 days. Settings offers common hour/day presets.</summary>
        [JsonProperty("persistSendCodeBodiesHours")]
        public int? PersistSendCodeBodiesHours { get; set; }

        /// <summary>
        /// Set when TTL auto-expires. Sticky env=1 must not re-enable until CLI
        /// (or an explicit new enable that clears this flag) stamps a fresh Until.
        /// </summary>
        [JsonProperty("persistSendCodeBodiesRequiresExplicitEnable")]
        public bool? PersistSendCodeBodiesRequiresExplicitEnable { get; set; }

        /// <summary>
        /// Plugin UI language override: "auto" or a shipped locale code (en, ja, …).
        /// Read by the plugin only; the server ignores it.
        /// </summary>
        [JsonProperty("uiLanguage")]
        public string UiLanguage { get; set; }

        /// <summary>Disable GitHub release checks in both the server and the Revit add-in.</summary>
        [JsonProperty("disableUpdateCheck")]
        public bool? DisableUpdateCheck { get; set; }

        /// <summary>
        /// True when the config file existed on disk but could not be read or parsed as a valid
        /// JSON object. In this state the loader fails closed (read-only, send_code/ToolBaker/
        /// adaptive bake/LAN bind disabled) until the file is repaired or removed.
        /// </summary>
        [JsonIgnore]
        public bool IsConfigCorrupt { get; internal set; }

        /// <summary>Safe, path-free diagnostic message when <see cref="IsConfigCorrupt"/> is true.</summary>
        [JsonIgnore]
        public string ConfigLoadError { get; internal set; }

        public bool ReadOnlyOrDefault              => ReadOnly           ?? DefaultReadOnly;
        public bool EnableSendCodeOrDefault => !ReadOnlyOrDefault && (EnableSendCode ?? true);
        public bool EnableUserSkillsOrDefault => EnableUserSkills ?? true;
        public bool EnableCallLogOrDefault => EnableCallLog ?? false;
        public bool EnableChangeHistoryOrDefault => EnableChangeHistory ?? true;
        public bool EnableResponseGuardOrDefault => EnableResponseGuard ?? true;
        public int ResponseWarnBytesOrDefault => PositiveBytes(ResponseWarnBytes, 64 * 1024, "responseWarnBytes");
        public int ResponseStrongWarnBytesOrDefault => PositiveBytes(ResponseStrongWarnBytes, 256 * 1024, "responseStrongWarnBytes");
        public int ResponseBudgetBytesOrDefault => PositiveBytes(ResponseBudgetBytes, 700 * 1024, "responseBudgetBytes");
        public int MaxResponseBytesOrDefault => PositiveBytes(MaxResponseBytes, 1024 * 1024, "maxResponseBytes");

        public int ReportRetentionDaysOrDefault => NormalizeReportRetentionDays(ReportRetentionDays);

        public static int NormalizeReportRetentionDays(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.String))
                return DefaultReportRetentionDays;
            var text = value.Type == JTokenType.String ? value.Value<string>() : value.ToString(Formatting.None);
            return int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var days)
                && days >= 1 && days <= MaxReportRetentionDays ? days : DefaultReportRetentionDays;
        }

        public int ReportMediaMaxMbOrDefault => NormalizeReportMediaMaxMb(ReportMediaMaxMb);

        public static int NormalizeReportMediaMaxMb(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.String))
                return DefaultReportMediaMaxMb;
            var raw = value.Type == JTokenType.String
                ? value.Value<string>()
                : Convert.ToString((value as JValue)?.Value, System.Globalization.CultureInfo.InvariantCulture);
            var mb = ParseReportMediaMaxMb(raw);
            return mb ?? DefaultReportMediaMaxMb;
        }

        internal static int? ParseReportMediaMaxMb(string text)
        {
            if (!int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var mb))
                return null;
            return mb >= MinReportMediaMaxMb && mb <= MaxReportMediaMaxMb ? mb : (int?)null;
        }

        public int SpillRetentionHoursOrDefault => NormalizeSpillRetentionHours(SpillRetentionHours);

        public static int NormalizeSpillRetentionHours(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.String))
                return DefaultSpillRetentionHours;
            var hours = ParseSpillRetentionHours(value.Type == JTokenType.String
                ? value.Value<string>() : value.ToString(Formatting.None));
            return hours ?? DefaultSpillRetentionHours;
        }

        internal static int? ParseSpillRetentionHours(string text)
        {
            if (!int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var hours))
                return null;
            return hours >= 1 && hours <= MaxSpillRetentionHours ? hours : (int?)null;
        }

        public static int NormalizeFailureElementIndexLimit(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.String))
                return DefaultFailureElementIndexLimit;
            var limit = ParseFailureElementIndexLimit(value.Type == JTokenType.String
                ? value.Value<string>() : value.ToString(Formatting.None));
            return limit ?? DefaultFailureElementIndexLimit;
        }

        internal static int? ParseFailureElementIndexLimit(string text)
        {
            if (!int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var limit))
                return null;
            return limit >= MinFailureElementIndexLimit && limit <= MaxFailureElementIndexLimit ? limit : (int?)null;
        }

        private static int PositiveBytes(int? value, int fallback, string name)
        {
            if (value.HasValue && value.Value < 1024)
                throw new ArgumentException(name + " must be at least 1024 bytes.");
            return value ?? fallback;
        }

        public void ValidateResponseLimits()
        {
            if (ResponseWarnBytesOrDefault > ResponseStrongWarnBytesOrDefault
                || ResponseStrongWarnBytesOrDefault > ResponseBudgetBytesOrDefault
                || ResponseBudgetBytesOrDefault > MaxResponseBytesOrDefault)
                throw new ArgumentException("Response limits must satisfy warn <= strong warning <= budget <= transport cap.");
        }

        // Only session controls cross the authenticated server/plugin boundary. Host UI
        // and code-body retention settings remain owned by the plugin's local config.
        public RvtMcpConfig ToRuntimeOptions()
        {
            return new RvtMcpConfig
            {
                ReadOnly = ReadOnlyOrDefault,
                EnableSendCode = EnableSendCodeOrDefault,
                EnableToolbaker = EnableToolbakerOrDefault,
                EnableAdaptiveBake = EnableAdaptiveBakeOrDefault,
                EnableCallLog = EnableCallLogOrDefault,
                EnableChangeHistory = EnableChangeHistoryOrDefault,
                EnableResponseGuard = EnableResponseGuardOrDefault,
                ResponseWarnBytes = ResponseWarnBytesOrDefault,
                ResponseStrongWarnBytes = ResponseStrongWarnBytesOrDefault,
                ResponseBudgetBytes = ResponseBudgetBytesOrDefault,
                MaxResponseBytes = MaxResponseBytesOrDefault,
                SpillRetentionHours = new JValue(SpillRetentionHoursOrDefault),
                ReportMediaMaxMb = new JValue(ReportMediaMaxMbOrDefault),
                WarningPolicy = WarningPolicyRuntimeOverride == null ? null : new JValue(WarningPolicyRuntimeOverride),
                FailureElementIndexLimit = FailureElementIndexLimitRuntimeOverride.HasValue
                    ? new JValue(FailureElementIndexLimitRuntimeOverride.Value) : null
            };
        }

        public RvtMcpConfig WithRuntimeOptions(RvtMcpConfig runtime)
        {
            if (runtime == null) return this;
            var result = (RvtMcpConfig)MemberwiseClone();
            // A client may tighten read-only/send-code/toolbaker restrictions, never relax them.
            result.IsConfigCorrupt = IsConfigCorrupt || runtime.IsConfigCorrupt;
            result.ConfigLoadError = ConfigLoadError ?? runtime.ConfigLoadError;
            result.ReadOnly = ReadOnlyOrDefault || runtime.ReadOnlyOrDefault;
            result.EnableSendCode = EnableSendCodeOrDefault && runtime.EnableSendCodeOrDefault;
            result.EnableToolbaker = EnableToolbakerOrDefault && runtime.EnableToolbakerOrDefault;
            result.EnableAdaptiveBake = EnableAdaptiveBake == false
                ? false
                : (runtime.EnableAdaptiveBake ?? EnableAdaptiveBake);
            if (result.IsConfigCorrupt)
                EnforceFailClosedLock(result);
            result.EnableCallLog = runtime.EnableCallLog ?? EnableCallLog;
            result.EnableChangeHistory = runtime.EnableChangeHistory ?? EnableChangeHistory;
            result.EnableResponseGuard = runtime.EnableResponseGuard ?? EnableResponseGuard;
            result.ResponseWarnBytes = runtime.ResponseWarnBytes ?? ResponseWarnBytes;
            result.ResponseStrongWarnBytes = runtime.ResponseStrongWarnBytes ?? ResponseStrongWarnBytes;
            result.ResponseBudgetBytes = runtime.ResponseBudgetBytes ?? ResponseBudgetBytes;
            result.MaxResponseBytes = runtime.MaxResponseBytes ?? MaxResponseBytes;
            result.SpillRetentionHours = runtime.SpillRetentionHours ?? SpillRetentionHours;
            result.ReportMediaMaxMb = runtime.ReportMediaMaxMb ?? ReportMediaMaxMb;
            if (runtime.WarningPolicy != null && runtime.WarningPolicy.Type != JTokenType.Null)
                result.WarningPolicy = new JValue(runtime.WarningPolicyOrDefault);
            if (runtime.FailureElementIndexLimit != null && runtime.FailureElementIndexLimit.Type != JTokenType.Null)
                result.FailureElementIndexLimit = new JValue(runtime.FailureElementIndexLimitOrDefault);
            result.ValidateResponseLimits();
            return result;
        }
        public bool AllowLanBindOrDefault          => AllowLanBind       ?? DefaultAllowLanBind;
        public bool EnableToolbakerOrDefault       => EnableToolbaker    ?? DefaultEnableToolbaker;
        public bool EnableAdaptiveBakeOrDefault    => EnableAdaptiveBake ?? DefaultEnableAdaptiveBake;
        public bool CacheSendCodeBodiesOrDefault  => CacheSendCodeBodies ?? DefaultCacheSendCodeBodies;
        public bool EnablePreviewChangesOrDefault => EnablePreviewChanges ?? DefaultEnablePreviewChanges;
        public bool EnableToastOrDefault          => EnableToast       ?? DefaultEnableToast;
        public bool AutoStartTransportOrDefault   => AutoStartTransport ?? DefaultAutoStartTransport;
        public bool ShowBrandingOrDefault         => ShowBranding      ?? DefaultShowBranding;
        public bool DisableUpdateCheckOrDefault   => DisableUpdateCheck ?? DefaultDisableUpdateCheck;
        public ToastPositionOptions ToastPositionOrDefault => ReadToastPosition(
            ToastHorizontalAlign, ToastVerticalAlign, ToastDragEnabled, ToastDragOffset);
        // Plugin-only UI preference: kept off the runtime options sent with every request.
        [JsonIgnore]
        public ReportsWindowState ReportsWindowOrDefault => ReadReportsWindow(ReportsWindow);
        public int ToastIdleSecondsOrDefault      => NormalizeToastIdleSeconds(ToastIdleSeconds);
        public int ToastOpacityOrDefault          => NormalizeToastOpacity(ToastOpacity);
        public string ToastThemeOrDefault         => NormalizeToastTheme(ToastTheme);
        public int PersistSendCodeBodiesHoursOrDefault => NormalizePersistSendCodeBodiesHours(PersistSendCodeBodiesHours);

        public static int NormalizeToastIdleSeconds(int? seconds) => PreferenceValues.ToastIdleSeconds(seconds);
        public static int NormalizeToastOpacity(int? percent) => PreferenceValues.ToastOpacityPercent(percent);
        public static string NormalizeToastTheme(string theme) => PreferenceValues.ToastTheme(theme);

        public static int NormalizePersistSendCodeBodiesHours(int? hours) => PreferenceValues.JournalHours(hours);

        public bool IsPersistSendCodeBodiesActive(DateTimeOffset? now = null)
        {
            if (PersistSendCodeBodies != true) return false;
            if (!DateTimeOffset.TryParse(PersistSendCodeBodiesUntil, out var until)) return false;
            until = until.ToUniversalTime();
            return (now ?? DateTimeOffset.UtcNow) < until;
        }

        public static string DefaultConfigFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Bimwright", "rvt-mcp",
                "rvtmcp.config.json");

        /// <summary>Test hook: redirects every Load that does not pass an explicit path.</summary>
        internal static string ConfigFilePathOverride { get; set; }

        /// <summary>
        /// Load config from JSON → overlay env vars → overlay CLI args. Pass <c>null</c>
        /// for args to skip the CLI layer (plugin-process callers do this since Revit
        /// does not propagate Server args).
        /// </summary>
        public static RvtMcpConfig Load(string[] args = null, string configFilePath = null)
        {
            return Load(args, configFilePath, envLookup: null);
        }

        /// <summary>
        /// Read the settings snapshot without expiry cleanup, CLI processing, or any
        /// write-back. Environment variables are an in-memory overlay only. Settings
        /// uses this method while a dialog is open so merely opening the dialog cannot
        /// mutate the user's config or journal TTL.
        /// </summary>
        public static RvtMcpConfig LoadReadOnly(string configFilePath = null)
        {
            return LoadReadOnly(configFilePath, envLookup: null);
        }

        internal static RvtMcpConfig LoadReadOnly(string configFilePath, Func<string, string> envLookup)
        {
            var path = configFilePath ?? ConfigFilePathOverride ?? DefaultConfigFilePath;
            var config = LoadFromJsonFile(path) ?? new RvtMcpConfig();
            ApplyEnvVars(config, envLookup, configFilePath: null, allowPersistenceWriteBack: false);
            if (config.IsConfigCorrupt)
                EnforceFailClosedLock(config);
            return config;
        }

        internal static RvtMcpConfig Load(string[] args, string configFilePath, Func<string, string> envLookup)
        {
            var path = configFilePath ?? ConfigFilePathOverride ?? DefaultConfigFilePath;
            var config = LoadFromJsonFile(path)
                         ?? new RvtMcpConfig();

            // Check expiry on Load — clear and suppress sticky env re-enable.
            if (!config.IsConfigCorrupt && config.PersistSendCodeBodies == true)
            {
                var utcNow = DateTimeOffset.UtcNow;
                if (string.IsNullOrEmpty(config.PersistSendCodeBodiesUntil)
                    || !DateTimeOffset.TryParse(config.PersistSendCodeBodiesUntil, out var until)
                    || utcNow >= until.ToUniversalTime())
                {
                    config.PersistSendCodeBodies = null;
                    config.PersistSendCodeBodiesUntil = null;
                    config.PersistSendCodeBodiesRequiresExplicitEnable = true;
                    string cleanupError;
                    TryClearPersistSendCodeBodies(out cleanupError, path, requireExplicitEnable: true);
                }
            }

            ApplyEnvVars(config, envLookup, path, allowPersistenceWriteBack: !config.IsConfigCorrupt);
            if (args != null) ApplyCliArgs(config, args, path, allowPersistenceWriteBack: !config.IsConfigCorrupt);
            if (config.IsConfigCorrupt)
                EnforceFailClosedLock(config);
            return config;
        }

        /// <summary>
        /// Loads <paramref name="path"/> when present. Returns <c>null</c> only when the file does
        /// not exist (normal first-run). When the file exists but cannot be read or is not a valid
        /// JSON object (empty, malformed JSON, duplicate keys, JSON array/scalar, CSV text, type
        /// mismatch, out-of-range byte limits, trailing garbage, access denied, or directory at path),
        /// returns a fail-closed config with <see cref="IsConfigCorrupt"/> set to <c>true</c>.
        /// </summary>
        internal static RvtMcpConfig LoadFromJsonFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            if (Directory.Exists(path))
                return CreateFailClosed("CONFIG_CORRUPT: configuration path is a directory instead of a JSON file.");

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception)
            {
                return CreateFailClosed("CONFIG_CORRUPT: configuration file could not be read.");
            }

            if (!TryParseAndDeserializeStrictConfig(text, out _, out var config, out var parseError))
                return CreateFailClosed("CONFIG_CORRUPT: " + parseError);

            return config;
        }

        internal static RvtMcpConfig CreateFailClosed(string error)
        {
            var config = new RvtMcpConfig
            {
                IsConfigCorrupt = true,
                ConfigLoadError = string.IsNullOrWhiteSpace(error)
                    ? "CONFIG_CORRUPT: rvtmcp.config.json is unreadable or invalid JSON."
                    : error,
            };
            EnforceFailClosedLock(config);
            return config;
        }

        private static void EnforceFailClosedLock(RvtMcpConfig config)
        {
            config.ReadOnly = true;
            config.EnableSendCode = false;
            config.EnableToolbaker = false;
            config.EnableAdaptiveBake = false;
            config.AllowLanBind = false;
            config.CacheSendCodeBodies = false;
            config.EnablePreviewChanges = false;
            config.PersistSendCodeBodies = false;
            config.PersistSendCodeBodiesUntil = null;
            config.DisableUpdateCheck = true;
        }

        private static readonly string[] StrictSecurityBooleanKeys =
        {
            "readOnly",
            "enableSendCode",
            "enableToolbaker",
            "enableAdaptiveBake",
            "allowLanBind",
            "enablePreviewChanges",
            "disableUpdateCheck",
        };

        private static bool TryParseAndDeserializeStrictConfig(
            string text,
            out JObject root,
            out RvtMcpConfig config,
            out string error)
        {
            root = null;
            config = null;
            error = null;
            if (!TryParseStrictConfigObject(text, out var obj, out error))
                return false;

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in obj.Properties())
            {
                if (!seenKeys.Add(prop.Name))
                {
                    error = "configuration file contains duplicate keys.";
                    return false;
                }

                for (int i = 0; i < StrictSecurityBooleanKeys.Length; i++)
                {
                    if (string.Equals(prop.Name, StrictSecurityBooleanKeys[i], StringComparison.OrdinalIgnoreCase)
                        && prop.Value.Type != JTokenType.Boolean
                        && prop.Value.Type != JTokenType.Null)
                    {
                        error = $"configuration field '{StrictSecurityBooleanKeys[i]}' must be a JSON boolean.";
                        return false;
                    }
                }
            }

            try
            {
                var parsed = obj.ToObject<RvtMcpConfig>();
                if (parsed == null)
                {
                    error = "configuration file deserialized to null.";
                    return false;
                }
                parsed.ValidateResponseLimits();
                root = obj;
                config = parsed;
                return true;
            }
            catch (JsonException)
            {
                error = "configuration file contains incompatible field types.";
                return false;
            }
            catch (ArgumentException)
            {
                error = "configuration file contains out-of-range numeric limits.";
                return false;
            }
            catch (OverflowException)
            {
                error = "configuration file contains an out-of-range numeric value.";
                return false;
            }
            catch (Exception)
            {
                error = "configuration file could not be deserialized.";
                return false;
            }
        }

        private static bool TryParseStrictConfigObject(string text, out JObject root, out string error)
        {
            root = null;
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "configuration file is empty.";
                return false;
            }

            try
            {
                using (var textReader = new StringReader(text))
                using (var jsonReader = new JsonTextReader(textReader)
                {
                    // Until is a persisted string. Do not let Newtonsoft turn it into
                    // a local DateTime and then rewrite it with a different offset.
                    DateParseHandling = DateParseHandling.None,
                })
                {
                    var loadSettings = new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    };
                    var token = JToken.ReadFrom(jsonReader, loadSettings);
                    if (!(token is JObject obj))
                    {
                        error = "configuration root must be a JSON object.";
                        return false;
                    }

                    while (jsonReader.Read())
                    {
                        if (jsonReader.TokenType != JsonToken.Comment)
                        {
                            error = "configuration file contains unexpected trailing content.";
                            return false;
                        }
                    }

                    root = obj;
                    return true;
                }
            }
            catch (JsonException)
            {
                error = "configuration file is not valid JSON.";
                return false;
            }
        }

        internal static void ApplyEnvVars(RvtMcpConfig config, Func<string, string> lookup = null)
        {
            ApplyEnvVars(config, lookup, null, allowPersistenceWriteBack: true);
        }

        internal static void ApplyEnvVars(RvtMcpConfig config, Func<string, string> lookup, string configFilePath)
        {
            ApplyEnvVars(config, lookup, configFilePath, allowPersistenceWriteBack: true);
        }

        internal static void ApplyEnvVars(
            RvtMcpConfig config,
            Func<string, string> lookup,
            string configFilePath,
            bool allowPersistenceWriteBack)
        {
            lookup = lookup ?? Environment.GetEnvironmentVariable;

            var target = lookup(EnvTarget);
            if (!string.IsNullOrWhiteSpace(target)) config.Target = target.Trim();

            var toolsets = lookup(EnvToolsets);
            if (!string.IsNullOrWhiteSpace(toolsets)) config.Toolsets = ParseCsv(toolsets);

            var readOnly = ParseBool(lookup(EnvReadOnly));
            if (readOnly.HasValue) config.ReadOnly = readOnly;

            config.EnableSendCode = ParseBool(lookup(EnvEnableSendCode)) ?? config.EnableSendCode;
            config.EnableUserSkills = ParseBool(lookup(EnvEnableUserSkills)) ?? config.EnableUserSkills;
            config.EnableCallLog = ParseBool(lookup(EnvEnableCallLog)) ?? config.EnableCallLog;
            config.EnableChangeHistory = ParseBool(lookup(EnvEnableChangeHistory)) ?? config.EnableChangeHistory;
            config.EnableResponseGuard = ParseBool(lookup(EnvEnableResponseGuard)) ?? config.EnableResponseGuard;
            config.ResponseWarnBytes = ParseBytes(lookup(EnvResponseWarnBytes), EnvResponseWarnBytes) ?? config.ResponseWarnBytes;
            config.ResponseStrongWarnBytes = ParseBytes(lookup(EnvResponseStrongWarnBytes), EnvResponseStrongWarnBytes) ?? config.ResponseStrongWarnBytes;
            config.ResponseBudgetBytes = ParseBytes(lookup(EnvResponseBudgetBytes), EnvResponseBudgetBytes) ?? config.ResponseBudgetBytes;
            config.MaxResponseBytes = ParseBytes(lookup(EnvMaxResponseBytes), EnvMaxResponseBytes) ?? config.MaxResponseBytes;
            ApplySpillRetention(config, lookup(EnvSpillRetentionHours), EnvSpillRetentionHours);
            ApplyReportMediaMaxMb(config, lookup(EnvReportMediaMaxMb), EnvReportMediaMaxMb);
            var warningPolicy = lookup(EnvWarningPolicy);
            if (warningPolicy != null) ApplyWarningPolicyOverride(config, warningPolicy);
            var failureElementIndexLimit = lookup(EnvFailureElementIndexLimit);
            if (failureElementIndexLimit != null)
                ApplyFailureElementIndexLimitOverride(config, failureElementIndexLimit, EnvFailureElementIndexLimit);

            var allowLan = ParseBool(lookup(EnvAllowLanBind));
            if (allowLan.HasValue) config.AllowLanBind = allowLan;

            var enableBaker = ParseBool(lookup(EnvEnableToolbaker));
            if (enableBaker.HasValue) config.EnableToolbaker = enableBaker;

            var adaptiveBake = ParseBool(lookup(EnvEnableAdaptiveBake));
            if (adaptiveBake.HasValue) config.EnableAdaptiveBake = adaptiveBake;

            var cacheBodies = ParseBool(lookup(EnvCacheSendCodeBodies));
            if (cacheBodies.HasValue) config.CacheSendCodeBodies = cacheBodies;

            var previewChanges = ParseBool(lookup(EnvEnablePreviewChanges));
            if (previewChanges.HasValue) config.EnablePreviewChanges = previewChanges;

            var enableToast = ParseBool(lookup(EnvEnableToast));
            if (enableToast.HasValue) config.EnableToast = enableToast;

            var autoStartTransport = ParseBool(lookup(EnvAutoStartTransport));
            if (autoStartTransport.HasValue) config.AutoStartTransport = autoStartTransport;

            var disableUpdateCheck = ParseBool(lookup(EnvDisableUpdateCheck));
            if (disableUpdateCheck.HasValue) config.DisableUpdateCheck = disableUpdateCheck;

            // BIMWRIGHT_UI_LANGUAGE is a Revit.exe process env var (Windows user/machine);
            // the env block in MCP client configs reaches the server, not the plugin.
            var uiLanguage = lookup(EnvUiLanguage);
            if (!string.IsNullOrWhiteSpace(uiLanguage)) config.UiLanguage = uiLanguage.Trim();

            var captureRoots = lookup(EnvCaptureRoots);
            if (!string.IsNullOrWhiteSpace(captureRoots)) config.CaptureRoots = new JValue(captureRoots);

            var persistEnv = lookup(EnvPersistSendCodeBodies);
            if (!string.IsNullOrWhiteSpace(persistEnv))
            {
                var val = ParseBool(persistEnv);
                if (val == true)
                {
                    // Already active with a valid Until — do not reset the clock on every Load.
                    // After TTL expiry, sticky env=1 must not revive without explicit CLI enable.
                    if (!config.IsPersistSendCodeBodiesActive()
                        && config.PersistSendCodeBodiesRequiresExplicitEnable != true)
                    {
                        var ttlStr = lookup(EnvPersistSendCodeBodiesTtl);
                        var ttl = TimeSpan.FromHours(config.PersistSendCodeBodiesHoursOrDefault);
                        if (!string.IsNullOrWhiteSpace(ttlStr) && PersistSendCodeTtl.TryParse(ttlStr, out var parsedTtl))
                        {
                            var clamped = PersistSendCodeTtl.Clamp(parsedTtl);
                            if (clamped != parsedTtl)
                                Console.Error.WriteLine($"[rvt-mcp] persist send_code TTL '{ttlStr}' clamped to {FormatTtl(clamped)} (allowed 1h-14d).");
                            ttl = clamped;
                        }
                        var until = DateTimeOffset.UtcNow.Add(ttl);
                        config.PersistSendCodeBodies = true;
                        config.PersistSendCodeBodiesUntil = PersistSendCodeTtl.FormatIsoUntil(until);
                        config.PersistSendCodeBodiesRequiresExplicitEnable = false;
                        if (allowPersistenceWriteBack)
                        {
                            string saveError;
                            TrySavePersistSendCodeBodies(true, until, out saveError, configFilePath);
                        }
                    }
                }
                else if (val == false)
                {
                    config.PersistSendCodeBodies = false;
                    config.PersistSendCodeBodiesUntil = null;
                    config.PersistSendCodeBodiesRequiresExplicitEnable = null;
                    if (allowPersistenceWriteBack)
                    {
                        string clearError;
                        TryClearPersistSendCodeBodies(out clearError, configFilePath, requireExplicitEnable: false);
                    }
                }
            }
        }

        internal static void ApplyCliArgs(RvtMcpConfig config, string[] args)
        {
            ApplyCliArgs(config, args, null, allowPersistenceWriteBack: true);
        }

        internal static void ApplyCliArgs(RvtMcpConfig config, string[] args, string configFilePath, bool allowPersistenceWriteBack = true)
        {
            if (args == null) return;
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                switch (arg)
                {
                    case "--target":
                        if (i + 1 < args.Length) config.Target = args[++i];
                        break;
                    case "--toolsets":
                        if (i + 1 < args.Length) config.Toolsets = ParseCsv(args[++i]);
                        break;
                    case "--read-only":
                        config.ReadOnly = true;
                        break;
                    case "--enable-send-code": config.EnableSendCode = true; break;
                    case "--disable-send-code": config.EnableSendCode = false; break;
                    case "--enable-user-skills": config.EnableUserSkills = true; break;
                    case "--disable-user-skills": config.EnableUserSkills = false; break;
                    case "--enable-call-log": config.EnableCallLog = true; break;
                    case "--disable-call-log": config.EnableCallLog = false; break;
                    case "--enable-change-history": config.EnableChangeHistory = true; break;
                    case "--disable-change-history": config.EnableChangeHistory = false; break;
                    case "--enable-response-guard": config.EnableResponseGuard = true; break;
                    case "--disable-response-guard": config.EnableResponseGuard = false; break;
                    case "--response-warn-bytes": config.ResponseWarnBytes = ReadBytes(args, ref i); break;
                    case "--response-strong-warn-bytes": config.ResponseStrongWarnBytes = ReadBytes(args, ref i); break;
                    case "--response-budget-bytes": config.ResponseBudgetBytes = ReadBytes(args, ref i); break;
                    case "--max-response-bytes": config.MaxResponseBytes = ReadBytes(args, ref i); break;
                    case "--spill-retention-hours":
                        ApplySpillRetention(config, i + 1 < args.Length ? args[++i] : null, arg);
                        break;
                    case "--report-media-max-mb":
                        ApplyReportMediaMaxMb(config, i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                            ? args[++i] : null, arg);
                        break;
                    case "--warning-policy":
                        ApplyWarningPolicyOverride(config, i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                            ? args[++i] : null);
                        break;
                    case "--failure-element-index-limit":
                        ApplyFailureElementIndexLimitOverride(config, i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                            ? args[++i] : null, arg);
                        break;
                    case "--allow-lan-bind":
                        config.AllowLanBind = true;
                        break;
                    case "--enable-toolbaker":
                        config.EnableToolbaker = true;
                        break;
                    case "--disable-toolbaker":
                        config.EnableToolbaker = false;
                        break;
                    case "--enable-adaptive-bake":
                        config.EnableAdaptiveBake = true;
                        break;
                    case "--disable-adaptive-bake":
                        config.EnableAdaptiveBake = false;
                        break;
                    case "--cache-send-code-bodies":
                        config.CacheSendCodeBodies = true;
                        break;
                    case "--no-cache-send-code-bodies":
                        config.CacheSendCodeBodies = false;
                        break;
                    case "--enable-preview-changes":
                        config.EnablePreviewChanges = true;
                        break;
                    case "--disable-preview-changes":
                        config.EnablePreviewChanges = false;
                        break;
                    case "--disable-update-check":
                        config.DisableUpdateCheck = true;
                        break;
                    case "--enable-update-check":
                        config.DisableUpdateCheck = false;
                        break;
                    case "--persist-send-code-bodies":
                        {
                            var ttl = TimeSpan.FromHours(config.PersistSendCodeBodiesHoursOrDefault);
                            var until = DateTimeOffset.UtcNow.Add(ttl);
                            config.PersistSendCodeBodies = true;
                            config.PersistSendCodeBodiesUntil = PersistSendCodeTtl.FormatIsoUntil(until);
                            config.PersistSendCodeBodiesRequiresExplicitEnable = false;
                            if (allowPersistenceWriteBack)
                            {
                                string saveError;
                                TrySavePersistSendCodeBodies(true, until, out saveError, configFilePath);
                            }
                        }
                        break;
                    case "--persist-send-code-bodies-for":
                        if (i + 1 < args.Length)
                        {
                            var ttlStr = args[++i];
                            var ttl = TimeSpan.FromHours(config.PersistSendCodeBodiesHoursOrDefault);
                            if (PersistSendCodeTtl.TryParse(ttlStr, out var parsedTtl))
                            {
                                var clamped = PersistSendCodeTtl.Clamp(parsedTtl);
                                if (clamped != parsedTtl)
                                    Console.Error.WriteLine($"[rvt-mcp] persist send_code TTL '{ttlStr}' clamped to {FormatTtl(clamped)} (allowed 1h-14d).");
                                ttl = clamped;
                            }
                            else
                            {
                                Console.Error.WriteLine($"[rvt-mcp] invalid persist send_code TTL '{ttlStr}'; using default {FormatTtl(PersistSendCodeTtl.Default)}.");
                            }
                            var until = DateTimeOffset.UtcNow.Add(ttl);
                            config.PersistSendCodeBodies = true;
                            config.PersistSendCodeBodiesUntil = PersistSendCodeTtl.FormatIsoUntil(until);
                            config.PersistSendCodeBodiesRequiresExplicitEnable = false;
                            if (allowPersistenceWriteBack)
                            {
                                string saveError;
                                TrySavePersistSendCodeBodies(true, until, out saveError, configFilePath);
                            }
                        }
                        break;
                    case "--no-persist-send-code-bodies":
                        config.PersistSendCodeBodies = false;
                        config.PersistSendCodeBodiesUntil = null;
                        config.PersistSendCodeBodiesRequiresExplicitEnable = null;
                        if (allowPersistenceWriteBack)
                        {
                            string clearError;
                            TryClearPersistSendCodeBodies(out clearError, configFilePath, requireExplicitEnable: false);
                        }
                        break;
                }
            }
        }

        // An unusable value must not throw: it leaves the default in place (36 h) and says so on stderr,
        // so a typo can never shorten how long an agent's only copy of an output survives.
        private static void ApplySpillRetention(RvtMcpConfig config, string text, string source)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var hours = ParseSpillRetentionHours(text);
            if (hours.HasValue)
            {
                config.SpillRetentionHours = new JValue(hours.Value);
                return;
            }
            config.SpillRetentionHours = null;
            Console.Error.WriteLine($"[rvt-mcp] {source}: '{text}' is not 1-{MaxSpillRetentionHours} hours; using {DefaultSpillRetentionHours}.");
        }

        private static void ApplyReportMediaMaxMb(RvtMcpConfig config, string text, string source)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var mb = ParseReportMediaMaxMb(text);
            if (mb.HasValue)
            {
                config.ReportMediaMaxMb = new JValue(mb.Value);
                return;
            }
            config.ReportMediaMaxMb = null;
            Console.Error.WriteLine($"[rvt-mcp] {source}: '{text}' is not {MinReportMediaMaxMb}-{MaxReportMediaMaxMb} MiB; using {DefaultReportMediaMaxMb}.");
        }

        private static void ApplyWarningPolicyOverride(RvtMcpConfig config, string value)
        {
            var mode = WarningPolicyModes.Normalize(value);
            config.WarningPolicy = new JValue(mode);
            config.WarningPolicyRuntimeOverride = mode;
        }

        private static void ApplyFailureElementIndexLimitOverride(RvtMcpConfig config, string text, string source)
        {
            var parsed = ParseFailureElementIndexLimit(text);
            var effective = parsed ?? DefaultFailureElementIndexLimit;
            config.FailureElementIndexLimit = new JValue(effective);
            config.FailureElementIndexLimitRuntimeOverride = effective;
            if (!parsed.HasValue)
                Console.Error.WriteLine($"[rvt-mcp] {source}: '{text}' is not {MinFailureElementIndexLimit}-{MaxFailureElementIndexLimit} elements; using {DefaultFailureElementIndexLimit}.");
        }

        private static int ReadBytes(string[] args, ref int index)
        {
            var flag = args[index];
            if (index + 1 >= args.Length)
                throw new ArgumentException(flag + " requires a byte count.");
            return ParseBytes(args[++index], flag) ?? throw new ArgumentException(flag + " requires a byte count.");
        }

        private static int? ParseBytes(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (!int.TryParse(value, out var bytes) || bytes < 1024)
                throw new ArgumentException(name + " must be an integer of at least 1024 bytes.");
            return bytes;
        }

        internal static bool? ParseBool(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            switch (value.Trim().ToLowerInvariant())
            {
                case "1":
                case "true":
                case "yes":
                    return true;
                case "0":
                case "false":
                case "no":
                    return false;
                default:
                    return null;
            }
        }

        internal static List<string> ParseCsv(string value)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(value)) return result;
            foreach (var part in value.Split(','))
            {
                var trimmed = part.Trim();
                if (trimmed.Length > 0) result.Add(trimmed);
            }
            return result;
        }

        /// <summary>Persisted settings that can be staged by the Settings dialog.</summary>
        public sealed class SettingsPatch
        {
            public int? ToastIdleSeconds { get; set; }
            public int? PersistSendCodeBodiesHours { get; set; }
            public bool? PersistSendCodeBodies { get; set; }
            public bool? CacheSendCodeBodies { get; set; }
            public bool? EnablePreviewChanges { get; set; }
            public string WarningPolicy { get; set; }
            public int? FailureElementIndexLimit { get; set; }
        }

        public sealed class ApplyFailure
        {
            public ApplyFailure(string key, string error)
            {
                Key = key;
                Error = error;
            }

            public string Key { get; }
            public string Error { get; }
        }

        /// <summary>Per-key result returned by <see cref="TryApplySettings"/>.</summary>
        public sealed class ApplyResult
        {
            public IList<string> Applied { get; } = new List<string>();
            public IList<ApplyFailure> Failed { get; } = new List<ApplyFailure>();
            public bool JournalWasExpired { get; internal set; }
        }

        /// <summary>
        /// Persist only <c>enableToast</c> into the JSON config file, preserving other keys.
        /// The void wrapper remains for old ribbon callers; new callers should inspect the
        /// boolean and error returned by <see cref="TrySaveEnableToast"/>.
        /// </summary>
        public static void SaveEnableToast(bool enabled, string configFilePath = null)
        {
            string ignoredError;
            TrySaveEnableToast(enabled, out ignoredError, configFilePath);
        }

        public static bool TrySaveEnableToast(bool enabled, out string error, string configFilePath = null)
        {
            return TryUpdateConfig(configFilePath, root => root["enableToast"] = enabled, out error);
        }

        /// <summary>Save the last successful user toggle while preserving every other setting.</summary>
        public static bool TrySaveAutoStartTransport(bool enabled, out string error, string configFilePath = null)
        {
            return TryUpdateConfig(configFilePath, root => root["autoStartTransport"] = enabled, out error);
        }

        public static bool TrySaveWarningPolicy(string policy, out string error, string configFilePath = null)
        {
            if (!string.Equals(policy?.Trim(), WarningPolicyModes.Rollback, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(policy?.Trim(), WarningPolicyModes.AcceptAndLog, StringComparison.OrdinalIgnoreCase))
            {
                error = "Warning policy must be rollback or accept-and-log.";
                return false;
            }
            return TryUpdateConfig(configFilePath, root => root["warningPolicy"] = WarningPolicyModes.Normalize(policy), out error);
        }

        public static bool TrySaveFailureElementIndexLimit(int limit, out string error, string configFilePath = null)
        {
            if (limit < MinFailureElementIndexLimit || limit > MaxFailureElementIndexLimit)
            {
                error = $"Failure element index limit must be between {MinFailureElementIndexLimit} and {MaxFailureElementIndexLimit}.";
                return false;
            }
            return TryUpdateConfig(configFilePath, root => root["failureElementIndexLimit"] = limit, out error);
        }

        public static bool TrySaveShowBranding(bool show, out string error, string configFilePath = null)
        {
            return TryUpdateConfig(configFilePath, root => root["showBranding"] = show, out error);
        }

        public static bool TrySaveToastOpacity(int percent, out string error, string configFilePath = null)
        {
            var normalized = NormalizeToastOpacity(percent);
            return TryUpdateConfig(configFilePath, root => root["toastOpacity"] = normalized, out error);
        }

        public static bool TrySaveToastTheme(string theme, out string error, string configFilePath = null)
        {
            var normalized = NormalizeToastTheme(theme);
            return TryUpdateConfig(configFilePath, root => root["toastTheme"] = normalized, out error);
        }

        /// <summary>Saves the pause date, or removes the key when <paramref name="date"/> is null.</summary>
        public static bool TrySaveToastSnoozedDate(string date, out string error, string configFilePath = null)
        {
            return TryUpdateConfig(configFilePath, root =>
            {
                if (date == null) root.Remove("toastSnoozedDate");
                else root["toastSnoozedDate"] = date;
            }, out error);
        }

        /// <summary>
        /// Lenient read of the toast position keys: a missing, mistyped or non-finite value
        /// falls back to its default instead of failing the configuration.
        /// </summary>
        internal static ToastPositionOptions ReadToastPosition(JToken horizontal, JToken vertical, JToken drag, JToken offset)
        {
            bool Is(JToken token, string value) =>
                token != null && token.Type == JTokenType.String && (string)token == value;
            var box = offset as JObject;
            return new ToastPositionOptions(
                Is(horizontal, "right"),
                Is(vertical, "bottom"),
                drag != null && drag.Type == JTokenType.Boolean ? (bool)drag : true,
                ReadFinite(box?["x"]),
                ReadFinite(box?["y"]));
        }

        private static double? ReadFinite(JToken token)
        {
            if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float))
                return null;
            try
            {
                var number = token.Value<double>();
                return ToastPositionOptions.Finite(number) ? number : (double?)null;
            }
            catch { return null; }
        }

        /// <summary>Persist only the toast position keys; every other key is kept.</summary>
        public static bool TrySaveToastPosition(ToastPositionOptions options, out string error, string configFilePath = null)
        {
            if (options == null) options = new ToastPositionOptions();
            return TryUpdateConfig(configFilePath, root =>
            {
                root["toastHorizontalAlign"] = options.Right ? "right" : "left";
                root["toastVerticalAlign"] = options.Bottom ? "bottom" : "top";
                root["toastDragEnabled"] = options.DragEnabled;
                if (options.HasOffset)
                    root["toastDragOffset"] = new JObject
                    {
                        ["x"] = options.OffsetX.GetValueOrDefault(),
                        ["y"] = options.OffsetY.GetValueOrDefault()
                    };
                else
                    root.Remove("toastDragOffset");
            }, out error);
        }

        /// <summary>
        /// Lenient read of <c>reportsWindow</c>: a mode other than "compact" means wide, a bounds
        /// that is not four finite in-range numbers is dropped while the other bounds is kept, and a
        /// <c>textScale</c> that is not one of the integer steps means 100.
        /// </summary>
        internal static ReportsWindowState ReadReportsWindow(JToken token)
        {
            var box = token as JObject;
            var mode = box?["mode"];
            return new ReportsWindowState(
                mode != null && mode.Type == JTokenType.String && (string)mode == "compact"
                    ? ReportsWindowMode.Compact : ReportsWindowMode.Wide,
                ReadReportsWindowBounds(box?["wide"]),
                ReadReportsWindowBounds(box?["compact"]),
                ReadScaleInt(box?["textScale"], ReportsTextScale.Default),
                ReadScaleInt(box?["zoomPercent"], ReportsZoomScale.Default));
        }

        /// <summary>An integer that fits in int (a huge one parses as BigInteger); anything else means <paramref name="fallback"/>.</summary>
        private static int ReadScaleInt(JToken token, int fallback)
        {
            var value = (token as JValue)?.Value;
            return value is long number && number >= int.MinValue && number <= int.MaxValue ? (int)number : fallback;
        }

        private static ReportsWindowBounds ReadReportsWindowBounds(JToken token)
        {
            var box = token as JObject;
            var left = ReadFinite(box?["left"]);
            var top = ReadFinite(box?["top"]);
            var width = ReadFinite(box?["width"]);
            var height = ReadFinite(box?["height"]);
            if (!left.HasValue || !top.HasValue || !width.HasValue || !height.HasValue) return null;
            var bounds = new ReportsWindowBounds(left.Value, top.Value, width.Value, height.Value);
            return bounds.IsValid ? bounds : null;
        }

        /// <summary>Persist only <c>reportsWindow</c>; every other key is kept.</summary>
        public static bool TrySaveReportsWindow(ReportsWindowState state, out string error, string configFilePath = null)
        {
            if (state == null) state = new ReportsWindowState();
            JObject Bounds(ReportsWindowBounds b) => new JObject
            {
                ["left"] = b.Left, ["top"] = b.Top, ["width"] = b.Width, ["height"] = b.Height
            };
            return TryUpdateConfig(configFilePath, root =>
            {
                var box = new JObject { ["mode"] = state.Mode == ReportsWindowMode.Compact ? "compact" : "wide" };
                if (state.Wide != null) box["wide"] = Bounds(state.Wide);
                if (state.Compact != null) box["compact"] = Bounds(state.Compact);
                box["textScale"] = state.TextScale;
                box["zoomPercent"] = state.ZoomPercent;
                root["reportsWindow"] = box;
            }, out error);
        }

        /// <summary>Persist only <c>reportsShareFrom</c>; a blank name removes the key. Rejects multi-line or over-long values.</summary>
        public static bool TrySaveReportsShareFrom(string name, out string error, string configFilePath = null)
        {
            var trimmed = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            if (trimmed != null)
            {
                var invalid = trimmed.Length > 80;
                for (var i = 0; !invalid && i < trimmed.Length; i++)
                {
                    var c = trimmed[i];
                    if (char.IsControl(c) || c == '\u2028' || c == '\u2029') invalid = true;
                }
                if (invalid)
                {
                    error = "reportsShareFrom must be one line of at most 80 characters.";
                    return false;
                }
            }
            return TryUpdateConfig(configFilePath, root =>
            {
                if (trimmed == null) root.Remove("reportsShareFrom");
                else root["reportsShareFrom"] = trimmed;
            }, out error);
        }

        public static bool TrySaveToastIdleSeconds(int seconds, out string error, string configFilePath = null)
        {
            var normalized = NormalizeToastIdleSeconds(seconds);
            return TryUpdateConfig(configFilePath, root => root["toastIdleSeconds"] = normalized, out error);
        }

        /// <summary>
        /// Persist only <c>uiLanguage</c>. The legacy void wrapper is retained for the
        /// ribbon's best-effort behavior; Settings can surface the returned error.
        /// </summary>
        public static void SaveUiLanguage(string code, string configFilePath = null)
        {
            string ignoredError;
            TrySaveUiLanguage(code, out ignoredError, configFilePath);
        }

        public static bool TrySaveUiLanguage(string code, out string error, string configFilePath = null)
        {
            return TryUpdateConfig(configFilePath, root => root["uiLanguage"] = code, out error);
        }

        public static bool TrySavePersistSendCodeBodiesHours(int hours, out string error, string configFilePath = null)
        {
            var normalized = NormalizePersistSendCodeBodiesHours(hours);
            return TryUpdateConfig(configFilePath, root =>
            {
                root["persistSendCodeBodiesHours"] = normalized;
                var now = DateTimeOffset.UtcNow;
                var active = root.Value<bool?>("persistSendCodeBodies") == true
                    && DateTimeOffset.TryParse(root.Value<string>("persistSendCodeBodiesUntil"), out var until)
                    && now < until.ToUniversalTime();
                if (active)
                    root["persistSendCodeBodiesUntil"] = PersistSendCodeTtl.FormatIsoUntil(now.AddHours(normalized));
            }, out error);
        }

        public static void SavePersistSendCodeBodies(bool enabled, DateTimeOffset? untilUtc, string configFilePath = null)
        {
            string ignoredError;
            TrySavePersistSendCodeBodies(enabled, untilUtc, out ignoredError, configFilePath);
        }

        public static bool TrySavePersistSendCodeBodies(
            bool enabled,
            DateTimeOffset? untilUtc,
            out string error,
            string configFilePath = null)
        {
            return TryUpdateConfig(configFilePath, root =>
            {
                root["persistSendCodeBodies"] = enabled;
                if (enabled && untilUtc.HasValue)
                {
                    root["persistSendCodeBodiesUntil"] = PersistSendCodeTtl.FormatIsoUntil(untilUtc.Value);
                    root["persistSendCodeBodiesHours"] = NormalizePersistSendCodeBodiesHours(
                        root.Value<int?>("persistSendCodeBodiesHours"));
                    root.Remove("persistSendCodeBodiesRequiresExplicitEnable");
                }
                else
                {
                    // Turning Off clears only the active Until. The selected duration is
                    // deliberately retained for the next explicit enable.
                    root.Remove("persistSendCodeBodiesUntil");
                }
            }, out error);
        }

        public static void ClearPersistSendCodeBodies(string configFilePath = null, bool requireExplicitEnable = false)
        {
            string ignoredError;
            TryClearPersistSendCodeBodies(out ignoredError, configFilePath, requireExplicitEnable);
        }

        public static bool TryClearPersistSendCodeBodies(
            out string error,
            string configFilePath = null,
            bool requireExplicitEnable = false)
        {
            string path;
            bool explicitPath;
            try
            {
                path = ResolveConfigPath(configFilePath, out explicitPath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory) || !IsAllowedConfigDirectory(directory, explicitPath))
            {
                error = "The configuration path is outside the current profile.";
                return false;
            }

            if (!File.Exists(path) && !requireExplicitEnable)
            {
                error = null;
                return true;
            }

            return TryUpdateConfig(configFilePath, root =>
            {
                root.Remove("persistSendCodeBodies");
                root.Remove("persistSendCodeBodiesUntil");
                if (requireExplicitEnable)
                    root["persistSendCodeBodiesRequiresExplicitEnable"] = true;
                else
                    root.Remove("persistSendCodeBodiesRequiresExplicitEnable");
            }, out error);
        }

        /// <summary>
        /// Apply the Settings dialog's staged values one key at a time. Each operation
        /// rereads the file immediately before writing, so an external edit made while
        /// the dialog was open is merged and the staged key wins. A failed key does not
        /// roll back a key that already succeeded.
        /// </summary>
        public static ApplyResult TryApplySettings(SettingsPatch patch, string configFilePath = null)
        {
            var result = new ApplyResult();
            if (patch == null)
            {
                result.Failed.Add(new ApplyFailure("settings", "Settings patch is required."));
                return result;
            }

            var toastIdleApplied = false;
            if (patch.ToastIdleSeconds.HasValue)
            {
                string error;
                if (TrySaveToastIdleSeconds(patch.ToastIdleSeconds.Value, out error, configFilePath))
                {
                    result.Applied.Add("toastIdleSeconds");
                    toastIdleApplied = true;
                }
                else
                {
                    result.Failed.Add(new ApplyFailure("toastIdleSeconds", error));
                }
            }

            if (patch.PersistSendCodeBodiesHours.HasValue
                || patch.PersistSendCodeBodies.HasValue
                || patch.CacheSendCodeBodies.HasValue
                || patch.EnablePreviewChanges.HasValue)
            {
                string error;
                var ok = TryUpdateConfig(configFilePath, root =>
                {
                    // If another process edits the file between the per-key writes,
                    // restage the first key so every staged value still wins.
                    if (toastIdleApplied)
                        root["toastIdleSeconds"] = NormalizeToastIdleSeconds(patch.ToastIdleSeconds);

                    if (patch.CacheSendCodeBodies.HasValue)
                        root["cacheSendCodeBodies"] = patch.CacheSendCodeBodies.Value;

                    if (patch.EnablePreviewChanges.HasValue)
                        root["enablePreviewChanges"] = patch.EnablePreviewChanges.Value;

                    var now = DateTimeOffset.UtcNow;
                    var currentHours = NormalizePersistSendCodeBodiesHours(root.Value<int?>("persistSendCodeBodiesHours"));
                    var hours = patch.PersistSendCodeBodiesHours.HasValue
                        ? NormalizePersistSendCodeBodiesHours(patch.PersistSendCodeBodiesHours.Value)
                        : currentHours;
                    var currentEnabled = root.Value<bool?>("persistSendCodeBodies") == true;
                    var currentActive = currentEnabled
                        && DateTimeOffset.TryParse(root.Value<string>("persistSendCodeBodiesUntil"), out var until)
                        && now < until.ToUniversalTime();

                    if (patch.PersistSendCodeBodiesHours.HasValue)
                        root["persistSendCodeBodiesHours"] = hours;
                    if (patch.PersistSendCodeBodies.HasValue)
                    {
                        var enabled = patch.PersistSendCodeBodies.Value;
                        root["persistSendCodeBodies"] = enabled;
                        if (enabled)
                        {
                            root["persistSendCodeBodiesUntil"] = PersistSendCodeTtl.FormatIsoUntil(now.AddHours(hours));
                            root.Remove("persistSendCodeBodiesRequiresExplicitEnable");
                        }
                        else
                        {
                            root.Remove("persistSendCodeBodiesUntil");
                            root.Remove("persistSendCodeBodiesRequiresExplicitEnable");
                        }
                    }
                    else if (patch.PersistSendCodeBodiesHours.HasValue && currentActive)
                    {
                        // A duration edit re-arms an active journal from Apply time. An
                        // already expired journal is left expired and is never revived by
                        // changing an unrelated staged value.
                        root["persistSendCodeBodiesUntil"] = PersistSendCodeTtl.FormatIsoUntil(now.AddHours(hours));
                    }
                    else if (patch.PersistSendCodeBodiesHours.HasValue && currentEnabled)
                    {
                        result.JournalWasExpired = true;
                    }
                }, out error);

                if (ok && patch.PersistSendCodeBodiesHours.HasValue)
                    result.Applied.Add("persistSendCodeBodiesHours");
                else if (!ok && patch.PersistSendCodeBodiesHours.HasValue)
                    result.Failed.Add(new ApplyFailure("persistSendCodeBodiesHours", error));

                if (patch.PersistSendCodeBodies.HasValue && ok)
                    result.Applied.Add("persistSendCodeBodies");
                else if (patch.PersistSendCodeBodies.HasValue && !ok)
                    result.Failed.Add(new ApplyFailure("persistSendCodeBodies", error));

                if (patch.CacheSendCodeBodies.HasValue && ok)
                    result.Applied.Add("cacheSendCodeBodies");
                else if (patch.CacheSendCodeBodies.HasValue && !ok)
                    result.Failed.Add(new ApplyFailure("cacheSendCodeBodies", error));

                if (patch.EnablePreviewChanges.HasValue && ok)
                    result.Applied.Add("enablePreviewChanges");
                else if (patch.EnablePreviewChanges.HasValue && !ok)
                    result.Failed.Add(new ApplyFailure("enablePreviewChanges", error));
            }

            if (patch.WarningPolicy != null)
            {
                string error;
                if (TrySaveWarningPolicy(patch.WarningPolicy, out error, configFilePath)) result.Applied.Add("warningPolicy");
                else result.Failed.Add(new ApplyFailure("warningPolicy", error));
            }

            if (patch.FailureElementIndexLimit.HasValue)
            {
                string error;
                if (TrySaveFailureElementIndexLimit(patch.FailureElementIndexLimit.Value, out error, configFilePath))
                    result.Applied.Add("failureElementIndexLimit");
                else
                    result.Failed.Add(new ApplyFailure("failureElementIndexLimit", error));
            }
            return result;
        }

        /// <summary>
        /// Read the existing config root for a single-key update. Returns false when the
        /// file exists but cannot be read or parsed — a torn read (e.g. another Revit
        /// instance mid-write) must never be treated as an empty config, or the write
        /// would silently drop readOnly and every other setting.
        /// </summary>
        private static bool TryReadConfigRoot(string path, out JObject root, out string readError)
        {
            root = new JObject();
            readError = null;
            if (Directory.Exists(path))
            {
                root = null;
                readError = "The configuration path is a directory.";
                return false;
            }
            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch
            {
                root = null;
                readError = "The configuration file could not be read.";
                return false;
            }

            if (!TryParseAndDeserializeStrictConfig(text, out root, out _, out var parseError))
            {
                root = null;
                readError = string.IsNullOrWhiteSpace(parseError)
                    ? "The configuration file is not valid JSON."
                    : "The configuration file is invalid: " + parseError;
                return false;
            }
            return true;
        }

        private static readonly object ConfigWriteGate = new object();

        // Settings and the toast thread (drag release) can both save: serialize the
        // read-modify-write so one cannot overwrite the other's key.
        private static bool TryUpdateConfig(string configFilePath, Action<JObject> update, out string error)
        {
            lock (ConfigWriteGate)
                return TryUpdateConfigCore(configFilePath, update, out error);
        }

        private static bool TryUpdateConfigCore(string configFilePath, Action<JObject> update, out string error)
        {
            error = null;
            string tempPath = null;
            try
            {
                var path = ResolveConfigPath(configFilePath, out var explicitPath);
                var directory = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(directory) || !IsAllowedConfigDirectory(directory, explicitPath))
                {
                    error = "The configuration path is outside the current profile.";
                    return false;
                }

                JObject root;
                string readError;
                if (!TryReadConfigRoot(path, out root, out readError))
                {
                    error = readError ?? "The configuration file is not valid JSON.";
                    return false;
                }

                update(root);
                Directory.CreateDirectory(directory);
                var json = root.ToString(Formatting.Indented) + Environment.NewLine;
                tempPath = Path.Combine(directory, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                var bytes = Encoding.UTF8.GetBytes(json);
                using (var stream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.WriteThrough))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Replace(tempPath, path, destinationBackupFileName: null);
                        else
                            File.Move(tempPath, path);
                        break;
                    }
                    catch (IOException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                    catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                }
                tempPath = null;
                return true;
            }
            catch (Exception ex)
            {
                // The caller logs the diagnostic; UI surfaces a localized generic error.
                error = ex.Message;
                return false;
            }
            finally
            {
                if (tempPath != null)
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                    catch { }
                }
            }
        }

        private static string ResolveConfigPath(string configFilePath, out bool explicitPath)
        {
            explicitPath = !string.IsNullOrWhiteSpace(configFilePath) || !string.IsNullOrWhiteSpace(ConfigFilePathOverride);
            var selected = string.IsNullOrWhiteSpace(configFilePath)
                ? (ConfigFilePathOverride ?? DefaultConfigFilePath)
                : configFilePath;
            return Path.GetFullPath(selected);
        }

        private static bool IsAllowedConfigDirectory(string directory, bool explicitPath)
        {
            var profileRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp");
            if (IsPathWithin(directory, profileRoot))
                return true;

            // Explicit temp paths are the supported test seam. Production calls use the
            // default profile path; no arbitrary current-working-directory writes.
            return explicitPath && IsPathWithin(directory, Path.GetTempPath());
        }

        private static bool IsPathWithin(string candidate, string root)
        {
            if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(root))
                return false;
            var fullCandidate = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase))
                return true;
            return fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || fullCandidate.StartsWith(fullRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static string FormatTtl(TimeSpan ttl)
        {
            if (ttl.TotalDays >= 1 && Math.Abs(ttl.TotalDays - Math.Round(ttl.TotalDays)) < 0.001)
                return $"{(int)Math.Round(ttl.TotalDays)}d";
            if (ttl.TotalHours >= 1 && Math.Abs(ttl.TotalHours - Math.Round(ttl.TotalHours)) < 0.001)
                return $"{(int)Math.Round(ttl.TotalHours)}h";
            return $"{(int)Math.Round(ttl.TotalMinutes)}m";
        }
    }
}
