using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RvtMcp.Plugin.Views.Toast;
using Xunit;

namespace RvtMcp.Tests
{
    public sealed class DailyReadyNoticeTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "rvtmcp-ready-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = new DateTime(2026, 12, 24, 8, 30, 0);
        private string StatePath => Path.Combine(_dir, "state", "ready-shown.txt");

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        private DailyReadyNotice Session() => new DailyReadyNotice(StatePath, () => _now);
        private static bool Show(DailyReadyNotice session, bool mcp = true, bool usable = true, bool toasts = true) =>
            session.ShouldShow(mcp, usable, () => toasts);

        [Fact]
        public void Card_closes_after_20_seconds() => Assert.Equal(20, DailyReadyNotice.Seconds);

        [Fact]
        public void Only_the_first_session_of_a_local_day_shows_the_card()
        {
            var first = Session();
            Assert.True(Show(first));
            Assert.False(Show(first));
            Assert.False(Show(Session()));

            _now = new DateTime(2026, 12, 24, 23, 59, 59);
            Assert.False(Show(Session()));
            _now = new DateTime(2026, 12, 25, 0, 0, 1);
            Assert.False(Show(first)); // Revit left open overnight is not a new session
            Assert.True(Show(Session()));
            Assert.False(Show(Session()));
        }

        [Fact]
        public void Card_waits_for_mcp_and_for_a_usable_revit_window()
        {
            var session = Session();
            Assert.False(Show(session, mcp: false));
            Assert.False(Show(session, usable: false));
            Assert.False(File.Exists(StatePath));
            Assert.True(Show(session));
        }

        [Fact]
        public void Session_with_mcp_off_leaves_the_day_to_a_later_session()
        {
            Assert.False(Show(Session(), mcp: false));
            Assert.True(Show(Session()));
        }

        [Fact]
        public void Session_with_toasts_off_stays_silent_and_leaves_the_day_to_a_later_session()
        {
            var silent = Session();
            Assert.False(Show(silent, toasts: false));
            Assert.False(Show(silent)); // turning toasts on later does not bring up an old greeting
            Assert.True(Show(Session()));
        }

        [Fact]
        public void Of_several_revits_starting_together_exactly_one_shows_the_card()
        {
            for (var day = 0; day < 20; day++)
            {
                _now = _now.AddDays(1);
                var shown = new bool[8];
                Parallel.For(0, shown.Length, i => shown[i] = Show(Session()));
                Assert.Equal(1, shown.Count(s => s));
            }
        }

        [Fact]
        public void Card_stays_away_when_the_day_cannot_be_saved()
        {
            Directory.CreateDirectory(StatePath); // a folder where the file should be
            Assert.False(Show(Session()));
        }

        [Fact]
        public void Damaged_state_counts_as_not_shown()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
            File.WriteAllText(StatePath, "not a date, and longer than one");
            Assert.True(Show(Session()));
            Assert.Equal("2026-12-24", File.ReadAllText(StatePath));
        }
    }
}
