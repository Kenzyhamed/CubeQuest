using System;
using System.Collections;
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

    // ── reads ─────────────────────────────────────────────────────────────

    public bool TrialActive => _trialActive;
    public GuideStage CurrentStage => _currentStage;
    public float TimeInStage => _timeInStage;
    public SnapToPoint CurrentTargetBlock => _currentTargetBlock;

    /// <summary>(previous, next, secondsSpentInPrevious)</summary>
    public event Action<GuideStage, GuideStage, float> StageChanged;
    public event Action<LevelSpec, int> TrialStarted;
    public event Action<bool> TrialEnded;

    // ── internals ─────────────────────────────────────────────────────────

    private GuideStage _currentStage = GuideStage.None;
    private float _timeInStage;
    private bool _wasGrabbed;

    private bool _trialActive;
    private LevelSpec _spec;
    private int _levelIndex;
    private SnapToPoint _currentTargetBlock;

    private bool _wasA, _wasB1, _wasB2;

    // ── status (read only) ────────────────────────────────────────────────
    // So you can see at a glance whether this is the component driving the
    // trial, rather than the old TrialManager.

    [Header("Status (read only)")]
    [SerializeField] private bool debugTrialActive;
    [SerializeField] private string debugTargetLetter = "-";
    [SerializeField] private string debugStage = "-";
    [SerializeField] private float debugTimeInStage;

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
    public void StartTrial(LevelSpec spec, int levelIndex)
    {
        _spec = spec;
        _levelIndex = levelIndex;
        _trialActive = true;

        SessionLogger.Instance?.LogEvent("trial_start", spec.Letter, "", levelIndex);
        SessionLogger.Instance?.ForceObjectSnapshot();

        cubeVisibility?.StartLevel(spec.Letter);
        ResetAllBlocks();

        // The presenters own their own coroutines, so StopAllCoroutines below
        // does not reach them - they have to be told.
        conditionA?.SetTarget(null);
        conditionA?.OnTrialStart();
        conditionB?.Hide();

        ResetStageTracking();
        StopAllCoroutines();

        // Audio is part of the task, not the manipulation, so it starts with
        // the trial rather than waiting for a condition toggle.
        taskAudio?.OnTrialStart(spec.Letter, levelIndex);

        StartCoroutine(FindTargetBlock());
        TrialStarted?.Invoke(spec, levelIndex);
    }

    /// <summary>A trial finished with a result. Logged.</summary>
    public void EndTrial(bool success)
    {
        if (!_trialActive) return;

        SessionLogger.Instance?.LogEvent("trial_end", _spec.Letter, success ? "success" : "fail");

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
        TearDown();
    }

    private void TearDown()
    {
        _trialActive = false;

        conditionA?.OnTrialEnd();
        conditionB?.Hide();
        taskAudio?.OnTrialEnd();

        ResetStageTracking();
        StopAllCoroutines();

        if (_currentTargetBlock != null)
        {
            _currentTargetBlock.isBeingControlled = false;
            if (_currentTargetBlock.assignedSlot != null)
                _currentTargetBlock.transform.position = _currentTargetBlock.assignedSlot.position;
        }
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

        conditionA?.SetTarget(_currentTargetBlock);
    }

    // ── frame ─────────────────────────────────────────────────────────────

    private void Update()
    {
        if (!_trialActive || state == null) return;

        bool isGrabbed = IsBlockGrabbed(_currentTargetBlock);
        bool isOnSlot = IsTargetOnSlot();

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

        TrackStage(isGrabbed, isOnSlot, colorDone, shapeDone, lb);
        HandleConditionEdges();

        if (state.IsA)
            conditionA?.Tick(isGrabbed, _timeInStage, guideThresholdSeconds);

        // B gates itself, including hiding when both toggles go off.
        conditionB?.Tick(_currentStage, _spec, _currentTargetBlock,
                         _timeInStage, guideThresholdSeconds);

        debugTrialActive = _trialActive;
        debugTargetLetter = _spec.Letter;
        debugStage = _currentStage.ToString();
        debugTimeInStage = _timeInStage;
    }

    private bool IsTargetOnSlot()
    {
        return _currentTargetBlock != null &&
               slot != null &&
               Vector3.Distance(_currentTargetBlock.transform.position, slot.position) < onSlotDistance;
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

    // ── stage tracking ────────────────────────────────────────────────────

    private void TrackStage(bool isGrabbed, bool isOnSlot, bool colorDone, bool shapeDone, LetterBox lb)
    {
        bool grabChanged = isGrabbed != _wasGrabbed;
        _wasGrabbed = isGrabbed;

        GuideStage desired = ResolveStage(isGrabbed, isOnSlot, colorDone, shapeDone);

        if (desired != _currentStage || grabChanged)
        {
            // Logged before the assignments below, which overwrite both the
            // stage being left and how long was spent in it. The inner check is
            // because this block also fires on a grab change alone.
            if (desired != _currentStage)
            {
                SessionLogger.Instance?.LogEvent("guide_stage", desired.ToString(),
                                                 _currentStage.ToString(), _timeInStage);
                StageChanged?.Invoke(_currentStage, desired, _timeInStage);
            }

            _currentStage = desired;
            _timeInStage = 0f;
            conditionB?.Hide();
        }

        _timeInStage += Time.deltaTime;

        // Edge-triggered, in every condition. A past grab cannot be replayed.
        if (!grabChanged) return;

        if (isGrabbed)
        {
            bool isTargetLetter = lb != null && TaskRules.LetterMatches(lb.letter, _spec);
            taskAudio?.OnGrabbed(isTargetLetter, colorDone, shapeDone, _levelIndex);

            // Picking a cube up ends the idle animation regardless of condition.
            conditionA?.StopAll();
        }
        else
        {
            taskAudio?.OnReleased();
        }
    }

    private GuideStage ResolveStage(bool isGrabbed, bool isOnSlot, bool colorDone, bool shapeDone)
    {
        if (!isGrabbed) return GuideStage.Cube;
        if (_currentTargetBlock == null) return GuideStage.None;
        if (!colorDone) return GuideStage.Color;
        if (!shapeDone) return GuideStage.Shape;
        if (!isOnSlot) return GuideStage.Slot;
        return GuideStage.None;
    }

    private void ResetStageTracking()
    {
        _timeInStage = 0f;
        _wasGrabbed = false;
        _currentStage = GuideStage.None;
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