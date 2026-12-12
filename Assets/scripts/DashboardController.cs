using UnityEngine;
using TMPro;
using Unity.Netcode;

/// <summary>
/// The researcher's in-world controls. Every button is a single call into
/// SessionState or PhaseDirector.
///
/// It used to write NetworkVariables directly, which only worked because
/// RoleManager hides this object on the client. Now it goes through
/// SessionState, which routes a client's write through an Rpc - so the
/// dashboard would keep working if it were ever shown to a second researcher.
/// </summary>
public class AdminDashboardController : NetworkBehaviour
{
    [Header("References")]
    [SerializeField] private CQSessionState state;
    [SerializeField] private PhaseDirector director;

    [Header("Protocols")]
    [SerializeField] private LevelSet setP1;
    [SerializeField] private LevelSet setP2;
    [SerializeField] private LevelSet setP3;

    // No condition toggles: A, B1 and B2 are switched by the intervention
    // ladder only. No level jump either: levels advance on a correct placement.

    // ── tutorials ─────────────────────────────────────────────────────────
    // The phase change locks the cubes on both machines; the tutorial unlocks
    // them itself when its timeline hands over. The timeline is started on
    // EVERY machine (CQSessionState.RequestTutorial) - calling tutN.Play()
    // here ran it only on this host-only dashboard, so the participant saw
    // no demo and heard no narration.

    public void StartT1()
    {
        if (!Ready()) return;
        director.BeginTutorial();
        state.RequestTutorial(1);   // runs on every machine, not just this host-only one
    }

    public void StartT2()
    {
        if (!Ready()) return;
        director.BeginTutorial();
        state.RequestTutorial(2);   // runs on every machine, not just this host-only one
    }

    public void StartT3()
    {
        if (!Ready()) return;
        director.BeginTutorial();
        state.RequestTutorial(3);   // runs on every machine, not just this host-only one
    }

    // ── protocols ─────────────────────────────────────────────────────────
    // One call each. BeginTrials sets the phase, loads the set, starts at
    // level 0.

    public void StartS1()
    {
        if (!Ready()) return;
        director.BeginTrials(setP1);
    }

    public void StartS2()
    {
        if (!Ready()) return;
        director.BeginTrials(setP2);
    }

    public void StartS3()
    {
        if (!Ready()) return;
        director.BeginTrials(setP3);
    }

    // ── logging controls ──────────────────────────────────────────────────
    // Wire these to two dashboard buttons so a real session starts and stops
    // deliberately, rather than on Play.

    public void StartLogging() => SessionLogger.Instance?.StartSession();

    public void StopLogging() => SessionLogger.Instance?.StopSession();

    // ── helpers ───────────────────────────────────────────────────────────

    private bool Ready()
    {
        if (state == null)
        {
            Debug.LogWarning("[Dashboard] SessionState not assigned.", this);
            return false;
        }

        if (director == null)
        {
            Debug.LogWarning("[Dashboard] PhaseDirector not assigned.", this);
            return false;
        }

        return true;
    }
}
