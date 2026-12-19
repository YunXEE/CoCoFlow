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
    public sealed partial class StateGraphHostBatchPlayModeTests
    {
        private const int ActorCount = 10, GroupCount = 6, CheckTicks = 96;
        private const double Dt = 1.0 / 60;
        private static readonly int[] States = {18,12,16,20,24,24};
        private static readonly int[] Edges = {39,24,32,40,48,96};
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

        [Test, Timeout(600000)]
        public void Capacity()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-p001Results");
            string output = index < 0 ? null : args[index + 1];
#if UNITY_EDITOR
            if (output != null) Assert.IsFalse(UnityEngine.TestTools.Coverage.enabled);
#endif
            foreach (int[] population in Populations)
            {
                var groups = new List<int>();
                for (int g = 0; g < population.Length; g++)
                    for (int i = 0; i < population[g]; i++) groups.Add(g);
                var actors = groups.ToArray();
                using (var world = new World(actors, StateGraphDriver.Manual, true))
                using (var buffer = new MemoryStream())
                using (var writer = new BinaryWriter(buffer))
                {
                    world.Replay(writer);
                    if (output == null) return;
                    File.WriteAllBytes(Path.Combine(output, actors.Length + ".bin"), buffer.ToArray());
                }
                using var timed = new World(actors, StateGraphDriver.Manual, false);
                timed.Measure(Path.Combine(output, actors.Length + ".csv"));
            }
        }

        private sealed class World : IDisposable
        {
            private readonly List<UObject> objects = new List<UObject>();
            private readonly StateGraphHost[] hosts;
            private readonly StateFlowTraceEntry[] entries = new StateFlowTraceEntry[16];

            internal World(int[] groups, StateGraphDriver driver, bool trace)
            {
                hosts = new StateGraphHost[groups.Length];
                try
                {
                    Box("Floor", new Vector3(1.5f * hosts.Length, -0.5f, 40), new Vector3(3 * hosts.Length + 35, 1, 300));
                    for (int firstLane = 0; firstLane < hosts.Length; firstLane += ActorCount)
                        Box("Wall", new Vector3(3 * firstLane + 3, 1, 1.7f), new Vector3(9, 3, 0.3f));
                    var graphs=new StateGraphAsset[GroupCount];
                    for(int g=0;g<graphs.Length;g++) graphs[g]=Graph(g);
                    for(int a=0;a<hosts.Length;a++)
                    {
                        var go=new GameObject("603 actor "+a); objects.Add(go);
                        go.transform.position=new Vector3(3*a,0.02f,0);
                        var cc=go.AddComponent<CharacterController>();
                        cc.height=2; cc.center=Vector3.up; cc.minMoveDistance=0f;
                        var host=go.AddComponent<StateGraphHost>();
                        var loco=go.AddComponent<LocomotionOperator>();
                        var input=go.AddComponent<ProbeInput>(); input.Configure(a);
                        Set(host,"driver",driver);
                        Set(host,"traceCapacity",trace ? 16 : 0); Set(host,"autoStart",false);
                        Set(host,"stateGraphAsset",graphs[groups[a]]);
                        Set(host,"intentSources",new MonoBehaviour[]{input});
                        Set(host,"operators",new MonoBehaviour[]{loco});
                        Assert.IsTrue(host.TryStart(out var err),"Host start: "+err.Message);
                        hosts[a]=host;
                    }
                    Physics.SyncTransforms();
                }
                catch { Dispose(); throw; }
            }

            private void Step()
            {
                foreach (var host in hosts)
                    if (!host.TryStep(Dt, out var error)) throw new InvalidOperationException(error.Message);
            }

            internal void Replay(BinaryWriter writer)
            {
                var moves = new float[hosts.Length];
                var ids = new int[hosts.Length];
                StateGraphHostBatchLogic.Observed = (lane, move) =>
                {
                    ids[lane] = Thread.CurrentThread.ManagedThreadId;
                    moves[lane] = move;
                };
                for (int t = 1; t <= CheckTicks; t++)
                {
                    Step();
                    int records = 0;
                    for (int i = 0; i < hosts.Length; i++)
                    {
                        var host = hosts[i];
                        var frame = host.CurrentContext;
                        Assert.AreEqual((ulong)t, frame.Header.TickFrame.Tick.Value);
                        Assert.IsTrue(frame.Layout.TryResolveSlot(LocoContractIds.StateSlotId, out StateSlot<LocomotionState> slot));
                        var loco = frame.Read(slot);
                        var point = new Vector3(loco.PositionX, loco.PositionY, loco.PositionZ);
                        Assert.Less((host.transform.position - point).sqrMagnitude, 1e-8f);
                        writer.Write(host.ActivePaths[0].ActiveLeaf.Low);
                        writer.Write(frame.Revision.Value);
                        writer.Write(moves[i]);
                        writer.Write(frame.Buffer);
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
                    if (hosts.Length == 100) Assert.AreEqual(2130, records);
                }
                StateGraphHostBatchLogic.Observed = null;
                for (int i = 0; i < hosts.Length; i++)
                    if (i % 10 < 3) Assert.That(hosts[i].transform.position.z, Is.InRange(.1f, 1.45f));
                    else Assert.Greater(hosts[i].transform.position.z, 2f);
                UnityEngine.Debug.Log($"P001 actors={hosts.Length} threads={string.Join(",", new HashSet<int>(ids))}");
            }

            internal void Measure(string path)
            {
                using var file = new StreamWriter(path);
                file.WriteLine("round,tick,total_us,main_alloc");
                var rows = new (long Total, long Alloc)[CheckTicks];
                GC.Collect();
                for (int round = 0; round < 3; round++)
                {
                    for (int i = 0; i < 48; i++) Step();
                    for (int i = 0; i < rows.Length; i++)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        long start = Stopwatch.GetTimestamp();
                        Step();
                        rows[i] = (Stopwatch.GetTimestamp() - start, GC.GetAllocatedBytesForCurrentThread() - before);
                    }
                    for (int i = 0; i < rows.Length; i++)
                        file.WriteLine(FormattableString.Invariant($"{round},{i},{rows[i].Total * 1e6 / Stopwatch.Frequency:F3},{rows[i].Alloc}"));
                }
            }

            private StateGraphAsset Graph(int g)
            {
                var asset=ScriptableObject.CreateInstance<StateGraphAsset>(); objects.Add(asset);
                asset.EnsureAssetIdentity((100+g).ToString("x32"));
                Assert.IsTrue(StandardDescriptors.TryCreate(typeof(StateGraphHostBatchLogic),"StateGraphHostBatch",out var id));
                var desc=new SerializedId128(id.High,id.Low);
                var layer=new StateGraphLayerRecord(new SerializedId128(10000,1),"Base");
                int n=States[g], edges=Edges[g];
                for(int i=0;i<n;i++)
                    layer.States.Add(new StateGraphStateRecord(new SerializedId128(20000,(ulong)i+1),
                        default,"State"+i,desc,new EmptyStateConfig()));
                layer.InitialStateId=layer.States[0].StateId;
                for(int i=0;i<edges;i++)
                {
                    int from=i%n; int offset=1+i/n;
                    layer.Transitions.Add(new StateGraphTransitionRecord(
                        new SerializedId128(30000,(ulong)i+1),layer.States[from].StateId,
                        layer.States[(from+offset)%n].StateId,offset));
                }
                asset.Layers.Add(layer);
                return asset;
            }
            private void Box(string name, Vector3 center, Vector3 scale)
            {
                var go=new GameObject(name); objects.Add(go); go.transform.position=center;
                go.AddComponent<BoxCollider>().size=scale;
            }
            private static void Set(object obj,string name,object value)
            {
                var f=obj.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
                f.SetValue(obj,value);
            }
            public void Dispose()
            {
                for(int i=objects.Count-1;i>=0;i--)
                    if(objects[i]!=null) UObject.DestroyImmediate(objects[i]);
            }
        }

        private sealed class ProbeInput : MonoBehaviour,IIntentFrameSource<InputIntentContract>
        {
            private InputIntentContract even,odd;
            public void Configure(int actor)
            {
                var map=FixedString64.FromString("Gameplay");
                var record=new RawInputRecord { Action=FixedString64.FromString("Move"),Phase=RawInputPhase.Held,
                    ValueX=actor,ValueY=2f+(actor%ActorCount)*0.125f };
                even=new InputIntentContract(map,default,new[]{record});
                record.ValueY+=0.25f;
                odd=new InputIntentContract(map,default,new[]{record});
            }
            public bool TrySample(in TickFrame tick,out InputIntentContract intent)
            {
                intent=(tick.Tick.Value%2==0)?even:odd;
                return true;
            }
        }

    }
}
