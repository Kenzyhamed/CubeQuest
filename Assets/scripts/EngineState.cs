// CubeQuest - intervention engine.
//
// Idle is "the engine is not armed" - no trial, or inside the arming delay.
// It is NOT the participant resting during an armed trial; that is a finding
// (Concern.AtRest) and must stay distinguishable in the data.
//
// Same rules as HoverKind: own file, plain int backing, no hand-assigned values.

public enum EngineState
{
    Idle,
    Progressing,
    Stalled,

    // Head off the shelves: the whole engine is suspended (spec section 3,
    // "Not looking pre-empts the ladder"). Covers both looking away and the
    // 4s of sustained looking needed before the engine resumes. The stall
    // clock does not run; the ladder holds.
    NotLooking,

    // RandomGrab's break (spec 3b): every cube hidden, the break clip, then the
    // target cube alone returns. Suspended like NotLooking; ends by re-arming
    // with the stall clock zeroed.
    Break
}
