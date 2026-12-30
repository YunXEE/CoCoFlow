using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CoCoFlow.Core;
using CoCoFlow.StateGraph;
using CoCoFlow.Camera;
using CoCoFlow.Locomotion;
using CoCoFlow.Tests.GameplayBinding;
using NUnit.Framework;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

// 在场景中验证 Host 如何绑定玩法声明、采样输入并执行请求，覆盖战斗以及相机与移动共用一步的情形。
namespace CoCoFlow.Tests.StateGraph
{
    internal sealed partial class BuiltInObserver : CameraOperation, ILocomotionOperation
    {
        private void Execute(float deltaTime) { }
    }

    public sealed class DeclarativeGameplayPlayModeTests
    {

        #region Public API

        [SetUp]
        public void Setup() => HostProjectBindings.ResetForTests();

        [UnityTearDown]
        public IEnumerator Teardown()
        {
            foreach (Object instance in _objects) Object.Destroy(instance);
            _objects.Clear();
            yield return null;
            HostProjectBindings.ResetForTests();
        }

        [UnityTest]
        public IEnumerator EnemyAndDamageUseTheStandardHost()
        {
            Install();
            var host = CreateHost<EnemyLogic>("P001.Enemy");
            var enemy = host.gameObject.AddComponent<EnemyIntent>();
            var damage = host.gameObject.AddComponent<DamageOperator>();
            var observer = host.gameObject.AddComponent<DamageObserver>();
            EnemyLogic.Ledger = DamageOperator.Ledger;
            Set(host, "intentSources", new MonoBehaviour[] { enemy });
            Set(host, "operators", new MonoBehaviour[] { damage, observer });
            Set(host, "eventOutboxCapacity", 98);
            Set(host, "temporalHistoryCapacity", 4);
            Set(host, "operatorRecovery", new[] { new HostOperatorRecovery { component = damage, temporal = true } });
            yield return null;
            Assert.IsTrue(host.TryStart(out var diagnostic), diagnostic.Message);

            var service = new GameplayCoreService();
            CoCoServices.Register(service);
            var started = new List<int>();
            var directed = new List<CombatContactEvent>();
            var injected = new List<string>();
            var events = new CoCoEventAgent();
            events.Subscribe((in EnemyInjected input) => injected.Add(input.Target));
            events.Subscribe((in AttackStarted value) => started.Add(value.Window));
            events.Subscribe((in CombatContactEvent packet) => directed.Add(packet));
            try
            {
                CoCoEventBus.Publish(new Interaction { PlayerId = 8, Window = 99 });
                CoCoEventBus.Publish(new Interaction { PlayerId = 7, Window = 23 });
                Assert.IsTrue(host.TryStep(.05, out diagnostic), diagnostic.Message);
                Assert.That(EnemyLogic.DirectService, Is.SameAs(service));
                Assert.That(EnemyLogic.HelperService, Is.SameAs(service));
                Assert.AreEqual("Sentinel-42", EnemyLogic.Target);
                Assert.AreEqual(23, damage.LastWindow);
                Assert.AreEqual(24, damage.LastPulse);
                Assert.AreEqual(23, ((IDamageWindowSection)observer).Window);
                Assert.AreEqual(24, ((DamageSections.IDamagePulseSection)observer).Window);
                Assert.AreEqual(0, damage.PreviousLedger);
                Assert.AreEqual(0, EnemyLogic.PreviousLedger);
                CollectionAssert.AreEqual(new[] { 23 }, started);
                Assert.AreEqual(1, directed.Count);
                Assert.AreEqual(23, directed[0].Window);

                CoCoEventBus.Publish(new Interaction { PlayerId = 7, Window = 51 });
                Assert.IsTrue(host.TryStep(.05, out diagnostic), diagnostic.Message);
                Assert.AreEqual(23, damage.PreviousLedger);
                Assert.AreEqual(23, EnemyLogic.PreviousLedger);
                Assert.AreEqual(23, EnemyLogic.LastContact);
                Assert.IsTrue(host.TryBeginTemporalPreview(out diagnostic), diagnostic.Message);
                Assert.IsTrue(host.TryPreviewTemporal(1, out diagnostic), diagnostic.Message);
                Assert.IsTrue(host.TryConfirmTemporalRestore(out diagnostic), diagnostic.Message);
                Assert.IsTrue(host.CurrentContext.Layout.TryResolveSlot(DamageOperator.Ledger, out StateSlot<int> ledger));
                Assert.AreEqual(23, host.CurrentContext.Read(ledger));
                Assert.AreEqual(23, damage.RestoredLedger);

                damage.Reject = true;
                CoCoEventBus.Publish(new Interaction { PlayerId = 7, Window = 87 });
                Assert.IsFalse(host.TryStep(.05, out _));
                Assert.AreEqual(23, EnemyLogic.PreviousLedger);
                Assert.AreEqual(23, damage.PreviousLedger);
                Assert.AreEqual(23, host.CurrentContext.Read(ledger));
                CollectionAssert.AreEqual(new[] { 23, 51 }, started);
                Assert.AreEqual(2, directed.Count);
                CollectionAssert.AreEqual(new[] { "Sentinel-42", "Sentinel-42" }, injected);
            }
            finally {
                CoCoServices.Unregister(service); events.UnsubscribeAll(); }
        }

        [UnityTest]
        public IEnumerator CameraAndLocomotionUseTheSameHostStepAndOnlyApplyRequestedOutputs()
        {
            CameraProbeLogic.RequestShot = false;
            Install();
            var host = CreateHost<CameraProbeLogic>("P001.Camera");
            host.transform.position = new Vector3(14, 8, 3);
            host.gameObject.AddComponent<UnityEngine.Camera>();
            var brain = host.gameObject.AddComponent<CinemachineBrain>();
            var director = host.gameObject.AddComponent<CameraDirector>();
            Set(director, "brain", brain);
            var source = host.gameObject.AddComponent<CameraIntent>();
            Set(source, "director", director);
            Set(host, "intentSources", new MonoBehaviour[] { source });
            var cameraOperator = host.gameObject.AddComponent<CameraOperator>();
            Set(cameraOperator, "director", director);
            host.gameObject.AddComponent<CharacterController>();
            var movement = host.gameObject.AddComponent<LocomotionOperator>();
            Set(host, "operators", new MonoBehaviour[] { cameraOperator, movement });

            var child = new GameObject("Shot rig");
            child.transform.SetParent(host.transform, false);
            var rig = child.AddComponent<CameraRig>();
            var camera = child.AddComponent<CinemachineCamera>();
            Set(rig, "cameras", new List<CameraRigCameraEntry> { new CameraRigCameraEntry("Follow", camera) });
            Set(rig, "currentModeId", "Follow");
            rig.SetPriority(8);
            director.RegisterRig(rig);
            var rigMap = AddNumericMapping(director, "rigMappings");
            Set(rigMap, "rigId", 1);
            Set(rigMap, "rig", rig);
            var cameraMap = AddNumericMapping(rigMap, "cameras");
            Set(cameraMap, "cameraId", 2);
            Set(cameraMap, "modeId", "Follow");
            yield return null;
            Assert.IsTrue(host.TryStart(out var diagnostic), diagnostic.Message);
            Assert.IsTrue(host.TryStep(.05, out diagnostic), diagnostic.Message);
            Assert.AreEqual(14f, CameraProbeLogic.Sample.PositionX);
            Assert.That(CameraProbeLogic.Sample.PositionY, Is.EqualTo(8f).Within(0.01f));
            Assert.AreEqual(8, rig.Priority);
            float z = host.transform.position.z;
            CameraProbeLogic.RequestShot = true;
            Assert.IsTrue(host.TryStep(.05, out diagnostic), diagnostic.Message);
            Assert.AreEqual(20, rig.Priority);
            Assert.Greater(host.transform.position.z, z);
            rig.SetPriority(37);
            z = host.transform.position.z;
            CameraProbeLogic.RequestShot = false;
            Assert.IsTrue(host.TryStep(.05, out diagnostic), diagnostic.Message);
            Assert.AreEqual(37, rig.Priority);
            Assert.That(host.transform.position.z, Is.EqualTo(z).Within(0.001f));
        }

        [Test]
        public void InitializedListMemorySurvivesStartup()
        {
            Install();
            var host = CreateHost<ListMemoryLogic>("P003.ListMemory");
            Assert.IsTrue(host.TryStart(out var d), $"{d.Code} {d.Message}");
            Assert.IsTrue(host.TryStep(.1, out d), d.Message);
            CollectionAssert.AreEqual(new[] { 7 }, ListMemoryLogic.InitialIds);
            Assert.IsEmpty(ListMemoryLogic.InitialEmpty);
        }

        [Test]
        public void GeneratedInputPreservesSnapshotProperty()
        {
            var root = new GameObject(nameof(EnemyIntent));
            _objects.Add(root);
            var enemy = root.AddComponent<EnemyIntent>();
            IIntentFrameSource<EnemyIntentData> source = enemy;
            enemy.Axis = 7;
            Assert.IsTrue(source.TrySample(default, out var first));
            enemy.Axis = null;
            Assert.IsTrue(source.TrySample(default, out var second));
            Assert.AreEqual("7", first.Snapshot);
            Assert.IsNull(second.Snapshot);
            Assert.AreEqual("7", ((IIntentSnapshot<EnemyIntentData>)second).Snapshot(first).Snapshot);
        }

        [Test]
        public void GeneratedInputResetsValueBeforeEverySample()
        {
            var root = new GameObject(nameof(EnemyIntent));
            _objects.Add(root);
            var enemy = root.AddComponent<EnemyIntent>();
            IIntentFrameSource<EnemyIntentData> source = enemy;
            enemy.Axis = 5;
            Assert.IsTrue(source.TrySample(default, out var first));
            enemy.Axis = null;
            Assert.IsTrue(source.TrySample(default, out var second));
            Assert.AreEqual(5, first.value);
            Assert.IsNull(second.value);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void GeneratedConsumerUsesBuiltInOperationIdentity(bool camera)
        {
            IOperator observer = new BuiltInObserver();
            var requirements = observer.Descriptor.Requires;
            var type = camera ? typeof(CameraOperation) : typeof(ILocomotionOperation);
            var expected = camera ? CamContractIds.OperationId : LocoContractIds.OperationId;
            Assert.AreEqual(expected, requirements.Single(r => r.OperationType == type).OperationId);
        }

        [Test]
        public void GeneratedAndBuiltInConsumersShareOneCatalogEntry()
        {
            var assemblies = new[] { typeof(EnemyLogic).Assembly, typeof(DamageOperator).Assembly,
                typeof(LocomotionOperator).Assembly, typeof(CameraOperator).Assembly };
            var expected = HostBindingProvider.Build(assemblies).Catalog.Fingerprint;
            var withObserver = new List<Assembly>(assemblies) { typeof(BuiltInObserver).Assembly };
            Assert.AreEqual(expected, HostBindingProvider.Build(withObserver).Catalog.Fingerprint);
            withObserver.Reverse();
            Assert.AreEqual(expected, HostBindingProvider.Build(withObserver).Catalog.Fingerprint);
        }

        [Test]
        public void StandardBindingDiscoversCameraOperatorWithoutExplicitAssembly()
        {
            var gameplay = typeof(CameraProbeLogic).Assembly;
            var damage = typeof(DamageOperator).Assembly;
            var locomotion = typeof(LocomotionOperator).Assembly;
            var explicitCamera = HostBindingProvider.Build(new[]
                { gameplay, damage, locomotion, typeof(CameraOperator).Assembly });
            var discovered = HostBindingProvider.Build(new[] { gameplay, damage });
            Assert.That(HostBindingProvider.IsProjectAssembly("CoCoFlow.Gameplay"), Is.True);
            Assert.That(HostBindingProvider.IsProjectAssembly(locomotion.GetName().Name), Is.False);
            Assert.That(locomotion, Is.SameAs(typeof(CameraOperator).Assembly));

            Assert.AreEqual(explicitCamera.Catalog.Fingerprint, discovered.Catalog.Fingerprint);
        }



        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(false, false)]
        public void SameGraphAcceptsEitherSourceAndEitherOperator(bool patrol, bool preview)
        {
            Install();
            var host = CreateHost<SampleLogic>("P003.Sample");
            var root = host.gameObject;
            var input = patrol ? (MonoBehaviour)root.AddComponent<PatrolIntent>() : root.AddComponent<SampleIntent>();
            if (input is PatrolIntent p)
            {
                p.Actor = "青禾";
                p.Height = 5;
                p.Amount = .6f;
                p.Targets = new List<int> { 7 };
            }
            var reader = preview ? (MonoBehaviour)root.AddComponent<PreviewOperator>() : root.AddComponent<SampleOperator>();
            Set(host, "intentSources", new[] { input });
            Set(host, "operators", new[] { reader });
            var events = new CoCoEventAgent();
            int count = 0;
            events.Subscribe((in SampleEvent _) => count++);
            try
            {
                Assert.IsTrue(host.TryStart(out var d), d.Message);
                Assert.IsTrue(host.TryStep(.1, out d), d.Message);
                var output = (SampleOperation)reader;
                Assert.AreEqual(7, output.Events[0].TargetId);
                Assert.AreEqual("青禾 出手", output.Message);
                Assert.AreEqual(300, output.Speed);
                Assert.AreEqual(5, output.TargetY);
                Assert.AreEqual(preview ? 0 : 1, count);
                Assert.AreEqual(preview ? 0 : 5, root.transform.position.y, .001f);
            }
            finally { events.UnsubscribeAll(); }
        }

        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(false, false)]
        public void SourcesMergeByFieldAndEachReaderOwnsItsList(bool patrolFirst, bool previewFirst)
        {
            Install();
            var host = CreateHost<SampleLogic>("P003.Sample");
            var root = host.gameObject;
            var manual = root.AddComponent<SampleIntent>();
            var patrol = root.AddComponent<PatrolIntent>();
            var move = root.AddComponent<SampleOperator>();
            var preview = root.AddComponent<PreviewOperator>();
            preview.Mutate = true;
            Set(host, "intentSources", patrolFirst ? new MonoBehaviour[] { patrol, manual } : new MonoBehaviour[] { manual, patrol });
            Set(host, "operators", previewFirst ? new MonoBehaviour[] { preview, move } : new MonoBehaviour[] { move, preview });
            Assert.IsTrue(host.TryStart(out var d), d.Message);
            Assert.IsTrue(host.TryStep(.1, out d), d.Message);
            foreach (var reader in new SampleOperation[] { move, preview })
            {
                CollectionAssert.AreEqual(patrolFirst ? new[] { 9, 7 } : new[] { 7 }, reader.Events.ConvertAll(hit => hit.TargetId));
                Assert.AreEqual("青禾 出手", reader.Message);
                Assert.AreEqual(5, reader.TargetY);
                Assert.AreEqual(patrolFirst ? 0 : 300, reader.Speed);
            }
            Assert.IsEmpty(preview.Events[0].Tags);
            CollectionAssert.AreEqual(new[] { "火", "", "火" }, move.Events[0].Tags);
            patrol.Targets.Clear();
            manual.Targets = null;
            manual.Actor = "";
            Assert.IsTrue(host.TryStep(.1, out d), d.Message);
            Assert.IsEmpty(move.Events);
            Assert.AreEqual("", move.Message);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ParallelHostsKeepTheirOwnMutableInputs(bool parallel)
        {
            Install();
            var first = CreateHost<SampleLogic>("P003.Sample");
            var second = CreateHost<SampleLogic>("P003.Sample");
            var a = Start(first, "青禾", 7);
            var b = Start(second, "白露", 9);
            Advance(1);
            long probe = GC.GetAllocatedBytesForCurrentThread();
            var control = new byte[4096];
            probe = GC.GetAllocatedBytesForCurrentThread() - probe;
            GC.KeepAlive(control);
            long heap = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 2; i <= 97; i++) Advance(i);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            timer.Stop();
            long heapDelta = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() - heap;
            Debug.Log($"P003 managed 2 hosts 96 ticks parallel={parallel} mainBytes={allocated} " +
                $"control4096={probe} monoUsedDelta={heapDelta} ms={timer.Elapsed.TotalMilliseconds:F2}");
            Assert.AreEqual(97, a.Calls);
            Assert.AreEqual(97, b.Calls);
            Assert.AreEqual("青禾 出手", a.Message);
            Assert.AreEqual("白露 出手", b.Message);
            Assert.AreEqual(7, a.Events[0].TargetId);
            Assert.AreEqual(9, b.Events[0].TargetId);
            a.Events[0].Tags.Clear();
            Assert.AreEqual("白露", b.Events[0].Tags[0]);
            Advance(98);
            Assert.AreEqual("青禾", a.Events[0].Tags[0]);

            PreviewOperator Start(StateGraphHost host, string name, int target)
            {
                var input = host.gameObject.AddComponent<SampleIntent>();
                input.Actor = name;
                input.Targets[0] = target;
                input.Damage = new SampleEvent { Skill = name, Tags = new List<string> { name } };
                var preview = host.gameObject.AddComponent<PreviewOperator>();
                if (parallel) Set(host, "driver", StateGraphDriver.ExperimentalParallelUpdate);
                Set(host, "intentSources", new MonoBehaviour[] { input });
                Set(host, "operators", new MonoBehaviour[] { preview });
                Assert.IsTrue(host.TryStart(out var d), d.Message);
                return preview;
            }

            void Advance(int frame)
            {
                if (parallel)
                {
                    first.TryAutomaticStep(.1, frame);
                    second.TryAutomaticStep(.1, frame);
                }
                else if (!first.TryStep(.1, out var error) || !second.TryStep(.1, out error))
                    Assert.Fail(error.Message);
            }
        }

        [Test]
        public void VariableDataSurvivesThreeStepsRollbackAndPersistenceWithoutReplayingEvents()
        {
            Install();
            var hit = new SampleEvent
            {
                Skill = "青禾=出手" + new string('风', 1024), Damage = 100,
                Tags = new List<string> { "火", "", "火" },
                SourcePosition = new Unity.Mathematics.float3(1, 2, 3)
            };
            var config = new FieldConfig();
            config.Set(nameof(SampleLogic.DefaultHit), hit);
            var host = CreateHost<SampleLogic>("P003.Sample", config);
            var input = host.gameObject.AddComponent<SampleIntent>();
            input.Targets.Add(9);
            var move = host.gameObject.AddComponent<SampleOperator>();
            Set(host, "intentSources", new MonoBehaviour[] { input });
            Set(host, "operators", new MonoBehaviour[] { move });
            Set(host, "temporalHistoryCapacity", 4);
            Set(host, "operatorRecovery", new[] { new HostOperatorRecovery { component = move, temporal = true, persistence = true } });
            var deliveries = new List<SampleEvent>();
            var events = new CoCoEventAgent();
            events.Subscribe((in SampleEvent value) => deliveries.Add(value));
            try
            {
                Assert.IsTrue(host.TryStart(out var d), d.Message);
                Step(0, 5);
                CollectionAssert.AreEqual(new[] { 7, 9 }, deliveries.ConvertAll(e => e.TargetId));
                Check(deliveries[1]);
                Assert.IsTrue(host.TryCapturePersistencePayload(out byte[] save, out d), d.Message);
                deliveries[1].Tags.Clear();
                input.Damage = hit;
                input.Height = 8;
                input.Amount = 1;
                Step(.3f, 8);
                Check(move.Latest);
                Check(SampleLogic.PriorDelivery.Value);
                Check(SampleLogic.PriorHit.Value);
                Check(move.Events[1]);
                hit.Tags.Clear();
                move.Events[1].Tags.Clear();
                input.Targets = null;
                input.Height = 2;
                input.Amount = 0;
                Step(.8f, 2);
                Assert.AreEqual(default(SampleEvent), move.Latest);
                Assert.IsNull(move.Events);
                Check(SampleLogic.PriorHit.Value);
                Assert.IsTrue(host.TryBeginTemporalPreview(out d), d.Message);
                Assert.IsTrue(host.TryPreviewTemporal(2, out d), d.Message);
                Assert.IsTrue(host.TryConfirmTemporalRestore(out d), d.Message);
                Check(move.Restored.Value);
                move.Restored.Value.Tags.Clear();
                var truncated = new byte[save.Length - 1];
                Array.Copy(save, truncated, truncated.Length);
                var revision = host.CurrentContext.Revision;
                Assert.IsFalse(host.TryApplyPersistencePayload(truncated, out _));
                Assert.AreEqual(revision, host.CurrentContext.Revision);
                Assert.IsTrue(host.TryApplyPersistencePayload(save, out d), d.Message);
                Check(move.Restored.Value);
                input.Height = input.Amount = null;
                input.Actor = null;
                Step(.3f, 5);
                Check(SampleLogic.PriorHit.Value);
                Assert.IsNull(move.Speed);
                Assert.IsNull(move.Message);
                Step(.6f, 5);
                Assert.AreEqual(4, deliveries.Count);
            }
            finally { events.UnsubscribeAll(); }

            void Step(float x, float y)
            {
                Assert.IsTrue(host.TryStep(.1, out var d), d.Message);
                Assert.AreEqual(x, host.transform.position.x, .001f);
                Assert.AreEqual(y, host.transform.position.y, .001f);
            }

            void Check(SampleEvent copy)
            {
                Assert.AreEqual(hit.Skill, copy.Skill);
                Assert.IsNull(copy.Scale);
                Assert.AreEqual(9, copy.TargetId);
                Assert.AreEqual(hit.SourcePosition, copy.SourcePosition);
                CollectionAssert.AreEqual(new[] { "火", "", "火" }, copy.Tags);
            }
        }

        [UnityTest]
        public IEnumerator MissingSourceNamesThePayloadAndTwoOrderedSourcesAreAllowed()
        {
            Install();
            var host = CreateHost<EnemyLogic>("P001.Enemy");
            var damage = host.gameObject.AddComponent<DamageOperator>();
            Set(host, "operators", new MonoBehaviour[] { damage });
            yield return null;
            Assert.IsFalse(host.TryStart(out var diagnostic));
            StringAssert.Contains(nameof(EnemyIntentData), diagnostic.Message);

            var first = host.gameObject.AddComponent<EnemyIntent>();
            var other = new GameObject("Conflicting enemy input");
            other.transform.SetParent(host.transform);
            var second = other.AddComponent<EnemyIntent>();
            Set(host, "intentSources", new MonoBehaviour[] { first, second });
            Assert.IsTrue(host.TryStart(out diagnostic), diagnostic.Message);
        }

        #endregion

        #region Internal Logic

        private readonly List<Object> _objects = new List<Object>();

        private static void Install()
        {
            var provider = HostBindingProvider.Build(new[] { typeof(EnemyLogic).Assembly, typeof(DamageOperator).Assembly,
                typeof(CameraOperator).Assembly, typeof(LocomotionOperator).Assembly });
            Assert.IsTrue(HostProjectBindings.TryInstall(provider, out var diagnostic), diagnostic.Message);
        }

        private StateGraphHost CreateHost<T>(string stateName, StateConfig config = null) where T : StateLogic
        {
            StandardDescriptors.TryCreate(typeof(T), stateName, out var descriptor);
            var asset = ScriptableObject.CreateInstance<StateGraphAsset>();
            _objects.Add(asset);
            asset.EnsureAssetIdentity(Guid.NewGuid().ToString("N"));
            var stateId = new SerializedId128(11, 12);
            var layer = new StateGraphLayerRecord(new SerializedId128(21, 22), "Base") { InitialStateId = stateId };
            layer.States.Add(new StateGraphStateRecord(stateId, default, stateName,
                new SerializedId128(descriptor.High, descriptor.Low), config ?? new EmptyStateConfig()));
            asset.Layers.Add(layer);
            var root = new GameObject(stateName);
            _objects.Add(root);
            var host = root.AddComponent<StateGraphHost>();
            Set(host, "stateGraphAsset", asset);
            Set(host, "autoStart", false);
            Set(host, "driver", StateGraphDriver.Manual);
            return host;
        }

        private static object AddNumericMapping(object owner, string fieldName)
        {
            var field = owner.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var type = field.FieldType.GetElementType();
            var mapping = Activator.CreateInstance(type, true);
            var values = Array.CreateInstance(type, 1);
            values.SetValue(mapping, 0);
            field.SetValue(owner, values);
            return mapping;
        }

        private static void Set(object instance, string field, object value) =>
            instance.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(instance, value);

        #endregion
    }
}
