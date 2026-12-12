using System;
using UnityEngine;

/// <summary>
/// Hover's own prompt bank (spec 3b): what to say when the participant's hand
/// has stopped at something but they do not act - "pick it up", "go on, grab
/// it". Separate from the goal prompts NoIntentionalInitiation uses
/// (TargetPrompts + GeneralizationPrompts).
///
/// One of these, on the InterventionEngine object. One General bank, used for
/// every hover whatever the goal is - starts at 2 clips, add as many as you
/// like. Optionally, a kind (the current goal's: cube, disk, shape, slot) can
/// have its own clips, which then replace the General ones for that kind;
/// leave a kind empty to use General.
///
/// While the concern is Hover, the prompt cycle draws from here instead of
/// the goal pool, at random, never the clip played last. Rung-start clips
/// (A / B1 / B2) are the ladder's and still play first when a rung starts.
/// </summary>
public class HoverPrompts : MonoBehaviour
{
    public const int GeneralStartSize = 2;

    [Serializable]
    public class KindPrompts
    {
        public HoverKind kind;
        [Tooltip("Optional. Replaces the General clips when the goal is this kind. Empty = use General.")]
        public AudioClip[] clips = new AudioClip[0];
    }

    [Tooltip("Played for every hover, whatever the goal. Any number of clips.")]
    public AudioClip[] general = new AudioClip[GeneralStartSize];

    [SerializeField] KindPrompts[] kinds =
    {
        new KindPrompts { kind = HoverKind.Cube },
        new KindPrompts { kind = HoverKind.Disk },
        new KindPrompts { kind = HoverKind.Shape },
        new KindPrompts { kind = HoverKind.Slot },
    };

    static HoverPrompts _instance;
    public static HoverPrompts Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<HoverPrompts>();
            return _instance;
        }
    }

    /// <summary>
    /// The clips for a hover while the goal is this kind: the kind's own if it
    /// has any, otherwise General.
    /// </summary>
    public AudioClip[] For(HoverKind kind)
    {
        if (kinds != null)
            foreach (KindPrompts k in kinds)
                if (k != null && k.kind == kind && HasAny(k.clips)) return k.clips;
        return general;
    }

    static bool HasAny(AudioClip[] bank)
    {
        if (bank == null) return false;
        foreach (AudioClip c in bank) if (c != null) return true;
        return false;
    }

    void OnValidate()
    {
        if (!HasAny(general))
            Debug.LogWarning("[CubeQuest/Audio] HoverPrompts General has no clips - hovers will fall " +
                             "back to the goal prompts.", this);
        WarnIfHoles(general, "HoverPrompts General");
        if (kinds != null)
            foreach (KindPrompts k in kinds)
                if (k != null) WarnIfHoles(k.clips, $"HoverPrompts {k.kind}");
    }

    void WarnIfHoles(AudioClip[] bank, string what)
    {
        if (!HasAny(bank)) return;
        int missing = 0;
        foreach (AudioClip c in bank) if (c == null) missing++;
        if (missing > 0)
            Debug.LogWarning($"[CubeQuest/Audio] {what} has {missing} empty slot{(missing == 1 ? "" : "s")} " +
                             $"of {bank.Length}.", this);
    }
}
