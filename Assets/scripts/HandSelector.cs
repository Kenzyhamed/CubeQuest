using System;
using UnityEngine;

/// <summary>
/// Picks the one hand the intervention engine measures. Everything downstream
/// (distance, speed, progress toward the goal) is computed from ActiveHand
/// alone, so the picture is always of a single hand rather than the nearer
/// hand's distance paired with the faster hand's speed.
///
/// Order:
///   1. A hand holding a cube - regardless of the Handedness setting.
///   2. The dominant hand, if Handedness is Left or Right.
///   3. Auto: whichever hand has moved more over the last energyWindowSeconds.
///
/// Rules 1 and 2 switch immediately - a grab is a discrete event and cannot
/// flap. Rule 3 needs the challenger to keep winning for switchHoldSeconds.
///
/// Drives detection only. Both hands are still logged in full, so the choice
/// made here never limits what can be reanalysed later.
///
/// Put on the same object as ParticipantStateTracker. Runs before it so the
/// tracker reads this frame's choice.
/// </summary>
[DefaultExecutionOrder(-50)]
public class HandSelector : MonoBehaviour
{
    [Tooltip("Left blank, taken from this GameObject. The hand transforms come " +
             "from here so they are only assigned once.")]
    [SerializeField] ParticipantStateTracker tracker;

    [Tooltip("Set per participant. Auto picks the hand doing more.")]
    [SerializeField] Handedness handedness = Handedness.Auto;

    [Header("auto selection")]
    [Tooltip("How far back motion is summed when comparing the two hands.")]
    [SerializeField] float energyWindowSeconds = 2f;

    [Tooltip("Position samples per second. Timer-driven, so the window means " +
             "the same thing at any framerate.")]
    [SerializeField, Range(10f, 90f)] float sampleHz = 30f;

    [Tooltip("How long the other hand must keep winning before it takes over.")]
    [SerializeField] float switchHoldSeconds = 0.5f;

    [Tooltip("The other hand must have moved this many times more than the " +
             "active one to count as winning. Stops two similar hands trading " +
             "places.")]
    [SerializeField] float switchRatio = 1.5f;

    [Tooltip("Path length (cm) over the window below which a hand counts as " +
             "idle. If the challenger is under this it cannot take over - " +
             "tracking jitter alone must never move the selection.")]
    [SerializeField] float minEnergyCm = 3f;

    [Header("debug")]
    [Tooltip("Log every switch, tagged [CubeQuest/Hand].")]
    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] string debugActiveHand = "-";
    [SerializeField] string debugReason = "-";
    [SerializeField] float debugLeftEnergyCm;
    [SerializeField] float debugRightEnergyCm;
    [SerializeField] float debugChallengeSeconds;

    // ── reads ─────────────────────────────────────────────────────────────

    public bool IsLeft { get; private set; }

    public Transform ActiveHand =>
        tracker == null ? null : IsLeft ? tracker.LeftHand : tracker.RightHand;

    public Handedness Handedness
    {
        get => handedness;
        set => handedness = value;
    }

    /// <summary>Path length of each hand over the window, in cm.</summary>
    public float LeftMotionEnergyCm { get; private set; }
    public float RightMotionEnergyCm { get; private set; }

    /// <summary>Fired on every switch with the new IsLeft.</summary>
    public event Action<bool> ActiveHandChanged;

    // ── internals ─────────────────────────────────────────────────────────

    float[] _leftSteps, _rightSteps;   // cm moved per sample, ring buffers
    int _head, _filled;
    Vector3 _lastLeft, _lastRight;
    bool _hasPrevious;
    float _sampleAccumulator;
    float _challengeTimer;

    void Awake()
    {
        if (tracker == null) tracker = GetComponent<ParticipantStateTracker>();
        IsLeft = handedness == Handedness.Left;
        AllocateBuffers();
        Mirror("initial");
    }

    void OnValidate()
    {
        if (switchRatio < 1f) switchRatio = 1f;
        if (energyWindowSeconds < 0.1f) energyWindowSeconds = 0.1f;
    }

    void AllocateBuffers()
    {
        int n = Mathf.Max(2, Mathf.CeilToInt(energyWindowSeconds * sampleHz));
        _leftSteps = new float[n];
        _rightSteps = new float[n];
        _head = 0;
        _filled = 0;
        _hasPrevious = false;
    }

    void Update()
    {
        if (tracker == null || tracker.LeftHand == null || tracker.RightHand == null)
            return;

        Sample();
        Decide();
    }

    // ── motion energy ─────────────────────────────────────────────────────

    void Sample()
    {
        float interval = 1f / Mathf.Max(sampleHz, 1f);
        _sampleAccumulator += Time.deltaTime;
        if (_sampleAccumulator < interval) return;

        _sampleAccumulator -= interval;
        if (_sampleAccumulator > interval) _sampleAccumulator = 0f; // caught a hitch

        Vector3 l = tracker.LeftHand.position;
        Vector3 r = tracker.RightHand.position;

        // First sample has nothing to diff against and would read as a jump
        // from the origin.
        if (_hasPrevious)
        {
            _leftSteps[_head] = Vector3.Distance(l, _lastLeft) * 100f;
            _rightSteps[_head] = Vector3.Distance(r, _lastRight) * 100f;
            _head = (_head + 1) % _leftSteps.Length;
            if (_filled < _leftSteps.Length) _filled++;

            // Summed fresh each sample - 60 floats, and no running-sum drift.
            float ls = 0f, rs = 0f;
            for (int i = 0; i < _filled; i++)
            {
                ls += _leftSteps[i];
                rs += _rightSteps[i];
            }
            LeftMotionEnergyCm = ls;
            RightMotionEnergyCm = rs;
        }

        _lastLeft = l;
        _lastRight = r;
        _hasPrevious = true;
    }

    // ── selection ─────────────────────────────────────────────────────────

    void Decide()
    {
        // 1. Holding beats everything.
        bool? holding = tracker.HoldingHandIsLeft;
        if (holding.HasValue)
        {
            _challengeTimer = 0f;
            SetActive(holding.Value, "holding");
            return;
        }

        // 2. A set dominant hand.
        if (handedness != Handedness.Auto)
        {
            _challengeTimer = 0f;
            SetActive(handedness == Handedness.Left, "dominant");
            return;
        }

        // 3. Auto: the other hand must clearly out-move this one, and keep
        // doing so for switchHoldSeconds.
        float current = IsLeft ? LeftMotionEnergyCm : RightMotionEnergyCm;
        float other = IsLeft ? RightMotionEnergyCm : LeftMotionEnergyCm;

        bool otherWins = other >= minEnergyCm && other > current * switchRatio;

        if (otherWins)
        {
            _challengeTimer += Time.deltaTime;
            if (_challengeTimer >= switchHoldSeconds)
            {
                _challengeTimer = 0f;
                SetActive(!IsLeft, "motion");
            }
        }
        else
        {
            _challengeTimer = 0f;
        }

        debugChallengeSeconds = _challengeTimer;
        debugLeftEnergyCm = LeftMotionEnergyCm;
        debugRightEnergyCm = RightMotionEnergyCm;
    }

    void SetActive(bool left, string reason)
    {
        debugLeftEnergyCm = LeftMotionEnergyCm;
        debugRightEnergyCm = RightMotionEnergyCm;
        debugChallengeSeconds = _challengeTimer;

        if (left == IsLeft)
        {
            debugReason = reason;
            return;
        }

        IsLeft = left;
        Mirror(reason);

        if (verboseLogging)
            CubeQuestDebug.Log($"[CubeQuest/Hand] active -> {(left ? "left" : "right")} ({reason}) " +
                      $"L {LeftMotionEnergyCm:F1}cm R {RightMotionEnergyCm:F1}cm", this);

        ActiveHandChanged?.Invoke(left);
    }

    void Mirror(string reason)
    {
        debugActiveHand = IsLeft ? "Left" : "Right";
        debugReason = reason;
    }

    /// <summary>
    /// Clear the motion history - between participants, or after a recenter,
    /// which would otherwise read as one enormous step on both hands.
    /// </summary>
    public void ResetHistory()
    {
        AllocateBuffers();
        LeftMotionEnergyCm = 0f;
        RightMotionEnergyCm = 0f;
        _challengeTimer = 0f;
    }
}
