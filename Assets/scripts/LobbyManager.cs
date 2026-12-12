using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The lobby is in the same place as the shelves (LobbySceneryHider keeps
/// them hidden on the participant's headset until the session starts), so
/// Enter no longer moves anyone: each player stays where they physically
/// are, and the session goes straight to free play.
/// </summary>
public class LobbyManager : NetworkBehaviour
{
    [SerializeField] private GameObject enterButton;

    [Tooltip("Switched off on every machine when Enter is pressed, and back on if the " +
             "session returns to the Lobby phase. Blank = the 'Lobby' object above the Enter button.")]
    [SerializeField] private GameObject lobbyRoot;

    private GameObject LobbyRoot
    {
        get
        {
            if (lobbyRoot == null && enterButton != null)
                for (Transform t = enterButton.transform; t != null; t = t.parent)
                    if (t.name == "Lobby") { lobbyRoot = t.gameObject; break; }
            return lobbyRoot;
        }
    }

    private void SetLobbyActive(bool active)
    {
        GameObject root = LobbyRoot;
        if (root == null)
        {
            Debug.LogWarning("[CubeQuest/Lobby] no Lobby object found - assign Lobby Root on LobbyManager.", this);
            return;
        }
        if (active && enterButton != null) enterButton.SetActive(true);
        root.SetActive(active);
    }

    private CQSessionState _subscribed;

    // Back to the Lobby phase (the dashboard): the lobby comes back.
    private void Update()
    {
        CQSessionState state = CQSessionState.Instance;
        if (state == null || state == _subscribed) return;
        if (_subscribed != null) _subscribed.PhaseChanged -= OnPhaseChanged;
        state.PhaseChanged += OnPhaseChanged;
        _subscribed = state;
    }

    private void OnPhaseChanged(SessionPhase previous, SessionPhase current)
    {
        if (current == SessionPhase.Lobby) SetLobbyActive(true);
    }

    private readonly NetworkVariable<int> _connectedCount = new(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public override void OnNetworkSpawn()
    {
        enterButton.SetActive(true/*current >= 2*/);
        if (IsServer)
        {
            _connectedCount.Value = NetworkManager.Singleton.ConnectedClientsList.Count;
            NetworkManager.Singleton.OnClientConnectedCallback += HandleClientCountChanged;
            NetworkManager.Singleton.OnClientDisconnectCallback += HandleClientCountChanged;
        }
    }

    public override void OnNetworkDespawn()
    {
        if (_subscribed != null) { _subscribed.PhaseChanged -= OnPhaseChanged; _subscribed = null; }
        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientConnectedCallback -= HandleClientCountChanged;
            NetworkManager.Singleton.OnClientDisconnectCallback -= HandleClientCountChanged;
        }
    }

    private void HandleClientCountChanged(ulong _) =>
        _connectedCount.Value = NetworkManager.Singleton.ConnectedClientsList.Count;

    public void OnEnterPressed()
    {
        Debug.Log("pressed on enter");

        enterButton.SetActive(false);
        BeginSessionRpc();
    }

    [Rpc(SendTo.Everyone)]
    private void BeginSessionRpc()
    {
        Debug.Log("Begin Session enter");
        SetLobbyActive(false);   // the whole lobby goes, on every machine
        // The participant's headset moves to the shelves (eyes level with the
        // top shelf, ShelfPlacer's distance away) and shares that with the
        // researcher's. Does nothing on the researcher's machine itself.
        ShelfPlacer.Instance.PlaceForParticipant();
        // The phase is server-owned; the client's call is ignored by SetPhase.
        if (PhaseDirector.Instance != null) PhaseDirector.Instance.BeginFreePlay();
    }
}
