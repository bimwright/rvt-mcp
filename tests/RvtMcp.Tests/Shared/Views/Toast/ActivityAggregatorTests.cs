using System;
using RvtMcp.Plugin.Views.Toast;
using Xunit;

namespace RvtMcp.Tests
{
    public class ActivityAggregatorTests
    {
        private sealed class FakeClock
        {
            public TimeSpan Now;
            public void At(double seconds) => Now = TimeSpan.FromSeconds(seconds);
        }

        private readonly FakeClock _clock = new FakeClock();
        private int _idleSeconds = 20;

        private ActivityAggregator Make() => new ActivityAggregator(() => _idleSeconds, () => _clock.Now);

        private static void Ok(ActivityAggregator a, bool image = false, bool usable = true) =>
            a.RecordResult("Create Level", "Level 2 created", true, image ? "capture.png" : null, usable);

        private static void Fail(ActivityAggregator a, bool image = false, bool usable = true) =>
            a.RecordResult("Create Grid", "No document is open.", false, image ? "capture.png" : null, usable);

        private static ActivitySnapshot Visible(ActivityAggregator a)
        {
            var r = a.TakeRender();
            Assert.Equal(ActivityCardPhase.Visible, r.Phase);
            return r.Card;
        }

        // --- counting -------------------------------------------------------

        [Fact]
        public void Burst_counts_on_one_card_and_images_only_on_success()
        {
            var a = Make();
            for (var i = 0; i < 6; i++) Ok(a);
            Ok(a, image: true);
            Ok(a, image: true);
            Fail(a, image: true);

            var card = Visible(a);
            Assert.Equal(8, card.Succeeded);
            Assert.Equal(1, card.Failed);
            Assert.Equal(2, card.Images);
            Assert.False(card.IsStatus);
            Assert.Equal("Create Grid", card.Title);
            Assert.Equal("No document is open.", card.Body);
            Assert.False(card.LatestSuccess);
        }

        // --- agent report -----------------------------------------------------

        private static void Report(ActivityAggregator a) =>
            a.RecordResult("Agent sent a report", "Moved 6 valves", true, null, true, reportId: "0123456789abcdef0123456789abcdef");

        [Fact]
        public void A_report_counts_as_success_and_report_and_each_entry_knows_its_kind()
        {
            var a = Make();
            Ok(a);
            Ok(a, image: true);
            Report(a);
            Fail(a, image: true);

            var card = Visible(a);
            Assert.Equal(3, card.Succeeded);
            Assert.Equal(1, card.Failed);
            Assert.Equal(1, card.Images);
            Assert.Equal(1, card.Reports);
            var entries = card.RecentEntries;
            Assert.False(entries[0].IsCapture || entries[0].IsReport);
            Assert.True(entries[1].IsCapture && !entries[1].IsReport);
            Assert.True(entries[2].IsReport && !entries[2].IsCapture);
            Assert.Equal("0123456789abcdef0123456789abcdef", entries[2].ReportId); // its row opens this report
            Assert.Null(entries[0].ReportId);
            Assert.False(entries[3].IsCapture || entries[3].IsReport); // a failure is never a capture or a report
        }

        [Fact]
        public void A_failed_report_call_is_not_a_report()
        {
            var a = Make();
            a.RecordResult("Agent sent a report", "REPORT_SAVE_FAILED", false, null, true, reportId: "0123456789abcdef0123456789abcdef");

            var card = Visible(a);
            Assert.Equal(0, card.Reports);
            Assert.Equal(1, card.Failed);
            Assert.False(card.RecentEntries[0].IsReport);
            Assert.Null(card.RecentEntries[0].ReportId);
        }

        [Fact]
        public void A_card_with_a_report_uses_the_configured_idle_setting_without_extra_time()
        {
            var a = Make();
            Ok(a);
            _clock.At(10);
            Report(a); // idle 20s only, no +30s extension
            Visible(a);

            _clock.At(29.9);
            Assert.False(a.Tick(true));
            _clock.At(30);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Later_results_and_pointer_leave_rearm_a_report_card_with_the_normal_idle_setting()
        {
            var a = Make();
            Report(a);
            var id = Visible(a).CardId;

            _clock.At(10);
            Ok(a);
            Visible(a);
            _clock.At(29.9);
            Assert.False(a.Tick(true));

            a.PointerEntered(id);
            _clock.At(40);
            a.PointerLeft(id);
            _clock.At(59.9);
            Assert.False(a.Tick(true));
            _clock.At(60);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void A_card_without_a_report_keeps_the_idle_setting()
        {
            var a = Make();
            Ok(a);
            Ok(a, image: true);
            Visible(a);

            _clock.At(19.9);
            Assert.False(a.Tick(true));
            _clock.At(20);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void A_new_card_starts_without_a_report()
        {
            var a = Make();
            Report(a);
            var first = Visible(a).CardId;
            a.Dismiss(first);
            a.TakeRender();
            a.CardClosed(first);

            _clock.At(100);
            Ok(a);
            var card = Visible(a);
            Assert.NotEqual(first, card.CardId);
            Assert.Equal(0, card.Reports);
            _clock.At(120);
            Assert.True(a.Tick(true));
        }

        // --- thumbnail hold ---------------------------------------------------

        [Fact]
        public void A_capture_stays_for_the_hold_before_a_later_result_clears_it()
        {
            var a = Make();
            Ok(a, image: true);
            Assert.Equal("capture.png", Visible(a).ImagePath);

            // A newer result without an image keeps the count; the thumbnail waits for the hold.
            _clock.At(1);
            Ok(a);
            var card = Visible(a);
            Assert.Equal("capture.png", card.ImagePath);
            Assert.Equal(1, card.Images);

            _clock.At(4.9);
            Assert.False(a.Tick(true));
            _clock.At(5);
            Assert.True(a.Tick(true));
            card = Visible(a);
            Assert.Null(card.ImagePath);
            Assert.Equal(1, card.Images);
        }

        [Fact]
        public void After_the_hold_the_newest_result_decides_at_once()
        {
            var a = Make();
            Ok(a, image: true);
            Visible(a);

            _clock.At(6);
            Ok(a);
            Assert.Null(Visible(a).ImagePath);

            // A failed result never surfaces a thumbnail.
            _clock.At(7);
            Fail(a, image: true);
            Assert.Null(Visible(a).ImagePath);
        }

        [Fact]
        public void Captures_in_a_row_switch_after_the_hold_to_the_newest_waiting_one()
        {
            var a = Make();
            a.RecordResult("Capture View", "Saved", true, "first.png", true);
            Visible(a);
            _clock.At(1);
            a.RecordResult("Capture View", "Saved", true, "second.png", true);
            _clock.At(2);
            a.RecordResult("Capture View", "Saved", true, "third.png", true);
            var card = Visible(a);
            Assert.Equal("first.png", card.ImagePath);
            Assert.Equal(3, card.Images);

            _clock.At(5);
            Assert.True(a.Tick(true));
            Assert.Equal("third.png", Visible(a).ImagePath);

            // The capture switched in gets its own full hold.
            _clock.At(6);
            Ok(a);
            _clock.At(9.9);
            Assert.False(a.Tick(true));
            Assert.Equal("third.png", Visible(a).ImagePath);
            _clock.At(10);
            Assert.True(a.Tick(true));
            Assert.Null(Visible(a).ImagePath);
        }

        [Fact]
        public void Pointer_on_the_card_keeps_the_thumbnail_until_it_leaves()
        {
            var a = Make();
            Ok(a, image: true);
            var id = Visible(a).CardId;
            _clock.At(1);
            Ok(a);
            Visible(a);

            _clock.At(2);
            a.PointerEntered(id);
            _clock.At(30);
            Assert.False(a.Tick(true));
            Assert.Equal("capture.png", Visible(a).ImagePath);

            a.PointerLeft(id);
            Assert.True(a.Tick(true));
            Assert.Null(Visible(a).ImagePath);
        }

        [Fact]
        public void A_parked_capture_gets_a_full_hold_once_shown()
        {
            var a = Make();
            Ok(a, image: true);
            Visible(a);

            _clock.At(1);
            Assert.True(a.Tick(false)); // minimized: parked
            a.TakeRender();
            _clock.At(60);
            Assert.True(a.FlushIfUsable(true));
            Assert.Equal("capture.png", Visible(a).ImagePath);

            _clock.At(61);
            Ok(a);
            Assert.Equal("capture.png", Visible(a).ImagePath);
            _clock.At(65);
            Assert.True(a.Tick(true));
            Assert.Null(Visible(a).ImagePath);
        }

        [Fact]
        public void HasFailure_stays_after_later_successes()
        {
            var a = Make();
            Fail(a);
            Ok(a);

            var card = Visible(a);
            Assert.True(card.HasFailure);
            Assert.True(card.LatestSuccess);
        }

        [Fact]
        public void Burst_asks_for_one_render_until_it_runs()
        {
            var a = Make();

            Assert.True(a.RecordResult("A", null, true, null, true));
            Assert.False(a.RecordResult("B", null, true, null, true));
            Assert.False(a.RecordResult("C", null, true, null, true));

            Assert.Equal(3, Visible(a).Succeeded);
            Assert.True(a.RecordResult("D", null, true, null, true));
        }

        // --- deadline -------------------------------------------------------

        [Fact]
        public void Card_closes_N_seconds_after_the_last_result()
        {
            var a = Make();
            Ok(a);
            a.TakeRender();

            _clock.At(19.9);
            Assert.False(a.Tick(frameUsable: true));
            _clock.At(20);
            Assert.True(a.Tick(frameUsable: true));
            Assert.Equal(ActivityCardPhase.Closing, a.TakeRender().Phase);
        }

        [Fact]
        public void New_result_resets_the_deadline()
        {
            var a = Make();
            Ok(a);
            _clock.At(15);
            Ok(a);
            a.TakeRender();

            _clock.At(34.9);
            Assert.False(a.Tick(true));
            _clock.At(35);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Changed_N_applies_from_the_next_rearm()
        {
            var a = Make();
            Ok(a);               // deadline 20
            _idleSeconds = 10;
            _clock.At(5);
            Ok(a);               // deadline 15
            a.TakeRender();

            _clock.At(14.9);
            Assert.False(a.Tick(true));
            _clock.At(15);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Invalid_N_falls_back_to_the_default()
        {
            _idleSeconds = 0;
            var a = Make();
            Ok(a);
            a.TakeRender();

            _clock.At(19.9);
            Assert.False(a.Tick(true));
            _clock.At(20);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Late_render_fades_an_expired_card_instead_of_showing_it()
        {
            var a = Make();
            Ok(a);

            _clock.At(25); // UI thread was busy past the deadline
            Assert.Equal(ActivityCardPhase.Closing, a.TakeRender().Phase);
        }

        [Fact]
        public void Rendering_and_ticking_never_extend_the_card()
        {
            var a = Make();
            Ok(a);
            for (var t = 1; t < 20; t++)
            {
                _clock.At(t);
                a.TakeRender();
                a.Tick(true);
            }

            _clock.At(20);
            Assert.True(a.Tick(true));
        }

        // --- hover ----------------------------------------------------------

        [Fact]
        public void Hover_stops_the_clock_and_leave_restarts_N()
        {
            var a = Make();
            Ok(a);
            var id = Visible(a).CardId;

            _clock.At(5);
            a.PointerEntered(id);
            _clock.At(100);
            Assert.False(a.Tick(true));

            a.PointerLeft(id);
            _clock.At(119.9);
            Assert.False(a.Tick(true));
            _clock.At(120);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Idle_progress_runs_from_0_to_1_in_the_last_10_seconds_and_starts_again_with_the_deadline()
        {
            var a = Make();
            Assert.Null(a.IdleProgress());

            Ok(a);
            var id = Visible(a).CardId;
            Assert.Null(a.IdleProgress());
            _clock.At(9.9);
            Assert.Null(a.IdleProgress());
            _clock.At(10);
            Assert.Equal(0, a.IdleProgress().Value, 6);
            _clock.At(12.5);
            Assert.Equal(0.25, a.IdleProgress().Value, 6);

            Ok(a); // a new result
            Assert.Null(a.IdleProgress());
            _clock.At(27.5);
            Assert.Equal(0.5, a.IdleProgress().Value, 6);

            a.PointerEntered(id); // held open: nothing runs out
            Assert.Null(a.IdleProgress());
            _clock.At(100);
            Assert.Null(a.IdleProgress());
            a.PointerLeft(id);
            Assert.Null(a.IdleProgress());
            _clock.At(110);
            Assert.Equal(0, a.IdleProgress().Value, 6);

            _clock.At(130); // past the deadline, before the tick
            Assert.Equal(1, a.IdleProgress().Value, 6);
            a.Tick(true);
            Assert.Null(a.IdleProgress());
        }

        [Fact]
        public void Idle_progress_of_a_card_shown_for_less_than_10_seconds_uses_all_of_it()
        {
            var a = Make();
            a.ShowStatus("Agent connected", "Ready", 6);
            _clock.At(3);
            Assert.Equal(0.5, a.IdleProgress().Value, 6);
        }

        [Fact]
        public void Result_while_hovering_keeps_the_card_paused()
        {
            var a = Make();
            Ok(a);
            var id = Visible(a).CardId;
            a.PointerEntered(id);

            _clock.At(10);
            Ok(a);
            _clock.At(60);
            Assert.False(a.Tick(true));
            Assert.Equal(2, Visible(a).Succeeded);
        }

        [Fact]
        public void Leave_without_enter_does_not_rearm()
        {
            var a = Make();
            Ok(a);
            var id = Visible(a).CardId;

            _clock.At(15);
            a.PointerLeft(id);
            _clock.At(20);
            Assert.True(a.Tick(true));
        }

        // --- card lifecycle -------------------------------------------------

        [Fact]
        public void Result_after_close_starts_a_new_card_from_zero()
        {
            var a = Make();
            Ok(a);
            Fail(a);
            var first = Visible(a).CardId;

            _clock.At(20);
            a.Tick(true);
            a.CardClosed(first);
            Assert.Equal(ActivityCardPhase.Hidden, a.TakeRender().Phase);

            _clock.At(30);
            Ok(a);
            var card = Visible(a);
            Assert.NotEqual(first, card.CardId);
            Assert.Equal(1, card.Succeeded);
            Assert.Equal(0, card.Failed);
            Assert.False(card.HasFailure);
        }

        [Fact]
        public void Result_while_closing_opens_a_new_card_and_the_old_close_is_ignored()
        {
            var a = Make();
            Ok(a);
            var first = Visible(a).CardId;
            _clock.At(20);
            a.Tick(true);

            _clock.At(20.1);
            Ok(a);
            var second = Visible(a).CardId;
            Assert.NotEqual(first, second);

            a.CardClosed(first); // the old window's fade finishes late
            Assert.Equal(second, Visible(a).CardId);
        }

        [Fact]
        public void Dismiss_closes_the_card()
        {
            var a = Make();
            Ok(a);
            var id = Visible(a).CardId;

            Assert.True(a.Dismiss(id));
            var r = a.TakeRender();
            Assert.Equal(ActivityCardPhase.Closing, r.Phase);
            Assert.Equal(id, r.Card.CardId);

            a.CardClosed(id);
            Assert.Equal(ActivityCardPhase.Hidden, a.TakeRender().Phase);
        }

        [Fact]
        public void Callbacks_for_an_old_card_are_ignored()
        {
            var a = Make();
            Ok(a);
            var old = Visible(a).CardId;
            a.Dismiss(old);
            a.CardClosed(old);
            Ok(a);
            var current = Visible(a).CardId;

            a.PointerEntered(old);
            Assert.False(a.Dismiss(old));
            a.CardClosed(old);

            _clock.At(20);
            Assert.True(a.Tick(true)); // not paused by the stale enter
            Assert.Equal(current, a.TakeRender().Card.CardId);
        }

        // --- minimize / modal ---------------------------------------------

        [Fact]
        public void Results_on_an_unusable_frame_are_counted_and_shown_once_on_restore()
        {
            var a = Make();
            Ok(a, usable: false);
            Fail(a, usable: false);
            Ok(a, image: true, usable: false);

            Assert.True(a.HasUnrenderedResults);
            Assert.Equal(ActivityCardPhase.Hidden, a.TakeRender().Phase);
            Assert.False(a.FlushIfUsable(frameUsable: false));

            _clock.At(300);
            Assert.True(a.FlushIfUsable(frameUsable: true));
            Assert.False(a.FlushIfUsable(frameUsable: true));
            Assert.False(a.HasUnrenderedResults);

            var card = Visible(a);
            Assert.Equal(2, card.Succeeded);
            Assert.Equal(1, card.Failed);
            Assert.Equal(1, card.Images);

            _clock.At(319.9);
            Assert.False(a.Tick(true));
            _clock.At(320);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Visible_card_is_parked_while_the_frame_is_unusable_and_keeps_its_counts()
        {
            var a = Make();
            Ok(a);
            var id = Visible(a).CardId;

            _clock.At(5);
            Assert.True(a.Tick(frameUsable: false));
            Assert.Equal(ActivityCardPhase.Hidden, a.TakeRender().Phase);

            _clock.At(10);
            Ok(a, usable: false);
            _clock.At(500);
            a.FlushIfUsable(true);

            var card = Visible(a);
            Assert.Equal(id, card.CardId);
            Assert.Equal(2, card.Succeeded);
        }

        [Fact]
        public void Result_after_frame_becomes_unusable_is_parked_before_the_next_tick()
        {
            var a = Make();
            Ok(a);
            Assert.Equal(ActivityCardPhase.Visible, a.TakeRender().Phase);

            _clock.At(1);
            Assert.True(a.RecordResult("tool", "second", true, null, frameUsable: false));
            Assert.Equal(ActivityCardPhase.Hidden, a.TakeRender().Phase);

            Assert.True(a.FlushIfUsable(frameUsable: true));
            var restored = Visible(a);
            Assert.Equal(2, restored.Succeeded);
            Assert.Equal("second", restored.Body);
        }

        [Fact]
        public void Result_after_restore_shows_before_idling_flushes()
        {
            var a = Make();
            Ok(a, usable: false);
            Ok(a, usable: true);

            Assert.False(a.HasUnrenderedResults);
            Assert.Equal(2, Visible(a).Succeeded);
        }

        // --- status cards ---------------------------------------------------

        [Fact]
        public void Status_card_uses_its_own_duration()
        {
            var a = Make();
            Assert.True(a.ShowStatus("Toast on", "Notifications are on.", 3));

            var card = Visible(a);
            Assert.True(card.IsStatus);
            Assert.Equal("Toast on", card.Title);

            _clock.At(2.9);
            Assert.False(a.Tick(true));
            _clock.At(3);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Invalid_status_duration_falls_back_to_the_default()
        {
            var a = Make();
            Assert.True(a.ShowStatus("Toast on", "Notifications are on.", 0));
            Visible(a);

            _clock.At(ActivityAggregator.DefaultIdleSeconds - 0.1);
            Assert.False(a.Tick(true));
            _clock.At(ActivityAggregator.DefaultIdleSeconds);
            Assert.True(a.Tick(true));
        }

        [Fact]
        public void Status_card_is_not_parked_on_an_unusable_frame()
        {
            var a = Make();
            a.ShowStatus("Connected", null, 6);

            Assert.False(a.Tick(frameUsable: false));
            Assert.Equal(ActivityCardPhase.Visible, a.TakeRender().Phase);
        }

        [Fact]
        public void Status_card_does_not_cover_an_open_activity_card()
        {
            var a = Make();
            Ok(a);
            var id = Visible(a).CardId;

            Assert.False(a.ShowStatus("Connected", null, 6));
            Assert.Equal(id, Visible(a).CardId);

            var pending = Make();
            Ok(pending, usable: false);
            Assert.False(pending.ShowStatus("Connected", null, 6));
            Assert.True(pending.HasUnrenderedResults);
        }

        [Fact]
        public void Result_replaces_a_status_card_with_an_activity_card()
        {
            var a = Make();
            a.ShowStatus("Connected", null, 6);
            var status = Visible(a).CardId;

            Ok(a);
            var card = Visible(a);
            Assert.NotEqual(status, card.CardId);
            Assert.False(card.IsStatus);
            Assert.Equal(1, card.Succeeded);
        }

        [Fact]
        public void Rapid_status_cards_replace_each_other()
        {
            var a = Make();
            a.ShowStatus("Toast on", null, 3);
            var first = Visible(a).CardId;
            a.ShowStatus("Toast off", null, 3);

            var card = Visible(a);
            Assert.NotEqual(first, card.CardId);
            Assert.Equal("Toast off", card.Title);
        }

        [Fact]
        public void Status_localizer_can_change_copy_without_replacing_card_or_deadline()
        {
            var now = TimeSpan.Zero;
            var locale = "en";
            var a = new ActivityAggregator(() => 3, () => now);
            Func<ActivityStatusText> localize = () => new ActivityStatusText(
                locale == "en" ? "Enabled" : "Activé",
                locale == "en" ? "New activity will appear here." : "Les nouvelles activités apparaîtront ici.");

            Assert.True(a.ShowStatus("Enabled", "New activity will appear here.", 3, localize));
            var first = Visible(a);
            Assert.Equal("Enabled", first.StatusTextProvider().Title);

            locale = "fr";
            now = TimeSpan.FromSeconds(2);
            var refreshed = Visible(a);
            Assert.Equal(first.CardId, refreshed.CardId);
            Assert.Equal("Activé", refreshed.StatusTextProvider().Title);

            now = TimeSpan.FromSeconds(3);
            Assert.True(a.Tick(true));
        }

        // --- on / off -------------------------------------------------------

        [Fact]
        public void Off_drops_the_card_so_a_late_render_shows_only_the_off_card()
        {
            var a = Make();
            Assert.True(a.RecordResult("A", null, true, null, true)); // render posted, not yet run

            a.Reset();
            a.ShowStatus("Toast off", null, 3);

            var card = Visible(a); // the render posted before Off runs now
            Assert.True(card.IsStatus);
            Assert.Equal("Toast off", card.Title);
        }

        [Fact]
        public void Off_clears_counts_and_pending_results()
        {
            var a = Make();
            Ok(a, usable: false);
            a.Reset();
            Assert.False(a.HasUnrenderedResults);
            Assert.False(a.FlushIfUsable(true));

            Ok(a);
            Assert.Equal(1, Visible(a).Succeeded);
        }

        [Fact]
        public void Reset_with_no_card_asks_for_no_render()
        {
            Assert.False(Make().Reset());
        }

        // --- non-counting approval notices (Waiting / Cancelled) -------------

        [Fact]
        public void RecordNotice_waiting_and_cancelled_update_in_place_without_incrementing_counters_or_has_failure()
        {
            var a = Make();
            Ok(a);
            var initial = Visible(a);
            Assert.Equal(1, initial.Succeeded);
            Assert.Equal(0, initial.Failed);
            Assert.False(initial.HasFailure);

            Assert.True(a.RecordNotice("Waiting for sync approval", "Respond in Antigravity to continue",
                ToastActivityOutcome.Waiting, frameUsable: true, durationMs: 4));
            var waiting = Visible(a);
            Assert.Equal(initial.CardId, waiting.CardId);
            Assert.False(waiting.IsStatus);
            Assert.Equal(1, waiting.Succeeded);
            Assert.Equal(0, waiting.Failed);
            Assert.False(waiting.HasFailure);
            Assert.Equal(ToastActivityOutcome.Waiting, waiting.LatestOutcome);
            Assert.False(waiting.LatestSuccess);
            Assert.Equal(2, waiting.RecentEntries.Count);
            Assert.True(waiting.RecentEntries[1].IsWaiting);
            Assert.False(waiting.RecentEntries[1].IsError);

            Assert.True(a.RecordNotice("Sync declined", "No changes synced to central",
                ToastActivityOutcome.Cancelled, frameUsable: true, durationMs: 2));
            var cancelled = Visible(a);
            Assert.Equal(initial.CardId, cancelled.CardId);
            Assert.Equal(1, cancelled.Succeeded);
            Assert.Equal(0, cancelled.Failed);
            Assert.False(cancelled.HasFailure);
            Assert.Equal(ToastActivityOutcome.Cancelled, cancelled.LatestOutcome);
            Assert.True(cancelled.RecentEntries[2].IsCancelled);
            Assert.False(cancelled.RecentEntries[2].IsError);
        }

        [Fact]
        public void RecordNotice_waiting_holds_60_seconds_then_fades_cleanly()
        {
            // Visual waiting hold is 60s and fades cleanly if no Turn 2 arrives (e.g., user pressed Stop).
            var a = Make();
            _clock.At(0);
            Assert.True(a.RecordNotice(
                "Waiting for sync approval",
                "Respond in Antigravity to continue",
                ToastActivityOutcome.Waiting,
                frameUsable: true,
                holdSeconds: ActivityAggregator.WaitingApprovalSeconds));

            var waiting = Visible(a);
            Assert.Equal(0, waiting.Succeeded);
            Assert.Equal(0, waiting.Failed);
            Assert.False(waiting.HasFailure);
            Assert.Equal(ToastActivityOutcome.Waiting, waiting.LatestOutcome);

            _clock.At(59.9);
            Assert.False(a.Tick(true));

            _clock.At(60);
            Assert.True(a.Tick(true));
            Assert.Equal(ActivityCardPhase.Closing, a.TakeRender().Phase);
        }

        [Fact]
        public void CancelWaitingIfActive_closes_waiting_card_on_disconnect_but_leaves_normal_card_open()
        {
            var a = Make();
            _clock.At(0);
            Ok(a);
            Visible(a);
            Assert.False(a.CancelWaitingIfActive());
            Assert.Equal(ActivityCardPhase.Visible, a.TakeRender().Phase);

            a.RecordNotice("Waiting for sync approval", "Respond in Antigravity to continue",
                ToastActivityOutcome.Waiting, frameUsable: true);
            Assert.Equal(ToastActivityOutcome.Waiting, Visible(a).LatestOutcome);

            Assert.True(a.CancelWaitingIfActive());
            Assert.Equal(ActivityCardPhase.Closing, a.TakeRender().Phase);
        }

        [Fact]
        public void RecordResult_after_waiting_clears_waiting_hold_and_restores_normal_idle_timeout()
        {
            var a = Make();
            _clock.At(0);
            a.RecordNotice("Waiting for sync approval", "Respond in Antigravity to continue",
                ToastActivityOutcome.Waiting, frameUsable: true,
                holdSeconds: ActivityAggregator.WaitingApprovalSeconds);
            var cardId = Visible(a).CardId;

            _clock.At(5);
            a.RecordResult("Save Sync", "Synced with central", true, null, true);
            var settled = Visible(a);
            Assert.Equal(cardId, settled.CardId);
            Assert.Equal(1, settled.Succeeded);
            Assert.Equal(0, settled.Failed);
            Assert.False(settled.HasFailure);
            Assert.Equal(ToastActivityOutcome.Success, settled.LatestOutcome);

            _clock.At(24.9);
            Assert.False(a.Tick(true));
            _clock.At(25);
            Assert.True(a.Tick(true));
            Assert.Equal(ActivityCardPhase.Closing, a.TakeRender().Phase);
        }
    }
}
