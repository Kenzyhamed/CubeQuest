using System.Collections;
using System.Collections.Generic;
using Oculus.Interaction;
using Oculus.Interaction.HandGrab;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Decides what happens next, and applies what each phase looks like locally.
///
/// Absorbs TutorialModeController, FreePlayController, and the level-advance
/// and level-load logic that lived in GameManager.
///
/// This is where the old web collapses. Previously FreePlayController, the three
/// tutorials, AdminDashboardController and GameManager all called into each
/// other to keep three flags consistent. Now each of them calls one method here,
/// and the local effects run once, from one place, on both machines.
///
/// Decides and sequences. Presents nothing - it tells presenters what to show.
/// </summary>
public class PhaseDirector : MonoBehaviour
{
    public static PhaseDirector Instance { get; private set; }

    [Header("State")]
    [SerializeField] private CQSessionState state;

    [Header("Presenters")]
    [SerializeField] private TargetDisplay targetDisplay;
    [SerializeField] private CubeLetterFilter cubeVisibility;

    [SerializeField] private TrialRunner trials;

    [Tooltip("Left blank, found in the scene. Plays the trial instruction.")]
    [SerializeField] private SoundStateMachine taskSounds;

    [Header("Cubes")]
    [Tooltip("Every cube whose grab interactables are locked during tutorials " +
             "and in the lobby. Was TutorialModeController.allCubes.")]
    [SerializeField] private List<GameObject> allCubes = new List<GameObject>();

    [Header("Debug")]
    [Tooltip("Log phase and level handling, tagged [CubeQuest/Phase].")]
    [SerializeField] private bool verboseLogging = true;

    [Header("Timing")]
    [Tooltip("Pause between a level being set and its target appearing, so the " +
             "previous trial's celebration finishes first.")]
    [SerializeField] private float levelSettleSeconds = 2f;

    [Tooltip("Pause after a correct placement before the next level is set, so " +
             "the celebration is not cut off.")]
    [SerializeField] private float advanceDelaySeconds = 0.5f;

    /// <summary>Convenience reads for anything that still asks the old questions.</summary>
    public bool IsTutorialActive => state != null && state.Phase == SessionPhase.Tutorial;
    public bool IsFreePlay => state != null && state.Phase == SessionPhase.FreePlay;

    private Coroutine _loadRoutine;
    private Coroutine _advanceRoutine;

    // ── lifecycle ─────────────────────────────────────────────────────────

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("[PhaseDirector] A second instance exists.", this);
            return;
        }
        Instance = this;
    }

    private void OnEnable()
    {
        if (state == null) state = CQSessionState.Instance;
        CQSessionState.TutorialStartRequested += OnTutorialRequested;

        if (state == null)
        {
            Debug.LogError("[CubeQuest/Phase] No SessionState - PhaseDirector will " +
                           "never react to anything. Assign it in the Inspector.", this);
            return;
        }

        state.PhaseChanged += OnPhaseChanged;
        state.LevelLoadRequested += OnLevelLoadRequested;
        if (trials != null) trials.RequirementSatisfied += OnRequirementSatisfied;
        Say("subscribed to SessionState");
    }

    private void OnDisable()
    {
        CQSessionState.TutorialStartRequested -= OnTutorialRequested;
        if (state == null) return;

        state.PhaseChanged -= OnPhaseChanged;
        state.LevelLoadRequested -= OnLevelLoadRequested;
        if (trials != null) trials.RequirementSatisfied -= OnRequirementSatisfied;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ── transitions: the only entry points ────────────────────────────────

    public void BeginLobby()
    {
        state.SetConditions(false, false, false);
        state.SetPartnerShown(false);
        state.SetPhase(SessionPhase.Lobby);
    }

    /// <summary>Called by each tutorial's Play(), before its timeline starts.</summary>
    public void BeginTutorial()
    {
        state.SetConditions(false, false, false);
        state.SetPartnerShown(false);
        state.SetPhase(SessionPhase.Tutorial);
    }

    public void BeginFreePlay()
    {
        state.SetConditions(false, false, false);
        state.SetPartnerShown(false);
        state.SetPhase(SessionPhase.FreePlay);
    }

    /// <summary>Load a protocol and start it at level 0.</summary>
    public void BeginTrials(int setIndex)
    {
        state.SetConditions(false, false, false);
        state.SetPartnerShown(false);
        state.SetPhase(SessionPhase.Trial);
        state.SetLevelSet(setIndex);
    }

    /// <summary>
    /// The one callers should use: hand it the LevelSet asset itself, dragged
    /// into an Inspector field. No strings, no indices.
    /// </summary>
    public void BeginTrials(LevelSet set)
    {
        int index = state.IndexOf(set);
        if (index < 0)
        {
            Debug.LogWarning($"[PhaseDirector] '{(set != null ? set.name : "null")}' is not in " +
                             "SessionState's Available Sets - add it there first.", this);
            return;
        }

        BeginTrials(index);
    }

    /// <summary>By name, for anything that only has a string. Prefer the overload above.</summary>
    public void BeginTrials(string setName)
    {
        int index = state.IndexOfSet(setName);
        if (index < 0)
        {
            Debug.LogWarning($"[PhaseDirector] No LevelSet named '{setName}'.", this);
            return;
        }
        BeginTrials(state.SetAt(index));   // same path
    }

    /// <summary>Jump straight to a level. The dashboard's level buttons.</summary>
    public void GoToLevel(int levelIndex)
    {
        LevelSet set = state.ActiveSet;
        if (set == null || !set.IsValidIndex(levelIndex))
        {
            Debug.LogWarning($"[PhaseDirector] Level {levelIndex} is out of range.", this);
            return;
        }

        state.SetPhase(SessionPhase.Trial);
        state.SetLevel(levelIndex, jump: true);
    }

    /// <summary>
    /// A placement was judged correct. Replaces GameManager.ReportCorrect.
    /// Server-gated inside SetLevel, so either machine can call it.
    /// </summary>
    public void AdvanceLevel()
    {
        if (state == null)
        {
            Debug.LogError("[CubeQuest/Phase] AdvanceLevel called but state is null.", this);
            return;
        }

        Say($"AdvanceLevel requested while on level {state.LevelIndex}");

        // One advance in flight at a time. Two correct placements landing close
        // together used to queue two coroutines and skip a level.
        if (_advanceRoutine != null) StopCoroutine(_advanceRoutine);
        _advanceRoutine = StartCoroutine(AdvanceAfterDelay());
    }

    private IEnumerator AdvanceAfterDelay()
    {
        yield return new WaitForSeconds(advanceDelaySeconds);

        int from = state.LevelIndex;
        int to = from + 1;

        LevelSet set = state.ActiveSet;
        string setName = set != null ? set.setName : "<none>";
        int count = set != null ? set.Count : -1;
        bool isServer = NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;

        Say($"AdvanceLevel {from} -> {to} | set '{setName}' count {count} | " +
            $"phase {state.Phase} | IsServer {isServer}");

        state.SetLevel(to);

        // Give the write a frame to land, then check whether it actually took.
        // A silent refusal here is the failure mode this logging exists for:
        // SetLevel is server-gated, so a client call does nothing and says
        // nothing.
        yield return null;

        if (state.LevelIndex == from)
            Debug.LogWarning($"[CubeQuest/Phase] SetLevel({to}) did not take - still on {from}. " +
                             $"Either this machine is not the server (IsServer {isServer}), " +
                             $"or SetLevel rejected the index against set '{setName}' (count {count}).",
                             this);

        _advanceRoutine = null;
    }

    // Every machine runs the tutorial's timeline itself, so the participant
    // sees the demo and hears the narration. Inside it, only the server
    // changes shared state (the tutorials check ParticipantMachine).
    private void OnTutorialRequested(int number)
    {
        Say($"tutorial {number} requested");
        AbandonEverything($"tutorial {number} requested");
        switch (number)
        {
            case 1: FindFirstObjectByType<FirstTutorial>(FindObjectsInactive.Include)?.Play(); break;
            case 2: FindFirstObjectByType<SecondTutorial>(FindObjectsInactive.Include)?.Play(); break;
            case 3: FindFirstObjectByType<ThirdTutorial>(FindObjectsInactive.Include)?.Play(); break;
            default: Debug.LogWarning($"[CubeQuest/Phase] No tutorial {number}.", this); break;
        }
    }

    // ── reacting to state ─────────────────────────────────────────────────
    // These run on EVERY machine, because the NetworkVariable change fires on
    // both. That is the point: no second Rpc to apply local effects.

    private void OnPhaseChanged(SessionPhase previous, SessionPhase current)
    {
        Say($"phase {previous} -> {current}");

        switch (current)
        {
            case SessionPhase.Lobby:
                AbandonEverything("lobby");
                SetCubesGrabbable(false);
                targetDisplay?.Clear();
                break;

            case SessionPhase.Tutorial:
                // The tutorial unlocks the cubes itself when it hands over.
                SetCubesGrabbable(false);
                break;

            case SessionPhase.FreePlay:
                SetCubesGrabbable(true);
                cubeVisibility?.ShowAll();
                targetDisplay?.Clear();
                // The protocol just finished: its last feedback keeps playing.
                // The free play button mid-trial: everything stops.
                LevelSet finished = state.ActiveSet;
                bool protocolDone = finished != null && state.LevelIndex >= finished.Count;
                AbandonEverything("free play", stopAudio: !protocolDone);
                break;

            case SessionPhase.Trial:
                SetCubesGrabbable(true);
                break;
        }
    }

    // Every protocol start and level jump, even to the level already showing.
    // Whatever was running is abandoned first, completely.
    private void OnLevelLoadRequested(int current, LevelLoadKind kind)
    {
        // A dashboard choice abandons everything. An advance after a correct
        // placement does not - its feedback must not be cut.
        if (kind != LevelLoadKind.Advance) AbandonEverything($"level {current} requested ({kind})");

        if (state.Phase != SessionPhase.Trial)
        {
            Say($"level {current} ignored - phase is {state.Phase}, not Trial");
            return;
        }

        LevelSet set = state.ActiveSet;
        if (set == null)
        {
            Say($"level {current} ignored - no active LevelSet");
            return;
        }

        // Past the end of the protocol: the block is finished.
        if (current >= set.Count)
        {
            Say($"level {current} is past the end of {set.setName} ({set.Count}) - free play");
            BeginFreePlay();
            return;
        }

        if (kind == LevelLoadKind.ProtocolStart)
            SessionLogger.Instance?.LogEvent("protocol_start", set.setName, "", set.Count);

        if (_loadRoutine != null) StopCoroutine(_loadRoutine);
        _loadRoutine = StartCoroutine(LoadLevel(current));
    }

    private IEnumerator LoadLevel(int levelIndex)
    {
        Say($"loading level {levelIndex} in {levelSettleSeconds}s");
        yield return new WaitForSeconds(levelSettleSeconds);

        if (!state.TryGetCurrentSpec(out LevelSpec spec))
        {
            Say($"level {levelIndex} has no spec - aborting load");
            yield break;
        }

        Say($"level {levelIndex}: letter {spec.Letter}, colour {spec.Color}, mesh {spec.Mesh}");

        if (targetDisplay == null) Debug.LogWarning("[CubeQuest/Phase] No TargetDisplay assigned.", this);
        if (trials == null) Debug.LogWarning("[CubeQuest/Phase] No TrialRunner assigned.", this);

        targetDisplay?.Show(spec);

        // The protocol's trial instruction, once the target is up - the same
        // clip every trial; skipped when empty. Runs on every machine -
        // LoadLevel is driven by the synced level - so each plays it locally
        // and no Rpc is needed.
        PlayLevelStart(state.ActiveSet, levelIndex, spec);

        // Every trial starts with all conditions off; the dashboard turns them
        // back on. Server-gated so this fires once, not once per machine.
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
        {
            state.SetConditions(false, false, false);
            state.SetPartnerShown(false);
        }

        trials?.StartTrial(spec, levelIndex);
        Say($"level {levelIndex} handed to TrialRunner");
        _loadRoutine = null;
    }

    private void PlayLevelStart(LevelSet set, int levelIndex, LevelSpec spec)
    {
        // Level 1 of a protocol may have its own intro, and clips for the first
        // grab, the first colour change and the first shape change.
        bool first = set != null && levelIndex == 0;
        _grabClip = first ? set.FirstLevelGrabClip : null;
        _colorClip = first ? set.FirstLevelColorClip : null;
        _shapeClip = first ? set.FirstLevelShapeClip : null;

        AudioClip instruction = set != null ? set.InstructionFor(levelIndex) : null;

        if (taskSounds == null) taskSounds = FindFirstObjectByType<SoundStateMachine>(FindObjectsInactive.Include);
        if (taskSounds != null) taskSounds.PlayLevelStart(instruction);
        else if (instruction != null)
            Debug.LogWarning("[CubeQuest/Phase] No SoundStateMachine - trial instruction not played.", this);

        Say($"trial instruction {(instruction != null ? instruction.name : "-")}");
    }

    // Level 1's milestone clips: armed by PlayLevelStart, each played once. A
    // requirement is met once per trial. Interrupts: the action that met it
    // cuts any prompt that was playing anyway.
    private AudioClip _grabClip, _colorClip, _shapeClip;

    private void OnRequirementSatisfied(GuideStage requirement)
    {
        switch (requirement)
        {
            case GuideStage.Cube:
                PlayMilestone(ref _grabClip, "first-grab");
                break;
            case GuideStage.Color:
                PlayMilestone(ref _colorClip, "first-colour");
                break;
            case GuideStage.Shape:
                PlayMilestone(ref _shapeClip, "first-shape");
                break;
        }
    }

    private void PlayMilestone(ref AudioClip clip, string what)
    {
        if (clip == null) return;
        AudioClip play = clip;
        clip = null;
        CueAudio.InterruptProtected(play);   // finishes through hovers; NotLooking / a break replays it
        Say($"{what} clip {play.name}");
    }

    private void Say(string message)
    {
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Phase] {message}", this);
    }

    // ── testing ───────────────────────────────────────────────────────────
    // Drive the new path by hand before any caller is swapped over. The old
    // path only fires when GameManager.currentLevel changes, which these do
    // not touch - so the two never run at once.
    //
    // Play mode only: SessionState writes need the network to be up.
    // Right-click the component header to use these.

    [Header("Testing")]
    [Tooltip("Which protocol the test hooks below start. Temporary.")]
    [SerializeField] private LevelSet testSet;

    [ContextMenu("Test - begin trials")]
    private void TestBeginTrials()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[PhaseDirector] Play mode only.", this);
            return;
        }
        BeginTrials(testSet);
    }

    [ContextMenu("Test - advance a level")]
    private void TestAdvance()
    {
        if (!Application.isPlaying) return;
        AdvanceLevel();
    }

    [ContextMenu("Test - free play")]
    private void TestFreePlay()
    {
        if (!Application.isPlaying) return;
        BeginFreePlay();
    }

    // ── local effects ─────────────────────────────────────────────────────

    /// <summary>Was TutorialModeController.SetCubesGrabbable.</summary>
    public void SetCubesGrabbable(bool grabbable)
    {
        foreach (GameObject cube in allCubes)
        {
            if (cube == null) continue;

            foreach (HandGrabInteractable hg in cube.GetComponentsInChildren<HandGrabInteractable>(true))
                hg.enabled = grabbable;

            foreach (GrabInteractable g in cube.GetComponentsInChildren<GrabInteractable>(true))
                g.enabled = grabbable;
        }
    }

    // Entering free play is not a trial result, so it must not be logged as one.
    // The old FreePlayController called EndTrial(true) here, which wrote a
    // success event and reset the random-grab window every time.
    /// <summary>
    /// Whatever was running stops, on this machine, before anything new
    /// starts: the pending level load and advance, the trial and its ladder,
    /// every clip playing or waiting, and any tutorial timeline (which would
    /// otherwise hand over to its own practice set later). Every dashboard
    /// button lands here - S1 then S2 means S1 is gone.
    /// </summary>
    public void AbandonEverything(string why, bool stopAudio = true)
    {
        Say($"abandoning everything - {why}");
        LevelSet was = state != null ? state.ActiveSet : null;
        SessionLogger.Instance?.LogEvent("abandon", was != null ? was.setName : "", why);

        if (_loadRoutine != null) { StopCoroutine(_loadRoutine); _loadRoutine = null; }
        if (_advanceRoutine != null) { StopCoroutine(_advanceRoutine); _advanceRoutine = null; }

        AbandonCurrentTrial();
        cubeVisibility?.RestoreScenery();   // a RandomGrab break may have hidden it
        ShowAndHomeAllCubes();

        if (taskSounds == null) taskSounds = FindFirstObjectByType<SoundStateMachine>(FindObjectsInactive.Include);
        if (stopAudio)
        {
            taskSounds?.StopAudio();
            CueAudio.StopAllLocal();
        }

        FindFirstObjectByType<FirstTutorial>(FindObjectsInactive.Include)?.Stop();
        FindFirstObjectByType<SecondTutorial>(FindObjectsInactive.Include)?.Stop();
        FindFirstObjectByType<ThirdTutorial>(FindObjectsInactive.Include)?.Stop();

        // The part just left is on disk before the next one starts. The log
        // itself carries on - one file for the whole session.
        SessionLogger.Instance?.FlushNow();
    }

    // A switch mid-level (S1 -> S2, a trial -> a tutorial, ...) must not leave
    // cubes hidden: grabbing the target hides the other seven for the rest of
    // the trial, and a RandomGrab break hides them all. Every cube back on,
    // and - where this machine moves it - back at its home slot, unless it is
    // in a hand (it goes home when let go) or mid correct-placement jump.
    private void ShowAndHomeAllCubes()
    {
        if (cubeVisibility == null) cubeVisibility = FindFirstObjectByType<CubeLetterFilter>(FindObjectsInactive.Include);
        if (cubeVisibility == null) return;

        cubeVisibility.ShowAll();
        PracticeLayout.Restore();   // disks/pads a practice level had hidden

        foreach (SnapToPoint snap in cubeVisibility.GetComponentsInChildren<SnapToPoint>(true))
        {
            if (snap.isBeingControlled || snap.IsCelebrating) continue;
            if (!ParticipantMachine.Drives(snap.gameObject)) continue;

            snap.SendHome();
            Rigidbody rb = snap.GetComponent<Rigidbody>();
            if (rb != null && !rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        }
        Say("all cubes shown and sent home");
    }

    private void AbandonCurrentTrial()
    {
        if (trials == null) return;

        trials.AbandonTrial();
        trials.ResetAllBlocks();
    }
}