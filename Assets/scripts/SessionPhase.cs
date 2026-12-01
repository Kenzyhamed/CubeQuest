/// <summary>
/// What the session is doing right now. One value, one writer (SessionState).
///
/// Replaces three flags that used to describe this between them:
/// TutorialModeController._tutorialActive, FreePlayController.IsFreePlay, and
/// the implicit "a level is loaded" meaning of GameManager.currentLevel. They
/// could disagree, and keeping them in step is why those components all called
/// into each other.
///
/// Settle these names now. Everything branches on them.
/// </summary>
public enum SessionPhase
{
    /// <summary>Before the host presses Enter. Nothing is grabbable.</summary>
    Lobby,

    /// <summary>A scripted tutorial is playing. Cubes locked until it hands over.</summary>
    Tutorial,

    /// <summary>No target, no conditions, no scoring. Every cube available.</summary>
    FreePlay,

    /// <summary>A real trial is running against the active LevelSet.</summary>
    Trial
}
