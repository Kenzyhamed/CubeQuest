using UnityEngine;
using Oculus.Interaction;
using Unity.Netcode;
using System.Collections;

/// <summary>
/// A cube's own behaviour: snapping to points, returning home, and the
/// celebration and rejection animations.
///
/// Also judges a placement on the task slot and announces the result. Splitting
/// that into a separate PlacementJudge is still worth doing - it is two jobs in
/// one file - but repointing it off GameManager was the part that mattered,
/// since that was the last thing keeping GameManager alive.
///
/// Judging asks TaskRules against the current LevelSpec, rather than reading
/// the answer out of a UI label as it used to.
/// </summary>
public class SnapToPoint : NetworkBehaviour
{
    public Transform[] snapPoints;
    public float snapDistance = 0.5f;

    [Header("Return to slot settings")]
    public Transform assignedSlot;

    [Header("References")]
    [Tooltip("The task slot. Was read through GameManager.slot.")]
    public Transform taskSlot;

    public SoundStateMachine stateMachine;

    public Grabbable _grabbable;
    public bool isBeingControlled = false;

    [Header("Color slots")]
    public Transform redSlot;
    public Transform greenSlot;
    public Transform blueSlot;

    [Header("Debug")]
    [Tooltip("Logs every judged placement to the console, tagged [CubeQuest/Place]. " +
             "Turn this off before real sessions.")]
    public bool verbosePlacement = true;

    Transform _defaultSlot;
    bool _snappedToSlot = false;
    bool _checkPending = false;
    bool _wasGrabbed = false;
    Quaternion _originalRotation;

    void Start()
    {
        _grabbable = GetComponentInParent<Grabbable>()
                  ?? GetComponentInChildren<Grabbable>()
                  ?? GetComponent<Grabbable>();

        _originalRotation = transform.rotation;
        _defaultSlot = assignedSlot;
    }

    void Update()
    {
        if (isBeingControlled) return;

        // Only the owner runs snap-detection / position writes, to avoid
        // fighting NetworkTransform. Audio triggers below are broadcast
        // via RPC specifically so the non-owner still hears them.
        if (!IsOwner) return;

        bool isGrabbed = _grabbable != null &&
                        _grabbable.GrabPoints != null &&
                        _grabbable.GrabPoints.Count > 0;

        if (isGrabbed && !_wasGrabbed)
            _wasGrabbed = true;

        if (!isGrabbed) _wasGrabbed = false;

        if (isGrabbed)
        {
            _snappedToSlot = false;
            _checkPending = false;
            CancelInvoke(nameof(RunCheck));
            return;
        }

        bool isNearSnap = false;
        if (snapPoints != null)
        {
            foreach (Transform point in snapPoints)
            {
                if (point == null) continue;
                if (Vector3.Distance(transform.position, point.position) <= snapDistance)
                {
                    isNearSnap = true;
                    break;
                }
            }
        }

        if (!isNearSnap && assignedSlot != null)
        {
            transform.position = assignedSlot.position;
            transform.rotation = _originalRotation;
            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            return;
        }

        if (snapPoints == null || snapPoints.Length == 0) return;

        Transform closestSnapPoint = null;
        float closestDistance = Mathf.Infinity;

        foreach (Transform point in snapPoints)
        {
            if (point == null) continue;
            float distance = Vector3.Distance(transform.position, point.position);
            if (distance < closestDistance)
            {
                closestDistance = distance;
                closestSnapPoint = point;
            }
        }

        if (closestSnapPoint != null && closestDistance < snapDistance)
        {
            transform.position = closestSnapPoint.position;
            transform.rotation = _originalRotation;

            if (!_snappedToSlot && !_checkPending && taskSlot != null &&
                closestSnapPoint == taskSlot)
            {
                _snappedToSlot = true;
                _checkPending = true;
                Invoke(nameof(RunCheck), 1f);
            }
        }
    }

    void RunCheck()
    {
        _checkPending = false;

        LetterBox lb = GetComponentInChildren<LetterBox>();
        if (lb == null)
        {
            if (verbosePlacement)
                Debug.Log("[CubeQuest/Place] no LetterBox on this cube - cannot judge.", this);
            return;
        }

        if (CQSessionState.Instance == null ||
            !CQSessionState.Instance.TryGetCurrentSpec(out LevelSpec spec))
        {
            // No level loaded - free play, a tutorial, or the set ran out.
            if (verbosePlacement)
                Debug.Log($"[CubeQuest/Place] dropped '{lb.letter}' but no level spec is loaded " +
                          "(free play, tutorial, or the set ran out) - not judged.", this);

            _snappedToSlot = false;
            return;
        }

        MatchResult result = TaskRules.Judge(lb.letter, lb.colorName, lb.meshName, spec);

        if (verbosePlacement)
            Debug.Log($"[CubeQuest/Place] got letter='{lb.letter}' colour='{lb.colorName}' mesh='{lb.meshName}' | " +
                      $"wanted letter='{spec.Letter}' colour='{spec.Color}' mesh='{spec.Mesh}' | " +
                      $"letter={result.Letter} colour={result.Color} shape={result.Shape} " +
                      $"=> {(result.All ? "CORRECT" : "WRONG")}", this);

        SessionLogger.Instance?.LogEvent("placement", lb.letter,
                                         result.All ? "correct" : result.ToString());

        if (result.All)
        {
            ResetHome();
            TrialRunner.Instance?.EndTrial(true);

            PlayCorrectPlacedRpc();
            JumpSpin();

            // IsOwner/IsServer are logged because AdvanceLevel writes a
            // server-authority NetworkVariable. If a client owns this cube,
            // the write is refused and the level silently will not change -
            // which looks exactly like a judging failure from the outside.
            if (verbosePlacement)
                Debug.Log($"[CubeQuest/Place] calling AdvanceLevel " +
                          $"(IsOwner={IsOwner}, IsServer={IsServer}, OwnerClientId={OwnerClientId}).", this);

            PhaseDirector.Instance?.AdvanceLevel();
            _snappedToSlot = false;
        }
        else
        {
            // The old `if (condition == "A")` gate is gone. `condition` was
            // declared and never assigned, so wrong-placement audio had never
            // played in any condition.
            if (!result.Letter) PlayWrongPlacedRpc();
            else if (!result.Color) PlayWrongColorRpc();
            else if (!result.Shape) PlayWrongShapeRpc();

            Shake();
            _snappedToSlot = false;
        }
    }

    // ── Audio broadcasts ──────────────────────────────────────────────────
    // Called only by the owner (RunCheck only ever runs there), but SendTo
    // makes the resulting sound play on every machine's own local
    // stateMachine/AudioSource — not just the owner's.
    [Rpc(SendTo.ClientsAndHost)]
    void PlayCorrectPlacedRpc()
    {
        if (stateMachine != null) stateMachine.OnCorrectPlaced();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void PlayWrongPlacedRpc()
    {
        if (stateMachine != null) stateMachine.OnWrongPlaced();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void PlayWrongColorRpc()
    {
        if (stateMachine != null) stateMachine.OnWrongColorHit();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void PlayWrongShapeRpc()
    {
        if (stateMachine != null) stateMachine.OnWrongShapeHit();
    }

    public void SendHome()
    {
        _snappedToSlot = false;
        _checkPending = false;
        CancelInvoke(nameof(RunCheck));
        if (assignedSlot != null)
        {
            transform.position = assignedSlot.position;
            transform.rotation = _originalRotation;
        }
    }

    public void JumpSpin(float hopHeight = 0.12f, float hopDuration = 0.45f)
    {
        StartCoroutine(JumpSpinRoutine(hopHeight, hopDuration));
    }

    IEnumerator JumpSpinRoutine(float hopHeight, float hopDuration)
    {
        isBeingControlled = true; // stops Update() from snapping during the animation

        // Pause physics so gravity doesn't fight the hop
        Rigidbody rb = GetComponent<Rigidbody>();
        bool wasKinematic = false;
        if (rb != null)
        {
            wasKinematic = rb.isKinematic;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }

        Vector3 start = transform.position;
        Quaternion startRot = transform.rotation;

        // Hop 1: clockwise, Hop 2: anticlockwise (viewed from above)
        for (int hop = 0; hop < 2; hop++)
        {
            float direction = hop == 0 ? 1f : -1f;

            for (float e = 0f; e < hopDuration; e += Time.deltaTime)
            {
                float p = e / hopDuration;
                transform.position = start + Vector3.up * (4f * hopHeight * p * (1f - p)); // up then down
                transform.rotation = Quaternion.AngleAxis(direction * 360f * p, Vector3.up) * startRot;
                yield return null;
            }
            transform.position = start;
            transform.rotation = startRot;
        }

        if (rb != null) rb.isKinematic = wasKinematic;
        SendHome();
        isBeingControlled = false;
    }

    public void Shake(float duration = 0.5f, float strength = 0.02f, float speed = 60f)
    {
        StartCoroutine(ShakeRoutine(duration, strength, speed));
    }

    IEnumerator ShakeRoutine(float duration, float strength, float speed)
    {
        isBeingControlled = true; // stops Update() from snapping during the shake

        Rigidbody rb = GetComponent<Rigidbody>();
        bool wasKinematic = false;
        if (rb != null)
        {
            wasKinematic = rb.isKinematic;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }

        Vector3 start = transform.position;
        Quaternion startRot = transform.rotation;

        for (float e = 0f; e < duration; e += Time.deltaTime)
        {
            // Fast side-to-side jolts with a little random jitter and twist
            float side = Mathf.Sin(e * speed) * strength;
            Vector3 jitter = Random.insideUnitSphere * strength * 0.3f;
            transform.position = start + transform.right * side + jitter;
            transform.rotation = startRot * Quaternion.Euler(0f, 0f, Mathf.Sin(e * speed * 1.3f) * 8f);
            yield return null;
        }

        transform.position = start;
        transform.rotation = startRot;

        if (rb != null) rb.isKinematic = wasKinematic;
        SendHome();
        isBeingControlled = false;
    }

    /// <summary>
    /// A colour disk was hit. If it was the right cube and the disk this level
    /// asks for, this cube's home slot moves to the matching colour slot.
    /// </summary>
    public void OnColorHit(string colorName)
    {
        if (CQSessionState.Instance == null ||
            !CQSessionState.Instance.TryGetCurrentSpec(out LevelSpec spec)) return;

        LetterBox lb = GetComponentInChildren<LetterBox>();
        if (lb == null) return;

        string color = colorName.ToLower();
        bool correctLetter = TaskRules.LetterMatches(lb.letter, spec);

        // IsTargetColor, not ColorMatches: this asks "is this the disk the
        // level wants", which is false on a grey level. ColorMatches judges a
        // placement and passes anything when the target is grey.
        bool correctColor = TaskRules.IsTargetColor(color, spec);

        if (verbosePlacement)
            Debug.Log($"[CubeQuest/Place] colour disk '{color}' hit by '{lb.letter}' | " +
                      $"correctLetter={correctLetter} correctColour={correctColor}", this);

        if (correctLetter && correctColor)
            SetHomeSlotRpc(color);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void SetHomeSlotRpc(string colorName)
    {
        Transform slot = GetColorSlot(colorName);
        if (slot == null)
        {
            Debug.LogWarning($"[SnapToPoint] No slot for colour '{colorName}', home unchanged.", this);
            return;
        }

        assignedSlot = slot;
    }

    Transform GetColorSlot(string colorName)
    {
        switch (colorName)
        {
            case "red": return redSlot;
            case "green": return greenSlot;
            case "blue": return blueSlot;
            default: return null;
        }
    }

    public void ResetHome()
    {
        ResetHomeRpc();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void ResetHomeRpc()
    {
        assignedSlot = _defaultSlot;
    }
}