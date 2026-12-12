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
    [Tooltip("On: the cube's BOTTOM sits on a slot (target slot, snap points, colour and " +
             "shape slots). Off: its centre is put on the slot, as before. Its own " +
             "shelf home slot always takes the centre, as the shelves were laid out for that.")]
    public bool snapBottomToSlot = true;

    [Header("Return to slot settings")]
    public Transform assignedSlot;

    /// <summary>The cube's own shelf slot - where it lives, whatever it is homed to now.</summary>
    public Transform DefaultSlot => _defaultSlot != null ? _defaultSlot : assignedSlot;

    [Header("References")]
    [Tooltip("The task slot. Was read through GameManager.slot.")]
    public Transform taskSlot;

    public SoundStateMachine stateMachine;

    public Grabbable _grabbable;
    public bool isBeingControlled = false;

    [Header("Color slots")]
    [Tooltip("On: a correct colour-disk hit makes the matching colour slot the " +
             "cube's home - it stays there - until it is placed correctly on the " +
             "target slot, then home is its own shelf slot again. Off: it always " +
             "returns to its own shelf slot.")]
    public bool homeToColorSlotOnHit = true;
    public Transform redSlot;
    public Transform greenSlot;
    public Transform blueSlot;

    [Header("Shape slots - blank = found under the ThirdTutorial pads")]
    public Transform sphereSlot;
    public Transform cylinderSlot;
    [Tooltip("Blank = the meshes the shape pads (ShapeEffector) use.")]
    public Mesh sphereMesh;
    public Mesh cylinderMesh;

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
        ResolveShapeStation();
    }

    // isBeingControlled makes Update return on its first line. A routine that
    // set it and was then interrupted (object disabled, coroutines stopped)
    // never cleared it, leaving the cube permanently inert - and kinematic.
    void OnEnable()
    {
        SnappingSuspended = false;
        isBeingControlled = false;
        _controlDepth = 0;
        _kinematicBeforeControl = null;
    }

    void OnDisable()
    {
        StopAllCoroutines();
        CancelInvoke(nameof(RunCheck));
        _snappedToSlot = false;
        _checkPending = false;
        IsCelebrating = false;

        // Hand the rigidbody back as the interrupted routine found it.
        _controlDepth = 0;
        Rigidbody rb = GetComponent<Rigidbody>();
        if (rb != null && _kinematicBeforeControl.HasValue) rb.isKinematic = _kinematicBeforeControl.Value;
        _kinematicBeforeControl = null;
        isBeingControlled = false;
    }

    // Take the cube away from Update and physics for a scripted animation.
    // Counted, so a shake overlapping the jump cannot hand control back while
    // the other is still running; the rigidbody's own kinematic state is
    // recorded once, by the first taker, so the last one restores the truth.
    int _controlDepth;
    bool? _kinematicBeforeControl;

    void BeginControl(Rigidbody rb)
    {
        if (_controlDepth++ == 0 && rb != null) _kinematicBeforeControl = rb.isKinematic;
        isBeingControlled = true;
        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }
    }

    void EndControl(Rigidbody rb)
    {
        if (_controlDepth > 0 && --_controlDepth > 0) return;
        if (rb != null && _kinematicBeforeControl.HasValue) rb.isKinematic = _kinematicBeforeControl.Value;
        _kinematicBeforeControl = null;
        isBeingControlled = false;
    }

    /// <summary>
    /// A tutorial is moving this cube: no snapping and no sending home, so it
    /// stays wherever it is put. Physics is untouched. Cleared on disable.
    /// </summary>
    public bool SnappingSuspended { get; set; }

    void Update()
    {
        if (isBeingControlled || SnappingSuspended) return;

        // Only the owner runs snap-detection / position writes, to avoid
        // fighting NetworkTransform. Audio triggers below are broadcast
        // via RPC specifically so the non-owner still hears them.
        if (!IsOwner) return;

        bool isGrabbed = _grabbable != null &&
                        _grabbable.GrabPoints != null &&
                        _grabbable.GrabPoints.Count > 0;

        bool justReleased = !isGrabbed && _wasGrabbed;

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

        // Released on a colour shelf slot: judge it there, once, on the
        // release frame - not every frame it later sits there as its home.
        if (justReleased && TryPlaceOnStationSlot()) return;

        // Placed on the target slot and waiting to be judged: hold it there.
        // Without this, physics nudged the cube off the thin slot, the
        // distance check below sent it home, and the judgement then ran
        // anyway - so the cube vanished home and reappeared to celebrate.
        if (_checkPending && taskSlot != null)
        {
            transform.rotation = _originalRotation;
            transform.position = SnapPosition(taskSlot);
            Rigidbody held = GetComponent<Rigidbody>();
            if (held != null)
            {
                held.linearVelocity = Vector3.zero;
                held.angularVelocity = Vector3.zero;
            }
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
            transform.rotation = _originalRotation;
            transform.position = SnapPosition(assignedSlot);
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
            transform.rotation = _originalRotation;
            transform.position = SnapPosition(closestSnapPoint);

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
                CubeQuestDebug.Log("[CubeQuest/Place] no LetterBox on this cube - cannot judge.", this);
            return;
        }

        if (CQSessionState.Instance == null ||
            !CQSessionState.Instance.TryGetCurrentSpec(out LevelSpec spec))
        {
            // No level loaded - free play, a tutorial, or the set ran out.
            if (verbosePlacement)
                CubeQuestDebug.Log($"[CubeQuest/Place] dropped '{lb.letter}' but no level spec is loaded " +
                          "(free play, tutorial, or the set ran out) - not judged.", this);

            _snappedToSlot = false;
            return;
        }

        MatchResult result = TaskRules.Judge(lb.letter, lb.colorName, lb.meshName, spec);

        if (verbosePlacement)
            CubeQuestDebug.Log($"[CubeQuest/Place] got letter='{lb.letter}' colour='{lb.colorName}' mesh='{lb.meshName}' | " +
                      $"wanted letter='{spec.Letter}' colour='{spec.Color}' mesh='{spec.Mesh}' | " +
                      $"letter={result.Letter} colour={result.Color} shape={result.Shape} " +
                      $"=> {(result.All ? "CORRECT" : "WRONG")}", this);

        // Assist level: independent if no support was shown this trial,
        // otherwise assisted, with the highest rung reached in the value column.
        int peakRung = TrialRunner.Instance != null ? TrialRunner.Instance.PeakAssistRung : 0;
        string outcome = !result.All ? result.ToString()
                       : peakRung == 0 ? "correct_independent"
                       : "correct_assisted";
        SessionLogger.Instance?.LogEvent("placement", lb.letter, outcome, peakRung);

        if (result.All)
        {
            // Order matters:
            //   1. home back to the shelf slot NOW, locally - not via the Rpc
            //      alone - so nothing can send the cube to the colour slot;
            //   2. start the jump HERE, on the task slot, before EndTrial, so
            //      TearDown sees a celebrating cube and leaves it where it is;
            //   3. the jump's own SendHome takes it home when it lands.
            ResetHome();

            // Jump ON the task slot, wherever anything else has put the cube.
            if (taskSlot != null)
            {
                transform.rotation = _originalRotation;
                transform.position = SnapPosition(taskSlot);
            }

            if (verbosePlacement)
                CubeQuestDebug.Log($"[CubeQuest/Place] correct - jumping at '{(taskSlot != null ? taskSlot.name : "-")}', " +
                          $"then home to '{(assignedSlot != null ? assignedSlot.name : "-")}'.", this);

            JumpSpin();
            PlayCorrectPlacedRpc();

            TrialRunner.Instance?.EndTrial(true);

            // IsOwner/IsServer are logged because AdvanceLevel writes a
            // server-authority NetworkVariable. If a client owns this cube,
            // the write is refused and the level silently will not change -
            // which looks exactly like a judging failure from the outside.
            if (verbosePlacement)
                CubeQuestDebug.Log($"[CubeQuest/Place] calling AdvanceLevel " +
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

    /// <summary>
    /// Where the cube's pivot goes to sit on `slot`: with snapBottomToSlot, raised
    /// so the bottom of its visible mesh (cube, sphere or cylinder, at its current
    /// rotation) is on the slot; otherwise the slot itself. Its own shelf home
    /// slot always gets the centre.
    /// </summary>
    public Vector3 SnapPosition(Transform slot)
    {
        if (slot == null) return transform.position;
        if (!snapBottomToSlot || slot == DefaultSlot) return slot.position;
        return slot.position + Vector3.up * PivotAboveBottom();
    }

    // Pivot height above the lowest point of the visible mesh, at the current rotation.
    public float PivotAboveBottom()
    {
        LetterBox lb = GetComponentInChildren<LetterBox>();
        Renderer r = lb != null && lb._mr != null ? lb._mr : null;
        if (r == null) { Transform v = transform.Find("Visual"); if (v != null) r = v.GetComponent<Renderer>(); }
        if (r == null) return 0f;
        MeshFilter mf = r.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null) return transform.position.y - r.bounds.min.y;

        // From the mesh, not Renderer.bounds: exact for the rotation just set this frame.
        Bounds b = mf.sharedMesh.bounds;
        Matrix4x4 m = r.transform.localToWorldMatrix;
        float minY = float.PositiveInfinity;
        for (int i = 0; i < 8; i++)
        {
            Vector3 c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            minY = Mathf.Min(minY, m.MultiplyPoint3x4(c).y);
        }
        return transform.position.y - minY;
    }

    public void SendHome()
    {
        _snappedToSlot = false;
        _checkPending = false;
        CancelInvoke(nameof(RunCheck));
        if (assignedSlot != null)
        {
            transform.rotation = _originalRotation;
            transform.position = SnapPosition(assignedSlot);
        }
    }

    /// <summary>
    /// True while the correct-placement jump is playing. TrialRunner's
    /// teardown leaves a celebrating cube alone; the jump sends it home itself
    /// when it lands.
    /// </summary>
    public bool IsCelebrating { get; private set; }

    public void JumpSpin(float hopHeight = 0.12f, float hopDuration = 0.45f)
    {
        IsCelebrating = true;   // set before the first yield, so a same-frame EndTrial sees it
        StartCoroutine(JumpSpinRoutine(hopHeight, hopDuration));
    }

    IEnumerator JumpSpinRoutine(float hopHeight, float hopDuration)
    {
        IsCelebrating = true;
        // Pause Update's snapping and physics so gravity doesn't fight the hop.
        Rigidbody rb = GetComponent<Rigidbody>();
        BeginControl(rb);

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

        // Home is the shelf slot by now; re-assert it in case a late Rpc or a
        // disk touched during the hop changed it.
        assignedSlot = _defaultSlot;
        SendHome();
        EndControl(rb);
        IsCelebrating = false;
    }

    public void Shake(float duration = 0.5f, float strength = 0.02f, float speed = 60f)
    {
        StartCoroutine(ShakeRoutine(duration, strength, speed));
    }

    IEnumerator ShakeRoutine(float duration, float strength, float speed)
    {
        Rigidbody rb = GetComponent<Rigidbody>();
        BeginControl(rb);   // stops Update() from snapping during the shake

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

        SendHome();
        EndControl(rb);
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
            CubeQuestDebug.Log($"[CubeQuest/Place] colour disk '{color}' hit by '{lb.letter}' | " +
                      $"correctLetter={correctLetter} correctColour={correctColor}", this);

        if (correctLetter && correctColor && homeToColorSlotOnHit)
            SetHomeSlotRpc(color);
    }

    // ── placing on a colour or shape shelf slot ───────────────────────────
    // The station slots are put-down places of their own: releasing the cube
    // on one is the same as touching that disk or pad, judged once.
    //   right cube, the colour/shape this level wants -> change it, stay, new home
    //   anything else during a trial                  -> shake, wrong sound, home
    //   no trial (tutorial, free play)                -> not handled here

    static readonly string[] Colors = { "red", "green", "blue" };
    static readonly string[] Shapes = { "sphere", "cylinder" };

    static bool IsShape(string kind) => kind == "sphere" || kind == "cylinder";

    /// <summary>True if the release was on a station slot and has been dealt with.</summary>
    bool TryPlaceOnStationSlot()
    {
        string kind = NearestStationSlot(out Transform slot);
        if (kind == null) return false;

        if (CQSessionState.Instance == null ||
            !CQSessionState.Instance.TryGetCurrentSpec(out LevelSpec spec))
            return false;

        LetterBox lb = GetComponentInChildren<LetterBox>();
        if (lb == null) return false;

        bool shape = IsShape(kind);
        bool correctLetter = TaskRules.LetterMatches(lb.letter, spec);
        bool correctKind = shape ? TaskRules.IsTargetShape(kind, spec)
                                 : TaskRules.IsTargetColor(kind, spec);
        bool correct = correctLetter && correctKind;

        if (verbosePlacement)
            CubeQuestDebug.Log($"[CubeQuest/Place] '{lb.letter}' placed on the {kind} slot | " +
                      $"wanted letter='{spec.Letter}' colour='{spec.Color}' mesh='{spec.Mesh}' | " +
                      $"=> {(correct ? (shape ? "RESHAPE" : "RECOLOUR") : "WRONG")}", this);

        // Every attempt, so wrong ones are a filter: outcome is correct,
        // wrong_kind (not the colour/shape the level wants), wrong_cube, or both.
        string outcome = correct ? "correct"
                       : !correctLetter && !correctKind ? "wrong_cube_and_kind"
                       : !correctLetter ? "wrong_cube" : "wrong_kind";
        SessionLogger.Instance?.LogEvent("station_place", kind,
            $"{outcome} | cube {lb.letter} | wanted {spec.Letter} {(shape ? spec.Mesh : spec.Color)}", correct ? 1f : 0f);

        transform.rotation = _originalRotation;
        transform.position = SnapPosition(slot);

        if (correct)
        {
            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            assignedSlot = slot;             // now, locally - the Rpc covers the other machine
            if (shape) ApplyShapeRpc(kind);
            else ApplyColorRpc(kind);
            SetHomeSlotRpc(kind);
        }
        else
        {
            if (shape) PlayWrongShapeRpc();
            else PlayWrongColorRpc();
            Shake();                          // shakes on the slot, then SendHome
        }

        return true;
    }

    /// <summary>The kind of the visible station slot within snapDistance, or null.</summary>
    string NearestStationSlot(out Transform nearest)
    {
        nearest = null;
        string best = null;
        float bestDistance = snapDistance;

        foreach (string[] kinds in new[] { Colors, Shapes })
        foreach (string k in kinds)
        {
            Transform s = GetStationSlot(k);
            if (s == null || !s.gameObject.activeInHierarchy) continue;   // station hidden this set

            float d = Vector3.Distance(transform.position, s.position);
            if (d <= bestDistance)
            {
                bestDistance = d;
                best = k;
                nearest = s;
            }
        }
        return best;
    }

    // On every machine, so both see the new colour. LetterBox reads its
    // colour name back from the material, so this is all judging needs.
    [Rpc(SendTo.ClientsAndHost)]
    void ApplyColorRpc(string colorName)
    {
        LetterBox lb = GetComponentInChildren<LetterBox>();
        if (lb == null || lb._mr == null) return;

        lb._mr.material.color = colorName switch
        {
            "red" => Color.red,
            "green" => Color.green,
            "blue" => Color.blue,
            _ => lb._mr.material.color
        };
    }

    // Same as the pad (ShapeEffector): swap the Visual's mesh and set its
    // scale. LetterBox reads the shape name back from the mesh.
    [Rpc(SendTo.ClientsAndHost)]
    void ApplyShapeRpc(string shapeName)
    {
        LetterBox lb = GetComponentInChildren<LetterBox>();
        if (lb == null || lb._mf == null) return;

        Mesh mesh = shapeName == "sphere" ? sphereMesh : cylinderMesh;
        if (mesh == null)
        {
            Debug.LogWarning($"[SnapToPoint] No {shapeName} mesh found - shape unchanged.", this);
            return;
        }

        lb._mf.mesh = mesh;
        lb._mf.transform.localScale = shapeName == "sphere"
            ? new Vector3(1f, 1.3f, 1f)
            : Vector3.one;
    }

    [Rpc(SendTo.ClientsAndHost)]
    void SetHomeSlotRpc(string kind)
    {
        Transform slot = GetStationSlot(kind);
        if (slot == null)
        {
            Debug.LogWarning($"[SnapToPoint] No slot for '{kind}', home unchanged.", this);
            return;
        }

        assignedSlot = slot;
    }

    Transform GetStationSlot(string kind)
    {
        switch (kind)
        {
            case "red": return redSlot;
            case "green": return greenSlot;
            case "blue": return blueSlot;
            case "sphere": return sphereSlot;
            case "cylinder": return cylinderSlot;
            default: return null;
        }
    }

    // Blank shape-slot and mesh fields are filled from the scene: the slots
    // are the "Slot" under each ThirdTutorial pad, the meshes the pads'.
    void ResolveShapeStation()
    {
        if (sphereSlot == null || cylinderSlot == null)
        {
            ThirdTutorial t3 = FindFirstObjectByType<ThirdTutorial>(FindObjectsInactive.Include);
            if (t3 != null)
            {
                if (sphereSlot == null) sphereSlot = FindDeep(t3.sphereShape, "Slot");
                if (cylinderSlot == null) cylinderSlot = FindDeep(t3.cylinderShape, "Slot");
            }
        }

        if (sphereMesh == null || cylinderMesh == null)
        {
            // The pads' own meshes, so a cube changed on a slot matches one
            // changed by touching the pad.
            foreach (ShapeEffector pad in FindObjectsByType<ShapeEffector>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (sphereMesh == null) sphereMesh = pad.sphereMesh;
                if (cylinderMesh == null) cylinderMesh = pad.cylinderMesh;
            }
        }
    }

    static Transform FindDeep(Transform root, string childName)
    {
        if (root == null) return null;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            if (t != root && t.name == childName) return t;
        return null;
    }

    public void ResetHome()
    {
        // Applied here immediately, then on the other machine by the Rpc.
        assignedSlot = _defaultSlot;
        ResetHomeRpc();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void ResetHomeRpc()
    {
        assignedSlot = _defaultSlot;
    }
}