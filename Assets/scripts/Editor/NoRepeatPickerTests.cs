using NUnit.Framework;

/// <summary>EditMode tests for NoRepeatPicker, the prompt banks' random pick.</summary>
public class NoRepeatPickerTests
{
    static readonly System.Random Rng = new System.Random(1);
    static int Rand(int n) => Rng.Next(n);
    static bool All(int i) => true;

    [Test]
    public void NeverRepeatsTheLastClip()
    {
        int last = -1;
        for (int i = 0; i < 500; i++)
        {
            int pick = NoRepeatPicker.Pick(4, All, last, Rand);
            Assert.AreNotEqual(last, pick);
            last = pick;
        }
    }

    [Test]
    public void UsesEveryClipInTheBank()
    {
        var seen = new bool[4];
        int last = -1;
        for (int i = 0; i < 200; i++) { last = NoRepeatPicker.Pick(4, All, last, Rand); seen[last] = true; }
        Assert.IsTrue(seen[0] && seen[1] && seen[2] && seen[3]);
    }

    [Test]
    public void SkipsEmptySlots()
    {
        bool filled(int i) => i != 1 && i != 3;
        int last = -1;
        for (int i = 0; i < 100; i++)
        {
            last = NoRepeatPicker.Pick(4, filled, last, Rand);
            Assert.IsTrue(last == 0 || last == 2);
        }
    }

    [Test]
    public void EmptyBank_PlaysNothing()
    {
        Assert.AreEqual(-1, NoRepeatPicker.Pick(4, i => false, -1, Rand));
        Assert.AreEqual(-1, NoRepeatPicker.Pick(0, All, -1, Rand));
    }

    [Test]
    public void OneClip_RepeatsRatherThanGoingSilent()
    {
        Assert.AreEqual(2, NoRepeatPicker.Pick(4, i => i == 2, 2, Rand));
    }

    [Test]
    public void TwoClips_Alternate()
    {
        int last = 0;
        for (int i = 0; i < 20; i++)
        {
            int pick = NoRepeatPicker.Pick(2, All, last, Rand);
            Assert.AreEqual(1 - last, pick);
            last = pick;
        }
    }
}
