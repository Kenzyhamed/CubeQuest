using UnityEngine;
using TMPro;
using System.Collections;

public class ThirdTutorial : MonoBehaviour
{
    [Header("Audio")]
    public AudioSource audioSource;
    public AudioClip introVoiceover;

    [Header("Target Shape Display")]
    // The target shape indicator — its own object, separate from the target
    // letter. Its mesh is swapped rather than swapping whole objects.
    [Header("Target Letter Display")]
    public GameObject targetLetterDisplay;

    [Header("Slot")]
    public GameObject yellowSlot;

    [Header("M Cube")]
    public GameObject mCube;
    public float moveDuration = 1.5f;

    [Header("Blink Settings")]
    public float slowBlinkInterval = 0.4f;

    [Header("Motion Settings")]
    public float jumpHeight = 0.05f;
    public float jumpPeriod = 0.8f;    // seconds for one up-and-down arc

    [Header("Shapes")]
    public Transform sphereShape;
    public Transform cylinderShape;
    public Transform shapePanel;

    public TargetManager targetmanager;
    public TutorialModeController mode;
    public GameManager gameManager;

    Coroutine _panelBlink, _shapeBlink;
    float _t0;
    [SerializeField] private  FreePlayController freeplay;
    public void Play()
    {
        freeplay.EndFreePlay();
        mode.BeginTutorial(); 
        _t0 = Time.time;

        SetShapesVisible(true);
        SetShapePanel(true);

        if (audioSource != null && introVoiceover != null)
            audioSource.PlayOneShot(introVoiceover);

        StartCoroutine(RunTimeline());
    }

    IEnumerator RunTimeline()
    {
  

        SetTargetLetter("M");
        SetTargetShape("none");          // nothing shown until 11s

        // 11s — target shape becomes a cylinder
        yield return WaitUntil(11f);
        SetTargetShape("cylinder");

        // 13s — target shape becomes a sphere
        yield return WaitUntil(13f);
        SetTargetShape("sphere");

        // 19s — shape panel blinks slowly
        yield return WaitUntil(19f);
        _panelBlink = StartCoroutine(BlinkLoop(One(shapePanel.gameObject), slowBlinkInterval));

        // 23s — panel stops, sphere blinks slowly
        yield return WaitUntil(23f);
        StopBlink(_panelBlink, One(shapePanel.gameObject)); _panelBlink = null;
        _shapeBlink = StartCoroutine(BlinkLoop(One(sphereShape.gameObject), slowBlinkInterval));

        // 25s — cylinder blinks slowly
        yield return WaitUntil(25f);
        StopBlink(_shapeBlink, One(sphereShape.gameObject));
        _shapeBlink = StartCoroutine(BlinkLoop(One(cylinderShape.gameObject), slowBlinkInterval));

        // 30s — M cube travels to the sphere and knocks it
        yield return WaitUntil(30f);
        StopBlink(_shapeBlink, One(cylinderShape.gameObject)); _shapeBlink = null;
        SetCubePhysicsActive(mCube, false);              // park kinematic for scripted motion
        yield return MoveCube(mCube, sphereShape.position, moveDuration);
        yield return JumpOnce(sphereShape.gameObject);   // the "hit"

        // 35s — on to the yellow slot
        yield return WaitUntil(35f);
        yield return MoveCube(mCube, yellowSlot.transform.position, moveDuration);
        SetCubePhysicsActive(mCube, true);               // hand it back to physics

        // ── Timeline complete ───────────────────────────────────────────
        yield return WaitUntil(38f);
        mode.SetCubesGrabbable(true);
        targetmanager.SetTargetsTut3();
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

    // ── Target shape ─────────────────────────────────────────────────────
    // GameManager owns the mesh and its per-shape scale.
    // Valid names: "sphere", "cube", "cylinder", "none".
    void SetTargetShape(string shapeName)
    {
        if (gameManager != null) gameManager.UpdateMesh(shapeName);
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
    void SetShapesVisible(bool visible)
    {
        if (sphereShape != null) sphereShape.gameObject.SetActive(visible);
        if (cylinderShape != null) cylinderShape.gameObject.SetActive(visible);
    }

    void SetShapePanel(bool visible)
    {
        if (shapePanel != null) shapePanel.gameObject.SetActive(visible);
    }
}