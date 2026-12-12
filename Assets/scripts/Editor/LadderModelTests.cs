using NUnit.Framework;

/// <summary>EditMode tests for LadderModel, the rules behind InterventionLadder.</summary>
public class LadderModelTests
{
    const float Dt = 0.02f;

    // Feeds `seconds` of frames; returns how many frames changed the rung.
    static int Feed(LadderModel m, bool stalled, Concern latched, float seconds)
    {
        int changes = 0;
        int frames = (int)System.Math.Round(seconds / Dt);
        for (int i = 0; i < frames; i++) if (m.Tick(stalled, latched, Dt)) changes++;
        return changes;
    }

    [Test]
    public void NotStalled_NeverRuns()
    {
        var m = new LadderModel(10f);
        Feed(m, false, Concern.Hover, 60f);
        Assert.IsFalse(m.Running);
        Assert.AreEqual(0, m.Rung);
    }

    [Test]
    public void Stalled_WithNoConcernYet_Waits()
    {
        var m = new LadderModel(10f);
        Feed(m, true, Concern.None, 5f);
        Assert.IsFalse(m.Running);
    }

    [Test]
    public void Stall_StartsAtRung1_Immediately()
    {
        var m = new LadderModel(10f);
        Assert.IsTrue(m.Tick(true, Concern.Hover, Dt));
        Assert.AreEqual(1, m.Rung);
        Assert.AreEqual(Concern.Hover, m.FrozenConcern);
    }

    [Test]
    public void OneRungPerInterval()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.Hover, Dt);
        Feed(m, true, Concern.Hover, 9.9f);
        Assert.AreEqual(1, m.Rung, "not yet 10s");
        Feed(m, true, Concern.Hover, 0.2f);
        Assert.AreEqual(2, m.Rung);
        Feed(m, true, Concern.Hover, 10f);
        Assert.AreEqual(3, m.Rung);
        Feed(m, true, Concern.Hover, 10f);
        Assert.AreEqual(4, m.Rung);
    }

    [Test]
    public void StopsAtTheLastRung()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.Hover, Dt);
        Feed(m, true, Concern.Hover, 120f);
        Assert.AreEqual(LadderModel.MaxRung, m.Rung);
    }

    [Test]
    public void EachRungIsEnteredOnce()
    {
        var m = new LadderModel(10f);
        int changes = (m.Tick(true, Concern.Hover, Dt) ? 1 : 0) + Feed(m, true, Concern.Hover, 60f);
        Assert.AreEqual(4, changes, "rungs 1, 2, 3, 4 - and nothing after");
    }

    [Test]
    public void Concern_IsFrozenWhileRunning()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.Hover, Dt);
        Feed(m, true, Concern.RandomGrab, 15f);
        Assert.AreEqual(Concern.Hover, m.FrozenConcern);
        Assert.AreEqual(2, m.Rung, "and the flicker did not restart the escalation");
    }

    [Test]
    public void Progress_PausesTheLadder_WithoutSwitchingAnythingOff()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.Hover, Dt);
        Feed(m, true, Concern.Hover, 15f);
        Assert.AreEqual(2, m.Rung);

        Assert.IsFalse(m.Tick(false, Concern.Hover, Dt), "progress is not a rung change");
        Feed(m, false, Concern.Hover, 60f);
        Assert.IsTrue(m.Running, "conditions stay until the action is performed");
        Assert.IsTrue(m.Paused);
        Assert.AreEqual(2, m.Rung, "and it does not climb while they make progress");
        Assert.AreEqual(Concern.Hover, m.FrozenConcern);
    }

    [Test]
    public void StallingAgain_ResumesWhereItPaused()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.Hover, Dt);
        Feed(m, true, Concern.Hover, 8f);
        Feed(m, false, Concern.Hover, 30f);
        Feed(m, true, Concern.Hover, 2.5f);
        Assert.IsFalse(m.Paused);
        Assert.AreEqual(2, m.Rung, "8s + 2.5s stalled = past the 10s rung");
    }

    [Test]
    public void Stop_SwitchesOff()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.Hover, Dt);
        Feed(m, true, Concern.Hover, 15f);
        m.Stop();
        Assert.IsFalse(m.Running);
        Assert.AreEqual(0, m.Rung);
        Assert.AreEqual(Concern.None, m.FrozenConcern);
    }

    [Test]
    public void AfterTheActionIsPerformed_NextStallRestartsAtRung1()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.Hover, Dt);
        Feed(m, true, Concern.Hover, 25f);
        Assert.AreEqual(3, m.Rung);

        m.Stop();
        Feed(m, false, Concern.Hover, 1f);
        Assert.IsFalse(m.Running, "progress alone does not restart it");
        m.Tick(true, Concern.NoIntentionalInitiation, Dt);
        Assert.AreEqual(1, m.Rung);
        Assert.AreEqual(Concern.NoIntentionalInitiation, m.FrozenConcern, "the new stall's concern");
    }
    [Test]
    public void Retarget_FollowsTheConcern_KeepsRungAndClock()
    {
        var m = new LadderModel(10f);
        m.Tick(true, Concern.NoIntentionalInitiation, Dt);
        Feed(m, true, Concern.NoIntentionalInitiation, 12f);
        Assert.AreEqual(2, m.Rung);
        float elapsed = m.ElapsedSeconds;

        Assert.IsTrue(m.Retarget(Concern.Hover));
        Assert.AreEqual(Concern.Hover, m.FrozenConcern);
        Assert.AreEqual(2, m.Rung);
        Assert.AreEqual(elapsed, m.ElapsedSeconds);
        Assert.IsFalse(m.Retarget(Concern.Hover), "same concern is no change");
        Assert.IsFalse(m.Retarget(Concern.None), "None never relabels");
    }

    [Test]
    public void Retarget_DoesNothingWhenNotRunning()
    {
        var m = new LadderModel(10f);
        Assert.IsFalse(m.Retarget(Concern.Hover));
        Assert.AreEqual(Concern.None, m.FrozenConcern);
    }
}
