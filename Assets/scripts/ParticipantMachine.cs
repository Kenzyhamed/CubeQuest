using Unity.Netcode;

/// <summary>
/// Which machine is the participant's - the one whose sensing should drive
/// interventions and whose view gets the "communication partner" display.
///
/// Both machines load the same scene, so every sensing component runs on
/// both. The researcher's host has its own idle hands, which would read as a
/// permanent stall; only the participant's machine may act.
///
/// Auto: a connected client is the participant (the host is the researcher's
/// dashboard - see RoleManager). A host with nobody connected is the
/// participant too, which is how a solo test in the headset runs.
/// </summary>
public static class ParticipantMachine
{
    public enum Mode { Auto, Always, Never }

    public static bool IsThisOne(Mode mode = Mode.Auto)
    {
        if (mode == Mode.Always) return true;
        if (mode == Mode.Never) return false;

        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening) return true;   // offline: only one machine
        if (!nm.IsServer) return true;                    // a client is the participant

        // Host: the participant only if no remote client is connected.
        return nm.ConnectedClientsIds.Count <= 1;
    }

    /// <summary>
    /// The machine that makes shared-state decisions: the server, or the only
    /// machine when offline. For code that runs on every machine (a tutorial
    /// timeline) but must change synced state once.
    /// </summary>
    public static bool IsServerOrOffline
    {
        get
        {
            NetworkManager nm = NetworkManager.Singleton;
            return nm == null || !nm.IsListening || nm.IsServer;
        }
    }

    /// <summary>
    /// Whether this machine should move a (possibly networked) object: not
    /// networked or not spawned, or owned here. Anyone else's writes are
    /// overwritten by its NetworkTransform.
    /// </summary>
    public static bool Drives(UnityEngine.GameObject go)
    {
        if (go == null) return false;
        NetworkObject no = go.GetComponentInParent<NetworkObject>();
        return no == null || !no.IsSpawned || no.IsOwner;
    }
}
