// CubeQuest - intervention engine, sensing layer.
//
// Keep this enum in its own file and settle the member names now. Once the
// Unity Behavior package is installed (build step 5) you will add
// [Unity.Behavior.BlackboardEnum] directly above it so it can be used as a
// blackboard variable. Renaming the enum after graphs reference it drops the
// variable from those graphs, so decide the names before you wire anything up.
//
// Do not give this a narrow backing type (": byte", ": long") - blackboard
// variables of those throw at edit time. Plain int backing, no [Flags], no
// hand-assigned values.

public enum HoverKind
{
    None,
    Cube,
    Disk,
    Shape,
    Slot
}
