using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CoCoFlow.Core;
using CoCoFlow.StateGraph;
using NUnit.Framework;
using UnityEditor.PackageManager;
using UnityEditor.Compilation;
using Assembly = System.Reflection.Assembly;
using UnityEngine;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class PackageBoundaryTests
    {

        #region Public API

        [Test]
        public void OnlyCoreProductionAssembliesDeclareCoCoPrefixedTypes()
        {
            var production = new[] { typeof(StateLogic).Assembly, typeof(StateGraphAsset).Assembly,
                typeof(CoCoFlow.Editor.Core.CoCoFlowUtility).Assembly };
            var prefixedTypes = production.SelectMany(assembly => assembly.GetTypes())
                .Where(type => type.Namespace != "CoCoFlow.Core" && type.Namespace != "CoCoFlow.Editor.Core")
                .Where(type => type.Name.StartsWith("CoCo", StringComparison.Ordinal) ||
                               type.Name.StartsWith("ICoCo", StringComparison.Ordinal))
                .Select(type => type.FullName);
            Assert.That(prefixedTypes, Is.Empty);
        }

        [Test]
        public void CoreAndStateGraphHaveOnlyTheirDeclaredRuntimeDependencies()
        {
            const string coreName = "CoCoFlow.Core";
            const string hostName = "CoCoFlow.Runtime";
            string root = PackageInfo.FindForAssembly(typeof(CoCoServices).Assembly).resolvedPath;
            AssertDefinition("Core/", coreName, typeof(CoCoServices).Assembly, true);
            AssertDefinition("", hostName, typeof(StateGraphAsset).Assembly, false, coreName,
                "Unity.Cinemachine", "Unity.InputSystem", "Unity.Addressables", "Unity.ResourceManager",
                "Unity.Localization", "Unity.TextMeshPro", "UniTask", "DOTween.Modules", "UniTask.DOTween");
            AssemblyDefinition editor = ReadAssemblyDefinition(root, "Editor/CoCoFlow.Editor.asmdef");
            CollectionAssert.AreEquivalent(new[] { coreName, hostName }, editor.references);
            CollectionAssert.AreEqual(new[] { "Editor" }, editor.includePlatforms);
            AssertReferences(typeof(CoCoServices).Assembly);
            Assert.That(typeof(StateLogic).Assembly, Is.SameAs(typeof(CoCoServices).Assembly));
            Assert.That(typeof(ContextFrame).Assembly, Is.SameAs(typeof(StateLogic).Assembly));
            Assert.That(typeof(StateGraphAsset).Assembly.GetName().Name, Is.EqualTo(hostName));

            void AssertDefinition(string folder, string name, Assembly assembly, bool engineFree, params string[] references)
            {
                AssemblyDefinition definition = ReadAssemblyDefinition(root, $"Runtime/{folder}{name}.asmdef");
                Assert.That(definition.name, Is.EqualTo(name));
                Assert.That(definition.rootNamespace, Is.EqualTo(name));
                Assert.That(assembly.GetName().Name, Is.EqualTo(name));
                var namespaces = engineFree
                    ? new[] { coreName, "CoCoFlow.StateGraph", "CoCoFlow.Camera", "CoCoFlow.Input", "CoCoFlow.Locomotion" }
                    : new[] { "CoCoFlow.StateGraph", "CoCoFlow.Camera", "CoCoFlow.Input", "CoCoFlow.Locomotion",
                        "CoCoFlow.Localization", "CoCoFlow.Map", "CoCoFlow.Persistence", "CoCoFlow.UI",
                        "CoCoFlow.Pooling", "CoCoFlow.Content" };
                CollectionAssert.AreEquivalent(namespaces, assembly.GetExportedTypes().Select(type => type.Namespace).Distinct());
                Assert.IsTrue(definition.allowUnsafeCode);
                if (engineFree)
                {
                    Assert.IsTrue(definition.overrideReferences);
                    Assert.That(definition.precompiledReferences, Is.Empty);
                }
                CollectionAssert.AreEquivalent(references, definition.references);
                Assert.That(definition.noEngineReferences, Is.EqualTo(engineFree));
            }
            void AssertReferences(Assembly assembly, params string[] expected)
            {
                var references = assembly.GetReferencedAssemblies().Select(item => item.Name);
                CollectionAssert.AreEquivalent(expected, references.Where(name =>
                    name.StartsWith("Unity", StringComparison.Ordinal) ||
                    name.StartsWith("CoCoFlow.", StringComparison.Ordinal)));
            }
        }

        [TestCase(AssembliesType.Editor)]
        [TestCase(AssembliesType.Player)]
        public void UnityCompilesEachStateGraphSourceIntoItsDeclaredAssembly(AssembliesType target)
        {
            var package = PackageInfo.FindForAssembly(typeof(StateLogic).Assembly);
            string runtime = Path.Combine(package.resolvedPath, "Runtime");
            string pure = typeof(StateLogic).Assembly.GetName().Name;
            string host = typeof(StateGraphAsset).Assembly.GetName().Name;
            var assemblies = CompilationPipeline.GetAssemblies(target);
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var assembly in assemblies.Where(item => item.name.StartsWith("CoCoFlow.", StringComparison.Ordinal)))
            {
                foreach (string source in assembly.sourceFiles)
                {
                    string path = source.Replace('\\', '/');
                    string prefix = $"Packages/{package.name}/";
                    if (path.StartsWith(prefix, StringComparison.Ordinal))
                        path = Path.Combine(package.resolvedPath, path.Substring(prefix.Length));
                    owners.Add(Path.GetFullPath(path), assembly.name);
                }
            }
            string graphRoot = Path.Combine(runtime, "StateGraph");
            Assert.That(Directory.Exists(Path.Combine(runtime, "StateGraphHost")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(graphRoot, "Contracts")), Is.False);
            Assert.AreEqual(host, owners[Path.Combine(graphRoot, "StateGraphHost.cs")]);
            Assert.AreEqual(pure, owners[Path.Combine(runtime, "Core", "StateGraph", "Instance", "StateGraphInstance.cs")]);

            var modules = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Runtime/Core"] = pure,
                ["Runtime"] = host,
                ["Editor"] = "CoCoFlow.Editor"
            };
            Assert.That(Directory.Exists(Path.Combine(runtime, "Input", "UI")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(runtime, "Localization", "UI")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(runtime, "Modules")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(package.resolvedPath, "Editor", "Modules")), Is.False);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var module in modules.OrderByDescending(item => item.Key.Length))
            {
                bool included = target == AssembliesType.Editor || module.Key != "Editor";
                string[] sources = Directory.GetFiles(
                        Path.Combine(package.resolvedPath, module.Key), "*.cs", SearchOption.AllDirectories)
                    .Select(Path.GetFullPath).Where(visited.Add).ToArray();
                Assert.That(sources, Is.Not.Empty, module.Key);
                foreach (string source in sources)
                    Assert.AreEqual(included ? module.Value : null, owners.GetValueOrDefault(source), $"{target} {source}");
            }
        }

        [Test]
        public void StateGraphGrantsInternalAccessOnlyToItsDeclaredConsumers()
        {
            var friends = typeof(StateLogic).Assembly
                .GetCustomAttributes<InternalsVisibleToAttribute>()
                .Select(attribute => attribute.AssemblyName);

            CollectionAssert.AreEquivalent(new[]
            {
                "CoCoFlow.Editor",
                "CoCoFlow.Runtime",
                "CoCoFlow.Tests.Editor.StateGraph",
                "CoCoFlow.Tests.Runtime.StateGraphHost",
                "CoCoFlow.Tests.StateGraphAuthoringFixtures",
                "CoCoFlow.Tests.Runtime.StateGraphHost.Fixtures"
            }, friends);
            AssertFriends(typeof(StateGraphAsset).Assembly, "CoCoFlow.Editor", "CoCoFlow.Tests.Editor.Content",
                "CoCoFlow.Tests.Editor.Map", "CoCoFlow.Tests.Editor.Map.Pooling", "CoCoFlow.Tests.Editor.Persistence",
                "CoCoFlow.Tests.Editor.Pooling", "CoCoFlow.Tests.Editor.StateGraph", "CoCoFlow.Tests.Runtime.Input",
                "CoCoFlow.Tests.Runtime.Map", "CoCoFlow.Tests.Runtime.Persistence", "CoCoFlow.Tests.Runtime.Pooling",
                "CoCoFlow.Tests.Runtime.StateGraphHost");
            AssertFriends(typeof(CoCoFlow.Editor.Core.CoCoFlowUtility).Assembly, "CoCoFlow.Tests.Editor.Core",
                "CoCoFlow.Tests.Editor.Map.Authoring", "CoCoFlow.Tests.Editor.Persistence", "CoCoFlow.Tests.Editor.StateGraph");

            void AssertFriends(Assembly assembly, params string[] expected) =>
                CollectionAssert.AreEquivalent(expected,
                    assembly.GetCustomAttributes<InternalsVisibleToAttribute>().Select(item => item.AssemblyName));
        }

        [Test]
        public void ContentIsUnityFacingAndCoreTemporalPersistenceRemainIndependent()
        {
            PackageInfo packageInfo = PackageInfo.FindForAssembly(typeof(StateLogic).Assembly);
            Assert.IsNotNull(packageInfo);

            var runtime = Path.Combine(packageInfo.resolvedPath, "Runtime");
            Assert.That(Directory.GetFiles(runtime, "*.asmdef", SearchOption.AllDirectories),
                Is.EquivalentTo(new[] { Path.Combine(runtime, "Core", "CoCoFlow.Core.asmdef"),
                    Path.Combine(runtime, "CoCoFlow.Runtime.asmdef") }));
            foreach (string folder in new[] { "Core", "StateGraph", "Persistence" })
            foreach (string path in Directory.EnumerateFiles(Path.Combine(runtime, folder), "*.cs", SearchOption.AllDirectories))
                StringAssert.DoesNotContain("CoCoFlow.Content", File.ReadAllText(path), path);
        }

        [Test]
        public void CoreAndStateGraphPublicTypesExposeNoUnityObjects()
        {
            AssertAssemblyExposesNoUnityObjects(typeof(CoCoServices).Assembly);
            Assert.AreSame(typeof(CoCoServices).Assembly, typeof(StateGraphSource).Assembly);
        }

        [Test]
        public void StateAndLayerPublicApisDoNotExposeEventTransportTypes()
        {
            AssertPublicSurfaceHasNoForbiddenTransport(typeof(StateLogic));
            AssertPublicSurfaceHasNoForbiddenTransport(typeof(StateConfig));
            AssertPublicSurfaceHasNoForbiddenTransport(typeof(StateActivationMemory));

            AssertPublicSurfaceHasNoForbiddenTransport(typeof(StateLayerSource));
        }

        [Test]
        public void CallbacksUseScopedReadersAndTransitionRequests()
        {
            CheckFields(typeof(StateExecutionContext), typeof(IStateTransitionRequests), typeof(StateGraphInstance));
            CheckFields(typeof(ContextFrameReadView), typeof(ICommittedContextReadSource), typeof(ContextFrame));
            CheckFields(typeof(StagedOperationFrame), typeof(IStagedOperationReader), typeof(FinalizedOperationFrame));
            CheckFields(typeof(OperatorExecutionContext), typeof(StagedOperationFrame), typeof(FinalizedOperationFrame));

            void CheckFields(Type view, Type expected, Type forbidden)
            {
                var types = view.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Select(field => field.FieldType).ToArray();
                CollectionAssert.Contains(types, expected, view.FullName);
                CollectionAssert.DoesNotContain(types, forbidden, view.FullName);
            }
        }

        [Test]
        public void Pre1ContextAndOperationAliasesAreAbsent()
        {
            Assembly[] assemblies =
            {
                typeof(StateLogic).Assembly,
                typeof(ContextFrame).Assembly
            };
            string[] retiredTypeNames =
            {
                "ICoCoContextSection",
                "CoCoContextSectionRequirement",
                "ICoCoOperationPort",
                "CoCoOperationPortRequirement",
                "ICoCoOperationCommand",
                "ICoCoOperationCommandSink",
                "CoCoOperationCommandSink",
                "ICoCoNoOpOperation",
                "CoCoNoOpOperation"
            };

            foreach (Assembly assembly in assemblies)
            {
                Type[] exportedTypes = assembly.GetExportedTypes();
                foreach (string retiredTypeName in retiredTypeNames)
                {
                    Assert.IsFalse(
                        exportedTypes.Any(type => type.Name == retiredTypeName),
                        $"{assembly.GetName().Name} still exports retired type {retiredTypeName}.");
                }
            }
        }

        [Test]
        public void StateFlowPublicSurfaceFreezesGenerationScopedFinalizeAuthority()
        {
            Assembly stateFlowAssembly = typeof(ContextFrame).Assembly;
            Type frameType = RequireExportedType(stateFlowAssembly, "ContextFrame");
            Type arenaType = RequireExportedType(stateFlowAssembly, "ContextFrameArena");
            Type preparedType = RequireExportedType(stateFlowAssembly, "PreparedContextCommit");
            Type finalizedType = RequireExportedType(stateFlowAssembly, "FinalizedContextCommit");

            Assert.IsTrue(frameType.IsValueType, "ContextFrame must be a generation-scoped value handle.");
            Assert.IsTrue(
                frameType.GetCustomAttributesData().Any(attribute =>
                    attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsReadOnlyAttribute"),
                "ContextFrame must remain a readonly struct handle.");
            Assert.AreEqual(typeof(bool), frameType.GetProperty("IsAlive")?.PropertyType);
            Assert.AreEqual(frameType, arenaType.GetProperty("Current")?.PropertyType);
            Assert.AreEqual(typeof(bool), arenaType.GetProperty("HasCurrent")?.PropertyType);

            Assert.IsNull(
                preparedType.GetMethod("Commit", BindingFlags.Public | BindingFlags.Instance),
                "A Prepared token must not bypass Derived finalization.");
            MethodInfo tryFinalize = preparedType.GetMethod(
                "TryFinalize",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNull(preparedType.GetMethod("TryFinalize"));
            Assert.IsTrue(tryFinalize?.IsAssembly, "The framework finalizes its prepared commit.");
            Assert.AreEqual(typeof(bool), tryFinalize.ReturnType);
            ParameterInfo[] finalizeParameters = tryFinalize.GetParameters();
            Assert.AreEqual(2, finalizeParameters.Length);
            Assert.IsTrue(finalizeParameters[0].IsOut);
            Assert.AreEqual(finalizedType.MakeByRefType(), finalizeParameters[0].ParameterType);
            Assert.IsTrue(finalizeParameters[1].IsOut);
            Assert.AreEqual(typeof(ContextCommitStatus).MakeByRefType(), finalizeParameters[1].ParameterType);
            Assert.IsTrue(finalizedType.IsValueType);
            Assert.IsTrue(
                finalizedType.GetCustomAttributesData().Any(attribute =>
                    attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsReadOnlyAttribute"),
                "Finalized commits must remain readonly value tokens.");
            Assert.IsNull(finalizedType.GetMethod("Commit"));
            MethodInfo commit = finalizedType.GetMethod("Commit", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsTrue(commit?.IsAssembly);
            Assert.AreEqual(typeof(ContextCommitResult), commit.ReturnType);
            Assert.AreEqual(0, commit.GetParameters().Length);
        }

        [Test]
        public void PreFiveKeepsMutableTraceAndOutcomeRegistrationInternal()
        {
            Assembly stateFlowAssembly = typeof(ContextFrame).Assembly;
            Assert.IsNull(stateFlowAssembly.GetExportedTypes().FirstOrDefault(type =>
                type.Name == "StateFlowTraceBuffer"));
            Assert.IsNull(stateFlowAssembly.GetExportedTypes().FirstOrDefault(type =>
                type.Name == "OperatorOutcomeRequirement"));
            Assert.IsNotNull(stateFlowAssembly.GetExportedTypes().FirstOrDefault(type =>
                type == typeof(IStateFlowTrace)));
            Assert.IsNotNull(stateFlowAssembly.GetExportedTypes().FirstOrDefault(type =>
                type == typeof(StateFlowTraceEntry)));
            Assert.IsNotNull(stateFlowAssembly.GetExportedTypes().FirstOrDefault(type =>
                type == typeof(ContextFrameReadView)));

            Type arenaType = typeof(ContextFrameArena);
            Assert.IsNull(arenaType.GetProperty("HasAvailableCapacity"));
            Assert.IsNull(arenaType.GetProperty("IsDisposed"));
            Assert.IsNotNull(arenaType.GetProperty("Previous"));
            Assert.IsNull(arenaType.GetMethod("TryValidateRestore"));
            MethodInfo validateRestore = arenaType.GetMethod("TryValidateRestore",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsTrue(validateRestore?.IsAssembly);
            Assert.IsNotNull(arenaType.GetMethod("Dispose"));
        }

        [Test]
        public void StateFlowExposesIntentReadsAndKeepsRuntimeLifecycleInternal()
        {
            Assembly stateFlowAssembly = typeof(ContextFrame).Assembly;
            Type reducerFactory = RequireExportedType(stateFlowAssembly, "IIntentReducerFactory`2");
            Type runtimeType = typeof(IntentFrameRuntime);
            Type layoutType = typeof(IntentFrameLayout);
            _ = RequireExportedType(stateFlowAssembly, nameof(IIntentFrame));
            Type projectionCodec = stateFlowAssembly.GetType(
                "CoCoFlow.StateGraph.ContextProjectionCodec",
                false);

            Assert.IsTrue(reducerFactory.IsInterface);
            Assert.IsFalse(runtimeType.IsVisible);
            Assert.IsFalse(layoutType.IsVisible);
            Assert.IsNotNull(projectionCodec, "The exact-layout Codec spike should remain available internally.");
            Assert.IsFalse(projectionCodec.IsPublic, "The Pre2 Codec spike is not a durable wire contract.");
        }

        [Test]
        public void Pre14NonCoreTypesUseModulePrefixesAndRetireNumberedBatchName()
        {
            PackageInfo packageInfo =
                PackageInfo.FindForAssembly(typeof(StateLogic).Assembly);
            Assert.IsNotNull(packageInfo);

            string[] roots =
            {
                "Runtime/Input",
                "Runtime/Localization"
            };
            var forbiddenPublicPrefix = new Regex(
                @"\bpublic\s+(?:(?:sealed|readonly|static)\s+)*(?:class|struct|interface|enum)\s+(CoCo\w+)",
                RegexOptions.Compiled);

            foreach (string root in roots)
            {
                string absoluteRoot = Path.Combine(
                    packageInfo.resolvedPath,
                    root);
                foreach (string path in Directory.GetFiles(
                             absoluteRoot,
                             "*.cs",
                             SearchOption.AllDirectories))
                {
                    string source = File.ReadAllText(path);
                    Match match = forbiddenPublicPrefix.Match(source);
                    Assert.IsFalse(
                        match.Success,
                        $"{root} exports Core-prefixed type {match.Groups[1].Value} in {path}.");
                    StringAssert.DoesNotContain(
                        "InputCommandBatch8",
                        source,
                        path);
                    StringAssert.DoesNotContain(
                        "CoCoProjectScaffold",
                        source,
                        path);
                }
            }
        }

        #endregion

        #region Internal Logic

        private static readonly string[] ForbiddenStateSurfaceTokens =
        {
            "EventBus",
            "EventAgent",
            "Envelope",
            "EventRouter",
            "Mailbox",
            "EventInbox",
            "EventOutbox",
            "Operator"
        };

        private static AssemblyDefinition ReadAssemblyDefinition(string packagePath, string relativePath)
        {
            string asmdefPath = Path.Combine(packagePath, relativePath);
            Assert.IsTrue(File.Exists(asmdefPath), asmdefPath);
            var definition = JsonUtility.FromJson<AssemblyDefinition>(File.ReadAllText(asmdefPath));
            Assert.IsNotNull(definition);
            Assert.IsNotNull(definition.references);
            return definition;
        }

        private static Type RequireExportedType(Assembly assembly, string typeName)
        {
            Type type = assembly.GetExportedTypes().SingleOrDefault(candidate => candidate.Name == typeName);
            Assert.IsNotNull(type, $"{assembly.GetName().Name} must export {typeName}.");
            return type;
        }

        private static void AssertAssemblyExposesNoUnityObjects(Assembly assembly)
        {
            foreach (Type type in assembly.GetExportedTypes())
            {
                Assert.IsFalse(
                    typeof(UnityEngine.Object).IsAssignableFrom(type),
                    type.FullName);
                foreach (Type surfaceType in GetPublicSurfaceTypes(type))
                {
                    Assert.IsFalse(
                        ContainsUnityObject(surfaceType),
                        $"{type.FullName} exposes Unity type {surfaceType}.");
                }
            }
        }

        private static void AssertPublicSurfaceHasNoForbiddenTransport(Type type)
        {
            foreach (Type surfaceType in GetPublicSurfaceTypes(type).Append(type))
            {
                string name = surfaceType.FullName ?? surfaceType.Name;
                foreach (string token in ForbiddenStateSurfaceTokens)
                {
                    Assert.IsFalse(
                        name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0,
                        $"{type.FullName} exposes forbidden transport type {name}.");
                }
            }
        }

        private static IEnumerable<Type> GetPublicSurfaceTypes(Type type)
        {
            const BindingFlags flags = BindingFlags.Public |
                                       BindingFlags.Instance |
                                       BindingFlags.Static |
                                       BindingFlags.DeclaredOnly;
            foreach (FieldInfo field in type.GetFields(flags))
            {
                yield return field.FieldType;
            }

            foreach (PropertyInfo property in type.GetProperties(flags))
            {
                yield return property.PropertyType;
                foreach (ParameterInfo parameter in property.GetIndexParameters())
                {
                    yield return parameter.ParameterType;
                }
            }

            foreach (EventInfo eventInfo in type.GetEvents(flags))
            {
                yield return eventInfo.EventHandlerType;
            }

            foreach (ConstructorInfo constructor in type.GetConstructors(flags))
            {
                foreach (ParameterInfo parameter in constructor.GetParameters())
                {
                    yield return parameter.ParameterType;
                }
            }

            foreach (MethodInfo method in type.GetMethods(flags))
            {
                yield return method.ReturnType;
                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    yield return parameter.ParameterType;
                }

                foreach (Type genericArgument in method.GetGenericArguments())
                {
                    foreach (Type constraint in genericArgument.GetGenericParameterConstraints())
                    {
                        yield return constraint;
                    }
                }
            }
        }

        private static bool ContainsUnityObject(Type type)
        {
            if (type == null)
            {
                return false;
            }

            if (type.IsByRef || type.IsPointer || type.IsArray)
            {
                return ContainsUnityObject(type.GetElementType());
            }

            if (typeof(UnityEngine.Object).IsAssignableFrom(type))
            {
                return true;
            }

            return type.IsGenericType && type.GetGenericArguments().Any(ContainsUnityObject);
        }

        [Serializable]
        private sealed class AssemblyDefinition
        {
            public string name;
            public string rootNamespace;
            public string[] includePlatforms;
            public string[] references;
            public bool allowUnsafeCode;
            public bool overrideReferences;
            public string[] precompiledReferences;
            public bool noEngineReferences;
        }

        #endregion
    }
}
