using NUnit.Framework;

/// <summary>EditMode tests for LookAwayModel, the NotLooking gate's rules.</summary>
public class LookAwayModelTests
{
    const float Dt = 0.02f;

    static LookAwayModel.Change Feed(LookAwayModel m, bool away, float seconds)
    {
        var last = LookAwayModel.Change.None;
        int frames = (int)System.Math.Round(seconds / Dt);
        for (int i = 0; i < frames; i++)
        {
            var c = m.Tick(away, Dt);
            if (c != LookAwayModel.Change.None) last = c;
        }
        return last;
    }

    [Test]
    public void Looking_NeverSuspends()
    {
        var m = new LookAwayModel();
        Feed(m, false, 60f);
        Assert.IsFalse(m.Suspended);
        Assert.IsFalse(m.HandShown);
    }

    [Test]
    public void LookingAway_SuspendsAtOnce()
    {
        var m = new LookAwayModel();
        Assert.AreEqual(LookAwayModel.Change.WentAway, m.Tick(true, Dt));
        Assert.IsTrue(m.Suspended);
        Assert.IsFalse(m.HandShown, "the hand waits 5s");
    }

    [Test]
    public void HandAppearsAt5s()
    {
        var m = new LookAwayModel(5f, 4f);
        m.Tick(true, Dt);
        Feed(m, true, 4.9f);
        Assert.IsFalse(m.HandShown);
        Assert.AreEqual(LookAwayModel.Change.HandDue, Feed(m, true, 0.2f));
        Assert.IsTrue(m.HandShown);
    }

    [Test]
    public void LookingBack_ClearsTheHandAtOnce_ButStaysSuspended()
    {
        var m = new LookAwayModel(5f, 4f);
        m.Tick(true, Dt);
        Feed(m, true, 6f);
        Assert.AreEqual(LookAwayModel.Change.CameBack, m.Tick(false, Dt));
        Assert.IsFalse(m.HandShown);
        Assert.IsTrue(m.Suspended, "engine waits for 4s of looking");
    }

    [Test]
    public void Resumes_After4ContinuousSeconds()
    {
        var m = new LookAwayModel(5f, 4f);
        m.Tick(true, Dt);
        Feed(m, true, 1f);
        Feed(m, false, 3.9f);
        Assert.IsTrue(m.Suspended);
        Assert.AreEqual(LookAwayModel.Change.Resumed, Feed(m, false, 0.2f));
        Assert.IsFalse(m.Suspended);
    }

    [Test]
    public void AGlanceBack_DoesNotCount()
    {
        var m = new LookAwayModel(5f, 4f);
        m.Tick(true, Dt);
        Feed(m, true, 1f);
        Feed(m, false, 3f);      // nearly recovered
        Feed(m, true, 0.1f);     // looks away again
        Feed(m, false, 3.5f);    // the recovery starts over
        Assert.IsTrue(m.Suspended);
        Assert.AreEqual(LookAwayModel.Change.Resumed, Feed(m, false, 1f));
    }

    [Test]
    public void HandDelay_CountsAwayTimeAcrossGlances()
    {
        var m = new LookAwayModel(5f, 4f);
        m.Tick(true, Dt);
        Feed(m, true, 3f);
        Feed(m, false, 0.5f);
        Feed(m, true, 2.1f);
        Assert.IsTrue(m.HandShown, "3s + 2.1s away");
    }

    [Test]
    public void LookingAwayAgainAfterTheHand_ShowsItAgainAtOnce()
    {
        var m = new LookAwayModel(5f, 4f);
        m.Tick(true, Dt);
        Feed(m, true, 6f);
        Feed(m, false, 1f);
        Assert.AreEqual(LookAwayModel.Change.HandDue, m.Tick(true, Dt));
        Assert.IsTrue(m.HandShown);
    }

    [Test]
    public void AfterResuming_ANewLookAwayStartsFresh()
    {
        var m = new LookAwayModel(5f, 4f);
        m.Tick(true, Dt);
        Feed(m, true, 6f);
        Feed(m, false, 5f);
        Assert.IsFalse(m.Suspended);
        m.Tick(true, Dt);
        Assert.IsFalse(m.HandShown, "the 5s count starts again");
    }

    [Test]
    public void Reset_ClearsEverything()
    {
        var m = new LookAwayModel();
        m.Tick(true, Dt);
        Feed(m, true, 6f);
        m.Reset();
        Assert.IsFalse(m.Suspended);
        Assert.IsFalse(m.HandShown);
        Assert.AreEqual(0f, m.AwaySeconds);
    }
}
