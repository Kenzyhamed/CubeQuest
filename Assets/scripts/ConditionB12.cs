using System.Collections;
using UnityEngine;

public class ArmGuideCubeToItsSlot : MonoBehaviour
{
    [Header("What moves")]
    public Animator handAnimator;
    public Transform slot;

    bool _showing = false;
    Vector3 _targetPosition;

    void Start() => SetVisibility(false);

    /// <summary>True between Show and Hide. Cleared if this object is disabled.</summary>
    public bool IsShowing => _showing;

    // Disabled mid-show: the Animator drops its parameters on disable, so
    // coming back "showing" would put a visible hand in the Idle pose, and
    // ConditionBController would never re-show it. Come back hidden instead;
    // ConditionBController sees IsShowing false and shows it afresh.
    void OnDisable()
    {
        _showing = false;
        SetVisibility(false);
    }

    public void Show(Vector3 targetPosition, bool isAtColorOrShape, bool isB1, bool isB2)
    {

        _targetPosition = targetPosition;

        if (!_showing)
        {
            _offset = DefaultOffset;
            transform.position = HandPositionFor(_targetPosition);
        }

        if (isB1)
        {
            if (handAnimator != null)
                handAnimator.SetBool("isPointing", true);
        }

        if (isB2)
        {
            bool useRelease = Vector3.Distance(_targetPosition, slot.position) < 0.05f;

            if (handAnimator != null)
            {
                handAnimator.SetBool("isGrab",     !useRelease && !isAtColorOrShape);
                handAnimator.SetBool("isRelease",   useRelease && !isAtColorOrShape);
                handAnimator.SetBool("isKeepHold", !useRelease && isAtColorOrShape);
                handAnimator.SetBool("isPointing", false);
            }
        }

        string pose = !isB2 ? "point"
                    : isAtColorOrShape ? "keep-hold"
                    : slot != null && Vector3.Distance(_targetPosition, slot.position) < 0.05f ? "release"
                    : "grab";
        CubeQuestDebug.Log($"[CubeQuest/ArmGuide] {(isB2 ? "B2" : "B1")} {pose} at {_targetPosition}", this);

        _showing = true;
        SetVisibility(true);
    }

    public void Hide()
    {
        _showing = false;
        if (handAnimator != null)
        {
            handAnimator.SetBool("isPointing", false);
            handAnimator.SetBool("isGrab",     false);
            handAnimator.SetBool("isRelease",  false);
            handAnimator.SetBool("isKeepHold", false);

            // Every transition back to Idle in HandController needs ALL four
            // bools false on the same animator update. A Hide followed by a
            // Show in the same frame (the B1 -> B2 swap) never gives it one, so
            // the hand stayed pointing while B2 was logged. Jump to Idle
            // directly; from there each pose needs only its own bool.
            if (handAnimator.isActiveAndEnabled)
                handAnimator.Play("Idle", 0, 0f);
        }
        SetVisibility(false);
    }

    // ── scripted use (tutorials) ──────────────────────────────────────────

    public enum Pose { Idle, Point, Grab, KeepHold, Release }

    /// <summary>Condition B's offset: a little below and in front of the target.</summary>
    public static readonly Vector3 DefaultOffset = new Vector3(0f, -0.1f, -0.15f);

    Vector3 _offset = DefaultOffset;

    // Where the hand sits for a given target.
    Vector3 HandPositionFor(Vector3 target) => target + _offset;

    /// <summary>
    /// Show the hand at a target (plus offset) in one pose. The pose's state
    /// is entered directly, from the start, with its own bool set so the
    /// controller does not leave it; Idle (no bools) is the neutral hand.
    /// Grab and Release loop - use PlayOnce for a single motion.
    /// </summary>
    public void ShowPose(Pose pose, Vector3 target, Vector3 offset)
    {
        _offset = offset;
        _targetPosition = target;
        transform.position = HandPositionFor(target);
        SetPose(pose);
        _showing = true;
        SetVisibility(true);
    }

    public void ShowPose(Pose pose, Vector3 target) => ShowPose(pose, target, DefaultOffset);

    /// <summary>Change pose where the hand is.</summary>
    public void SetPose(Pose pose)
    {
        if (handAnimator == null) return;
        handAnimator.SetBool("isPointing", pose == Pose.Point);
        handAnimator.SetBool("isGrab",     pose == Pose.Grab);
        handAnimator.SetBool("isRelease",  pose == Pose.Release);
        handAnimator.SetBool("isKeepHold", pose == Pose.KeepHold);
        if (handAnimator.isActiveAndEnabled) handAnimator.Play(StateName(pose), 0, 0f);
    }

    /// <summary>
    /// Play a pose's motion once - or the first 'fraction' of it - then settle
    /// into 'then' (KeepHold after a grab, Idle after a release).
    /// </summary>
    public IEnumerator PlayOnce(Pose pose, Pose then, float fraction = 1f)
    {
        SetPose(pose);
        yield return null;   // let the animator enter the state before reading its length

        float seconds = 0.5f;
        if (handAnimator != null && handAnimator.isActiveAndEnabled)
        {
            AnimatorStateInfo info = handAnimator.GetCurrentAnimatorStateInfo(0);
            float speed = Mathf.Abs(info.speedMultiplier * handAnimator.speed);
            if (info.length > 0f && speed > 0f) seconds = info.length / speed;
        }
        yield return new WaitForSeconds(seconds * Mathf.Clamp01(fraction));

        SetPose(then);
    }

    static string StateName(Pose pose) => pose switch
    {
        Pose.Point    => "point",
        Pose.Grab     => "Grab",
        Pose.KeepHold => "KeepHold",
        Pose.Release  => "Release",
        _             => "Idle",
    };

    /// <summary>Move a showing hand with its target (carrying a cube), pose unchanged.</summary>
    public void MoveTo(Vector3 target)
    {
        _targetPosition = target;
        transform.position = HandPositionFor(target);
    }

    void SetVisibility(bool visible)
    {
        foreach (Renderer r in GetComponentsInChildren<Renderer>())
            r.enabled = visible;
    }
}