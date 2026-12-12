using UnityEngine;
using System.Collections;

/// <summary>
/// Task feedback and level-start audio (spec 3b). Plays in every condition,
/// always - the Condition A gate that was once here must not come back.
///
/// Everything is spoken through CueAudio, the one speech channel:
///
///   PlayLevelStart   the protocol's trial instruction, at the start of every
///                    trial. It waits for the channel (the last trial's
///                    feedback may still be playing), then claims it.
///   OnCorrectPlaced  all-correct placement      } feedback INTERRUPTS
///   OnWrongPlaced    wrong letter on the slot   } whatever is playing,
///   OnWrongColorHit  wrong colour               } rather than being
///   OnWrongShapeHit  wrong shape                } dropped
/// </summary>
public class SoundStateMachine : MonoBehaviour
{
    [Header("Success")]
    public AudioClip[] correct;

    [Header("Wrong feedback")]
    public AudioClip[] wrongColor;
    public AudioClip[] wrongLetter;
    public AudioClip[] wrongShape;

    [Header("Level start")]
    [Tooltip("Longest the level-start audio waits for the channel to be free " +
             "before giving up (it is then dropped, like any other clip).")]
    public float levelStartMaxWaitSeconds = 20f;

    Coroutine _levelStart;

    AudioClip PickRandom(AudioClip[] clips)
    {
        if (clips == null || clips.Length == 0) return null;
        return clips[Random.Range(0, clips.Length)];
    }

    /// <summary>The trial instruction. Null: nothing plays.</summary>
    public void PlayLevelStart(AudioClip trialInstruction)
    {
        CancelLevelStart();
        if (trialInstruction == null) return;
        _levelStart = StartCoroutine(LevelStart(trialInstruction));
    }

    IEnumerator LevelStart(AudioClip instruction)
    {
        // Wait (bounded) for the channel - the last trial's feedback, say.
        float giveUpAt = Time.time + levelStartMaxWaitSeconds;
        while (CueAudio.Busy && Time.time < giveUpAt) yield return null;

        if (!CueAudio.TryPlayProtected(instruction))   // finishes through hovers; NotLooking / a break replays it
            CubeQuestDebug.Log("[CubeQuest/Audio] level-start audio dropped - channel still busy", this);
        _levelStart = null;
    }

    void CancelLevelStart()
    {
        if (_levelStart != null) { StopCoroutine(_levelStart); _levelStart = null; }
    }

    /// <summary>
    /// Trial over: a level-start sequence still waiting is abandoned. Whatever
    /// is already playing - the placement feedback, typically - finishes.
    /// </summary>
    public void StopAudio() => CancelLevelStart();

    public void OnCorrectPlaced() => CueAudio.Interrupt(PickRandom(correct));
    public void OnWrongPlaced()   => CueAudio.Interrupt(PickRandom(wrongLetter));
    public void OnWrongColorHit() => CueAudio.Interrupt(PickRandom(wrongColor));
    public void OnWrongShapeHit() => CueAudio.Interrupt(PickRandom(wrongShape));
}
