using UnityEngine;

/// <summary>
/// One switch for every informational [CubeQuest/...] Console log.
///
/// Every such log goes through CubeQuestDebug.Log, which checks Verbose
/// first. Turn it off here (or set CubeQuestDebug.Verbose = false at runtime,
/// e.g. from the dashboard) to silence them all at once.
///
/// Component flags (verboseLogging, verbosePlacement, ...) still exist as
/// finer filters: a log prints only when both are on.
///
/// Warnings and errors are NOT gated - they report something wrong, and must
/// never be switched off with the chatter. Nothing here touches the session
/// CSV; that is SessionLogger / EngineLog and is always written.
/// </summary>
public static class CubeQuestDebug
{
    public static bool Verbose = true;

    public static void Log(string message, Object context = null)
    {
        if (Verbose) Debug.Log(message, context);
    }
}
