using UnityEngine;
using TMPro;
using System.Collections;
using Pose = ArmGuideCubeToItsSlot.Pose;

public class SecondTutorial : MonoBehaviour
{
    [Header("Audio")]
    public AudioSource audioSource;
    public AudioClip introVoiceover;
    [Tooltip("Optional. Played after the narration ends, before practice starts. " +
             "Practice waits for it to finish; cubes stay locked while it plays.")]
    public AudioClip beforePracticeClip;

    [Header("Target Display")]
    public GameObject targetLetterDisplay;

    [Header("Target Cube")]
    public GameObject targetCube;
    public Color targetCubeColor = Color.blue;

    [Header("Slot")]
    public GameObject yellowSlot;

    [Header("M Cube")]
    public GameObject mCube;
    [Tooltip("Seconds the hand takes to carry the M cube from one place to another.")]
    public float moveDuration = 1.5f;

    [Header("Disks")]
    public Transform redDisk;
    public Transform blueDisk;
    public Transform greenDisk;
    public Transform colorPanel;

    [Header("Guide Hand")]
    [Tooltip("The action hand. Blank = found in the scene.")]
    public ArmGuideCubeToItsSlot armGuide;
    [Tooltip("Where the hand sits relative to the M cube's centre (metres). Closer " +
             "than Condition B's (0, -0.1, -0.15), so it looks like it is holding it.")]
    public Vector3 handOffset = new Vector3(0f, -0.04f, -0.07f);

    [Header("Animation")]
    public float slowBlinkInterval = 0.5f;
    [Tooltip("Where the cube waits before the hit, relative to the blue slot (metres). " +
             "The hit moves straight from here into the slot along Z. Flip the sign " +
             "of Z if it comes from the wrong side.")]
    public Vector3 hitApproachOffset = new Vector3(0f, 0f, -0.12f);
    [Tooltip("How much higher than the blue slot the hit happens (metres). The cube " +
             "is still set down on the slot itself at 0:39.")]
    public float hitHeight = 0.03f;
    [Tooltip("How high above the blue disk's surface the cube's centre is when it touches it. " +
             "Also where it is set down when the M cube has no Blue Slot.")]
    public float restHeightAboveDisk = 0.04f;
    [Tooltip("Seconds for the hit: down onto the disk and back up.")]
    public float hitSeconds = 0.6f;
    [Tooltip("Seconds the cube sits on the slot before the hand goes and the cube returns.")]
    public float poseSeconds = 1f;
    [Tooltip("The colour the M cube turns once it is set down on the blue disk.")]
    public Color hitColor = Color.blue;
    [Tooltip("How much of each grab / release motion the hand plays: 0.5 = the first half.")]
    [Range(0.1f, 1f)] public float motionFraction = 0.5f;

    [Header("Practice")]
    [Tooltip("The LevelSet practised when the demo ends (tut2).")]
    [SerializeField] private LevelSet practiceSet;

    [Tooltip("Shows the target shape. Blank = found in the scene.")]
    [SerializeField] private TargetDisplay targetDisplay;
    float _t0;

    Vector3 _mCubeStartPos;
    Quaternion _mCubeStartRot;
    Renderer _mCubeRenderer;
    Color _mCubeColor;
    bool _mCubeRecorded;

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

        StationVisibility.Instance.ShowStations(colour: true, shape: false, "tutorial 2");

        if (audioSource != null && introVoiceover != null)
            audioSource.PlayOneShot(introVoiceover);

        StartCoroutine(RunTimeline());
    }

    // Times are seconds from the start of the tutorial (the intro voiceover).
    IEnumerator RunTimeline()
    {
        SetCubePhysicsActive(mCube, true);
        SetTargetLetter("M");
        RecordMCube();

        // 0:09 the cube behind the target letter turns blue
        yield return WaitUntil(9f);
        ShowTargetCube();

        // 0:16-0:18 colour panel, then each disk in turn
        yield return Flash(colorPanel, 16f, 18f);
        yield return Flash(redDisk, 20f, 22f);
        yield return Flash(blueDisk, 23f, 25f);
        yield return Flash(greenDisk, 26f, 28f);

        // 0:31 the hand appears on the M cube: one grab, then keep hold
        yield return WaitUntil(31f);
        TakeMCube();   // its slot stops pulling it home; physics stays on
        ShowHand(Pose.Idle);
        yield return HandOnce(Pose.Grab, Pose.KeepHold);

        // 0:33-0:35 hand and cube move together to just in front of the blue slot, in line with it along Z
        yield return WaitUntil(33f);
        if (blueDisk != null)
            yield return Carry(HitPoint() + hitApproachOffset, Mathf.Max(0.1f, Mathf.Min(moveDuration, 35f - Elapsed())));

        // 0:35 they hit the blue disk along Z, at the blue slot - where it is set down later -
        // still in keep hold; it turns blue the moment it touches
        yield return WaitUntil(35f);
        if (blueDisk != null)
        {
            yield return Carry(HitPoint(), hitSeconds * 0.5f);
            SetMCubeColor(hitColor);
            yield return Carry(HitPoint() + hitApproachOffset, hitSeconds * 0.5f);
        }

        // 0:39 back to its own colour, still in keep hold; set down on its blue
        // slot, one release, the hand goes neutral, and the cube turns blue
        yield return WaitUntil(39f);
        SetMCubeColor(_mCubeColor);
        if (blueDisk != null)
            yield return Carry(BlueRestPoint(), hitSeconds);
        yield return ReleaseOnto(BlueRestPoint());   // the blue slot holds it, as in a trial
        SetMCubeColor(hitColor);

        // 0:42 one grab, keep hold, hand and cube to the slot, one release
        yield return WaitUntil(42f);
        yield return HandOnce(Pose.Grab, Pose.KeepHold);
        if (yellowSlot != null)
            yield return Carry(YellowPoint(), moveDuration);
        yield return ReleaseOnto(yellowSlot != null ? YellowPoint() : mCube.transform.position);

        // The cube sits on the slot a moment, the hand goes, and the cube
        // returns to its own slot for the rest of the audio.
        yield return new WaitForSeconds(poseSeconds);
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

    // The demo is over: practise the tut2 levels as ordinary trials - judged,
    // celebrated, advanced, logged, and with the intervention ladder running.
    void StartPractice()
    {
        if (!ParticipantMachine.IsServerOrOffline) return;   // once, by the server
        if (practiceSet != null) PhaseDirector.Instance.BeginTrials(practiceSet);
        else PhaseDirector.Instance.BeginTrials("tut2");   // by name, if the field is unassigned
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

    // ── Target cube ──────────────────────────────────────────────────────
    void ShowTargetCube()
    {
        // TargetDisplay owns the mesh and its per-shape scale.
        if (Display() != null) Display().SetMesh("cube");

        if (targetCube == null) return;

        targetCube.SetActive(true);

        Renderer r = targetCube.GetComponent<Renderer>();
        if (r != null) r.material.color = targetCubeColor;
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

    // One grab / release motion, then hold 'then'.
    // A grab takes hold of the cube as it starts; a release lets go as it ends.
    IEnumerator HandOnce(Pose pose, Pose then)
    {
        if (pose == Pose.Grab) HoldMCube();
        if (Hand() != null) yield return Hand().PlayOnce(pose, then, motionFraction);
        if (pose == Pose.Release) LetGoOfMCube();
    }

    // Above the blue disk's visible surface. Its transform's pivot is not on
    // the disk, so it is measured from the disk's mesh.
    Vector3 AboveBlue(float height)
    {
        Renderer r = blueDisk.GetComponentInChildren<Renderer>();
        Vector3 top = r != null ? r.bounds.center + Vector3.up * r.bounds.extents.y : blueDisk.position;
        return top + Vector3.up * height;
    }

    // The hit: in line with the blue slot, a little higher.
    Vector3 HitPoint() => BlueRestPoint() + Vector3.up * hitHeight;

    // Where the M cube sits once coloured blue: its own Blue Slot, as in a trial.
    Vector3 BlueRestPoint()
    {
        SnapToPoint snap = MCubeSnap();
        if (snap != null && snap.blueSlot != null) return snap.SnapPosition(snap.blueSlot);
        return AboveBlue(restHeightAboveDisk);
    }

    // Moves the M cube's hold point; FixedUpdate keeps the body on it. Owner
    // only - anyone else's writes fight its NetworkTransform. The hand follows
    // the cube on every machine.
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

    // ── M cube ───────────────────────────────────────────────────────────

    void RecordMCube()
    {
        if (mCube == null) return;
        _mCubeStartPos = mCube.transform.position;
        _mCubeStartRot = mCube.transform.rotation;

        // The visible mesh is the "Visual" child, as the colour disks colour it.
        Transform visual = mCube.transform.Find("Visual");
        _mCubeRenderer = visual != null ? visual.GetComponent<Renderer>() : mCube.GetComponentInChildren<Renderer>();
        if (_mCubeRenderer != null) _mCubeColor = _mCubeRenderer.material.color;
        _mCubeRecorded = true;
    }

    void SetMCubeColor(Color color)
    {
        if (_mCubeRenderer != null) _mCubeRenderer.material.color = color;
    }

    SnapToPoint MCubeSnap() => mCube != null ? mCube.GetComponentInChildren<SnapToPoint>() : null;

    // The target slot, where the cube sits on it as in a trial (bottom on the slot).
    Vector3 YellowPoint() => MCubeSnap() != null ? MCubeSnap().SnapPosition(yellowSlot.transform) : yellowSlot.transform.position;

    // Physics stays on throughout. What changes:
    //   - its SnapToPoint stops sending it home, so between moves it stays
    //     wherever it was put;
    //   - while the hand holds it, it is kept at the hold point (velocity
    //     zeroed every physics step), so it does not drop out of the hand.
    bool _mCubeTaken;
    Vector3? _holdAt;
    Quaternion _holdRot;

    void TakeMCube()
    {
        if (_mCubeTaken) return;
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

    void LetGoOfMCube() => _holdAt = null;

    // Released onto a slot: the slot keeps it there, upright, the way a colour
    // slot and the target slot hold a cube in a trial - until the next grab.
    IEnumerator ReleaseOnto(Vector3 slotPosition)
    {
        if (Hand() != null) yield return Hand().PlayOnce(Pose.Release, Pose.Idle, motionFraction);
        _holdAt = slotPosition;
        _holdRot = _mCubeStartRot;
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

    // Back where it started, in its own colour, and its slot's pull restored.
    void PutMCubeBack()
    {
        _holdAt = null;
        if (mCube == null || !_mCubeRecorded) return;
        SetMCubeColor(_mCubeColor);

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

        if (_mCubeTaken)
        {
            SnapToPoint snap = MCubeSnap();
            if (snap != null) snap.SnappingSuspended = false;
            _mCubeTaken = false;
        }
    }

    // Transform-driven animation fights a Rigidbody, so the cube is parked
    // kinematic for the scripted part of the demo.
    void SetCubePhysicsActive(GameObject cube, bool active)
    {
        if (cube == null || !ParticipantMachine.Drives(cube)) return;
        Rigidbody rb = cube.GetComponent<Rigidbody>();
        if (rb == null) return;
        rb.isKinematic = !active;
        if (!active) return;
        rb.linearVelocity = Vector3.zero;   // no leftover fling from the scripted move
        rb.angularVelocity = Vector3.zero;
        rb.WakeUp();
    }
}
