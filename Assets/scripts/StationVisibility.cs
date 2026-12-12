using UnityEngine;

/// <summary>
/// Shows or hides the two task stations: the colour station (colour panel and
/// disks) and the shape station (shape panel and pads).
///
/// Trials: decided by the protocol's contents, so a new LevelSet needs no
/// wiring. Any level with a colour other than grey shows the colour station;
/// any level with a mesh other than cube shows the shape station. With the
/// current sets: P1 neither, P2 colour, P3 both.
///
/// Tutorials call ShowStations themselves (Tut1 neither, Tut2 colour,
/// Tut3 both).
///
/// Reacts to PhaseChanged as well as LevelSetChanged, because restarting the
/// same set (or starting it after a tutorial hid things) changes no set index
/// and so raises no LevelSetChanged. Both events fire on every machine.
///
/// Object references left blank are taken from SecondTutorial (disks, colour
/// panel) and ThirdTutorial (pads, shape panel). If the scene has no
/// StationVisibility at all, one is created at load.
/// </summary>
public class StationVisibility : MonoBehaviour
{
    [Header("colour station - blank = taken from SecondTutorial")]
    [SerializeField] GameObject[] colourStation;

    [Header("shape station - blank = taken from ThirdTutorial")]
    [SerializeField] GameObject[] shapeStation;

    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] bool debugColourShown;
    [SerializeField] bool debugShapeShown;

    CQSessionState _subscribed;

    static StationVisibility _instance;

    /// <summary>The scene's instance, created if missing.</summary>
    public static StationVisibility Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<StationVisibility>();
            if (_instance == null)
                _instance = new GameObject("StationVisibility (auto)").AddComponent<StationVisibility>();
            return _instance;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists() => _ = Instance;

    void Awake()
    {
        if (_instance == null) _instance = this;
        ResolveReferences();
    }

    void OnDisable() => Unsubscribe();

    // CQSessionState.Instance is set in its Awake, which may come later.
    void Update() => Subscribe();

    void Subscribe()
    {
        CQSessionState state = CQSessionState.Instance;
        if (state == null || state == _subscribed) return;

        Unsubscribe();
        state.PhaseChanged += OnPhaseChanged;
        state.LevelSetChanged += ApplyFromActiveSet;
        _subscribed = state;
    }

    void Unsubscribe()
    {
        if (_subscribed == null) return;
        _subscribed.PhaseChanged -= OnPhaseChanged;
        _subscribed.LevelSetChanged -= ApplyFromActiveSet;
        _subscribed = null;
    }

    void OnPhaseChanged(SessionPhase previous, SessionPhase current)
    {
        if (current == SessionPhase.Trial) ApplyFromActiveSet();
    }

    void ApplyFromActiveSet()
    {
        CQSessionState state = CQSessionState.Instance;
        if (state == null || state.Phase != SessionPhase.Trial) return;

        LevelSet set = state.ActiveSet;
        if (set == null) return;   // the set index syncs separately; LevelSetChanged retries

        bool colour = false, shape = false;
        for (int i = 0; i < set.Count; i++)
        {
            if (set[i].Color != TaskRules.NeutralColor) colour = true;
            if (set[i].Mesh != TaskRules.NeutralMesh) shape = true;
        }

        ShowStations(colour, shape, set.setName);
    }

    /// <summary>Show or hide each station. Tutorials call this from Play().</summary>
    public void ShowStations(bool colour, bool shape, string reason = "")
    {
        ResolveReferences();
        SetAll(colourStation, colour);
        SetAll(shapeStation, shape);

        debugColourShown = colour;
        debugShapeShown = shape;

        // A practice level hides some of the disks/pads just shown.
        PracticeLayout.Reapply();

        if (verboseLogging)
            CubeQuestDebug.Log($"[CubeQuest/Stations] colour {(colour ? "shown" : "hidden")}, " +
                      $"shape {(shape ? "shown" : "hidden")} ({reason})", this);
    }

    static void SetAll(GameObject[] objects, bool active)
    {
        if (objects == null) return;
        foreach (GameObject go in objects)
        {
            if (go == null) continue;
            // Hidden as a whole station: it is this script's again, and a
            // later PracticeLayout.Restore must not switch it back on.
            if (!active) PracticeLayout.Forget(go);
            if (go.activeSelf != active) go.SetActive(active);
        }
    }

    void ResolveReferences()
    {
        if (IsEmpty(colourStation))
        {
            SecondTutorial t2 = FindFirstObjectByType<SecondTutorial>(FindObjectsInactive.Include);
            if (t2 != null)
                colourStation = new[] { Go(t2.colorPanel), Go(t2.redDisk), Go(t2.blueDisk), Go(t2.greenDisk) };
        }

        if (IsEmpty(shapeStation))
        {
            ThirdTutorial t3 = FindFirstObjectByType<ThirdTutorial>(FindObjectsInactive.Include);
            if (t3 != null)
                shapeStation = new[] { Go(t3.shapePanel), Go(t3.sphereShape), Go(t3.cylinderShape) };
        }
    }

    static GameObject Go(Transform t) => t != null ? t.gameObject : null;

    static bool IsEmpty(GameObject[] objects)
    {
        if (objects == null) return true;
        foreach (GameObject go in objects) if (go != null) return false;
        return true;
    }
}
