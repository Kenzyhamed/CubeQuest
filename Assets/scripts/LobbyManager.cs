using Unity.Netcode;
using UnityEngine;

public class LobbyManager : NetworkBehaviour
{
    [SerializeField] private GameObject enterButton; 

    [SerializeField] private Positioner positioner;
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
        };

        /*_connectedCount.OnValueChanged += (_, current) =>
        {
            // Only the host should ever see this button
            if (IsHost && enterButton != null)
                enterButton.SetActive(truecurrent >= 2);
        }      */
    }

    public override void OnNetworkDespawn()
    {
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
        //if (!IsHost) return;

        enterButton.SetActive(false);
        BeginSessionRpc();


    }

    [Rpc(SendTo.Everyone)]
    private void BeginSessionRpc()
    {
            Debug.Log("Begin Session enter");
            positioner.MoveToStartSpot();

    }



}