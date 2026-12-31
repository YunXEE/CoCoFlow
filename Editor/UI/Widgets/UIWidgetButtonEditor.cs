using UnityEditor;

// 按钮检查器按点击行为显示目标面板来源或自定义事件，供运行时按配置分发点击。
namespace CoCoFlow.Editor.UI
{
    #region Public API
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
    #endregion
}
