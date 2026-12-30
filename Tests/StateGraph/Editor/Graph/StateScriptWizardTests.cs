using System;
using System.IO;
using CoCoFlow.Editor.StateGraph;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class StateScriptWizardTests
    {
        private const string FolderKey = "CoCoFlow.StateScriptFolder";
        private string previousFolder;
        private string root;
        private string folder;
        private string Script => folder + "/WalkLogic.cs";
        private string Definition => folder + "/StateGraphScripts.asmdef";

        [SetUp]
        public void SetUp()
        {
            previousFolder = EditorPrefs.HasKey(FolderKey) ? EditorPrefs.GetString(FolderKey) : null;
            string guid = AssetDatabase.CreateFolder("Assets", "WizardTests" + Guid.NewGuid().ToString("N"));
            root = AssetDatabase.GUIDToAssetPath(guid);
            Assert.IsNotEmpty(root);
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(root, "States"));
            Assert.IsNotEmpty(folder);
            EditorPrefs.SetString(FolderKey, folder);
            // Defer import until the temporary scripts and assembly definitions have been removed.
            AssetDatabase.StartAssetEditing();
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (previousFolder == null)
                    EditorPrefs.DeleteKey(FolderKey);
                else
                    EditorPrefs.SetString(FolderKey, previousFolder);
                Assert.IsTrue(AssetDatabase.DeleteAsset(root));
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
        }

        [TestCase(null)]
        [TestCase(" ")]
        [TestCase("2Walk")]
        [TestCase("Walk/Run")]
        public void InvalidNameWritesNothing(string name)
        {
            Assert.IsNotEmpty(StateScriptWizard.TryCreate(name));
            Assert.IsEmpty(Directory.GetFileSystemEntries(folder));
        }

        [TestCase("Walk")]
        [TestCase("  Walk  ")]
        public void DuplicatePreservesScriptAndMetadata(string name)
        {
            File.WriteAllText(Script, "// custom logic\r\n");
            File.WriteAllText(Script + ".meta", $"fileFormatVersion: 2\nguid: {Guid.NewGuid():N}\n");
            byte[] before = File.ReadAllBytes(Script);
            byte[] meta = File.ReadAllBytes(Script + ".meta");

            string error = StateScriptWizard.TryCreate(name);

            CollectionAssert.AreEqual(before, File.ReadAllBytes(Script));
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(Script + ".meta"));
            StringAssert.Contains(Script, error);
            CollectionAssert.AreEquivalent(new[] { Script, Script + ".meta" }, Entries());
        }

        [Test]
        public void FirstScriptCreatesDefinitionOnlyWhenAssetsHasNoOwner()
        {
            bool owned = Array.Exists(Directory.GetFiles("Assets"), path =>
                path.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".asmref", StringComparison.OrdinalIgnoreCase));

            Assert.IsNull(StateScriptWizard.TryCreate(" Walk "));
            Assert.AreEqual(StateScriptWizard.BuildScript("Walk"), File.ReadAllText(Script));
            Assert.AreEqual(!owned, File.Exists(Definition));
        }

        [Test]
        public void FirstScriptUsesContractsAndNoEngineReferences()
        {
            Assert.IsNull(WriteScriptAndDefinition());
            Assert.AreEqual(StateScriptWizard.BuildScript("Walk"), File.ReadAllText(Script));
            var assembly = JsonUtility.FromJson<AssemblyDefinition>(File.ReadAllText(Definition));
            Assert.AreEqual("StateGraphScripts", assembly.name);
            Assert.IsTrue(assembly.noEngineReferences);
            CollectionAssert.AreEquivalent(new[]
            {
                "CoCoFlow.Runtime.Core",
                "CoCoFlow.Runtime.StateGraph.Contracts",
                "CoCoFlow.Runtime.Locomotion.Contracts"
            }, assembly.references);
        }

        [TestCase("Author.asmdef", false)]
        [TestCase("Author.asmdef", true)]
        [TestCase("Author.asmref", false)]
        [TestCase("Author.asmref", true)]
        [TestCase("StateGraphScripts.asmdef", false)]
        public void ExistingOwnershipIsPreserved(string file, bool ancestor)
        {
            string path = (ancestor ? root : folder) + "/" + file;
            string original = file.EndsWith(".asmref", StringComparison.Ordinal)
                ? "{\"reference\":\"Author\"}" : "{\"name\":\"Author\"}";
            File.WriteAllText(path, original);

            Assert.IsNull(StateScriptWizard.TryCreate("Walk"));
            Assert.AreEqual(original, File.ReadAllText(path));
            Assert.IsTrue(File.Exists(Script));
            if (path != Definition)
                Assert.IsFalse(File.Exists(Definition));
        }

        [Test]
        public void AssemblyWriteFailureRemovesOnlyNewScript()
        {
            Directory.CreateDirectory(Definition);
            string marker = Definition + "/keep";
            File.WriteAllText(marker, "untouched");
            StringAssert.Contains(Definition, WriteScriptAndDefinition());
            Assert.AreEqual("untouched", File.ReadAllText(marker));
            CollectionAssert.AreEquivalent(new[] { Definition }, Entries());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FileClaimedAfterPreflightIsNeverOverwrittenOrDeleted(bool claimDefinition)
        {
            Assert.IsFalse(File.Exists(Script));
            Assert.IsFalse(File.Exists(Definition));
            string claimed = claimDefinition ? Definition : Script;
            File.WriteAllText(claimed, "other writer");
            File.WriteAllText(claimed + ".meta", "other metadata");

            string error = StateScriptWizard.TryWriteFiles(Script, StateScriptWizard.BuildScript("Walk"), Definition);

            StringAssert.Contains(claimed, error);
            Assert.AreEqual("other writer", File.ReadAllText(claimed));
            Assert.AreEqual("other metadata", File.ReadAllText(claimed + ".meta"));
            CollectionAssert.AreEquivalent(new[] { claimed, claimed + ".meta" }, Entries());
        }

        private string WriteScriptAndDefinition()
        {
            // Exercise both writes even when the host already owns the parent directory.
            File.WriteAllText(root + "/Author.asmdef", "{\"name\":\"Author\"}");
            return StateScriptWizard.TryWriteFiles(Script, StateScriptWizard.BuildScript("Walk"), Definition);
        }

        private string[] Entries() =>
            Array.ConvertAll(Directory.GetFileSystemEntries(folder), path => path.Replace('\\', '/'));

        [Serializable]
        private sealed class AssemblyDefinition
        {
            public string name = "";
            public bool noEngineReferences = false;
            public string[] references = Array.Empty<string>();
        }
    }
}
