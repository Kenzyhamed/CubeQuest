using Meta.XR.MultiplayerBlocks.Shared;
using Unity.Netcode;
using UnityEngine;

public class TargetManager : NetworkBehaviour
{

    [Header("References")]
    public GameManager gameManager;

    public AudioSource audioSource;
    public AudioClip test3;
    public AudioClip test2;
    public AudioClip test1;
    public AudioClip start;
    private readonly string[] levelColorsP1 = {"none", "none", "none", "none", "none", "none","none", "none", "none", "none"};
    private readonly string[] levelColorsP2 = {"blue", "blue", "green", "red", "green", "red"}; 
    private readonly string[] levelColorsP3 = {"blue", "blue",  "red", "blue", "red", "green"};

    private readonly string[] levelMeshP1 = {"none", "none", "none", "none", "none", "none","none", "none","none", "none"};
    private readonly string[] levelMeshP2 = {"cube", "cube", "cube","cube", "cube", "cube"};
    private readonly string[] levelMeshP3 = {"sphere", "cylinder", "cylinder", "sphere", "cylinder", "cylinder"};

    
    
    private readonly string[] levelLettersP1 = {"M", "E", "P", "K", "N", "L", "F", "R", "P", "M"};
    private readonly string[] levelLettersP2 = {"E", "K", "M", "F", "P", "L"};
    private readonly string[] levelLettersP3 = {"P", "L", "F", "R", "P", "N"};

    
    
    
    private readonly string[] levelLettersTut = { "E", "N", "L", "F", "R"};
    private readonly string[] levelTut1 = {"none", "none", "none", "none", "none"};
    private readonly string[] levelTut2Sh = {"cube", "cube", "cube", "cube", "cube"};
    private readonly string[] levelTut2 = {"blue", "green", "red", "blue", "red"};
    private readonly string[] levelTut3 = {"spehere", "cylinder", "sphere", "cylinder", "sphere"};

    public void SetTargetsP1()
    {
        gameManager.SetTargets(levelLettersP1, levelColorsP1, levelMeshP1);

        AudioSource.PlayClipAtPoint(start, transform.position);
    }
        public void SetTargetsP2()
    {
        gameManager.SetTargets(levelLettersP2, levelColorsP2, levelMeshP2);
        AudioSource.PlayClipAtPoint(start, transform.position);
    }
        public void SetTargetsP3()
    {
        gameManager.SetTargets(levelLettersP3, levelColorsP3, levelMeshP3);
        AudioSource.PlayClipAtPoint(start, transform.position);
    }

    public void SetTargetsTut1()
    {
        gameManager.SetTargets(levelLettersTut, levelTut1, levelTut1);
        AudioSource.PlayClipAtPoint(test1, transform.position);
    }
    public void SetTargetsTut2()
    {
        gameManager.SetTargets(levelLettersTut, levelTut2, levelTut2Sh);
        AudioSource.PlayClipAtPoint(test2, transform.position);
    }
    public void SetTargetsTut3()
    {
        gameManager.SetTargets(levelLettersTut, levelTut2, levelTut3);
        AudioSource.PlayClipAtPoint(test3, transform.position);
    }

}
