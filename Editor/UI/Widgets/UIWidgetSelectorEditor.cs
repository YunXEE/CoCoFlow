using UnityEditor;
using CoCoFlow.UI;

namespace CoCoFlow.Editor.UI
{
    [CustomEditor(typeof(UIWidgetSelector))]
    public class UIWidgetSelectorEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.LabelField("Navigation Controls", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("leftArrowBtn"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("rightArrowBtn"));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Display", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("optionText"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
