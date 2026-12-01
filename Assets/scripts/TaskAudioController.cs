using UnityEngine;

/// <summary>
/// The task's audio, which plays for every participant in every condition.
///
/// Split out from ConditionAController because Condition A is now a visual
/// manipulation only - the pulsing slot and the shaking cube. Audio is part of
/// the task itself, not part of the experimental manipulation, so nothing here
/// is ever gated on a condition flag.
///
/// If SoundStateMachine still has a ConditionAActive property that no-ops its
/// cycle methods when A is off, that gate has to go or be pinned true -
/// otherwise audio silently stops for participants not in condition A, which
/// is exactly the bug this split is meant to prevent.
/// </summary>
public class TaskAudioController : MonoBehaviour
{
    [SerializeField] private SoundStateMachine stateMachine;

    public void OnTrialStart(string targetLetter, int level)
    {
        if (stateMachine == null) return;

        stateMachine.targetLetter = targetLetter;
        stateMachine.StartLevel(level);
    }

    public void OnTrialEnd()
    {
        if (stateMachine != null) stateMachine.StopAudio();
    }

    /// <summary>Edge-triggered on grab, in every condition.</summary>
    public void OnGrabbed(bool isTargetLetter, bool colorCorrect, bool shapeCorrect, int level)
    {
        if (stateMachine == null || !isTargetLetter) return;

        stateMachine.OnCorrectCubeGrabbed();
        if (colorCorrect && level >= 3) stateMachine.OnCorrectColorHit();
        if (shapeCorrect && level >= 6) stateMachine.OnCorrectShapeHit();
    }

    /// <summary>Edge-triggered on release, in every condition.</summary>
    public void OnReleased()
    {
        if (stateMachine != null) stateMachine.OnCubeReleased();
    }
}
