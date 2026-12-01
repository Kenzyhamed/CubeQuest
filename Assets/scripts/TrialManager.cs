using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;

public class TrialManager : MonoBehaviour
{
    public static TrialManager Instance;

    // ── References ────────────────────────────────────────────────────────
    [Header("References")]
    public GameManager gameManager;
    public CubeLetterFilter cubeHider;
    public GameObject colorslot;
    public ArmGuideCubeToItsSlot armGuide;
    public SoundStateMachine stateMachine;
    public ParticipantStateTracker stateTracker;

    // ── Arm Guide Targets ─────────────────────────────────────────────────
    [Header("Disks")]
    public Transform redDisk;
    public Transform blueDisk;
    public Transform greenDisk;
    public Transform colorPanel;

    [Header("Shapes")]
    public Transform sphereShape;
    public Transform cylinderShape;
    public Transform shapePanel;

    // ── Blocks ────────────────────────────────────────────────────────────
    [Header("Letter Blocks")]
    public SnapToPoint[] allBlocks;

    // ── Condition edge detection ──────────────────────────────────────────
    // Conditions themselves are ALWAYS read live from gameManager.
    // These only exist to detect the frame a toggle flipped.
    private bool _wasA;
    private bool _wasB1;
    private bool _wasB2;

    // ── Stage tracking (runs every frame, regardless of conditions) ───────
    private enum GuideStage { None, Cube, Color, Shape, Slot }
    private GuideStage _currentStage = GuideStage.None;
    private float _timeInStage = 0f;
    private bool _wasGrabbed = false;

    // ── Presenter state ───────────────────────────────────────────────────
    private bool _pulsing = false;
    private bool _jumping = false;
    private bool _isShowing = false;

    // ── Shared trial state ────────────────────────────────────────────────
    private bool _trialActive = false;
    private string _targetLetter = "";
    private SnapToPoint _currentTargetBlock;
    private int _currentLevelIndex = 0;


    void Awake()
    {
        Instance = this;
    }

    // ── Trial Lifecycle ───────────────────────────────────────────────────
    public void StartTrial(string targetLetter, int level)
    {
        cubeHider.StartLevel(targetLetter);
        ResetAllBlocks();
        _trialActive = true;
        _targetLetter = targetLetter;
        _currentLevelIndex = level;

        // Trial boundary: mark it, and re-snapshot every tracked object so each
        // trial's object trace starts from a known layout rather than inheriting
        // whatever the last one left behind.
        SessionLogger.Instance?.LogEvent("trial_start", targetLetter, "", level);
        SessionLogger.Instance?.ForceObjectSnapshot();

        ResetConditionAState();
        ResetGuideConditionState();

        StopAllCoroutines();
        if (armGuide != null) armGuide.Hide();

        if (stateMachine != null)
        {
            stateMachine.targetLetter = targetLetter;
        }

        // Conditions are switched off by GameManager at the start of every
        // trial, so nothing condition-dependent starts here. Condition A's
        // audio starts on the toggle edge in HandleConditionEdges instead.
        StartCoroutine(FindTargetBlock());
    }



    public void ResetAllBlocks()
    {
        foreach (SnapToPoint block in allBlocks)
        {
            LetterBox lb = block.GetComponentInChildren<LetterBox>();
            if (lb == null) continue;
            if (lb._mf != null) lb._mf.mesh = lb.OrigMesh;
            if (lb._mr != null) lb._mr.material.color = lb.OrigColor;
        }
    }

    IEnumerator FindTargetBlock()
    {
        yield return null;

        _currentTargetBlock = null;
        foreach (SnapToPoint block in allBlocks)
        {
            LetterBox lb = block.GetComponent<LetterBox>();
            if (lb != null && lb.letter == _targetLetter)
            {
                _currentTargetBlock = block;
                break;
            }
        }

        if (_currentTargetBlock == null)
            Debug.LogWarning($"Could not find block for letter: {_targetLetter}");
    }

    public void EndTrial(bool success)
    {
        // Logged before anything is torn down, while _targetLetter is still valid.
        SessionLogger.Instance?.LogEvent("trial_end", _targetLetter, success ? "success" : "fail");

        if (success && stateTracker != null) stateTracker.ResetGrabWindow();
        _trialActive = false;
        ResetConditionAState();
        ResetGuideConditionState();
        StopAllCoroutines();
        if (armGuide != null) armGuide.Hide();

        if (_currentTargetBlock != null)
        {
            _currentTargetBlock.isBeingControlled = false;
            _currentTargetBlock.transform.position = _currentTargetBlock.assignedSlot.position;
        }
    }

    // ── Update ────────────────────────────────────────────────────────────
    void Update()
    {
        if (!_trialActive) return;

        bool isGrabbed = IsBlockGrabbed(_currentTargetBlock);

        bool isOnSlot = _currentTargetBlock != null &&
                        Vector3.Distance(_currentTargetBlock.transform.position,
                        gameManager.slot.position) < 0.05f;

        LetterBox lb = _currentTargetBlock != null ? _currentTargetBlock.GetComponentInChildren<LetterBox>() : null;
        bool colorCorrect = lb != null && (gameManager.levelColors[gameManager.currentLevel.Value].ToLower() == "none" || lb.colorName.ToLower() == gameManager.levelColors[gameManager.currentLevel.Value].ToLower());
        string targetMesh = gameManager.levelMesh[gameManager.currentLevel.Value].ToLower();
        if (targetMesh == "cube") targetMesh = "none";
        bool shapeCorrect = lb != null && (targetMesh == "none" || lb.meshName.ToLower().Contains(targetMesh));

        // Stage tracking happens here, NOT inside the condition blocks, so the
        // stage stays correct even while every condition is toggled off.
        TrackStage(isGrabbed, isOnSlot, colorCorrect, shapeCorrect, lb);
        HandleConditionEdges();

        if (gameManager.isA.Value)
        {
            RunConditionA(isGrabbed);
        }

        if (gameManager.isB1.Value || gameManager.isB2.Value)
        {
            RunGuideConditions();
        }
        else if (_isShowing)
        {
            _isShowing = false;
            if (armGuide != null) armGuide.Hide();
        }

        // Note: success/level-advance is triggered from SnapToPoint.RunCheck()
        // via gameManager.ReportCorrect(), not from here.
    }

    // ── Network-aware grabbed check ─────────────────────────────────────
    // Meta's Grabbable.GrabPoints only reflects LOCAL grab state (the machine
    // physically holding the controller). To know grab state correctly on
    // BOTH machines, fall back to checking NetworkObject ownership when this
    // machine isn't the one holding it.
    bool IsBlockGrabbed(SnapToPoint block)
    {
        if (block == null) return false;

        bool localGrab = block._grabbable != null &&
                        block._grabbable.GrabPoints != null &&
                        block._grabbable.GrabPoints.Count > 0;

        NetworkObject netObj = block.GetComponent<NetworkObject>();
        if (netObj != null && netObj.IsOwner)
        {
            return localGrab;
        }

        if (netObj != null)
        {
            return netObj.OwnerClientId != NetworkManager.ServerClientId;
        }

        return localGrab;
    }

    // ── Stage tracking ────────────────────────────────────────────────────
    // Decides which stage the participant should be at and how long they've
    // been there. Runs unconditionally so toggling a condition on mid-trial
    // picks up at the right place instead of restarting from scratch.
    void TrackStage(bool isGrabbed, bool isOnSlot, bool colorCorrect, bool shapeCorrect, LetterBox lb)
    {
        bool grabChanged = isGrabbed != _wasGrabbed;
        _wasGrabbed = isGrabbed;

        GuideStage desiredStage;

        if (!isGrabbed)
        {
            desiredStage = GuideStage.Cube;
        }
        else if (_currentTargetBlock == null)
        {
            desiredStage = GuideStage.None;
        }
        else if (!colorCorrect)
        {
            desiredStage = GuideStage.Color;
        }
        else if (!shapeCorrect)
        {
            desiredStage = GuideStage.Shape;
        }
        else if (!isOnSlot)
        {
            desiredStage = GuideStage.Slot;
        }
        else
        {
            desiredStage = GuideStage.None;
        }

        if (desiredStage != _currentStage || grabChanged)
        {
            // Must be logged before the two assignments below: they overwrite
            // the stage being left and how long was spent in it. The inner
            // check is because this block also fires on a grab change alone,
            // when the stage itself has not moved.
            if (desiredStage != _currentStage)
            {
                SessionLogger.Instance?.LogEvent("guide_stage", desiredStage.ToString(),
                                                 _currentStage.ToString(), _timeInStage);
            }

            _currentStage = desiredStage;
            _timeInStage = 0f;
            _isShowing = false;
            if (armGuide != null) armGuide.Hide();
        }

        _timeInStage += Time.deltaTime;

        // Condition A audio is edge-triggered on grab/release. It only fires if
        // A is on at the moment of the edge — a past grab can't be replayed.
        if (grabChanged && gameManager.isA.Value && stateMachine != null)
        {
            if (isGrabbed)
            {
                _pulsing = false;
                _jumping = false;


                if (lb != null && lb.letter == _targetLetter)
                {
                    stateMachine.OnCorrectCubeGrabbed();
                    if (colorCorrect && gameManager.currentLevel.Value >= 3) stateMachine.OnCorrectColorHit();
                    if (shapeCorrect && gameManager.currentLevel.Value >= 6) stateMachine.OnCorrectShapeHit();
                }
            }
            else
            {
                stateMachine.OnCubeReleased();
            }
        }
    }

    // ── Condition toggle edges ────────────────────────────────────────────
    // The only reason cached bools exist. Everything else reads live.
    // GameManager switches all three off at the start of every trial, so the
    // dashboard toggling one ON is what starts its behaviour.
    void HandleConditionEdges()
    {
        bool isA = gameManager.isA.Value;
        bool isB1 = gameManager.isB1.Value;
        bool isB2 = gameManager.isB2.Value;

        if (isA != _wasA)
        {
            _wasA = isA;

            // Redundant with the is_a column in the motion stream, but finding a
            // toggle in the event file is a filter rather than a diff across
            // thirty rows a second.
            SessionLogger.Instance?.LogEvent("condition", "A", isA ? "on" : "off");

            if (isA)
            {
                if (stateMachine != null) stateMachine.StartLevel(_currentLevelIndex);
            }
            else
            {
                StopIdleAnimations();
                if (stateMachine != null) stateMachine.StopAudio();
            }
        }

        // Tracked separately so a direct B1 -> B2 swap still re-poses the hand.
        if (isB1 != _wasB1 || isB2 != _wasB2)
        {
            _wasB1 = isB1;
            _wasB2 = isB2;

            SessionLogger.Instance?.LogEvent("condition", "B",
                                             isB2 ? "B2" : isB1 ? "B1" : "off");

            _isShowing = false;
            if (armGuide != null) armGuide.Hide();
        }
    }

    void StopIdleAnimations()
    {
        _pulsing = false;
        _jumping = false;
        StopCoroutine("PulseLoop");


        if (colorslot != null) colorslot.SetActive(true);

        if (_currentTargetBlock != null)
        {
            _currentTargetBlock.isBeingControlled = false;
            Rigidbody rb = _currentTargetBlock.GetComponent<Rigidbody>();
            if (rb != null) rb.useGravity = true;
        }
    }

    void ResetConditionAState()
    {
        StopIdleAnimations();
        if (stateMachine != null) stateMachine.StopAudio();
    }

    void ResetGuideConditionState()
    {
        _timeInStage = 0f;
        _wasGrabbed = false;
        _isShowing = false;
        _currentStage = GuideStage.None;
        if (armGuide != null) armGuide.Hide();
    }

    // ── Condition A (audio-visual) ────────────────────────────────────────
    // Grab/release audio lives in TrackStage. This only drives the sustained
    // idle animation, so it resumes correctly when A is toggled on mid-trial.
    void RunConditionA(bool isGrabbed)
    {
        if (stateMachine == null) return;

        bool shouldIdle = !isGrabbed && _timeInStage >= stateMachine.threshold;

        if (shouldIdle && !_pulsing && !_jumping)
        {
            _pulsing = true;
            _jumping = true;
            StartCoroutine(PulseLoop());

        }
    }

    // ── Conditions B1 / B2 (arm guide) ────────────────────────────────────
    // Pure presenter. The stage is already resolved by TrackStage.
    void RunGuideConditions()
    {
        if (_isShowing || armGuide == null) return;
        if (stateMachine == null || _timeInStage < stateMachine.threshold) return;

        bool isB1 = gameManager.isB1.Value;
        bool isB2 = gameManager.isB2.Value;

        switch (_currentStage)
        {
            case GuideStage.Cube:
                if (_currentTargetBlock != null)
                {
                    armGuide.Show(_currentTargetBlock.transform.position, false, isB1, isB2);
                    _isShowing = true;
                }
                break;

            case GuideStage.Color:
                {
                    Transform colorT = GetColorGuideTarget();
                    if (colorT != null)
                    {
                        armGuide.Show(colorT.position, true, isB1, isB2);
                        _isShowing = true;
                    }
                }
                break;

            case GuideStage.Shape:
                {
                    Transform shapeT = GetShapeGuideTarget();
                    if (shapeT != null)
                    {
                        armGuide.Show(shapeT.position, true, isB1, isB2);
                        _isShowing = true;
                    }
                }
                break;

            case GuideStage.Slot:
                armGuide.Show(gameManager.slot.position, false, isB1, isB2);
                _isShowing = true;
                break;

            case GuideStage.None:
            default:
                break;
        }
    }

    Transform GetColorGuideTarget()
    {
        switch (gameManager.levelColors[gameManager.currentLevel.Value].ToLower())
        {
            case "red": return redDisk;
            case "blue": return blueDisk;
            case "green": return greenDisk;
        }
        return null;
    }

    Transform GetShapeGuideTarget()
    {
        switch (gameManager.levelMesh[gameManager.currentLevel.Value].ToLower())
        {
            case "sphere": return sphereShape;
            case "cylinder": return cylinderShape;
        }
        return null;
    }

    IEnumerator PulseLoop()
    {
        while (_pulsing)
        {
            if (colorslot == null) yield break;
            colorslot.SetActive(false);
            yield return new WaitForSeconds(0.2f);
            colorslot.SetActive(true);
            yield return new WaitForSeconds(0.2f);
        }
    }


}