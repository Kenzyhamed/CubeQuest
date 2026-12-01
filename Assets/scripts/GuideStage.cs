/// <summary>
/// Where the participant is in the current trial, and therefore what a prompt
/// should be pointing at.
///
/// Resolved once per frame by TrialManager and consumed by the condition
/// controllers. Public and top-level so both can share it without either
/// depending on the other.
/// </summary>
public enum GuideStage
{
    None,
    Cube,
    Color,
    Shape,
    Slot
}
