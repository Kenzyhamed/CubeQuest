using UnityEngine;
using TMPro;
using System.Collections;

public class SecondTutorial : MonoBehaviour
{
    [Header("Audio")]
    public AudioSource audioSource;
    public AudioClip introVoiceover;

    [Header("Target Display")]
    public GameObject targetLetterDisplay;

    [Header("Target Cube")]
    public GameObject targetCube;
    public Color targetCubeColor = Color.blue;

    [Header("Slot")]
    public GameObject yellowSlot;

    [Header("M Cube")]
    public GameObject mCube;
    public float moveDuration = 1.5f;

    [Header("Disks")]
    public Transform redDisk;
    public Transform blueDisk;
    public Transform greenDisk;
    public Transform colorPanel;

    [Header("Animation")]
    public float slowBlinkInterval = 0.5f;
    public float jumpPeriod = 0.4f;
    public float jumpHeight = 0.1f;

    public TargetManager targetmanager;
    public TutorialModeController mode;
    public GameManager gameManager;
    [SerializeField] private  FreePlayController freeplay;
    Coroutine _panelBlink, _diskBlink;
    float _t0;

    public void Play()
    {
        freeplay.EndFreePlay();
        mode.BeginTutorial();
        _t0 = Time.time;

        SetDisksVisible(true);
        SetColorPanel(true);

        if (audioSource != null && introVoiceover != null)
            audioSource.PlayOneShot(introVoiceover);

        StartCoroutine(RunTimeline());
    }

    IEnumerator RunTimeline()
    {
        SetCubePhysicsActive(mCube, true);
        SetTargetLetter("M");

        // 13s — blue target cube appears behind the letter
        yield return WaitUntil(13f);
        ShowTargetCube();

        // 18s — colour panel starts a slow flash
        yield return WaitUntil(18f);
        _panelBlink = StartCoroutine(BlinkLoop(One(colorPanel.gameObject), slowBlinkInterval));

        // 21s — panel stops, red flashes
        yield return WaitUntil(21f);
        StopBlink(_panelBlink, One(colorPanel.gameObject));
        _diskBlink = StartCoroutine(BlinkLoop(One(redDisk.gameObject), slowBlinkInterval));

        // 24s — blue flashes
        yield return WaitUntil(24f);
        StopBlink(_diskBlink, One(redDisk.gameObject));
        _diskBlink = StartCoroutine(BlinkLoop(One(blueDisk.gameObject), slowBlinkInterval));

        // 27s — green flashes
        yield return WaitUntil(27f);
        StopBlink(_diskBlink, One(blueDisk.gameObject));
        _diskBlink = StartCoroutine(BlinkLoop(One(greenDisk.gameObject), slowBlinkInterval));

        // 31s — M cube travels to the blue disk and knocks it
        yield return WaitUntil(31f);
        StopBlink(_diskBlink, One(greenDisk.gameObject));
        SetCubePhysicsActive(mCube, false);              // park kinematic for scripted motion
        yield return MoveCube(mCube, blueDisk.position, moveDuration);
        yield return JumpOnce(blueDisk.gameObject);      // the "hit"

        // 35s — on to the yellow slot
        yield return WaitUntil(35f);
        yield return MoveCube(mCube, yellowSlot.transform.position, moveDuration);
        SetCubePhysicsActive(mCube, true);               // hand it back to physics

        yield return WaitUntil(42f);
        mode.SetCubesGrabbable(true);
        targetmanager.SetTargetsTut2();
    }

    IEnumerator WaitUntil(float secondsFromStart)
    {
        while (Time.time - _t0 < secondsFromStart) yield return null;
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
        // GameManager owns the mesh and its per-shape scale.
        if (gameManager != null) gameManager.UpdateMesh("cube");

        if (targetCube == null) return;

        targetCube.SetActive(true);

        Renderer r = targetCube.GetComponent<Renderer>();
        if (r != null) r.material.color = targetCubeColor;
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

    // ── Visibility helpers ───────────────────────────────────────────────
    void SetDisksVisible(bool visible)
    {
        if (redDisk != null) redDisk.gameObject.SetActive(visible);
        if (blueDisk != null) blueDisk.gameObject.SetActive(visible);
        if (greenDisk != null) greenDisk.gameObject.SetActive(visible);
    }

    void SetColorPanel(bool visible)
    {
        if (colorPanel != null) colorPanel.gameObject.SetActive(visible);
    }
}