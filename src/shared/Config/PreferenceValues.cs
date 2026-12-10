namespace RvtMcp.Plugin
{
    /// <summary>Pure preference validation, shared by configuration and presentation state.</summary>
    public static class PreferenceValues
    {
        public const int DefaultToastIdleSeconds = 20;
        public const int DefaultToastOpacityPercent = 88;
        public const int MinToastOpacityPercent = 70;
        public const int MaxToastOpacityPercent = 100;
        public const int ToastOpacityStepPercent = 2;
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

        public static int JournalHours(int? hours) =>
            hours >= 1 && hours <= 14 * 24 ? hours.Value : DefaultJournalHours;
    }
}
