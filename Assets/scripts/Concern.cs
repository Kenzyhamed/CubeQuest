// CubeQuest - intervention engine.
//
// Why a stalled participant is stalled. Produced by StallClassifier, only
// meaningful while ProgressGate is Stalled.
//
// AtRest is a finding (resting during an armed trial), distinct from
// EngineState.Idle (engine not armed). Keep them apart in the data.
//
// NoIntentionalInitiation is the FALLBACK: whatever the other checks do not
// catch - a still hand with nothing eligible near, or a moving hand that is
// not progressing and not dropping things. Nothing is routed to it
// deliberately; it is reached by elimination.
//
// Same rules as HoverKind: own file, plain int backing, no hand-assigned
// values, settle the names before a behavior graph references them.

public enum Concern
{
    None,
    AtRest,
    Hover,
    NoIntentionalInitiation,
    RandomGrab
}
