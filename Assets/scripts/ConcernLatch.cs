/// <summary>
/// Holds the classifier's answer steady. StallClassifier is a pure function
/// evaluated every frame, so its output can change every frame; nothing
/// downstream should see that. A different concern takes over only once the
/// classifier has returned it continuously for holdSeconds - the same idea as
/// HoverTracker's dwell.
///
/// This matters more than it looks: a ladder driven by an unlatched concern
/// would restart its escalation every time the answer flickered, and the
/// participant would get the first rung over and over (spec section 3).
///
/// Any interruption restarts the clock, including a flicker back to the
/// current concern: A, B, A, B never lets B take over. A third value
/// replacing the pending one also restarts it.
///
/// Pure - no Unity state, time is passed in - so it is unit-testable like
/// LatchedDetector.
/// </summary>
public sealed class ConcernLatch
{
    public float HoldSeconds;

    /// <summary>The latched concern. What downstream reads.</summary>
    public Concern Current { get; private set; }

    /// <summary>The concern waiting to take over; equal to Current when nothing is pending.</summary>
    public Concern Pending { get; private set; }

    /// <summary>How long Pending has been returned continuously.</summary>
    public float PendingSeconds { get; private set; }

    public ConcernLatch(float holdSeconds = 0.5f, Concern initial = Concern.None)
    {
        HoldSeconds = holdSeconds;
        Reset(initial);
    }

    /// <summary>
    /// Feed this frame's raw classification. Returns true on the frame the
    /// latched concern changes.
    /// </summary>
    public bool Tick(Concern raw, float dt)
    {
        if (raw == Current)
        {
            // Back to the held answer: whatever was pending was a flicker.
            Pending = Current;
            PendingSeconds = 0f;
            return false;
        }

        if (raw != Pending)
        {
            Pending = raw;
            PendingSeconds = 0f;
        }

        PendingSeconds += dt;
        if (PendingSeconds < HoldSeconds) return false;

        Current = Pending;
        PendingSeconds = 0f;
        return true;
    }

    /// <summary>Set the latched concern directly and clear anything pending.</summary>
    public void Reset(Concern initial = Concern.None)
    {
        Current = initial;
        Pending = initial;
        PendingSeconds = 0f;
    }
}
