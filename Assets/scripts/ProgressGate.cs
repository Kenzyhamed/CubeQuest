using System;
using UnityEngine;

/// <summary>
/// The gate in front of every intervention: is the hand making progress toward
/// the current goal? Stalled is the only state in which anything downstream may
/// act. Diagnosing WHY the hand stalled is StallClassifier's job, not this one's.
///
///   Idle         not armed: no active trial, or inside the arming delay
///   Progressing  armed, and the hand has closed on the goal recently
///   Stalled      armed, and NetProgressCm has stayed under the threshold
///                for enterAfterSeconds over a full progress window
///   NotLooking   armed, head off the shelves - the engine is suspended
///   Break        armed, RandomGrab break running - the engine is suspended
///                (InterventionLadder drives it; see BeginBreak/EndBreak)
///
/// NotLooking gates everything else (spec section 3, "Not looking pre-empts
/// the ladder"). It is checked first, every armed frame: head past
/// notLookingAngleDeg enters it at once, from Progressing or Stalled. The
/// stall clock is held at zero throughout. Looking back does not leave it -
/// only notLookingRecoverSeconds of continuous looking does (LookAwayModel),
/// and then the engine restarts as if freshly armed: Progressing, stall clock
/// zero, and LookingResumed raised so the ladder starts again from rung 1.
/// The pointing hand (NotLookingPointer) reads NotLookingHandShown.
///
/// The safety property: no intervention while the participant is making
/// progress. It holds by construction here, because:
///
///   - Stalled needs a FULL progress window of data. ReachAnalyzer flushes its
///     window on every stage change and hand switch, so the window restarts
///     from zero and nothing can stall until a whole window has been measured
///     against the new goal. Without this, the zero that follows a flush
///     would read as "no progress" the instant a stage completed.
///   - GoalsChanged (a requirement satisfied - never a stage relabel or a
///     grab-tracking dropout, which TrialRunner keeps out of the goal set)
///     resets the stall clock and counts as progress (spec
///     section 2): completing a stage is the strongest evidence of engagement.
///   - Any progress releases Stalled immediately (releaseSeconds 0).
///   - A NaN (no goal resolvable) never counts as no progress.
///
/// Earliest possible Stalled after a trial start or a stage change is
/// therefore max(armingDelay, progressWindow) + enterAfterSeconds - about
/// 13s at the defaults.
///
/// Reads TrialRunner and ReachAnalyzer; calls into neither.
/// </summary>
[DefaultExecutionOrder(20)]   // after ReachAnalyzer, so this frame's numbers are read
public class ProgressGate : MonoBehaviour
{
    [Header("references")]
    [Tooltip("Left blank, taken from this GameObject.")]
    [SerializeField] ReachAnalyzer reach;

    [Tooltip("Left blank, TrialRunner.Instance.")]
    [SerializeField] TrialRunner trialRunner;

    [Header("tuning - pilot values, not settled")]
    [Tooltip("After StartTrial, the engine stays Idle this long so the " +
             "participant has time to see the target.")]
    [SerializeField] float armingDelaySeconds = 1.5f;

    [Tooltip("Net closure over the progress window below this counts as no " +
             "progress. 15cm over the 3s window = an average approach of 5cm/s; " +
             "a slower approach than that reads as no progress.")]
    [SerializeField] float progressThresholdCm = 15f;

    [Tooltip("Net closure must also be at least this share of the distance the " +
             "hand travelled over the window. A reach toward the goal scores " +
             "~0.7-1; waving the hand about scores ~0.1 and so does not count " +
             "as progress, however much of it there is. 0 = off (old behaviour).")]
    [SerializeField, Range(0f, 1f)] float minProgressEfficiency = 0.35f;

    // Was stallConfirmSeconds. Deliberately NOT [FormerlySerializedAs]: the
    // scene held 1, and carrying that over would silently keep the old value
    // instead of the 10 this was renamed to set.
    [Tooltip("How long 'no progress' must hold, after the window is full, " +
             "before Stalled is entered.")]
    [SerializeField] float enterAfterSeconds = 10f;

    [Tooltip("How long progress must hold before Stalled releases. Keep at 0: " +
             "leaving Stalled late is how an intervention fires on someone " +
             "who has already started moving.")]
    [SerializeField] float releaseSeconds = 0f;

    [Tooltip("The window counts as full at this fraction of the analyzer's " +
             "progress window. Just under 1 so sample timing cannot hold it " +
             "one sample short forever.")]
    [SerializeField, Range(0.5f, 1f)] float windowFullFraction = 0.95f;

    [Header("not looking - pilot values, not settled")]
    [Tooltip("Left blank, found in the scene. Supplies the head angle.")]
    [SerializeField] ParticipantStateTracker tracker;

    [Tooltip("Head more than this far off the shelves suspends the engine. " +
             "Was the classifier's headAngleDeg.")]
    [SerializeField] float notLookingAngleDeg = 45f;

    [Tooltip("Seconds looking away before the head-relative pointing hand appears.")]
    [SerializeField] float notLookingHandSeconds = 5f;

    [Tooltip("Continuous seconds looking back at the shelves before the engine " +
             "resumes. A glance back does not count.")]
    [SerializeField] float notLookingRecoverSeconds = 4f;

    [Tooltip("NotLooking's prompts (spec 3b): exactly 3 clips directing them to " +
             "look at the shelves. One plays, at random and never the last one, " +
             "each time the pointing hand appears.")]
    [SerializeField] AudioClip[] notLookingPrompts = new AudioClip[0];

    [Tooltip("While the pointing hand is shown, seconds of silence after a NotLooking " +
             "clip ends before the next one.")]
    [SerializeField] float notLookingRepeatSeconds = 2f;
    public const int NotLookingBankSize = 3;

    [Header("debug")]
    [Tooltip("Log every state change and clock reset, tagged [CubeQuest/Gate].")]
    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] EngineState debugState;
    [SerializeField] bool debugTrialActive;
    [SerializeField] bool debugArmed;
    [SerializeField] float debugArmingRemainingSeconds;
    [SerializeField] float debugNetProgressCm;
    [SerializeField] float debugPathLengthCm;
    [SerializeField] float debugWindowFilledSeconds;
    [SerializeField] bool debugWindowFull;
    [SerializeField] bool debugNoProgress;
    [SerializeField] float debugStallClockSeconds;
    [SerializeField] float debugSecondsInState;
    [SerializeField] string debugLastReset = "-";

    // ── reads ─────────────────────────────────────────────────────────────

    public EngineState State { get; private set; } = EngineState.Idle;

    /// <summary>(previous, next)</summary>
    public event Action<EngineState, EngineState> StateChanged;

    /// <summary>Trial active and past the arming delay.</summary>
    public bool Armed { get; private set; }

    /// <summary>Seconds the no-progress condition has held. Zeroed on every GoalsChanged.</summary>
    public float StallClockSeconds => _latch.TrueSeconds;

    public float SecondsInState => Time.time - _stateEnteredAt;

    public float NotLookingAngleDeg => notLookingAngleDeg;
    public AudioClip[] NotLookingPrompts => notLookingPrompts;

    /// <summary>Away or recovering: the engine is suspended.</summary>
    public bool NotLooking => _lookAway.Suspended;

    /// <summary>The head-relative pointing hand should be showing.</summary>
    public bool NotLookingHandShown => _lookAway.HandShown;

    public LookAwayModel.Phase NotLookingPhase => _lookAway.Current;

    /// <summary>Seconds looked back so far, while recovering.</summary>
    public float NotLookingRecoveringSeconds => _lookAway.RecoveringSeconds;
    public float NotLookingRecoverSeconds => notLookingRecoverSeconds;

    /// <summary>
    /// Raised on the frame the engine resumes after NotLooking (4s of
    /// sustained looking). The ladder restarts from rung 1 on it.
    /// </summary>
    public event Action LookingResumed;


    // ── internals ─────────────────────────────────────────────────────────

    LatchedDetector _latch;
    readonly LookAwayModel _lookAway = new LookAwayModel();
    TrialRunner _subscribedRunner;
    bool _wasTrialActive;
    float _armAt = float.PositiveInfinity;
    float _stateEnteredAt;

    void Awake()
    {
        if (reach == null) reach = GetComponent<ReachAnalyzer>();
        if (tracker == null) tracker = FindFirstObjectByType<ParticipantStateTracker>();
        _latch = new LatchedDetector(enterAfterSeconds, releaseSeconds);
        SyncLookAwayTuning();
    }

    void SyncLookAwayTuning()
    {
        _lookAway.HandDelaySeconds = notLookingHandSeconds;
        _lookAway.RecoverSeconds = notLookingRecoverSeconds;
    }

    void OnValidate()
    {
        armingDelaySeconds = Mathf.Max(0f, armingDelaySeconds);
        enterAfterSeconds = Mathf.Max(0f, enterAfterSeconds);
        releaseSeconds = Mathf.Max(0f, releaseSeconds);
        notLookingAngleDeg = Mathf.Clamp(notLookingAngleDeg, 1f, 180f);
        notLookingHandSeconds = Mathf.Max(0f, notLookingHandSeconds);
        notLookingRecoverSeconds = Mathf.Max(0f, notLookingRecoverSeconds);
        int bank = notLookingPrompts != null ? notLookingPrompts.Length : 0;
        if (bank != NotLookingBankSize)
            Debug.LogWarning($"[CubeQuest/Audio] NotLooking has {bank} prompt clips - the bank should be exactly {NotLookingBankSize}.", this);
        SyncLookAwayTuning();

        if (_latch != null)
        {
            _latch.LatchSeconds = enterAfterSeconds;
            _latch.ReleaseSeconds = releaseSeconds;
        }
    }

    void OnEnable() => Subscribe();

    void OnDisable()
    {
        Unsubscribe();
        // A disabled gate must not leave anything believing it is Stalled.
        OnBreak = false;
        _lookAway.Reset();
        SetState(EngineState.Idle, "disabled");
    }

    // TrialRunner.Instance is set in its Awake, which may run after this
    // OnEnable - so subscription is retried from Update until it lands.
    void Subscribe()
    {
        TrialRunner runner = Runner();
        if (runner == null || runner == _subscribedRunner) return;

        Unsubscribe();
        runner.GoalsChanged += OnGoalsChanged;
        runner.TrialStarted += OnTrialStarted;
        _subscribedRunner = runner;
    }

    void Unsubscribe()
    {
        if (_subscribedRunner == null) return;
        _subscribedRunner.GoalsChanged -= OnGoalsChanged;
        _subscribedRunner.TrialStarted -= OnTrialStarted;
        _subscribedRunner = null;
    }

    TrialRunner Runner() => trialRunner != null ? trialRunner : TrialRunner.Instance;

    // ── resets ────────────────────────────────────────────────────────────

    // StartTrial on an already-active trial (a dashboard level jump) is a new
    // trial too, so this is driven by the event, not only by the edge below.
    void OnTrialStarted(LevelSpec spec, int levelIndex)
    {
        BeginArming($"trial start, level {levelIndex} ({spec.Letter})");

        // StartTrial sets TrialActive before raising this event, so without
        // this the edge check in Update would see the same start a frame later
        // and arm a second time.
        _wasTrialActive = true;
    }

    // Section 2: only a satisfied requirement - the goal set shrinking - resets
    // the stall clock and counts as progress. The Stage label changing does not.
    // Driven by GoalsChanged rather than StageChanged because Stage cannot see
    // every completion - in S3, shape done before colour leaves Stage at Color
    // while the outstanding set shrinks.
    void OnGoalsChanged()
    {
        TrialRunner runner = Runner();
        int count = runner != null ? runner.OutstandingGoals.Count : 0;

        _latch.Reset();
        debugLastReset = $"goals changed ({count} outstanding, stage " +
                         $"{(runner != null ? runner.Stage.ToString() : "-")})";
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Gate] stall clock reset: {debugLastReset}", this);

        // An empty set is a trial reset, teardown or placement, not something
        // to call progress - the trial-start and inactive paths set the state.
        // Not while NotLooking: that suspension only ends through recovery.
        if (Armed && count > 0 && !_lookAway.Suspended && !OnBreak) SetState(EngineState.Progressing, debugLastReset);
    }

    void BeginArming(string reason)
    {
        _armAt = Time.time + armingDelaySeconds;
        Armed = false;
        _latch.Reset();
        _lookAway.Reset();
        debugLastReset = reason;
        OnBreak = false;
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Gate] arming in {armingDelaySeconds:F1}s: {reason}", this);
        SetState(EngineState.Idle, reason);
    }

    // ── frame ─────────────────────────────────────────────────────────────

    void Update()
    {
        Subscribe();

        TrialRunner runner = Runner();
        bool trialActive = runner != null && runner.TrialActive;

        // Edge backstop, only for a StartTrial that ran before this subscribed.
        // When the event was heard, OnTrialStarted already marked the edge seen.
        if (trialActive && !_wasTrialActive) BeginArming("trial active (edge)");
        _wasTrialActive = trialActive;

        if (!trialActive)
        {
            Armed = false;
            _armAt = float.PositiveInfinity;
            OnBreak = false;
            _latch.Reset();
            _lookAway.Reset();
            SetState(EngineState.Idle, "no active trial");
            Mirror(trialActive, false, false);
            return;
        }

        if (!Armed)
        {
            if (Time.time < _armAt)
            {
                Mirror(trialActive, false, false);
                return;
            }

            Armed = true;
            _latch.Reset();
            SetState(EngineState.Progressing, "armed");
        }

        // A RandomGrab break suspends everything, NotLooking included, until
        // InterventionLadder ends it with the target cube back on the shelf.
        if (OnBreak)
        {
            _latch.Reset();
            Mirror(trialActive, false, false);
            return;
        }

        // NotLooking gates everything below it.
        if (TickNotLooking())
        {
            _latch.Reset();   // the stall clock does not run, and restarts from zero
            Mirror(trialActive, false, false);
            return;
        }

        // The condition. NaN (no goal) is never "no progress": it cannot be
        // measured, so it must not be able to stall anyone.
        bool windowFull = false, noProgress = false, measurable = false;
        if (reach != null)
        {
            float net = reach.NetProgressCm;
            measurable = !float.IsNaN(net);
            windowFull = reach.ProgressWindowFilledSeconds >=
                         reach.ProgressWindowSeconds * windowFullFraction;

            // Progress = closed enough distance AND did it purposefully. Waving
            // about closes 2cm by chance all the time; it must not restart the
            // stall clock.
            bool closedEnough = net >= progressThresholdCm;
            bool purposeful = net >= minProgressEfficiency * reach.PathLengthCm;
            noProgress = measurable && windowFull && !(closedEnough && purposeful);
        }

        // A part-filled window (just after the active hand switched) is no
        // evidence either way: hold the stall clock rather than restart it.
        // Goal changes and arming reset the clock explicitly, elsewhere.
        bool stalled = measurable && !windowFull
            ? _latch.Latched
            : _latch.Tick(noProgress, Time.deltaTime);

        // A stall that clears because nothing is left to do (cube placed, set
        // emptied) is not progress resuming - say which it was.
        bool goalsEmpty = runner.OutstandingGoals.Count == 0;
        SetState(stalled ? EngineState.Stalled : EngineState.Progressing,
                 stalled ? $"net {reach.NetProgressCm:F1}cm over {reach.PathLengthCm:F0}cm path (need {progressThresholdCm:F1}cm, {minProgressEfficiency:P0} of path)"
                 : goalsEmpty ? "trial ended"
                 : "progress");

        Mirror(trialActive, windowFull, noProgress);
    }

    // ── RandomGrab break ──────────────────────────────────────────────────
    // Driven by InterventionLadder, which owns the concern and the timer.

    /// <summary>In a RandomGrab break: the engine is suspended.</summary>
    public bool OnBreak { get; private set; }

    /// <summary>Suspend the engine for a RandomGrab break. Armed trials only.</summary>
    public bool BeginBreak(string reason)
    {
        if (!Armed || OnBreak) return false;
        OnBreak = true;
        _latch.Reset();
        _lookAway.Reset();
        SetState(EngineState.Break, reason);
        return true;
    }

    /// <summary>
    /// The target cube is back: re-arm with the stall clock zeroed, the same
    /// way NotLooking resumes.
    /// </summary>
    public void EndBreak(string reason)
    {
        if (!OnBreak) return;
        OnBreak = false;
        _latch.Reset();
        SetState(EngineState.Progressing, reason);
    }

    // True while the engine is suspended. Handles entering NotLooking and,
    // after the sustained-looking recovery, restarting the engine fresh.
    bool TickNotLooking()
    {
        float head = tracker != null ? tracker.HeadAngleFromShelvesDeg : float.NaN;
        bool away = head > notLookingAngleDeg;   // NaN (no head) is never away

        LookAwayModel.Change change = _lookAway.Tick(away, Time.deltaTime);
        bool log = ParticipantMachine.IsThisOne(ParticipantMachine.Mode.Auto);

        switch (change)
        {
            case LookAwayModel.Change.WentAway:
                SetState(EngineState.NotLooking, $"head {head:F0} deg > {notLookingAngleDeg:F0}");
                if (log) EngineLog.Event("not_looking", "away", $"head {head:F0} deg", _lookAway.AwaySeconds);
                break;

            case LookAwayModel.Change.HandDue:
                // Alongside the hand - not with the suspended ladder (spec 3b).
                // The clip comes with the hand, unless one played less than the
                // repeat gap ago (a glance back and away again) - then the
                // repeat schedule below decides, so flicker cannot speed it up.
                _nextNotLookingAt = Mathf.Max(Time.time, _notLookingClipEndsAt + notLookingRepeatSeconds);
                if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Gate] not looking - pointing hand shown", this);
                if (log) EngineLog.Event("not_looking", "hand_shown", $"away {_lookAway.AwaySeconds:F1}s", _lookAway.SuspendedSeconds);
                break;

            case LookAwayModel.Change.CameBack:
                if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Gate] looking back - hand cleared, resuming after " +
                                                       $"{notLookingRecoverSeconds:F0}s of sustained looking", this);
                if (log) EngineLog.Event("not_looking", "looking_back", $"head {head:F0} deg", _lookAway.SuspendedSeconds);
                break;

            case LookAwayModel.Change.Resumed:
                _nextNotLookingAt = float.PositiveInfinity;
                if (log) EngineLog.Event("not_looking", "resumed",
                                         $"{notLookingRecoverSeconds:F0}s sustained looking", _lookAway.SuspendedSeconds);
                _latch.Reset();
                SetState(EngineState.Progressing, "resumed after not looking - stall clock from zero");
                LookingResumed?.Invoke();
                return false;
        }

        // Repeat the clip while the hand is shown: every notLookingRepeatSeconds
        // after the previous one ends. Dropped when the channel is busy, and
        // tried again after the gap.
        if (log && _lookAway.HandShown && Time.time >= _nextNotLookingAt)
        {
            if (CueAudio.PlayNotLookingPrompt(notLookingPrompts, out AudioClip clip) && clip != null)
                _notLookingClipEndsAt = Time.time + clip.length;
            _nextNotLookingAt = Mathf.Max(Time.time, _notLookingClipEndsAt) + notLookingRepeatSeconds;
        }

        return _lookAway.Suspended;
    }

    float _nextNotLookingAt = float.PositiveInfinity;
    float _notLookingClipEndsAt = float.NegativeInfinity;

    void SetState(EngineState next, string reason)
    {
        if (next == State) return;

        EngineState previous = State;
        float secondsInPrevious = Time.time - _stateEnteredAt;
        State = next;
        _stateEnteredAt = Time.time;

        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Gate] {previous} -> {next} ({reason})", this);

        // Only from the machine the engine acts on - the researcher's host
        // would otherwise log its own idle hands as stalls.
        if (ParticipantMachine.IsThisOne(ParticipantMachine.Mode.Auto))
            EngineLog.Event("engine_state", next.ToString(), $"from {previous}: {reason}", secondsInPrevious);
        StateChanged?.Invoke(previous, next);
    }

    void Mirror(bool trialActive, bool windowFull, bool noProgress)
    {
        debugState = State;
        debugTrialActive = trialActive;
        debugArmed = Armed;
        debugArmingRemainingSeconds = float.IsPositiveInfinity(_armAt) || Armed
            ? 0f : Mathf.Max(0f, _armAt - Time.time);
        debugNetProgressCm = reach != null ? reach.NetProgressCm : float.NaN;
        debugPathLengthCm = reach != null ? reach.PathLengthCm : 0f;
        debugWindowFilledSeconds = reach != null ? reach.ProgressWindowFilledSeconds : 0f;
        debugWindowFull = windowFull;
        debugNoProgress = noProgress;
        debugStallClockSeconds = _latch.TrueSeconds;
        debugSecondsInState = SecondsInState;
    }
}
