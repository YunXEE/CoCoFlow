#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CoCoFlow.Editor.StateGraph
{
    /// <summary>
    /// Generates a fully compilable state logic script from a name:
    /// State attribute and an editable class shell
    /// with an empty Update. The author declares dependencies and writes business logic. The
    /// descriptor id is derived from the name deterministically, so no
    /// registration file is required (bootstrap scans attributes).
    /// </summary>
    internal static class StateScriptWizard
    {
        private const string DefaultFolder = "Assets/Scripts/States";

        internal static string CreateStateScriptFromName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "Name is required.";
            }

            name = name.Trim();
            if (!IsValidName(name))
            {
                return "'" + name + "' is not a valid PascalCase identifier.";
            }

            string folder = EditorPrefs.GetString(
                "CoCoFlow.StateScriptFolder",
                DefaultFolder).Replace('\\', '/').TrimEnd('/');
            string path = folder + "/" + name + "Logic.cs";
            if (File.Exists(path))
            {
                return "State script already exists: " + path;
            }

            string asmdef;
            try
            {
                if (!Directory.Exists(folder))
                {
                    CreateFolderRecursive("Assets", folder.Substring("Assets/".Length));
                }

                asmdef = HasAssemblyOwner(folder) ? null : folder + "/StateGraphScripts.asmdef";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return $"Cannot prepare {folder}: {ex.Message}";
            }

            string error = TryWriteFiles(path, BuildScript(name), asmdef);
            if (error != null)
            {
                return error;
            }

            AssetDatabase.Refresh();
            if (asmdef != null)
            {
                Debug.Log("[CoCoFlow] engine-free state assembly created: " + asmdef);
            }
            StandardCatalogBootstrap.Rescan();
            EditorSceneManager.MarkSceneDirty(
                EditorSceneManager.GetActiveScene());
            Debug.Log("[CoCoFlow] state script generated: " + path +
                      " — paste your logic into Update().");
            return null;
        }

        internal static string TryCreate(string name) => CreateStateScriptFromName(name);

        internal static string BuildScript(string name)
        {
            return
                "using CoCoFlow.Runtime.StateGraph;\n" +
                "\n" +
                "[State(\"" + name + "\")]\n" +
                "public class " + name + "Logic : StateLogic, IStateUpdate\n" +
                "{\n" +
                "    // [Intent] Declare the data this logic reads.\n" +
                "    // [Operation] Declare the Sections this logic writes.\n" +
                "\n" +
                "    public void Update(StateExecutionContext context)\n" +
                "    {\n" +
                "    }\n" +
                "}\n";
        }

        private static bool IsValidName(string name)
        {
            if (char.IsDigit(name[0]))
            {
                return false;
            }

            foreach (char c in name)
            {
                if (!char.IsLetterOrDigit(c) && c != '_')
                {
                    return false;
                }
            }

            return true;
        }

        internal static string TryWriteFiles(string path, string script, string asmdef)
        {
            bool scriptCreated = false;
            bool assemblyCreated = false;
            string target = path;
            try
            {
                WriteNew(path, script, ref scriptCreated);
                if (asmdef != null)
                {
                    target = asmdef;
                    WriteNew(asmdef, AssemblyDefinition, ref assemblyCreated);
                }

                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                string error = $"Cannot create {target}: {ex.Message}";
                if (assemblyCreated)
                    error += RemoveIncompleteFile(asmdef, AssemblyDefinition);
                if (scriptCreated)
                    error += RemoveIncompleteFile(path, script);
                return error;
            }
        }

        private static void WriteNew(string path, string content, ref bool created)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(content);
        }

        private static string RemoveIncompleteFile(string path, string content)
        {
            try
            {
                // Another writer could have replaced the file after our handle closed.
                byte[] expected = Encoding.UTF8.GetBytes(content);
                using (var stream = File.OpenRead(path))
                {
                    int index = 0;
                    int value;
                    while ((value = stream.ReadByte()) != -1)
                    {
                        if (index >= expected.Length || value != expected[index++])
                            return $"\nKept modified file: {path}";
                    }
                }

                File.Delete(path);
                return string.Empty;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return $"\nCannot clean up {path}: {ex.Message}";
            }
        }

        private const string AssemblyDefinition =
                "{\n" +
                "    \"name\": \"StateGraphScripts\",\n" +
                "    \"rootNamespace\": \"\",\n" +
                "    \"references\": [\n" +
                "        \"CoCoFlow.Runtime.Core\",\n" +
                "        \"CoCoFlow.Runtime.StateGraph.Contracts\",\n" +
                "        \"CoCoFlow.Runtime.Locomotion.Contracts\"\n" +
                "    ],\n" +
                "    \"includePlatforms\": [],\n" +
                "    \"excludePlatforms\": [],\n" +
                "    \"allowUnsafeCode\": false,\n" +
                "    \"overrideReferences\": true,\n" +
                "    \"precompiledReferences\": [],\n" +
                "    \"autoReferenced\": true,\n" +
                "    \"defineConstraints\": [],\n" +
                "    \"versionDefines\": [],\n" +
                "    \"noEngineReferences\": true\n" +
                "}\n";

        private static bool HasAssemblyOwner(string folder)
        {
            string current = folder;
            while (!string.IsNullOrEmpty(current))
            {
                foreach (string path in Directory.EnumerateFiles(current))
                {
                    if (path.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith(".asmref", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                if (current == "Assets")
                    break;
                current = Path.GetDirectoryName(current)?.Replace('\\', '/');
            }

            return false;
        }

        private static void CreateFolderRecursive(string parent, string remainder)
        {
            if (string.IsNullOrEmpty(remainder))
            {
                return;
            }

            int slash = remainder.IndexOf('/');
            string folder = slash < 0 ? remainder : remainder.Substring(0, slash);
            string next = slash < 0 ? string.Empty : remainder.Substring(slash + 1);
            string full = parent + "/" + folder;
            if (!AssetDatabase.IsValidFolder(full))
            {
                AssetDatabase.CreateFolder(parent, folder);
            }

            CreateFolderRecursive(full, next);
        }

            }

}
#endif
