using System;
using System.Collections.Generic;

/// <summary>
/// The prompt pool (spec 3b), in four tiers:
///
///   Specific           the goal object's own clips     always
///   Generalization A   the goal's kind, shared          Condition A on
///   Generalization B1  the goal's kind, shared          at the B1 stage
///   Generalization B2  the goal's kind, shared          at the B2 stage
///
/// Specific and A accumulate; B1 and B2 are never in the same pool - B2
/// takes B1's place (the caller passes b1 false at B2). When a rung starts,
/// its own tier plays once first (PickFromTier), then the whole pool.
///
/// Banks can hold any number of clips (2 / 2 / 1 / 1 are the starting
/// sizes). A slot is Encode(tier, index): it means the same clip whatever is
/// on, so the slot alone crosses the network and the receiver needs no
/// condition state to resolve it.
///
/// Pure, so it is unit-testable (Editor/PromptPoolTests).
/// </summary>
public static class PromptPool
{
    // Starting sizes of the banks - what a new component is created with.
    public const int SpecificCount = 2;
    public const int GeneralizationACount = 2;
    public const int GeneralizationB1Count = 1;
    public const int GeneralizationB2Count = 1;

    /// <summary>Most clips a single bank can hold.</summary>
    public const int MaxPerTier = 64;

    public enum Tier { Specific, GeneralizationA, GeneralizationB1, GeneralizationB2 }

    public static int Encode(Tier tier, int index) => (int)tier * MaxPerTier + index;
    public static Tier TierOf(int slot) => (Tier)(slot / MaxPerTier);
    public static int IndexInTier(int slot) => slot % MaxPerTier;

    public static bool IsValid(int slot) => slot >= 0 && slot < 4 * MaxPerTier;

    /// <summary>Is this tier part of the pool right now?</summary>
    public static bool InPool(Tier tier, bool conditionA, bool conditionB1, bool conditionB2)
    {
        switch (tier)
        {
            case Tier.Specific:         return true;
            case Tier.GeneralizationA:  return conditionA;
            case Tier.GeneralizationB1: return conditionB1;
            default:                    return conditionB2;
        }
    }

    /// <summary>
    /// A slot from the current pool, at random, never the one played last.
    /// countOf(tier) is that bank's length; hasClip(slot) whether the slot has a
    /// clip. -1 when the pool has nothing to play.
    /// </summary>
    public static int Pick(Func<Tier, int> countOf, Func<int, bool> hasClip,
                           bool conditionA, bool conditionB1, bool conditionB2,
                           int last, Func<int, int> randomBelow)
    {
        var slots = new List<int>();
        foreach (Tier t in (Tier[])Enum.GetValues(typeof(Tier)))
            if (InPool(t, conditionA, conditionB1, conditionB2)) AddTier(slots, t, countOf(t));
        return PickFrom(slots, hasClip, last, randomBelow);
    }

    /// <summary>
    /// A slot from one tier only, never the one played last - for the clip
    /// that plays first when that tier's rung starts. -1 when the tier is empty.
    /// </summary>
    public static int PickFromTier(Tier tier, Func<Tier, int> countOf, Func<int, bool> hasClip,
                                   int last, Func<int, int> randomBelow)
    {
        var slots = new List<int>();
        AddTier(slots, tier, countOf(tier));
        return PickFrom(slots, hasClip, last, randomBelow);
    }

    static void AddTier(List<int> slots, Tier tier, int count)
    {
        count = Math.Min(Math.Max(count, 0), MaxPerTier);
        for (int i = 0; i < count; i++) slots.Add(Encode(tier, i));
    }

    static int PickFrom(List<int> slots, Func<int, bool> hasClip, int last, Func<int, int> randomBelow)
    {
        int lastIndex = slots.IndexOf(last);
        int pick = NoRepeatPicker.Pick(slots.Count, i => hasClip(slots[i]), lastIndex, randomBelow);
        return pick < 0 ? -1 : slots[pick];
    }
}
