using System.Collections;
using UnityEngine;

/// <summary>
/// The intervention ladder (engine spec section 3). Diagnoses a stall, then
/// escalates support through cumulative rungs until the participant makes
/// progress or the ladder runs out.
///
///   rung 1   A                          SetConditions(true,  false, false)
///   rung 2   A + B1                     SetConditions(true,  true,  false)
///   rung 3   A + B2 (B1 gives way)      SetConditions(true,  false, true)
///   rung 4   "communication partner"    SetConditions(false, false, false)
///            only - a reset, not an      + partner display on
///            addition
///
/// rungSeconds per rung (10s). Starts when ProgressGate is Stalled and a
/// latched concern exists; the concern is FROZEN while the ladder runs.
/// The conditions stay on until the action is performed: the ladder stops and
/// switches everything off only when a requirement is satisfied (the goal set
/// shrinks) or the trial ends. Progress toward the action - the gate leaving
/// Stalled - only PAUSES it on its current rung; stalling again resumes the
/// climb. After a stop, the next stall starts again at rung 1.
/// NotLooking (ProgressGate) pre-empts all of it: the ladder is held on its
/// rung, neither starting nor climbing, and restarts from rung 1 once the
/// engine resumes after sustained looking. NotLooking is not a concern and
/// never reaches the classifier. Audio is out of
/// scope.
///
/// Also hosts the classifier: StallClassifier every frame, through a
/// ConcernLatch. SensingDebugReadout shows what this holds and computes
/// nothing itself.
///
/// Conditions belong to CQSessionState and are written server-side; the ladder
/// only asks. It acts only on the participant's machine (ParticipantMachine) -
/// the researcher's host would otherwise read its own idle hands as a stall.
/// </summary>
[DefaultExecutionOrder(30)]   // after ReachAnalyzer (10) and ProgressGate (20)
public class InterventionLadder : MonoBehaviour
{
    [Header("references - blank = found in the scene")]
    [SerializeField] ParticipantStateTracker tracker;
    [SerializeField] HoverTracker hover;
    [SerializeField] ReachAnalyzer reach;
    [SerializeField] ProgressGate gate;

    [Header("classifier - pilot values, not settled")]
    [SerializeField] StallClassifier.Thresholds thresholds = StallClassifier.Thresholds.Default;

    [Tooltip("A different concern must be returned continuously this long " +
             "before it replaces the current one.")]
    [SerializeField] float concernHoldSeconds = 0.5f;

    [Header("ladder")]
    [Tooltip("Seconds on each rung before the next.")]
    [SerializeField] float rungSeconds = 10f;

    [Header("prompt audio - spec 3b")]
    [Tooltip("Seconds of silence after a goal prompt ends before the next one - while the " +
             "participant is moving or not initiating (anything but Hover).")]
    [SerializeField] float promptRepeatSeconds = 5f;

    [Tooltip("While the participant hovers: seconds of silence after a Hover prompt " +
             "ends before the next one.")]
    [SerializeField] float hoverRepeatSeconds = 2f;

    [Header("random grab break - spec 3b")]
    [Tooltip("Played on every machine when a RandomGrab break starts, telling the " +
             "participant to take a break.")]
    [SerializeField] AudioClip breakClip;

    [Tooltip("Seconds with every cube hidden before the target cube alone returns.")]
    [SerializeField] float breakSeconds = 10f;

    [Tooltip("Which machine runs the ladder. Auto: the participant's - a " +
             "connected client, or the host when nobody else is connected.")]
    [SerializeField] ParticipantMachine.Mode runOn = ParticipantMachine.Mode.Auto;

    [Header("debug")]
    [Tooltip("Log concern changes [CubeQuest/Concern] and rungs [CubeQuest/Ladder].")]
    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] bool debugActingHere;
    [SerializeField] string debugRawConcern = "-";
    [SerializeField] string debugLatchedConcern = "-";
    [SerializeField] string debugFrozenConcern = "-";
    [SerializeField] int debugRung;
    [SerializeField] float debugLadderSeconds;
    [SerializeField] float debugNextRungInSeconds;

    // ── reads ─────────────────────────────────────────────────────────────

    /// <summary>This frame's classification, unlatched. For display only.</summary>
    public Concern RawConcern { get; private set; }

    /// <summary>The latched classification.</summary>
    public Concern LatchedConcern => _latch.Current;

    /// <summary>The concern waiting out its hold; equals LatchedConcern when none.</summary>
    public Concern PendingConcern => _latch.Pending;
    public float PendingRemainingSeconds => Mathf.Max(0f, concernHoldSeconds - _latch.PendingSeconds);

    /// <summary>
    /// What downstream should read: the frozen concern while the ladder runs,
    /// else the latched one.
    /// </summary>
    public Concern Concern => _ladder.Running ? _ladder.FrozenConcern : _latch.Current;

    /// <summary>0 when not running, else 1..4.</summary>
    public int Rung => _ladder.Rung;
    public bool Running => _ladder.Running;
    public bool Paused => _ladder.Paused;

    /// <summary>Running, and held on its rung because the participant is not looking.</summary>
    public bool HeldNotLooking { get; private set; }
    bool _wasNotLooking;
    public float LadderSeconds => _ladder.ElapsedSeconds;
    public float RungSeconds => rungSeconds;
    public AudioClip BreakClip => breakClip;

    /// <summary>A RandomGrab break is running (cubes hidden, engine suspended).</summary>
    public bool OnBreak => _breakRoutine != null;
    public float BreakSecondsLeft => _breakRoutine != null ? Mathf.Max(0f, _breakEndsAt - Time.time) : 0f;

    /// <summary>True on the participant's machine, where the ladder acts.</summary>
    public bool ActingHere { get; private set; }

    public StallClassifier.Thresholds Thresholds => thresholds;

    // ── internals ─────────────────────────────────────────────────────────

    readonly ConcernLatch _latch = new ConcernLatch();
    LadderModel _ladder;
    bool _wroteConditions;   // only clear what the ladder itself set

    void Awake()
    {
        _ladder = new LadderModel(rungSeconds);
        SanitizeThresholds();
        ResolveReferences();
    }

    void OnValidate()
    {
        SanitizeThresholds();
        rungSeconds = Mathf.Max(1f, rungSeconds);
        if (_ladder != null) _ladder.RungSeconds = rungSeconds;
    }



    void OnDisable()
    {
        // Nor the cubes hidden and the engine suspended.
        EndBreakNow("ladder disabled");

        // A disabled ladder must not leave support switched on.
        if (_ladder != null && _ladder.Running)
        {
            _ladder.Stop();
            ApplyRung(0, "ladder disabled");
        }
    }

    // A scene saved before a threshold existed loads it as 0; fix that and
    // the rest/still inversion, loudly, rather than classify with it.
    void SanitizeThresholds()
    {
        thresholds = thresholds.Sanitized(out string correction);
        if (correction != null)
            Debug.LogWarning($"[CubeQuest/Concern] Classifier thresholds corrected: {correction}", this);
    }

    void ResolveReferences()
    {
        if (tracker == null) tracker = FindFirstObjectByType<ParticipantStateTracker>();
        if (hover == null) hover = FindFirstObjectByType<HoverTracker>();
        if (reach == null) reach = FindFirstObjectByType<ReachAnalyzer>();
        if (gate == null) gate = FindFirstObjectByType<ProgressGate>();
    }

    // ── frame ─────────────────────────────────────────────────────────────

    void Update()
    {
        if (tracker == null || gate == null) ResolveReferences();
        if (tracker == null) return;

        // Classified and latched every frame so the hold time is real.
        RawConcern = Classify();
        _latch.HoldSeconds = concernHoldSeconds;
        Concern before = _latch.Current;
        if (_latch.Tick(RawConcern, Time.deltaTime))
        {
            string engine = gate != null ? gate.State.ToString() : "-";
            if (verboseLogging)
                CubeQuestDebug.Log($"[CubeQuest/Concern] {before} -> {_latch.Current} (engine {engine})", this);

            // To the CSV while a trial is armed, from the participant's machine
            // only. The engine state says whether it was a finding (Stalled)
            // or a "would be" (Progressing). While the ladder runs the concern
            // it acts on is frozen - see ladder_rung.
            if (ParticipantMachine.IsThisOne(runOn) && gate != null && gate.State != EngineState.Idle)
                EngineLog.Event("concern", _latch.Current.ToString(),
                                $"from {before}, engine {engine}" + (_ladder.Running ? ", ladder frozen" : "") +
                                (_latch.Current == Concern.Hover ? ", " + HoverDetail() : ""));
        }

        bool acting = ParticipantMachine.IsThisOne(runOn);
        if (acting != ActingHere)
        {
            ActingHere = acting;
            if (verboseLogging)
                CubeQuestDebug.Log($"[CubeQuest/Ladder] {(acting ? "acting on this machine" : "not acting here - another machine is the participant's")}", this);

            if (!acting) EndBreakNow("no longer the participant's machine");

            // Handing over mid-ladder: leave nothing switched on behind us.
            if (!acting && _ladder.Running)
            {
                _ladder.Stop();
                ApplyRung(0, "no longer the participant's machine");
            }
        }

        if (ActingHere)
        {
            // Before anything this frame can start the new state's audio.
            SilenceOnStateChange();

            // The conditions stay on until the action is performed: only a
            // satisfied requirement (the goal set shrinking) or the trial
            // ending stops the ladder. Progress toward the action just pauses it.
            string stop = ActionPerformedOrTrialOver();
            if (stop != null && _ladder.Running)
            {
                int previousRung = _ladder.Rung;
                Concern previousConcern = _ladder.FrozenConcern;
                _ladder.Stop();
                ApplyRung(0, stop, previousRung, previousConcern);
            }

            // Progress interrupts speech (spec 3b): any requirement satisfied -
            // the outstanding set shrinking - cuts the prompt being spoken, on
            // every machine. Feedback for that action is never cut.
            int outstanding = TrialRunner.Instance != null ? TrialRunner.Instance.OutstandingGoals.Count : 0;
            // Also the prompted action itself: the prompt is about the cube and the
            // cube is now in hand (guidance left the Cube stage) - a re-grab strikes
            // nothing off, but it is still the action asked for. The level
            // instruction (the intro) is cut by either too.
            GuideStage guide = TrialRunner.Instance != null ? TrialRunner.Instance.GuidanceStage : GuideStage.Cube;
            bool grabbedTheCube = _lastGuide == GuideStage.Cube && guide != GuideStage.Cube && guide != GuideStage.None;
            if (outstanding < _lastOutstanding || grabbedTheCube) CueAudio.CutSpeech();
            _lastOutstanding = outstanding;
            _lastGuide = guide;

            // RandomGrab pre-empts the ladder like NotLooking (spec 3b): it is a
            // break and a reset, never a rung. A, B1 and B2 do not run for it.
            // It starts as soon as the concern latches - moving the cube about
            // reads as progress, so waiting for a stall meant it never came.
            if (_breakRoutine == null && _latch.Current == Concern.RandomGrab &&
                gate != null && gate.Armed && !gate.NotLooking && !gate.OnBreak)
                StartRandomGrabBreak();

            if (_breakRoutine != null)
            {
                Mirror();
                return;   // suspended: nothing below runs until the cube is back
            }

            // NotLooking gates the whole engine (spec section 3). While it lasts
            // the ladder is HELD - not ticked, so it neither starts nor climbs -
            // and the rung it was on stays as it is. When the engine resumes
            // after sustained looking, the ladder restarts: stopped here, so the
            // next stall begins again at rung 1.
            bool notLooking = gate != null && gate.NotLooking;
            if (_wasNotLooking && !notLooking && gate != null && gate.State != EngineState.Idle && _ladder.Running)
            {
                int previousRung = _ladder.Rung;
                Concern previousConcern = _ladder.FrozenConcern;
                _ladder.Stop();
                ApplyRung(0, "restart after not looking", previousRung, previousConcern);
            }
            _wasNotLooking = notLooking;

            TickPrompts();
            HeldNotLooking = notLooking && _ladder.Running;

            if (!notLooking)
            {
                bool stalled = gate != null && gate.State == EngineState.Stalled;
                bool wasRunning = _ladder.Running;
                // RandomGrab never starts the ladder - it has its own response above.
                Concern forLadder = _latch.Current == Concern.RandomGrab ? Concern.None : _latch.Current;
                // A stall starts the ladder; once running it keeps climbing whether
                // or not the participant moves. Only the action being performed
                // (or the trial ending) stops it - ActionPerformedOrTrialOver.
                // Running: it follows the concern - hovering that begins mid-ladder
                // makes it a Hover ladder, same rung, same clock.
                Concern wasConcern = _ladder.FrozenConcern;
                if (_ladder.Retarget(forLadder))
                {
                    EngineLog.Event("ladder_concern", forLadder.ToString(),
                                    $"from {wasConcern}, rung {_ladder.Rung} kept" +
                                    (forLadder == Concern.Hover ? ", " + HoverDetail() : ""), 0f);
                    if (verboseLogging)
                        CubeQuestDebug.Log($"[CubeQuest/Ladder] concern {wasConcern} -> {forLadder}, rung {_ladder.Rung} kept", this);
                }

                if (_ladder.Tick(stalled || _ladder.Running, forLadder, Time.deltaTime))
                {
                    ApplyRung(_ladder.Rung, "");
                    QueueRungPrompt(_ladder.Rung);   // that rung's clip plays first
                }
            }
        }

        Mirror();
    }

    Concern Classify()
    {
        // Speed and dwell from ReachAnalyzer, so the classifier sees the same
        // hand the gate does. Hover radius is HoverTracker's per-kind value.
        float speed = reach != null ? reach.SpeedCmPerSec : tracker.HandSpeedCmPerSec;   // logged only
        float dwell = reach != null ? reach.DwellRadiusCm : float.NaN;
        float target = hover != null ? hover.HoverCandidateCm : float.PositiveInfinity;
        float targetRadius = hover != null ? hover.HoverCandidateRadiusCm : float.NaN;
        float shelves = tracker.HandDistanceToShelvesCm;

        // No rest pose is measured, so AtRest cannot fire.
        float restPoseCm = float.NaN;

        // STAND-IN: every release, not just aimless ones.
        int releases = tracker.GrabReleasesInWindow;

        return StallClassifier.Classify(speed, dwell, target, targetRadius,
                                        shelves, restPoseCm, releases, thresholds);
    }

    int _seenGoalsVersion = -1;

    // Non-null (the reason) on the frame the participant performs the action
    // they were stuck on - a requirement is satisfied, so the goal set changes
    // - or the trial is over. Null otherwise.
    string ActionPerformedOrTrialOver()
    {
        TrialRunner runner = TrialRunner.Instance;
        if (runner == null) return gate == null || gate.State == EngineState.Idle ? "no trial" : null;

        int version = runner.GoalsVersion;
        bool changed = _seenGoalsVersion != -1 && version != _seenGoalsVersion;
        _seenGoalsVersion = version;

        if (runner.OutstandingGoals.Count == 0) return "trial ended";
        if (gate != null && gate.State == EngineState.Idle) return "trial ended";
        if (changed) return "action performed";
        return null;
    }

    // ── rungs ─────────────────────────────────────────────────────────────

    void ApplyRung(int rung, string stopReason, int previousRung = 0, Concern stoppedConcern = Concern.None)
    {
        CQSessionState state = CQSessionState.Instance;
        float sinceStall = gate != null && gate.State == EngineState.Stalled ? gate.SecondsInState : 0f;

        if (rung == 0)
        {
            if (verboseLogging)
                CubeQuestDebug.Log($"[CubeQuest/Ladder] stopped at rung {previousRung} ({stopReason}), " +
                          $"concern {stoppedConcern}", this);
            EngineLog.Event("ladder_stop", stoppedConcern.ToString(),
                                             $"rung {previousRung}, {stopReason}");

            if (_wroteConditions && state != null)
            {
                state.SetConditions(false, false, false);
                state.SetPartnerShown(false);
            }
            _wroteConditions = false;
            return;
        }

        Concern concern = _ladder.FrozenConcern;
        if (verboseLogging)
            CubeQuestDebug.Log($"[CubeQuest/Ladder] rung {rung} ({RungLabel(rung)}) for {concern} - " +
                      $"{sinceStall:F1}s since the stall began", this);
        EngineLog.Event("ladder_rung", concern.ToString(), $"rung {rung}", sinceStall);

        if (state == null)
        {
            Debug.LogWarning("[CubeQuest/Ladder] No CQSessionState - rung not applied.", this);
            return;
        }

        switch (rung)
        {
            case 1: state.SetConditions(true, false, false); state.SetPartnerShown(false); break;
            case 2: state.SetConditions(true, true, false); state.SetPartnerShown(false); break;
            case 3: state.SetConditions(true, false, true); state.SetPartnerShown(false); break;
            default:
                // The partner rung is a reset: nothing else left running.
                state.SetConditions(false, false, false);
                state.SetPartnerShown(true);
                break;
        }
        _wroteConditions = true;
    }

    // ── RandomGrab break (spec 3b) ────────────────────────────────────────
    //   1. every cube hidden (CubeLetterFilter, on every machine) - shelves,
    //      disks, pads and slot stay
    //   2. the break clip, on every machine
    //   3. after breakSeconds the target cube alone returns; the other seven
    //      stay hidden until the next level's StartLevel
    // then the engine re-arms with the stall clock zeroed, the release window
    // and concern cleared: anything after is a fresh concern, and an ordinary
    // stall runs the ordinary ladder.

    int _lastOutstanding;
    GuideStage _lastGuide = GuideStage.Cube;

    EngineState _heardState = EngineState.Idle;
    Concern _heardConcern = Concern.None;
    int _heardRung;

    // ── what cuts speech ──────────────────────────────────────────────────
    // ONLY these (every trial: S1-S3 and tut1-tut3 practice):
    //   - looking away   (engine -> NotLooking)   } a protected clip cut here
    //   - a random grab break (engine -> Break)   } is said again on return
    //   - the required action: a requirement met (CutSpeech, in Tick)
    // Everything else - Hover, NoIntentionalInitiation, AtRest, Progressing
    // <-> Stalled, a rung change, coming back - WAITS: the new state's clip
    // plays as soon as the current one has finished (TickPrompts never talks
    // over the channel).

    void SilenceOnStateChange()
    {
        EngineState state = gate != null ? gate.State : EngineState.Idle;
        Concern concern = _latch.Current;
        int rung = _ladder.Running ? _ladder.Rung : 0;

        bool Suspended(EngineState s) => s == EngineState.NotLooking || s == EngineState.Break;

        // Trial over: a clip cut by NotLooking / a break is not said in the next one.
        if (state == EngineState.Idle && _heardState != EngineState.Idle && CueAudio.ProtectedPending)
            CueAudio.CutForAction("forget");

        bool live = state != EngineState.Idle && _heardState != EngineState.Idle;
        string why = live && state != _heardState && Suspended(state) && !Suspended(_heardState)
            ? $"engine {_heardState} -> {state}" : null;

        // A new concern speaks next - after the current clip, not over it.
        bool newConcern = live && state == _heardState && concern != _heardConcern &&
                          concern != Concern.RandomGrab;   // the break has its own clip
        if (newConcern && _prompting) _dueOverride = Time.time;

        _heardState = state;
        _heardConcern = concern;
        _heardRung = rung;
        if (why == null) return;

        CueAudio.SilenceForStateChange(includeFeedback: true, suspend: true);
        // The cut clip no longer holds back the next prompt.
        _lastPromptEnd = Mathf.Min(_lastPromptEnd, Time.time);
        if (_dueOverride.HasValue) _dueOverride = Mathf.Min(_dueOverride.Value, Time.time);

        EngineLog.Event("speech_silenced", why, "", 0f);
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Audio] silenced - {why}", this);
    }

    Coroutine _breakRoutine;
    float _breakEndsAt;

    void StartRandomGrabBreak()
    {
        int releases = tracker != null ? tracker.GrabReleasesInWindow : 0;
        if (!gate.BeginBreak($"random grab ({releases} releases)")) return;

        if (_ladder.Running)
        {
            int previousRung = _ladder.Rung;
            Concern previousConcern = _ladder.FrozenConcern;
            _ladder.Stop();
            ApplyRung(0, "random grab break pre-empts the ladder", previousRung, previousConcern);
        }

        _breakEndsAt = Time.time + breakSeconds;
        _breakRoutine = StartCoroutine(RandomGrabBreak(releases));
    }

    IEnumerator RandomGrabBreak(int releases)
    {
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Break] random grab ({releases} releases) - " +
                                               $"cubes hidden for {breakSeconds:F0}s", this);
        EngineLog.Event("random_grab_break", "start", $"{releases} releases", breakSeconds);

        SetCubesOnBreak(true);
        if (breakClip != null) CueAudio.PlayBreakClip();
        else Debug.LogWarning("[CubeQuest/Break] No break clip assigned on InterventionLadder.", this);

        while (Time.time < _breakEndsAt)
        {
            // A new trial (a dashboard level jump) ends the break by itself:
            // the gate re-arms and StartLevel brings every cube back.
            if (gate == null || !gate.OnBreak)
            {
                EngineLog.Event("random_grab_break", "cancelled", "trial changed", 0f);
                _breakRoutine = null;
                yield break;
            }
            yield return null;
        }

        _breakRoutine = null;
        FinishBreak("break over - target cube back, stall clock zeroed");
        EngineLog.Event("random_grab_break", "end", "target cube back", breakSeconds);
    }

    void FinishBreak(string reason)
    {
        SetCubesOnBreak(false);
        if (tracker != null) tracker.ResetGrabWindow();   // or the old releases re-latch it at once
        _latch.Reset();
        if (gate != null) gate.EndBreak(reason);
    }

    // Leaving mid-break (handover, disable): bring the cube back and re-arm.
    void EndBreakNow(string reason)
    {
        if (_breakRoutine == null) return;
        StopCoroutine(_breakRoutine);
        _breakRoutine = null;
        FinishBreak(reason);
        EngineLog.Event("random_grab_break", "end", reason, 0f);
    }

    static void SetCubesOnBreak(bool onBreak)
    {
        CQSessionState state = CQSessionState.Instance;
        if (state != null) { state.SetCubeBreak(onBreak); return; }

        CubeLetterFilter filter = FindFirstObjectByType<CubeLetterFilter>();
        if (filter == null) return;
        if (onBreak) filter.HideAllCubes(); else filter.ShowTargetOnly();
    }

    // Prompt audio (spec 3b): audio is the floor of support, in every
    // condition, and it does not wait for inactivity - it plays while the
    // participant is moving too. Throughout an armed trial a prompt plays,
    // then another a fixed gap after each one ENDS:
    //
    //   Hover                     the Hover bank, every hoverRepeatSeconds (2)
    //   anything else (moving,
    //   NoIntentionalInitiation)  the goal prompts, every promptRepeatSeconds (5)
    //   NotLooking                suspended - ProgressGate plays its own clips
    //   RandomGrab                suspended - the break has its own clip
    //
    // The gap follows the concern as it changes. A new thing to do (the goal
    // changed - e.g. the cube was let go) is said as soon as the short gap
    // allows. A prompt never starts over other audio: it waits for the channel.
    //
    // Pool, by stage: the goal object's 2 specific clips; + its kind's
    // Generalization A pair from rung 1; + its B1 clip at rung 2, or its B2
    // clip at rung 3 - B1 and B2 are never in the same pool. "On" is the rung
    // this ladder has applied, or the dashboard's synced conditions.
    //
    // When rungs 1, 2 or 3 start, that rung's own generalization clip plays
    // once first, and the cycle then draws from the whole pool. Never the same
    // clip twice in a row (CueAudio).

    bool _prompting;
    float _lastPromptEnd = float.NegativeInfinity;
    float? _dueOverride;   // set when something must be said sooner than the gap
    Transform _promptGoal;
    PromptPool.Tier? _rungTierDue;

    float PromptGapNow => HoveringRightThing() != null ? hoverRepeatSeconds : promptRepeatSeconds;

    /// <summary>
    /// The HoverTarget being hovered, when the concern is Hover AND it is the
    /// right thing: the target cube while it is not in hand, otherwise one of
    /// the outstanding goals (either disk/pad, or the slot once it is next).
    /// Null otherwise - a hover over the wrong object is still logged as Hover,
    /// but gets the ordinary goal prompts, not the hover bank.
    /// </summary>
    HoverTarget HoveringRightThing()
    {
        if (_latch.Current != Concern.Hover || hover == null) return null;
        HoverTarget hovered = hover.HoverCandidate;
        TrialRunner runner = TrialRunner.Instance;
        if (hovered == null || runner == null) return null;
        if (!(hover.HoverCandidateCm <= hover.HoverCandidateRadiusCm)) return null;   // not inside it

        if (runner.GuidanceStage == GuideStage.Cube)
            return HoverTarget.On(runner.PromptGoal) == hovered ? hovered : null;

        var goals = runner.OutstandingGoals;
        for (int i = 0; i < goals.Count; i++)
            if (HoverTarget.On(goals[i]) == hovered) return hovered;
        return null;
    }

    /// <summary>Seconds until the next prompt, or -1 when no prompt cycle is running.</summary>
    public float NextPromptInSeconds =>
        _prompting ? Mathf.Max(0f, (_dueOverride ?? _lastPromptEnd + PromptGapNow) - Time.time) : -1f;

    static PromptPool.Tier? TierForRung(int rung) =>
        rung == 1 ? PromptPool.Tier.GeneralizationA :
        rung == 2 ? PromptPool.Tier.GeneralizationB1 :
        rung == 3 ? PromptPool.Tier.GeneralizationB2 : (PromptPool.Tier?)null;

    /// <summary>A rung has just started: its generalization clip plays next, first.</summary>
    void QueueRungPrompt(int rung)
    {
        PromptPool.Tier? tier = TierForRung(rung);
        if (!tier.HasValue) return;
        _rungTierDue = tier;
        // Straight after whatever is playing - not over it, and without the gap.
        _dueOverride = Mathf.Max(Time.time, _lastPromptEnd);
    }

    void TickPrompts()
    {
        TrialRunner runner = TrialRunner.Instance;
        Transform goal = runner != null ? runner.PromptGoal : null;

        bool active = gate != null && gate.Armed && !gate.NotLooking && !gate.OnBreak &&
                      (gate.State == EngineState.Progressing || gate.State == EngineState.Stalled) &&
                      goal != null && _latch.Current != Concern.RandomGrab &&
                      !(CQSessionState.Instance != null && CQSessionState.Instance.IsPartnerShown);   // partner: silent

        if (!active)
        {
            if (_prompting && verboseLogging)
                CubeQuestDebug.Log("[CubeQuest/Audio] prompt cycle paused", this);
            _prompting = false;
            _rungTierDue = null;
            _dueOverride = null;
            return;
        }

        // Back from NotLooking / a break: the protected clip they missed is said
        // again first - once the channel is free, never over anything.
        if (CueAudio.ProtectedPending)
        {
            if (!CueAudio.Busy) CueAudio.ResumeProtected();
            return;
        }

        if (!_prompting)
        {
            // Trial armed, or back from NotLooking / a break: speak as soon as
            // the channel is free.
            _prompting = true;
            _promptGoal = goal;
            if (!_dueOverride.HasValue) _dueOverride = Time.time;
        }
        else if (goal != _promptGoal)
        {
            // A new thing to do: say so soon - but never faster than the short gap.
            _promptGoal = goal;
            // (colour <-> shape when the hover moves): as soon as the current clip ends.
            float soon = Time.time;
            _dueOverride = _dueOverride.HasValue ? Mathf.Min(_dueOverride.Value, soon) : soon;
        }

        float due = _dueOverride ?? _lastPromptEnd + PromptGapNow;
        if (Time.time < due || CueAudio.Busy) return;   // wait for the channel, never talk over it

        PromptPool.Tier? only = _rungTierDue;
        _rungTierDue = null;
        _dueOverride = null;
        float length = PlayPrompt(goal, only, startsCycle: false);
        // Nothing played (empty pool): wait a gap before trying again.
        _lastPromptEnd = Time.time + Mathf.Max(0f, length);
    }

    /// <summary>
    /// Plays one prompt for the goal - from one tier only when a rung has just
    /// started - and returns the clip length, or -1.
    /// </summary>
    float PlayPrompt(Transform goal, PromptPool.Tier? onlyTier, bool startsCycle)
    {
        HoverTarget target = HoverTarget.On(goal);
        if (target == null)
        {
            Debug.LogWarning($"[CubeQuest/Audio] Prompt due, but goal '{(goal != null ? goal.name : "none")}' " +
                             "has no HoverTarget, so no prompt pool.", this);
            return -1f;
        }

        int rung = _ladder.Running ? _ladder.Rung : 0;
        CQSessionState state = CQSessionState.Instance;
        bool conditionA = (rung >= 1 && rung <= 3) || (state != null && state.IsA);
        bool conditionB2 = rung == 3 || (rung == 0 && state != null && state.IsB2);
        bool conditionB1 = !conditionB2 && (rung == 2 || (rung == 0 && state != null && state.IsB1));

        // The concern the participant is showing NOW - not the one the ladder
        // froze when it started. A hover is a hover even on a ladder that
        // began as NoIntentionalInitiation.
        Concern concern = _latch.Current;
        AudioClip clip;

        // Hover has its own bank (HoverPrompts), but only over the RIGHT thing;
        // hovering anything else is still logged as Hover but gets the ordinary
        // goal prompts below. Rung-start clips are the ladder's and come first.
        HoverTarget hovered = onlyTier.HasValue ? null : HoveringRightThing();
        if (hovered != null)
        {
            if (CueAudio.PlayHoverPrompt(hovered, startsCycle, out clip))
            {
                LogPrompt(hovered, rung, concern, $"hover bank ({hovered.Kind})", clip);
                return clip != null ? clip.length : 0f;
            }
            if (CueAudio.Busy) return -1f;   // dropped, not queued
            Debug.LogWarning($"[CubeQuest/Audio] Hover, but HoverPrompts has no {hovered.Kind} clips - " +
                             "falling back to the goal prompts.", this);
        }

        if (!CueAudio.PlayTargetPrompt(target, conditionA, conditionB1, conditionB2, onlyTier, startsCycle, out clip))
        {
            // Dropped (channel busy, or cooling down) or a rung's tier with no
            // clip assigned. Only the last is worth a second try, from the pool;
            // a dropped clip stays dropped.
            if (!onlyTier.HasValue || CueAudio.Busy ||
                !CueAudio.PlayTargetPrompt(target, conditionA, conditionB1, conditionB2, null, startsCycle, out clip))
                return -1f;
            onlyTier = null;
        }

        string pool = onlyTier.HasValue
            ? $"rung start, {onlyTier.Value} only"
            : "specific" + (conditionA ? " + gen A" : "") + (conditionB1 ? " + gen B1" : "") + (conditionB2 ? " + gen B2" : "");
        LogPrompt(target, rung, concern, pool, clip);
        return clip != null ? clip.length : 0f;
    }

    void LogPrompt(HoverTarget target, int rung, Concern concern, string pool, AudioClip clip)
    {
        if (verboseLogging)
            CubeQuestDebug.Log($"[CubeQuest/Audio] prompt at rung {rung} ({concern}, inactive " +
                               $"{gate.StallClockSeconds:F1}s) for '{target.TargetId}' from {pool}: " +
                               $"{(clip != null ? clip.name : "-")}", this);
        EngineLog.Event("prompt_audio", target.TargetId,
                        $"{concern}, rung {rung}, {pool}, {(clip != null ? clip.name : "-")}" +
                        (concern == Concern.Hover ? ", " + HoverDetail() : ""), gate.StallClockSeconds);
    }

    /// <summary>
    /// What the Hover concern is about, for the CSV: the target the classifier
    /// used (HoverTracker's candidate - nearest eligible, no dwell), its
    /// distance against its kind's radius, and the committed hover_enter target
    /// when that differs. Cubes count only while not holding one; the slot,
    /// disks and pads only while holding.
    /// </summary>
    string HoverDetail()
    {
        if (hover == null) return "over ? (no HoverTracker)";
        HoverTarget c = hover.HoverCandidate;
        if (c == null) return "over nothing";
        string s = $"over {c.TargetId} ({c.Kind}, {hover.HoverCandidateCm:F1} cm, radius {hover.HoverCandidateRadiusCm:F1} cm)";
        if (hover.Current != c)
            s += $", committed hover {(hover.Current != null ? hover.Current.TargetId : "none")}";
        return s;
    }

    public static string RungLabel(int rung)
    {
        switch (rung)
        {
            case 1: return "A";
            case 2: return "A + B1";
            case 3: return "A + B2";
            case 4: return "communication partner";
            default: return "off";
        }
    }

    void Mirror()
    {
        debugActingHere = ActingHere;
        debugRawConcern = RawConcern.ToString();
        debugLatchedConcern = _latch.Current.ToString();
        debugFrozenConcern = _ladder.Running ? _ladder.FrozenConcern.ToString() : "-";
        debugRung = _ladder.Rung;
        debugLadderSeconds = _ladder.ElapsedSeconds;
        debugNextRungInSeconds = _ladder.Running && _ladder.Rung < LadderModel.MaxRung
            ? rungSeconds * _ladder.Rung - _ladder.ElapsedSeconds
            : 0f;
    }
}
