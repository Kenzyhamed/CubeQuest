using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Marker component for anything the participant can hover: the 8 letter cubes,
/// the 3 disks, the 2 shapes, the slot. Put one on each, set Kind and TargetId,
/// and HoverTracker will find it automatically - no scene-wide lists to maintain.
///
/// Requires a Collider. Use a Box or Sphere collider, or a convex MeshCollider:
/// Collider.ClosestPoint does not work on a non-convex MeshCollider.
/// </summary>
[RequireComponent(typeof(Collider))]
public class HoverTarget : MonoBehaviour
{
    [SerializeField] HoverKind kind = HoverKind.Cube;

    [Tooltip("Leave blank on the letter cubes - the tag is already the letter " +
             "and is used as the id. Set it explicitly for the disks, shapes " +
             "and slot, which have no meaningful tag.")]
    [SerializeField] string targetId;

    // The rung-0 prompt clips are not here - see TargetPrompts and
    // GeneralizationPrompts (spec 3b).

    public HoverKind Kind => kind;

    /// <summary>The enabled HoverTarget with this TargetId, or null.</summary>
    public static HoverTarget Find(string targetId)
    {
        foreach (HoverTarget t in All)
            if (t != null && t.TargetId == targetId) return t;
        return null;
    }

    /// <summary>The HoverTarget on a goal transform: itself, a parent, or a child.</summary>
    public static HoverTarget On(Transform goal)
    {
        if (goal == null) return null;
        HoverTarget t = goal.GetComponent<HoverTarget>();
        if (t == null) t = goal.GetComponentInParent<HoverTarget>();
        if (t == null) t = goal.GetComponentInChildren<HoverTarget>();
        return t;
    }

    /// <summary>
    /// The one name this object goes by in the logs. Explicit field first, then
    /// the tag, then the GameObject name.
    ///
    /// The tag is already the cube's letter - CubeLetterFilter filters on it -
    /// so using it means grab, release and hover events all name a cube the
    /// same way without anyone typing the same string into two components.
    /// </summary>
    public string TargetId
    {
        get
        {
            if (!string.IsNullOrEmpty(targetId)) return targetId;
            if (!CompareTag("Untagged")) return tag;
            return name;
        }
    }

    /// <summary>
    /// Every enabled HoverTarget in the loaded scenes. Registration is driven by
    /// OnEnable/OnDisable, so networked scene loads and object pooling are handled.
    /// </summary>
    public static readonly List<HoverTarget> All = new List<HoverTarget>();

    Collider _collider;

    void Awake()
    {
        _collider = GetComponent<Collider>();
    }

    void OnEnable()
    {
        if (!All.Contains(this)) All.Add(this);
    }

    void OnDisable()
    {
        All.Remove(this);
    }

    /// <summary>
    /// Distance in centimetres from a world point to this target's nearest surface.
    /// Surface distance rather than centre distance, so a large slot and a small
    /// cube are both reachable at the same threshold.
    /// </summary>
    public float DistanceCm(Vector3 point)
    {
        if (_collider == null) return float.MaxValue;
        return Vector3.Distance(_collider.ClosestPoint(point), point) * 100f;
    }
}