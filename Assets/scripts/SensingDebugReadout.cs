using TMPro;
using UnityEngine;

/// <summary>
/// Live readout of the sensing layer, for a TMP_Text panel you can see while
/// the headset is on. You cannot watch the Inspector from inside the headset,
/// and you need to see these numbers while actually doing the task - standing
/// at the shelf, reaching, stepping back - to know whether your thresholds are
/// anywhere near right.
///
/// Shows the classifier's inputs, the engine state, the concern and the
/// ladder. Computes no verdict of its own: the concern and the thresholds come
/// from InterventionLadder, which hosts the classifier. While the gate is not
/// Stalled the concern is shown as "would be", since the classifier only means
/// anything behind a stall.
///
/// Park it on the admin dashboard alongside the existing level and condition
/// controls, and turn it off for real sessions.
/// </summary>
public class SensingDebugReadout : MonoBehaviour
{
    [SerializeField] ParticipantStateTracker state;
    [SerializeField] HoverTracker hover;
    [SerializeField] TMP_Text output;

    [Tooltip("Left blank, found in the scene on first use.")]
    [SerializeField] ProgressGate gate;

    [Tooltip("Left blank, found in the scene on first use.")]
    [SerializeField] ReachAnalyzer reach;

    [Tooltip("Left blank, found in the scene on first use. Hosts the classifier.")]
    [SerializeField] InterventionLadder ladder;

    [Tooltip("Refresh interval. Per-frame updates are unreadable and churn the " +
             "TMP mesh for no benefit.")]
    [SerializeField] float refreshSeconds = 0.1f;

    float _timer;

    void Update()
    {
        if (state == null || output == null) return;

        _timer += Time.deltaTime;
        if (_timer < refreshSeconds) return;
        _timer = 0f;

        if (gate == null) gate = FindFirstObjectByType<ProgressGate>();
        if (reach == null) reach = FindFirstObjectByType<ReachAnalyzer>();
        if (ladder == null) ladder = FindFirstObjectByType<InterventionLadder>();

        StallClassifier.Thresholds t = ladder != null ? ladder.Thresholds : StallClassifier.Thresholds.Default;

        // The same inputs the ladder classifies with, read for display.
        float head = state.HeadAngleFromShelvesDeg;
        float speed = reach != null ? reach.SpeedCmPerSec : state.HandSpeedCmPerSec;
        float dwell = reach != null ? reach.DwellRadiusCm : float.NaN;
        float target = hover != null ? hover.HoverCandidateCm : float.PositiveInfinity;
        float targetRadius = hover != null ? hover.HoverCandidateRadiusCm : float.NaN;
        float shelves = state.HandDistanceToShelvesCm;
        int releases = state.GrabReleasesInWindow;

        string targetName = hover != null && hover.HoverCandidate != null
            ? hover.HoverCandidate.TargetId + " (" + hover.HoverCandidate.Kind + ")"
            : "none eligible";

        output.text =
            "head off-axis  " + head.ToString("0.0").PadLeft(6) + " deg" +
            (gate != null && head > gate.NotLookingAngleDeg ? "   <-- not looking" : "") + "\n" +
            "hand speed     " + speed.ToString("0.0").PadLeft(6) + " cm/s   (logged only)\n" +
            "dwell radius   " + dwell.ToString("0.00").PadLeft(6) + " cm" +
            (dwell <= t.stillDwellRadiusCm ? "   (still)" : "   (moving)") + "\n" +
            "hover target   " + targetName +
            (float.IsInfinity(target) ? "" :
                "  " + target.ToString("0.0") + " / " + targetRadius.ToString("0.0") + " cm" +
                (target <= targetRadius ? "   (inside)" : "   (outside)")) + "\n" +
            "hand to shelf  " + shelves.ToString("0.0").PadLeft(6) + " cm\n" +
            "rest pose      not measured\n" +
            "releases (window)" + releases.ToString().PadLeft(4) + "   (all, not aimless)\n" +
            "holding        " + (state.IsHolding ? "yes" : "no") + "\n" +
            "\nengine         " + EngineLine() + "\n" +
            "concern        " + ConcernLine() + "\n" +
            "ladder         " + LadderLine();
    }

    // The gate's state, plus the one number that explains it: the stall clock
    // while Progressing, time spent stalled while Stalled.
    string EngineLine()
    {
        if (gate == null) return "n/a (no ProgressGate)";

        switch (gate.State)
        {
            case EngineState.Idle:
                return "IDLE";
            case EngineState.Stalled:
                return "STALLED   " + gate.SecondsInState.ToString("0.0") + " s";
            case EngineState.NotLooking:
                return gate.NotLookingPhase == LookAwayModel.Phase.Away
                    ? "NOT LOOKING   " + gate.SecondsInState.ToString("0.0") + " s" + (gate.NotLookingHandShown ? "   (hand shown)" : "")
                    : "NOT LOOKING   looking back " + gate.NotLookingRecoveringSeconds.ToString("0.0") +
                      " / " + gate.NotLookingRecoverSeconds.ToString("0") + " s before resuming";
            case EngineState.Break:
                return "BREAK (random grab)   target cube back in " +
                       (ladder != null ? ladder.BreakSecondsLeft.ToString("0.0") : "?") + " s";
            default:
                return "PROGRESSING   stall clock " + gate.StallClockSeconds.ToString("0.0") + " s";
        }
    }

    // Frozen while the ladder runs; outside a stall, shown as "would be" so it
    // is never mistaken for a finding. A concern waiting out its hold is shown
    // counting down.
    string ConcernLine()
    {
        if (ladder == null) return "n/a (no InterventionLadder)";

        string name = ladder.Concern.ToString().ToUpperInvariant();
        string line = ladder.Running ? name + "   (frozen)"
                    : gate != null && gate.State == EngineState.Stalled ? name
                    : "-   (would be " + name + ")";

        if (!ladder.Running && ladder.PendingConcern != ladder.LatchedConcern)
            line += "\n               -> " + ladder.PendingConcern.ToString().ToUpperInvariant() +
                    " in " + ladder.PendingRemainingSeconds.ToString("0.0") + " s";
        return line;
    }

    string LadderLine()
    {
        if (ladder == null) return "n/a";
        if (!ladder.ActingHere) return "not acting on this machine";
        if (!ladder.Running) return "off";

        string line = "rung " + ladder.Rung + "  " + InterventionLadder.RungLabel(ladder.Rung);
        if (ladder.HeldNotLooking)
            line += "   (held - not looking)";
        else if (ladder.Paused)
            line += "   (paused - progressing, stays on until the action)";
        else if (ladder.Rung < LadderModel.MaxRung)
            line += "   next in " + Mathf.Max(0f, ladder.RungSeconds * ladder.Rung - ladder.LadderSeconds).ToString("0.0") + " s";
        return line;
    }
}
