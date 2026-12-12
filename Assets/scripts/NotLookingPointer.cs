using Unity.Netcode;
using UnityEngine;

/// <summary>
/// NotLooking's only response (engine spec section 3, "Not looking pre-empts
/// the ladder"): a pointing hand, shown while ProgressGate.NotLookingHandShown -
/// 5s into looking away, cleared the moment the head comes back.
///
/// Head-relative, not world-anchored: a cue at the shelves is invisible to
/// someone facing away. Placed distance (50-70cm) in front of the head and a
/// little below the eye line so it does not cover what they are looking at,
/// and oriented along head -> shelf-volume centre, recomputed every frame so
/// it keeps pointing as they turn. Position and rotation follow smoothly; a
/// rigidly head-locked object is uncomfortable to wear.
///
/// The hand: assign one, or leave blank and a copy of the Condition B arm
/// guide's hand is made at start (its guide, networking and colliders
/// stripped), so the same model points here. The model's own pointing axis is
/// not known to this code: if the finger does not point at the shelves, set
/// Model Rotation Offset (the Scene view gizmo draws the intended direction).
///
/// Presenter only, and local: shown on the participant's machine only.
/// </summary>
[DefaultExecutionOrder(40)]   // after ProgressGate (20), so this frame's verdict is read
public class NotLookingPointer : MonoBehaviour
{
    [Header("references - blank = found in the scene")]
    [SerializeField] ProgressGate gate;
    [SerializeField] ParticipantStateTracker tracker;

    [Header("hand")]
    [Tooltip("The hand to show. Blank = a copy of the arm guide's hand. Do not " +
             "assign the arm guide itself - B1/B2 would fight over it.")]
    [SerializeField] GameObject hand;

    [Tooltip("Blank = the first Animator on the hand.")]
    [SerializeField] Animator handAnimator;

    [SerializeField] string pointingParameter = "isPointing";

    [Tooltip("Rotation applied on top of 'look along head -> shelves', to line " +
             "the model's finger up with that direction. The arm-guide hand points " +
             "along its local -Z, hence the 180 about Y.")]
    [SerializeField] Vector3 modelRotationOffset = new Vector3(0f, 180f, 0f);

    [Header("placement")]
    [Tooltip("Metres in front of the head. The spec asks for 0.5-0.7.")]
    [SerializeField, Range(0.5f, 0.7f)] float distance = 0.6f;

    [Tooltip("Metres below the eye line, so it does not cover what they look at.")]
    [SerializeField] float belowEyeLine = 0.12f;

    [Tooltip("Follow speed. Higher = tighter to the head; lower = floatier.")]
    [SerializeField] float followSharpness = 6f;

    [SerializeField] ParticipantMachine.Mode showOn = ParticipantMachine.Mode.Auto;

    bool _shown;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists()
    {
        if (FindFirstObjectByType<NotLookingPointer>(FindObjectsInactive.Include) == null)
            new GameObject("NotLookingPointer (auto)").AddComponent<NotLookingPointer>();
    }

    void Start()
    {
        if (hand == null) hand = CopyArmGuideHand();
        if (hand != null)
        {
            if (handAnimator == null) handAnimator = hand.GetComponentInChildren<Animator>(true);
            hand.SetActive(false);
        }
        else
        {
            Debug.LogWarning("[CubeQuest/NotLooking] No hand to show: assign one, or add " +
                             "an ArmGuideCubeToItsSlot to copy.", this);
        }
    }

    void LateUpdate()
    {
        if (gate == null) gate = FindFirstObjectByType<ProgressGate>();
        if (tracker == null) tracker = FindFirstObjectByType<ParticipantStateTracker>();

        Transform head = tracker != null && tracker.Head != null ? tracker.Head
                       : Camera.main != null ? Camera.main.transform : null;

        bool want = hand != null && head != null && gate != null &&
                    gate.NotLookingHandShown && ParticipantMachine.IsThisOne(showOn);

        if (want != _shown)
        {
            _shown = want;
            if (hand != null) hand.SetActive(want);
            if (want) Place(head, snap: true);
            CubeQuestDebug.Log($"[CubeQuest/NotLooking] pointing hand {(want ? "shown" : "cleared")}", this);
        }

        if (!_shown) return;

        Place(head, snap: false);

        // Re-asserted every frame: an Animator drops its parameters when its
        // object is disabled, which is how this hand is hidden.
        if (handAnimator != null && handAnimator.isActiveAndEnabled)
            handAnimator.SetBool(pointingParameter, true);
    }

    void OnDisable()
    {
        if (hand != null) hand.SetActive(false);
        _shown = false;
    }

    // ── placement ─────────────────────────────────────────────────────────

    void Place(Transform head, bool snap)
    {
        Vector3 targetPos = head.position + head.forward * distance + Vector3.down * belowEyeLine;

        // Along head -> shelf centre. No shelf volume: straight ahead, which
        // is useless but visible, and the warning below says why.
        Vector3? centre = tracker != null ? tracker.ShelfCentre : null;
        Vector3 dir = centre.HasValue ? centre.Value - head.position : head.forward;
        if (dir.sqrMagnitude < 1e-6f) dir = head.forward;

        Vector3 up = Mathf.Abs(Vector3.Dot(dir.normalized, Vector3.up)) > 0.98f ? head.up : Vector3.up;
        Quaternion targetRot = Quaternion.LookRotation(dir, up) * Quaternion.Euler(modelRotationOffset);

        Transform t = hand.transform;
        if (snap)
        {
            t.SetPositionAndRotation(targetPos, targetRot);
            if (!centre.HasValue)
                Debug.LogWarning("[CubeQuest/NotLooking] No shelf volume on ParticipantStateTracker - " +
                                 "the hand cannot point at the shelves.", this);
            return;
        }

        // Frame-rate independent exponential follow.
        float k = 1f - Mathf.Exp(-followSharpness * Time.deltaTime);
        t.SetPositionAndRotation(Vector3.Lerp(t.position, targetPos, k),
                                 Quaternion.Slerp(t.rotation, targetRot, k));
    }

    // ── default hand ──────────────────────────────────────────────────────

    // A visual-only copy of the B1/B2 hand, made at scene start while nothing
    // is showing. Copied with its parent so it keeps the same world scale,
    // then detached so it can follow the head.
    GameObject CopyArmGuideHand()
    {
        ArmGuideCubeToItsSlot guide = FindFirstObjectByType<ArmGuideCubeToItsSlot>(FindObjectsInactive.Include);
        if (guide == null) return null;

        GameObject copy = Instantiate(guide.gameObject, guide.transform.parent);
        copy.name = "NotLookingHand";
        copy.transform.SetParent(null, worldPositionStays: true);

        // Not a second arm guide, not networked, not something to grab or bump.
        foreach (ArmGuideCubeToItsSlot g in copy.GetComponentsInChildren<ArmGuideCubeToItsSlot>(true)) DestroyImmediate(g);
        foreach (NetworkBehaviour nb in copy.GetComponentsInChildren<NetworkBehaviour>(true)) DestroyImmediate(nb);
        foreach (NetworkObject no in copy.GetComponentsInChildren<NetworkObject>(true)) DestroyImmediate(no);
        foreach (Collider c in copy.GetComponentsInChildren<Collider>(true)) c.enabled = false;

        // The arm guide hides its renderers rather than its object; the copy
        // is hidden by SetActive, so its renderers must be on.
        foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true)) r.enabled = true;

        return copy;
    }

    void OnDrawGizmosSelected()
    {
        if (tracker == null || tracker.Head == null || !tracker.ShelfCentre.HasValue) return;
        Transform head = tracker.Head;
        Vector3 at = head.position + head.forward * distance + Vector3.down * belowEyeLine;
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(at, 0.03f);
        Gizmos.DrawRay(at, (tracker.ShelfCentre.Value - head.position).normalized * 0.2f);
    }
}
