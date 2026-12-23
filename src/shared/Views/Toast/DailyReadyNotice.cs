using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>
    /// Decides whether this Revit session shows the "rvt-mcp is ready" card: once per local day on this computer, in the
    /// first session where MCP is on. The day is kept in a small state file that all Revit instances share.
    /// </summary>
    internal sealed class DailyReadyNotice
    {
        /// <summary>The card closes by itself after this time.</summary>
        public const int Seconds = 20;
        private const string DateFormat = "yyyy-MM-dd";

        private readonly string _statePath;
        private readonly Func<DateTime> _now;
        private bool _decided;

        public DailyReadyNotice(string statePath = null, Func<DateTime> now = null)
        {
            _statePath = statePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Bimwright", "rvt-mcp", "ready-shown.txt");
            _now = now ?? (() => DateTime.Now);
        }

        /// <summary>
        /// True at most once per session, when the card should open now. It waits for MCP and for a Revit window that
        /// is not minimized or blocked by a dialog. With toasts off or paused the day stays free for a later session.
        /// </summary>
        public bool ShouldShow(bool mcpRunning, bool frameUsable, Func<bool> toastsEnabled)
        {
            if (_decided || !mcpRunning || !frameUsable)
                return false;
            _decided = true;
            return toastsEnabled() && ClaimToday();
        }

        /// <summary>The file is locked while it is read and written, so of two Revits that start together one shows the card.</summary>
        private bool ClaimToday()
        {
            try
            {
                var today = _now().ToString(DateFormat, CultureInfo.InvariantCulture);
                Directory.CreateDirectory(Path.GetDirectoryName(_statePath));
                using (var file = new FileStream(_statePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    var saved = new byte[DateFormat.Length];
                    var length = file.Read(saved, 0, saved.Length);
                    if (Encoding.ASCII.GetString(saved, 0, length) == today)
                        return false;
                    file.SetLength(0);
                    file.Write(Encoding.ASCII.GetBytes(today), 0, today.Length);
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false; // without a saved day the card would come back in every session
            }
        }
    }
}
