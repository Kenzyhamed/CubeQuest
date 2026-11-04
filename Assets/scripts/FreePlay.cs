using UnityEngine;
using Unity.Netcode;
using TMPro;

/// <summary>
/// Free play: every cube is visible and grabbable, there is no target letter,
/// no conditions and no scoring. Runs until the Start button on the admin
/// dashboard is pressed.
///
/// BeginFreePlay is driven from GameManager.HandleLevelChanged, which fires on
/// both host and client once currentLevel passes the end of the level list, so
/// the local effects are applied on both machines.
/// </summary>
public class FreePlayController : NetworkBehaviour
{
    [Header("References")]
    [SerializeField] private GameManager gameManager;
    [SerializeField] private TrialManager trialManager;
    [SerializeField] private TutorialModeController mode;

    [Header("Things to hide during free play")]
    [SerializeField] private GameObject targetShape;
    [SerializeField] private TextMeshProUGUI targetLetter;
    [SerializeField] private GameObject colorPanel;
    [SerializeField] private CubeLetterFilter cubeHider;
    [SerializeField] private GameObject shapePanel;

    /// <summary>True while free play is running. Read by ShapeEffector.</summary>
    public bool IsFreePlay { get; private set; }

    /// <summary>Call this at the end of the tutorial.</summary>
    public void BeginFreePlay()
    {
        IsFreePlay = true;
        mode.EndTutorial();

        trialManager.EndTrial(true);
        trialManager.ResetAllBlocks();
        targetLetter.text = "";
        targetShape.GetComponent<MeshFilter>().mesh = gameManager.noMesh;
        cubeHider.ShowAll();
        gameManager.SetConditions(false, false, false);
    }

    /// <summary>Called from GameManager when a real trial starts.</summary>
    public void EndFreePlay()
    {
        IsFreePlay = false;
    }
}