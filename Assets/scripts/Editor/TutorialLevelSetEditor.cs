using UnityEditor;

/// <summary>
/// TutorialLevelSet Inspector: the colour and shape clips show only when the
/// set's levels ask for that change - tut1 grab, tut2 grab + colour, tut3
/// grab + colour + shape.
/// </summary>
[CustomEditor(typeof(TutorialLevelSet))]
public class TutorialLevelSetEditor : Editor
{
    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        var set = (TutorialLevelSet)target;

        SerializedProperty p = serializedObject.GetIterator();
        bool enter = true;
        while (p.NextVisible(enter))
        {
            enter = false;
            if (p.name == nameof(TutorialLevelSet.firstLevelColorClip) && !set.AnyColorStage) continue;
            if (p.name == nameof(TutorialLevelSet.firstLevelShapeClip) && !set.AnyShapeStage) continue;

            using (new EditorGUI.DisabledScope(p.name == "m_Script"))
                EditorGUILayout.PropertyField(p, true);
        }

        serializedObject.ApplyModifiedProperties();
    }
}
