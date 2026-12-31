using System;
using System.Collections.Generic;
using System.Threading;

// 批处理驱动把宿主分给工作线程执行候选步进，等待各线程结束本轮写入后才把控制权交回主线程。
namespace CoCoFlow.StateGraph
{
    #region Internal Logic
    // One session owns the four lanes. Only the main thread assigns work or changes membership.
    internal sealed class HostBatchWorkers : IDisposable
    {
        private sealed class Lane
        {
            internal readonly AutoResetEvent Start = new AutoResetEvent(false);
            internal readonly AutoResetEvent Done = new AutoResetEvent(false);
            internal readonly List<StateGraphHost> Hosts = new List<StateGraphHost>();
            internal Thread Thread;
            internal int Slots;
            internal bool Failed;
        }

        private readonly Lane[] _lanes = new Lane[4];
        private volatile bool _stopping;

        private HostBatchWorkers() { }

        internal static HostBatchWorkers TryCreate(int processors, Func<ThreadStart, Thread> create)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return null;
#else
            if (processors < 4) return null;
            var workers = new HostBatchWorkers();
            try
            {
                for (int i = 0; i < workers._lanes.Length; i++)
                {
                    var lane = workers._lanes[i] = new Lane();
                    var thread = create(() => workers.Loop(lane));
                    thread.IsBackground = true;
                    thread.Name = "StateGraph " + i;
                    thread.Start();
                    lane.Thread = thread;
                }

                foreach (Lane lane in workers._lanes)
                    if (!lane.Done.WaitOne(5000)) throw new TimeoutException();
                return workers;
            }
            catch (Exception)
            {
                workers.Dispose();
                return null;
            }
#endif
        }

        internal void Assign(StateGraphHost host)
        {
            Lane next = _lanes[0];
            for (int i = 1; i < _lanes.Length; i++)
                if (_lanes[i].Slots < next.Slots) next = _lanes[i];
            next.Slots += host.BatchSlots;
            next.Hosts.Add(host);
        }

        internal bool Evaluate()
        {
            int dispatched = 0;
            bool succeeded = true;
            try
            {
                for (; dispatched < _lanes.Length; dispatched++) _lanes[dispatched].Start.Set();
            }
            finally
            {
                // Never let the main thread cancel a candidate while its lane may still write to it.
                for (int i = 0; i < dispatched; i++)
                {
                    _lanes[i].Done.WaitOne();
                    succeeded &= !_lanes[i].Failed;
                }
            }
            return succeeded;
        }

        internal void Clear()
        {
            foreach (Lane lane in _lanes)
            {
                lane.Hosts.Clear();
                lane.Slots = 0;
            }
        }

        private void Loop(Lane lane)
        {
            lane.Done.Set();
            while (true)
            {
                lane.Start.WaitOne();
                if (_stopping) return;
                try
                {
                    foreach (StateGraphHost host in lane.Hosts) host.EvaluateStep();
                }
                catch (Exception)
                {
                    lane.Failed = true;
                }
                finally
                {
                    lane.Done.Set();
                }
            }
        }

        public void Dispose()
        {
            _stopping = true;
            foreach (Lane lane in _lanes) lane?.Start.Set();
            foreach (Lane lane in _lanes) lane?.Thread?.Join();
            foreach (Lane lane in _lanes)
            {
                lane?.Start.Dispose();
                lane?.Done.Dispose();
            }
        }
    }
    #endregion
}
