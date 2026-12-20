using System;
using System.IO;
using System.Linq;
using System.Reflection;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Editor.StateGraph;
using NUnit.Framework;
using UnityEditor.Compilation;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class StateGraphDependencyClosureValidationTests
    {

        #region Public API

        [Test]
        public void UnityLocomotionContractSystemReferencesAreAccepted()
        {
            var assembly = CompilationPipeline.GetAssemblies(AssembliesType.Player)
                .Single(item => item.name == "CoCoFlow.Runtime.Locomotion.Contracts");
            var nodes = Capture(assembly);
            Assert.IsEmpty(nodes[0].PrecompiledReferences,
                "Unity's own BCL reference packs must not be treated as custom DLLs.");
        }

        [TestCase("Microsoft.Bcl.AsyncInterfaces")]
        [TestCase("Microsoft.Extensions.DependencyInjection.Abstractions")]
        public void ProjectDllWithBundledBclNameStillFailsClosed(string name)
        {
            var assembly = new UnityEditor.Compilation.Assembly(
                "CoCoFlow.Runtime.Locomotion.Contracts", string.Empty,
                Array.Empty<string>(), Array.Empty<string>(), Array.Empty<UnityEditor.Compilation.Assembly>(),
                new[] { Path.Combine(Path.GetTempPath(), "CoCoFlow-ProjectDll", name + ".dll") }, default);
            var nodes = Capture(assembly);
            CollectionAssert.AreEqual(new[] { name }, nodes[0].PrecompiledReferences);
            Assert.AreEqual(1, StateGraphAuthoringDependencyClosureValidator.Validate(
                new[] { assembly.name }, nodes).Length);
        }

        [Test]
        public void MathematicsValuesAreAllowedWithoutOpeningOtherUnityAssemblies()
        {
            var references = new[] { "Unity.Mathematics", "Unity.Mathematics.Editor" };
            AssertDiagnosticMessages(Validate(new[] { "Author" }, Node("Author", references: references)),
                "Graph author dependency closure Author -> Unity.Mathematics.Editor references a forbidden framework boundary.");
        }

        [Test]
        public void DirectForbiddenDependencyReportsTheCompletePath()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", references: new[] { "CoCoFlow.Runtime.StateGraph" }));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> CoCoFlow.Runtime.StateGraph " +
                "references a forbidden framework boundary.");
        }

        [Test]
        public void TransitiveForbiddenDependencyReportsEveryPathSegment()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Helper", references: new[]
                {
                    "CoCoFlow.Runtime.StateGraph"
                }),
                Node("Author", references: new[] { "Helper" }));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> Helper -> " +
                "CoCoFlow.Runtime.StateGraph " +
                "references a forbidden framework boundary.");
        }

        [Test]
        public void SharedTransitiveViolationReportsEachDistinctCompletePath()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", references: new[] { "Helper.B", "Helper.A" }),
                Node("Helper.A", references: new[] { "Shared" }),
                Node("Helper.B", references: new[] { "Shared" }),
                Node("Shared", references: new[] { "CoCoFlow.Runtime.StateGraph" }));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> Helper.A -> Shared -> " +
                "CoCoFlow.Runtime.StateGraph references a forbidden framework boundary.",
                "Graph author dependency closure Author -> Helper.B -> Shared -> " +
                "CoCoFlow.Runtime.StateGraph references a forbidden framework boundary.");
        }

        [Test]
        public void CyclicSafeClosureTerminatesWithoutDiagnostics()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", references: new[] { "Helper" }),
                Node("Helper", references: new[] { "Author" }));

            Assert.IsEmpty(diagnostics);
        }

        [Test]
        public void NoEngineReferencesFalseIsRejected()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", noEngineReferences: false));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author must set noEngineReferences:true.");
        }

        [Test]
        public void AssemblyWithoutAsmdefFailsClosed()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", hasAssemblyDefinition: false));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author does not have an asmdef and cannot prove " +
                "noEngineReferences.");
        }

        [Test]
        public void UnresolvedCustomDependencyFailsClosed()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", references: new[] { "Missing.Helper" }));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> Missing.Helper cannot be resolved to a " +
                "Player asmdef.");
        }

        [Test]
        public void CustomAndForbiddenPrecompiledDependenciesFailClosed()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node(
                    "Author",
                    precompiledReferences: new[]
                    {
                        "UnityEngine.CoreModule",
                        "Vendor.CustomRuntime"
                    }));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> UnityEngine.CoreModule " +
                "references a forbidden precompiled assembly.",
                "Graph author dependency closure Author -> Vendor.CustomRuntime " +
                "references an unverifiable custom precompiled assembly.");
        }

        [Test]
        public void SystemPrefixedCustomAsmdefCannotBypassClosureValidation()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", references: new[] { "SystemGameplay" }),
                Node("SystemGameplay", noEngineReferences: false));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> SystemGameplay must set " +
                "noEngineReferences:true.");
        }

        [Test]
        public void SystemPrefixedCustomPrecompiledDependencyFailsClosed()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", precompiledReferences: new[] { "SystemGameplay" }));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> SystemGameplay references an " +
                "unverifiable custom precompiled assembly.");
        }

        [Test]
        public void SystemIdentityCustomPrecompiledDependencyCannotSpoofFrameworkProvenance()
        {
            CoCoDiagnostic[] diagnostics = Validate(
                new[] { "Author" },
                Node("Author", precompiledReferences: new[] { "System.Core" }));

            AssertDiagnosticMessages(
                diagnostics,
                "Graph author dependency closure Author -> System.Core references an " +
                "unverifiable custom precompiled assembly.");
        }

        [Test]
        public void DiagnosticsAreCanonicalAcrossRootAndNodeInputOrder()
        {
            var authorA = Node("Author.A", references: new[] { "Missing.A" });
            var authorZ = Node("Author.Z", references: new[] { "Missing.Z" });

            CoCoDiagnostic[] forward = Validate(
                new[] { "Author.Z", "Author.A", "Author.A" },
                authorZ,
                authorA);
            CoCoDiagnostic[] reverse = Validate(
                new[] { "Author.A", "Author.Z" },
                authorA,
                authorZ);

            string[] expected =
            {
                "Graph author dependency closure Author.A -> Missing.A cannot be resolved to a " +
                "Player asmdef.",
                "Graph author dependency closure Author.Z -> Missing.Z cannot be resolved to a " +
                "Player asmdef."
            };
            AssertDiagnosticMessages(forward, expected);
            AssertDiagnosticMessages(reverse, expected);
        }

        [Test]
        public void NullCatalogProducesAClosedFailureDiagnostic()
        {
            CoCoDiagnostic[] diagnostics =
                StateGraphAuthoringDependencyClosureValidator.Validate(
                    null,
                    Array.Empty<UnityEditor.Compilation.Assembly>());

            AssertDiagnosticMessages(
                diagnostics,
                "A frozen Graph Descriptor Catalog is required for dependency closure validation.");
        }

        #endregion

        #region Internal Logic

        private static StateGraphAssemblyGraphNode[] Capture(UnityEditor.Compilation.Assembly assembly) =>
            (StateGraphAssemblyGraphNode[])typeof(StateGraphAuthoringDependencyClosureValidator)
                .GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { new[] { assembly } });

        private static CoCoDiagnostic[] Validate(
            string[] roots,
            params StateGraphAssemblyGraphNode[] nodes) =>
            StateGraphAuthoringDependencyClosureValidator.Validate(roots, nodes);

        private static StateGraphAssemblyGraphNode Node(
            string name,
            bool hasAssemblyDefinition = true,
            bool noEngineReferences = true,
            string[] references = null,
            string[] precompiledReferences = null) =>
            new StateGraphAssemblyGraphNode(
                name,
                hasAssemblyDefinition,
                noEngineReferences,
                references,
                precompiledReferences);

        private static void AssertDiagnosticMessages(
            CoCoDiagnostic[] diagnostics,
            params string[] expectedMessages)
        {
            Assert.AreEqual(expectedMessages.Length, diagnostics.Length);
            for (int index = 0; index < diagnostics.Length; index++)
            {
                Assert.AreEqual(CoCoDiagnosticDomain.State, diagnostics[index].Domain);
                Assert.AreEqual(
                    CoCoDiagnosticCode.InvalidAuthoringDependency,
                    diagnostics[index].Code);
                Assert.IsTrue(diagnostics[index].IsError);
                Assert.AreEqual(expectedMessages[index], diagnostics[index].Message);
            }
        }

        #endregion
    }
}
