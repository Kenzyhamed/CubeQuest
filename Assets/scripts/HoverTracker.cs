using System;
using UnityEngine;

/// <summary>
/// Answers one question: which single HoverTarget is the participant hovering
/// right now? Resolves across every registered target each frame and applies
/// hysteresis plus a dwell time so the answer does not flicker between
/// neighbouring cubes on a shelf.
///
/// Hover is "stopped at something task-relevant", not "stopped at the right
/// thing". Eligibility turns on one thing only - whether a cube is in hand:
///
///   not holding   any cube
///   holding       any disk, any shape pad, the slot
///
/// Nothing is filtered by correctness: the wrong cube is as much a hover as
/// the right one, and the unwanted disk as much as the wanted one. Do not add
/// a spec check here (engine spec section 2).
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

    [Tooltip("Supplies IsHolding, which decides which targets are eligible. " +
             "Left blank, found in the scene. Without one, nothing is filtered.")]
    [SerializeField] ParticipantStateTracker tracker;

    /// <summary>Enter and exit radius for one kind of target.</summary>
    [Serializable]
    public class KindRadii
    {
        [Tooltip("Which kind of HoverTarget these radii apply to.")]
        public HoverKind kind;

        [Tooltip("How close a hand must get to the target's surface to acquire it.")]
        public float enterCm;

        [Tooltip("How far the hand may drift before the target is released. " +
                 "Kept at least enterCm - the gap is what stops flicker.")]
        public float exitCm;
    }

    [Header("tuning - set these from pilot data, not by guessing")]
    [Tooltip("Enter/exit radius per kind, in cm to the target's collider surface. " +
             "One row per kind; missing kinds are added automatically. A cube " +
             "held over the slot keeps the hand several cm above it, so the " +
             "slot and pads usually need more room than the cubes.")]
    [SerializeField] KindRadii[] radiiByKind = Array.Empty<KindRadii>();

    // The old single radius pair. No longer used for hovering - kept, hidden,
    // only so a scene saved before per-kind radii seeds every kind with the
    // value it was already tuned to, instead of losing it.
    [SerializeField, HideInInspector] float enterRadiusCm = 25f;
    [SerializeField, HideInInspector] float exitRadiusCm = 25f;

    static readonly HoverKind[] TunableKinds =
        { HoverKind.Cube, HoverKind.Disk, HoverKind.Shape, HoverKind.Slot };

    [Tooltip("How long a new target must stay nearest before it takes over. " +
             "Stops a hand sweeping past the shelf registering on every cube.")]
    [SerializeField] float dwellSeconds = 0.08f;

    public HoverTarget Current { get; private set; }

    /// <summary>
    /// The classifier's "near a target" input: of the targets that pass the
    /// eligibility rule this frame, the one the hand is furthest inside (or
    /// least outside) its own kind's enter radius. Judged per kind, not by raw
    /// distance - a disk at 10cm with a 9cm radius is nearer than a slot at
    /// 14cm with a 20cm radius, but only the slot is in range. No dwell or
    /// stickiness applied; Current is the committed hover. Null when none.
    /// </summary>
    public HoverTarget HoverCandidate { get; private set; }

    /// <summary>Surface distance to HoverCandidate in cm; +infinity when none.</summary>
    public float HoverCandidateCm { get; private set; } = float.PositiveInfinity;

    /// <summary>
    /// HoverCandidate's kind enter radius in cm - the value set per kind in
    /// Radii By Kind. NaN when there is no candidate.
    /// </summary>
    public float HoverCandidateRadiusCm { get; private set; } = float.NaN;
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

    [Header("debug probe (read only) - runs before every gate in Update")]
    [Tooltip("Log the probe values to the Console once per second, tagged [CubeQuest/HoverProbe].")]
    [SerializeField] bool probeLogging = true;
    [SerializeField] int debugUpdateFrames;
    [SerializeField] bool debugLeftHandResolved;
    [SerializeField] bool debugRightHandResolved;
    [SerializeField] int debugTargetCount;
    [SerializeField] string debugNearestTarget = "-";
    [SerializeField] float debugNearestRawCm = -1f;
    [SerializeField] bool debugHolding;
    [SerializeField] int debugEligibleCount;

    [Tooltip("Nearest target that passes the eligibility rule. While holding, " +
             "the unfiltered nearest is the cube in your hand, so read this one.")]
    [SerializeField] string debugNearestEligible = "-";
    [SerializeField] float debugNearestEligibleCm = -1f;

    [Tooltip("Why the hover is what it is this frame - which gate decided it.")]
    [SerializeField] string debugHoverDecision = "-";

    float _nextProbeLog;
    bool _warnedNoTracker;

    /// <summary>True while a cube is in hand. Decides eligibility.</summary>
    bool Holding => tracker != null && tracker.IsHolding;

    /// <summary>True while a cube is in hand (logged with each hover).</summary>
    public bool HoldingNow => Holding;

    /// <summary>
    /// The whole eligibility rule: every cube, disk, pad and the slot, holding
    /// or not - a hover over the wrong cube, or over the slot empty-handed, is
    /// still a hover and is logged and classified as one. The one exception is
    /// the cube in the hand: the hand is always inside it, so it would be the
    /// "hover" for as long as it is held. Never whether the target is the
    /// correct one - SessionLogger records that with each hover_enter.
    /// </summary>
    bool IsEligible(HoverTarget t)
    {
        if (t == null) return false;
        if (t.Kind == HoverKind.None) return false;
        if (t.Kind == HoverKind.Cube && tracker != null && tracker.IsHeld(t.transform)) return false;
        return true;
    }

    void Awake()
    {
        // OnValidate only runs in the editor; a device build seeds here.
        EnsureAllKinds();

        if (tracker == null) tracker = FindFirstObjectByType<ParticipantStateTracker>();
        if (tracker == null && !_warnedNoTracker)
        {
            _warnedNoTracker = true;
            Debug.LogWarning("[CubeQuest/Hover] No ParticipantStateTracker - hover " +
                             "eligibility cannot be applied, every target is eligible.", this);
        }
    }

    HoverTarget _candidate;
    float _candidateTimer;
    float _hoverStart;

    // Ungated: no radius, no dwell, no stickiness. Uses whichever hands exist,
    // so it still reports targets when one hand reference is missing. Also
    // the source of HoverCandidate and its distance and radius - runs first
    // in Update every frame, so those are always current.
    void DebugProbe()
    {
        debugUpdateFrames++;
        debugLeftHandResolved = leftHand != null;
        debugRightHandResolved = rightHand != null;

        var all = HoverTarget.All;
        debugTargetCount = all.Count;
        debugHolding = Holding;

        int eligible = 0;
        HoverTarget nearest = null, nearestEligible = null, candidate = null;
        float nearestCm = float.MaxValue, nearestEligibleCm = float.MaxValue;
        float candidateCm = float.PositiveInfinity, candidateMargin = float.PositiveInfinity;
        for (int i = 0; i < all.Count; i++)
        {
            HoverTarget t = all[i];
            if (t == null) continue;

            float cm = float.MaxValue;
            if (leftHand != null) cm = Mathf.Min(cm, t.DistanceCm(leftHand.position));
            if (rightHand != null) cm = Mathf.Min(cm, t.DistanceCm(rightHand.position));

            if (cm < nearestCm)
            {
                nearestCm = cm;
                nearest = t;
            }

            // Tracked alongside, never instead: the unfiltered fields above
            // stay raw.
            if (IsEligible(t))
            {
                eligible++;
                if (cm < nearestEligibleCm)
                {
                    nearestEligibleCm = cm;
                    nearestEligible = t;
                }

                // Distance past this kind's own radius; negative = inside it.
                float margin = cm - EnterRadiusCm(t.Kind);
                if (margin < candidateMargin)
                {
                    candidateMargin = margin;
                    candidateCm = cm;
                    candidate = t;
                }
            }
        }

        HoverCandidate = candidate;
        HoverCandidateCm = candidate != null ? candidateCm : float.PositiveInfinity;
        HoverCandidateRadiusCm = candidate != null ? EnterRadiusCm(candidate.Kind) : float.NaN;

        debugNearestEligible = nearestEligible != null ? nearestEligible.name : "(none eligible)";
        debugNearestEligibleCm = nearestEligible != null ? nearestEligibleCm : -1f;

        bool anyHand = leftHand != null || rightHand != null;
        debugNearestTarget = nearest != null ? nearest.name
                           : !anyHand ? "(no hands)"
                           : all.Count == 0 ? "(no targets)" : "(none measurable)";
        debugNearestRawCm = nearest != null ? nearestCm : -1f;
        debugEligibleCount = eligible;

        if (!probeLogging || Time.unscaledTime < _nextProbeLog) return;
        _nextProbeLog = Time.unscaledTime + 1f;

        CubeQuestDebug.Log($"[CubeQuest/HoverProbe] frames {debugUpdateFrames} | " +
                  $"left {(debugLeftHandResolved ? leftHand.name : "MISSING")} | " +
                  $"right {(debugRightHandResolved ? rightHand.name : "MISSING")} | " +
                  $"targets {debugTargetCount} ({debugEligibleCount} eligible, " +
                  $"{(debugHolding ? "holding" : "empty-handed")}) | " +
                  $"nearest (unfiltered) {debugNearestTarget} " +
                  $"{(nearest != null ? nearestCm.ToString("F1") + "cm" : "")} | " +
                  $"nearest eligible {debugNearestEligible} " +
                  $"{(nearestEligible != null ? nearestEligibleCm.ToString("F2") + "cm" : "")} " +
                  (nearestEligible != null
                      ? $"({nearestEligible.Kind} enter {EnterRadiusCm(nearestEligible.Kind):F2}, " +
                        $"exit {ExitRadiusCm(nearestEligible.Kind):F2}) | "
                      : "| ") +
                  $"current {(Current != null ? Current.name : "none")} | " +
                  $"decision: {debugHoverDecision}", this);
    }

    void OnValidate()
    {
        EnsureAllKinds();
    }

    void Reset()
    {
        radiiByKind = Array.Empty<KindRadii>();
        EnsureAllKinds();
    }

    // One row per tunable kind, exit never under enter. A missing kind is
    // seeded from the legacy single radius pair, so upgrading a scene keeps
    // its current tuning for every kind.
    void EnsureAllKinds()
    {
        if (radiiByKind == null) radiiByKind = Array.Empty<KindRadii>();

        foreach (HoverKind kind in TunableKinds)
        {
            if (Find(kind) != null) continue;

            Array.Resize(ref radiiByKind, radiiByKind.Length + 1);
            radiiByKind[radiiByKind.Length - 1] = new KindRadii
            {
                kind = kind,
                enterCm = enterRadiusCm,
                exitCm = Mathf.Max(enterRadiusCm, exitRadiusCm)
            };
        }

        foreach (KindRadii r in radiiByKind)
        {
            if (r == null) continue;
            r.enterCm = Mathf.Max(0f, r.enterCm);
            if (r.exitCm < r.enterCm) r.exitCm = r.enterCm;
        }
    }

    KindRadii Find(HoverKind kind)
    {
        if (radiiByKind == null) return null;
        for (int i = 0; i < radiiByKind.Length; i++)
            if (radiiByKind[i] != null && radiiByKind[i].kind == kind) return radiiByKind[i];
        return null;
    }

    /// <summary>Enter radius for this kind, in cm. 0 for a kind with no row.</summary>
    public float EnterRadiusCm(HoverKind kind)
    {
        KindRadii r = Find(kind);
        return r != null ? r.enterCm : 0f;
    }

    /// <summary>Exit radius for this kind, in cm. 0 for a kind with no row.</summary>
    public float ExitRadiusCm(HoverKind kind)
    {
        KindRadii r = Find(kind);
        return r != null ? r.exitCm : 0f;
    }

    void OnDisable()
    {
        if (Current != null) Commit(null);
    }

    void Update()
    {
        DebugProbe();

        if (leftHand == null || rightHand == null)
        {
            debugHoverDecision = "stopped: a hand reference is missing";
            return;
        }

        // Eligibility flips the moment a cube is grabbed or released. A hover
        // that just became ineligible (the cube you were hovering is now in
        // your hand) ends now, not when the hand drifts past the exit radius.
        if (Current != null && !IsEligible(Current)) Commit(null);
        if (_candidate != null && !IsEligible(_candidate))
        {
            _candidate = null;
            _candidateTimer = 0f;
        }

        // Sticky: while the current target is still within its kind's larger
        // exit radius, keep it, even if another target is now marginally nearer.
        if (Current != null && DistanceCm(Current) <= ExitRadiusCm(Current.Kind))
        {
            _candidate = null;
            _candidateTimer = 0f;
            debugHoverDecision = $"holding {Current.name} (sticky, within " +
                                 $"{Current.Kind} exit radius {ExitRadiusCm(Current.Kind):F2}cm)";
            return;
        }

        // Each target is judged against its own kind's enter radius, then the
        // nearest of those in range wins. Comparing everything to one radius
        // after picking the nearest would let a cube just outside its small
        // radius block a slot well inside its larger one.
        HoverTarget nearest = null, nearestAny = null;
        float nearestCm = float.MaxValue, nearestAnyCm = float.MaxValue;
        var all = HoverTarget.All;
        for (int i = 0; i < all.Count; i++)
        {
            HoverTarget t = all[i];
            if (!IsEligible(t)) continue;

            float cm = DistanceCm(t);
            if (cm < nearestAnyCm)
            {
                nearestAnyCm = cm;
                nearestAny = t;
            }

            if (cm <= EnterRadiusCm(t.Kind) && cm < nearestCm)
            {
                nearestCm = cm;
                nearest = t;
            }
        }

        // Nothing in range: release whatever was held.
        if (nearest == null)
        {
            if (Current != null) Commit(null);
            _candidate = null;
            _candidateTimer = 0f;
            debugHoverDecision = nearestAny == null
                ? $"none: nothing eligible ({(Holding ? "holding" : "empty-handed")})"
                : $"none: nearest eligible {nearestAny.name} at {nearestAnyCm:F2}cm is outside " +
                  $"{nearestAny.Kind} enter radius {EnterRadiusCm(nearestAny.Kind):F2}cm";
            return;
        }

        // Something new is in range - make it wait out the dwell time first.
        if (nearest != _candidate)
        {
            _candidate = nearest;
            _candidateTimer = 0f;
        }

        _candidateTimer += Time.deltaTime;
        if (_candidateTimer >= dwellSeconds)
        {
            Commit(nearest);
            debugHoverDecision = $"committed {nearest.name} at {nearestCm:F2}cm";
        }
        else
        {
            debugHoverDecision = $"waiting on dwell for {nearest.name} " +
                                 $"({_candidateTimer:F2}/{dwellSeconds:F2}s)";
        }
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
