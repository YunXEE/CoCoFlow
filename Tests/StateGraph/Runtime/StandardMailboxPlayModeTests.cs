using System.Threading;
using UnityEngine.TestTools;
using System;
using System.Collections.Generic;
using System.Linq;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using CoCoFlow.Tests.Runtime.StateGraphHost.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class MailboxTestAdapter : MonoBehaviour,
        IEventInboxAdapter<MailboxDamage>, IEventInboxAdapter<MailboxHeal>
    {
        public bool Accept(in MailboxDamage payload) => payload.Target == GetComponent<StateGraphHost>().GraphInstanceId;
        public bool Accept(in MailboxHeal payload) => true;
    }

    public sealed partial class StandardBindingPlayModeTests
    {
        #region Public API

        [SetUp]
        public void ResetMailboxProbe()
        {
            MailboxProbeLogic.Tick = null;
            MailboxProbeLogic.Enter = MailboxProbeLogic.Exit = null;
            MailboxPlainLogic.Tick = null;
            MailboxProbeLogic.IgnoreDamage = false;
            MailboxAnyLogic.Tick = null;
        }

        [TearDown]
        public void ReleaseMailboxSubscriptions()
        {
            _mailboxAgent.UnsubscribeAll();
            foreach (var gameObject in _objects.OfType<GameObject>())
                if (gameObject != null && gameObject.TryGetComponent<StateGraphHost>(out var host))
                    host.TryStop(out _);
            ResetMailboxProbe();
        }

        [Test]
        public void TraceRetainsAllRequestedCandidatesInsideTheSweptWindow()
        {
            var host = CreateMailboxHost(configure: layer =>
            {
                var type = typeof(MailboxPlainLogic);
                StandardDescriptors.TryCreate(type, type.Name, out var id);
                for (int i = 1; i <= 4; i++)
                {
                    var target = new SerializedId128(2, (ulong)i + 1);
                    layer.States.Add(new StateGraphStateRecord(target, default, "Target" + i,
                        new SerializedId128(id.High, id.Low), new EmptyStateConfig()));
                    layer.Transitions.Add(new StateGraphTransitionRecord(new SerializedId128(3, (ulong)i),
                        layer.InitialStateId, target, i)
                    {
                        WindowMode = TransitionWindowMode.LocalSeconds,
                        WindowStartInclusive = i == 2 ? 0.5 : 0,
                        WindowEndExclusive = i == 3 ? 0.25 : 1
                    });
                }
            });
            Assert.IsTrue(host.TryStep(0.25, out _));
            MailboxProbeLogic.Tick = (_, context) =>
            {
                foreach (var edge in context.OutgoingTransitions)
                    if (edge.Priority != 4) context.RequestTransition(edge);
            };
            Assert.IsTrue(host.TryStep(0.25, out _));
            var trace = new StateFlowTraceEntry[32];
            var edges = trace.Take(host.Trace.CopyLatestTo(trace)).Where(x => x.Kind == StateFlowTraceKind.Transition);
            CollectionAssert.AreEquivalent(new ulong[] { 1, 2 }, edges.Where(x =>
                x.TransitionRole == StateFlowTransitionRole.Candidate).Select(x => x.TransitionId.Low));
            Assert.AreEqual(2UL, edges.Single(x => x.TransitionRole == StateFlowTransitionRole.Winner).TransitionId.Low);
            Assert.IsTrue(host.TryStep(0.25, out _));
            Assert.AreEqual(3UL, host.ActivePaths[0].ActiveLeaf.Low);
        }

        [TestCase(2, 2, false, false, false, 76)]
        [TestCase(2, 2, true, false, false, 100)]
        [TestCase(3, 3, false, true, false, 76)]
        [TestCase(3, 3, true, true, false, 100)]
        [TestCase(3, 3, false, false, false, 100)]
        [TestCase(3, 3, true, false, false, 100)]
        [TestCase(3, 4, false, false, false, 76)]
        [TestCase(3, 3, false, false, true, 100)]
        public void DamageIsVisibleAtNextUnsealedTick(int source, int target, bool reverse, bool fallback,
            bool cancel, int tenth)
        {
            if (fallback) StateGraphHostBatchPlayModeTests.InstallWorkers(3);
            var a = CreateMailboxHost(driver: (StateGraphDriver)source, history: 4);
            var b = CreateMailboxHost(driver: (StateGraphDriver)target, history: 4);
            var sender = a.GraphInstanceId;
            var receiver = b.GraphInstanceId;
            int main = Thread.CurrentThread.ManagedThreadId, sendingThread = 0;
            MailboxProbeLogic.Tick = (_, context) =>
            {
                if (context.TickFrame.Tick.Value != 10 ||
                    context.PreviousContext.Header.Identity.GraphInstanceId != sender) return;
                sendingThread = Thread.CurrentThread.ManagedThreadId;
                context.Outbox.Publish(new MailboxDamage(receiver, 30));
                if (cancel) throw new InvalidOperationException("Discard damage");
            };
            for (int tick = 1; tick <= 11; tick++)
            {
                Advance(reverse ? b : a);
                Advance(reverse ? a : b);
                Assert.AreEqual((ulong)tick, b.CurrentContext.Header.TickFrame.Tick.Value);
                float hp = ReadMailboxAnyRecord<(float, byte)>(b, typeof(MailboxProbeLogic), 1).State.Item1;
                Assert.AreEqual(tick < 10 || cancel ? 100 : tick == 10 ? tenth : 76, hp);
                void Advance(StateGraphHost host)
                {
                    if (host.Driver == StateGraphDriver.Manual) Assert.IsTrue(host.TryStep(0.1, out _));
                    else host.TryAutomaticStep(0.1, tick);
                }
            }
            Assert.AreEqual(source == 2 || fallback, sendingThread == main);
            Assert.AreEqual(cancel, a.Fault.IsFaulted);
            Assert.AreEqual(cancel ? 9UL : 11UL, a.CurrentContext.Revision.Value);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void DestroyDuringPublicationDiscardsOnlyTheUncommittedPeer()
        {
            var a = CreateMailboxHost(driver: StateGraphDriver.ExperimentalParallelUpdate);
            var b = CreateMailboxHost(driver: StateGraphDriver.ExperimentalParallelUpdate);
            var c = CreateMailboxHost(driver: StateGraphDriver.ExperimentalParallelUpdate);
            var ids = new List<int>();
            a.TryAutomaticStep(0.1, 1);
            var damage = new MailboxDamage(c.GraphInstanceId, 30);
            CoCoEventBus.Publish(ref damage);
            bool denied = false;
            MailboxProbeLogic.Tick = (_, context) => context.Outbox.Publish(new MailboxNotice
                { Value = (int)context.PreviousContext.Header.Identity.GraphInstanceId.Value });
            _mailboxAgent.Subscribe((ref MailboxNotice notice) =>
            {
                ids.Add(notice.Value);
                if (ids.Count != 1) return;
                denied = !b.TryStop(out _);
                UnityEngine.Object.DestroyImmediate(b.gameObject);
            });
            c.TryAutomaticStep(0.1, 2);
            Assert.IsTrue(denied);
            Assert.AreEqual(RuntimeLifecycleState.Disposed, b.Lifecycle);
            CollectionAssert.AreEqual(new[] { (int)a.GraphInstanceId.Value, (int)c.GraphInstanceId.Value }, ids);
            Assert.AreEqual(76, ReadMailboxAnyRecord<(float, byte)>(c, typeof(MailboxProbeLogic), 1).State.Item1);
            a.TryAutomaticStep(0.1, 3);
            Assert.AreEqual(3UL, c.CurrentContext.Revision.Value);
        }

        [TestCase(1)]
        [TestCase(10)]
        [TestCase(100)]
        public void MailboxRoutesMultipleEventsAndAdaptersWithoutDuplicates(int count)
        {
            var hosts = Enumerable.Range(0, count).Select(_ => CreateMailboxHost()).ToArray();
            var health = new List<float>();
            MailboxProbeLogic.Tick = (logic, _) => health.Add(logic.Health);
            var damage = new MailboxDamage(hosts[0].GraphInstanceId, 30f);
            CoCoEventBus.Publish(ref damage);
            foreach (var host in hosts) Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(76f, health[0]);
            Assert.That(health.Skip(1), Is.All.EqualTo(100f));
            health.Clear();
            var heal = new MailboxHeal(10f);
            CoCoEventBus.Publish(ref heal);
            foreach (var host in hosts) Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(86f, health[0]);
        }

        [Test]
        public void MailboxFreezesLateMailAndInvalidatesViewsWithoutAccumulatingIgnoredMail()
        {
            var host = CreateMailboxHost();
            var health = new List<float>();
            StateEventBatch<MailboxDamage> saved = default;
            var damage = new MailboxDamage(host.GraphInstanceId, 30f);
            MailboxProbeLogic.Tick = (logic, context) =>
            {
                health.Add(logic.Health);
                Assert.IsFalse(context.Inbox.TryGetBatch<MailboxNotice>(out _));
                Assert.IsTrue(context.Inbox.TryGetBatch(out saved));
                if (health.Count == 1)
                {
                    var late = new MailboxDamage(host.GraphInstanceId, 30f);
                    CoCoEventBus.Publish(ref late);
                    Assert.AreEqual(1, saved.Count);
                }
            };
            CoCoEventBus.Publish(ref damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.IsFalse(saved.IsValid);
            Assert.IsFalse(saved.TryRead(0, out _));
            Assert.IsTrue(host.TryStep(0.1, out _));
            MailboxProbeLogic.IgnoreDamage = true;
            CoCoEventBus.Publish(ref damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            MailboxProbeLogic.IgnoreDamage = false;
            Assert.IsTrue(host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(new[] { 76f, 52f, 52f, 52f }, health);
        }

        [TestCase(false, 1, false)]
        [TestCase(true, 1, false)]
        [TestCase(false, 0, false)]
        [TestCase(true, 2, true)]
        public void MailboxPublishSnapshotsUnregisteredTypesAndOnlyPublishesAfterCommit(bool fail, int capacity, bool any)
        {
            var host = CreateMailboxHost(adapters: false, outboxCapacity: capacity, any: any);
            if (any) MailboxAnyLogic.Tick = () => throw new InvalidOperationException("Cancel AnyState Tick");
            var received = new List<int>();
            _mailboxAgent.Subscribe((ref MailboxNotice mail) =>
            {
                Assert.IsTrue(host.CurrentContext.IsAlive);
                received.Add(mail.Value);
            });
            StateEventOutboxWriter saved = default;
            MailboxProbeLogic.Tick = (_, context) =>
            {
                saved = context.Outbox;
                var mail = new MailboxNotice { Value = 7 };
                saved.Publish(in mail);
                mail.Value = 99;
                Assert.IsEmpty(received);
                if (fail && !any) throw new InvalidOperationException("Cancel candidate Tick");
            };
            Assert.AreEqual(!fail && capacity != 0, host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(!fail && capacity != 0 ? new[] { 7 } : Array.Empty<int>(), received);
            Assert.Throws<InvalidOperationException>(() => saved.Publish(new MailboxNotice()));
            if (any) Assert.IsFalse(host.CurrentContext.IsAlive);
            if (fail || capacity == 0) return;
            _mailboxAgent.UnsubscribeAll();
            MailboxProbeLogic.Tick = (_, context) => context.Outbox.Publish(new MailboxNotice());
            for (int i = 0; i < 100; i++) host.TryStep(0.1, out _);
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool stepped = true;
            for (int i = 0; i < 10000; i++) stepped &= host.TryStep(0.1, out _);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.IsTrue(stepped);
            Assert.AreEqual(0, allocated, "Warmed-up delayed Publish must not allocate per Tick.");
        }

        [Test]
        public void AnyStateStandardBindingsKeepIndependentMemoryAndRestoreBothLayers()
        {
            var host = CreateMailboxHost(transition: true, twoLayers: true, history: 4, any: true);
            var received = new List<int>();
            _mailboxAgent.Subscribe((ref MailboxNotice mail) => received.Add(mail.Value));
            var damage = new MailboxDamage(host.GraphInstanceId, 1f);
            CoCoEventBus.Publish(ref damage);
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
            var first = ReadMailboxAnyRecord<ValueTuple<int, byte>>(host, typeof(MailboxAnyLogic), 100);
            var second = ReadMailboxAnyRecord<int>(host, typeof(MailboxStatelessAnyLogic), 101);
            Assert.AreEqual(2UL, first.ActivationId.Value);
            Assert.AreEqual(4UL, second.ActivationId.Value);
            Assert.IsFalse(first.IsOnActivePath || first.EnterPending || second.IsOnActivePath || second.EnterPending);
            Assert.AreEqual(12, first.State.Item1);
            var initialLeaf = host.ActivePaths[0].ActiveLeaf;
            MailboxProbeLogic.Tick = (_, context) =>
            {
                if (context.StateId == initialLeaf) context.TryRequestTransitionTo<MailboxPlainLogic>();
            };
            Assert.IsTrue(host.TryStep(0.1, out diagnostic), diagnostic.Message);
            Assert.AreNotEqual(initialLeaf, host.ActivePaths[0].ActiveLeaf);
            Assert.AreEqual(first.ActivationId,
                ReadMailboxAnyRecord<ValueTuple<int, byte>>(host, typeof(MailboxAnyLogic), 100).ActivationId);
            Assert.IsTrue(host.TryBeginTemporalPreview(out diagnostic), diagnostic.Message);
            Assert.IsTrue(host.TryPreviewTemporal(1, out diagnostic), diagnostic.Message);
            Assert.IsTrue(host.TryConfirmTemporalRestore(out diagnostic), diagnostic.Message);
            Assert.AreEqual(initialLeaf, host.ActivePaths[0].ActiveLeaf);
            Assert.AreEqual(12,
                ReadMailboxAnyRecord<ValueTuple<int, byte>>(host, typeof(MailboxAnyLogic), 100).State.Item1);
            Assert.IsTrue(host.TryStep(0.1, out diagnostic), diagnostic.Message);
            CollectionAssert.AreEqual(new[] { 12, 15, 15 }, received);
            Assert.AreEqual(second.ActivationId,
                ReadMailboxAnyRecord<int>(host, typeof(MailboxStatelessAnyLogic), 101).ActivationId);
        }

#if UNITY_EDITOR
        [Test]
        public void Released0410MailboxRunsBeforeAndAfterSavingWithCurrentAssemblies()
        {
            const string folder = "Assets/__P002ReleasedMailbox";
            const string path = folder + "/Mailbox.asset";
            const string fixture = "Packages/com.yunxee.cocoflow/Tests/StateGraph/Runtime/Legacy/Released0410Mailbox.asset.bytes";
            UnityEditor.AssetDatabase.CreateFolder("Assets", "__P002ReleasedMailbox");
            try
            {
                var bytes = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(fixture).bytes;
                System.IO.File.WriteAllBytes(path, bytes);
                System.IO.File.WriteAllText(path + ".meta", "fileFormatVersion: 2\nguid: 5bc4ff4a71ed34d7a91be41c151d9371\n");
                UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<StateGraphAsset>(path);
                var provider = HostBindingProvider.Build(new[] { typeof(MailboxProbeLogic).Assembly });
                Assert.IsTrue(HostProjectBindings.TryInstall(provider, out var diagnostic), diagnostic.Message);
                Run(asset);
                UnityEditor.EditorUtility.SetDirty(asset);
                UnityEditor.AssetDatabase.SaveAssetIfDirty(asset);
                Resources.UnloadAsset(asset);
                UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                Run(UnityEditor.AssetDatabase.LoadAssetAtPath<StateGraphAsset>(path));
            }
            finally
            {
                UnityEditor.AssetDatabase.DeleteAsset(folder);
            }

            void Run(StateGraphAsset graph)
            {
                Assert.IsFalse(UnityEditor.SerializationUtility.HasManagedReferencesWithMissingTypes(graph));
                var layer = graph.Layers.Single();
                Assert.IsInstanceOf<FieldConfig>(layer.States[0].Config);
                Assert.IsInstanceOf<EmptyStateConfig>(layer.States[1].Config);
                var edge = layer.Transitions.Single();
                Assert.AreEqual(layer.InitialStateId, edge.SourceStateId);
                Assert.AreEqual(layer.States[1].StateId, edge.TargetStateId);
                Assert.AreEqual(1, edge.Priority);
                Assert.AreEqual(0.75d, edge.WindowStartInclusive);
                Assert.AreEqual(1d, edge.WindowEndExclusive);
                var go = new GameObject("Released Mailbox");
                _objects.Add(go);
                var host = go.AddComponent<StateGraphHost>();
                SetField(host, "autoStart", false);
                SetField(host, "driver", StateGraphDriver.Manual);
                SetField(host, "stateGraphAsset", graph);
                Assert.IsTrue(host.TryStart(out var diagnostic), diagnostic.Message);
                var initial = host.ActivePaths[0].ActiveLeaf;
                MailboxProbeLogic.Tick = null;
                Assert.IsTrue(host.TryStep(0.1, out diagnostic), diagnostic.Message);
                Assert.AreEqual(initial, host.ActivePaths[0].ActiveLeaf);
                MailboxProbeLogic.Tick = (_, context) => Assert.IsTrue(context.TryRequestTransitionTo<MailboxPlainLogic>());
                Assert.IsTrue(host.TryStep(0.1, out diagnostic), diagnostic.Message);
                Assert.AreEqual(edge.TargetStateId.High, host.ActivePaths[0].ActiveLeaf.High);
                Assert.AreEqual(edge.TargetStateId.Low, host.ActivePaths[0].ActiveLeaf.Low);
                Assert.IsTrue(host.TryStop(out diagnostic), diagnostic.Message);
            }
        }
#endif
        [TestCase(false)]
        [TestCase(true)]
        public void MailboxStateLogicRequestsTransitionOnlyWhenReady(bool plain)
        {
            var host = CreateMailboxHost(plain: plain, transition: true);
            var initial = host.ActivePaths[0].ActiveLeaf;
            Assert.IsTrue(host.TryStep(0.1, out _));
            bool ready = false;
            if (plain) MailboxPlainLogic.Tick = context =>
            {
                if (ready) context.TryRequestTransitionTo<MailboxProbeLogic>();
            };
            else MailboxProbeLogic.Tick = (_, context) =>
            {
                if (ready) context.TryRequestTransitionTo<MailboxPlainLogic>();
            };
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(initial, host.ActivePaths[0].ActiveLeaf);
            ready = true;
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreNotEqual(initial, host.ActivePaths[0].ActiveLeaf);
        }

        [Test]
        public void MailboxReadersInDifferentStatesDoNotConsumeEachOthersBatch()
        {
            var host = CreateMailboxHost(twoLayers: true);
            var health = new List<float>();
            MailboxProbeLogic.Tick = (logic, _) => health.Add(logic.Health);
            var damage = new MailboxDamage(host.GraphInstanceId, 30f);
            CoCoEventBus.Publish(ref damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(new[] { 76f, 76f }, health);
        }

        [Test]
        public void MailboxPublishesEnterUpdateExitInOrderAfterCommit()
        {
            var host = CreateMailboxHost(transition: true);
            var received = new List<int>();
            _mailboxAgent.Subscribe((ref MailboxNotice mail) => received.Add(mail.Value));
            MailboxProbeLogic.Enter = context => context.Outbox.Publish(new MailboxNotice { Value = 1 });
            MailboxProbeLogic.Tick = (_, context) =>
            {
                context.Outbox.Publish(new MailboxNotice { Value = 2 });
                context.TryRequestTransitionTo<MailboxPlainLogic>();
            };
            MailboxProbeLogic.Exit = context => context.Outbox.Publish(new MailboxNotice { Value = 3 });
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, received);
        }

        [Test]
        public void MailboxOverflowDropsExcessMailWithoutFaultingHost()
        {
            var host = CreateMailboxHost();
            var damage = new MailboxDamage(host.GraphInstanceId, 1f);
            for (int i = 0; i < 33; i++) CoCoEventBus.Publish(ref damage);
            MailboxProbeLogic.Tick = (logic, _) => Assert.That(logic.Health, Is.EqualTo(74.4f).Within(0.001f));
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
        }

        [TestCase(0)]
        [TestCase(2)]
        public void MailboxStopRestartAndSuspendClearPreviousInput(int history)
        {
            var host = CreateMailboxHost(history: history);
            var health = new List<float>();
            MailboxProbeLogic.Tick = (logic, _) => health.Add(logic.Health);
            var damage = new MailboxDamage(host.GraphInstanceId, 30f);
            for (int i = 0; i < 2; i++) Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.IsTrue(history == 0 ? host.TrySuspend(out _) : host.TryBeginTemporalPreview(out _));
            for (int i = 0; i < 33; i++) CoCoEventBus.Publish(ref damage);
            Assert.IsTrue(history == 0 ? host.TryResume(out _) : host.TryCancelTemporalPreview(out _));
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.IsTrue(host.TryStop(out _));
            Assert.IsTrue(host.TryStart(out _));
            damage = new MailboxDamage(host.GraphInstanceId, 30f);
            CoCoEventBus.Publish(ref damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(new[] { 100f, 100f, 100f, 76f }, health);
        }

        #endregion

        #region Internal Logic

        private readonly CoCoEventAgent _mailboxAgent = new CoCoEventAgent();

        private StateGraphHost CreateMailboxHost(bool plain = false, bool adapters = true,
            bool transition = false, int outboxCapacity = 32, bool twoLayers = false, int history = 0,
            bool any = false, Action<StateGraphLayerRecord> configure = null,
            StateGraphDriver driver = StateGraphDriver.Manual)
        {
            var provider = HostProjectBindings.Provider;
            if (provider == null)
            {
                provider = HostBindingProvider.Build(new[] { typeof(MailboxProbeLogic).Assembly });
                Assert.IsTrue(HostProjectBindings.TryInstall(provider, out var install), install.Message);
            }
            var asset = ScriptableObject.CreateInstance<StateGraphAsset>();
            _objects.Add(asset);
            asset.EnsureAssetIdentity(Guid.NewGuid().ToString("N"));
            var layer = new StateGraphLayerRecord(new SerializedId128(1, 1), "Mailbox");
            for (int index = 0; index < (transition ? 2 : 1); index++)
            {
                bool isPlain = index == 0 ? plain : !plain;
                var type = isPlain ? typeof(MailboxPlainLogic) : typeof(MailboxProbeLogic);
                StandardDescriptors.TryCreate(type, type.Name, out var id);
                StateConfig config = isPlain ? new EmptyStateConfig() : new FieldConfig();
                layer.States.Add(new StateGraphStateRecord(new SerializedId128(2, (ulong)index + 1),
                    default, type.Name, new SerializedId128(id.High, id.Low), config));
            }
            layer.InitialStateId = layer.States[0].StateId;
            if (transition)
            {
                var edge = new StateGraphTransitionRecord(new SerializedId128(3, 1),
                    layer.States[0].StateId, layer.States[1].StateId, 1)
                {
                    WindowMode = TransitionWindowMode.ActionProgress,
                    WindowStartInclusive = 0.75, WindowEndExclusive = 1.0
                };
                layer.Transitions.Add(edge);
            }
            configure?.Invoke(layer);
            asset.Layers.Add(layer);
            if (twoLayers)
            {
                var sibling = new StateGraphLayerRecord(new SerializedId128(1, 2), "Sibling");
                var state = layer.States[0];
                sibling.InitialStateId = new SerializedId128(2, 99);
                sibling.States.Add(new StateGraphStateRecord(sibling.InitialStateId, default,
                    "Observer", state.StateDescriptorId, new FieldConfig()));
                asset.Layers.Add(sibling);
            }
            if (any)
                for (int index = 0; index < asset.Layers.Count; index++)
                {
                    var type = index == 0 ? typeof(MailboxAnyLogic) : typeof(MailboxStatelessAnyLogic);
                    StandardDescriptors.TryCreate(type, type.Name, out var descriptor);
                    StateConfig config = index == 0 ? new FieldConfig() : new EmptyStateConfig();
                    if (config is FieldConfig fields) fields.Set(nameof(MailboxAnyLogic.Increment), 3);
                    asset.Layers[index].AnyState = new StateGraphStateRecord(
                        new SerializedId128(2, (ulong)index + 100), default, type.Name,
                        new SerializedId128(descriptor.High, descriptor.Low), config);
                }
            var gameObject = new GameObject("Mailbox E2E");
            _objects.Add(gameObject);
            var host = gameObject.AddComponent<StateGraphHost>();
            SetField(host, "autoStart", false);
            SetField(host, "driver", driver);
            SetField(host, "stateGraphAsset", asset);
            if (configure != null) SetField(host, "traceCapacity", 32);
            SetField(host, "eventOutboxCapacity", outboxCapacity);
            SetField(host, "temporalHistoryCapacity", history);
            if (adapters) SetField(host, "eventAdapters", new MonoBehaviour[]
                { gameObject.AddComponent<MailboxTestAdapter>(), gameObject.AddComponent<MailboxTestAdapter>() });
            Assert.IsTrue(host.TryStart(out var start), start.Message);
            return host;
        }

        private static GraphStateRecord<TState> ReadMailboxAnyRecord<TState>(
            StateGraphHost host, Type logicType, ulong stateLow) where TState : unmanaged
        {
            StandardDescriptors.TryCreate(logicType, $"State:{2UL:x16}{stateLow:x16}", out var descriptor);
            Assert.IsTrue(host.CurrentContext.Layout.TryResolveSlot(StandardGraphState.SlotFor(descriptor),
                out StateSlot<GraphStateRecord<TState>> slot));
            return host.CurrentContext.Read(slot);
        }

        #endregion

    }
}
