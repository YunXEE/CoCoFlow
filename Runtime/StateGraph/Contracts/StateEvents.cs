using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;

// 工作线程只读取封存批次、写入本 Host 的候选队列。新来件留给下一次封存。
// 混合顺序仅记录引用，载荷保留原始类型以复用预热后的数值槽。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal sealed class StateEvents : ICoCoEventSink
    {
        private Queue _incoming = new Queue();
        private Queue _sealed = new Queue();
        private readonly Queue _outgoing = new Queue();
        private readonly int _capacity;
        private TickFrame _tick;
        private object _identity;

        internal StateEvents(int capacity) => _capacity = capacity;
        internal int Count => _outgoing.Order.Count;
        internal bool HasWriteFault { get; private set; }
        private CoCoEventAddress Address => new CoCoEventAddress(_identity ??= new object());

        internal bool Accepts(CoCoEventAddress? to) =>
            !to.HasValue || _identity != null && Address.Equals(to.Value);

        internal bool Receive<T>(T value, CoCoEventAddress? sender, int capacity) =>
            _incoming.Add(value, null, sender, capacity);

        internal void Seal(in TickFrame tick)
        {
            if (_tick == tick) return;
            _sealed.Clear();
            (_sealed, _incoming) = (_incoming, _sealed);
            _tick = tick;
        }

        internal void Deliver(object logic)
        {
            foreach (var (pool, index) in _sealed.Order) pool.Deliver(index, logic, this);
        }

        internal void Invalidate()
        {
            _identity = null;
            _incoming.Clear();
            _sealed.Clear();
            _tick = default;
        }

        public void Stage<T>(T value, CoCoEventAddress? to = null, CoCoEventAddress? replyTo = null)
        {
            if (Count >= _capacity) HasWriteFault = true;
            else _outgoing.Add(value, to, replyTo ?? Address, _capacity);
        }

        internal void Clear()
        {
            _outgoing.Clear();
            HasWriteFault = false;
        }

        internal bool TryReserveSequences(ulong lastCommitted, out EventSequence first,
            out EventSequence last, out CoCoDiagnostic diagnostic)
        {
            first = last = default;
            diagnostic = CoCoDiagnostic.None;
            if (Count == 0) return true;

            ulong count = (ulong)Count;
            if (lastCommitted <= ulong.MaxValue - count &&
                EventSequence.TryCreate(lastCommitted + 1UL, out first) &&
                EventSequence.TryCreate(lastCommitted + count, out last))
            {
                return true;
            }

            diagnostic = CoCoDiagnostic.Error(CoCoDiagnosticDomain.EventOutbox,
                CoCoDiagnosticCode.EventSequenceExhausted, "EventSequence cannot allocate the candidate range.");
            return false;
        }

        internal bool PublishCommitted(GraphInstanceId instanceId, in TickFrame tick,
            EventSequence first, StateFlowTraceBuffer trace, StateFlowTraceFrameReference frame,
            out CoCoDiagnostic diagnostic)
        {
            bool succeeded = true;
            for (int i = 0; i < Count; ++i)
            {
                try
                {
                    var (pool, index) = _outgoing.Order[i];
                    pool.Publish(index);
                    EventSequence.TryCreate(first.Value + (ulong)i, out var sequence);
                    trace?.Append(StateFlowTraceEntry.Published(instanceId, tick, sequence, frame));
                }
                catch (Exception)
                {
                    succeeded = false;
                }
            }

            diagnostic = succeeded ? CoCoDiagnostic.None :
                CoCoDiagnostic.Error(CoCoDiagnosticDomain.EventOutbox, CoCoDiagnosticCode.EventPublishFailed,
                    "One or more committed events could not be published; assigned Sequences remain consumed.");
            if (!succeeded) trace?.Append(StateFlowTraceEntry.Diagnostic(instanceId, tick, diagnostic, frame: frame));
            return succeeded;
        }

        private sealed class Queue
        {
            private readonly Dictionary<Type, IPool> _pools = new();
            internal readonly List<(IPool Pool, int Index)> Order = new();

            internal bool Add<T>(T value, CoCoEventAddress? to, CoCoEventAddress? sender, int capacity)
            {
                if (!_pools.TryGetValue(typeof(T), out var found))
                    _pools.Add(typeof(T), found = new Pool<T>());
                var items = ((Pool<T>)found).Items;
                int index = items.Count;
                if (index >= capacity) return false;
                items.Add((CoCoDataValue.Copy(value), to, sender));
                Order.Add((found, index));
                return true;
            }

            internal void Clear()
            {
                foreach (var pool in _pools.Values) pool.Clear();
                Order.Clear();
            }
        }

        private interface IPool
        {
            void Clear();
            void Deliver(int index, object logic, StateEvents events);
            void Publish(int index);
        }

        private sealed class Pool<T> : IPool
        {
            internal readonly List<(T Value, CoCoEventAddress? To, CoCoEventAddress? Sender)> Items = new();

            public void Clear() => Items.Clear();

            public void Deliver(int index, object logic, StateEvents events)
            {
                if (!(logic is ICoCoEventListener<T> listener)) return;
                var item = Items[index];
                using var scope = new CoCoEventBus.Scope(events, item.Sender);
                T copy = CoCoDataValue.Copy(item.Value);
                listener.OnEvent(in copy);
            }

            public void Publish(int index)
            {
                var item = Items[index];
                CoCoEventBus.Publish(item.Value, item.To, item.Sender);
            }
        }
    }

    #endregion
}
