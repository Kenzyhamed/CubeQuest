using System;
using UnityEngine;

/// <summary>
/// The generalization prompts (spec 3b), shared across a kind: all eight cubes
/// draw from the same clips, and so on. They speak about the category - the
/// cube, the disk, the shape - rather than the instance.
///
/// One of these, on the InterventionEngine object. Four entries keyed by
/// HoverKind, each with Condition A clips (added to the pool while A is on),
/// B1 clips (in the pool at the B1 stage) and B2 clips (at the B2 stage, in
/// B1's place). See PromptPool.
///
/// Banks may hold any number of clips. A new component starts them at 2 / 1 / 1.
/// </summary>
public class GeneralizationPrompts : MonoBehaviour
{
    [Serializable]
    public class KindPrompts
    {
        public HoverKind kind;
        [Tooltip("Added to the pool while Condition A is on. Any number of clips.")]
        public AudioClip[] conditionA = new AudioClip[PromptPool.GeneralizationACount];
        [Tooltip("Plays first when B1 starts, then is in the pool for the B1 stage only. " +
                 "Any number of clips.")]
        public AudioClip[] conditionB1 = new AudioClip[PromptPool.GeneralizationB1Count];
        [Tooltip("Plays first when B2 starts, then takes B1's place in the pool. " +
                 "Any number of clips.")]
        public AudioClip[] conditionB2 = new AudioClip[PromptPool.GeneralizationB2Count];

        public AudioClip[] Bank(PromptPool.Tier tier)
        {
            switch (tier)
            {
                case PromptPool.Tier.GeneralizationA:  return conditionA;
                case PromptPool.Tier.GeneralizationB1: return conditionB1;
                case PromptPool.Tier.GeneralizationB2: return conditionB2;
                default:                               return null;
            }
        }
    }

    static readonly HoverKind[] Kinds = { HoverKind.Cube, HoverKind.Disk, HoverKind.Shape, HoverKind.Slot };

    [SerializeField] KindPrompts[] kinds =
    {
        new KindPrompts { kind = HoverKind.Cube },
        new KindPrompts { kind = HoverKind.Disk },
        new KindPrompts { kind = HoverKind.Shape },
        new KindPrompts { kind = HoverKind.Slot },
    };

    static GeneralizationPrompts _instance;
    public static GeneralizationPrompts Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<GeneralizationPrompts>();
            return _instance;
        }
    }

    /// <summary>The entry for a kind, or null.</summary>
    public KindPrompts For(HoverKind kind)
    {
        if (kinds == null) return null;
        foreach (KindPrompts k in kinds)
            if (k != null && k.kind == kind) return k;
        return null;
    }

    /// <summary>The clips a kind uses for a generalization tier, or null.</summary>
    public AudioClip[] BankFor(HoverKind kind, PromptPool.Tier tier)
    {
        KindPrompts own = For(kind);
        AudioClip[] bank = own != null ? own.Bank(tier) : null;
        return HasAny(bank) ? bank : null;
    }

    static bool HasAny(AudioClip[] bank)
    {
        if (bank == null) return false;
        foreach (AudioClip c in bank) if (c != null) return true;
        return false;
    }

    void OnValidate()
    {
        foreach (HoverKind kind in Kinds)
        {
            int count = 0;
            if (kinds != null) foreach (KindPrompts k in kinds) if (k != null && k.kind == kind) count++;
            if (count != 1)
                Debug.LogWarning($"[CubeQuest/Audio] GeneralizationPrompts should have exactly one {kind} " +
                                 $"entry, has {count}.", this);
        }

        if (kinds == null) return;
        foreach (KindPrompts k in kinds)
        {
            if (k == null) continue;
            if (Array.IndexOf(Kinds, k.kind) < 0)
                Debug.LogWarning($"[CubeQuest/Audio] GeneralizationPrompts has an entry for {k.kind}, " +
                                 "which is not a goal kind.", this);
            foreach (PromptPool.Tier tier in new[] { PromptPool.Tier.GeneralizationA,
                                                     PromptPool.Tier.GeneralizationB1,
                                                     PromptPool.Tier.GeneralizationB2 })
            {
                AudioClip[] own = k.Bank(tier);
                if (HasAny(own)) WarnIfHoles(own, $"GeneralizationPrompts {k.kind} {tier}", this);
            }
        }
    }

    // A filled bank with empty slots is a half-done bank: say so.
    static void WarnIfHoles(AudioClip[] bank, string what, UnityEngine.Object context)
    {
        if (!HasAny(bank)) return;
        int missing = 0;
        foreach (AudioClip c in bank) if (c == null) missing++;
        if (missing > 0)
            Debug.LogWarning($"[CubeQuest/Audio] {what} has {missing} empty slot{(missing == 1 ? "" : "s")} " +
                             $"of {bank.Length}.", context);
    }

    /// <summary>
    /// For banks with an exact size (TargetPrompts, HoverPrompts): a
    /// half-filled bank would otherwise fail silently when it is needed.
    /// </summary>
    public static void WarnIfWrongSize(AudioClip[] bank, int size, string what, UnityEngine.Object context)
    {
        int count = bank != null ? bank.Length : 0;
        int missing = 0;
        if (bank != null) foreach (AudioClip c in bank) if (c == null) missing++;

        if (count != size)
            Debug.LogWarning($"[CubeQuest/Audio] {what} has {count} clip{(count == 1 ? "" : "s")} - " +
                             $"the bank should be exactly {size}.", context);
        else if (missing > 0)
            Debug.LogWarning($"[CubeQuest/Audio] {what} has {missing} empty slot{(missing == 1 ? "" : "s")} " +
                             $"of {size}.", context);
    }
}
