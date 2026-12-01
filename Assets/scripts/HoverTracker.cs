using System;
using UnityEngine;

/// <summary>
/// Answers one question: which single HoverTarget is the participant hovering
/// right now? Resolves across every registered target each frame and applies
/// hysteresis plus a dwell time so the answer does not flicker between
/// neighbouring cubes on a shelf.
///
/// This component only reports. It plays no audio and changes no conditions -
/// subscribe to HoverChanged from VRTaskLogger, and read CurrentKind from the
/// intervention arbiter.
/// </summary>
public class HoverTracker : MonoBehaviour
{
    [Header("tracking references")]
    [Tooltip("Palm or wrist transform, not a fingertip. Note the Meta XR SDK v81 " +
             "bug where BoneId.Hand_IndexTip maps to the ring finger tip.")]
    [SerializeField] Transform leftHand;
    [SerializeField] Transform rightHand;

    [Header("tuning - set these from pilot data, not by guessing")]
    [Tooltip("How close a hand must get to acquire a new hover target.")]
    [SerializeField] float enterRadiusCm = 8f;

    [Tooltip("How far the hand may drift before the current target is released. " +
             "Must be larger than enterRadiusCm - that gap is what stops flicker.")]
    [SerializeField] float exitRadiusCm = 12f;

    [Tooltip("How long a new target must stay nearest before it takes over. " +
             "Stops a hand sweeping past the shelf registering on every cube.")]
    [SerializeField] float dwellSeconds = 0.08f;

    public HoverTarget Current { get; private set; }
    public HoverKind CurrentKind => Current != null ? Current.Kind : HoverKind.None;
    public string CurrentId => Current != null ? Current.TargetId : null;
    public float CurrentDurationSeconds => Current != null ? Time.time - _hoverStart : 0f;

    /// <summary>
    /// Fired once per change: (previous, next, secondsPreviousWasHovered).
    /// Either target may be null - null next means the participant let go of
    /// everything, null previous means they just acquired their first target.
    /// Two events per hover episode, not one per frame.
    /// </summary>
    public event Action<HoverTarget, HoverTarget, float> HoverChanged;

    HoverTarget _candidate;
    float _candidateTimer;
    float _hoverStart;

    void OnValidate()
    {
        if (exitRadiusCm < enterRadiusCm) exitRadiusCm = enterRadiusCm;
    }

    void OnDisable()
    {
        if (Current != null) Commit(null);
    }

    void Update()
    {
        if (leftHand == null || rightHand == null) return;

        // Sticky: while the current target is still within the larger exit
        // radius, keep it, even if another target is now marginally nearer.
        if (Current != null && DistanceCm(Current) <= exitRadiusCm)
        {
            _candidate = null;
            _candidateTimer = 0f;
            return;
        }

        HoverTarget nearest = null;
        float nearestCm = float.MaxValue;
        var all = HoverTarget.All;
        for (int i = 0; i < all.Count; i++)
        {
            float cm = DistanceCm(all[i]);
            if (cm < nearestCm)
            {
                nearestCm = cm;
                nearest = all[i];
            }
        }

        // Nothing in range: release whatever was held.
        if (nearest == null || nearestCm > enterRadiusCm)
        {
            if (Current != null) Commit(null);
            _candidate = null;
            _candidateTimer = 0f;
            return;
        }

        // Something new is in range - make it wait out the dwell time first.
        if (nearest != _candidate)
        {
            _candidate = nearest;
            _candidateTimer = 0f;
        }

        _candidateTimer += Time.deltaTime;
        if (_candidateTimer >= dwellSeconds) Commit(nearest);
    }

    float DistanceCm(HoverTarget target)
    {
        return Mathf.Min(
            target.DistanceCm(leftHand.position),
            target.DistanceCm(rightHand.position));
    }

    void Commit(HoverTarget next)
    {
        if (Current == next) return;

        HoverTarget previous = Current;
        float previousDuration = previous != null ? Time.time - _hoverStart : 0f;

        Current = next;
        _hoverStart = Time.time;
        _candidate = null;
        _candidateTimer = 0f;

        HoverChanged?.Invoke(previous, next, previousDuration);
    }
}
