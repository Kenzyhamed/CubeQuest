using System.Collections.Generic;
using NUnit.Framework;
using Tier = PromptPool.Tier;

/// <summary>EditMode tests for PromptPool, the growing prompt pool.</summary>
public class PromptPoolTests
{
    static readonly System.Random Rng = new System.Random(3);
    static int Rand(int n) => Rng.Next(n);
    static bool All(int s) => true;

    // Starting sizes: 2 specific, 2 A, 1 B1, 1 B2.
    static int Start(Tier t) => t == Tier.Specific || t == Tier.GeneralizationA ? 2 : 1;

    static HashSet<int> Reached(bool a, bool b1, bool b2, System.Func<Tier, int> countOf = null)
    {
        var seen = new HashSet<int>();
        int last = -1;
        for (int i = 0; i < 500; i++)
        {
            last = PromptPool.Pick(countOf ?? Start, All, a, b1, b2, last, Rand);
            seen.Add(last);
        }
        return seen;
    }

    static int S(Tier t, int i) => PromptPool.Encode(t, i);

    [Test]
    public void NoSupport_SpecificPairOnly()
    {
        CollectionAssert.AreEquivalent(new[] { S(Tier.Specific, 0), S(Tier.Specific, 1) }, Reached(false, false, false));
    }

    [Test]
    public void ConditionA_AddsGeneralizationA()
    {
        CollectionAssert.AreEquivalent(new[] { S(Tier.Specific, 0), S(Tier.Specific, 1),
                                              S(Tier.GeneralizationA, 0), S(Tier.GeneralizationA, 1) },
                                       Reached(true, false, false));
    }

    [Test]
    public void B1_AddsItsClip()
    {
        Assert.IsTrue(Reached(true, true, false).Contains(S(Tier.GeneralizationB1, 0)));
        Assert.IsFalse(Reached(true, true, false).Contains(S(Tier.GeneralizationB2, 0)));
    }

    [Test]
    public void B2_TakesB1sPlace()
    {
        HashSet<int> seen = Reached(true, false, true);
        Assert.IsTrue(seen.Contains(S(Tier.GeneralizationB2, 0)));
        Assert.IsFalse(seen.Contains(S(Tier.GeneralizationB1, 0)));
        Assert.AreEqual(5, seen.Count);
    }

    [Test]
    public void BiggerBanks_AllClipsUsed()
    {
        HashSet<int> seen = Reached(true, false, false, t => t == Tier.GeneralizationA ? 5 : 2);
        Assert.AreEqual(7, seen.Count);
        Assert.IsTrue(seen.Contains(S(Tier.GeneralizationA, 4)));
    }

    [Test]
    public void NeverRepeatsAcrossAGrowingPool()
    {
        int last = -1;
        for (int i = 0; i < 400; i++)
        {
            bool a = i >= 100, b1 = i >= 200 && i < 300, b2 = i >= 300;
            int pick = PromptPool.Pick(Start, All, a, b1, b2, last, Rand);
            Assert.AreNotEqual(last, pick);
            last = pick;
        }
    }

    [Test]
    public void EmptySpecific_StillUsesGeneralization()
    {
        int pick = PromptPool.Pick(Start, s => PromptPool.TierOf(s) != Tier.Specific, true, false, false, -1, Rand);
        Assert.AreEqual(Tier.GeneralizationA, PromptPool.TierOf(pick));
    }

    [Test]
    public void NothingAssigned_PlaysNothing()
    {
        Assert.AreEqual(-1, PromptPool.Pick(Start, s => false, true, true, true, -1, Rand));
    }

    [Test]
    public void RungStart_PlaysOnlyThatTier()
    {
        for (int i = 0; i < 50; i++)
            Assert.AreEqual(Tier.GeneralizationA,
                            PromptPool.TierOf(PromptPool.PickFromTier(Tier.GeneralizationA, Start, All, -1, Rand)));
        Assert.AreEqual(S(Tier.GeneralizationB1, 0), PromptPool.PickFromTier(Tier.GeneralizationB1, Start, All, -1, Rand));
    }

    [Test]
    public void RungStart_AvoidsTheLastClip()
    {
        for (int i = 0; i < 50; i++)
            Assert.AreEqual(S(Tier.GeneralizationA, 1),
                            PromptPool.PickFromTier(Tier.GeneralizationA, Start, All, S(Tier.GeneralizationA, 0), Rand));
    }

    [Test]
    public void RungStart_EmptyTier_PlaysNothing()
    {
        Assert.AreEqual(-1, PromptPool.PickFromTier(Tier.GeneralizationB1, Start, s => false, -1, Rand));
    }

    [Test]
    public void SlotsRoundTrip()
    {
        int s = PromptPool.Encode(Tier.GeneralizationB2, 3);
        Assert.AreEqual(Tier.GeneralizationB2, PromptPool.TierOf(s));
        Assert.AreEqual(3, PromptPool.IndexInTier(s));
    }
}
