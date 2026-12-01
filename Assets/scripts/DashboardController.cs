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

    [Header("Tutorials")]
    [SerializeField] private FirstTutorial tut1;
    [SerializeField] private SecondTutorial tut2;
    [SerializeField] private ThirdTutorial tut3;

    // ── conditions ────────────────────────────────────────────────────────
    // B1 and B2 are mutually exclusive; SessionState enforces that, so these
    // no longer have to clear the other one by hand.

    public void ToggleA()
    {
        if (!Ready()) return;
        state.ToggleA();
    }

    public void ToggleB1()
    {
        if (!Ready()) return;
        state.ToggleB1();
    }

    public void ToggleB2()
    {
        if (!Ready()) return;
        state.ToggleB2();
    }

    // ── tutorials ─────────────────────────────────────────────────────────
    // The phase change locks the cubes on both machines; the tutorial unlocks
    // them itself when its timeline hands over.

    public void StartT1()
    {
        if (!Ready()) return;
        director.BeginTutorial();
        tut1.Play();
    }

    public void StartT2()
    {
        if (!Ready()) return;
        director.BeginTutorial();
        tut2.Play();
    }

    public void StartT3()
    {
        if (!Ready()) return;
        director.BeginTutorial();
        tut3.Play();
    }

    // ── protocols ─────────────────────────────────────────────────────────
    // One call each. BeginTrials sets the phase, loads the set, starts at
    // level 0 and plays the set's start cue.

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

    // ── level jump ────────────────────────────────────────────────────────

    public void ChangeLevel(GameObject poked)
    {
        if (!Ready()) return;

        if (poked == null)
        {
            Debug.LogWarning("[Dashboard] ChangeLevel called with a null GameObject.", this);
            return;
        }

        if (!TryGetNumberFromChildText(poked, out int levelNumber))
        {
            Debug.LogWarning($"[Dashboard] No number readable from '{poked.name}'.", this);
            return;
        }

        director.GoToLevel(levelNumber - 1);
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

    private bool TryGetNumberFromChildText(GameObject obj, out int number)
    {
        number = -1;
        TMP_Text tmp = obj.GetComponent<TMP_Text>();
        return tmp != null && int.TryParse(tmp.text.Trim(), out number);
    }
}
