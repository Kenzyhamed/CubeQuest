// CubeQuest - intervention engine, sensing layer.
//
// Which hand the engine measures when no cube is held. Set per participant.
// Auto picks whichever hand is doing more. See HandSelector.
//
// Same rules as HoverKind: own file, plain int backing, no hand-assigned
// values, settle the names before anything serializes them.

public enum Handedness
{
    Left,
    Right,
    Auto
}
