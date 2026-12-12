using UnityEngine;
using TMPro;
using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;

public class FirstTutorial : MonoBehaviour
{
    [Header("Audio")]
    public AudioSource audioSource;
    public AudioClip introVoiceover;
    [Tooltip("Optional. Played after the narration ends, before practice starts. " +
             "Practice waits for it to finish; cubes stay locked while it plays.")]
    public AudioClip beforePracticeClip;

    [Header("Shelves")]
    public GameObject[] shelves;

    [Header("Letter Cubes (pulse at 0:14, flip jump at 1:12)")]
    public GameObject[] letterCubes;

    [Header("Target Display")]
    public GameObject targetLetterDisplay;

    [Header("Slot")]
    public GameObject yellowSlot;

    [Header("M Cube")]
    public GameObject mCube;

    [Header("Guide Hand")]
    public ArmGuideCubeToItsSlot armGuide;   // its own 'slot' must be the yellow slot
    [Tooltip("Where the hand sits relative to the M cube's centre while carrying it (metres).")]
    public Vector3 handOffset = new Vector3(0f, -0.04f, -0.07f);
    [Tooltip("How much of each grab / release motion the hand plays: 0.5 = the first half.")]
    [Range(0.1f, 1f)] public float motionFraction = 0.5f;
    [Tooltip("Seconds to carry the M cube to the target slot (0:39).")]
    public float carrySeconds = 1.5f;
    [Tooltip("Seconds the M cube sits on the target slot before it reappears at home.")]
    public float slotStaySeconds = 1f;

    [Header("Pulse")]
    [Tooltip("Seconds on, then seconds off, while something pulses.")]
    public float slowBlinkInterval = 0.4f;

    [Header("Practice")]
    [Tooltip("The LevelSet practised when the demo ends (tut1).")]
    [SerializeField] private LevelSet practiceSet;
    [Tooltip("Pause between the narration ending and practice (the tut1 levels) " +
             "starting. Practice never starts before the narration has finished.")]
    [SerializeField] private float practiceDelaySeconds = 0.5f;

    [Header("Flip jump (1:12)")]
    public float flipJumpHeight = 0.08f;
    public float flipJumpSeconds = 0.8f;

    Vector3 _mCubeStartPos;
    Quaternion _mCubeStartRot;
    float _t0;

    // ── abandon ───────────────────────────────────────────────────────────
    // Any dashboard button abandons whatever is running (PhaseDirector.
    // AbandonEverything). A tutorial that keeps going would hand over to its
    // practice set later and hijack whatever was pressed since.

    bool _running;

    /// <summary>Stops the timeline and its narration, and undoes any pulse or hand left on.</summary>
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        StopAllCoroutines();
        if (audioSource != null) audioSource.Stop();
        RestorePulsed();
        if (armGuide != null) armGuide.Hide();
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
        StationVisibility.Instance.ShowStations(colour: false, shape: false, "tutorial 1");
        // This timeline runs on every machine (PhaseDirector.OnTutorialRequested);
        // shared state is changed once, by the server.
        if (ParticipantMachine.IsServerOrOffline)
            PhaseDirector.Instance.BeginTutorial();   // also ends free play

        if (audioSource != null && introVoiceover != null)
            audioSource.PlayOneShot(introVoiceover);
        StartCoroutine(RunTimeline());
    }

    // Times are seconds from the start of the tutorial (the intro voiceover).
    IEnumerator RunTimeline()
    {
        _t0 = Time.time;
        SetTargetLetter("M");
        if (mCube != null) _mCubeStartRot = mCube.transform.rotation;
        if (mCube != null) _mCubeStartPos = mCube.transform.position;

        // 0:07-0:11 the three shelves pulse
        yield return WaitUntil(7f);
        StartCoroutine(PulseUntil(shelves, 11f));

        // 0:14-0:18 the cubes pulse
        yield return WaitUntil(14f);
        StartCoroutine(PulseUntil(letterCubes, 18f));

        // 0:22-0:26 the target slot pulses
        yield return WaitUntil(22f);
        StartCoroutine(PulseUntil(One(yellowSlot), 26f));

        // 0:27-0:30 the target letter pulses
        yield return WaitUntil(27f);
        StartCoroutine(PulseUntil(One(targetLetterDisplay), 30f));

        // 0:34-0:39 the M cube and the target letter pulse together; the
        // letter carries on to 0:43
        yield return WaitUntil(34f);
        StartCoroutine(PulseUntil(One(mCube), 39f));
        StartCoroutine(PulseUntil(One(targetLetterDisplay), 43f));

        // 0:39-0:43 the hand grabs the M cube, keeps hold, carries it to the
        // target slot and releases it there. After a moment the cube is back
        // at home - it appears there, it does not travel - and the hand goes.
        yield return WaitUntil(39f);
        if (mCube != null && yellowSlot != null)
        {
            TakeMCube();
            if (armGuide != null) armGuide.ShowPose(ArmGuideCubeToItsSlot.Pose.Idle, mCube.transform.position, handOffset);
            HoldMCube();
            if (armGuide != null) yield return armGuide.PlayOnce(ArmGuideCubeToItsSlot.Pose.Grab, ArmGuideCubeToItsSlot.Pose.KeepHold, motionFraction);
            yield return Carry(YellowPoint(), carrySeconds);
            if (armGuide != null) yield return armGuide.PlayOnce(ArmGuideCubeToItsSlot.Pose.Release, ArmGuideCubeToItsSlot.Pose.Idle, motionFraction);
            _holdRot = _mCubeStartRot;   // the slot holds it, upright
            yield return new WaitForSeconds(slotStaySeconds);
            if (armGuide != null) armGuide.Hide();
            PutMCubeBack();
        }

        // 0:51-0:55 Condition A on the M cube (it pulses), then stops
        yield return WaitUntil(51f);
        yield return PulseUntil(One(mCube), 55f);

        // 0:59-1:03 the pointing hand (B1) at the M cube
        yield return WaitUntil(59f);
        yield return HandAt(mCube, b1: true, until: 63f);

        // 1:04-1:10 B1 becomes B2: the grabbing hand at the M cube
        yield return WaitUntil(64f);
        yield return HandAt(mCube, b1: false, until: 70f);

        // 1:12 every cube does a flip jump
        yield return WaitUntil(72f);
        yield return FlipJumpAll(letterCubes);

        // ── Timeline complete ───────────────────────────────────────────
        // The cubes stay locked until the narration has finished speaking.
        while (audioSource != null && audioSource.isPlaying) yield return null;

        // The closing clip, then the same wait for it to finish.
        if (audioSource != null && beforePracticeClip != null)
        {
            audioSource.PlayOneShot(beforePracticeClip);
            while (audioSource.isPlaying) yield return null;
        }

        yield return new WaitForSeconds(practiceDelaySeconds);
        _running = false;   // finished: handing over to practice is not abandoning
        PhaseDirector.Instance.SetCubesGrabbable(true);
        StartPractice();
    }

    // ── pulse ─────────────────────────────────────────────────────────────
    // Like Condition A: the objects' renderers (and UI graphics, for the
    // target letter) blink - never the GameObjects, so nothing under them
    // (slots, colliders, scripts) is switched off.

    readonly HashSet<Behaviour> _pulsedGraphics = new HashSet<Behaviour>();
    readonly HashSet<Renderer> _pulsedRenderers = new HashSet<Renderer>();

    IEnumerator PulseUntil(GameObject[] objects, float untilSeconds)
    {
        var renderers = new List<Renderer>();
        var graphics = new List<Behaviour>();
        if (objects != null)
            foreach (GameObject go in objects)
            {
                if (go == null) continue;
                foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
                    if (r.enabled) renderers.Add(r);
                foreach (Graphic g in go.GetComponentsInChildren<Graphic>())
                    if (g.enabled) graphics.Add(g);
            }

        bool visible = true;
        while (Time.time - _t0 < untilSeconds)
        {
            visible = !visible;
            SetPulseVisible(renderers, graphics, visible);
            float next = Mathf.Min(Time.time + slowBlinkInterval, _t0 + untilSeconds);
            while (Time.time < next) yield return null;
        }
        SetPulseVisible(renderers, graphics, true);
    }

    void SetPulseVisible(List<Renderer> renderers, List<Behaviour> graphics, bool visible)
    {
        foreach (Renderer r in renderers)
        {
            if (r == null) continue;
            r.enabled = visible;
            if (visible) _pulsedRenderers.Remove(r); else _pulsedRenderers.Add(r);
        }
        foreach (Behaviour g in graphics)
        {
            if (g == null) continue;
            g.enabled = visible;
            if (visible) _pulsedGraphics.Remove(g); else _pulsedGraphics.Add(g);
        }
    }

    void RestorePulsed()
    {
        foreach (Renderer r in _pulsedRenderers) if (r != null) r.enabled = true;
        foreach (Behaviour g in _pulsedGraphics) if (g != null) g.enabled = true;
        _pulsedRenderers.Clear();
        _pulsedGraphics.Clear();
    }

    // ── flip jump ─────────────────────────────────────────────────────────
    // Up and down once while turning a full circle about a horizontal axis.
    // Only the owner moves a networked cube; the others wait the same time.

    IEnumerator FlipJumpAll(GameObject[] cubes)
    {
        if (cubes == null || cubes.Length == 0) yield break;

        var moved = new List<GameObject>();
        var basePos = new List<Vector3>();
        var baseRot = new List<Quaternion>();
        foreach (GameObject c in cubes)
        {
            if (c == null || !c.activeInHierarchy || !ParticipantMachine.Drives(c)) continue;
            moved.Add(c);
            basePos.Add(c.transform.position);
            baseRot.Add(c.transform.rotation);
            SetCubePhysicsActive(c, false);
        }

        float elapsed = 0f;
        while (elapsed < flipJumpSeconds)
        {
            float k = elapsed / flipJumpSeconds;
            float lift = Mathf.Sin(Mathf.PI * k) * flipJumpHeight;
            for (int i = 0; i < moved.Count; i++)
            {
                Transform t = moved[i].transform;
                t.position = basePos[i] + Vector3.up * lift;
                t.rotation = Quaternion.AngleAxis(360f * k, Vector3.right) * baseRot[i];
            }
            elapsed += Time.deltaTime;
            yield return null;
        }

        for (int i = 0; i < moved.Count; i++)
        {
            moved[i].transform.SetPositionAndRotation(basePos[i], baseRot[i]);
            SetCubePhysicsActive(moved[i], true);
        }
    }

    // ── hand ──────────────────────────────────────────────────────────────
    // Drives ArmGuideCubeToItsSlot through its Show/Hide API. Hide() first:
    // Show() repositions the hand only while it is hidden.

    IEnumerator HandAt(GameObject target, bool b1, float until)
    {
        if (target == null || armGuide == null) yield break;
        armGuide.Hide();
        armGuide.Show(target.transform.position, isAtColorOrShape: false, isB1: b1, isB2: !b1);
        yield return WaitUntil(until);
        armGuide.Hide();
    }

    // The demo is over: practise the tut1 levels as ordinary trials - judged,
    // celebrated, advanced, logged, and with the intervention ladder running.
    void StartPractice()
    {
        if (!ParticipantMachine.IsServerOrOffline) return;   // once, by the server
        if (practiceSet != null) PhaseDirector.Instance.BeginTrials(practiceSet);
        else PhaseDirector.Instance.BeginTrials("tut1");   // by name, if the field is unassigned
    }

    IEnumerator WaitUntil(float secondsFromStart)
    {
        while (Time.time - _t0 < secondsFromStart) yield return null;
    }



    TMP_Text _targetLetterText;

    void SetTargetLetter(string letter)
    {
        if (_targetLetterText == null)
            _targetLetterText = targetLetterDisplay.GetComponent<TMP_Text>();

        _targetLetterText.text = letter;
    }

    GameObject[] One(GameObject go)
    {
        return new GameObject[] { go };
    }

    // ── carrying the M cube ──────────────────────────────────────────────
    // Physics stays on. Its SnapToPoint stops pulling it home while the demo
    // has it; while held or sitting on the slot it is kept on the hold point
    // (velocity zeroed each physics step). Owner only - anyone else's writes
    // fight its NetworkTransform; the hand follows the cube on every machine.

    bool _mCubeTaken;
    Vector3? _holdAt;
    Quaternion _holdRot;

    SnapToPoint MCubeSnap() => mCube != null ? mCube.GetComponentInChildren<SnapToPoint>() : null;

    // The target slot, where the cube sits on it as in a trial (bottom on the slot).
    Vector3 YellowPoint() => MCubeSnap() != null ? MCubeSnap().SnapPosition(yellowSlot.transform) : yellowSlot.transform.position;

    void TakeMCube()
    {
        if (_mCubeTaken) return;
        SnapToPoint snap = MCubeSnap();
        if (snap != null) snap.SnappingSuspended = true;
        _mCubeTaken = true;
    }

    void HoldMCube()
    {
        _holdAt = mCube.transform.position;
        _holdRot = mCube.transform.rotation;
    }

    IEnumerator Carry(Vector3 to, float duration)
    {
        Vector3 from = _holdAt ?? mCube.transform.position;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            _holdAt = Vector3.Lerp(from, to, elapsed / duration);
            if (armGuide != null) armGuide.MoveTo(_holdAt.Value);
            elapsed += Time.deltaTime;
            yield return null;
        }
        _holdAt = to;
        if (armGuide != null) armGuide.MoveTo(to);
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

    // Appears back at home (no travel), and its slot's pull is restored.
    void PutMCubeBack()
    {
        _holdAt = null;
        if (!_mCubeTaken || mCube == null) return;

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

    // Transform-driven animation fights a Rigidbody, so the cube is parked
    // kinematic for the scripted part of the demo.
    void SetCubePhysicsActive(GameObject cube, bool active)
    {
        if (cube == null || !ParticipantMachine.Drives(cube)) return;
        Rigidbody rb = cube.GetComponent<Rigidbody>();
        if (rb == null) return;
        rb.isKinematic = !active;
        if (active) rb.WakeUp();
    }

}
