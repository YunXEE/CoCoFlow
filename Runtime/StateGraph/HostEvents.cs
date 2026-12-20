using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;

namespace CoCoFlow.Runtime.StateGraph
{
    // 仅对图中实际监听的类型收件。是否活跃由下一拍的状态路径决定。
    internal sealed class HostEvents : ICoCoEventReceiver, IDisposable
    {
        private readonly StateGraphHost _host;
        private readonly HashSet<Type> _listeners;
        private readonly StateEvents _events;
        private readonly int _capacity;

        internal HostEvents(StateGraphHost host, HashSet<Type> listeners, StateEvents events, int capacity)
        {
            _host = host;
            _listeners = listeners;
            _events = events;
            _capacity = capacity;
            if (_listeners.Count != 0) CoCoEventBus.AddReceiver(this);
        }

        internal static HashSet<Type> FindListeners(CompiledStateGraph graph)
        {
            var result = new HashSet<Type>();
            foreach (var layer in graph.Layers)
            foreach (var state in layer.States)
            foreach (var contract in state.Descriptor.LogicType.GetInterfaces())
            {
                if (!contract.IsGenericType || contract.GetGenericTypeDefinition() != typeof(ICoCoEventListener<>)) continue;
                var payload = contract.GetGenericArguments()[0];
                CoCoDataValue.For(payload);
                result.Add(payload);
            }
            return result;
        }

        internal bool Listens<T>() => _listeners.Contains(typeof(T));

        public void Accept<T>(T value, CoCoEventAddress? to, CoCoEventAddress? replyTo)
        {
            if (Listens<T>() && _host.CanAcceptEventInput && _events.Accepts(to))
                _events.Receive(value, replyTo, _capacity);
        }

        internal InboxEnqueueResult TryReceive<T>(in EventPacket<T> packet)
        {
            if (packet.Envelope.DeliveryMode == EventDeliveryMode.Targeted &&
                packet.Envelope.TargetGraphInstanceId != _host.GraphInstanceId) return InboxEnqueueResult.EventTargetMismatch;
            if (_events.Receive(packet.PayloadSnapshot, null, _capacity)) return InboxEnqueueResult.Accepted;
            return packet.Envelope.Reliability == EventReliability.Reliable
                ? InboxEnqueueResult.ReliableOverflowFaultRequired : InboxEnqueueResult.UnreliableOverflowDropped;
        }

        internal void Invalidate() => _events.Invalidate();
        public void Dispose()
        {
            CoCoEventBus.RemoveReceiver(this);
            Invalidate();
        }
    }
}
