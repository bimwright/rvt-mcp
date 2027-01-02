using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Presentation
{
    public enum ReportMediaState
    {
        Available,
        Pruned,
        Expired,
        Missing
    }

    public sealed class ReportMediaFileInfo
    {
        public ReportMediaFileInfo(string path, ReportMediaState state, string trustedRoot = null)
        {
            Path = path;
            State = state;
            TrustedRoot = trustedRoot;
        }

        public string Path { get; }
        public ReportMediaState State { get; }
        public string TrustedRoot { get; }
    }

    /// <summary>
    /// Optional media extension for runtimes that resolve local report attachment files, open validated
    /// attachments externally, and load older local reports outside the top-500 newest list (BW-REPORT-002).
    /// Separate from <see cref="IReportsRuntime"/> to preserve existing runtime implementations and tests.
    /// </summary>
    public interface IReportMediaRuntime
    {
        /// <summary>Loads one local report directly by ID from top-level reports\ (never imported). Runs off the UI thread.</summary>
        AgentReport LoadReportById(string reportId);

        /// <summary>Resolves the validated local file path and current storage state for an attachment.</summary>
        ReportMediaFileInfo ResolveAttachmentFile(string reportId, ReportAttachment attachment, bool thumbnail);

        /// <summary>
        /// Safely reads up to <paramref name="maxBytes"/> from a validated attachment file under
        /// <paramref name="trustedRoot"/> with non-locking share flags and TOCTOU containment checks.
        /// </summary>
        bool TryReadAttachmentBytes(string path, string trustedRoot, long maxBytes, out byte[] bytes);

        /// <summary>
        /// Opens a validated image file under <paramref name="trustedRoot"/> in the OS default viewer after
        /// verifying ADS/reparse-point safety and root containment.
        /// </summary>
        bool TryOpenAttachmentExternal(string validatedPath, string trustedRoot, out string error);
    }
}
