using Unity.Netcode;
using UnityEngine;

public class Positioner : NetworkBehaviour
{
    [SerializeField] private Transform startSpotClient;
    [SerializeField] private Transform startSpotHost;
    [SerializeField] private  FreePlayController freeplay;


    public void MoveToStartSpot()
    {

        if (startSpotClient != null && startSpotHost != null)
            if (IsServer)
            {
                transform.SetPositionAndRotation(startSpotHost.position, startSpotHost.rotation);       
            }
            else
            {
                transform.SetPositionAndRotation(startSpotClient.position, startSpotClient.rotation);
            }

            freeplay.BeginFreePlay();
    }
}