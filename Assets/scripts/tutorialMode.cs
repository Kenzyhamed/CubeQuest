using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Oculus.Interaction;
using Oculus.Interaction.HandGrab;
public class TutorialModeController : NetworkBehaviour
{
    [SerializeField] private GameManager gameManager;

    [Tooltip("All cube GameObjects that should be non-grabbable during tutorial.")]
    [SerializeField] public List<GameObject> allCubes;

    private NetworkVariable<bool> _tutorialActive = new(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    public bool IsTutorialActive => _tutorialActive.Value;

    public override void OnNetworkSpawn()
    {
        _tutorialActive.OnValueChanged += OnTutorialActiveChanged;
        ApplyLocalState(_tutorialActive.Value);   // late joiners get the current state
    }

    public override void OnNetworkDespawn()
    {
        _tutorialActive.OnValueChanged -= OnTutorialActiveChanged;
    }

    private void OnTutorialActiveChanged(bool previous, bool current)
    {
        ApplyLocalState(current);
    }

    // Local effects, run on BOTH machines via OnValueChanged.
    private void ApplyLocalState(bool tutorialActive)
    {
        SetCubesGrabbable(!tutorialActive);
    }

    /// <summary>Server only. Flips the networked flag; both machines react.</summary>
    public void BeginTutorial()
    {
        if (!IsServer) return;
        _tutorialActive.Value = true;
        gameManager.SetConditions(false, false, false);
    }

    /// <summary>Server only. Call when the tutorial sequence is finished.</summary>
    public void EndTutorial()
    {
        if (!IsServer) return;
        _tutorialActive.Value = false;
    }

    public void SetCubesGrabbable(bool grabbable)
    {
        foreach (var cube in allCubes)
        {
            if (cube == null) continue;
            foreach (var hg in cube.GetComponentsInChildren<HandGrabInteractable>(true))
                hg.enabled = grabbable;
            foreach (var g in cube.GetComponentsInChildren<GrabInteractable>(true))
                g.enabled = grabbable;
        }
    }
}