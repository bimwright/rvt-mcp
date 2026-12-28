using System;
using System.Globalization;
using System.Text.RegularExpressions;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>Outcome semantics for a toast activity entry. Waiting and Cancelled do not increment counters or set HasFailure.</summary>
    public enum ToastActivityOutcome
    {
        Success,
        Error,
        Waiting,
        Cancelled
    }

    /// <summary>
    /// One compact, immutable outcome for the current card. Never retains a request,
    /// source code, response JSON or host object; no disk persistence is involved.
    /// </summary>
    public sealed class ToastActivityEntry
    {
        public const int TitleLimit = 80;
        public const int BodyLimit = 240;
        private static readonly Regex Paths = new Regex(
            @"(?:[A-Za-z]:[\\/]|\\\\)[^\r\n\""<>|]+", RegexOptions.Compiled);
        private static readonly Regex Credentials = new Regex(
            @"\b(?:auth[_-]?token|access[_-]?token|api[_-]?key|password|secret)\b[\""']?\s*[:=]\s*(?:\""[^\""]*\""|'[^']*'|[^\s,;]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);

        public ToastActivityEntry(string title, string body, bool success, long? durationMs = null,
            DateTimeOffset? completedAt = null, bool isCapture = false, string reportId = null,
            ToastActivityOutcome? outcome = null)
        {
            Title = Compact(title, TitleLimit);
            Body = Compact(body, BodyLimit);
            Outcome = outcome ?? (success ? ToastActivityOutcome.Success : ToastActivityOutcome.Error);
            Success = Outcome == ToastActivityOutcome.Success;
            IsCapture = Success && isCapture;
            ReportId = Success && !string.IsNullOrEmpty(reportId) ? reportId : null;
            DurationMs = durationMs.HasValue ? (long?)Math.Max(0, durationMs.Value) : null;
            CompletedAt = completedAt ?? DateTimeOffset.Now;
        }

        public string Title { get; }
        public string Body { get; }
        public ToastActivityOutcome Outcome { get; }
        public bool Success { get; }
        public bool IsError => Outcome == ToastActivityOutcome.Error;
        public bool IsWaiting => Outcome == ToastActivityOutcome.Waiting;
        public bool IsCancelled => Outcome == ToastActivityOutcome.Cancelled;
        /// <summary>A successful result that brought a capture; counted in Success and Capture.</summary>
        public bool IsCapture { get; }
        /// <summary>The saved agent report this result created (a click on its row opens it), or null.</summary>
        public string ReportId { get; }
        /// <summary>A saved agent report; counted in Success and Report.</summary>
        public bool IsReport => ReportId != null;
        /// <summary>Null when the completion did not supply a measured duration.</summary>
        public long? DurationMs { get; }
        /// <summary>Captured when this outcome is recorded, never when the user hovers.</summary>
        public DateTimeOffset CompletedAt { get; }
        public string LocalTimeText => CompletedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        /// <summary>Hover copy uses only the bounded, sanitized outcome, never the wire payload.</summary>
        public string TooltipText
        {
            get
            {
                var statusKey = Outcome == ToastActivityOutcome.Waiting ? "toast.activity.waiting"
                    : Outcome == ToastActivityOutcome.Cancelled ? "toast.activity.cancelled"
                    : Success ? "toast.activity.success" : "toast.activity.failed";
                var status = L.T(statusKey);
                var duration = DurationMs.HasValue
                    ? " · " + DurationMs.Value.ToString(CultureInfo.CurrentCulture) + " ms"
                    : string.Empty;
                return Title + (string.IsNullOrEmpty(Body) ? string.Empty : "\n" + Body)
                    + "\n" + status + " · " + LocalTimeText + duration
                    + (IsReport ? "\n" + L.T("toast.activity.open_report") : string.Empty);
            }
        }

        internal static string Redact(string value)
        {
            var text = Credentials.Replace(value ?? string.Empty, "<redacted>");
            return Paths.Replace(SecretMasker.Mask(text), "<path>");
        }

        internal static string Compact(string value, int limit)
        {
            // Redact before truncation: cutting a credential first could evade its mask.
            var text = Redact(value);
            text = Whitespace.Replace(text, " ").Trim();
            return text.Length <= limit ? text : text.Substring(0, limit - 1) + "…";
        }
    }
}
