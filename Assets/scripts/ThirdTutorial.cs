using UnityEngine;
using TMPro;
using System.Collections;
using Pose = ArmGuideCubeToItsSlot.Pose;

public class ThirdTutorial : MonoBehaviour
{
    [Header("Audio")]
    public AudioSource audioSource;
    public AudioClip introVoiceover;
    [Tooltip("Optional. Played after the narration ends, before practice starts. " +
             "Practice waits for it to finish; cubes stay locked while it plays.")]
    public AudioClip beforePracticeClip;

    [Header("Target Letter Display")]
    public GameObject targetLetterDisplay;

    [Header("Slot")]
    public GameObject yellowSlot;

    [Header("M Cube")]
    public GameObject mCube;
    [Tooltip("Seconds the hand takes to carry the M cube from one place to another.")]
    public float moveDuration = 1.5f;

    [Header("Blink Settings")]
    public float slowBlinkInterval = 0.4f;

    // Also read by SnapToPoint, which finds each pad's "Slot" under these.
    [Header("Shapes")]
    public Transform sphereShape;
    public Transform cylinderShape;
    public Transform shapePanel;

    [Header("Colour (the first hit)")]
    [Tooltip("The blue disk the M cube is hit against first. Blank = SecondTutorial's.")]
    public Transform blueDisk;
    [Tooltip("The colour the M cube turns when it hits the blue disk.")]
    public Color hitColor = Color.blue;

    [Header("Guide Hand")]
    [Tooltip("The action hand. Blank = found in the scene.")]
    public ArmGuideCubeToItsSlot armGuide;
    [Tooltip("Where the hand sits relative to the M cube's centre (metres).")]
    public Vector3 handOffset = new Vector3(0f, -0.04f, -0.07f);
    [Tooltip("How much of each grab / release motion the hand plays: 0.5 = the first half.")]
    [Range(0.1f, 1f)] public float motionFraction = 0.5f;

    [Header("Hit")]
    [Tooltip("How far in front of the pad the cube waits before a hit (metres). Only Z " +
             "is used: the hit travels straight in along Z, in line with the middle " +
             "of the disk / pad. Flip the sign if it comes from the wrong side.")]
    public Vector3 hitApproachOffset = new Vector3(0f, 0f, -0.12f);
    [Tooltip("Gap between the cube's bottom and the pad's / disk's surface at the hit " +
             "(metres): the hit skims just above the shelf. 0 = touching; negative = into it.")]
    public float hitSurfaceOffset = -0.02f;
    [Tooltip("Seconds for the hit: in to the pad and back out.")]
    public float hitSeconds = 0.6f;
    [Tooltip("How high above the sphere pad's surface the cube's centre sits when " +
             "the M cube has no Sphere Slot.")]
    public float restHeightAbovePad = 0.04f;
    [Tooltip("Seconds the cube sits on the target slot before the hand goes and the cube returns.")]
    public float slotStaySeconds = 1f;

    [Header("Practice")]
    [Tooltip("The LevelSet practised when the demo ends (tut3).")]
    [SerializeField] private LevelSet practiceSet;

    [Tooltip("Shows the target shape. Blank = found in the scene.")]
    [SerializeField] private TargetDisplay targetDisplay;

    float _t0;

    // ── abandon ───────────────────────────────────────────────────────────
    // Any dashboard button abandons whatever is running (PhaseDirector.
    // AbandonEverything). A tutorial that keeps going would hand over to its
    // practice set later and hijack whatever was pressed since.

    bool _running;
    readonly System.Collections.Generic.HashSet<GameObject> _blinkHidden =
        new System.Collections.Generic.HashSet<GameObject>();

    /// <summary>Stops the timeline and its narration, and undoes the demo's changes.</summary>
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        StopAllCoroutines();
        if (audioSource != null) audioSource.Stop();
        foreach (GameObject go in _blinkHidden) if (go != null) go.SetActive(true);
        _blinkHidden.Clear();
        if (Hand() != null) Hand().Hide();
        PutMCubeBack();
        CubeQuestDebug.Log($"[CubeQuest/Tutorial] {GetType().Name} abandoned", this);
    }

    public void Play()
    {
        Stop();   // pressed again: start over
        _running = true;
        // Locked from the first word: not grabbable while the narration plays
        // (unlocked in RunTimeline once it has finished).
        PhaseDirector.Instance.SetCubesGrabbable(false);
        // This timeline runs on every machine (PhaseDirector.OnTutorialRequested);
        // shared state is changed once, by the server.
        if (ParticipantMachine.IsServerOrOffline)
            PhaseDirector.Instance.BeginTutorial();   // also ends free play
        _t0 = Time.time;

        StationVisibility.Instance.ShowStations(colour: true, shape: true, "tutorial 3");

        if (audioSource != null && introVoiceover != null)
            audioSource.PlayOneShot(introVoiceover);

        StartCoroutine(RunTimeline());
    }

    // Times are seconds from the start of the tutorial (the intro voiceover).
    IEnumerator RunTimeline()
    {
        SetTargetLetter("M");
        SetTargetShape("none");   // nothing behind the letter until 0:08
        RecordMCube();

        // 0:08 a blue cylinder behind the target letter, 0:12 a blue sphere,
        // which stays for the rest of the tutorial
        yield return WaitUntil(8f);
        SetTargetShape("cylinder");
        SetTargetColor("blue");
        yield return WaitUntil(12f);
        SetTargetShape("sphere");
        SetTargetColor("blue");

        // 0:17-0:20 the shape panel pulses, then each pad in turn
        yield return Flash(shapePanel, 17f, 20f);
        yield return Flash(sphereShape, 23f, 24f);
        yield return Flash(cylinderShape, 25f, 26f);

        // 0:27 the hand appears on the M cube: half a grab, then keep hold
        yield return WaitUntil(27f);
        TakeMCube();   // its slot stops pulling it home; physics stays on
        ShowHand(Pose.Idle);
        yield return HandOnce(Pose.Grab, Pose.KeepHold);

        // ... hand and cube move together to just in front of the blue slot,
        // in line with it along Z ...
        if (BlueDisk() != null)
            yield return Carry(Approach(BlueHitPoint()),
                               Mathf.Max(0.1f, Mathf.Min(moveDuration, 31f - Elapsed())));

        // ... 0:31 hit the blue disk along Z: it turns blue the moment it touches
        yield return WaitUntil(31f);
        if (BlueDisk() != null)
        {
            yield return Carry(BlueHitPoint(), hitSeconds * 0.5f);
            SetMCubeColor(hitColor);
            yield return Carry(Approach(BlueHitPoint()), hitSeconds * 0.5f);
        }

        // 0:33 on to just in front of the sphere slot, still in keep hold ...
        yield return WaitUntil(33f);
        yield return Carry(Approach(HitPoint()),
                           Mathf.Max(0.1f, Mathf.Min(moveDuration, 37f - Elapsed())));

        // ... 0:37 hit the sphere pad along Z: it becomes a sphere the moment it touches
        yield return WaitUntil(37f);
        yield return Carry(HitPoint(), hitSeconds * 0.5f);
        SetMCubeSphere(true);
        yield return Carry(Approach(HitPoint()), hitSeconds * 0.5f);

        // 0:39 back to its own shape, still in keep hold; set down on its sphere
        // slot, half a release, the hand goes neutral, and it becomes a sphere
        yield return WaitUntil(39f);
        SetMCubeSphere(false);
        yield return Carry(SphereRestPoint(), hitSeconds);
        yield return ReleaseOnto(SphereRestPoint());   // the sphere slot holds it, as in a trial
        SetMCubeSphere(true);

        // 0:44 half a grab, keep hold, hand and cube to the target slot, half a release
        yield return WaitUntil(44f);
        yield return HandOnce(Pose.Grab, Pose.KeepHold);
        if (yellowSlot != null)
        {
            yield return Carry(YellowPoint(), moveDuration);
            yield return ReleaseOnto(YellowPoint());
        }

        // It sits on the slot a moment, the hand goes, and the cube is back at
        // home - it appears there, as itself, for the rest of the audio.
        yield return new WaitForSeconds(slotStaySeconds);
        if (Hand() != null) Hand().Hide();
        PutMCubeBack();

        // The cubes stay locked until the narration has finished speaking,
        // then the closing clip, if any.
        while (audioSource != null && audioSource.isPlaying) yield return null;
        if (audioSource != null && beforePracticeClip != null)
        {
            audioSource.PlayOneShot(beforePracticeClip);
            while (audioSource.isPlaying) yield return null;
        }
        _running = false;   // finished: handing over to practice is not abandoning
        PhaseDirector.Instance.SetCubesGrabbable(true);
        StartPractice();
    }

    // The demo is over: practise the tut3 levels as ordinary trials - judged,
    // celebrated, advanced, logged, and with the intervention ladder running.
    void StartPractice()
    {
        if (!ParticipantMachine.IsServerOrOffline) return;   // once, by the server
        if (practiceSet != null) PhaseDirector.Instance.BeginTrials(practiceSet);
        else PhaseDirector.Instance.BeginTrials("tut3");   // by name, if the field is unassigned
    }

    TargetDisplay Display()
    {
        if (targetDisplay == null) targetDisplay = FindFirstObjectByType<TargetDisplay>(FindObjectsInactive.Include);
        return targetDisplay;
    }

    float Elapsed() => Time.time - _t0;

    IEnumerator WaitUntil(float secondsFromStart)
    {
        while (Elapsed() < secondsFromStart) yield return null;
    }

    // ── Target letter ────────────────────────────────────────────────────
    TMP_Text _targetLetterText;

    void SetTargetLetter(string letter)
    {
        if (targetLetterDisplay == null) return;

        if (_targetLetterText == null)
            _targetLetterText = targetLetterDisplay.GetComponent<TMP_Text>();

        if (_targetLetterText != null) _targetLetterText.text = letter;
    }

    // ── Target shape ─────────────────────────────────────────────────────
    // TargetDisplay owns the mesh and its per-shape scale.
    // Valid names: "sphere", "cube", "cylinder", "none".
    void SetTargetShape(string shapeName)
    {
        if (Display() != null) Display().SetMesh(shapeName);
    }

    // red, green, blue, grey.
    void SetTargetColor(string colorName)
    {
        if (Display() != null) Display().SetColor(colorName);
    }

    // ── Flash ────────────────────────────────────────────────────────────
    // Waits for 'from', flashes until 'to', and leaves the object showing.
    IEnumerator Flash(Transform target, float from, float to)
    {
        yield return WaitUntil(from);
        if (target == null) yield break;

        GameObject[] objects = { target.gameObject };
        bool visible = true;
        while (Elapsed() < to)
        {
            visible = !visible;
            SetActiveAll(objects, visible);
            float next = Mathf.Min(Time.time + slowBlinkInterval, _t0 + to);
            while (Time.time < next) yield return null;
        }
        SetActiveAll(objects, true);
    }

    void SetActiveAll(GameObject[] objects, bool active)
    {
        if (objects == null) return;
        foreach (GameObject go in objects)
        {
            if (go != null) { if (active) _blinkHidden.Remove(go); else _blinkHidden.Add(go); }
            if (go != null) go.SetActive(active);
        }
    }

    // ── Hand ─────────────────────────────────────────────────────────────
    // Local visuals on every machine, like the rest of the timeline.

    ArmGuideCubeToItsSlot Hand()
    {
        if (armGuide == null) armGuide = FindFirstObjectByType<ArmGuideCubeToItsSlot>(FindObjectsInactive.Include);
        return armGuide;
    }

    void ShowHand(Pose pose)
    {
        if (Hand() != null && mCube != null) Hand().ShowPose(pose, mCube.transform.position, handOffset);
    }

    // A grab takes hold of the cube as it starts; a release lets go as it ends.
    IEnumerator HandOnce(Pose pose, Pose then)
    {
        if (pose == Pose.Grab) HoldMCube();
        if (Hand() != null) yield return Hand().PlayOnce(pose, then, motionFraction);
        if (pose == Pose.Release) _holdAt = null;
    }

    // Released onto a slot: the slot keeps it there, upright, the way a shape
    // slot and the target slot hold a cube in a trial - until the next grab.
    IEnumerator ReleaseOnto(Vector3 slotPosition)
    {
        if (Hand() != null) yield return Hand().PlayOnce(Pose.Release, Pose.Idle, motionFraction);
        _holdAt = slotPosition;
        _holdRot = _mCubeStartRot;
    }

    // Moves the M cube's hold point; FixedUpdate keeps the body on it. The
    // hand follows the cube on every machine.
    IEnumerator Carry(Vector3 to, float duration)
    {
        if (mCube == null) yield break;
        Vector3 from = _holdAt ?? mCube.transform.position;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            _holdAt = Vector3.Lerp(from, to, elapsed / duration);
            if (Hand() != null) Hand().MoveTo(_holdAt.Value);
            elapsed += Time.deltaTime;
            yield return null;
        }

        _holdAt = to;
        if (Hand() != null) Hand().MoveTo(to);
    }

    // ── Where things are ─────────────────────────────────────────────────

    // Where the M cube sits once it is a sphere: its own Sphere Slot, as in a trial.
    Vector3 SphereRestPoint()
    {
        SnapToPoint snap = MCubeSnap();
        if (snap != null && snap.sphereSlot != null) return snap.SnapPosition(snap.sphereSlot);

        // No slot: on top of the pad's visible mesh (its pivot is not on it).
        if (sphereShape == null) return mCube.transform.position;
        Renderer r = sphereShape.GetComponentInChildren<Renderer>();
        Vector3 top = r != null ? r.bounds.center + Vector3.up * r.bounds.extents.y : sphereShape.position;
        return top + Vector3.up * restHeightAbovePad;
    }

    // The hit: straight down the middle of the flat sphere pad, along Z - the
    // cube's centre in line with the pad's centre, its bottom at the pad's
    // surface (+ hitSurfaceOffset). The approach is the same point moved by
    // hitApproachOffset along Z only, so the hit travels straight in along Z.
    Vector3 HitPoint()
    {
        Transform pad = FlatPad(sphereShape, MCubeSnap() != null ? MCubeSnap().sphereSlot : null);
        return pad != null ? PadHitPoint(pad) : SphereRestPoint();
    }

    // The blue hit: the same, down the middle of the flat blue disk.
    Vector3 BlueHitPoint()
    {
        Transform pad = FlatPad(BlueDisk(), MCubeSnap() != null ? MCubeSnap().blueSlot : null);
        return pad != null ? PadHitPoint(pad) : BlueDisk().position;
    }

    // Approach: in line with the hit along Z (X and Y of the offset ignored).
    Vector3 Approach(Vector3 hit) => hit + new Vector3(0f, 0f, hitApproachOffset.z);

    Vector3 PadHitPoint(Transform pad)
    {
        Renderer r = pad.GetComponent<Renderer>();
        Bounds b = r != null ? r.bounds : new Bounds(pad.position, Vector3.zero);
        return new Vector3(b.center.x, b.max.y + CubePivotAboveBottom() + hitSurfaceOffset, b.center.z);
    }

    // The FLAT pad the cube touches - not the upright icon the field points at
    // (Sphere / blueDisk carry an icon mesh; the pad is a child, the parent of
    // its Slot). No slot: the flattest renderer under the root.
    static Transform FlatPad(Transform root, Transform slot)
    {
        if (slot != null && slot.parent != null && slot.parent.GetComponent<Renderer>() != null) return slot.parent;
        if (root == null) return null;
        Transform best = null;
        float flattest = float.PositiveInfinity;
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            Vector3 s = r.bounds.size;
            if (s.x <= 0f || s.z <= 0f) continue;
            float flat = s.y / Mathf.Max(s.x, s.z);
            if (flat < flattest) { flattest = flat; best = r.transform; }
        }
        return best;
    }

    float CubePivotAboveBottom()
    {
        SnapToPoint snap = MCubeSnap();
        return snap != null ? snap.PivotAboveBottom() : restHeightAbovePad;
    }

    Transform BlueDisk()
    {
        if (blueDisk == null)
        {
            SecondTutorial t2 = FindFirstObjectByType<SecondTutorial>(FindObjectsInactive.Include);
            if (t2 != null) blueDisk = t2.blueDisk;
        }
        return blueDisk;
    }

    // ── M cube ───────────────────────────────────────────────────────────
    // Physics stays on throughout. Its SnapToPoint stops sending it home, so
    // between moves it stays where it was put; while held, or sitting on a
    // slot, it is kept on the hold point (velocity zeroed every physics step).
    // Owner only - anyone else's writes fight its NetworkTransform.

    Vector3 _mCubeStartPos;
    Quaternion _mCubeStartRot;
    bool _mCubeRecorded;
    bool _mCubeTaken;
    Vector3? _holdAt;
    Quaternion _holdRot;

    // Its shape: the LetterBox's mesh, as the pads and SnapToPoint change it.
    MeshFilter _mCubeMesh;
    Mesh _mCubeOrigMesh;
    Vector3 _mCubeOrigScale;

    SnapToPoint MCubeSnap() => mCube != null ? mCube.GetComponentInChildren<SnapToPoint>() : null;

    // The target slot, where the cube sits on it as in a trial (bottom on the slot).
    Vector3 YellowPoint() => MCubeSnap() != null ? MCubeSnap().SnapPosition(yellowSlot.transform) : yellowSlot.transform.position;

    void RecordMCube()
    {
        if (mCube == null) return;
        _mCubeStartPos = mCube.transform.position;
        _mCubeStartRot = mCube.transform.rotation;

        LetterBox lb = mCube.GetComponentInChildren<LetterBox>();
        _mCubeMesh = lb != null ? lb._mf : null;
        if (_mCubeMesh == null)
        {
            Transform visual = mCube.transform.Find("Visual");
            if (visual != null) _mCubeMesh = visual.GetComponent<MeshFilter>();
        }
        if (_mCubeMesh != null)
        {
            _mCubeOrigMesh = _mCubeMesh.sharedMesh;
            _mCubeOrigScale = _mCubeMesh.transform.localScale;
        }

        // Its colour: the "Visual" child's material, as the colour disks colour it.
        Transform visualChild = mCube.transform.Find("Visual");
        _mCubeRenderer = visualChild != null ? visualChild.GetComponent<Renderer>() : mCube.GetComponentInChildren<Renderer>();
        if (_mCubeRenderer != null) _mCubeColor = _mCubeRenderer.material.color;
        _mCubeRecorded = true;
    }

    Renderer _mCubeRenderer;
    Color _mCubeColor;

    void SetMCubeColor(Color color)
    {
        if (_mCubeRenderer != null) _mCubeRenderer.material.color = color;
    }

    // Same mesh and scale the sphere pad gives a cube in a trial.
    void SetMCubeSphere(bool sphere)
    {
        if (_mCubeMesh == null) return;
        if (sphere)
        {
            SnapToPoint snap = MCubeSnap();
            Mesh sphereMesh = snap != null ? snap.sphereMesh : null;
            if (sphereMesh == null) { Debug.LogWarning("[CubeQuest/Tutorial] No sphere mesh on the M cube's SnapToPoint.", this); return; }
            _mCubeMesh.mesh = sphereMesh;
            _mCubeMesh.transform.localScale = new Vector3(1f, 1.3f, 1f);
        }
        else
        {
            _mCubeMesh.sharedMesh = _mCubeOrigMesh;
            _mCubeMesh.transform.localScale = _mCubeOrigScale;
        }
    }

    void TakeMCube()
    {
        if (_mCubeTaken || mCube == null) return;
        SnapToPoint snap = MCubeSnap();
        if (snap != null) snap.SnappingSuspended = true;
        _mCubeTaken = true;
    }

    void HoldMCube()
    {
        if (mCube == null) return;
        _holdAt = mCube.transform.position;
        _holdRot = mCube.transform.rotation;
    }

    void FixedUpdate()
    {
        if (!_holdAt.HasValue || mCube == null || !ParticipantMachine.Drives(mCube)) return;
        Rigidbody rb = mCube.GetComponent<Rigidbody>();
        if (rb == null) { mCube.transform.SetPositionAndRotation(_holdAt.Value, _holdRot); return; }
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.position = _holdAt.Value;
        rb.rotation = _holdRot;
    }

    // Back at home as itself (no travel), and its slot's pull restored.
    void PutMCubeBack()
    {
        _holdAt = null;
        if (mCube == null || !_mCubeRecorded) return;
        SetMCubeSphere(false);
        SetMCubeColor(_mCubeColor);
        if (!_mCubeTaken) return;

        // Move the Rigidbody as well as the transform: a live, interpolated
        // body overwrites a transform-only move.
        if (ParticipantMachine.Drives(mCube))
        {
            Rigidbody rb = mCube.GetComponent<Rigidbody>();
            mCube.transform.SetPositionAndRotation(_mCubeStartPos, _mCubeStartRot);
            if (rb != null)
            {
                rb.position = _mCubeStartPos;
                rb.rotation = _mCubeStartRot;
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
        }

        SnapToPoint snap = MCubeSnap();
        if (snap != null) snap.SnappingSuspended = false;
        _mCubeTaken = false;
    }
}
