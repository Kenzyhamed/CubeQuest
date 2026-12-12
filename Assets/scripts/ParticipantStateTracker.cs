using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The sensing layer of the intervention engine. Turns raw head and hand
/// tracking into the four numbers the engine decides on, and nothing else.
///
/// Deliberately knows nothing about interventions, audio, conditions or the
/// behavior graph. Everything downstream reads these properties; this class
/// never calls anything. That separation is what lets you tune the engine
/// without touching sensing, and lets you log the numbers whether or not any
/// intervention logic is running.
///
/// Distance and speed come from ONE hand - HandSelector.ActiveHand - so both
/// numbers describe the same hand. Per-hand values are exposed alongside for
/// logging; nothing decides on them.
///
/// Attach to the player rig, with a HandSelector on the same object. Assign
/// the rig transforms and a shelf volume.
/// </summary>
public class ParticipantStateTracker : MonoBehaviour
{
    [Header("tracking references")]
    [Tooltip("CenterEyeAnchor on the OVR camera rig.")]
    [SerializeField] Transform head;

    [Tooltip("Palm or wrist transform, not a fingertip - fingertips are noisier and " +
             "the Meta XR SDK v81 hand skeleton maps Hand_IndexTip to the ring tip.")]
    [SerializeField] Transform leftHand;
    [SerializeField] Transform rightHand;

    [Tooltip("Left blank, taken from this GameObject. Without one, distance and " +
             "speed fall back to the old nearer-hand / faster-hand mix.")]
    [SerializeField] HandSelector handSelector;

    [Header("shelf volume")]
    [Tooltip("A BoxCollider (trigger, on its own layer, no physics interaction) " +
             "covering both shelves. Distance is measured to its nearest surface, " +
             "so one volume handles both shelves without needing two anchors. " +
             "Collider.ClosestPoint does not work on non-convex MeshColliders.")]
    [SerializeField] Collider shelfVolume;

    [Header("tuning")]
    [Tooltip("0 = frozen, 1 = no smoothing. Hand speed is jittery raw; this is a " +
             "per-frame lerp factor, so retune if you change target framerate.")]
    [SerializeField, Range(0.01f, 1f)] float speedSmoothing = 0.2f;

    [Tooltip("Rolling window for counting cube releases. Drives random-grab detection: " +
             "Release Count (Intervention Ladder) releases inside this many seconds.")]
    [SerializeField] float grabWindowSeconds = 7f;

    [Header("status (read only)")]
    [SerializeField] string debugActiveHand = "-";
    [SerializeField] string debugHolding = "-";
    [SerializeField] float debugActiveDistCm;
    [SerializeField] float debugActiveSpeedCms;
    [SerializeField] float debugLeftDistCm;
    [SerializeField] float debugRightDistCm;
    [SerializeField] float debugLeftSpeedCms;
    [SerializeField] float debugRightSpeedCms;

    public Transform LeftHand => leftHand;
    public Transform RightHand => rightHand;

    /// <summary>The hand every decision number is computed from. Null without a HandSelector.</summary>
    public Transform ActiveHand => handSelector != null ? handSelector.ActiveHand : null;
    public bool ActiveHandIsLeft => handSelector != null && handSelector.IsLeft;

    // ── holding ──────────────────────────────────────────────────────────────

    /// <summary>True while any cube is grabbed. Holding a cube is working, not hovering.</summary>
    public bool IsHolding => _heldBy.Count > 0;

    /// <summary>True if this object is (part of) a cube that is in a hand right now.</summary>
    public bool IsHeld(Transform t)
    {
        if (t == null) return false;
        foreach (Transform cube in _heldBy.Keys)
            if (cube != null && (cube == t || t.IsChildOf(cube) || cube.IsChildOf(t))) return true;
        return false;
    }

    /// <summary>
    /// Which hand holds a cube: true = left, false = right, null = neither.
    /// If both hands hold one, the hand that grabbed most recently.
    /// </summary>
    public bool? HoldingHandIsLeft
    {
        get
        {
            if (_heldBy.Count == 0) return null;

            bool anyLeft = false, anyRight = false;
            foreach (bool isLeft in _heldBy.Values)
            {
                if (isLeft) anyLeft = true;
                else anyRight = true;
            }

            if (anyLeft && anyRight) return _lastGrabWasLeft;
            return anyLeft;
        }
    }

    // ── classifier inputs ---------------------------------------------------
    // Measured here, judged in StallClassifier. Nothing in this class decides.

    /// <summary>
    /// Degrees between where the head is looking and the shelves. ProgressGate's
    /// NotLooking gate input - not a classifier input any more.
    /// </summary>
    public float HeadAngleFromShelvesDeg { get; private set; }

    /// <summary>The tracked head, for anything placed relative to it (NotLookingPointer).</summary>
    public Transform Head => head;

    /// <summary>Centre of the shelf volume, world space. Null when no volume is assigned.</summary>
    public Vector3? ShelfCentre => shelfVolume != null ? shelfVolume.bounds.center : (Vector3?)null;

    /// <summary>
    /// Active hand's distance to the shelf surface, in cm. Logged and passed
    /// to the classifier, but decides nothing - NoIntentionalInitiation is a fallback, not
    /// a distance test.
    /// </summary>
    public float HandDistanceToShelvesCm { get; private set; }

    /// <summary>Smoothed speed of the active hand, in cm/s.</summary>
    public float HandSpeedCmPerSec { get; private set; }

    /// <summary>
    /// Every cube release inside the rolling window, any cube. Not yet the
    /// "aimless" count the classifier's RandomGrab wants - nothing measures
    /// whether a held cube travelled toward the goal yet.
    /// </summary>
    public int GrabReleasesInWindow => _releaseTimes.Count;

    // ── per hand: logged only, never used for a decision ---------------------

    public float LeftDistanceToShelvesCm { get; private set; }
    public float RightDistanceToShelvesCm { get; private set; }
    public float LeftSpeedCmPerSec { get; private set; }
    public float RightSpeedCmPerSec { get; private set; }

    // ── gaze: logged only, never used for a decision ------------------------

    public Vector3 GazeOrigin => head != null ? head.position : Vector3.zero;
    public Vector3 GazeDirection => head != null ? head.forward : Vector3.forward;

    readonly Queue<float> _releaseTimes = new Queue<float>();

    // Cube -> which hand grabbed it (true = left). Keyed on the cube so a
    // release is credited to the hand that took it, not whichever is nearer
    // at the moment of letting go.
    readonly Dictionary<Transform, bool> _heldBy = new Dictionary<Transform, bool>();
    bool _lastGrabWasLeft;

    Vector3 _lastLeft, _lastRight;
    bool _hasPreviousSample;
    bool _warnedNoSelector;

    void Awake()
    {
        if (handSelector == null) handSelector = GetComponent<HandSelector>();
    }

    void Update()
    {
        if (head == null || leftHand == null || rightHand == null || shelfVolume == null)
            return;

        float dt = Mathf.Max(Time.deltaTime, 1e-4f);

        // Head angle: measured against the shelves as a whole, so it answers
        // "are they facing the task" rather than "are they facing one cube".
        Vector3 toShelves = shelfVolume.bounds.center - head.position;
        if (toShelves.sqrMagnitude > 1e-6f)
            HeadAngleFromShelvesDeg = Vector3.Angle(head.forward, toShelves.normalized);

        // Per-hand surface distance.
        LeftDistanceToShelvesCm = Vector3.Distance(
            shelfVolume.ClosestPoint(leftHand.position), leftHand.position) * 100f;
        RightDistanceToShelvesCm = Vector3.Distance(
            shelfVolume.ClosestPoint(rightHand.position), rightHand.position) * 100f;

        // Per-hand speed, smoothed. Skip the first frame, which has no previous
        // sample and would read as an enormous spike.
        if (_hasPreviousSample)
        {
            float leftRaw = Vector3.Distance(leftHand.position, _lastLeft) / dt * 100f;
            float rightRaw = Vector3.Distance(rightHand.position, _lastRight) / dt * 100f;
            LeftSpeedCmPerSec = Mathf.Lerp(LeftSpeedCmPerSec, leftRaw, speedSmoothing);
            RightSpeedCmPerSec = Mathf.Lerp(RightSpeedCmPerSec, rightRaw, speedSmoothing);
        }

        _lastLeft = leftHand.position;
        _lastRight = rightHand.position;
        _hasPreviousSample = true;

        // Decision numbers: one hand, both numbers.
        if (handSelector != null)
        {
            bool left = handSelector.IsLeft;
            HandDistanceToShelvesCm = left ? LeftDistanceToShelvesCm : RightDistanceToShelvesCm;
            HandSpeedCmPerSec = left ? LeftSpeedCmPerSec : RightSpeedCmPerSec;
        }
        else
        {
            if (!_warnedNoSelector)
            {
                Debug.LogWarning("[CubeQuest/Sensing] No HandSelector on the tracker - " +
                                 "using nearer-hand distance and faster-hand speed.", this);
                _warnedNoSelector = true;
            }
            HandDistanceToShelvesCm = Mathf.Min(LeftDistanceToShelvesCm, RightDistanceToShelvesCm);
            HandSpeedCmPerSec = Mathf.Max(LeftSpeedCmPerSec, RightSpeedCmPerSec);
        }

        // Expire releases that have fallen out of the window.
        while (_releaseTimes.Count > 0 &&
               Time.time - _releaseTimes.Peek() > grabWindowSeconds)
        {
            _releaseTimes.Dequeue();
        }

        MirrorStatus();
    }

    void MirrorStatus()
    {
        debugActiveHand = handSelector == null ? "none (fallback)"
                        : handSelector.IsLeft ? "Left" : "Right";

        bool? holding = HoldingHandIsLeft;
        debugHolding = !holding.HasValue ? "-" : holding.Value ? "Left" : "Right";

        debugActiveDistCm = HandDistanceToShelvesCm;
        debugActiveSpeedCms = HandSpeedCmPerSec;
        debugLeftDistCm = LeftDistanceToShelvesCm;
        debugRightDistCm = RightDistanceToShelvesCm;
        debugLeftSpeedCms = LeftSpeedCmPerSec;
        debugRightSpeedCms = RightSpeedCmPerSec;
    }

    // ── grab reporting ───────────────────────────────────────────────────────
    // Called by CubeReleaseReporter. The cube is passed so the grab can be
    // credited to a hand and the release matched back to it.

    /// <summary>Call the moment a cube is grabbed. Stops and resets the hover timer.</summary>
    public void NotifyGrab(Transform cube)
    {
        bool isLeft = NearerHandIsLeft(cube);
        if (cube != null) _heldBy[cube] = isLeft;
        _lastGrabWasLeft = isLeft;
    }

    /// <summary>
    /// Call this from LetterBox (or whatever handles grab interactables) the
    /// moment a cube is released. One call per release.
    /// </summary>
    public void NotifyRelease(Transform cube)
    {
        _releaseTimes.Enqueue(Time.time);
        if (cube != null) _heldBy.Remove(cube);
    }

    /// <summary>A grab that was cancelled rather than released - not counted as a release.</summary>
    public void NotifyGrabCancelled(Transform cube)
    {
        if (cube != null) _heldBy.Remove(cube);
    }

    // At the instant of a grab the grabbing hand is at the cube, so the nearer
    // hand is the one that took it. Deliberately not read from the pointer
    // event's interactor - what that carries varies by SDK version and rig
    // setup, whereas proximity at grab time does not.
    bool NearerHandIsLeft(Transform cube)
    {
        if (cube == null || leftHand == null || rightHand == null)
            return handSelector != null && handSelector.IsLeft;

        Vector3 p = cube.position;
        return (leftHand.position - p).sqrMagnitude < (rightHand.position - p).sqrMagnitude;
    }

    /// <summary>
    /// Clear the release history - call between trials or blocks so a count does
    /// not carry across a boundary and trigger a random-grab intervention that
    /// belongs to the previous trial.
    /// </summary>
    public void ResetGrabWindow()
    {
        _releaseTimes.Clear();
    }

#if UNITY_EDITOR
    void OnDrawGizmosSelected()
    {
        if (shelfVolume == null || head == null) return;
        Gizmos.DrawLine(head.position, shelfVolume.bounds.center);

        Transform active = ActiveHand;
        if (active != null)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(active.position, 0.04f);
        }
    }
#endif
}
