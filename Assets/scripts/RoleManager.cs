using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Researcher-only UI: shown on the host - the first headset to join, the
/// researcher's - and switched off on every client (the participant's).
///
///   adminDashboard   the dashboard buttons
///   debugLog         the head-locked log panel (SensingDebugReadout's canvas)
///
/// Offline (not networked yet) nothing is hidden.
/// </summary>
public class RoleManager : NetworkBehaviour
{
    [SerializeField] private GameObject adminDashboard;

    [Tooltip("The in-headset log panel. Blank = the Canvas holding the SensingDebugReadout.")]
    [SerializeField] private GameObject debugLog;

    public override void OnNetworkSpawn() => Apply();

    private void Start() => Apply();   // offline, before (or without) a network spawn

    /// <summary>Re-decide on every RoleManager - SoloSessionRunner calls this when single player starts or ends.</summary>
    public static void RefreshAll()
    {
        foreach (RoleManager rm in FindObjectsByType<RoleManager>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            rm.Apply();
    }

    // Shown only to the researcher: the host while someone else is in the
    // game. A client (the participant) never sees them, and neither does a
    // player alone in single-player mode (SoloSessionRunner runs the session).
    private void Apply()
    {
        bool researcher = !SoloSessionRunner.HidesResearcherUI && (!IsSpawned || IsHost);

        if (adminDashboard != null)
            adminDashboard.SetActive(researcher);

        GameObject log = DebugLog();
        if (log != null)
            log.SetActive(researcher);

        Debug.Log($"[CubeQuest/Role] dashboard and log {(researcher ? "shown (researcher)" : "hidden")}" +
                  (SoloSessionRunner.HidesResearcherUI ? " - single player" : IsSpawned && !IsHost ? " - participant" : ""));
    }

    private GameObject DebugLog()
    {
        if (debugLog != null) return debugLog;

        SensingDebugReadout readout = FindFirstObjectByType<SensingDebugReadout>(FindObjectsInactive.Include);
        if (readout == null) return null;

        // The whole panel: the top canvas the readout's text sits on.
        Canvas canvas = readout.GetComponentInParent<Canvas>(true);
        if (canvas != null) canvas = canvas.rootCanvas;
        debugLog = canvas != null ? canvas.gameObject : readout.gameObject;
        return debugLog;
    }
}
