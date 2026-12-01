using TMPro;
using UnityEngine;

/// <summary>
/// Live readout of the sensing layer, for a TMP_Text panel you can see while
/// the headset is on. You cannot watch the Inspector from inside the headset,
/// and you need to see these numbers while actually doing the task - standing
/// at the shelf, reaching, stepping back - to know whether your thresholds are
/// anywhere near right.
///
/// Park it on the admin dashboard alongside the existing level and condition
/// controls, and turn it off for real sessions.
/// </summary>
public class SensingDebugReadout : MonoBehaviour
{
    [SerializeField] ParticipantStateTracker state;
    [SerializeField] HoverTracker hover;
    [SerializeField] TMP_Text output;

    [Tooltip("Refresh interval. Per-frame updates are unreadable and churn the " +
             "TMP mesh for no benefit.")]
    [SerializeField] float refreshSeconds = 0.1f;

    [Header("thresholds to compare against")]
    [SerializeField] float notLookingAngleDeg = 45f;
    [SerializeField] int grabsToFlagRandom = 3;

    [Tooltip("How long a hand must sit at the shelf with nothing held before it " +
             "counts as hovering. Brief reaches and touches stay ACTIVE.")]
    [SerializeField] float hoverAfterSeconds = 3f;

    float _timer;

    void Update()
    {
        if (state == null || output == null) return;

        _timer += Time.deltaTime;
        if (_timer < refreshSeconds) return;
        _timer = 0f;

        bool looking = state.HeadAngleFromShelvesDeg <= notLookingAngleDeg;
        bool nearShelves = state.HandDistanceToShelvesCm <= state.NearShelfCm;
        bool manyGrabs = state.GrabReleasesInWindow >= grabsToFlagRandom;
        bool hovering = state.IdleAtShelfSeconds >= hoverAfterSeconds;

        string wouldBe =
            manyGrabs ? "RANDOM GRAB"
            : !looking ? "NOT LOOKING"
            : hovering ? "HOVER"
            : state.IsHolding || nearShelves ? "ACTIVE"
            : "NO MOVEMENT";

        output.text =
            "head off-axis  " + state.HeadAngleFromShelvesDeg.ToString("0.0").PadLeft(6) + " deg" +
            (looking ? "" : "   <-- past threshold") + "\n" +
            "hand to shelf  " + state.HandDistanceToShelvesCm.ToString("0.0").PadLeft(6) + " cm" +
            (nearShelves ? "   (near)" : "   (far)") + "\n" +
            "hand speed     " + state.HandSpeedCmPerSec.ToString("0.0").PadLeft(6) + " cm/s\n" +
            "releases (window)" + state.GrabReleasesInWindow.ToString().PadLeft(4) + "\n" +
            "holding        " + (state.IsHolding ? "yes" : "no") + "\n" +
            "idle at shelf  " + state.IdleAtShelfSeconds.ToString("0.0").PadLeft(6) + " s" +
            (hovering ? "   <-- hover" : "") + "\n" +
            "nearest target " + (hover != null ? (hover.CurrentId ?? "none") : "n/a") + "\n" +
            "\nraw verdict    " + wouldBe;
    }
}
