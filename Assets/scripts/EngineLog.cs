/// <summary>
/// CSV events for the intervention engine: engine state changes, concern
/// changes, ladder rungs.
///
/// The engine runs on the participant's machine (ParticipantMachine), but the
/// session CSV is usually written by the researcher's host. So each event goes
/// to this machine's SessionLogger (if it is logging) AND, from a client, is
/// forwarded to the server's. Each machine's file gets the event once.
///
/// A forwarded event is stamped with the server's session clock when it
/// arrives - one network hop after it happened.
/// </summary>
public static class EngineLog
{
    public static void Event(string eventName, string target = "", string detail = "", float value = 0f)
    {
        SessionLogger.Instance?.LogEvent(eventName, target, detail, value);

        CQSessionState state = CQSessionState.Instance;
        if (state != null && state.IsSpawned && !state.IsServer)
            state.ForwardEventToServer(eventName, target, detail, value);
    }
}
