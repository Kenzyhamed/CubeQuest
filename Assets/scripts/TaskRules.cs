using System;

/// <summary>What matched and what did not, for one placement.</summary>
public struct MatchResult
{
    public bool Letter;
    public bool Color;
    public bool Shape;

    public bool All => Letter && Color && Shape;

    public override string ToString() =>
        All ? "correct" : $"letter={Letter} color={Color} shape={Shape}";
}

/// <summary>
/// The rules of the task, in one place, as pure functions.
///
/// Lifted out of GameManager.IsCorrect* and TrialManager's inline checks, which
/// had drifted apart. No Unity object references, no NetworkVariable reads - so
/// these can be unit tested, and there is one answer to "was that right".
///
/// There is no "absent" target. A cube starts grey and cube-shaped, so a level
/// asking for grey or for cube is asking for no change - those are the two
/// neutral states below.
///
/// NOTE on the old implementation: GameManager compared the placed letter to
/// targetLetterText.text, reading the answer out of a UI label. These compare
/// against the LevelSpec directly.
/// </summary>
public static class TaskRules
{
    /// <summary>The cube's untouched colour. A level asking for this asks for no colour step.</summary>
    public const string NeutralColor = "grey";

    /// <summary>The cube's untouched shape. A level asking for this asks for no shape step.</summary>
    public const string NeutralMesh = "cube";

    public static MatchResult Judge(string letter, string colorName, string meshName, LevelSpec spec)
    {
        return new MatchResult
        {
            Letter = LetterMatches(letter, spec),
            Color = ColorMatches(colorName, spec),
            Shape = ShapeMatches(meshName, spec)
        };
    }

    public static bool LetterMatches(string letter, LevelSpec spec)
    {
        if (string.IsNullOrEmpty(letter)) return false;
        return letter.Trim().Equals(spec.Letter?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True for the cube's untinted state, whatever it is called.
    ///
    /// LetterBox reports "none" when the material is not one of the three task
    /// colours, so the cube's own word for untinted and the protocol's word for
    /// it differ. Both mean the same thing and both land here.
    /// </summary>
    public static bool IsNeutralColor(string colorName)
    {
        if (string.IsNullOrWhiteSpace(colorName)) return true;

        string c = colorName.Trim().ToLower();
        return c == "grey" || c == "gray" || c == "none";
    }

    /// <summary>
    /// Does the cube's colour satisfy the level?
    ///
    /// A grey target means colour is not part of this level, so anything
    /// passes. That is the behaviour the old "none" had, preserved.
    ///
    /// If you would rather a grey target be enforced - so knocking a cube into
    /// red on a letter-only level counts as wrong - change the first line to
    /// return IsNeutralColor(colorName). Do it before you collect data, not
    /// between participants.
    /// </summary>
    public static bool ColorMatches(string colorName, LevelSpec spec)
    {
        if (IsNeutralColor(spec.Color)) return true;
        if (string.IsNullOrEmpty(colorName)) return false;

        return colorName.Trim().ToLower() == spec.Color;
    }

    /// <summary>
    /// Does the cube's current shape satisfy the level?
    ///
    /// A cube target IS enforced: the participant must not have knocked it into
    /// a sphere. Note this is not symmetrical with colour above - a grey target
    /// is ignored, a cube target is checked. That asymmetry is inherited from
    /// GameManager.IsCorrectShape and is kept deliberately rather than quietly
    /// evened out.
    /// </summary>
    public static bool ShapeMatches(string meshName, LevelSpec spec)
    {
        if (string.IsNullOrEmpty(meshName)) return false;
        return meshName.Trim().ToLower().Contains(spec.Mesh);
    }

    /// <summary>
    /// Is this disk the one this level asks for?
    ///
    /// Different question from ColorMatches. That one judges a placement and
    /// passes anything on a grey level; this one asks whether a specific disk
    /// is the target, and nothing is the target on a grey level.
    ///
    /// Used by the disks themselves to decide whether to react at all.
    /// </summary>
    public static bool IsTargetColor(string colorName, LevelSpec spec)
    {
        if (IsNeutralColor(spec.Color)) return false;
        if (string.IsNullOrEmpty(colorName)) return false;

        return colorName.Trim().ToLower() == spec.Color;
    }

    /// <summary>
    /// Is this shape pad the one this level asks for? Nothing is, on a cube level.
    /// </summary>
    public static bool IsTargetShape(string meshName, LevelSpec spec)
    {
        if (spec.Mesh == NeutralMesh) return false;
        if (string.IsNullOrEmpty(meshName)) return false;

        return meshName.Trim().ToLower() == spec.Mesh;
    }

    /// <summary>
    /// Should the participant be guided through a colour step on this level?
    /// No if the target is grey - there is nothing to change.
    /// </summary>
    public static bool NeedsColorStage(LevelSpec spec)
    {
        return !IsNeutralColor(spec.Color);
    }

    /// <summary>
    /// Should the participant be guided through a shape step?
    /// No if the target is a cube - there is no pad to point at.
    ///
    /// Deliberately NOT the same question as ShapeMatches, and the two were
    /// tangled before: TrialManager treated "cube" as exempt for guidance while
    /// GameManager required a cube mesh for judging. Both were right about
    /// their own question. Two named methods is what stops the next person
    /// collapsing them into one.
    /// </summary>
    public static bool NeedsShapeStage(LevelSpec spec)
    {
        return spec.Mesh != NeutralMesh;
    }
}