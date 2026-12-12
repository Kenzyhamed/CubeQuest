/// <summary>
/// The rules of the NotLooking gate (engine spec section 3, "Not looking
/// pre-empts the ladder"), with no Unity state - time is passed in - so they
/// are unit-testable (Editor/LookAwayModelTests).
///
///   Looking     normal engine
///   Away        head past the threshold. The engine is SUSPENDED: the stall
///               clock does not run, the ladder holds. After HandDelaySeconds
///               away, the pointing hand is due.
///   Recovering  head back under the threshold. The hand clears at once, but
///               the engine stays suspended until the head has stayed back for
///               RecoverSeconds continuously. Looking away again returns to
///               Away - a glance back does not count.
///
/// Resumed is returned on the frame Recovering completes: the caller restarts
/// the engine from scratch (stall clock zeroed, ladder from rung 1).
///
/// The hand delay counts time Away across the whole suspension, so a glance
/// back does not restart it: someone flicking toward the shelves and away
/// again still gets the hand 5s into looking away.
/// </summary>
public sealed class LookAwayModel
{
    public enum Phase { Looking, Away, Recovering }

    public enum Change { None, WentAway, HandDue, CameBack, Resumed }

    public float HandDelaySeconds;
    public float RecoverSeconds;

    public Phase Current { get; private set; } = Phase.Looking;

    /// <summary>Away or Recovering: the normal engine must not run.</summary>
    public bool Suspended => Current != Phase.Looking;

    /// <summary>Show the pointing hand: Away, and away long enough.</summary>
    public bool HandShown => Current == Phase.Away && AwaySeconds >= HandDelaySeconds;

    /// <summary>Time spent Away in this suspension (not reset by a glance back).</summary>
    public float AwaySeconds { get; private set; }

    /// <summary>Continuous time back while Recovering.</summary>
    public float RecoveringSeconds { get; private set; }

    /// <summary>The whole suspension, away and recovering.</summary>
    public float SuspendedSeconds { get; private set; }

    public LookAwayModel(float handDelaySeconds = 5f, float recoverSeconds = 4f)
    {
        HandDelaySeconds = handDelaySeconds;
        RecoverSeconds = recoverSeconds;
    }

    /// <summary>One frame. headAway = head past the NotLooking threshold.</summary>
    public Change Tick(bool headAway, float dt)
    {
        switch (Current)
        {
            case Phase.Looking:
                if (!headAway) return Change.None;
                Current = Phase.Away;
                AwaySeconds = 0f;
                RecoveringSeconds = 0f;
                SuspendedSeconds = 0f;
                return Change.WentAway;

            case Phase.Away:
                SuspendedSeconds += dt;
                if (!headAway)
                {
                    Current = Phase.Recovering;
                    RecoveringSeconds = 0f;
                    return Change.CameBack;
                }
                bool wasShown = AwaySeconds >= HandDelaySeconds;
                AwaySeconds += dt;
                return !wasShown && AwaySeconds >= HandDelaySeconds ? Change.HandDue : Change.None;

            default: // Recovering
                SuspendedSeconds += dt;
                if (headAway)
                {
                    Current = Phase.Away;
                    RecoveringSeconds = 0f;
                    return AwaySeconds >= HandDelaySeconds ? Change.HandDue : Change.WentAway;
                }
                RecoveringSeconds += dt;
                if (RecoveringSeconds < RecoverSeconds) return Change.None;
                Current = Phase.Looking;
                return Change.Resumed;
        }
    }

    /// <summary>No trial, or a new one: back to normal, nothing pending.</summary>
    public void Reset()
    {
        Current = Phase.Looking;
        AwaySeconds = RecoveringSeconds = SuspendedSeconds = 0f;
    }
}
