using System.Collections.Generic;

/// <summary>
/// "One sound at a time" (spec 3b), as pure bookkeeping - the clock is passed
/// in, so it is unit-testable (Editor/SpeechGateTests). CueAudio owns one of
/// these per machine and does the actual playing.
///
///   TryStart    a spoken clip may start only when nothing is playing and the
///               gap after the last one has passed. Otherwise it is DROPPED,
///               not queued - a late prompt is worse than none.
///   Interrupt   task feedback and the break: stops whatever is playing and
///               takes over.
///   Cut         progress (a requirement satisfied) stops speech - but never
///               feedback, which is the response to that progress.
///   Cooldown    per response (NotLooking, a prompt cycle, the break): the
///               same response cannot speak again within CooldownSeconds, so
///               a flickering concern cannot re-trigger it.
/// </summary>
public class SpeechGate
{
    public float GapSeconds = 0.5f;
    public float CooldownSeconds = 10f;

    float _until = float.NegativeInfinity;
    bool _feedback;
    readonly Dictionary<string, float> _lastResponse = new Dictionary<string, float>();

    /// <summary>A clip is playing right now.</summary>
    public bool Speaking(float now) => now < _until;

    /// <summary>Playing, or inside the gap after the last clip.</summary>
    public bool Busy(float now) => now < _until + GapSeconds;

    /// <summary>When the current clip (or sequence) ends.</summary>
    public float EndsAt => _until;

    /// <summary>Claim the channel for `length` seconds. False - drop it - when busy.</summary>
    public bool TryStart(float now, float length)
    {
        if (Busy(now)) return false;
        _until = now + length;
        _feedback = false;
        return true;
    }

    /// <summary>Take the channel whatever is playing.</summary>
    public void Interrupt(float now, float length, bool feedback)
    {
        _until = now + length;
        _feedback = feedback;
    }

    /// <summary>
    /// Progress stops speech. True if something was cut; feedback never is.
    /// </summary>
    public bool Cut(float now)
    {
        if (!Speaking(now) || _feedback) return false;
        _until = now;
        return true;
    }

    /// <summary>
    /// A state switch silences the previous state's audio and frees the
    /// channel at once - no gap - so the new state can speak straight away.
    /// Feedback survives unless includeFeedback. True if something was cut.
    /// </summary>
    public bool Silence(float now, bool includeFeedback)
    {
        if (!Speaking(now) || (_feedback && !includeFeedback)) return false;
        _until = now - GapSeconds;
        _feedback = false;
        return true;
    }

    public bool CoolingDown(string response, float now) =>
        _lastResponse.TryGetValue(response, out float t) && now - t < CooldownSeconds;

    public void MarkResponse(string response, float now) => _lastResponse[response] = now;
}
