using Oculus.Interaction;
using UnityEngine;

/// <summary>
/// Put one on every letter cube. Logs grabs and releases, and reports releases
/// to ParticipantStateTracker so the random-grab detector has something to count.
///
/// Deliberately separate from CubeLetterFilter: that script subscribes only to
/// the current target cube and unsubscribes on every level change, whereas
/// release counting needs every cube, every time, including the wrong ones -
/// grabbing wrong cubes repeatedly is exactly the behaviour being detected.
///
/// Enable/disable handles itself, so cubes hidden by CubeLetterFilter stop
/// reporting while hidden and resume when shown again.
/// </summary>
public class CubeReleaseReporter : MonoBehaviour
{
    [Tooltip("Left blank, this is found in children on Awake.")]
    [SerializeField] private Grabbable grabbable;

    [Tooltip("The InterventionEngine object. Assign it once across all cubes " +
             "with a multi-select - the runtime lookup is only a fallback.")]
    [SerializeField] private ParticipantStateTracker tracker;

    [Tooltip("Leave blank. The id is taken from this cube's HoverTarget, so " +
             "grab/release and hover events always name the same cube the same " +
             "way. Only fill this in if a cube has no HoverTarget.")]
    [SerializeField] private string cubeId;

    private HoverTarget _hoverTarget;
    private bool _held;

    // The object that actually moves when grabbed. Passed to the tracker so it
    // can tell which hand took the cube and match the release back to it.
    private Transform CubeTransform => grabbable != null ? grabbable.transform : transform;

    // Explicit override first, then the HoverTarget, then the object name.
    // Taking it from the HoverTarget is what makes the two event streams
    // joinable without anyone having to type the same string twice.
    private string CubeId
    {
        get
        {
            if (!string.IsNullOrEmpty(cubeId)) return cubeId;
            if (_hoverTarget != null) return _hoverTarget.TargetId;
            return name;
        }
    }

    private void Awake()
    {
        // Same search order as SnapToPoint: parent first. On these cubes the
        // Grabbable sits above the component, so a children-only search finds
        // nothing and releases stop being counted without any visible symptom.
        if (grabbable == null)
            grabbable = GetComponentInParent<Grabbable>()
                     ?? GetComponentInChildren<Grabbable>()
                     ?? GetComponent<Grabbable>();

        _hoverTarget = GetComponent<HoverTarget>()
                    ?? GetComponentInChildren<HoverTarget>()
                    ?? GetComponentInParent<HoverTarget>();
    }

    private void OnEnable()
    {
        if (tracker == null) tracker = FindFirstObjectByType<ParticipantStateTracker>();

        if (grabbable == null)
        {
            Debug.LogWarning($"[CubeReleaseReporter] No Grabbable found on or under '{name}'. " +
                             "Grabs and releases from this cube will not be recorded.", this);
            return;
        }

        grabbable.WhenPointerEventRaised += OnPointerEvent;
    }

    private void OnDisable()
    {
        if (grabbable != null) grabbable.WhenPointerEventRaised -= OnPointerEvent;

        // Hidden while held (e.g. on a level change): don't leave the tracker
        // thinking a cube is still in hand.
        if (_held && tracker != null) tracker.NotifyGrabCancelled(CubeTransform);
        _held = false;
    }

    private void OnPointerEvent(PointerEvent evt)
    {
        // Grab and release are logged as a pair, so grab-to-release duration per
        // cube falls straight out of the event file - a reasonable proxy for
        // hesitation. Only the release feeds the random-grab counter.

        // The observer (multiplayer host) is not the participant: their own
        // grabs are neither logged nor counted. ObserverMode stops them
        // grabbing at all; this is the backstop.
        if (SessionLogger.ObserverHere) return;

        if (evt.Type == PointerEventType.Select)
        {
            SessionLogger.Instance?.LogEvent("grab", CubeId);
            _held = true;
            if (tracker != null) tracker.NotifyGrab(CubeTransform);
            return;
        }

        if (evt.Type == PointerEventType.Cancel)
        {
            // Cancel also fires for pointers that were only hovering - only
            // undo the hold count if this cube was actually grabbed.
            if (_held && tracker != null) tracker.NotifyGrabCancelled(CubeTransform);
            _held = false;
            return;
        }

        if (evt.Type != PointerEventType.Unselect) return;
        _held = false;

        SessionLogger.Instance?.LogEvent("release", CubeId);

        if (tracker != null) tracker.NotifyRelease(CubeTransform);
    }
}