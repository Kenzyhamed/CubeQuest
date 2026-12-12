using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Single-player mode: when only one person is in the game, nobody is there
/// to work the dashboard, so this runs the whole session by itself:
///
///   T1 -> S1 -> T2 -> S2 -> T3 -> S3
///
/// It starts once the player presses Enter in the lobby. Each step begins
/// when the previous one has finished - a tutorial is finished when its
/// practice set has run out, a protocol when its last level is done (both
/// end in free play) - after pauseBetweenStepsSeconds, so the last feedback
/// is heard.
///
/// While the game is single player the dashboard and the in-headset log are
/// hidden (RoleManager asks HidesResearcherUI). If a second person joins, the
/// automation stops where it is and the dashboard comes back for the host.
///
/// "Single player": not networked, or the host with no client connected.
/// Runs on that machine only. If the scene has none of these, one is created
/// at load.
/// </summary>
public class SoloSessionRunner : MonoBehaviour
{
    public enum Step { T1, S1, T2, S2, T3, S3 }

    [Tooltip("Off: single player behaves like the host - dashboard and log shown, nothing automated.")]
    [SerializeField] bool soloModeEnabled = true;

    [SerializeField] Step[] order = { Step.T1, Step.S1, Step.T2, Step.S2, Step.T3, Step.S3 };

    [Tooltip("Pause after a step finishes before the next one starts, so its last feedback plays out.")]
    [SerializeField, Min(0f)] float pauseBetweenStepsSeconds = 3f;

    [Tooltip("Pause after Enter before the first step.")]
    [SerializeField, Min(0f)] float pauseBeforeFirstStepSeconds = 2f;

    [Tooltip("After S3, start again from the first step.")]
    [SerializeField] bool loop = false;

    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] string debugStatus = "-";

    // TEMP, for testing: true = solo mode is off whatever the Inspector says -
    // dashboard and log shown, nothing automated. Set back to false for real sessions.
    static readonly bool ForceOffForTesting = false;

    static SoloSessionRunner _instance;

    /// <summary>True while the game is single player and solo mode is on: no dashboard, no log.</summary>
    public static bool HidesResearcherUI => !ForceOffForTesting && _instance != null && _instance.soloModeEnabled && IsSinglePlayer();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists()
    {
        if (FindFirstObjectByType<SoloSessionRunner>(FindObjectsInactive.Include) == null)
            new GameObject("SoloSessionRunner (auto)").AddComponent<SoloSessionRunner>();
    }

    int _stepIndex = -1;          // index into order; -1 = not started
    bool _stepRunning;
    Coroutine _flow;
    bool _lastHides;
    CQSessionState _subscribed;

    void Awake()
    {
        if (_instance == null) _instance = this;
    }

    void OnDestroy()
    {
        if (_instance == this) _instance = null;
        if (_subscribed != null) _subscribed.PhaseChanged -= OnPhaseChanged;
    }

    static bool IsSinglePlayer()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening) return true;
        return nm.IsServer && nm.ConnectedClientsIds.Count <= 1;
    }

    void Update()
    {
        // Researcher UI follows single player on/off (someone joining or leaving).
        bool hides = HidesResearcherUI;
        if (hides != _lastHides)
        {
            _lastHides = hides;
            RoleManager.RefreshAll();
        }

        CQSessionState state = CQSessionState.Instance;
        if (state != null && state != _subscribed)
        {
            if (_subscribed != null) _subscribed.PhaseChanged -= OnPhaseChanged;
            state.PhaseChanged += OnPhaseChanged;
            _subscribed = state;
        }

        // A second person joined mid-run: hand the session back to the dashboard.
        if (_stepIndex >= 0 && !hides) Stop("a second player joined - the dashboard takes over");
    }

    void OnPhaseChanged(SessionPhase previous, SessionPhase current)
    {
        if (!HidesResearcherUI) return;
        CQSessionState state = CQSessionState.Instance;

        // Enter pressed in the lobby: begin.
        if (previous == SessionPhase.Lobby && current != SessionPhase.Lobby && _stepIndex < 0)
        {
            _stepIndex = 0;
            Say("single player - starting the automatic session");
            SessionLogger.Instance?.LogEvent("solo_flow", "start", string.Join(" ", order));
            StartNext(pauseBeforeFirstStepSeconds);
            return;
        }

        // A set ran out and the game dropped into free play: is that the end of this step?
        if (current == SessionPhase.FreePlay && _stepRunning && StepFinished(state))
        {
            _stepRunning = false;
            Step done = order[_stepIndex];
            Say($"{done} finished");
            SessionLogger.Instance?.LogEvent("solo_flow", "step_done", done.ToString(), _stepIndex + 1);

            _stepIndex++;
            if (_stepIndex >= order.Length)
            {
                if (!loop)
                {
                    Say("all steps done");
                    SessionLogger.Instance?.LogEvent("solo_flow", "finished", "", order.Length);
                    debugStatus = "finished";
                    return;
                }
                _stepIndex = 0;
            }
            StartNext(pauseBetweenStepsSeconds);
        }
    }

    // T steps end when their practice set (a TutorialLevelSet) has run out;
    // S steps when their protocol has. Free play for any other reason (the
    // tutorial demo has not handed over yet, say) is not the end.
    bool StepFinished(CQSessionState state)
    {
        if (state == null || state.ActiveSet == null) return false;
        if (state.LevelIndex < state.ActiveSet.Count) return false;

        bool tutorialStep = order[_stepIndex] == Step.T1 || order[_stepIndex] == Step.T2 || order[_stepIndex] == Step.T3;
        return tutorialStep == (state.ActiveSet is TutorialLevelSet);
    }

    void StartNext(float delay)
    {
        if (_flow != null) StopCoroutine(_flow);
        _flow = StartCoroutine(StartAfter(delay));
    }

    IEnumerator StartAfter(float delay)
    {
        Step step = order[_stepIndex];
        debugStatus = $"{step} in {delay:F0}s";
        yield return new WaitForSeconds(delay);
        _flow = null;
        if (!HidesResearcherUI) yield break;

        AdminDashboardController dash = FindFirstObjectByType<AdminDashboardController>(FindObjectsInactive.Include);
        if (dash == null)
        {
            Debug.LogWarning("[CubeQuest/Solo] no dashboard controller in the scene - cannot start steps.", this);
            yield break;
        }

        // The same calls the dashboard buttons make (the dashboard itself is hidden).
        switch (step)
        {
            case Step.T1: dash.StartT1(); break;
            case Step.T2: dash.StartT2(); break;
            case Step.T3: dash.StartT3(); break;
            case Step.S1: dash.StartS1(); break;
            case Step.S2: dash.StartS2(); break;
            case Step.S3: dash.StartS3(); break;
        }

        _stepRunning = true;
        debugStatus = $"running {step} ({_stepIndex + 1}/{order.Length})";
        Say($"starting {step}");
        SessionLogger.Instance?.LogEvent("solo_flow", "step_start", step.ToString(), _stepIndex + 1);
    }

    void Stop(string why)
    {
        if (_flow != null) { StopCoroutine(_flow); _flow = null; }
        _stepIndex = -1;
        _stepRunning = false;
        debugStatus = "stopped";
        Say($"stopped - {why}");
        SessionLogger.Instance?.LogEvent("solo_flow", "stopped", why);
    }

    void Say(string message)
    {
        debugStatus = message;
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Solo] {message}", this);
    }
}
