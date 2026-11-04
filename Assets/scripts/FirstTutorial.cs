using UnityEngine;
using TMPro;
using System.Collections;

public class FirstTutorial : MonoBehaviour
{
    [Header("Audio")]
    public AudioSource audioSource;
    public AudioClip introVoiceover;
    public AudioClip findMSound;


    [Header("Shelves")]
    public GameObject[] shelves;

    [Header("Letter Cubes (for condition A bounce)")]
    public GameObject[] letterCubes;

    [Header("Letters (letter faces/labels that blink at 14s)")]
    public GameObject[] letters;

    [Header("Target Display")]
    public GameObject targetLetterDisplay;

    [Header("Slot")]
    public GameObject yellowSlot;

    [Header("M Cube")]
    public GameObject mCube;
    public float moveDuration = 1.5f;

    [Header("Guide Hand")]
    public ArmGuideCubeToItsSlot armGuide;   // its own 'slot' must be the yellow slot

    [Header("Blink Settings")]
    public float blinkInterval = 0.2f;
    public float slowBlinkInterval = 0.4f;

    [Header("Motion Settings")]
    public float jumpHeight = 0.05f;
    public float jumpPeriod = 0.8f;    // seconds for one up-and-down arc
    public float shakeAmplitude = 0.012f;
    public float shakeFrequency = 12f;

    public TargetManager targetmanager;
    public TutorialModeController mode;
    [SerializeField] private  FreePlayController freeplay;
    Coroutine _shelfBlink, _cubeBounce, _diskBlink, _shapeBlink, _slotBlink, _letterBlink, _targetBlink, _mBounce;
    Vector3 _mCubeStartPos;
    float _t0;

    public void Play()
    {
        freeplay.EndFreePlay();
        mode.BeginTutorial();

        if (audioSource != null && introVoiceover != null)
            audioSource.PlayOneShot(introVoiceover);
        StartCoroutine(RunTimeline());
        
    }

    IEnumerator RunTimeline()
    {
        _t0 = Time.time;
        SetTargetLetter("M");
        if (mCube != null) _mCubeStartPos = mCube.transform.position; // re-enabled at the end of the demo

        // 3s — targets appear
        yield return WaitUntil(3f);


        // 8s — three shelves blink slowly
        yield return WaitUntil(8f);
        _shelfBlink = StartCoroutine(BlinkLoop(shelves, slowBlinkInterval));

        // 12s — all cubes jump once (shelves stop blinking)
        yield return WaitUntil(12f);
        StopBlink(_shelfBlink, shelves); _shelfBlink = null;
        StartCoroutine(JumpAllOnce(letterCubes));

        // 14s — all letters blink slowly
        yield return WaitUntil(14f);
        _letterBlink = StartCoroutine(BlinkLoop(letters, slowBlinkInterval));

        // 19s — yellow slot blinks slowly (letters stop)
        yield return WaitUntil(20f);
        StopBlink(_letterBlink, letters); _letterBlink = null;
        _slotBlink = StartCoroutine(BlinkLoop(One(yellowSlot), slowBlinkInterval));

        // 25s — target letter blinks slowly (slot stops)
        yield return WaitUntil(29f);
        StopBlink(_slotBlink, One(yellowSlot)); _slotBlink = null;
        _targetBlink = StartCoroutine(BlinkLoop(One(targetLetterDisplay), slowBlinkInterval));

        // 30s — M cube rises and shakes, target letter keeps blinking
        yield return WaitUntil(30f);
        SetCubePhysicsActive(mCube, false);
        _mBounce = StartCoroutine(BounceAndShake(mCube, 3.5f));

        // 34s — M cube travels to the yellow slot, sits 2s, then returns
        yield return WaitUntil(34f);
        if (_mBounce != null) { StopCoroutine(_mBounce); _mBounce = null; }
        if (mCube != null && yellowSlot != null)
        {
            yield return MoveCube(mCube, yellowSlot.transform.position, moveDuration);
            yield return new WaitForSeconds(2f);
            yield return MoveCube(mCube, _mCubeStartPos, moveDuration);
        }

        // 39s — target letter cycles L → N → M, half a second each
        yield return WaitUntil(39f);
        StopBlink(_targetBlink, One(targetLetterDisplay)); _targetBlink = null;
        SetTargetLetter("L");
        yield return new WaitForSeconds(0.5f);
        SetTargetLetter("N");
        yield return new WaitForSeconds(0.5f);
        SetTargetLetter("M");

        // 50s — "find M" sound plays, M cube jumps up and down
        yield return WaitUntil(49f);
        if (audioSource != null && findMSound != null)
            audioSource.PlayOneShot(findMSound);
        StartCoroutine(BounceLoop(mCube, 3f));

        // 58s — pointing hand: M cube 2.5s, then yellow slot 2.5s
        yield return WaitUntil(60f);
        yield return PointAt(mCube, 3f);
        yield return PointAt(yellowSlot, 3f);

        // 63s — grabbing hand at the cube, then releasing at the slot
        yield return WaitUntil(74f);
        yield return GrabAt(mCube, 3f);
        yield return ReleaseAt(yellowSlot, 3f);

        // 1:24 — grabbing hand returns to the M cube while it jumps, 3s
        yield return WaitUntil(84f);
        StartCoroutine(BounceLoop(mCube, 3f));
        yield return GrabAt(mCube, 3f);

        // ── Timeline complete ───────────────────────────────────────────
        if (armGuide != null) armGuide.Hide();
        SetCubePhysicsActive(mCube, true);
        yield return WaitUntil(99f);
        mode.SetCubesGrabbable(true);
        targetmanager.SetTargetsTut1();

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

    // ── Blink helpers ────────────────────────────────────────────────────
    IEnumerator BlinkLoop(GameObject[] objects, float interval)
    {
        while (true)
        {
            SetActiveAll(objects, false);
            yield return new WaitForSeconds(interval);
            SetActiveAll(objects, true);
            yield return new WaitForSeconds(interval);
        }
    }

    void StopBlink(Coroutine blink, GameObject[] objects)
    {
        if (blink != null) StopCoroutine(blink);
        SetActiveAll(objects, true);
    }

    void SetActiveAll(GameObject[] objects, bool active)
    {
        if (objects == null) return;
        foreach (GameObject go in objects)
        {
            if (go != null) go.SetActive(active);
        }
    }

    // ── Bounce helpers ──────────────────────────────────────────────────
    // Driven by local elapsed time, not Time.time, so every bounce starts and
    // ends flat instead of snapping to a mid-arc height on the first frame.
    IEnumerator BounceLoop(GameObject cube, float duration)
    {
        if (cube == null) yield break;

        Vector3 basePos = cube.transform.position;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            float yOffset = Mathf.Abs(Mathf.Sin(Mathf.PI * elapsed / jumpPeriod)) * jumpHeight;
            cube.transform.position = basePos + Vector3.up * yOffset;
            elapsed += Time.deltaTime;
            yield return null;
        }

        cube.transform.position = basePos;
    }

    IEnumerator JumpOnce(GameObject cube)
    {
        yield return BounceLoop(cube, jumpPeriod);
    }

    IEnumerator BounceAllLoop(GameObject[] cubes, float duration)
    {
        if (cubes == null || cubes.Length == 0) yield break;

        Vector3[] basePositions = new Vector3[cubes.Length];
        for (int i = 0; i < cubes.Length; i++)
            if (cubes[i] != null) basePositions[i] = cubes[i].transform.position;

        float elapsed = 0f;

        while (elapsed < duration)
        {
            float yOffset = Mathf.Abs(Mathf.Sin(Mathf.PI * elapsed / jumpPeriod)) * jumpHeight;
            for (int i = 0; i < cubes.Length; i++)
                if (cubes[i] != null) cubes[i].transform.position = basePositions[i] + Vector3.up * yOffset;
            elapsed += Time.deltaTime;
            yield return null;
        }

        ResetPositionsTo(cubes, basePositions);
    }

    IEnumerator JumpAllOnce(GameObject[] cubes)
    {
        yield return BounceAllLoop(cubes, jumpPeriod);
    }

    IEnumerator BounceAndShake(GameObject cube, float duration)
    {
        if (cube == null) yield break;

        Vector3 basePos = cube.transform.position;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            float rise = Mathf.Sin(Mathf.PI * Mathf.Clamp01(elapsed / duration)) * jumpHeight * 1.5f;
            float shake = Mathf.Sin(elapsed * shakeFrequency * Mathf.PI * 2f) * shakeAmplitude;
            cube.transform.position = basePos + Vector3.up * rise + Vector3.right * shake;
            elapsed += Time.deltaTime;
            yield return null;
        }

        cube.transform.position = basePos;
    }

    void ResetPositionsTo(GameObject[] cubes, Vector3[] basePositions)
    {
        for (int i = 0; i < cubes.Length; i++)
            if (cubes[i] != null) cubes[i].transform.position = basePositions[i];
    }

    // ── Movement helper ─────────────────────────────────────────────────
    IEnumerator MoveCube(GameObject cube, Vector3 targetPosition, float duration)
    {
        if (cube == null) yield break;

        Vector3 start = cube.transform.position;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            cube.transform.position = Vector3.Lerp(start, targetPosition, elapsed / duration);
            elapsed += Time.deltaTime;
            yield return null;
        }

        cube.transform.position = targetPosition;
    }

    // Transform-driven animation fights a Rigidbody, so the cube is parked
    // kinematic for the scripted part of the demo.
    void SetCubePhysicsActive(GameObject cube, bool active)
    {
        if (cube == null) return;
        Rigidbody rb = cube.GetComponent<Rigidbody>();
        if (rb == null) return;
        rb.isKinematic = !active;
        if (active) rb.WakeUp();
    }

    // ── Hand demo ────────────────────────────────────────────────────────
    // Drives ArmGuideCubeToItsSlot through its existing Show/Hide API only.
    // Hide() first every time: Show() repositions the hand only while it is
    // hidden, and Hide() is also what clears the previous pose's bools.
    IEnumerator PointAt(GameObject target, float duration)
    {
        if (target == null || armGuide == null) yield break;

        armGuide.Hide();
        armGuide.Show(target.transform.position, isAtColorOrShape: false, isB1: true, isB2: false);

        yield return new WaitForSeconds(duration);
        armGuide.Hide();
    }

    IEnumerator GrabAt(GameObject target, float duration)
    {
        if (target == null || armGuide == null) yield break;

        // Away from armGuide.slot, so its distance check resolves to the grab pose.
        armGuide.Hide();
        armGuide.Show(target.transform.position, isAtColorOrShape: false, isB1: false, isB2: true);

        yield return new WaitForSeconds(duration);
        armGuide.Hide();
    }

    IEnumerator ReleaseAt(GameObject target, float duration)
    {
        if (target == null || armGuide == null) yield break;

        // On armGuide.slot, so its distance check resolves to the release pose.
        armGuide.Hide();
        armGuide.Show(target.transform.position, isAtColorOrShape: false, isB1: false, isB2: true);

        yield return new WaitForSeconds(duration);
        armGuide.Hide();
    }
}