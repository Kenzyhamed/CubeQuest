using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// CubeQuest > Add Prompt Components: puts a TargetPrompts on every goal object
/// (wherever a HoverTarget is), and one GeneralizationPrompts and one
/// HoverPrompts on the InterventionEngine object, in the open scenes. Safe to
/// run again - it only adds what is missing. Undoable. Clips are then dragged in by hand.
/// </summary>
public static class PromptComponentSetup
{
    [MenuItem("CubeQuest/Add Prompt Components")]
    static void AddPromptComponents()
    {
        int targets = 0, general = 0;

        foreach (HoverTarget t in Object.FindObjectsByType<HoverTarget>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.GetComponent<TargetPrompts>() != null) continue;
            Undo.AddComponent<TargetPrompts>(t.gameObject);
            EditorSceneManager.MarkSceneDirty(t.gameObject.scene);
            targets++;
        }

        if (Object.FindFirstObjectByType<HoverPrompts>(FindObjectsInactive.Include) == null)
        {
            InterventionLadder engine = Object.FindFirstObjectByType<InterventionLadder>(FindObjectsInactive.Include);
            if (engine != null)
            {
                Undo.AddComponent<HoverPrompts>(engine.gameObject);
                EditorSceneManager.MarkSceneDirty(engine.gameObject.scene);
                general++;
            }
        }

        if (Object.FindFirstObjectByType<GeneralizationPrompts>(FindObjectsInactive.Include) == null)
        {
            InterventionLadder engine = Object.FindFirstObjectByType<InterventionLadder>(FindObjectsInactive.Include);
            if (engine != null)
            {
                Undo.AddComponent<GeneralizationPrompts>(engine.gameObject);
                EditorSceneManager.MarkSceneDirty(engine.gameObject.scene);
                general++;
            }
            else Debug.LogWarning("[CubeQuest/Audio] No InterventionLadder in the open scenes - add GeneralizationPrompts by hand.");
        }

        Debug.Log($"[CubeQuest/Audio] Added {targets} TargetPrompts and {general} GeneralizationPrompts / HoverPrompts. Save the scene.");
    }
}
