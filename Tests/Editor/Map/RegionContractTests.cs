using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CoCoFlow.Runtime.Modules.Map.Tests
{
    public sealed class RegionContractTests
    {
        private const string ColdStartFixtureScenePath =
            "Packages/com.yunxee.cocoflow/Tests/Runtime/Map/" +
            "Fixtures/WildernessColdStartChunk.unity";

        [Test]
        public void BuiltInCatalogResolvesAttachmentConfigurationsByTypeAndMode()
        {
            var catalog = new RegionParticipantCatalog();
            Assert.IsTrue(RegionBuiltInParticipants.TryRegisterAll(catalog, out var diagnostic),
                diagnostic.Message);

            Check<RegionAnimatorParticipantConfig>(
                RegionAnimatorParticipant.TypeId, RegionAnimatorParticipant.ModeId);
            Check<RegionParticleParticipantConfig>(
                RegionParticleParticipant.TypeId, RegionParticleParticipant.ModeId);
            Check<RegionRendererParticipantConfig>(
                RegionRendererParticipant.TypeId, RegionRendererParticipant.ModeId);
            Check<RegionBehaviourParticipantConfig>(
                RegionBehaviourParticipant.TypeId, RegionBehaviourParticipant.ModeId);

            void Check<T>(RegionParticipantTypeId type, RegionParticipantModeId mode)
            {
                Assert.IsTrue(catalog.TryGetRegistration(type, mode, out var registration),
                    typeof(T).Name);
                Assert.AreEqual(typeof(T), registration.ConfigurationType);
            }
        }

        [Test]
        public void ProfileAndTierIdsAreStableValueObjects()
        {
            Assert.IsTrue(
                RegionProfileId.TryCreate(
                    "0123456789abcdef0123456789abcdef",
                    out RegionProfileId profileId));
            Assert.AreEqual(
                "0123456789abcdef0123456789abcdef",
                profileId.Value);
            Assert.AreEqual(RegionTierId.Off, RegionTierId.Off);
            Assert.AreEqual(
                "full",
                RegionTierId.Full.Value);
            Assert.IsTrue(
                RegionTierId.TryCreate(
                    "project.cinematic",
                    out RegionTierId customTier));
            Assert.IsTrue(customTier.IsValid);
        }

        [Test]
        public void CapabilityIdAllowsNamespacedExtensionsAndReservesCoCoFlow()
        {
            Assert.IsTrue(RegionCapabilityId.TryCreate(
                "project.weather.simulated",
                out RegionCapabilityId custom));
            Assert.AreEqual("project.weather.simulated", custom.Value);
            Assert.IsFalse(custom.IsStandard);

            Assert.IsTrue(RegionCapabilityId.TryCreate(
                RegionCapabilityId.Full.Value,
                out RegionCapabilityId full));
            Assert.AreEqual(RegionCapabilityId.Full, full);
            Assert.IsTrue(full.IsStandard);

            Assert.IsFalse(RegionCapabilityId.TryCreate(
                "cocoflow.project-private",
                out _));
            Assert.IsFalse(RegionCapabilityId.TryCreate(
                "not-namespaced",
                out _));
        }

        [Test]
        public void CapabilitySetSupportsCustomInsertionAndStrictSuperset()
        {
            Assert.IsTrue(RegionCapabilityId.TryCreate(
                "project.weather.visible",
                out RegionCapabilityId custom));
            Assert.IsTrue(RegionCapabilitySet.TryCreate(
                new[] { RegionCapabilityId.Represented },
                out RegionCapabilitySet represented));
            Assert.IsTrue(RegionCapabilitySet.TryCreate(
                new[]
                {
                    RegionCapabilityId.Represented,
                    custom
                },
                out RegionCapabilitySet extended));
            Assert.IsTrue(extended.IsStrictSupersetOf(represented));
            Assert.IsTrue(extended.Contains(custom));
            Assert.AreEqual(2, represented.Union(extended).Count);
        }

        [Test]
        public void CoverageIsExactlyAllOrANonEmptyUniqueChunkSet()
        {
            Assert.IsTrue(RegionCoverage.All.IsValid);
            Assert.IsTrue(RegionCoverage.All.CoversAll);

            Assert.IsTrue(RegionChunkId.TryCreate(
                "wilderness/north-west",
                out RegionChunkId northWest));
            Assert.IsTrue(RegionCoverage.TryCreateChunks(
                new[] { northWest },
                out RegionCoverage explicitCoverage));
            Assert.AreEqual(RegionCoverageKind.Chunks, explicitCoverage.Kind);
            Assert.IsTrue(explicitCoverage.Contains(northWest));

            Assert.IsFalse(RegionCoverage.TryCreateChunks(
                System.Array.Empty<RegionChunkId>(),
                out _));
            Assert.IsFalse(RegionCoverage.TryCreateChunks(
                new[] { northWest, northWest },
                out _));
        }

        [Test]
        public void StableIdsNormalizeOnlyAtExplicitConstructionBoundary()
        {
            Assert.IsTrue(RegionId.TryCreate(
                " Wilderness.Main ",
                out RegionId regionId));
            Assert.AreEqual("wilderness.main", regionId.Value);
            Assert.IsTrue(regionId.IsValid);

            Assert.IsTrue(RegionParticipantModeId.TryCreate(
                "project.mode.low",
                out RegionParticipantModeId modeId));
            Assert.IsTrue(modeId.IsValid);
            Assert.IsFalse(RegionParticipantModeId.TryCreate(
                "mode",
                out _));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ColdStartRejectsActiveAndInactiveChildrenUnderAnchorRoot(
            bool childActive)
        {
            Scene previousActiveScene = SceneManager.GetActiveScene();
            Scene scene = EditorSceneManager.OpenScene(
                ColdStartFixtureScenePath,
                OpenSceneMode.Additive);

            try
            {
                RegionChunkAnchor[] anchors = scene.GetRootGameObjects()
                    .SelectMany(root =>
                        root.GetComponentsInChildren<RegionChunkAnchor>(true))
                    .ToArray();
                Assert.AreEqual(
                    1,
                    anchors.Length,
                    "The saved ColdStart fixture must contain one Anchor.");
                RegionChunkAnchor anchor = anchors[0];
                var child = new GameObject("Escaped Managed Content");
                child.transform.SetParent(anchor.transform, false);
                child.SetActive(childActive);

                Assert.IsFalse(anchor.TryValidateColdStart(
                    anchor.RegionId,
                    anchor.ChunkId,
                    out CoCoFlow.Runtime.Core.CoCoDiagnostic diagnostic));
                Assert.AreEqual(
                    CoCoFlow.Runtime.Core.CoCoDiagnosticCode
                        .RegionSceneContractViolation,
                    diagnostic.Code);
                StringAssert.Contains(
                    "cannot contain child GameObjects",
                    diagnostic.Message);
            }
            finally
            {
                if (previousActiveScene.IsValid() &&
                    previousActiveScene.isLoaded)
                {
                    SceneManager.SetActiveScene(previousActiveScene);
                }

                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }
    }
}
