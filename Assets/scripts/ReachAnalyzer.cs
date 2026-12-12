using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Answers "is the active hand getting closer to what is left to do?" with the
/// numbers from section 1 of the engine spec. Measures only - decides nothing.
///
/// The goal is a SET: TrialRunner.OutstandingGoals. In S3, colour and shape
/// are unordered, so while holding the cube both the disk and the pad can be
/// outstanding at once.
///
///   DistanceToGoalCm      d, active hand to the NEAREST outstanding goal
///   SpeedCmPerSec         |v|
///   CosThetaToGoal        direction of travel against the line to that goal
///   ClosingSpeedCmPerSec  |v| cos theta, signed, positive = approaching
///   NetProgressCm         the best closure over the window toward ANY
///                         outstanding goal: max over goals of
///                         d_i(t - window) - d_i(t). The gate's input.
///   DwellRadiusCm         smallest sphere around the last dwellWindow of positions
///
/// Net progress is per-goal, not taken on the nearest-goal distance, so
/// heading from near the disk toward the far pad counts as progress (toward
/// the pad) rather than as moving away from the disk.
///
/// With no goal, every goal-relative number is NaN - never 0, which would read
/// as "at the goal". Speed and dwell radius need no goal and are always valid.
///
/// Windows are flushed whenever d would jump for a reason that is not the
/// hand moving:
///   - GoalsChanged: a requirement was satisfied, or a trial started or
///     ended. Without the flush, net progress spanning that jump reads as a
///     large negative the instant the participant succeeds. Mandatory - spec
///     section 2. NOT StageChanged: the Stage label follows the nearest goal
///     and flips freely, and must not flush anything.
///   - GoalsVersion moving without the event reaching us, as a backstop.
///   - the active hand switching, which jumps the positions themselves.
///
/// A goal change clears the distance history and zeroes net progress but
/// keeps the position history, so dwell radius and velocity stay continuous -
/// the hand did not jump, only the goal did. A hand switch clears both.
///
/// Membership of the set does not change as the hand moves, so the nearest
/// goal switching from disk to pad is NOT a flush: d (the minimum) is
/// continuous across that switch.
///
/// Sampled on a timer, not per frame, so the windows mean the same thing at
/// any framerate. Windows are selected by timestamp, not sample count, so a
/// hitch stretches nothing.
///
/// Reads TrialRunner; never calls into it.
/// </summary>
[DefaultExecutionOrder(10)]   // after TrialRunner, so this frame's goals are read
public class ReachAnalyzer : MonoBehaviour
{
    // Cube, or disk + pad, or slot. One spare.
    const int MaxGoals = 4;

    [Header("references")]
    [Tooltip("Left blank, taken from this GameObject.")]
    [SerializeField] HandSelector handSelector;

    [Tooltip("Left blank, TrialRunner.Instance.")]
    [SerializeField] TrialRunner trialRunner;

    [Header("windows")]
    [Tooltip("Net progress is d at the start of this window minus d now.")]
    [SerializeField] float progressWindowSeconds = 3f;

    [Tooltip("Dwell radius is taken over this much recent motion.")]
    [SerializeField] float dwellWindowSeconds = 0.5f;

    [Tooltip("Velocity is the displacement over this span. Shorter is more " +
             "responsive and noisier; one sample at 30Hz is all tremor.")]
    [SerializeField] float velocitySpanSeconds = 0.1f;

    [Tooltip("Samples per second. Timer-driven, independent of framerate.")]
    [SerializeField, Range(10f, 90f)] float sampleHz = 30f;

    [Tooltip("Below this speed there is no meaningful direction of travel, " +
             "so CosThetaToGoal reads 0.")]
    [SerializeField] float minSpeedForDirectionCmPerSec = 0.5f;

    [Header("debug")]
    [Tooltip("Log every flush, tagged [CubeQuest/Reach].")]
    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] string debugStage = "-";
    [SerializeField] int debugGoalCount;
    [SerializeField] string debugGoals = "-";
    [SerializeField] string debugNearestGoal = "-";
    [SerializeField] string debugActiveHand = "-";
    [SerializeField] float debugDistanceToGoalCm;
    [SerializeField] float debugSpeedCmPerSec;
    [SerializeField] float debugCosThetaToGoal;
    [SerializeField] float debugClosingSpeedCmPerSec;
    [SerializeField] float debugNetProgressCm;
    [SerializeField] string debugNetProgressToward = "-";
    [SerializeField] float debugDwellRadiusCm;
    [SerializeField] float debugProgressWindowFilledSeconds;
    [SerializeField] int debugDwellSamples;
    [SerializeField] int debugFlushCount;
    [SerializeField] string debugLastFlush = "-";

    // ── reads ─────────────────────────────────────────────────────────────

    public float DistanceToGoalCm { get; private set; } = float.NaN;
    public float SpeedCmPerSec { get; private set; }
    public float CosThetaToGoal { get; private set; } = float.NaN;
    public float ClosingSpeedCmPerSec { get; private set; } = float.NaN;
    public float NetProgressCm { get; private set; } = float.NaN;
    public float DwellRadiusCm { get; private set; }

    /// <summary>
    /// How far the active hand actually travelled over the same span as
    /// NetProgressCm, in cm. Net / path is how purposeful the movement was:
    /// a reach is near 1, waving about is near 0.
    /// </summary>
    public float PathLengthCm { get; private set; }

    /// <summary>
    /// How much of the progress window actually holds data. Under
    /// progressWindowSeconds right after a flush, so a consumer can tell
    /// "no progress over 3s" from "1s of data so far".
    /// </summary>
    public float ProgressWindowFilledSeconds { get; private set; }

    /// <summary>The configured progress window, for comparing against ProgressWindowFilledSeconds.</summary>
    public float ProgressWindowSeconds => progressWindowSeconds;

    /// <summary>Hand velocity in cm/s, world space.</summary>
    public Vector3 VelocityCmPerSec { get; private set; }

    /// <summary>The outstanding goal nearest the active hand. Null with no goals.</summary>
    public Transform NearestGoal { get; private set; }

    /// <summary>The goal the best net progress was made toward. Null when NaN.</summary>
    public Transform ProgressGoal { get; private set; }

    // ── internals ─────────────────────────────────────────────────────────

    struct PositionSample
    {
        public float T;
        public Vector3 P;   // world, metres
    }

    // Plain ring buffers. Capacity covers the longest window at sampleHz with
    // headroom; the windows themselves are cut by timestamp.
    PositionSample[] _positions;
    int _posHead, _posCount;

    // Distance history: one timestamp per sample, MaxGoals distances per
    // sample laid out flat, indexed by the goal's position in _goals. Valid
    // because _goals cannot change without a flush.
    float[] _distT;
    float[] _distD;
    int _distHead, _distCount;

    readonly List<Vector3> _dwellScratch = new List<Vector3>(64);
    readonly List<Transform> _goals = new List<Transform>(MaxGoals);
    readonly float[] _dNow = new float[MaxGoals];

    int _goalsVersion = -1;
    bool _lastHandLeft;
    bool _hasLastHand;
    float _sampleAccumulator;
    TrialRunner _subscribedRunner;

    // ── lifecycle ─────────────────────────────────────────────────────────

    void Awake()
    {
        if (handSelector == null) handSelector = GetComponent<HandSelector>();
        Allocate();
    }

    void OnValidate()
    {
        progressWindowSeconds = Mathf.Max(0.2f, progressWindowSeconds);
        dwellWindowSeconds = Mathf.Max(0.05f, dwellWindowSeconds);
        velocitySpanSeconds = Mathf.Max(0.02f, velocitySpanSeconds);
    }

    void OnEnable()
    {
        Subscribe();
        if (handSelector != null) handSelector.ActiveHandChanged += OnActiveHandChanged;
    }

    void OnDisable()
    {
        Unsubscribe();
        if (handSelector != null) handSelector.ActiveHandChanged -= OnActiveHandChanged;
    }

    void Allocate()
    {
        float longest = Mathf.Max(progressWindowSeconds, dwellWindowSeconds, velocitySpanSeconds);
        int capacity = Mathf.CeilToInt(longest * sampleHz * 1.5f) + 4;
        _positions = new PositionSample[capacity];
        _distT = new float[capacity];
        _distD = new float[capacity * MaxGoals];
        _posHead = _posCount = 0;
        _distHead = _distCount = 0;
    }

    // TrialRunner.Instance is set in its Awake, which may run after this
    // OnEnable - so subscription is retried from Update until it lands.
    void Subscribe()
    {
        TrialRunner runner = Runner();
        if (runner == null || runner == _subscribedRunner) return;

        Unsubscribe();
        runner.GoalsChanged += OnGoalsChanged;
        _subscribedRunner = runner;
    }

    void Unsubscribe()
    {
        if (_subscribedRunner != null) _subscribedRunner.GoalsChanged -= OnGoalsChanged;
        _subscribedRunner = null;
    }

    TrialRunner Runner() => trialRunner != null ? trialRunner : TrialRunner.Instance;

    // ── flushes ───────────────────────────────────────────────────────────

    // Both handlers record the new state, so the backstop checks in Update do
    // not see a change and flush a second time.

    void OnGoalsChanged()
    {
        TrialRunner runner = Runner();
        string reason = $"goals -> [{CopyGoals(runner)}] (stage {(runner != null ? runner.Stage.ToString() : "-")})";
        FlushProgress(reason);
    }

    void OnActiveHandChanged(bool isLeft)
    {
        _lastHandLeft = isLeft;
        _hasLastHand = true;
        FlushAll($"active hand -> {(isLeft ? "left" : "right")}");
    }

    // Takes a private copy so the set seen here only changes together with a
    // flush. Returns the names, for logging.
    string CopyGoals(TrialRunner runner)
    {
        _goals.Clear();
        _goalsVersion = runner != null ? runner.GoalsVersion : -1;

        if (runner != null)
        {
            var src = runner.OutstandingGoals;
            for (int i = 0; i < src.Count && i < MaxGoals; i++) _goals.Add(src[i]);
        }

        debugGoalCount = _goals.Count;
        debugGoals = GoalNames();
        return debugGoals;
    }

    string GoalNames()
    {
        if (_goals.Count == 0) return "none";
        var parts = new string[_goals.Count];
        for (int i = 0; i < _goals.Count; i++) parts[i] = _goals[i] != null ? _goals[i].name : "missing";
        return string.Join(", ", parts);
    }

    /// <summary>Goals changed: drop distance history, keep positions.</summary>
    void FlushProgress(string reason)
    {
        _distHead = _distCount = 0;
        NetProgressCm = _goals.Count > 0 ? 0f : float.NaN;
        ProgressGoal = null;
        ProgressWindowFilledSeconds = 0f;
        NoteFlush(reason);
    }

    /// <summary>Hand jumped: drop everything.</summary>
    void FlushAll(string reason)
    {
        _posHead = _posCount = 0;
        _distHead = _distCount = 0;
        NetProgressCm = _goals.Count > 0 ? 0f : float.NaN;
        ProgressGoal = null;
        ProgressWindowFilledSeconds = 0f;
        SpeedCmPerSec = 0f;
        VelocityCmPerSec = Vector3.zero;
        DwellRadiusCm = 0f;
        NoteFlush(reason);
    }

    /// <summary>
    /// Clear all history. For a recenter, which shifts every world position,
    /// or between participants.
    /// </summary>
    public void ResetHistory() => FlushAll("reset");

    void NoteFlush(string reason)
    {
        debugFlushCount++;
        debugLastFlush = reason;
        Mirror();
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Reach] flush: {reason}", this);
    }

    // ── frame ─────────────────────────────────────────────────────────────

    void Update()
    {
        Subscribe();

        Transform hand = handSelector != null ? handSelector.ActiveHand : null;
        if (hand == null) return;

        bool handLeft = handSelector.IsLeft;
        if (_hasLastHand && handLeft != _lastHandLeft)
            FlushAll($"active hand -> {(handLeft ? "left" : "right")} (missed event)");
        _lastHandLeft = handLeft;
        _hasLastHand = true;

        // Backstop for a GoalsChanged that fired before we subscribed.
        TrialRunner runner = Runner();
        int version = runner != null ? runner.GoalsVersion : -1;
        if (version != _goalsVersion)
            FlushProgress($"goals -> [{CopyGoals(runner)}] (missed event)");

        float interval = 1f / Mathf.Max(sampleHz, 1f);
        _sampleAccumulator += Time.deltaTime;
        if (_sampleAccumulator < interval) return;

        _sampleAccumulator -= interval;
        if (_sampleAccumulator > interval) _sampleAccumulator = 0f; // caught a hitch

        Sample(hand.position, Time.time);
        Mirror();
    }

    // ── measurement ───────────────────────────────────────────────────────

    void Sample(Vector3 handPos, float now)
    {
        PushPosition(now, handPos);

        // Velocity over a short span, not between adjacent samples.
        VelocityCmPerSec = Velocity();
        SpeedCmPerSec = VelocityCmPerSec.magnitude;

        DwellRadiusCm = DwellRadius(now);

        // Per-goal distances now, and the nearest of them.
        int nearest = -1;
        float nearestCm = float.MaxValue;
        for (int i = 0; i < MaxGoals; i++)
        {
            Transform g = i < _goals.Count ? _goals[i] : null;
            _dNow[i] = g != null ? Vector3.Distance(g.position, handPos) * 100f : float.NaN;

            if (g != null && _dNow[i] < nearestCm)
            {
                nearestCm = _dNow[i];
                nearest = i;
            }
        }

        if (nearest < 0)
        {
            NearestGoal = null;
            ProgressGoal = null;
            DistanceToGoalCm = float.NaN;
            CosThetaToGoal = float.NaN;
            ClosingSpeedCmPerSec = float.NaN;
            NetProgressCm = float.NaN;
            ProgressWindowFilledSeconds = 0f;
            return;
        }

        NearestGoal = _goals[nearest];
        DistanceToGoalCm = nearestCm;

        Vector3 toGoal = NearestGoal.position - handPos;
        Vector3 gHat = nearestCm > 1e-3f ? toGoal / (nearestCm / 100f) : Vector3.zero;
        ClosingSpeedCmPerSec = Vector3.Dot(VelocityCmPerSec, gHat);
        CosThetaToGoal = SpeedCmPerSec >= minSpeedForDirectionCmPerSec
            ? Vector3.Dot(VelocityCmPerSec / SpeedCmPerSec, gHat)
            : 0f;

        PushDistances(now);
        NetProgress(now);
    }

    Vector3 Velocity()
    {
        if (_posCount < 2) return Vector3.zero;

        PositionSample newest = PositionAt(0);
        PositionSample from = PositionAt(1);

        // Walk back to the first sample at least velocitySpan old, or the oldest.
        for (int i = 1; i < _posCount; i++)
        {
            from = PositionAt(i);
            if (newest.T - from.T >= velocitySpanSeconds) break;
        }

        float dt = newest.T - from.T;
        if (dt < 1e-4f) return Vector3.zero;
        return (newest.P - from.P) * (100f / dt);
    }

    float DwellRadius(float now)
    {
        _dwellScratch.Clear();
        for (int i = 0; i < _posCount; i++)
        {
            PositionSample s = PositionAt(i);
            if (now - s.T > dwellWindowSeconds) break;
            _dwellScratch.Add(s.P * 100f);   // cm, so the sphere maths works at cm scale
        }

        debugDwellSamples = _dwellScratch.Count;
        return MinEnclosingSphere.Radius(_dwellScratch);
    }

    void NetProgress(float now)
    {
        // Oldest distance sample still inside the window.
        int oldestAge = 0;
        for (int age = 1; age < _distCount; age++)
        {
            if (now - DistTAt(age) > progressWindowSeconds) break;
            oldestAge = age;
        }

        int slot = DistSlot(oldestAge);

        // Best closure toward any outstanding goal. A goal that was NaN at
        // either end (transform destroyed) simply does not compete.
        float best = float.NaN;
        int bestGoal = -1;
        for (int i = 0; i < _goals.Count; i++)
        {
            float then = _distD[slot * MaxGoals + i];
            float closed = then - _dNow[i];
            if (float.IsNaN(closed)) continue;
            if (float.IsNaN(best) || closed > best)
            {
                best = closed;
                bestGoal = i;
            }
        }

        NetProgressCm = best;
        ProgressGoal = bestGoal >= 0 ? _goals[bestGoal] : null;
        ProgressWindowFilledSeconds = now - _distT[slot];
        PathLengthCm = PathSince(_distT[slot]);
    }

    // Distance the hand travelled since windowStart, summed sample to sample.
    float PathSince(float windowStart)
    {
        float path = 0f;
        for (int i = 1; i < _posCount; i++)
        {
            PositionSample older = PositionAt(i);
            if (older.T < windowStart) break;
            path += Vector3.Distance(PositionAt(i - 1).P, older.P);
        }
        return path * 100f;
    }

    // ── ring buffers ──────────────────────────────────────────────────────
    // Age 0 is newest.

    void PushPosition(float t, Vector3 p)
    {
        _positions[_posHead] = new PositionSample { T = t, P = p };
        _posHead = (_posHead + 1) % _positions.Length;
        if (_posCount < _positions.Length) _posCount++;
    }

    void PushDistances(float t)
    {
        _distT[_distHead] = t;
        for (int i = 0; i < MaxGoals; i++) _distD[_distHead * MaxGoals + i] = _dNow[i];
        _distHead = (_distHead + 1) % _distT.Length;
        if (_distCount < _distT.Length) _distCount++;
    }

    PositionSample PositionAt(int age)
    {
        int i = (_posHead - 1 - age) % _positions.Length;
        if (i < 0) i += _positions.Length;
        return _positions[i];
    }

    int DistSlot(int age)
    {
        int i = (_distHead - 1 - age) % _distT.Length;
        if (i < 0) i += _distT.Length;
        return i;
    }

    float DistTAt(int age) => _distT[DistSlot(age)];

    // ── inspector ─────────────────────────────────────────────────────────

    void Mirror()
    {
        TrialRunner runner = Runner();
        debugStage = runner != null ? runner.Stage.ToString() : "no TrialRunner";
        debugGoalCount = _goals.Count;
        debugNearestGoal = NearestGoal != null ? NearestGoal.name : "none";
        debugActiveHand = handSelector == null ? "no HandSelector"
                        : handSelector.IsLeft ? "Left" : "Right";

        debugDistanceToGoalCm = DistanceToGoalCm;
        debugSpeedCmPerSec = SpeedCmPerSec;
        debugCosThetaToGoal = CosThetaToGoal;
        debugClosingSpeedCmPerSec = ClosingSpeedCmPerSec;
        debugNetProgressCm = NetProgressCm;
        debugNetProgressToward = ProgressGoal != null ? ProgressGoal.name : "-";
        debugDwellRadiusCm = DwellRadiusCm;
        debugProgressWindowFilledSeconds = ProgressWindowFilledSeconds;
    }

#if UNITY_EDITOR
    void OnDrawGizmosSelected()
    {
        if (!Application.isPlaying || handSelector == null) return;
        Transform hand = handSelector.ActiveHand;
        if (hand == null) return;

        // Every outstanding goal, nearest brighter.
        for (int i = 0; i < _goals.Count; i++)
        {
            if (_goals[i] == null) continue;
            Gizmos.color = _goals[i] == NearestGoal ? Color.cyan : new Color(0f, 0.5f, 0.5f);
            Gizmos.DrawLine(hand.position, _goals[i].position);
        }

        Gizmos.color = Color.magenta;
        Gizmos.DrawRay(hand.position, VelocityCmPerSec / 100f * 0.25f);   // 0.25s ahead

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(hand.position, DwellRadiusCm / 100f);
    }
#endif
}
