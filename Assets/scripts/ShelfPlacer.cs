using UnityEngine;

/// <summary>
/// Puts the shelves in front of the participant: the top shelf level with
/// their eyes, its front edge distanceCm in front of them, square to where
/// they are looking.
///
/// It moves the CAMERA RIG, not the shelves. The shelves, disks, pads, slot,
/// cubes and dashboard stay where the scene has them, so everything that
/// works in world directions (the guide hand's offsets, the tutorials' hit
/// directions, the cubes' home rotations) is untouched. Only yaw and position
/// change; the rig is kept level.
///
/// Placed on the participant's machine (ParticipantMachine: the client once a
/// second player joins; the host when alone). That machine then shares its rig
/// pose, and every other machine - the researcher's headset - takes the same
/// one, so both are in one virtual room. For that room to sit in the same
/// real place for both, the two headsets' tracking must share an origin
/// (started/recentred from the same spot, or a shared spatial anchor).
///
/// Called when the session starts (LobbyManager's Enter) and from the context
/// menu / any button wired to PlaceForParticipant (re-place mid-session).
/// If the scene has none, one is created at load.
/// </summary>
public class ShelfPlacer : MonoBehaviour
{
    [Tooltip("Horizontal distance from the participant's eyes to the front edge of the top shelf.")]
    [SerializeField, Min(0f)] float distanceCm = 50f;

    [Tooltip("Top shelf height relative to the eyes: 0 = exactly level, positive = above.")]
    [SerializeField] float topShelfAboveEyesCm = 0f;

    [Tooltip("The shelf whose top surface goes level with the eyes. Blank = the highest of shelf1, shelf2, shelf3.")]
    [SerializeField] Transform topShelf;

    [Tooltip("The direction, in the scene, from where the participant stands toward the shelves. " +
             "The scene is laid out facing +Z.")]
    [SerializeField] Vector3 shelvesFacing = Vector3.forward;

    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] string debugLastPlacement = "-";

    static readonly string[] ShelfNames = { "shelf1", "shelf2", "shelf3" };

    static ShelfPlacer _instance;

    public static ShelfPlacer Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<ShelfPlacer>(FindObjectsInactive.Include);
            if (_instance == null) _instance = new GameObject("ShelfPlacer (auto)").AddComponent<ShelfPlacer>();
            return _instance;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists() => _ = Instance;

    public float DistanceCm { get => distanceCm; set => distanceCm = Mathf.Max(0f, value); }

    void Awake()
    {
        if (_instance == null) _instance = this;
    }

    void OnEnable() => CQSessionState.RigPoseShared += OnRigPoseShared;
    void OnDisable() => CQSessionState.RigPoseShared -= OnRigPoseShared;

    /// <summary>
    /// On the participant's machine only: place its rig in front of the
    /// shelves and share the pose. Does nothing on the researcher's machine,
    /// which takes the shared pose instead.
    /// </summary>
    [ContextMenu("Place shelves for participant")]
    public void PlaceForParticipant()
    {
        if (!ParticipantMachine.IsThisOne()) return;

        OVRCameraRig rig = FindFirstObjectByType<OVRCameraRig>();
        Transform head = rig != null ? rig.centerEyeAnchor : null;
        Bounds shelf;
        if (head == null || !TryTopShelfBounds(out shelf))
        {
            Debug.LogWarning("[CubeQuest/Shelves] cannot place - " +
                             (head == null ? "no OVRCameraRig / CenterEyeAnchor" : "no top shelf found"), this);
            return;
        }

        Transform r = rig.transform;
        Vector3 fwd = Flat(shelvesFacing, Vector3.forward);

        // Level the rig first (keep its yaw), so the head is read after it.
        r.rotation = Quaternion.Euler(0f, r.eulerAngles.y, 0f);

        Vector3 headPos = head.position;
        Vector3 look = Flat(head.forward, fwd);

        // Where the eyes should be: in front of the middle of the top shelf's
        // front edge, distanceCm back from it, level with its top surface.
        float halfDepth = Vector3.Dot(shelf.extents, new Vector3(Mathf.Abs(fwd.x), Mathf.Abs(fwd.y), Mathf.Abs(fwd.z)));
        Vector3 frontEdge = shelf.center - fwd * halfDepth;
        Vector3 eyes = frontEdge - fwd * (distanceCm / 100f);
        eyes.y = shelf.max.y - topShelfAboveEyesCm / 100f;

        // Turn the rig about the vertical so the participant's gaze faces the
        // shelves, then shift it so the eyes land on that spot.
        Quaternion turn = Quaternion.Euler(0f, Vector3.SignedAngle(look, fwd, Vector3.up), 0f);
        r.rotation = turn * r.rotation;
        r.position = eyes + turn * (r.position - headPos);

        debugLastPlacement = $"eyes at {eyes:F2}, top shelf {shelf.max.y:F2} m, {distanceCm:F0} cm away";
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Shelves] placed for participant - {debugLastPlacement}", this);
        SessionLogger.Instance?.LogEvent("shelves_placed", "participant", debugLastPlacement, distanceCm);

        CQSessionState.Instance?.ShareRigPose(r.position, r.rotation);
    }

    // The researcher's headset: the participant has placed; take the same rig pose.
    void OnRigPoseShared(Vector3 position, Quaternion rotation)
    {
        if (ParticipantMachine.IsThisOne()) return;
        OVRCameraRig rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null) return;

        rig.transform.SetPositionAndRotation(position, rotation);
        debugLastPlacement = $"rig pose from the participant: {position:F2}";
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Shelves] {debugLastPlacement}", this);
    }

    bool TryTopShelfBounds(out Bounds bounds)
    {
        bounds = default;
        Transform shelfT = topShelf;
        if (shelfT == null)
        {
            float best = float.NegativeInfinity;
            foreach (string n in ShelfNames)
            {
                GameObject go = GameObject.Find(n);
                if (go == null || !TryBounds(go.transform, out Bounds b)) continue;
                if (b.max.y > best) { best = b.max.y; shelfT = go.transform; }
            }
        }
        return shelfT != null && TryBounds(shelfT, out bounds);
    }

    // The shelf board itself - its own mesh if it has one, not the slots and
    // cubes parented under it. From the mesh, not the renderer: on the
    // participant's headset the lobby keeps the renderers switched off.
    static bool TryBounds(Transform t, out Bounds bounds)
    {
        MeshFilter own = t.GetComponent<MeshFilter>();
        if (own != null && own.sharedMesh != null) { bounds = WorldBounds(own); return true; }

        bounds = default;
        bool any = false;
        foreach (MeshFilter mf in t.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null) continue;
            Bounds b = WorldBounds(mf);
            if (!any) { bounds = b; any = true; }
            else bounds.Encapsulate(b);
        }
        return any;
    }

    static Bounds WorldBounds(MeshFilter mf)
    {
        Bounds local = mf.sharedMesh.bounds;
        Matrix4x4 m = mf.transform.localToWorldMatrix;
        Bounds world = new Bounds(m.MultiplyPoint3x4(local.center), Vector3.zero);
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = local.center + Vector3.Scale(local.extents,
                new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            world.Encapsulate(m.MultiplyPoint3x4(corner));
        }
        return world;
    }

    static Vector3 Flat(Vector3 v, Vector3 fallback)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-6f ? v.normalized : fallback;
    }
}
