using Oculus.Interaction;
using UnityEngine;
using System.Collections;
using TMPro;

// Attach to the empty parent. Child cubes are tagged with their letter ("A", "B", ...).
public class CubeLetterFilter : MonoBehaviour
{

    [SerializeField] private string tLetter;
    private Grabbable _targetGrabbable;
    public void StartLevel(string targetLetter)
    {
        SetSceneryVisible(true);   // a level jump mid-break brings the scenery back
        // 1. Detach from LAST level's cube before we lose the reference.
        if (_targetGrabbable != null)
            _targetGrabbable.WhenPointerEventRaised -= OnTargetGrab;
        _targetGrabbable = null;

        tLetter = targetLetter;
        Debug.Log($"[CubeLetterFilter] StartLevel, target = '{tLetter}'");

        // 2. Now find this level's cube.
        findCube();

        bool tutorial = PhaseDirector.Instance != null && PhaseDirector.Instance.IsTutorialActive;

        // 3. Show/hide by TAG, not by grabbable GameObject identity.
        foreach (Transform child in transform)
            child.gameObject.SetActive(!tutorial || child.CompareTag(tLetter));

        // 4. Subscribe last, so the reference is still valid.
        if (_targetGrabbable != null)
        {
            if (!tutorial)
            {
                _targetGrabbable.WhenPointerEventRaised += OnTargetGrab;
                Debug.Log($"[CubeLetterFilter] Listening to '{_targetGrabbable.name}'");
            }
        }
        else Debug.LogWarning($"[CubeLetterFilter] No grabbable child tagged '{tLetter}'");
    }



    private void OnDestroy()
    {
        if (_targetGrabbable != null) _targetGrabbable.WhenPointerEventRaised -= OnTargetGrab;
    }

    // ── RandomGrab break (spec 3b) ───────────────────────────────────────
    // This filter owns cube visibility, so the break asks it rather than
    // touching renderers. Driven on every machine by CQSessionState's
    // broadcast. Everything goes: the cubes, and the scenery in
    // sceneryHiddenOnBreak (shelves, colour disks, shape pads). When the break
    // ends the scenery comes back with only the target cube.

    [Tooltip("Hidden with the cubes during a RandomGrab break, shown again when it ends. " +
             "Empty: the objects named shelf1, shelf2, shelf3, ColorStuff and ShapeStuff.")]
    [SerializeField] private GameObject[] sceneryHiddenOnBreak = new GameObject[0];

    static readonly string[] DefaultScenery = { "shelf1", "shelf2", "shelf3", "ColorStuff", "ShapeStuff" };
    private GameObject[] _sceneryHidden;

    private void SetSceneryVisible(bool visible)
    {
        if (!visible)
        {
            var list = new System.Collections.Generic.List<GameObject>();
            foreach (GameObject go in sceneryHiddenOnBreak) if (go != null) list.Add(go);
            if (list.Count == 0)
                foreach (string n in DefaultScenery)
                {
                    GameObject go = GameObject.Find(n);   // active objects only - right at break start
                    if (go != null) list.Add(go);
                    else Debug.LogWarning($"[CubeQuest/Break] no scenery object named '{n}' to hide", this);
                }
            _sceneryHidden = list.ToArray();
        }
        if (_sceneryHidden == null) return;
        foreach (GameObject go in _sceneryHidden) if (go != null) go.SetActive(visible);
        if (visible) _sceneryHidden = null;
    }
    //
    // The seven non-target cubes stay hidden for the rest of the trial and
    // come back with the next level: StartLevel switches every cube on again
    // outside tutorials, and LoadLevel -> TrialRunner.StartTrial calls it.

    private void OnEnable() => CQSessionState.CubeBreakChanged += OnCubeBreakChanged;
    private void OnDisable() => CQSessionState.CubeBreakChanged -= OnCubeBreakChanged;

    private void OnCubeBreakChanged(bool onBreak)
    {
        if (onBreak) HideAllCubes();
        else ShowTargetOnly();
    }

    /// <summary>Shelves, disks and pads back if a break hid them (an abandoned break).</summary>
    public void RestoreScenery() => SetSceneryVisible(true);

    /// <summary>Every cube off, and the scenery.</summary>
    public void HideAllCubes()
    {
        foreach (Transform child in transform)
            child.gameObject.SetActive(false);
        SetSceneryVisible(false);
        CubeQuestDebug.Log("[CubeQuest/Break] all cubes hidden", this);
    }

    /// <summary>
    /// Only this level's cube back on, at its home slot. The other seven stay
    /// off until the next StartLevel.
    /// </summary>
    public void ShowTargetOnly()
    {
        SetSceneryVisible(true);
        if (string.IsNullOrEmpty(tLetter)) return;

        foreach (Transform child in transform)
        {
            bool target = child.CompareTag(tLetter);
            child.gameObject.SetActive(target);
            if (!target) continue;

            // Wherever it was when it vanished - possibly in a hand - it comes
            // back home. Only where it is owned; elsewhere NetworkTransform
            // brings the owner's position.
            if (ParticipantMachine.Drives(child.gameObject))
            {
                SnapToPoint snap = child.GetComponentInChildren<SnapToPoint>();
                if (snap != null) snap.SendHome();
                Rigidbody rb = child.GetComponentInChildren<Rigidbody>();
                if (rb != null && !rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            }
        }
        CubeQuestDebug.Log($"[CubeQuest/Break] target cube '{tLetter}' back, the other seven stay hidden", this);
    }

    private void findCube()
    {
        foreach (Transform child in transform)
        {
            Debug.Log($"[CubeLetterFilter] Checking child '{child.name}' with tag '{child.tag}'");
            if (child.CompareTag(tLetter))
            {
                _targetGrabbable = child.GetComponentInChildren<Grabbable>();
                Debug.Log($"[CubeLetterFilter] Tag match on '{child.name}', grabbable found = {_targetGrabbable != null}");
                break;
            }
        }
    }
    public void ShowAll()
    {
        if (_targetGrabbable != null)
            _targetGrabbable.WhenPointerEventRaised -= OnTargetGrab;
        _targetGrabbable = null;

        tLetter = "";
        foreach (Transform child in transform)
            child.gameObject.SetActive(true);
    }

    private void OnTargetGrab(PointerEvent evt)
    {
        if (string.IsNullOrEmpty(tLetter)) return;   // free play — nothing to filter
        if (evt.Type != PointerEventType.Select) return;

        foreach (Transform child in transform)
            if (!child.CompareTag(tLetter)) child.gameObject.SetActive(false);
    }    



}