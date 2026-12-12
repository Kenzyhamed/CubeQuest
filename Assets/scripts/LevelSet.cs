using System;
using UnityEngine;

/// <summary>
/// One level's target: which letter, which colour, which shape.
///
/// There is no "absent" value. Every level states what the target looks like,
/// and two of those states happen to mean "nothing to change":
///
///   colour grey - the cube already starts grey, so no colour step
///   mesh cube   - the cube already starts a cube, so no shape step
///
/// TaskRules holds the two constants and decides what follows from them.
/// </summary>
[Serializable]
public struct LevelSpec
{
    [Tooltip("The target letter, uppercase: M, E, P, K, N, L, F, R.")]
    public string letter;

    [Tooltip("grey, red, green, or blue. Blank counts as grey.")]
    public string color;

    [Tooltip("cube, sphere, or cylinder. Blank counts as cube.")]
    public string mesh;

    public string Letter => letter;

    /// <summary>Always one of: grey, red, green, blue.</summary>
    public string Color
    {
        get
        {
            if (string.IsNullOrWhiteSpace(color)) return TaskRules.NeutralColor;

            string c = color.Trim().ToLower();

            // "gray" and the old "none" both land on grey, so existing assets
            // and American spelling keep working.
            if (c == "gray" || c == "none") return TaskRules.NeutralColor;
            return c;
        }
    }

    /// <summary>Always one of: cube, sphere, cylinder.</summary>
    public string Mesh
    {
        get
        {
            if (string.IsNullOrWhiteSpace(mesh)) return TaskRules.NeutralMesh;

            string m = mesh.Trim().ToLower();
            if (m == "none") return TaskRules.NeutralMesh;
            return m;
        }
    }
}

/// <summary>
/// A protocol: the ordered list of levels a block runs through.
///
/// Replaces the hardcoded string arrays in TargetManager. Create one asset per
/// protocol - P1, P2, P3, Tut1, Tut2, Tut3 - via Assets > Create > CubeQuest >
/// Level Set.
///
/// Worth the extra file: "spehere" sat undetected in a string literal for who
/// knows how long. In an Inspector field it is visible, and a protocol can be
/// adjusted without a rebuild.
/// </summary>
[CreateAssetMenu(fileName = "LevelSet", menuName = "CubeQuest/Level Set")]
public class LevelSet : ScriptableObject
{
    [Tooltip("Shown in logs and in the dashboard. P1, Tutorial 2, and so on.")]
    public string setName = "Unnamed";

    [Tooltip("Played in order. Index 0 is the first level.")]
    public LevelSpec[] levels = Array.Empty<LevelSpec>();

    [Tooltip("Played at the start of every trial in this protocol, once the target " +
             "is on screen.")]
    public AudioClip trialInstruction;

    /// <summary>Whether any level asks for a colour change.</summary>
    public bool AnyColorStage => Any(TaskRules.NeedsColorStage);

    /// <summary>Whether any level asks for a shape change.</summary>
    public bool AnyShapeStage => Any(TaskRules.NeedsShapeStage);

    bool Any(Func<LevelSpec, bool> test)
    {
        if (levels == null) return false;
        foreach (LevelSpec spec in levels) if (test(spec)) return true;
        return false;
    }

    // Level-1 coaching clips. A protocol (P1-P3) has none; the tutorial
    // practice sets (TutorialLevelSet: tut1-tut3) override these.
    public virtual AudioClip FirstLevelGrabClip  => null;
    public virtual AudioClip FirstLevelColorClip => null;
    public virtual AudioClip FirstLevelShapeClip => null;

    /// <summary>The clip for the start of the given level.</summary>
    public virtual AudioClip InstructionFor(int levelIndex) => trialInstruction;

    public int Count => levels != null ? levels.Length : 0;

    public bool IsValidIndex(int index) => index >= 0 && index < Count;

    public LevelSpec this[int index] => levels[index];

    /// <summary>Safe accessor. Returns false past the end, which is how a block finishes.</summary>
    public bool TryGet(int index, out LevelSpec spec)
    {
        if (!IsValidIndex(index))
        {
            spec = default;
            return false;
        }

        spec = levels[index];
        return true;
    }

#if UNITY_EDITOR
    // Catches the class of typo that cost a tutorial its shape targets.
    // Checks the NORMALISED value, so "grey" and blank pass and "grgey" warns.
    private void OnValidate()
    {
        if (levels == null) return;

        for (int i = 0; i < levels.Length; i++)
        {
            string c = levels[i].Color;
            string m = levels[i].Mesh;

            if (c != "grey" && c != "red" && c != "green" && c != "blue")
                Debug.LogWarning($"[LevelSet] {name} level {i}: colour '{levels[i].color}' is not recognised.", this);

            if (m != "cube" && m != "sphere" && m != "cylinder")
                Debug.LogWarning($"[LevelSet] {name} level {i}: mesh '{levels[i].mesh}' is not recognised.", this);

            if (string.IsNullOrWhiteSpace(levels[i].letter))
                Debug.LogWarning($"[LevelSet] {name} level {i}: no target letter.", this);
        }
    }
#endif
}