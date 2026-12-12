using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// What TrialManager becomes. Owns the trial lifecycle and stage tracking.
///
/// Reads the current LevelSpec from SessionState and judges through TaskRules,
/// instead of indexing three parallel string arrays on GameManager. Delegates
/// everything visible or audible to the presenters.
///
/// Plays no audio, moves no cube, shows no guide, and never writes to
/// SessionState. It reads the conditions; it does not set them.
/// </summary>
public class TrialRunner : MonoBehaviour
{
    public static TrialRunner Instance { get; private set; }

    [Header("State")]
    [SerializeField] private CQSessionState state;

    [Header("Scene")]
    [Tooltip("The task slot the cube has to end up on.")]
    [SerializeField] private Transform slot;

    [SerializeField] private SnapToPoint[] allBlocks;

    [Header("Presenters")]
    [SerializeField] private TaskAudioController taskAudio;
    [SerializeField] private ConditionAController conditionA;
    [SerializeField] private ConditionBController conditionB;
    [SerializeField] private CubeLetterFilter cubeVisibility;

    [Header("Timing")]
    [Tooltip("How long the participant must sit in one stage before a prompt " +
             "appears. Was SoundStateMachine.threshold, which is a timing value " +
             "and had nothing to do with audio.")]
    [SerializeField] private float guideThresholdSeconds = 6f;

    [Tooltip("How close the cube must be to the slot to count as placed.")]
    [SerializeField] private float onSlotDistance = 0.05f;

    [Tooltip("Once on the slot, the cube must move this far away (m) before it " +
             "counts as off it again. Larger than onSlotDistance - the gap stops a " +
             "held cube on the boundary flipping the stage Slot/None with tremor.")]
    [SerializeField] private float offSlotDistance = 0.07f;

    // Was releaseDebounceSeconds (0.25). Renamed, deliberately without
    // [FormerlySerializedAs], so the scene's saved 0.25 cannot override the
    // spec's 0.5.
    [Tooltip("A grab is taken immediately, but the cube only counts as released " +
             "after this long continuously ungrabbed. Absorbs grab-tracking " +
             "dropouts. A second line of defence: dropouts can no longer change " +
             "the goal set at all, only the guide stage.")]
    [SerializeField] private float grabReleaseDebounceSeconds = 0.5f;

    [Tooltip("Log every requirement satisfied and every goal-set change, tagged " +
             "[CubeQuest/Trial].")]
    [SerializeField] private bool verboseGoalLogging = true;

    // ── reads ─────────────────────────────────────────────────────────────

    public bool TrialActive => _trialActive;

    /// <summary>
    /// Label of the nearest outstanding goal (see CurrentGoal). Changes freely
    /// as the cube moves between a disk and a pad in S3. Resets nothing -
    /// only GoalsChanged does.
    /// </summary>
    public GuideStage Stage => _stage;

    /// <summary>
    /// The guidance stage: what Conditions A and B and the task audio prompt
    /// for. Unlike Stage it follows the grab state - set the cube down and
    /// guidance points back at the cube. Also resets nothing downstream.
    /// </summary>
    public GuideStage GuidanceStage => _guideStage;

    /// <summary>Seconds in the current GuidanceStage. Drives the guidance threshold.</summary>
    public float TimeInStage => _timeInStage;

    public SnapToPoint CurrentTargetBlock => _currentTargetBlock;

    /// <summary>
    /// The requirements still outstanding, as transforms. Built from the
    /// trial's requirements alone - never from whether a cube is in hand:
    ///
    ///   cube not yet picked up              [cube]
    ///   colour and/or shape still needed    target disk, target pad -
    ///                                       UNORDERED, both at once in S3
    ///   both done                           [slot]
    ///   placed, or no trial                 []
    ///
    /// A requirement is struck off once satisfied and never comes back within
    /// the trial, so this only ever moves forward. Setting the cube down, or a
    /// grab-tracking dropout, changes nothing here (spec section 2).
    ///
    /// Which requirements exist comes from the LevelSpec via TaskRules - a
    /// grey level inside S2 has no disk. Disks and pads are read from
    /// ConditionBController, which owns them in every condition. A requirement
    /// whose transform is not assigned is left out (and warned about).
    /// </summary>
    public IReadOnlyList<Transform> OutstandingGoals => _goals;

    /// <summary>Bumped every time OutstandingGoals changes.</summary>
    public int GoalsVersion { get; private set; }

    /// <summary>
    /// The nearest outstanding goal to the target cube. Null when no trial is
    /// active or nothing is resolvable. For display and the Stage label;
    /// progress is measured against the whole set (see ReachAnalyzer).
    ///
    /// A read for the sensing layer. Nothing here calls back into it.
    /// </summary>
    public Transform CurrentGoal
    {
        get
        {
            int i = NearestGoalIndex();
            return i >= 0 ? _goals[i] : null;
        }
    }

    /// <summary>
    /// What the spoken prompts should be about. Whenever the target cube is not
    /// in hand, that is the cube - picked up and let go again, the next thing
    /// to do is pick it up, whatever else is outstanding. Otherwise the
    /// nearest outstanding goal. (CurrentGoal stays the progress goal: once
    /// grabbed, the cube requirement is struck off for good.)
    /// </summary>
    public Transform PromptGoal
    {
        get
        {
            if (_trialActive && _guideStage == GuideStage.Cube && _currentTargetBlock != null)
                return _currentTargetBlock.transform;
            // Colour or shape: the one in focus (FocusStage) - not both, not just the nearest.
            if (_trialActive && conditionB != null &&
                (_focusStage == GuideStage.Color || _focusStage == GuideStage.Shape))
            {
                Transform focus = conditionB.TargetFor(_focusStage, _spec, _currentTargetBlock);
                if (focus != null) return focus;
            }
            return CurrentGoal;
        }
    }

    /// <summary>
    /// (previous, next). The Stage label changed. Informational only: it may
    /// flip back and forth, and nothing may reset on it.
    /// </summary>
    public event Action<GuideStage, GuideStage> StageChanged;

    /// <summary>
    /// OutstandingGoals changed by value. Within a trial that only happens
    /// when a requirement is satisfied (plus the target cube resolving just
    /// after StartTrial, and the set emptying at teardown). The one signal
    /// allowed to flush windows and reset the stall clock.
    /// </summary>
    public event Action GoalsChanged;

    /// <summary>A requirement was struck off. Cube, Color, Shape or Slot.</summary>
    public event Action<GuideStage> RequirementSatisfied;
    public event Action<LevelSpec, int> TrialStarted;
    public event Action<bool> TrialEnded;

    // ── internals ─────────────────────────────────────────────────────────

    private GuideStage _guideStage = GuideStage.None;   // guidance, follows the grab
    private GuideStage _stage = GuideStage.None;        // label of the nearest goal
    private float _timeInStage;

    // The trial's requirements. Set at StartTrial from the spec; only ever
    // cleared, never set again, until the next trial.
    private bool _needCube, _needColor, _needShape, _needSlot;
    private readonly List<GuideStage> _goalKinds = new List<GuideStage>(3);
    private readonly List<GuideStage> _kindsScratch = new List<GuideStage>(3);
    private string _goalChangeReason = "";
    private bool _wasGrabbed;

    private bool _trialActive;
    private LevelSpec _spec;
    private int _levelIndex;
    private SnapToPoint _currentTargetBlock;

    private bool _wasA, _wasB1, _wasB2;

    // Debounced inputs to stage resolution.
    private bool _grabbedDebounced;
    private float _ungrabbedSeconds;
    private bool _onSlotLatched;

    private readonly List<Transform> _goals = new List<Transform>(3);
    private readonly List<Transform> _goalsScratch = new List<Transform>(3);
    private bool _warnedMissingDisk, _warnedMissingPad, _warnedMissingSlot;

    // ── status (read only) ────────────────────────────────────────────────
    // So you can see at a glance whether this is the component driving the
    // trial, rather than the old TrialManager.

    [Header("Status (read only)")]
    [SerializeField] private bool debugTrialActive;
    [SerializeField] private string debugTargetLetter = "-";
    [SerializeField] private string debugStage = "-";
    [SerializeField] private string debugGuidanceStage = "-";
    [SerializeField] private string debugOutstanding = "-";
    [SerializeField] private float debugTimeInStage;
    [SerializeField] private bool debugRawGrabbed;
    [SerializeField] private bool debugGrabbed;
    [SerializeField] private float debugUngrabbedSeconds;
    [SerializeField] private bool debugOnSlot;
    [SerializeField] private float debugCubeToSlotCm = -1f;
    [SerializeField] private int debugGoalsChangedCount;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("[TrialRunner] A second instance exists.", this);
            return;
        }
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ── lifecycle ─────────────────────────────────────────────────────────

    /// <summary>Called by PhaseDirector once a level's target is on screen.</summary>
    private ParticipantStateTracker _grabTracker;

    public void StartTrial(LevelSpec spec, int levelIndex)
    {
        _spec = spec;
        _levelIndex = levelIndex;
        _trialActive = true;
        PeakAssistRung = 0;

        SessionLogger.Instance?.LogEvent("trial_start", spec.Letter, "", levelIndex);
        SessionLogger.Instance?.ForceObjectSnapshot();

        // RandomGrab counts releases in a rolling window. Every level - trial
        // or tutorial practice - starts that count from zero, so grabs from
        // the last level cannot trigger a break in this one.
        if (_grabTracker == null) _grabTracker = FindFirstObjectByType<ParticipantStateTracker>();
        if (_grabTracker != null)
        {
            _grabTracker.ResetGrabWindow();
            SessionLogger.Instance?.LogEvent("random_grab_count_reset", spec.Letter, "trial start", levelIndex);
        }

        cubeVisibility?.StartLevel(spec.Letter);
        // Tutorial practice brings the other cubes, disks and pads in level by
        // level (PracticeLayout); any other protocol shows what StartLevel and
        // StationVisibility show.
        LevelSet activeSet = CQSessionState.Instance != null ? CQSessionState.Instance.ActiveSet : null;
        if (PracticeLayout.Applies(activeSet)) PracticeLayout.Apply(cubeVisibility, conditionB, spec, levelIndex);
        else PracticeLayout.Restore();
        ResetAllBlocks();

        // The presenters own their own coroutines, so StopAllCoroutines below
        // does not reach them - they have to be told.
        _focusStage = GuideStage.Cube;
        conditionA?.OnTrialStart();
        conditionB?.Hide();

        ResetStageTracking();

        // Every requirement this level has, from the spec - never the protocol.
        _needCube = true;
        _needColor = TaskRules.NeedsColorStage(spec);
        _needShape = TaskRules.NeedsShapeStage(spec);
        _needSlot = true;
        if (verboseGoalLogging)
            CubeQuestDebug.Log($"[CubeQuest/Trial] level {levelIndex} ({spec.Letter}) requires: {OutstandingLabel()}", this);

        StopAllCoroutines();

        // Level-start audio (trial instruction, then the level intro) is fired
        // by PhaseDirector.LoadLevel, which has the protocol.

        StartCoroutine(FindTargetBlock());
        TrialStarted?.Invoke(spec, levelIndex);
    }

    /// <summary>A trial finished with a result. Logged.</summary>
    public void EndTrial(bool success)
    {
        if (!_trialActive) return;

        SessionLogger.Instance?.LogEvent("trial_end", _spec.Letter, success ? "success" : "fail", PeakAssistRung);

        TearDown();
        TrialEnded?.Invoke(success);
    }

    /// <summary>
    /// Tear down with no result recorded. Entering free play is not a trial
    /// outcome - the old FreePlayController called EndTrial(true) here, which
    /// wrote a phantom success and reset the random-grab window every time.
    /// </summary>
    public void AbandonTrial()
    {
        if (!_trialActive) return;
        // Kept in the log: the trial ended because something else was started.
        SessionLogger.Instance?.LogEvent("trial_end", _spec.Letter, "abandoned", PeakAssistRung);
        TearDown();
    }

    private void TearDown()
    {
        _trialActive = false;
        _needCube = _needColor = _needShape = _needSlot = false;

        conditionA?.OnTrialEnd();
        conditionB?.Hide();
        taskAudio?.OnTrialEnd();

        ResetStageTracking();
        StopAllCoroutines();

        // A cube playing its correct-placement jump is left alone: snapping it
        // home here made it jump at home instead of on the slot. The jump
        // sends it home itself when it lands.
        if (_currentTargetBlock != null && !_currentTargetBlock.IsCelebrating)
        {
            _currentTargetBlock.isBeingControlled = false;
            if (_currentTargetBlock.assignedSlot != null)
                _currentTargetBlock.transform.position = _currentTargetBlock.assignedSlot.position;
        }
    }

    // ── assist level ──────────────────────────────────────────────────────

    /// <summary>
    /// The highest ladder rung reached during the current trial: 0 when no
    /// support was shown (independent), 1 A, 2 A + B1, 3 A + B2,
    /// 4 communication partner. Reset at StartTrial, kept after the trial ends
    /// so a late placement check can still read it.
    ///
    /// Read from the synced conditions in CQSessionState, not from
    /// InterventionLadder: the ladder runs only on the participant's machine,
    /// but placement may be judged and logged on either. Conditions switched
    /// on by hand from the dashboard count too - support was shown either way.
    /// </summary>
    public int PeakAssistRung { get; private set; }

    public static int RungFromConditions(bool a, bool b1, bool b2, bool partner)
    {
        if (partner) return 4;
        if (b2) return 3;
        if (b1) return 2;
        if (a) return 1;
        return 0;
    }

    private void TrackAssist()
    {
        int rung = RungFromConditions(state.IsA, state.IsB1, state.IsB2, state.IsPartnerShown);
        if (rung > PeakAssistRung) PeakAssistRung = rung;
    }

    public void ResetAllBlocks()
    {
        if (allBlocks == null) return;

        foreach (SnapToPoint block in allBlocks)
        {
            if (block == null) continue;

            LetterBox lb = block.GetComponentInChildren<LetterBox>();
            if (lb == null) continue;

            if (lb._mf != null) lb._mf.mesh = lb.OrigMesh;
            if (lb._mr != null) lb._mr.material.color = lb.OrigColor;
        }
    }

    private IEnumerator FindTargetBlock()
    {
        yield return null;

        _currentTargetBlock = null;

        foreach (SnapToPoint block in allBlocks)
        {
            if (block == null) continue;

            LetterBox lb = block.GetComponent<LetterBox>();
            if (lb != null && TaskRules.LetterMatches(lb.letter, _spec))
            {
                _currentTargetBlock = block;
                break;
            }
        }

        if (_currentTargetBlock == null)
            Debug.LogWarning($"[TrialRunner] No block for letter '{_spec.Letter}'.", this);

    }

    // ── frame ─────────────────────────────────────────────────────────────

    private void Update()
    {
        if (!_trialActive || state == null) return;

        TrackAssist();

        bool rawGrabbed = IsBlockGrabbed(_currentTargetBlock);
        bool isGrabbed = DebounceGrab(rawGrabbed);
        bool isOnSlot = OnSlotWithHysteresis();

        debugRawGrabbed = rawGrabbed;
        debugGrabbed = isGrabbed;
        debugOnSlot = isOnSlot;

        LetterBox lb = _currentTargetBlock != null
            ? _currentTargetBlock.GetComponentInChildren<LetterBox>()
            : null;

        // "Done" rather than "correct": a level with no colour requirement has
        // its colour step already done, which is not the same as the cube being
        // the right colour. TaskRules keeps those two questions apart.
        bool colorDone = lb == null ||
                         !TaskRules.NeedsColorStage(_spec) ||
                         TaskRules.ColorMatches(lb.colorName, _spec);

        bool shapeDone = lb == null ||
                         !TaskRules.NeedsShapeStage(_spec) ||
                         TaskRules.ShapeMatches(lb.meshName, _spec);

        // Only once the target cube is known: before that, lb is null and
        // "done" above is vacuous - it must not strike anything off.
        if (lb != null) StrikeSatisfied(isGrabbed, isOnSlot, colorDone, shapeDone);

        RefreshGoals();
        UpdateStageLabel();

        TrackGuidance(isGrabbed, isOnSlot, colorDone, shapeDone, lb);
        HandleConditionEdges();

        _focusStage = FocusStage(colorDone, shapeDone);

        if (state.IsA)
            conditionA?.Tick(_focusStage, PulseTargets(colorDone, shapeDone),
                             _timeInStage, guideThresholdSeconds);

        // B gates itself, including hiding when both toggles go off.
        conditionB?.Tick(_focusStage, _spec, _currentTargetBlock,
                         _timeInStage, guideThresholdSeconds);

        debugTrialActive = _trialActive;
        debugTargetLetter = _spec.Letter;
        debugStage = _stage.ToString();
        debugGuidanceStage = _guideStage.ToString();
        debugOutstanding = OutstandingLabel();
        debugTimeInStage = _timeInStage;
    }

    // What Condition A pulses: ONE thing - the focus (FocusStage). With colour
    // and shape both still needed (S3), that is the disk OR the pad, never both.
    private readonly List<Transform> _pulseTargets = new List<Transform>(2);

    // ── focus: which of colour / shape the guidance is about ─────────────────
    // Colour and shape can be done in either order. While both are still
    // needed, ONE is guided (Condition A's pulse, B's hand, the spoken prompt):
    //   hovering a shape pad  -> shape
    //   hovering a colour disk -> colour
    //   anything else (no intentional initiation, moving, ...) -> colour, then shape
    // With one of them done it is the other; at the cube and slot stages it is
    // just the stage.
    private GuideStage _focusStage = GuideStage.Cube;
    private HoverTracker _hoverTracker;

    private GuideStage FocusStage(bool colorDone, bool shapeDone)
    {
        if (_guideStage != GuideStage.Color && _guideStage != GuideStage.Shape) return _guideStage;
        if (colorDone && !shapeDone) return GuideStage.Shape;
        if (shapeDone && !colorDone) return GuideStage.Color;
        if (colorDone && shapeDone) return _guideStage;

        if (_hoverTracker == null) _hoverTracker = FindFirstObjectByType<HoverTracker>();
        HoverTarget h = null;
        if (_hoverTracker != null) h = _hoverTracker.Current != null ? _hoverTracker.Current : _hoverTracker.HoverCandidate;
        if (h != null && h.Kind == HoverKind.Shape) return GuideStage.Shape;
        if (h != null && h.Kind == HoverKind.Disk) return GuideStage.Color;
        return GuideStage.Color;
    }

    private List<Transform> PulseTargets(bool colorDone, bool shapeDone)
    {
        _pulseTargets.Clear();
        if (conditionB == null) return _pulseTargets;

        Transform t = conditionB.TargetFor(_focusStage, _spec, _currentTargetBlock);
        if (t != null) _pulseTargets.Add(t);

        return _pulseTargets;
    }

    // Grabbed immediately; released only after grabReleaseDebounceSeconds of
    // continuous no-grab. Asymmetric on purpose: a missed grab frame is a
    // tracking dropout, a real release is held for longer than that.
    private bool DebounceGrab(bool raw)
    {
        if (raw)
        {
            _grabbedDebounced = true;
            _ungrabbedSeconds = 0f;
        }
        else if (_grabbedDebounced)
        {
            _ungrabbedSeconds += Time.deltaTime;
            if (_ungrabbedSeconds >= grabReleaseDebounceSeconds) _grabbedDebounced = false;
        }

        debugUngrabbedSeconds = _ungrabbedSeconds;
        return _grabbedDebounced;
    }

    // On at onSlotDistance, off only past offSlotDistance, so a cube on the
    // boundary does not flicker on and off the slot with tremor.
    private bool OnSlotWithHysteresis()
    {
        if (_currentTargetBlock == null || slot == null)
        {
            _onSlotLatched = false;
            debugCubeToSlotCm = -1f;
            return false;
        }

        float d = Vector3.Distance(_currentTargetBlock.transform.position, slot.position);
        debugCubeToSlotCm = d * 100f;

        if (!_onSlotLatched && d < onSlotDistance) _onSlotLatched = true;
        else if (_onSlotLatched && d > Mathf.Max(onSlotDistance, offSlotDistance)) _onSlotLatched = false;

        return _onSlotLatched;
    }

    // Meta's Grabbable.GrabPoints only reflects LOCAL grab state. To know it
    // correctly on BOTH machines, fall back to ownership when this machine is
    // not the one holding the cube.
    private bool IsBlockGrabbed(SnapToPoint block)
    {
        if (block == null) return false;

        bool localGrab = block._grabbable != null &&
                         block._grabbable.GrabPoints != null &&
                         block._grabbable.GrabPoints.Count > 0;

        NetworkObject netObj = block.GetComponent<NetworkObject>();
        if (netObj == null) return localGrab;
        if (netObj.IsOwner) return localGrab;

        return netObj.OwnerClientId != NetworkManager.ServerClientId;
    }

    // ── requirements ──────────────────────────────────────────────────────
    // Struck off when satisfied, never restored within the trial. This is the
    // only thing that changes the goal set (spec section 2).

    private void StrikeSatisfied(bool isGrabbed, bool isOnSlot, bool colorDone, bool shapeDone)
    {
        if (_needColor && colorDone) Strike(ref _needColor, GuideStage.Color);
        if (_needShape && shapeDone) Strike(ref _needShape, GuideStage.Shape);

        // Picked up - or already carried to a disk, a pad or the slot, which
        // could only have happened in hand, even if grab tracking missed it.
        bool carried = (TaskRules.NeedsColorStage(_spec) && !_needColor) ||
                       (TaskRules.NeedsShapeStage(_spec) && !_needShape) ||
                       isOnSlot;
        if (_needCube && (isGrabbed || carried))
            Strike(ref _needCube, GuideStage.Cube);

        // Set down on the slot with everything else done.
        if (_needSlot && !_needCube && !_needColor && !_needShape && isOnSlot && !isGrabbed)
            Strike(ref _needSlot, GuideStage.Slot);
    }

    private void Strike(ref bool need, GuideStage which)
    {
        need = false;
        _goalChangeReason = $"{which} satisfied";

        if (verboseGoalLogging)
            CubeQuestDebug.Log($"[CubeQuest/Trial] requirement satisfied: {which} - still needed: {OutstandingLabel()}", this);
        SessionLogger.Instance?.LogEvent("requirement", which.ToString(), "satisfied");
        RequirementSatisfied?.Invoke(which);
    }

    private string OutstandingLabel()
    {
        string s = (_needCube ? "Cube " : "") + (_needColor ? "Color " : "") +
                   (_needShape ? "Shape " : "") + (_needSlot ? "Slot" : "");
        s = s.Trim();
        return s.Length == 0 ? "nothing" : s;
    }

    // ── goals ─────────────────────────────────────────────────────────────

    // The frontier of the outstanding requirements: the cube first, then the
    // disk and pad together (unordered), then the slot. Built from the
    // requirement flags only, so it is identical every frame until one is
    // struck off.
    private void RefreshGoals()
    {
        _goalsScratch.Clear();
        _kindsScratch.Clear();

        if (_needCube)
        {
            if (_currentTargetBlock != null)
                AddGoal(_currentTargetBlock.transform, GuideStage.Cube);
        }
        else if (_needColor || _needShape)
        {
            if (_needColor)
                AddRequirement(conditionB != null ? conditionB.DiskFor(_spec.Color) : null,
                               GuideStage.Color, "colour disk", ref _warnedMissingDisk);
            if (_needShape)
                AddRequirement(conditionB != null ? conditionB.PadFor(_spec.Mesh) : null,
                               GuideStage.Shape, "shape pad", ref _warnedMissingPad);
        }
        else if (_needSlot)
        {
            AddRequirement(slot, GuideStage.Slot, "slot", ref _warnedMissingSlot);
        }

        CommitGoals();
    }

    private void AddGoal(Transform t, GuideStage kind)
    {
        _goalsScratch.Add(t);
        _kindsScratch.Add(kind);
    }

    // A requirement with no transform reads as NaN downstream, so the engine
    // can never detect a stall on it. Say so once per trial rather than fail
    // silently.
    private void AddRequirement(Transform t, GuideStage kind, string what, ref bool warned)
    {
        if (t != null)
        {
            AddGoal(t, kind);
            return;
        }

        if (warned) return;
        warned = true;
        Debug.LogWarning($"[CubeQuest/Trial] Outstanding {what} has no transform for " +
                         $"letter '{_spec.Letter}' (colour {_spec.Color}, mesh {_spec.Mesh}). " +
                         "Check the disks and pads on ConditionBController and the slot here.", this);
    }

    // Fires only on a genuine change of membership, compared as a set by
    // value - same transforms in any order is the same set - so a rebuild with
    // identical contents neither logs nor resets anything downstream.
    private void CommitGoals()
    {
        if (SameSet(_goalsScratch, _goals)) return;

        string from = GoalNames(_goals);
        _goals.Clear();
        _goals.AddRange(_goalsScratch);
        _goalKinds.Clear();
        _goalKinds.AddRange(_kindsScratch);
        GoalsVersion++;
        debugGoalsChangedCount++;

        string reason = _goalChangeReason.Length > 0 ? _goalChangeReason
                      : !_trialActive ? "trial ended"
                      : _goals.Count > 0 && _goalKinds[0] == GuideStage.Cube ? "target cube resolved"
                      : "trial reset";
        _goalChangeReason = "";

        if (verboseGoalLogging)
            CubeQuestDebug.Log($"[CubeQuest/Trial] goals [{from}] -> [{GoalNames(_goals)}] ({reason})", this);

        GoalsChanged?.Invoke();
    }

    private static string GoalNames(List<Transform> goals)
    {
        if (goals.Count == 0) return "";
        var names = new string[goals.Count];
        for (int i = 0; i < goals.Count; i++) names[i] = goals[i] != null ? goals[i].name : "null";
        return string.Join(", ", names);
    }

    // At most three entries, so a nested scan beats any allocation.
    private static bool SameSet(List<Transform> a, List<Transform> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!b.Contains(a[i])) return false;
            if (!a.Contains(b[i])) return false;
        }
        return true;
    }

    private int NearestGoalIndex()
    {
        if (!_trialActive || _goals.Count == 0) return -1;
        if (_goals.Count == 1 || _currentTargetBlock == null) return 0;

        Vector3 from = _currentTargetBlock.transform.position;
        int best = 0;
        float bestSq = float.MaxValue;
        for (int i = 0; i < _goals.Count; i++)
        {
            if (_goals[i] == null) continue;
            float sq = (_goals[i].position - from).sqrMagnitude;
            if (sq < bestSq) { bestSq = sq; best = i; }
        }
        return best;
    }

    // The label follows the nearest goal and may change every frame in S3.
    // It is announced, and nothing resets on it.
    private void UpdateStageLabel()
    {
        int i = NearestGoalIndex();
        GuideStage next = i >= 0 ? _goalKinds[i] : GuideStage.None;
        if (next == _stage) return;

        GuideStage previous = _stage;
        _stage = next;
        StageChanged?.Invoke(previous, next);
    }

    // ── guidance stage ────────────────────────────────────────────────────
    // What the conditions and task audio prompt for. Follows the grab: set
    // the cube down and guidance points back at it. Unchanged from before the
    // goal set was made monotonic - and, like Stage, resets nothing in the
    // engine.

    private void TrackGuidance(bool isGrabbed, bool isOnSlot, bool colorDone, bool shapeDone, LetterBox lb)
    {
        bool grabChanged = isGrabbed != _wasGrabbed;
        _wasGrabbed = isGrabbed;

        GuideStage desired = ResolveGuidance(isGrabbed, isOnSlot, colorDone, shapeDone);

        if (desired != _guideStage || grabChanged)
        {
            // Logged before the assignments below, which overwrite both the
            // stage being left and how long was spent in it.
            if (desired != _guideStage)
            {
                SessionLogger.Instance?.LogEvent("guide_stage", desired.ToString(),
                                                 _guideStage.ToString(), _timeInStage);
            }

            _guideStage = desired;
            _timeInStage = 0f;
            conditionB?.Hide();
            conditionA?.OnStageChanged();   // the pulse moves with the stage, after the same wait
        }

        _timeInStage += Time.deltaTime;
    }

    private GuideStage ResolveGuidance(bool isGrabbed, bool isOnSlot, bool colorDone, bool shapeDone)
    {
        if (!isGrabbed) return GuideStage.Cube;
        if (_currentTargetBlock == null) return GuideStage.None;
        if (!colorDone) return GuideStage.Color;
        if (!shapeDone) return GuideStage.Shape;
        // Held on the slot is still the Slot stage: the slot goal is only met
        // on release, so A keeps pulsing the slot and B keeps pointing at it.
        return GuideStage.Slot;
    }

    private void ResetStageTracking()
    {
        GuideStage previous = _stage;

        _timeInStage = 0f;
        _wasGrabbed = false;
        _guideStage = GuideStage.None;
        _stage = GuideStage.None;
        _grabbedDebounced = false;
        _ungrabbedSeconds = 0f;
        _onSlotLatched = false;

        if (previous != GuideStage.None)
            StageChanged?.Invoke(previous, GuideStage.None);

        _warnedMissingDisk = _warnedMissingPad = _warnedMissingSlot = false;
        _goalsScratch.Clear();
        _kindsScratch.Clear();
        CommitGoals();
    }

    // ── condition toggle edges ────────────────────────────────────────────
    // The only reason cached bools exist. Everything else reads live.

    private void HandleConditionEdges()
    {
        bool isA = state.IsA, isB1 = state.IsB1, isB2 = state.IsB2;

        if (isA != _wasA)
        {
            _wasA = isA;

            // Redundant with the is_a column in the motion stream, but finding
            // a toggle in the event file is a filter rather than a diff across
            // thirty rows a second.
            SessionLogger.Instance?.LogEvent("condition", "A", isA ? "on" : "off");
            conditionA?.OnConditionToggled(isA);
        }

        // Tracked separately so a direct B1 -> B2 swap still re-poses the hand.
        if (isB1 != _wasB1 || isB2 != _wasB2)
        {
            _wasB1 = isB1;
            _wasB2 = isB2;

            SessionLogger.Instance?.LogEvent("condition", "B",
                                             isB2 ? "B2" : isB1 ? "B1" : "off");
            conditionB?.Hide();
        }
    }
}