using System.Threading;
using UnityEngine.TestTools;
using System;
using System.Collections.Generic;
using System.Linq;
using CoCoFlow.Core;
using CoCoFlow.StateGraph;
using CoCoFlow.Runtime.StateGraph;
using CoCoFlow.Tests.Runtime.StateGraphHost.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed partial class StandardBindingPlayModeTests
    {
        #region Public API

        [SetUp]
        public void ResetEventProbe()
        {
            EventProbeLogic.Tick = null;
            EventProbeLogic.Enter = EventProbeLogic.Exit = null;
            EventPlainLogic.Tick = null;
            EventProbeLogic.IgnoreDamage = false;
            EventProbeLogic.Notice = null;
            EventProbeLogic.Request = null;
            EventProbeLogic.Changed = null;
            EventAnyLogic.Tick = null;
        }

        [TearDown]
        public void ReleaseEventSubscriptions()
        {
            _eventAgent.UnsubscribeAll();
            foreach (var gameObject in _objects.OfType<GameObject>())
                if (gameObject != null && gameObject.TryGetComponent<StateGraphHost>(out var host))
                    host.TryStop(out _);
            ResetEventProbe();
        }

        [Test]
        public void TraceRetainsAllRequestedCandidatesInsideTheSweptWindow()
        {
            var host = CreateEventHost(configure: layer =>
            {
                var type = typeof(EventPlainLogic);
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
            EventProbeLogic.Tick = (_, context) =>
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
            var a = CreateEventHost(driver: (StateGraphDriver)source, history: 4);
            var b = CreateEventHost(driver: (StateGraphDriver)target, history: 4);
            var sender = a.GraphInstanceId;
            var recipient = b.GraphInstanceId;
            var addresses = new List<CoCoEventAddress>();
            _eventAgent.Subscribe((in ProbeNotice notice) => addresses.Add(CoCoEventBus.Sender.Value));
            int main = Thread.CurrentThread.ManagedThreadId, sendingThread = 0;
            EventProbeLogic.Tick = (_, context) =>
            {
                // 第一拍读取布局默认值，第二拍才有带实例身份的已提交前帧。
                if (context.TickFrame.Tick.Value == 2 && context.PreviousContext.Header.Identity.GraphInstanceId == recipient)
                    CoCoEventBus.Publish(new ProbeNotice());
                if (context.TickFrame.Tick.Value != 10 ||
                    context.PreviousContext.Header.Identity.GraphInstanceId != sender) return;
                sendingThread = Thread.CurrentThread.ManagedThreadId;
                CoCoEventBus.Publish(new ProbeDamage(24f), to: addresses[0]);
                if (cancel) throw new InvalidOperationException("Discard damage");
            };
            for (int tick = 1; tick <= 11; tick++)
            {
                Advance(reverse ? b : a);
                Advance(reverse ? a : b);
                if (tick == 2) Assert.AreEqual(1, addresses.Count);
                Assert.AreEqual((ulong)tick, b.CurrentContext.Header.TickFrame.Tick.Value);
                float hp = ReadEventAnyRecord<(float, byte)>(b, typeof(EventProbeLogic), 1).State.Item1;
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
            var a = CreateEventHost(driver: StateGraphDriver.ExperimentalParallelUpdate);
            var b = CreateEventHost(driver: StateGraphDriver.ExperimentalParallelUpdate);
            var c = CreateEventHost(driver: StateGraphDriver.ExperimentalParallelUpdate);
            var ids = new List<int>();
            a.TryAutomaticStep(0.1, 1);
            var damage = new ProbeDamage(24f);
            CoCoEventBus.Publish(damage);
            bool denied = false;
            EventProbeLogic.Tick = (_, context) => CoCoEventBus.Publish(new ProbeNotice
                { Value = (int)context.PreviousContext.Header.Identity.GraphInstanceId.Value });
            _eventAgent.Subscribe((in ProbeNotice notice) =>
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
            Assert.AreEqual(76, ReadEventAnyRecord<(float, byte)>(c, typeof(EventProbeLogic), 1).State.Item1);
            a.TryAutomaticStep(0.1, 3);
            Assert.AreEqual(3UL, c.CurrentContext.Revision.Value);
        }

        [TestCase(1)]
        [TestCase(10)]
        [TestCase(100)]
        public void TargetedDamageAndBroadcastHealReachOnlyMatchingHostsWithoutDuplicates(int count)
        {
            var hosts = Enumerable.Range(0, count).Select(_ => CreateEventHost()).ToArray();
            CoCoEventAddress? first = null;
            _eventAgent.Subscribe((in ProbeNotice _) => first = CoCoEventBus.Sender);
            EventProbeLogic.Tick = (_, _) => CoCoEventBus.Publish(new ProbeNotice());
            Assert.IsTrue(hosts[0].TryStep(0.1, out _));
            Assert.IsTrue(first.HasValue);
            var health = new List<float>();
            EventProbeLogic.Tick = (logic, _) => health.Add(logic.Health);
            CoCoEventBus.Publish(new ProbeDamage(24f), to: first.Value);
            foreach (var host in hosts) Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(76f, health[0]);
            Assert.That(health.Skip(1), Is.All.EqualTo(100f));
            health.Clear();
            var heal = new ProbeHeal(10f);
            CoCoEventBus.Publish(heal);
            foreach (var host in hosts) Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(86f, health[0]);
        }

        [Test]
        public void LatePublicationsWaitUntilNextTickAndIgnoredEventsDoNotAccumulate()
        {
            var host = CreateEventHost();
            var health = new List<float>();
            var damage = new ProbeDamage(24f);
            EventProbeLogic.Tick = (logic, context) =>
            {
                health.Add(logic.Health);
                if (health.Count == 1)
                {
                    var late = new ProbeDamage(24f);
                    CoCoEventBus.Publish(late);
                }
            };
            CoCoEventBus.Publish(damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.IsTrue(host.TryStep(0.1, out _));
            EventProbeLogic.IgnoreDamage = true;
            CoCoEventBus.Publish(damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            EventProbeLogic.IgnoreDamage = false;
            Assert.IsTrue(host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(new[] { 76f, 52f, 52f, 52f }, health);
        }

        [TestCase(false, 1, false)]
        [TestCase(true, 1, false)]
        [TestCase(false, 0, false)]
        [TestCase(true, 2, true)]
        public void EventPublishSnapshotsValuesAndOnlyPublishesAfterCommit(bool fail, int capacity, bool any)
        {
            var host = CreateEventHost(outboxCapacity: capacity, any: any);
            if (any) EventAnyLogic.Tick = () => throw new InvalidOperationException("Cancel AnyState Tick");
            var received = new List<int>();
            _eventAgent.Subscribe((in ProbeNotice mail) =>
            {
                Assert.IsTrue(host.CurrentContext.IsAlive);
                received.Add(mail.Value);
            });
            EventProbeLogic.Tick = (_, context) =>
            {
                var mail = new ProbeNotice { Value = 7 };
                CoCoEventBus.Publish(mail);
                mail.Value = 99;
                Assert.IsEmpty(received);
                if (fail && !any) throw new InvalidOperationException("Cancel candidate Tick");
            };
            Assert.AreEqual(!fail && capacity != 0, host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(!fail && capacity != 0 ? new[] { 7 } : Array.Empty<int>(), received);
            if (any) Assert.IsFalse(host.CurrentContext.IsAlive);
            if (fail || capacity == 0) return;
            _eventAgent.UnsubscribeAll();
            EventProbeLogic.Tick = (_, context) => CoCoEventBus.Publish(new ProbeNotice());
            for (int i = 0; i < 100; i++) host.TryStep(0.1, out _);
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool stepped = true;
            for (int i = 0; i < 10000; i++) stepped &= host.TryStep(0.1, out _);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.IsTrue(stepped);
            Assert.AreEqual(0, allocated, "Warmed-up delayed Publish must not allocate per Tick.");
        }

        [Test]
        public void MixedEventsKeepPublishOrderWhenAnOrdinaryListenerPublishesAgain()
        {
            var host = CreateEventHost();
            EventProbeLogic.Tick = (logic, _) => logic.Health = 10f;
            Assert.IsTrue(host.TryStep(0.1, out _));
            var health = new List<float>();
            EventProbeLogic.Changed = health.Add;
            EventProbeLogic.Tick = (logic, _) => Assert.AreEqual(5f, logic.Health);
            _eventAgent.Subscribe((in ProbeDamage damage) =>
            {
                if (damage.Amount == 20f) CoCoEventBus.Publish(new ProbeHeal(15));
            });
            CoCoEventBus.Publish(new ProbeDamage(20));
            CoCoEventBus.Publish(new ProbeDamage(10));
            Assert.IsEmpty(health);
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
            CollectionAssert.AreEqual(new[] { 0f, 15f, 5f }, health);
        }

        [Test]
        public void EachActiveStateReadsIsolatedDataAfterEnterAndBeforeUpdateWithoutExitReplay()
        {
            var host = CreateEventHost(twoLayers: true, transition: true);
            var payload = new ProbeRequest { Tags = new List<string> { "火", "", "火" }, Targets = new[] { 7, 9 } };
            var seen = new List<string>();
            int entered = 0, updated = 0, exited = 0;
            EventProbeLogic.Enter = _ => ++entered;
            EventProbeLogic.Exit = _ => ++exited;
            EventProbeLogic.Request = (_, value) =>
            {
                Assert.Greater(entered, seen.Count);
                seen.Add(string.Join(",", value.Tags) + "/" + string.Join(",", value.Targets));
                value.Tags.Clear();
                value.Targets[0] = 0;
            };
            EventProbeLogic.Tick = (_, context) =>
            {
                Assert.GreaterOrEqual(seen.Count, ++updated);
                if (context.StateId.Low == 1) context.TryRequestTransitionTo<EventPlainLogic>();
            };
            _eventAgent.Subscribe((in ProbeRequest value) =>
            {
                value.Tags.Clear();
                value.Targets[0] = 42;
            });
            CoCoEventBus.Publish(payload);
            Assert.AreEqual(3, payload.Tags.Count);
            Assert.AreEqual(7, payload.Targets[0]);
            payload.Tags.Clear();
            payload.Targets[0] = 5;
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
            Assert.AreEqual(2, entered);
            Assert.AreEqual(2, updated);
            Assert.AreEqual(1, exited);
            CollectionAssert.AreEqual(new[] { "火,,火/7,9", "火,,火/7,9" }, seen);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReverseRepliesReachTwoHostsAndTwoIdenticalListenersExactlyOnce(bool parallel)
        {
            var driver = parallel ? StateGraphDriver.ExperimentalParallelUpdate : StateGraphDriver.Manual;
            var a = CreateEventHost(driver: driver);
            var b = CreateEventHost(driver: driver);
            var addresses = new List<CoCoEventAddress>();
            int main = Thread.CurrentThread.ManagedThreadId, leaks = 0;
            var server = _eventAgent.Subscribe((in ProbeRequest _) =>
            {
                if (Thread.CurrentThread.ManagedThreadId != main) Interlocked.Increment(ref leaks);
                addresses.Add(CoCoEventBus.Sender.Value);
            });
            var left = new ReplyListener();
            var right = new ReplyListener();
            var observer = new ReplyListener();
            try
            {
                var first = CoCoEventBus.Subscribe(left);
                var second = CoCoEventBus.Subscribe(right);
                CoCoEventBus.Subscribe(observer);
                EventProbeLogic.Tick = (_, context) =>
                {
                    if (CoCoEventBus.Sender.HasValue) Interlocked.Increment(ref leaks);
                    if (context.TickFrame.Tick.Value == 1) Send();
                };
                void Send() => CoCoEventBus.Publish(new ProbeRequest(), to: server);
                EventProbeLogic.Notice = (logic, response) => logic.Health -= response.Value;
                StepBoth(1);
                CoCoEventBus.Publish(new ProbeRequest(), to: server, replyTo: first);
                CoCoEventBus.Publish(new ProbeRequest(), to: server, replyTo: second);
                Assert.AreEqual(4, addresses.Distinct().Count());
                for (int i = 3; i >= 0; --i)
                    CoCoEventBus.Publish(new ProbeNotice { Value = i + 1 }, to: addresses[i]);
                StepBoth(2);
                StepBoth(3);
                Assert.AreEqual(99f, ReadEventAnyRecord<(float, byte)>(a, typeof(EventProbeLogic), 1).State.Item1);
                Assert.AreEqual(98f, ReadEventAnyRecord<(float, byte)>(b, typeof(EventProbeLogic), 1).State.Item1);
                CollectionAssert.AreEqual(new[] { 3 }, left.Values);
                CollectionAssert.AreEqual(new[] { 4 }, right.Values);
                Assert.IsEmpty(observer.Values);
                Assert.Zero(leaks);
                Assert.IsNull(CoCoEventBus.Sender);
            }
            finally
            {
                CoCoEventBus.Unsubscribe(left);
                CoCoEventBus.Unsubscribe(right);
                CoCoEventBus.Unsubscribe(observer);
            }

            void StepBoth(int tick)
            {
                foreach (var host in new[] { a, b })
                {
                    if (parallel) host.TryAutomaticStep(0.1, tick);
                    else Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
                    Assert.AreEqual((ulong)tick, host.CurrentContext.Header.TickFrame.Tick.Value);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReplyFollowsCandidateCommitAndExpiredSubscriptionsNeverBecomeBroadcast(bool cancel)
        {
            var host = CreateEventHost();
            var caller = new ReplyListener();
            var observer = new ReplyListener();
            try
            {
                var address = CoCoEventBus.Subscribe(caller);
                CoCoEventBus.Subscribe(observer);
                EventProbeLogic.Request = (_, _) =>
                {
                    if (CoCoEventBus.Sender is { } sender)
                        CoCoEventBus.Publish(new ProbeNotice { Value = 7 }, to: sender);
                };
                EventProbeLogic.Tick = (_, _) =>
                {
                    Assert.IsNull(CoCoEventBus.Sender);
                    Assert.IsEmpty(caller.Values);
                    if (cancel) throw new InvalidOperationException("Discard reply");
                };
                CoCoEventBus.Publish(new ProbeRequest(), replyTo: address);
                CoCoEventBus.Unsubscribe(caller);
                CoCoEventBus.Publish(new ProbeRequest(), replyTo: CoCoEventBus.Subscribe(caller));
                Assert.AreEqual(!cancel, host.TryStep(0.1, out _));
                Assert.IsNull(CoCoEventBus.Sender);
                CollectionAssert.AreEqual(cancel ? Array.Empty<int>() : new[] { 7 }, caller.Values);
                Assert.IsEmpty(observer.Values);
            }
            finally
            {
                CoCoEventBus.Unsubscribe(caller);
                CoCoEventBus.Unsubscribe(observer);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OldHostAddressDoesNotSurviveRestartOrLoadingASave(bool load)
        {
            var host = CreateEventHost();
            var peer = CreateEventHost();
            var addresses = new List<CoCoEventAddress>();
            var server = _eventAgent.Subscribe((in ProbeRequest _) => addresses.Add(CoCoEventBus.Sender.Value));
            EventProbeLogic.Tick = (_, _) => CoCoEventBus.Publish(new ProbeRequest(), to: server);
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(1, addresses.Count);
            if (load)
            {
                Assert.IsTrue(host.TryCapturePersistencePayload(out var bytes, out var diagnostic), diagnostic.Message);
                Assert.IsTrue(host.TryApplyPersistencePayload(bytes, out diagnostic), diagnostic.Message);
            }
            else
            {
                Assert.IsTrue(host.TryStop(out _));
                Assert.IsTrue(host.TryStart(out _));
            }
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(2, addresses.Count);
            Assert.AreNotEqual(addresses[0], addresses[1]);
            EventProbeLogic.Tick = null;
            CoCoEventBus.Publish(new ProbeDamage(10), to: addresses[0]);
            CoCoEventBus.Publish(new ProbeDamage(20), to: addresses[1]);
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.IsTrue(peer.TryStep(0.1, out _));
            Assert.AreEqual(80f, ReadEventAnyRecord<(float, byte)>(host, typeof(EventProbeLogic), 1).State.Item1);
            Assert.AreEqual(100f, ReadEventAnyRecord<(float, byte)>(peer, typeof(EventProbeLogic), 1).State.Item1);
        }

        private sealed class ReplyListener : ICoCoEventListener<ProbeNotice>
        {
            internal readonly List<int> Values = new List<int>();
            public void OnEvent(in ProbeNotice value) => Values.Add(value.Value);
        }

        [Test]
        public void AnyStateStandardBindingsKeepIndependentMemoryAndRestoreBothLayers()
        {
            var host = CreateEventHost(transition: true, twoLayers: true, history: 4, any: true);
            var received = new List<int>();
            _eventAgent.Subscribe((in ProbeNotice mail) => received.Add(mail.Value));
            var damage = new ProbeDamage(1f);
            CoCoEventBus.Publish(damage);
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
            var first = ReadEventAnyRecord<ValueTuple<int, byte>>(host, typeof(EventAnyLogic), 100);
            var second = ReadEventAnyRecord<int>(host, typeof(EventStatelessAnyLogic), 101);
            Assert.AreEqual(2UL, first.ActivationId.Value);
            Assert.AreEqual(4UL, second.ActivationId.Value);
            Assert.IsFalse(first.IsOnActivePath || first.EnterPending || second.IsOnActivePath || second.EnterPending);
            Assert.AreEqual(12, first.State.Item1);
            var initialLeaf = host.ActivePaths[0].ActiveLeaf;
            EventProbeLogic.Tick = (_, context) =>
            {
                if (context.StateId == initialLeaf) context.TryRequestTransitionTo<EventPlainLogic>();
            };
            Assert.IsTrue(host.TryStep(0.1, out diagnostic), diagnostic.Message);
            Assert.AreNotEqual(initialLeaf, host.ActivePaths[0].ActiveLeaf);
            Assert.AreEqual(first.ActivationId,
                ReadEventAnyRecord<ValueTuple<int, byte>>(host, typeof(EventAnyLogic), 100).ActivationId);
            Assert.IsTrue(host.TryBeginTemporalPreview(out diagnostic), diagnostic.Message);
            Assert.IsTrue(host.TryPreviewTemporal(1, out diagnostic), diagnostic.Message);
            Assert.IsTrue(host.TryConfirmTemporalRestore(out diagnostic), diagnostic.Message);
            Assert.AreEqual(initialLeaf, host.ActivePaths[0].ActiveLeaf);
            Assert.AreEqual(12,
                ReadEventAnyRecord<ValueTuple<int, byte>>(host, typeof(EventAnyLogic), 100).State.Item1);
            Assert.IsTrue(host.TryStep(0.1, out diagnostic), diagnostic.Message);
            CollectionAssert.AreEqual(new[] { 12, 15, 15 }, received);
            Assert.AreEqual(second.ActivationId,
                ReadEventAnyRecord<int>(host, typeof(EventStatelessAnyLogic), 101).ActivationId);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EventStateLogicRequestsTransitionOnlyWhenReady(bool plain)
        {
            var host = CreateEventHost(plain: plain, transition: true);
            var initial = host.ActivePaths[0].ActiveLeaf;
            Assert.IsTrue(host.TryStep(0.1, out _));
            bool ready = false;
            if (plain) EventPlainLogic.Tick = context =>
            {
                if (ready) context.TryRequestTransitionTo<EventProbeLogic>();
            };
            else EventProbeLogic.Tick = (_, context) =>
            {
                if (ready) context.TryRequestTransitionTo<EventPlainLogic>();
            };
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreEqual(initial, host.ActivePaths[0].ActiveLeaf);
            ready = true;
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.AreNotEqual(initial, host.ActivePaths[0].ActiveLeaf);
        }

        [Test]
        public void EachActiveStateReceivesOneCopyOfEachEvent()
        {
            var host = CreateEventHost(twoLayers: true);
            var health = new List<float>();
            EventProbeLogic.Tick = (logic, _) => health.Add(logic.Health);
            var damage = new ProbeDamage(24f);
            CoCoEventBus.Publish(damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(new[] { 76f, 76f }, health);
        }

        [Test]
        public void EventPublishesEnterUpdateExitInOrderAfterCommit()
        {
            var host = CreateEventHost(transition: true);
            var received = new List<int>();
            _eventAgent.Subscribe((in ProbeNotice mail) => received.Add(mail.Value));
            EventProbeLogic.Enter = context => CoCoEventBus.Publish(new ProbeNotice { Value = 1 });
            EventProbeLogic.Tick = (_, context) =>
            {
                CoCoEventBus.Publish(new ProbeNotice { Value = 2 });
                context.TryRequestTransitionTo<EventPlainLogic>();
            };
            EventProbeLogic.Exit = context => CoCoEventBus.Publish(new ProbeNotice { Value = 3 });
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, received);
        }

        [Test]
        public void EventOverflowDropsExcessMailWithoutFaultingHost()
        {
            var host = CreateEventHost();
            var damage = new ProbeDamage(1f);
            for (int i = 0; i < 33; i++) CoCoEventBus.Publish(damage);
            EventProbeLogic.Tick = (logic, _) => Assert.That(logic.Health, Is.EqualTo(68f).Within(0.001f));
            Assert.IsTrue(host.TryStep(0.1, out var diagnostic), diagnostic.Message);
        }

        [TestCase(0)]
        [TestCase(2)]
        public void EventStopRestartAndSuspendClearPreviousInput(int history)
        {
            var host = CreateEventHost(history: history);
            var health = new List<float>();
            EventProbeLogic.Tick = (logic, _) => health.Add(logic.Health);
            var damage = new ProbeDamage(24f);
            for (int i = 0; i < 2; i++) Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.IsTrue(history == 0 ? host.TrySuspend(out _) : host.TryBeginTemporalPreview(out _));
            for (int i = 0; i < 33; i++) CoCoEventBus.Publish(damage);
            Assert.IsTrue(history == 0 ? host.TryResume(out _) : host.TryCancelTemporalPreview(out _));
            Assert.IsTrue(host.TryStep(0.1, out _));
            Assert.IsTrue(host.TryStop(out _));
            Assert.IsTrue(host.TryStart(out _));
            damage = new ProbeDamage(24f);
            CoCoEventBus.Publish(damage);
            Assert.IsTrue(host.TryStep(0.1, out _));
            CollectionAssert.AreEqual(new[] { 100f, 100f, 100f, 76f }, health);
        }

        #endregion

        #region Internal Logic

        private readonly CoCoEventAgent _eventAgent = new CoCoEventAgent();

        private StateGraphHost CreateEventHost(bool plain = false,
            bool transition = false, int outboxCapacity = 32, bool twoLayers = false, int history = 0,
            bool any = false, Action<StateGraphLayerRecord> configure = null,
            StateGraphDriver driver = StateGraphDriver.Manual)
        {
            var provider = HostProjectBindings.Provider;
            if (provider == null)
            {
                provider = HostBindingProvider.Build(new[] { typeof(EventProbeLogic).Assembly });
                Assert.IsTrue(HostProjectBindings.TryInstall(provider, out var install), install.Message);
            }
            var asset = ScriptableObject.CreateInstance<StateGraphAsset>();
            _objects.Add(asset);
            asset.EnsureAssetIdentity(Guid.NewGuid().ToString("N"));
            var layer = new StateGraphLayerRecord(new SerializedId128(1, 1), "Event");
            for (int index = 0; index < (transition ? 2 : 1); index++)
            {
                bool isPlain = index == 0 ? plain : !plain;
                var type = isPlain ? typeof(EventPlainLogic) : typeof(EventProbeLogic);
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
                    var type = index == 0 ? typeof(EventAnyLogic) : typeof(EventStatelessAnyLogic);
                    StandardDescriptors.TryCreate(type, type.Name, out var descriptor);
                    StateConfig config = index == 0 ? new FieldConfig() : new EmptyStateConfig();
                    if (config is FieldConfig fields) fields.Set(nameof(EventAnyLogic.Increment), 3);
                    asset.Layers[index].AnyState = new StateGraphStateRecord(
                        new SerializedId128(2, (ulong)index + 100), default, type.Name,
                        new SerializedId128(descriptor.High, descriptor.Low), config);
                }
            var gameObject = new GameObject("Event E2E");
            _objects.Add(gameObject);
            var host = gameObject.AddComponent<StateGraphHost>();
            SetField(host, "autoStart", false);
            SetField(host, "driver", driver);
            SetField(host, "stateGraphAsset", asset);
            if (configure != null) SetField(host, "traceCapacity", 32);
            SetField(host, "eventOutboxCapacity", outboxCapacity);
            SetField(host, "temporalHistoryCapacity", history);
            Assert.IsTrue(host.TryStart(out var start), start.Message);
            return host;
        }

        private static GraphStateRecord<TState> ReadEventAnyRecord<TState>(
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
