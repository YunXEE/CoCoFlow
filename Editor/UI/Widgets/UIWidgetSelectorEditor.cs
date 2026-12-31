using UnityEditor;
using CoCoFlow.UI;

// 选择器检查器为左右切换按钮和选项文本提供引用入口。
namespace CoCoFlow.Editor.UI
{
    #region Public API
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
    #endregion
}
