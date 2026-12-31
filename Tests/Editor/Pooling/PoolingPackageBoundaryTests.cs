using System;
using System.IO;
using System.Linq;
using CoCoFlow.Pooling;
using NUnit.Framework;
using UnityEditor.PackageManager;
using UnityEngine;

namespace CoCoFlow.Runtime.Pooling.Tests
{
    public sealed class PoolingPackageBoundaryTests
    {
        [Test]
        public void PoolingUsesContentWithoutDirectAddressablesOrGameplayDependencies()
        {
            string packagePath = PackageInfo.FindForAssembly(typeof(PoolId).Assembly).resolvedPath;
            AssemblyDefinition definition = ReadAssemblyDefinition(packagePath, "Runtime/CoCoFlow.Runtime.asmdef");
            CollectionAssert.Contains(definition.references, "UniTask");
            CollectionAssert.Contains(definition.references, "CoCoFlow.Core");
            string root = Path.Combine(packagePath, "Runtime/Pooling");
            var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
            Assert.That(files, Is.Not.Empty);
            foreach (string file in files)
            {
                string source = File.ReadAllText(file);
                StringAssert.DoesNotContain("UnityEngine.AddressableAssets", source, file);
                StringAssert.DoesNotContain("UnityEngine.ResourceManagement", source, file);
                StringAssert.DoesNotMatch(@"\bCoCoFlow\.(?!Core\b|Content\b|Pooling\b)\w+", source, file);
            }
        }

        [Test]
        public void MapKeepsPoolingInTheOptionalParticipantFolder()
        {
            string packagePath = PackageInfo.FindForAssembly(typeof(PoolId).Assembly).resolvedPath;
            string root = Path.Combine(packagePath, "Runtime/Map");
            string pooling = Path.GetFullPath(Path.Combine(root, "Pooling"));
            StringAssert.Contains("CoCoFlow.Pooling", File.ReadAllText(Path.Combine(pooling, "PoolRegionParticipant.cs")));
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (Path.GetDirectoryName(Path.GetFullPath(file)) != pooling)
                    StringAssert.DoesNotContain("CoCoFlow.Pooling", File.ReadAllText(file), file);
            }
        }

        [Test]
        public void PackageRequiresAddressablesEvenForDirectContent()
        {
            var package = PackageInfo.FindForAssembly(typeof(PoolId).Assembly);
            var dependency = package.dependencies.Single(item => item.name == "com.unity.addressables");
            Assert.That(dependency.version, Is.EqualTo("2.9.1"));
        }

        [Test]
        public void UiModuleDoesNotReferencePoolingRuntime()
        {
            string packagePath = PackageInfo.FindForAssembly(typeof(PoolId).Assembly).resolvedPath;
            const string relativeRoot = "Runtime/UI";
            string root = Path.Combine(packagePath, relativeRoot);
            Assert.That(Directory.Exists(root), Is.True, root);
            foreach (string file in Directory.EnumerateFiles(
                         root,
                         "*",
                         SearchOption.AllDirectories))
            {
                string extension = Path.GetExtension(file);
                if (!string.Equals(extension, ".cs", StringComparison.Ordinal) &&
                    !string.Equals(extension, ".asmdef", StringComparison.Ordinal))
                {
                    continue;
                }

                string source = File.ReadAllText(file);
                StringAssert.DoesNotContain(
                    "CoCoFlow.Pooling",
                    source,
                    file);
            }
        }

        private static AssemblyDefinition ReadAssemblyDefinition(
            string packagePath,
            string relativePath)
        {
            string path = Path.Combine(packagePath, relativePath);
            Assert.That(File.Exists(path), Is.True, path);
            AssemblyDefinition definition =
                JsonUtility.FromJson<AssemblyDefinition>(File.ReadAllText(path));
            Assert.That(definition, Is.Not.Null);
            Assert.That(definition.references, Is.Not.Null);
            return definition;
        }

        [Serializable]
        private sealed class AssemblyDefinition
        {
            public string[] references;
        }
    }
}
