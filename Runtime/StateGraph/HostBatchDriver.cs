using System;
using System.Collections.Generic;
using System.Threading;

// 批处理驱动按 Update 和 FixedUpdate 将宿主分组，在主线程准备输入，待并行求值后按实例顺序收尾。
namespace CoCoFlow.StateGraph
{
    #region Internal Logic
    /// <summary>Session-local scheduling for the two opt-in Unity callbacks.</summary>
    internal sealed class HostBatchDriver : IDisposable
    {
        private sealed class Group
        {
            internal readonly List<StateGraphHost> Ordered = new List<StateGraphHost>();
            internal readonly List<StateGraphHost> BySize = new List<StateGraphHost>();
            internal int Frame = -1;

            internal void Add(StateGraphHost host)
            {
                // Sort at registration, not on every callback. Re-enabling preserves instance order.
                int index = Ordered.Count;
                while (index > 0 && Ordered[index - 1].GraphInstanceId.Value > host.GraphInstanceId.Value)
                    index--;
                Ordered.Insert(index, host);
                index = BySize.Count;
                while (index > 0)
                {
                    StateGraphHost previous = BySize[index - 1];
                    if (previous.BatchSlots > host.BatchSlots ||
                        previous.BatchSlots == host.BatchSlots && previous.GraphInstanceId.Value < host.GraphInstanceId.Value)
                        break;
                    index--;
                }
                BySize.Insert(index, host);
            }

            internal void Remove(StateGraphHost host)
            {
                Ordered.Remove(host);
                BySize.Remove(host);
            }
        }

        private readonly Group _update = new Group();
        private readonly Group _fixed = new Group();
        private readonly List<StateGraphHost> _active = new List<StateGraphHost>();
        private readonly int _processors;
        private readonly Func<ThreadStart, Thread> _create;
        private HostBatchWorkers _workers;
        private bool _disabled;
        private bool _running;

        internal HostBatchDriver(int processors, Func<ThreadStart, Thread> create)
        {
            _processors = processors;
            _create = create;
        }

        private Group Select(StateGraphDriver driver) =>
            driver == StateGraphDriver.ExperimentalParallelUpdate ? _update : _fixed;

        internal void Register(StateGraphHost host)
        {
            if (_disabled) return;
            _workers ??= HostBatchWorkers.TryCreate(_processors, _create);
            if (_workers == null)
            {
                _disabled = true;
                return;
            }
            Select(host.Driver).Add(host);
        }

        internal void Remove(StateGraphHost host, StateGraphDriver driver)
        {
            Select(driver).Remove(host);
            ReleaseIfIdle();
        }

        private void ReleaseIfIdle()
        {
            if (_running || (!_disabled && (_update.Ordered.Count != 0 || _fixed.Ordered.Count != 0))) return;
            _workers?.Dispose();
            _workers = null;
        }

        internal bool TryRun(StateGraphDriver driver, int frame, double deltaTime)
        {
            if (_running || Select(driver).Frame == frame) return true;
            if (_disabled || _workers == null) return false;
            bool ready = false;
            try
            {
                Prepare(driver, frame, deltaTime);
                ready = Evaluate();
            }
            catch (Exception)
            {
                // No serial replay once any inbox may have been sealed.
            }
            finally
            {
                Finish(ready);
            }
            return true;
        }

        internal void Prepare(StateGraphDriver driver, int frame, double deltaTime)
        {
            _running = true;
            Group group = Select(driver);
            group.Frame = frame;
            // Freeze both orders before any project callback can change the next batch.
            foreach (StateGraphHost host in group.Ordered)
                if (host.EnterBatch(driver, frame)) _active.Add(host);
            foreach (StateGraphHost host in group.BySize)
                if (host.InBatch) _workers.Assign(host);
            foreach (StateGraphHost host in _active) host.PrepareStep(deltaTime);
            foreach (StateGraphHost host in _active) host.CollectStep();
        }

        internal bool Evaluate() => _workers.Evaluate();

        internal void Finish(bool ready)
        {
            _disabled |= !ready;
            try
            {
                foreach (StateGraphHost host in _active) host.FinishBatch(!_disabled);
            }
            finally
            {
                foreach (StateGraphHost host in _active)
                    if (host.InBatch) host.FinishBatch(false);
                _active.Clear();
                _workers.Clear();
                _running = false;
                ReleaseIfIdle();
            }
        }

        public void Dispose()
        {
            _disabled = true;
            ReleaseIfIdle();
            _update.Ordered.Clear();
            _update.BySize.Clear();
            _fixed.Ordered.Clear();
            _fixed.BySize.Clear();
        }
    }
    #endregion
}
