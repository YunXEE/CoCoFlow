using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.IO;
using System.Reflection;
using System.Threading;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.Input.Contracts;
using CoCoFlow.Runtime.Locomotion.Contracts;
using CoCoFlow.Runtime.Modules.Locomotion;
using CoCoFlow.Runtime.StateGraph;
using CoCoFlow.Tests.Runtime.StateGraphHost.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class StateGraphHostBatchPlayModeTests
    {
        private const int GroupCount = 6, CheckTicks = 96, LanesPerWall = 10;
        private const double Dt = 1.0 / 60;
        private static readonly int[] States = { 18, 12, 16, 20, 24, 24 };
        private static readonly int[] Edges = { 39, 24, 32, 40, 48, 96 };
        private const StateGraphDriver Parallel = StateGraphDriver.ExperimentalParallelUpdate;
        private static readonly int[][] Populations =
        {
            new[] { 1, 1, 1, 1, 1, 5 }, new[] { 1, 6, 6, 5, 5, 27 },
            new[] { 1, 11, 11, 11, 11, 55 }, new[] { 1, 22, 22, 22, 22, 111 },
            new[] { 1, 34, 33, 33, 33, 166 }, new[] { 1, 56, 56, 55, 55, 277 }
        };

        [SetUp]
        public void Install()
        {
            HostProjectBindings.ResetForTests();
            var provider = HostBindingProvider.Build(new[] { typeof(StateGraphHostBatchLogic).Assembly });
            Assert.IsTrue(HostProjectBindings.TryInstall(provider, out var error), error.Message);
        }

        [TearDown]
        public void Reset()
        {
            StateGraphHostBatchLogic.Observed = null;
            HostProjectBindings.ResetForTests();
        }

        internal static List<Thread> InstallWorkers(int processors, int limit = 4)
        {
            var started = new List<Thread>();
            var driver = new HostBatchDriver(processors, start =>
            {
                if (limit < 4 && started.Count == limit) throw new InvalidOperationException("Worker unavailable");
                var thread = new Thread(start);
                started.Add(thread);
                return thread;
            });
            typeof(HostProjectBindings).GetField("_batches", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, driver);
            return started;
        }

        [TestCase(3, 4, 0)]
        [TestCase(4, 3, 3)]
        [TestCase(4, 4, 4)]
        public void WorkerLifetime(int processors, int limit, int expected)
        {
            var threads = InstallWorkers(processors, limit);
            using var world = new World(new[] { 0 }, Parallel, false);
            var host = world.Hosts[0];
            int thread = 0;
            StateGraphHostBatchLogic.Observed = (_, _) => thread = Thread.CurrentThread.ManagedThreadId;
            host.TryAutomaticStep(Dt, 1);
            host.TryAutomaticStep(Dt, 1);
            Assert.AreEqual(1, host.GetComponent<ProbeInput>().Samples);
            Assert.AreEqual(expected, threads.Count);
            Assert.AreEqual(expected != 4, thread == Thread.CurrentThread.ManagedThreadId);
            Assert.AreEqual(expected == 4 ? 4 : 0, threads.FindAll(t => t.IsAlive).Count);
            host.enabled = false;
            Assert.IsFalse(threads.Exists(t => t.IsAlive));
            host.enabled = true;
            host.TryAutomaticStep(Dt, 2);
            Assert.AreEqual(2UL, host.CurrentContext.Revision.Value);
            var old = host.GraphInstanceId;
            Assert.IsTrue(host.TryStop(out _));
            Assert.IsTrue(host.TryStart(out _));
            Assert.AreNotEqual(old, host.GraphInstanceId);
            host.TryAutomaticStep(Dt, 3);
            Assert.AreEqual(1UL, host.CurrentContext.Revision.Value);
            HostProjectBindings.ResetForTests();
            Assert.IsFalse(threads.Exists(t => t.IsAlive));
            if (expected < 4) Assert.AreEqual(expected, threads.Count);
        }

        [Test]
        public void InputAndStateFailuresLeaveOtherInstancesIndependent()
        {
            using var world = new World(new[] { 0, 0, 0, 0 }, Parallel, false);
            var hosts = world.Hosts;
            int main = Thread.CurrentThread.ManagedThreadId;
            hosts[0].GetComponent<ProbeInput>().Fail = true;
            using var completed = new ManualResetEvent(false);
            StateGraphHostBatchLogic.Observed = (lane, _) =>
            {
                if (lane == 1) throw new InvalidOperationException("Bad State");
                if (lane == 2 && !completed.WaitOne(5000)) throw new TimeoutException();
                if (lane == 3) completed.Set();
            };
            hosts[3].TryAutomaticStep(Dt, 1);
            hosts[2].TryAutomaticStep(Dt, 2);
            for (int i = 0; i < 4; i++)
            {
                var source = hosts[i].GetComponent<ProbeInput>();
                Assert.AreEqual(main, source.ThreadId);
                Assert.AreEqual(i < 2 ? 1 : 2, source.Samples);
                Assert.AreEqual(i < 2, hosts[i].Fault.IsFaulted);
                Assert.AreEqual(i < 2 ? 0UL : 2UL, hosts[i].CurrentContext.Revision.Value);
                Assert.IsFalse(hosts[i].RequiresWorldCorrection);
            }
        }

        [Test, Timeout(600000)]
        public void Capacity()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-p001Results");
            string output = index < 0 ? null : args[index + 1];
#if UNITY_EDITOR
            if (output != null) Assert.IsFalse(UnityEngine.TestTools.Coverage.enabled);
#endif
            int frame = 0;
            foreach (int[] population in Populations)
            {
                var groups = new List<int>();
                for (int g = 0; g < population.Length; g++)
                    for (int i = 0; i < population[g]; i++) groups.Add(g);
                var actors = groups.ToArray();
                byte[] replay;
                using (var world = new World(actors, Parallel, true)) replay = world.Replay(ref frame);
                using (var reference = new World(actors, StateGraphDriver.Manual, true))
                    Assert.IsTrue(replay.AsSpan().SequenceEqual(reference.Replay(ref frame)));
                if (output == null) return;
                File.WriteAllBytes(Path.Combine(output, actors.Length + ".bin"), replay);
                using var timed = new World(actors, Parallel, false);
                timed.Measure(Path.Combine(output, actors.Length + ".csv"), ref frame);
            }
        }

        private struct LaneEvent { internal int Index; }

        private sealed class World : IDisposable
        {
            private readonly List<UObject> objects = new List<UObject>();
            internal readonly StateGraphHost[] Hosts;
            private readonly StateFlowTraceEntry[] entries = new StateFlowTraceEntry[16];

            internal World(int[] groups, StateGraphDriver driver, bool trace)
            {
                Hosts = new StateGraphHost[groups.Length];
                try
                {
                    Box("Floor", new Vector3(1.5f * Hosts.Length, -0.5f, 40), new Vector3(3 * Hosts.Length + 35, 1, 300));
                    for (int firstLane = 0; firstLane < Hosts.Length; firstLane += LanesPerWall)
                        Box("Wall", new Vector3(3 * firstLane + 3, 1, 1.7f), new Vector3(9, 3, 0.3f));
                    var graphs = new StateGraphAsset[GroupCount];
                    for (int g = 0; g < graphs.Length; g++) graphs[g] = Graph(g);
                    for (int a = 0; a < Hosts.Length; a++)
                    {
                        var go = new GameObject("603 actor " + a); objects.Add(go);
                        go.transform.position = new Vector3(3 * a, 0.02f, 0);
                        var cc = go.AddComponent<CharacterController>();
                        cc.height = 2; cc.center = Vector3.up; cc.minMoveDistance = 0f;
                        var host = go.AddComponent<StateGraphHost>();
                        var loco = go.AddComponent<LocomotionOperator>();
                        var input = go.AddComponent<ProbeInput>(); input.Configure(a);
                        Set(host, "driver", driver);
                        Set(host, "traceCapacity", trace ? 16 : 0); Set(host, "autoStart", false);
                        Set(host, "stateGraphAsset", graphs[groups[a]]);
                        Set(host, "intentSources", new MonoBehaviour[] { input });
                        Set(host, "operators", new MonoBehaviour[] { loco });
                        Assert.IsTrue(host.TryStart(out var err), "Host start: " + err.Message);
                        Hosts[a] = host;
                    }
                    Physics.SyncTransforms();
                }
                catch { Dispose(); throw; }
            }

            private void Step(int frame)
            {
                if (Hosts[0].Driver == Parallel)
                {
                    Hosts[0].TryAutomaticStep(Dt, frame);
                    return;
                }
                foreach (var host in Hosts)
                    if (!host.TryStep(Dt, out var error)) throw new InvalidOperationException(error.Message);
            }

            internal byte[] Replay(ref int frameIndex)
            {
                using var bytes = new MemoryStream();
                using var writer = new BinaryWriter(bytes);
                var moves = new float[Hosts.Length];
                var ids = new int[Hosts.Length];
                var published = new List<int>(Hosts.Length);
                var events = new CoCoEventAgent();
                events.Subscribe((in LaneEvent value) => published.Add(value.Index));
                StateGraphHostBatchLogic.Observed = (lane, move) =>
                {
                    CoCoEventBus.Publish(new LaneEvent { Index = lane });
                    ids[lane] = Thread.CurrentThread.ManagedThreadId;
                    moves[lane] = move;
                };
                try
                {
                    for (int t = 1; t <= CheckTicks; t++)
                    {
                        published.Clear();
                        Step(++frameIndex);
                        Assert.AreEqual(Hosts.Length, published.Count);
                        foreach (int lane in published) writer.Write(lane);
                        int records = 0;
                        for (int i = 0; i < Hosts.Length; i++)
                        {
                            var host = Hosts[i];
                            var frame = host.CurrentContext;
                            Assert.AreEqual((ulong)t, frame.Header.TickFrame.Tick.Value);
                            Assert.IsTrue(frame.Layout.TryResolveSlot(LocoContractIds.StateSlotId, out StateSlot<LocomotionState> slot));
                            var loco = frame.Read(slot);
                            var point = new Vector3(loco.PositionX, loco.PositionY, loco.PositionZ);
                            Assert.Less((host.transform.position - point).sqrMagnitude, 1e-8f);
                            writer.Write(host.ActivePaths[0].ActiveLeaf.Low);
                            writer.Write(frame.Revision.Value);
                            writer.Write(moves[i]);
                            writer.Write(frame.Buffer.Bytes);
                            foreach (var field in frame.Layout.Slots)
                                if (field.ValueType == typeof(GraphStateRecord<(int, byte)>)) records++;
                            int count = host.Trace.CopyLatestTo(entries);
                            for (int j = 0; j < count; j++)
                            {
                                var item = entries[j];
                                if (item.TickFrame.Tick.Value != (ulong)t) continue;
                                writer.Write((int)item.Kind);
                                writer.Write(item.TransitionId.Low);
                                writer.Write((int)item.TransitionRole);
                                writer.Write(item.OperationId.Low);
                                writer.Write((int)item.OperatorOutcome);
                            }
                        }
                        if (Hosts.Length == 100) Assert.AreEqual(2130, records);
                    }
                }
                finally
                {
                    StateGraphHostBatchLogic.Observed = null;
                    events.UnsubscribeAll();
                }
                for (int i = 0; i < Hosts.Length; i++)
                    if (i % 10 < 3) Assert.That(Hosts[i].transform.position.z, Is.InRange(.1f, 1.45f));
                    else Assert.Greater(Hosts[i].transform.position.z, 2f);
                var threads = new HashSet<int>(ids);
                Assert.AreEqual(Hosts[0].Driver == Parallel ? 4 : 1, threads.Count);
                Assert.AreEqual(Hosts[0].Driver != Parallel, threads.Contains(Thread.CurrentThread.ManagedThreadId));
                UnityEngine.Debug.Log($"P001 actors={Hosts.Length} threads={string.Join(",", threads)}");
                return bytes.ToArray();
            }

            internal void Measure(string path, ref int frame)
            {
                using var file = new StreamWriter(path);
                file.WriteLine("round,tick,total_us,main_alloc,wait_us,commit_us");
                var rows = new (long Total, long Alloc, long Wait, long Commit)[CheckTicks];
                var batch = HostProjectBindings.Batches;
                var bytes = new long[Hosts.Length];
                var threads = new int[Hosts.Length];
                void Probe(int lane, float move)
                {
                    threads[lane] = Thread.CurrentThread.ManagedThreadId;
                    bytes[lane] = GC.GetAllocatedBytesForCurrentThread() - bytes[lane];
                }
                double us = 1e6 / Stopwatch.Frequency;
                GC.Collect();
                for (int round = 0; round < 3; round++)
                {
                    // Sample each lane at the same State callback on either side of the timed interval.
                    // The previous end sample also counts as the first warmup step of the next round.
                    Array.Clear(bytes, 0, bytes.Length);
                    for (int i = 0; i < (round == 0 ? 47 : 46); i++) Step(++frame);
                    StateGraphHostBatchLogic.Observed = Probe;
                    Step(++frame);
                    StateGraphHostBatchLogic.Observed = null;
                    for (int i = 0; i < rows.Length; i++)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        long start = Stopwatch.GetTimestamp();
                        batch.Prepare(Parallel, ++frame, Dt);
                        long prepared = Stopwatch.GetTimestamp();
                        bool ready = batch.Evaluate();
                        long staged = Stopwatch.GetTimestamp();
                        batch.Finish(ready);
                        long end = Stopwatch.GetTimestamp();
                        rows[i] = (end - start, GC.GetAllocatedBytesForCurrentThread() - before, staged - prepared, end - staged);
                    }
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var r = rows[i];
                        file.WriteLine(FormattableString.Invariant($"{round},{i},{r.Total * us:F3},{r.Alloc},{r.Wait * us:F3},{r.Commit * us:F3}"));
                        Assert.Zero(r.Alloc);
                    }
                    foreach (var host in Hosts) Assert.AreEqual((ulong)((round + 1) * 144), host.CurrentContext.Revision.Value);
                    StateGraphHostBatchLogic.Observed = Probe;
                    Step(++frame);
                    StateGraphHostBatchLogic.Observed = null;
                    var seen = new HashSet<int>();
                    for (int i = 0; i < threads.Length; i++)
                    {
                        if (seen.Add(threads[i])) Debug.Log($"P001 round={round} thread={threads[i]} bytes={bytes[i]}");
                        Assert.Zero(bytes[i]);
                    }
                    Assert.AreEqual(4, seen.Count);
                }
            }

            private StateGraphAsset Graph(int g)
            {
                var asset = ScriptableObject.CreateInstance<StateGraphAsset>(); objects.Add(asset);
                asset.EnsureAssetIdentity((100 + g).ToString("x32"));
                Assert.IsTrue(StandardDescriptors.TryCreate(typeof(StateGraphHostBatchLogic), "StateGraphHostBatch", out var id));
                var desc = new SerializedId128(id.High, id.Low);
                var layer = new StateGraphLayerRecord(new SerializedId128(10000, 1), "Base");
                int n = States[g], edges = Edges[g];
                for (int i = 0; i < n; i++)
                    layer.States.Add(new StateGraphStateRecord(new SerializedId128(20000, (ulong)i + 1),
                        default, "State" + i, desc, new EmptyStateConfig()));
                layer.InitialStateId = layer.States[0].StateId;
                for (int i = 0; i < edges; i++)
                {
                    int from = i % n; int offset = 1 + i / n;
                    layer.Transitions.Add(new StateGraphTransitionRecord(
                        new SerializedId128(30000, (ulong)i + 1), layer.States[from].StateId,
                        layer.States[(from + offset) % n].StateId, offset));
                }
                asset.Layers.Add(layer);
                return asset;
            }
            private void Box(string name, Vector3 center, Vector3 scale)
            {
                var go = new GameObject(name); objects.Add(go); go.transform.position = center;
                go.AddComponent<BoxCollider>().size = scale;
            }
            private static void Set(StateGraphHost host, string name, object value) =>
                typeof(StateGraphHost).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(host, value);

            public void Dispose()
            {
                for (int i = objects.Count - 1; i >= 0; i--)
                    if (objects[i] != null) UObject.DestroyImmediate(objects[i]);
            }
        }

        private sealed class ProbeInput : MonoBehaviour, IIntentFrameSource<InputIntentContract>
        {
            internal int Samples, ThreadId;
            internal bool Fail;
            private InputIntentContract even, odd;
            public void Configure(int actor)
            {
                var map = "Gameplay";
                var record = new RawInputRecord
                {
                    Action = "Move",
                    Phase = RawInputPhase.Held,
                    ValueX = actor,
                    ValueY = 2f + (actor % LanesPerWall) * 0.125f
                };
                even = new InputIntentContract(map, default, new[] { record });
                record.ValueY += 0.25f;
                odd = new InputIntentContract(map, default, new[] { record });
            }
            public bool TrySample(in TickFrame tick, out InputIntentContract intent)
            {
                Samples++;
                if (Samples == 1) ThreadId = Thread.CurrentThread.ManagedThreadId;
                if (Fail) throw new InvalidOperationException("Bad input");
                intent = (tick.Tick.Value % 2 == 0) ? even : odd;
                return true;
            }
        }

    }
}
