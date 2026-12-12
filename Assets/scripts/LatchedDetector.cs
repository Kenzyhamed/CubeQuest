/// <summary>
/// Debounces a boolean condition into a latched state.
///
///   Latches once the condition has held continuously for latchSeconds.
///   Releases once it has been continuously false for releaseSeconds.
///
/// Any interruption restarts the relevant clock, so a condition that flickers
/// never latches. Pure - no Unity state, time is passed in - so it is
/// unit-testable like TaskRules.
/// </summary>
public sealed class LatchedDetector
{
    public float LatchSeconds;
    public float ReleaseSeconds;

    public bool Latched { get; private set; }

    /// <summary>How long the condition has been continuously true. The stall clock.</summary>
    public float TrueSeconds { get; private set; }

    /// <summary>How long the condition has been continuously false.</summary>
    public float FalseSeconds { get; private set; }

    public LatchedDetector(float latchSeconds, float releaseSeconds = 0f)
    {
        LatchSeconds = latchSeconds;
        ReleaseSeconds = releaseSeconds;
    }

    /// <summary>Advance by dt with the condition's current value. Returns Latched.</summary>
    public bool Tick(bool condition, float dt)
    {
        if (condition)
        {
            TrueSeconds += dt;
            FalseSeconds = 0f;
            if (!Latched && TrueSeconds >= LatchSeconds) Latched = true;
        }
        else
        {
            FalseSeconds += dt;
            TrueSeconds = 0f;
            if (Latched && FalseSeconds >= ReleaseSeconds) Latched = false;
        }

        return Latched;
    }

    /// <summary>Unlatch and zero both clocks.</summary>
    public void Reset()
    {
        Latched = false;
        TrueSeconds = 0f;
        FalseSeconds = 0f;
    }
}
