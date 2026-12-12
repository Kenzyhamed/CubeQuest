/// <summary>
/// The rules of InterventionLadder, with no Unity state - time is passed in -
/// so they are unit-testable (Editor/LadderModelTests).
///
///   not running, stalled, concern latched -> starts at rung 1, concern FROZEN
///   running, stalled                      -> one rung per RungSeconds, up to MaxRung
///   running, not stalled (progressing)    -> PAUSED: holds its rung, the clock
///                                            stops; resumes if they stall again
///   Stop()                                -> the action was performed (a
///                                            requirement satisfied) or the trial
///                                            ended; the next stall starts at rung 1
///
/// The conditions stay on until the action is performed - making progress
/// toward it is not enough to take the support away (the caller decides when
/// to Stop). While running, a newly latched concern relabels the ladder
/// (Retarget) but never restarts it: the rung and its clock carry on, so a
/// flickering classifier cannot hold the escalation back.
/// </summary>
public sealed class LadderModel
{
    public const int MaxRung = 4;

    public float RungSeconds;

    /// <summary>0 when not running, else 1..MaxRung.</summary>
    public int Rung { get; private set; }

    public bool Running => Rung > 0;

    /// <summary>Running but not escalating, because the participant is making progress.</summary>
    public bool Paused { get; private set; }

    /// <summary>The concern the ladder is running for; None when not running.</summary>
    public Concern FrozenConcern { get; private set; }

    /// <summary>Stalled seconds since the ladder started - progress pauses it.</summary>
    public float ElapsedSeconds { get; private set; }

    public LadderModel(float rungSeconds = 10f)
    {
        RungSeconds = rungSeconds;
    }

    /// <summary>
    /// One frame. stalled = ProgressGate is Stalled. Returns true on a frame a
    /// rung is entered. Never stops the ladder - call Stop for that.
    /// </summary>
    public bool Tick(bool stalled, Concern latched, float dt)
    {
        if (!Running)
        {
            if (!stalled || latched == Concern.None) return false;

            FrozenConcern = latched;
            ElapsedSeconds = 0f;
            Paused = false;
            Rung = 1;
            return true;
        }

        Paused = !stalled;
        if (Paused) return false;

        ElapsedSeconds += dt;

        int target = 1 + (RungSeconds > 0f ? (int)(ElapsedSeconds / RungSeconds) : MaxRung);
        if (target > MaxRung) target = MaxRung;
        if (target == Rung) return false;

        Rung = target;
        return true;
    }

    /// <summary>
    /// While running, the ladder follows the latched concern (e.g. hovering
    /// begins mid-escalation). Rung and clock are kept. True if it changed.
    /// </summary>
    public bool Retarget(Concern latched)
    {
        if (!Running || latched == Concern.None || latched == FrozenConcern) return false;
        FrozenConcern = latched;
        return true;
    }

    /// <summary>The action was performed, or the trial ended.</summary>
    public void Stop()
    {
        Rung = 0;
        Paused = false;
        FrozenConcern = Concern.None;
        ElapsedSeconds = 0f;
    }
}
