using UnityEngine;

/// <summary>
/// The specific rung-0 prompts for one goal object (spec 3b): exactly 2 clips
/// that name the thing - "find the M", "put it on the red one". One on each of
/// the 8 cubes, 3 disks, 2 shape pads and the slot.
///
/// Deliberately not on HoverTarget: the bank is chosen by
/// TrialRunner.CurrentGoal, not by hovering. The per-kind generalization clips
/// are on GeneralizationPrompts. CubeQuest > Add Prompt Components adds one of
/// these wherever a HoverTarget is.
/// </summary>
public class TargetPrompts : MonoBehaviour
{
    [Tooltip("Exactly 2 clips naming this object. Played at rung 0 and kept in " +
             "the pool as the ladder climbs.")]
    public AudioClip[] specific = new AudioClip[PromptPool.SpecificCount];

    void OnValidate() => GeneralizationPrompts.WarnIfWrongSize(specific, PromptPool.SpecificCount, $"TargetPrompts '{name}' specific", this);

    /// <summary>The TargetPrompts for a goal transform: itself, a parent, or a child.</summary>
    public static TargetPrompts On(Transform goal)
    {
        if (goal == null) return null;
        TargetPrompts p = goal.GetComponent<TargetPrompts>();
        if (p == null) p = goal.GetComponentInParent<TargetPrompts>();
        if (p == null) p = goal.GetComponentInChildren<TargetPrompts>();
        return p;
    }
}
