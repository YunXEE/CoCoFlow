using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using CoCoFlow.Editor.Modules.UI;
using CoCoFlow.Editor.Modules.UI.Widgets;
using CoCoFlow.Runtime.Modules.UI;
using CoCoFlow.Runtime.Modules.UI.Widgets;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace CoCoFlow.Tests.Editor.UI
{
    public sealed class UIWidgetInspectorTests
    {
        [TestCase(typeof(UIWidgetContainerEditor), typeof(UIWidgetContainer), 9)]
        [TestCase(typeof(UIWidgetSelectorEditor), typeof(UIWidgetSelector), 3)]
        [TestCase(typeof(UIWidgetSliderEditor), typeof(UIWidgetSlider), 4)]
        [TestCase(typeof(UIWidgetButtonEditor), typeof(UIWidgetButton), 3)]
        public void InspectorBindsEachSerializedFieldOnce(Type editor, Type widget, int count)
        {
            string source = ReadEditorSource(editor);
            var names = Regex.Matches(source, @"\bserializedObject\s*\.\s*FindProperty\s*\(\s*""(\w+)""\s*\)")
                .Cast<Match>().Select(match => match.Groups[1].Value).ToArray();
            var fields = widget.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(field => field.IsDefined(typeof(SerializeField), false))
                .Select(field => field.Name).ToArray();

            Assert.AreEqual(count, names.Length);
            CollectionAssert.AllItemsAreUnique(names);
            CollectionAssert.AreEquivalent(fields, names, editor.Name);

            var go = new GameObject(widget.Name, typeof(RectTransform));
            go.SetActive(false);
            try
            {
                using var serialized = new SerializedObject(go.AddComponent(widget));
                foreach (string name in names)
                    Assert.IsNotNull(serialized.FindProperty(name), $"{editor.Name}.{name}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static string ReadEditorSource(Type editor)
        {
            string assemblyName = editor.Assembly.GetName().Name;
            string path = CompilationPipeline.GetAssemblies(AssembliesType.Editor)
                .Single(assembly => assembly.name == assemblyName).sourceFiles
                .Single(file => Path.GetFileName(file) == editor.Name + ".cs").Replace('\\', '/');
            var package = PackageInfo.FindForAssembly(editor.Assembly);
            string prefix = $"Packages/{package.name}/";
            if (path.StartsWith(prefix, StringComparison.Ordinal))
                path = Path.Combine(package.resolvedPath, path.Substring(prefix.Length));
            return File.ReadAllText(path);
        }
    }
}
