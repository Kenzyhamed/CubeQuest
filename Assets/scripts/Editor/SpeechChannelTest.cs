using UnityEditor;
using UnityEngine;

/// <summary>
/// CubeQuest > Test Speech Channel (Play mode): plays the first "correct"
/// clip from SoundStateMachine through CueAudio, the one speech channel, as
/// an interrupt - so it plays whatever else is going on. Hearing it means the
/// channel and the audio output work, and any silence is about what is (not)
/// being triggered or assigned.
/// </summary>
public static class SpeechChannelTest
{
    [MenuItem("CubeQuest/Test Speech Channel")]
    static void Test()
    {
        SoundStateMachine sounds = Object.FindFirstObjectByType<SoundStateMachine>(FindObjectsInactive.Include);
        AudioClip clip = null;
        if (sounds != null && sounds.correct != null)
            foreach (AudioClip c in sounds.correct) if (c != null) { clip = c; break; }

        if (clip == null)
        {
            Debug.LogWarning("[CubeQuest/Audio] Test: no 'correct' clip on SoundStateMachine to play.");
            return;
        }

        AudioListener listener = Object.FindFirstObjectByType<AudioListener>();
        Debug.Log($"[CubeQuest/Audio] Test: playing '{clip.name}' through CueAudio. " +
                  $"AudioListener: {(listener != null ? listener.name + (listener.isActiveAndEnabled ? "" : " (DISABLED)") : "NONE")}, " +
                  $"listener volume {AudioListener.volume}, paused {AudioListener.pause}, " +
                  $"editor muted {EditorUtility.audioMasterMute}.");
        CueAudio.Interrupt(clip);
    }

    [MenuItem("CubeQuest/Test Speech Channel", true)]
    static bool CanTest() => Application.isPlaying;
}
