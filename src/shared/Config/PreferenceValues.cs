namespace RvtMcp.Plugin
{
    /// <summary>Pure preference validation, shared by configuration and presentation state.</summary>
    public static class PreferenceValues
    {
        public const int DefaultToastIdleSeconds = 20;
        public const int DefaultToastOpacityPercent = 80;
        public const int MinToastOpacityPercent = 70;
        public const int MaxToastOpacityPercent = 100;
        public const int ToastOpacityStepPercent = 2;
        public const string ToastThemeLight = "light";
        public const string ToastThemeDark = "dark";
        public const string DefaultToastTheme = ToastThemeLight;
        public const int DefaultJournalHours = 4;

        public static int ToastIdleSeconds(int? seconds)
        {
            switch (seconds)
            {
                case 10: case 20: case 30: case 60: return seconds.Value;
                default: return DefaultToastIdleSeconds;
            }
        }

        public static int ToastOpacityPercent(int? percent)
        {
            if (!percent.HasValue)
                return DefaultToastOpacityPercent;
            var clamped = percent.Value;
            if (clamped < MinToastOpacityPercent)
                clamped = MinToastOpacityPercent;
            else if (clamped > MaxToastOpacityPercent)
                clamped = MaxToastOpacityPercent;
            var offset = clamped - MinToastOpacityPercent;
            var snapped = MinToastOpacityPercent + ((offset + ToastOpacityStepPercent / 2) / ToastOpacityStepPercent) * ToastOpacityStepPercent;
            return snapped > MaxToastOpacityPercent ? MaxToastOpacityPercent : snapped;
        }

        public static string ToastTheme(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return DefaultToastTheme;
            var normalized = value.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case ToastThemeDark:
                    return ToastThemeDark;
                case ToastThemeLight:
                default:
                    // Legacy "auto" and unknown values fall back cleanly to Light.
                    return DefaultToastTheme;
            }
        }

        public static bool ResolveToastDark(string preference) =>
            string.Equals(ToastTheme(preference), ToastThemeDark, System.StringComparison.Ordinal);

        public static int JournalHours(int? hours) =>
            hours >= 1 && hours <= 14 * 24 ? hours.Value : DefaultJournalHours;
    }
}
