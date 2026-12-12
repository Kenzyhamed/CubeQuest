using UnityEngine;

/// <summary>
/// The task's audio, which plays for every participant in every condition:
/// silenced at trial end. Level-start audio (trial instruction, then the
/// level's intro clip) is fired by PhaseDirector.LoadLevel; placement and
/// wrong-hit feedback by SnapToPoint. Nothing here is ever gated on a
/// condition flag (spec 3b).
/// </summary>
public class TaskAudioController : MonoBehaviour
{
    [SerializeField] private SoundStateMachine stateMachine;

    public void OnTrialEnd()
    {
        if (stateMachine != null) stateMachine.StopAudio();
    }
}
