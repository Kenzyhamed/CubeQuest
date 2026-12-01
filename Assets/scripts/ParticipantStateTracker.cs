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
/// Attach to the player rig. Assign the rig transforms and a shelf volume.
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

    [Tooltip("Rolling window for counting cube releases. Drives random-grab detection.")]
    [SerializeField] float grabWindowSeconds = 20f;

    [Tooltip("A hand closer than this to the shelf volume counts as 'at the shelf' " +
             "for the hover timer.")]
    [SerializeField] float nearShelfCm = 15f;

    public float NearShelfCm => nearShelfCm;

    /// <summary>True while any cube is grabbed. Holding a cube is working, not hovering.</summary>
    public bool IsHolding => _heldCount > 0;

    /// <summary>
    /// Seconds a hand has continuously been at the shelf with nothing held.
    /// Resets on grab or when both hands leave. Hover = this passing a threshold,
    /// not merely touching the shelf collider.
    /// </summary>
    public float IdleAtShelfSeconds { get; private set; }

    int _heldCount;

    // --- the four decision numbers -------------------------------------------

    /// <summary>Degrees between where the head is looking and the shelves. Drives "not looking".</summary>
    public float HeadAngleFromShelvesDeg { get; private set; }

    /// <summary>Nearer hand's distance to the shelf surface, in cm. Splits hover from no movement.</summary>
    public float HandDistanceToShelvesCm { get; private set; }

    /// <summary>Smoothed speed of the faster hand, in cm/s. Logged only - not used for detection.</summary>
    public float HandSpeedCmPerSec { get; private set; }

    /// <summary>Cube releases inside the rolling window. Drives "random grab".</summary>
    public int GrabReleasesInWindow => _releaseTimes.Count;

    // --- gaze: logged only, never used for a decision ------------------------

    public Vector3 GazeOrigin => head != null ? head.position : Vector3.zero;
    public Vector3 GazeDirection => head != null ? head.forward : Vector3.forward;

    readonly Queue<float> _releaseTimes = new Queue<float>();
    Vector3 _lastLeft, _lastRight;
    bool _hasPreviousSample;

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

        // Hand distance: surface distance, nearer hand wins.
        float leftCm = Vector3.Distance(
            shelfVolume.ClosestPoint(leftHand.position), leftHand.position) * 100f;
        float rightCm = Vector3.Distance(
            shelfVolume.ClosestPoint(rightHand.position), rightHand.position) * 100f;
        HandDistanceToShelvesCm = Mathf.Min(leftCm, rightCm);

        // Hover timer: only runs while a hand is at the shelf AND empty.
        if (!IsHolding && HandDistanceToShelvesCm <= nearShelfCm)
            IdleAtShelfSeconds += dt;
        else
            IdleAtShelfSeconds = 0f;

        // Hand speed: faster hand, smoothed. Skip the first frame, which has no
        // previous sample and would read as an enormous spike.
        if (_hasPreviousSample)
        {
            float moved = Mathf.Max(
                Vector3.Distance(leftHand.position, _lastLeft),
                Vector3.Distance(rightHand.position, _lastRight));
            float rawCmPerSec = moved / dt * 100f;
            HandSpeedCmPerSec = Mathf.Lerp(HandSpeedCmPerSec, rawCmPerSec, speedSmoothing);
        }

        _lastLeft = leftHand.position;
        _lastRight = rightHand.position;
        _hasPreviousSample = true;

        // Expire releases that have fallen out of the window.
        while (_releaseTimes.Count > 0 &&
               Time.time - _releaseTimes.Peek() > grabWindowSeconds)
        {
            _releaseTimes.Dequeue();
        }
    }

    /// <summary>
    /// Call this from LetterBox (or whatever handles grab interactables) the
    /// moment a cube is released. One call per release.
    /// </summary>
    public void NotifyRelease()
    {
        _releaseTimes.Enqueue(Time.time);
        _heldCount = Mathf.Max(0, _heldCount - 1);
    }

    /// <summary>Call the moment a cube is grabbed. Stops and resets the hover timer.</summary>
    public void NotifyGrab()
    {
        _heldCount++;
        IdleAtShelfSeconds = 0f;
    }

    /// <summary>A grab that was cancelled rather than released - not counted as a release.</summary>
    public void NotifyGrabCancelled()
    {
        _heldCount = Mathf.Max(0, _heldCount - 1);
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
    }
#endif
}
