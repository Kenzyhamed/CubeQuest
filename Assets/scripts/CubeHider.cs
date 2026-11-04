using Oculus.Interaction;
using UnityEngine;
using System.Collections;
using TMPro;

// Attach to the empty parent. Child cubes are tagged with their letter ("A", "B", ...).
public class CubeLetterFilter : MonoBehaviour
{

    [SerializeField] private string tLetter;
    private Grabbable _targetGrabbable;
    public TutorialModeController tutorialMode;
    public void StartLevel(string targetLetter)
    {
        // 1. Detach from LAST level's cube before we lose the reference.
        if (_targetGrabbable != null)
            _targetGrabbable.WhenPointerEventRaised -= OnTargetGrab;
        _targetGrabbable = null;

        tLetter = targetLetter;
        Debug.Log($"[CubeLetterFilter] StartLevel, target = '{tLetter}'");

        // 2. Now find this level's cube.
        findCube();

        bool tutorial = tutorialMode != null && tutorialMode.IsTutorialActive;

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