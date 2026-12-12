using UnityEngine;

public class ShapeEffector : MonoBehaviour
{
    /// <summary>The participant hit this disk or pad with a cube (any cube, right or wrong), in a trial.</summary>
    public static event System.Action Hit;

    public enum EffectType { Red, Blue, Green, TurnSphere, TurnCylinder }

    [SerializeField] private EffectType effectType; // set per-disk in the Inspector

    [Tooltip("Log why each hit was applied or ignored, tagged [CubeQuest/Disk].")]
    [SerializeField] private bool verboseLogging = true;

    public Mesh sphereMesh;
    public Mesh cylinderMesh;

    void OnTriggerEnter(Collider other)
    {
        Transform cube = CubeOf(other.transform);
        if (cube == null) return;
        bool rightDisk = IsTargetMatch();
        bool rightCube = IsTargetCube(cube);
        LogHit(cube, rightDisk, rightCube);
        if (!rightDisk) return; // non-matching disks do nothing at all
        if (!rightCube) return; // only the level's letter changes - a wrong cube stays as it is

        var visual = other.transform.Find("Visual");
        if (visual == null) return;

        var rend = visual.GetComponent<Renderer>();
        var meshFilter = visual.GetComponent<MeshFilter>();

        switch (effectType)
        {
            case EffectType.Red:
                ApplyColor(other, rend, Color.red, "red");
                break;

            case EffectType.Blue:
                ApplyColor(other, rend, Color.blue, "blue");
                break;

            case EffectType.Green:
                ApplyColor(other, rend, Color.green, "green");
                break;

            case EffectType.TurnSphere:
                meshFilter.mesh = sphereMesh;
                visual.localScale = new Vector3(1f, 1.3f, 1f);
                break;

            case EffectType.TurnCylinder:
                meshFilter.mesh = cylinderMesh;
                visual.localScale = new Vector3(1f, 1f, 1f);
                break;
        }
    }

    void ApplyColor(Collider other, Renderer rend, Color color, string colorName)
    {
        if (rend != null) rend.material.color = color;

        SnapToPoint snap = other.GetComponentInParent<SnapToPoint>();
        if (snap == null)
        {
            Debug.LogWarning($"[ShapeEffector] No SnapToPoint found on {other.name} or its parents — home slot unchanged.");
            return;
        }

        if (snap.IsOwner)
            snap.OnColorHit(colorName);
    }
    // Which disk/pad the level wants, from the LevelSpec in CQSessionState -
    // trials and tutorial practice alike (practice runs the tut1-tut3 sets).
    // Outside the Trial phase (lobby, the tutorial demo, free play) no disk applies.
    private bool IsTargetMatch()
    {
        CQSessionState state = CQSessionState.Instance;
        if (state == null || state.Phase != SessionPhase.Trial || !state.TryGetCurrentSpec(out LevelSpec spec))
        {
            Say("ignored: no trial running");
            return false;
        }

        bool match = effectType switch
        {
            EffectType.Red => TaskRules.IsTargetColor("red", spec),
            EffectType.Blue => TaskRules.IsTargetColor("blue", spec),
            EffectType.Green => TaskRules.IsTargetColor("green", spec),
            EffectType.TurnSphere => TaskRules.IsTargetShape("sphere", spec),
            EffectType.TurnCylinder => TaskRules.IsTargetShape("cylinder", spec),
            _ => false
        };

        Say($"{(match ? "applied" : "ignored")}: level wants colour '{spec.Color}', shape '{spec.Mesh}'");
        return match;
    }


    // Every hit during a trial goes in the session CSV, so wrong ones are a
    // filter: outcome is correct, wrong_kind (not the disk/pad the level
    // wants), wrong_cube, or both. From the participant's machine only, and
    // once per cube per contact - a cube rattling on the disk re-enters the
    // trigger, so the same cube within a second is not logged again.
    private Transform _lastLoggedCube;
    private float _lastLoggedAt = float.NegativeInfinity;

    private void LogHit(Transform cube, bool rightDisk, bool rightCube)
    {
        CQSessionState state = CQSessionState.Instance;
        if (state == null || state.Phase != SessionPhase.Trial || !state.TryGetCurrentSpec(out LevelSpec spec)) return;
        if (!ParticipantMachine.IsThisOne(ParticipantMachine.Mode.Auto)) return;
        if (cube == _lastLoggedCube && Time.time - _lastLoggedAt < 1f) return;
        _lastLoggedCube = cube;
        _lastLoggedAt = Time.time;
        Hit?.Invoke();

        LetterBox lb = cube.GetComponentInChildren<LetterBox>();
        bool shape = effectType == EffectType.TurnSphere || effectType == EffectType.TurnCylinder;
        string kind = effectType switch
        {
            EffectType.Red => "red", EffectType.Blue => "blue", EffectType.Green => "green",
            EffectType.TurnSphere => "sphere", _ => "cylinder"
        };
        string outcome = rightDisk && rightCube ? "correct"
                       : !rightDisk && !rightCube ? "wrong_cube_and_kind"
                       : !rightCube ? "wrong_cube" : "wrong_kind";

        SessionLogger.Instance?.LogEvent("disk_hit", kind,
            $"{outcome} | cube {(lb != null ? lb.letter : cube.name)} | wanted {spec.Letter} {(shape ? spec.Mesh : spec.Color)}",
            rightDisk && rightCube ? 1f : 0f);
    }

    // The cube a collider belongs to: the child of the "Cube"-tagged container
    // (Cubes) that holds it - CubeN, not Cubes. Reading the letter from the
    // container picked up whichever cube came first under it, so a wrong
    // cube could read as the right letter and be recoloured. Null if the
    // collider is not part of a cube.
    private static Transform CubeOf(Transform t)
    {
        for (; t != null && t.parent != null; t = t.parent)
            if (t.parent.CompareTag("Cube")) return t;
        return null;
    }

    // The cube that hit is the one this level asks for (its letter).
    private bool IsTargetCube(Transform cube)
    {
        CQSessionState state = CQSessionState.Instance;
        LetterBox lb = cube.GetComponentInChildren<LetterBox>();
        if (state == null || lb == null || !state.TryGetCurrentSpec(out LevelSpec spec)) return false;

        bool match = TaskRules.LetterMatches(lb.letter, spec);
        if (!match) Say($"ignored: cube '{lb.letter}' is not the level's letter '{spec.Letter}'");
        return match;
    }

    void Say(string message)
    {
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/Disk] {name} ({effectType}) {message}", this);
    }
}
