using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// What is on show in each level of a tutorial's practice set (tut1-tut3,
/// 5 levels each). Distractors are brought in gradually:
///
///   level   cubes                                  colour disks          shape pads
///   1       the target cube only                   the target disk only  the target pad only
///   2       target + one cube from the other       the target disk only  the target pad only
///           shelf (the one nearest above/below it)
///   3       every cube on the target's shelf       target + one other    the target pad only
///   4, 5    every cube                             every disk            every pad
///
/// The "other" disk at level 3 is the next one after the target in red,
/// green, blue order. Both choices are deterministic, so the participant's
/// and the researcher's headsets show the same objects (each runs this from
/// its own TrialRunner).
///
/// Only hides. The stations as a whole are still StationVisibility's (tut1
/// no disks, tut2 colour, tut3 both); this hides parts of what it shows, and
/// re-hides them if it re-shows. Everything hidden here is switched back on
/// by Restore - the next level, a protocol that is not a tutorial's, or any
/// dashboard switch (PhaseDirector.AbandonEverything).
/// </summary>
public static class PracticeLayout
{
    public const int LevelCount = 5;

    static readonly string[] ShelfNames = { "shelf1", "shelf2", "shelf3" };
    static readonly string[] Colors = { "red", "green", "blue" };
    static readonly string[] Shapes = { "sphere", "cylinder" };

    static readonly List<GameObject> _hidden = new List<GameObject>();

    /// <summary>Is this level a tutorial practice level?</summary>
    public static bool Applies(LevelSet set) => set is TutorialLevelSet;

    /// <summary>
    /// Show this practice level's objects. Call after CubeLetterFilter.StartLevel
    /// (which has just switched every cube on).
    /// </summary>
    public static void Apply(CubeLetterFilter cubes, ConditionBController stations, LevelSpec spec, int levelIndex)
    {
        Restore();
        int level = levelIndex + 1;   // 1-based, as the design is written
        var shown = new List<string>();

        // ── cubes ──
        if (cubes != null && level <= 3)
        {
            var all = new List<SnapToPoint>(cubes.GetComponentsInChildren<SnapToPoint>(true));
            SnapToPoint target = all.Find(c => IsLetter(c, spec.Letter));
            if (target == null)
                Debug.LogWarning($"[CubeQuest/Practice] no cube for letter '{spec.Letter}' - cubes left as they are.");
            else
            {
                Transform targetShelf = ShelfOf(target);
                SnapToPoint extra = level == 2 ? NearestOnOtherShelf(target, targetShelf, all) : null;

                foreach (SnapToPoint c in all)
                {
                    bool show = c == target
                             || (level == 2 && c == extra)
                             || (level == 3 && ShelfOf(c) == targetShelf);
                    if (show) shown.Add(LetterOf(c));
                    else Hide(CubeRoot(c, cubes));
                }
            }
        }

        // ── colour disks ──
        if (stations != null && level <= 3)
        {
            string want = spec.Color;
            string other = level == 3 ? NextAfter(Colors, want) : null;
            foreach (string c in Colors)
            {
                Transform disk = stations.DiskFor(c);
                if (disk == null) continue;
                if (c == want || c == other) shown.Add(c);
                else Hide(disk.gameObject);
            }
        }

        // ── shape pads ──
        if (stations != null && level <= 3)
        {
            foreach (string s in Shapes)
            {
                Transform pad = stations.PadFor(s);
                if (pad == null) continue;
                if (s == spec.Mesh) shown.Add(s);
                else Hide(pad.gameObject);
            }
        }

        string detail = level <= 3 ? string.Join(" ", shown) : "everything";
        CubeQuestDebug.Log($"[CubeQuest/Practice] level {level}: showing {detail}");
        SessionLogger.Instance?.LogEvent("practice_layout", spec.Letter, detail, level);
    }

    /// <summary>StationVisibility re-showed its stations: hide this level's parts again.</summary>
    public static void Reapply()
    {
        foreach (GameObject go in _hidden)
            if (go != null && go.activeSelf) go.SetActive(false);
    }

    /// <summary>Switch back on everything this hid.</summary>
    public static void Restore()
    {
        foreach (GameObject go in _hidden)
            if (go != null) go.SetActive(true);
        _hidden.Clear();
    }

    /// <summary>Someone else now decides this object's visibility: never restore it.</summary>
    public static void Forget(GameObject go) => _hidden.Remove(go);

    static void Hide(GameObject go)
    {
        if (go == null || !go.activeSelf) return;   // already off for another reason: not ours to restore
        go.SetActive(false);
        _hidden.Add(go);
    }

    // The direct child of the cubes root - what CubeLetterFilter switches.
    static GameObject CubeRoot(SnapToPoint c, CubeLetterFilter cubes)
    {
        Transform t = c.transform;
        while (t.parent != null && t.parent != cubes.transform) t = t.parent;
        return t.gameObject;
    }

    static bool IsLetter(SnapToPoint c, string letter) =>
        !string.IsNullOrEmpty(letter) &&
        string.Equals(LetterOf(c).Trim(), letter.Trim(), System.StringComparison.OrdinalIgnoreCase);

    static string LetterOf(SnapToPoint c)
    {
        LetterBox lb = c.GetComponentInChildren<LetterBox>(true);
        return lb != null && !string.IsNullOrEmpty(lb.letter) ? lb.letter : c.name;
    }

    // The shelf the cube lives on: the shelf its own slot is under, or failing
    // that the shelf nearest its slot's height.
    static Transform ShelfOf(SnapToPoint c)
    {
        Transform slot = c.DefaultSlot != null ? c.DefaultSlot : c.transform;
        for (Transform t = slot; t != null; t = t.parent)
            if (System.Array.IndexOf(ShelfNames, t.name) >= 0) return t;

        Transform best = null;
        float bestDy = float.PositiveInfinity;
        foreach (string n in ShelfNames)
        {
            GameObject s = GameObject.Find(n);
            if (s == null) continue;
            float dy = Mathf.Abs(s.transform.position.y - slot.position.y);
            if (dy < bestDy) { bestDy = dy; best = s.transform; }
        }
        return best;
    }

    // The cube on another shelf most nearly above or below the target.
    static SnapToPoint NearestOnOtherShelf(SnapToPoint target, Transform targetShelf, List<SnapToPoint> all)
    {
        Vector3 at = Home(target);
        SnapToPoint best = null;
        float bestD = float.PositiveInfinity;
        foreach (SnapToPoint c in all)
        {
            if (c == target || ShelfOf(c) == targetShelf) continue;
            Vector3 p = Home(c);
            float d = new Vector2(p.x - at.x, p.z - at.z).sqrMagnitude;
            if (d < bestD) { bestD = d; best = c; }
        }
        return best;
    }

    static Vector3 Home(SnapToPoint c) => c.DefaultSlot != null ? c.DefaultSlot.position : c.transform.position;

    static string NextAfter(string[] order, string item)
    {
        int i = System.Array.IndexOf(order, item);
        return i < 0 ? null : order[(i + 1) % order.Length];
    }
}
