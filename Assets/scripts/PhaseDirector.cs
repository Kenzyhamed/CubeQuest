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

        if (state == null)
        {
            Debug.LogError("[CubeQuest/Phase] No SessionState - PhaseDirector will " +
                           "never react to anything. Assign it in the Inspector.", this);
            return;
        }

        state.PhaseChanged += OnPhaseChanged;
        state.LevelChanged += OnLevelChanged;
        Say("subscribed to SessionState");
    }

    private void OnDisable()
    {
        if (state == null) return;

        state.PhaseChanged -= OnPhaseChanged;
        state.LevelChanged -= OnLevelChanged;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ── transitions: the only entry points ────────────────────────────────

    public void BeginLobby()
    {
        state.SetConditions(false, false, false);
        state.SetPhase(SessionPhase.Lobby);
    }

    /// <summary>Called by each tutorial's Play(), before its timeline starts.</summary>
    public void BeginTutorial()
    {
        state.SetConditions(false, false, false);
        state.SetPhase(SessionPhase.Tutorial);
    }

    public void BeginFreePlay()
    {
        state.SetConditions(false, false, false);
        state.SetPhase(SessionPhase.FreePlay);
    }

    /// <summary>Load a protocol and start it at level 0.</summary>
    public void BeginTrials(int setIndex)
    {
        state.SetConditions(false, false, false);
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

        if (set.startCue != null)
            AudioSource.PlayClipAtPoint(set.startCue, transform.position);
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
        BeginTrials(index);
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
        state.SetLevel(levelIndex);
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

    // ── reacting to state ─────────────────────────────────────────────────
    // These run on EVERY machine, because the NetworkVariable change fires on
    // both. That is the point: no second Rpc to apply local effects.

    private void OnPhaseChanged(SessionPhase previous, SessionPhase current)
    {
        Say($"phase {previous} -> {current}");

        switch (current)
        {
            case SessionPhase.Lobby:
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
                AbandonCurrentTrial();
                break;

            case SessionPhase.Trial:
                SetCubesGrabbable(true);
                break;
        }
    }

    private void OnLevelChanged(int previous, int current)
    {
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

        // Every trial starts with all conditions off; the dashboard turns them
        // back on. Server-gated so this fires once, not once per machine.
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
            state.SetConditions(false, false, false);

        trials?.StartTrial(spec, levelIndex);
        Say($"level {levelIndex} handed to TrialRunner");
        _loadRoutine = null;
    }

    private void Say(string message)
    {
        if (verboseLogging) Debug.Log($"[CubeQuest/Phase] {message}", this);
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
    private void AbandonCurrentTrial()
    {
        if (trials == null) return;

        trials.AbandonTrial();
        trials.ResetAllBlocks();
    }
}