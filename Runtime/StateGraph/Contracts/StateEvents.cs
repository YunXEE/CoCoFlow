using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;

namespace CoCoFlow.Runtime.StateGraph
{
    // 工作线程只读取封存批次、写入本 Host 的候选队列。新来件留给下一次封存。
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
            foreach (var item in _sealed.Order) item.Deliver(logic, this);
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
                    _outgoing.Order[i].Publish();
                    EventSequence.TryCreate(first.Value + (ulong)i, out var sequence);
                    trace?.Append(StateFlowTraceEntry.Published(instanceId, tick, sequence, frame));
                }
                catch (Exception)
                {
                    succeeded = false;
                }
            }

            diagnostic = CoCoDiagnostic.None;
            if (!succeeded)
            {
                diagnostic = CoCoDiagnostic.Error(CoCoDiagnosticDomain.EventOutbox, CoCoDiagnosticCode.EventPublishFailed,
                    "One or more committed events could not be published; assigned Sequences remain consumed.");
                trace?.Append(StateFlowTraceEntry.Diagnostic(instanceId, tick, diagnostic, frame: frame));
            }

            return succeeded;
        }

        // 混合顺序仅记录引用，载荷保留原始类型以复用预热后的数值槽。
        private sealed class Queue
        {
            private readonly Dictionary<Type, IPool> _pools = new Dictionary<Type, IPool>();
            internal readonly List<IMessage> Order = new List<IMessage>();

            internal bool Add<T>(T value, CoCoEventAddress? to, CoCoEventAddress? sender, int capacity)
            {
                if (!_pools.TryGetValue(typeof(T), out var found))
                    _pools.Add(typeof(T), found = new Pool<T>());
                var pool = (Pool<T>)found;
                if (pool.Count >= capacity) return false;
                if (pool.Count == pool.Items.Count) pool.Items.Add(new Message<T>());
                var item = pool.Items[pool.Count];
                item.Value = CoCoDataValue.Copy(value);
                item.To = to;
                item.Sender = sender;
                pool.Count++;
                Order.Add(item);
                return true;
            }

            internal void Clear()
            {
                foreach (var pool in _pools.Values) pool.Clear();
                Order.Clear();
            }
        }

        private interface IPool { void Clear(); }
        private sealed class Pool<T> : IPool
        {
            internal readonly List<Message<T>> Items = new List<Message<T>>();
            internal int Count;

            public void Clear()
            {
                while (Count > 0)
                {
                    var item = Items[--Count];
                    item.Value = default;
                    item.Sender = item.To = null;
                }
            }
        }

        private interface IMessage
        {
            void Deliver(object logic, StateEvents events);
            void Publish();
        }

        private sealed class Message<T> : IMessage
        {
            internal T Value;
            internal CoCoEventAddress? To, Sender;

            public void Deliver(object logic, StateEvents events)
            {
                if (!(logic is ICoCoEventListener<T> listener)) return;
                using var scope = new CoCoEventBus.Scope(events, Sender);
                T copy = CoCoDataValue.Copy(Value);
                listener.OnEvent(in copy);
            }

            public void Publish() => CoCoEventBus.Publish(Value, To, Sender);
        }
    }
}
