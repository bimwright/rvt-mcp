using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace RvtMcp.Plugin.Views.Toast
{
    /// <summary>What the single toast window shows. Immutable; a new one per change.</summary>
    public sealed class ActivitySnapshot
    {
        public ActivitySnapshot(long cardId, bool isStatus, int succeeded, int failed, int images,
            string title, string body, bool latestSuccess, bool hasFailure,
            Func<ActivityStatusText> statusTextProvider = null, string imagePath = null,
            IReadOnlyList<ToastActivityEntry> recentEntries = null, int reports = 0,
            ToastActivityOutcome? latestOutcome = null)
        {
            CardId = cardId;
            IsStatus = isStatus;
            Succeeded = succeeded;
            Failed = failed;
            Images = images;
            Reports = reports;
            Title = title;
            Body = body;
            LatestOutcome = latestOutcome ?? (latestSuccess ? ToastActivityOutcome.Success : ToastActivityOutcome.Error);
            LatestSuccess = LatestOutcome == ToastActivityOutcome.Success;
            HasFailure = hasFailure;
            StatusTextProvider = statusTextProvider;
            ImagePath = imagePath;
            RecentEntries = ToastActivityLog.Freeze(recentEntries);
        }

        /// <summary>Never reused — a window callback carrying an old id is ignored.</summary>
        public long CardId { get; }
        /// <summary>Connected / toast on / toast off confirmation: no counters.</summary>
        public bool IsStatus { get; }
        public int Succeeded { get; }
        public int Failed { get; }
        public int Images { get; }
        /// <summary>Saved agent reports on this card; each is also counted in <see cref="Succeeded"/>.</summary>
        public int Reports { get; }
        /// <summary>Activity card: the latest tool. Status card: the status title.</summary>
        public string Title { get; }
        /// <summary>Activity card: the latest result's body. Status card: the status line.</summary>
        public string Body { get; }
        public ToastActivityOutcome LatestOutcome { get; }
        public bool LatestSuccess { get; }
        /// <summary>Set by the card's first failure and kept until the card closes.</summary>
        public bool HasFailure { get; }
        /// <summary>
        /// Optional late-bound status copy. Activity cards leave this null and keep
        /// their captured result text.
        /// </summary>
        public Func<ActivityStatusText> StatusTextProvider { get; }
        /// <summary>Allowlisted capture shown as the card thumbnail, or null. A capture stays for at
        /// least <see cref="ActivityAggregator.ThumbnailHoldSeconds"/>; after that the newest
        /// result decides (its own capture, or none).</summary>
        public string ImagePath { get; }
        /// <summary>All compact outcomes in this card, oldest first; the preview scrolls to the latest.</summary>
        public IReadOnlyList<ToastActivityEntry> RecentEntries { get; }
    }

    /// <summary>Localized title/body for a status card, resolved at render time.</summary>
    public sealed class ActivityStatusText
    {
        public ActivityStatusText(string title, string body)
        {
            Title = title;
            Body = body;
        }

        public string Title { get; }
        public string Body { get; }
    }

    public enum ActivityCardPhase { Hidden, Visible, Closing }

    public readonly struct ActivityRender
    {
        public ActivityRender(ActivityCardPhase phase, ActivitySnapshot card)
        {
            Phase = phase;
            Card = card;
        }

        public ActivityCardPhase Phase { get; }
        /// <summary>The card to show, or to fade out when Closing; null when Hidden.</summary>
        public ActivitySnapshot Card { get; }
    }

    /// <summary>
    /// State of the one activity toast: per-card counters, the idle deadline, hover pause,
    /// minimize/modal parking and status cards. Pure and clock-injected so the timing rules
    /// are unit-tested; the WPF side only reconciles its single window to <see cref="TakeRender"/>.
    ///
    /// Mutators return true when the caller must post a render. Further changes before that
    /// render runs return false, so a burst of results costs one render. Only a new result and
    /// a real pointer leave re-arm the deadline — rendering, ticking and status cards never do.
    /// </summary>
    public sealed class ActivityAggregator
    {
        public const int DefaultIdleSeconds = 20;
        /// <summary>How long an approval wait notice stays visible before fading cleanly (60 s; server/add-in TTL stays 10 min).</summary>
        public const int WaitingApprovalSeconds = 60;
        /// <summary>The end of the idle time that is shown on the card.</summary>
        private const int ClosingSeconds = 10;
        public const int ThumbnailHoldSeconds = 5;

        // Pending: counted while the Revit frame was unusable, shown by FlushIfUsable.
        private enum Phase { None, Pending, Visible, Closing }

        private readonly object _gate = new object();
        private readonly Func<int> _idleSeconds;
        private readonly Func<TimeSpan> _now;
        private readonly ToastActivityLog _recentEntries = new ToastActivityLog();
        private readonly Func<DateTimeOffset> _wallClock;

        private Phase _phase;
        private long _cardId;
        private long _lastCardId;
        private bool _isStatus;
        private int _statusSeconds;
        private int _waitingHoldSeconds;
        private int _succeeded;
        private int _failed;
        private int _images;
        private int _reports;
        private string _title;
        private string _body;
        private string _imagePath;
        private TimeSpan _imageShownAt;
        // A result that arrived while the current capture was still held: its image, or
        // null to clear. Only the newest waiting change is kept.
        private bool _imageChangePending;
        private string _pendingImagePath;
        private ToastActivityOutcome _latestOutcome;
        private bool _latestSuccess;
        private bool _hasFailure;
        private Func<ActivityStatusText> _statusTextProvider;
        private bool _hovering;
        private TimeSpan _deadline;
        private TimeSpan _idleTime;
        private bool _renderPending;

        /// <param name="idleSeconds">Read each time the deadline is set, so a changed setting
        /// applies from the next re-arm. Called under the lock — must be cheap.</param>
        /// <param name="now">Monotonic clock; defaults to a Stopwatch.</param>
        public ActivityAggregator(Func<int> idleSeconds = null, Func<TimeSpan> now = null,
            Func<DateTimeOffset> wallClock = null)
        {
            _wallClock = wallClock ?? (() => DateTimeOffset.Now);
            _idleSeconds = idleSeconds ?? (() => DefaultIdleSeconds);
            if (now == null)
            {
                var sw = Stopwatch.StartNew();
                now = () => sw.Elapsed;
            }
            _now = now;
        }

        public bool HasUnrenderedResults
        {
            get { lock (_gate) return _phase == Phase.Pending; }
        }

        /// <summary>True while any card (activity or status) is currently visible.</summary>
        public bool HasVisibleCard
        {
            get { lock (_gate) return _phase == Phase.Visible; }
        }

        /// <summary>True while a status card is currently visible.</summary>
        public bool IsShowingStatus
        {
            get { lock (_gate) return _phase == Phase.Visible && _isStatus; }
        }

        /// <param name="reportId">The saved agent report this result created (its row opens it).</param>
        public bool RecordResult(string title, string body, bool success, string imagePath, bool frameUsable,
            long? durationMs = null, string reportId = null)
        {
            var entry = new ToastActivityEntry(title, body, success, durationMs, _wallClock(),
                isCapture: !string.IsNullOrEmpty(imagePath), reportId: reportId);
            lock (_gate)
            {
                var activityOpen = !_isStatus && (_phase == Phase.Visible || _phase == Phase.Pending);
                if (!activityOpen)
                    StartCard(isStatus: false, frameUsable ? Phase.Visible : Phase.Pending);
                else if (_phase == Phase.Pending && frameUsable)
                    _phase = Phase.Visible;

                if (success)
                {
                    _succeeded++;
                    if (!string.IsNullOrEmpty(imagePath))
                        _images++;
                    if (entry.IsReport)
                        _reports++;
                }
                else
                {
                    _failed++;
                    _hasFailure = true;
                }
                _title = entry.Title;
                _body = entry.Body;
                _latestOutcome = entry.Outcome;
                _latestSuccess = success;
                _waitingHoldSeconds = 0;
                _recentEntries.Add(entry);

                // A result can arrive after the owner became minimized/disabled but
                // before the manager's next timer tick. Park the visible card now so
                // the queued render cannot update or expose a window over a modal frame.
                if (!_isStatus && !frameUsable && _phase == Phase.Visible)
                    _phase = Phase.Pending;

                SetImage(success && !string.IsNullOrEmpty(imagePath) ? imagePath : null);
                if (_phase == Phase.Visible)
                    Rearm();
                return RequestRender();
            }
        }

        /// <summary>
        /// Records a non-counting approval/status notice (<see cref="ToastActivityOutcome.Waiting"/> or
        /// <see cref="ToastActivityOutcome.Cancelled"/>) on the activity card without incrementing Success/Failed
        /// or setting sticky <c>HasFailure</c>. Updates an already-open activity card in place.
        /// </summary>
        public bool RecordNotice(
            string title,
            string body,
            ToastActivityOutcome outcome,
            bool frameUsable,
            long? durationMs = null,
            int? holdSeconds = null)
        {
            if (outcome != ToastActivityOutcome.Waiting && outcome != ToastActivityOutcome.Cancelled)
                throw new ArgumentOutOfRangeException(nameof(outcome), "RecordNotice only accepts Waiting or Cancelled.");

            var entry = new ToastActivityEntry(title, body, success: false, durationMs: durationMs,
                completedAt: _wallClock(), outcome: outcome);
            lock (_gate)
            {
                var activityOpen = !_isStatus && (_phase == Phase.Visible || _phase == Phase.Pending);
                if (!activityOpen)
                    StartCard(isStatus: false, frameUsable ? Phase.Visible : Phase.Pending);
                else if (_phase == Phase.Pending && frameUsable)
                    _phase = Phase.Visible;

                _title = entry.Title;
                _body = entry.Body;
                _latestOutcome = outcome;
                _latestSuccess = false;
                _waitingHoldSeconds = outcome == ToastActivityOutcome.Waiting
                    ? (holdSeconds.HasValue && holdSeconds.Value > 0 ? holdSeconds.Value : WaitingApprovalSeconds)
                    : 0;
                _recentEntries.Add(entry);

                if (!_isStatus && !frameUsable && _phase == Phase.Visible)
                    _phase = Phase.Pending;

                if (_phase == Phase.Visible)
                    Rearm();
                return RequestRender();
            }
        }

        /// <summary>A status card never covers an activity card that is open.</summary>
        public bool ShowStatus(string title, string body, int seconds,
            Func<ActivityStatusText> statusTextProvider = null)
        {
            lock (_gate)
            {
                if (!_isStatus && (_phase == Phase.Visible || _phase == Phase.Pending))
                    return false;

                StartCard(isStatus: true, Phase.Visible);
                _statusSeconds = seconds > 0 ? seconds : DefaultIdleSeconds;
                _title = title;
                _body = body;
                _statusTextProvider = statusTextProvider;
                _latestOutcome = ToastActivityOutcome.Success;
                _latestSuccess = true;
                Rearm();
                return RequestRender();
            }
        }

        /// <summary>Updates an already-visible status card in place (same CardId) and re-arms its timer.</summary>
        public bool UpdateVisibleStatus(string title, string body, int seconds,
            Func<ActivityStatusText> statusTextProvider = null)
        {
            lock (_gate)
            {
                if (_phase != Phase.Visible || !_isStatus)
                    return false;
                _statusSeconds = seconds > 0 ? seconds : DefaultIdleSeconds;
                _title = title;
                _body = body;
                _statusTextProvider = statusTextProvider;
                _latestOutcome = ToastActivityOutcome.Success;
                _latestSuccess = true;
                Rearm();
                return RequestRender();
            }
        }

        /// <summary>Keeps an already-visible card open while the user adjusts live visual settings.</summary>
        public void RearmVisible()
        {
            lock (_gate)
            {
                if (_phase != Phase.Visible)
                    return;
                Rearm();
            }
        }

        /// <summary>Toast turned on or off: drop the card and its counters.</summary>
        public bool Reset()
        {
            lock (_gate)
            {
                if (_phase == Phase.None)
                    return false;
                _phase = Phase.None;
                ClearRecentContent();
                return RequestRender();
            }
        }

        /// <summary>
        /// Clears a hanging <see cref="ToastActivityOutcome.Waiting"/> state immediately when the MCP
        /// client disconnects so the waiting spinner never lingers on Revit after a client restart or abort.
        /// Non-waiting cards are left untouched.
        /// </summary>
        public bool CancelWaitingIfActive()
        {
            lock (_gate)
            {
                if (_isStatus || _latestOutcome != ToastActivityOutcome.Waiting)
                    return false;
                if (_phase == Phase.Pending)
                {
                    _phase = Phase.None;
                    ClearRecentContent();
                    return RequestRender();
                }
                if (_phase != Phase.Visible)
                    return false;
                _waitingHoldSeconds = 0;
                _phase = Phase.Closing;
                return RequestRender();
            }
        }

        /// <summary>Idling: show results counted while the frame was unusable, with a fresh deadline.</summary>
        public bool FlushIfUsable(bool frameUsable)
        {
            lock (_gate)
            {
                if (_phase != Phase.Pending || !frameUsable)
                    return false;
                _phase = Phase.Visible;
                _hovering = false;
                if (_imagePath != null)
                    _imageShownAt = _now();
                Rearm();
                return RequestRender();
            }
        }

        /// <summary>
        /// Timer: close an expired card. An activity card on an unusable frame is parked
        /// instead, so a minimized Revit comes back to the full counts, not to nothing.
        /// Also applies a thumbnail change that waited for the current capture's hold,
        /// except while the pointer is on the card (it may be heading for the thumbnail).
        /// </summary>
        public bool Tick(bool frameUsable)
        {
            lock (_gate)
            {
                if (_phase != Phase.Visible)
                    return false;
                if (!_isStatus && !frameUsable)
                {
                    _phase = Phase.Pending;
                    _hovering = false;
                    return RequestRender();
                }
                if (Expired())
                {
                    _phase = Phase.Closing;
                    return RequestRender();
                }
                if (!_imageChangePending || _hovering || _now() < _imageShownAt + ImageHold)
                    return false;
                ShowImage(_pendingImagePath);
                return RequestRender();
            }
        }

        /// <summary>
        /// Returns true when the card must be rendered. A hover after the deadline
        /// closes the card; the caller has to consume that render or the next result sticks.
        /// </summary>
        public bool PointerEntered(long cardId)
        {
            lock (_gate)
            {
                if (!IsLive(cardId))
                    return false;

                // A late MouseEnter can arrive after the deadline but before the
                // timer tick. Do not pause an already expired card indefinitely.
                if (Expired())
                {
                    _phase = Phase.Closing;
                    return RequestRender();
                }

                _hovering = true;
                return false;
            }
        }

        public void PointerLeft(long cardId)
        {
            lock (_gate)
            {
                if (!IsLive(cardId) || !_hovering)
                    return;
                _hovering = false;
                Rearm();
            }
        }

        /// <summary>× on the card.</summary>
        public bool Dismiss(long cardId)
        {
            lock (_gate)
            {
                if (!IsLive(cardId))
                    return false;
                _phase = Phase.Closing;
                return RequestRender();
            }
        }

        /// <summary>The window for this card has closed; its counters are gone.</summary>
        public void CardClosed(long cardId)
        {
            lock (_gate)
            {
                if (cardId == _cardId && (_phase == Phase.Visible || _phase == Phase.Closing))
                {
                    _phase = Phase.None;
                    ClearRecentContent();
                }
            }
        }

        /// <summary>
        /// The state to render now. Checks the deadline first, so a render that runs late
        /// (UI thread was busy) fades an expired card instead of showing it again.
        /// </summary>
        public ActivityRender TakeRender()
        {
            lock (_gate)
            {
                _renderPending = false;
                if (_phase == Phase.Visible && Expired())
                    _phase = Phase.Closing;

                switch (_phase)
                {
                    case Phase.Visible:
                        return new ActivityRender(ActivityCardPhase.Visible, Snapshot());
                    case Phase.Closing:
                        return new ActivityRender(ActivityCardPhase.Closing, Snapshot());
                    default:
                        return new ActivityRender(ActivityCardPhase.Hidden, null);
                }
            }
        }

        private void StartCard(bool isStatus, Phase phase)
        {
            _cardId = ++_lastCardId;
            _phase = phase;
            _isStatus = isStatus;
            _waitingHoldSeconds = 0;
            _succeeded = 0;
            _failed = 0;
            _images = 0;
            _reports = 0;
            _recentEntries.Clear();
            _title = null;
            _body = null;
            _imagePath = null;
            _imageChangePending = false;
            _pendingImagePath = null;
            _latestOutcome = ToastActivityOutcome.Error;
            _latestSuccess = false;
            _hasFailure = false;
            _statusTextProvider = null;
            _hovering = false;
        }

        private void ClearRecentContent()
        {
            _recentEntries.Clear();
            _title = null;
            _body = null;
            _waitingHoldSeconds = 0;
        }

        private void Rearm()
        {
            if (_hovering)
                return;
            int seconds;
            if (_isStatus)
                seconds = _statusSeconds;
            else if (_latestOutcome == ToastActivityOutcome.Waiting && _waitingHoldSeconds > 0)
                seconds = _waitingHoldSeconds;
            else
            {
                seconds = _idleSeconds();
                if (seconds <= 0)
                    seconds = DefaultIdleSeconds;
            }
            _idleTime = TimeSpan.FromSeconds(seconds);
            _deadline = _now() + _idleTime;
        }

        /// <summary>
        /// How far the visible card is through its last <see cref="ClosingSeconds"/> seconds, or through the whole
        /// idle time when that is shorter: 1 when it closes. Null before that and when nothing runs out, for example
        /// while the pointer holds the card open.
        /// </summary>
        public double? IdleProgress()
        {
            lock (_gate)
            {
                if (_phase != Phase.Visible || _hovering)
                    return null;
                var shown = Math.Min(ClosingSeconds, _idleTime.TotalSeconds);
                var left = (_deadline - _now()).TotalSeconds;
                return left > shown ? (double?)null : Math.Max(0, Math.Min(1, 1 - left / shown));
            }
        }

        private bool Expired() => !_hovering && _now() >= _deadline;

        private static readonly TimeSpan ImageHold = TimeSpan.FromSeconds(ThumbnailHoldSeconds);

        /// <summary>A visible capture younger than the hold is not replaced yet; the change waits for Tick.</summary>
        private void SetImage(string path)
        {
            if (_imagePath != null && _phase == Phase.Visible && _now() < _imageShownAt + ImageHold)
            {
                _imageChangePending = true;
                _pendingImagePath = path;
                return;
            }
            ShowImage(path);
        }

        private void ShowImage(string path)
        {
            _imagePath = path;
            _imageShownAt = _now();
            _imageChangePending = false;
            _pendingImagePath = null;
        }

        private bool IsLive(long cardId) => cardId == _cardId && _phase == Phase.Visible;

        private bool RequestRender()
        {
            if (_renderPending)
                return false;
            _renderPending = true;
            return true;
        }

        private ActivitySnapshot Snapshot() => new ActivitySnapshot(
            _cardId, _isStatus, _succeeded, _failed, _images, _title, _body, _latestSuccess, _hasFailure,
            _statusTextProvider, _imagePath, _recentEntries.Snapshot(), _reports, _latestOutcome);
    }
}
