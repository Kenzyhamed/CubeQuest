using NUnit.Framework;

/// <summary>EditMode tests for SpeechGate, the one-sound-at-a-time rule.</summary>
public class SpeechGateTests
{
    [Test]
    public void SecondClipWhilePlaying_IsDropped()
    {
        var g = new SpeechGate();
        Assert.IsTrue(g.TryStart(0f, 3f));
        Assert.IsFalse(g.TryStart(1f, 2f));
        Assert.AreEqual(3f, g.EndsAt);   // the first one is untouched
    }

    [Test]
    public void HalfSecondGap_AfterAClipEnds()
    {
        var g = new SpeechGate();
        g.TryStart(0f, 3f);
        Assert.IsFalse(g.TryStart(3.2f, 1f));
        Assert.IsTrue(g.TryStart(3.5f, 1f));
    }

    [Test]
    public void DroppedNotQueued_NothingPlaysLater()
    {
        var g = new SpeechGate();
        g.TryStart(0f, 3f);
        g.TryStart(1f, 2f);                 // dropped
        Assert.IsFalse(g.Speaking(3.6f));   // nothing took its turn afterwards
    }

    [Test]
    public void Feedback_InterruptsAPrompt()
    {
        var g = new SpeechGate();
        g.TryStart(0f, 5f);
        g.Interrupt(1f, 1f, feedback: true);
        Assert.AreEqual(2f, g.EndsAt);
    }

    [Test]
    public void Progress_CutsAPrompt()
    {
        var g = new SpeechGate();
        g.TryStart(0f, 5f);
        Assert.IsTrue(g.Cut(1f));
        Assert.IsFalse(g.Speaking(1f));
        Assert.IsTrue(g.TryStart(1.5f, 1f));   // after the gap
    }

    [Test]
    public void Progress_NeverCutsFeedback()
    {
        var g = new SpeechGate();
        g.Interrupt(0f, 2f, feedback: true);
        Assert.IsFalse(g.Cut(0.5f));
        Assert.IsTrue(g.Speaking(1f));
    }

    [Test]
    public void Cut_WithNothingPlaying_DoesNothing()
    {
        Assert.IsFalse(new SpeechGate().Cut(0f));
    }

    [Test]
    public void Cooldown_BlocksTheSameResponseFor10s()
    {
        var g = new SpeechGate();
        g.MarkResponse("NotLooking", 0f);
        Assert.IsTrue(g.CoolingDown("NotLooking", 9.9f));
        Assert.IsFalse(g.CoolingDown("NotLooking", 10f));
    }

    [Test]
    public void Cooldown_IsPerResponse()
    {
        var g = new SpeechGate();
        g.MarkResponse("NotLooking", 0f);
        Assert.IsFalse(g.CoolingDown("TargetPrompt", 1f));
    }
}
