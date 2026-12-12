using UnityEngine;

/// <summary>
/// A tutorial practice set (tut1, tut2, tut3): a LevelSet plus level-1
/// coaching clips. The protocols (P1-P3) are plain LevelSets and have none.
///
/// Each clip plays once, on level 1 only; blank = nothing. Which ones a set
/// shows depends on what its levels ask for (TutorialLevelSetEditor):
///   tut1  intro, grab
///   tut2  intro, grab, colour
///   tut3  intro, grab, colour, shape
/// </summary>
[CreateAssetMenu(fileName = "TutorialLevelSet", menuName = "CubeQuest/Tutorial Level Set")]
public class TutorialLevelSet : LevelSet
{
    [Header("Level 1 only")]
    [Tooltip("Played at the start of level 1. The trial instruction never plays on " +
             "level 1 - it starts from level 2. Blank = level 1 plays nothing.")]
    public AudioClip firstLevelInstruction;

    [Tooltip("Played the first time the target cube is grabbed.")]
    public AudioClip firstLevelGrabClip;

    [Tooltip("Played as soon as the cube has been given the right colour.")]
    public AudioClip firstLevelColorClip;

    [Tooltip("Played as soon as the cube has been given the right shape.")]
    public AudioClip firstLevelShapeClip;

    public override AudioClip FirstLevelGrabClip  => firstLevelGrabClip;
    public override AudioClip FirstLevelColorClip => AnyColorStage ? firstLevelColorClip : null;
    public override AudioClip FirstLevelShapeClip => AnyShapeStage ? firstLevelShapeClip : null;

    // Level 1 plays its own First Level Instruction (blank = nothing) - never
    // the trial instruction. Levels 2 onward play the trial instruction.
    public override AudioClip InstructionFor(int levelIndex) =>
        levelIndex == 0 ? firstLevelInstruction : trialInstruction;
}
