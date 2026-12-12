using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The lobby is in the same place as the shelves. While the session is in the
/// Lobby phase, the participant's headset (a connected client) does not see
/// the shelves, the colour and shape stations or the cubes; the researcher's
/// host always does. They appear for the participant as soon as the phase
/// leaves Lobby (Enter -> free play, a tutorial, a trial).
///
/// Hides by switching RENDERERS (and canvases) off, never the GameObjects:
/// StationVisibility, the RandomGrab break and CubeLetterFilter own the
/// GameObjects' active state, and this must not fight them. Only what this
/// switched off is switched back on, so anything hidden for another reason
/// stays hidden.
///
/// Polled, not event-driven: a client joining in the lobby receives the
/// phase's initial value (Lobby), which raises no change event.
///
/// Objects left blank are found by name (shelf1, shelf2, shelf3, ColorStuff,
/// ShapeStuff, Cubes), inactive ones included. If the scene has none of
/// these components, one is created at load.
/// </summary>
public class LobbySceneryHider : MonoBehaviour
{
    [Tooltip("Hidden on the participant's headset during the lobby. Empty: the objects " +
             "named shelf1, shelf2, shelf3, ColorStuff, ShapeStuff and Cubes.")]
    [SerializeField] GameObject[] hiddenInLobby = new GameObject[0];

    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] bool debugHidden;

    static readonly string[] DefaultNames = { "shelf1", "shelf2", "shelf3", "ColorStuff", "ShapeStuff", "Cubes" };

    readonly List<Renderer> _hiddenRenderers = new List<Renderer>();
    readonly List<Canvas> _hiddenCanvases = new List<Canvas>();
    GameObject[] _targets;
    bool _hidden;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists()
    {
        if (FindFirstObjectByType<LobbySceneryHider>(FindObjectsInactive.Include) == null)
            new GameObject("LobbySceneryHider (auto)").AddComponent<LobbySceneryHider>();
    }

    void Awake() => ResolveTargets();

    void OnDisable() => SetHidden(false);

    void Update() => SetHidden(ShouldHide());

    /// <summary>A connected client - the participant - while the phase is Lobby.</summary>
    static bool ShouldHide()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || nm.IsServer) return false;   // host or offline: always shown

        CQSessionState state = CQSessionState.Instance;
        return state != null && state.IsSpawned && state.Phase == SessionPhase.Lobby;
    }

    void SetHidden(bool hide)
    {
        if (hide == _hidden) return;
        _hidden = hide;
        debugHidden = hide;

        if (hide)
        {
            if (_targets == null || _targets.Length == 0) ResolveTargets();
            _hiddenRenderers.Clear();
            _hiddenCanvases.Clear();
            foreach (GameObject go in _targets)
            {
                if (go == null) continue;
                foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                    if (r.enabled) { r.enabled = false; _hiddenRenderers.Add(r); }
                foreach (Canvas c in go.GetComponentsInChildren<Canvas>(true))
                    if (c.enabled) { c.enabled = false; _hiddenCanvases.Add(c); }
            }
        }
        else
        {
            foreach (Renderer r in _hiddenRenderers) if (r != null) r.enabled = true;
            foreach (Canvas c in _hiddenCanvases) if (c != null) c.enabled = true;
            _hiddenRenderers.Clear();
            _hiddenCanvases.Clear();
        }

        if (verboseLogging)
            CubeQuestDebug.Log($"[CubeQuest/Lobby] shelves {(hide ? "hidden on the participant's headset (lobby)" : "shown")}", this);
    }

    void ResolveTargets()
    {
        var list = new List<GameObject>();
        foreach (GameObject go in hiddenInLobby) if (go != null) list.Add(go);

        if (list.Count == 0)
        {
            // By name, inactive included - a station may be switched off right now.
            var wanted = new HashSet<string>(DefaultNames);
            foreach (Transform t in FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (wanted.Contains(t.name) && t.gameObject.scene.IsValid()) list.Add(t.gameObject);

            if (list.Count == 0)
                Debug.LogWarning("[CubeQuest/Lobby] nothing to hide in the lobby - assign Hidden In Lobby.", this);
        }
        _targets = list.ToArray();
    }
}
