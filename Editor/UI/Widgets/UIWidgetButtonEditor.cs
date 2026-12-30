using UnityEditor;

namespace CoCoFlow.Editor.UI
{
    [CustomEditor(typeof(CoCoFlow.UI.UIWidgetButton))]
    public class UIWidgetButtonEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            var actionTypeProp = serializedObject.FindProperty("actionType");
            EditorGUILayout.PropertyField(actionTypeProp);

            int currentType = actionTypeProp.enumValueIndex;

            // 根据不同的动作类型切换显示具体的配置项
            if (currentType == (int)CoCoFlow.UI.UIButtonActionType.OpenPanel)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("targetPanelSource"));
            }
            else if (currentType == (int)CoCoFlow.UI.UIButtonActionType.CustomGameLogic)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("onCustomClick"));
            }

            serializedObject.ApplyModifiedProperties();
        }
    }
}
