using System;
using System.Collections.Generic;

// 这个文件是 CoCoFlow 各模块发布和订阅本地事件的入口。
// 日志入口和 Host 用它发布事件，Logger Console 等监听者接收事件。
// 总线在主线程按事件类型同步派发，并按订阅优先级决定回调顺序。
namespace CoCoFlow.Runtime.Core
{
    #region Public API

    /// <summary>处理一条事件的独立数据副本。</summary>
    public delegate void CoCoEventCallback<T>(in T value);

    /// <summary>接收指定类型的事件。</summary>
    public interface ICoCoEventListener<T>
    {
        /// <summary>处理事件。集合内容的修改仅对当前监听者可见。</summary>
        void OnEvent(in T value);
    }

    /// <summary>一次订阅或一台 Host 当前时间线的回信地址。失效后定向投递会被丢弃。</summary>
    public readonly struct CoCoEventAddress : IEquatable<CoCoEventAddress>
    {
        private readonly object _key;
        internal CoCoEventAddress(object key) => _key = key;

        /// <summary>比较两个地址是否标识同一次订阅或同一条时间线。</summary>
        public bool Equals(CoCoEventAddress other) => ReferenceEquals(_key, other._key);
        /// <summary>仅当对象也是同一回信地址时返回真。</summary>
        public override bool Equals(object obj) => obj is CoCoEventAddress address && Equals(address);
        /// <summary>用订阅或时间线的对象身份生成哈希值。</summary>
        public override int GetHashCode() => _key == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_key);
    }

    /// <summary>在主线程按订阅优先级派发事件，以弱引用持有监听者。</summary>
    public static class CoCoEventBus
    {
        /// <summary>当前回调所收事件的回信地址。回调外或来件未附地址时为空。</summary>
        public static CoCoEventAddress? Sender => _current.Sender;

        /// <summary>以弱引用订阅事件并返回回信地址。调用方须持有监听者。优先级高的先执行，同级按订阅顺序执行。</summary>
        /// <remarks>派发期间新增的同类型订阅在最外层派发结束后生效。</remarks>
        public static CoCoEventAddress Subscribe<T>(ICoCoEventListener<T> listener, int priority = 0)
        {
            if (listener == null) return default;
            CoCoDataValue.For(typeof(T));

            var list = EventContext<T>.Subscribers;
            int index = Find(list, listener);
            if (index >= 0) return list[index].Address;
            var pending = EventContext<T>.PendingAdds;
            index = Find(pending, listener);
            if (index >= 0) return pending[index].Address;

            var newNode = new EventContext<T>.SubNode
            {
                Priority = priority,
                ListenerRef = new WeakReference<ICoCoEventListener<T>>(listener),
                IsPendingRemove = false
            };

            if (EventContext<T>.IsBroadcasting)
            {
                pending.Add(newNode);
            }
            else
            {
                InsertIntoSubscribers(newNode);
            }
            return newNode.Address;
        }

        /// <summary>取消订阅并立即作废其回信地址。</summary>
        public static void Unsubscribe<T>(ICoCoEventListener<T> listener)
        {
            if (listener == null) return;

            var pending = EventContext<T>.PendingAdds;
            int index = Find(pending, listener);
            if (index >= 0) pending.RemoveAt(index);
            var list = EventContext<T>.Subscribers;
            index = Find(list, listener);
            if (index < 0) return;
            if (EventContext<T>.IsBroadcasting)
            {
                var node = list[index];
                MarkNodeForRemoval(index, ref node);
            }
            else list.RemoveAt(index);
        }

        /// <summary>普通脚本同步发布，Logic、Operator 及其同步调用在 Tick 提交后按序发布。</summary>
        /// <param name="value">按确切类型派发的纯数据。每个监听者收到独立副本。</param>
        /// <param name="to">指定唯一收件地址，省略时广播。无效地址不会转为广播。</param>
        /// <param name="replyTo">为接收方指定回信地址。Host 发件默认使用其当前时间线地址。</param>
        public static void Publish<T>(T value, CoCoEventAddress? to = null, CoCoEventAddress? replyTo = null)
        {
            CoCoDataValue.For(typeof(T));
            if (_current.Sink != null)
            {
                _current.Sink.Stage(value, to, replyTo);
                return;
            }

            // 即使首个监听者持有并修改原列表，后续监听者仍收到发布时的内容。
            var snapshot = CoCoDataValue.Copy(value);
            EventContext<T>.BroadcastDepth++;
            var list = EventContext<T>.Subscribers;

            try
            {
                // 先让所有 Host 记录收件顺序，防止普通回调中的嵌套发布超车。
                foreach (var receiver in Receivers) receiver.Accept(snapshot, to, replyTo);
                for (int i = 0; i < list.Count; i++)
                {
                    var node = list[i];
                    if (node.IsPendingRemove) continue;
                    if (to.HasValue && !node.Address.Equals(to.Value)) continue;

                    if (node.ListenerRef.TryGetTarget(out var listener))
                    {
                        if (IsDestroyedListener?.Invoke(listener) == true)
                        {
                            MarkNodeForRemoval(i, ref node);
                            continue;
                        }
                        var copy = CoCoDataValue.Copy(snapshot);
                        try
                        {
                            using var scope = new Scope(null, replyTo);
                            listener.OnEvent(in copy);
                        }
                        catch (Exception ex)
                        {
                            string error = $"[EventBus] 执行 {typeof(T).Name} 回调时发生异常: {ex}";
                            if (typeof(T) == typeof(CoCoLogEvent)) CoCoLog.ErrorSink?.Invoke(error);
                            else CoCoLog.Error(error);
                        }
                    }
                    else
                    {
                        MarkNodeForRemoval(i, ref node);
                    }
                }
            }
            finally
            {
                EventContext<T>.BroadcastDepth--;
                if (EventContext<T>.BroadcastDepth == 0)
                {
                    if (EventContext<T>.PendingAdds.Count > 0 || EventContext<T>.NeedsCleanup)
                    {
                        Flush<T>();
                    }
                }
            }
        }

        #endregion

        // 只有当前同步调用栈可以写入候选帧，异步延续不继承发件权限。
        #region Internal Logic

        [ThreadStatic] private static (ICoCoEventSink Sink, CoCoEventAddress? Sender) _current;
        internal static Predicate<object> IsDestroyedListener { get; set; }

        private static readonly List<ICoCoEventReceiver> Receivers = new List<ICoCoEventReceiver>();
        internal static void AddReceiver(ICoCoEventReceiver receiver) => Receivers.Add(receiver);
        internal static void RemoveReceiver(ICoCoEventReceiver receiver) => Receivers.Remove(receiver);

        internal readonly struct Scope : IDisposable
        {
            private readonly (ICoCoEventSink Sink, CoCoEventAddress? Sender) _previous;

            internal Scope(ICoCoEventSink sink, CoCoEventAddress? sender = null)
            {
                _previous = _current;
                _current = (sink, sender);
            }

            public void Dispose() => _current = _previous;
        }

        private static int Find<T>(List<EventContext<T>.SubNode> list, ICoCoEventListener<T> listener)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].IsPendingRemove && list[i].ListenerRef.TryGetTarget(out var current) &&
                    ReferenceEquals(current, listener)) return i;
            }
            return -1;
        }

        /// <summary>保存单种事件的订阅及派发期间的待处理变更。</summary>
        private static class EventContext<T>
        {
            /// <summary>保存一条弱引用订阅及其派发顺序。</summary>
            public struct SubNode
            {
                public int Priority;
                public WeakReference<ICoCoEventListener<T>> ListenerRef;
                public bool IsPendingRemove;
                public CoCoEventAddress Address => new CoCoEventAddress(ListenerRef);
            }

            public static readonly List<SubNode> Subscribers = new List<SubNode>();
            public static readonly List<SubNode> PendingAdds = new List<SubNode>();

            public static int BroadcastDepth;
            public static bool IsBroadcasting => BroadcastDepth > 0;
            public static bool NeedsCleanup;
        }

        private static void MarkNodeForRemoval<T>(int index, ref EventContext<T>.SubNode node)
        {
            node.IsPendingRemove = true;
            EventContext<T>.Subscribers[index] = node;
            EventContext<T>.NeedsCleanup = true;
        }

        private static void InsertIntoSubscribers<T>(EventContext<T>.SubNode newNode)
        {
            var list = EventContext<T>.Subscribers;
            int insertIndex = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (newNode.Priority > list[i].Priority) break;
                insertIndex++;
            }
            list.Insert(insertIndex, newNode);
        }

        private static void Flush<T>()
        {
            var list = EventContext<T>.Subscribers;

            if (EventContext<T>.NeedsCleanup)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i].IsPendingRemove)
                    {
                        list.RemoveAt(i);
                    }
                }
                EventContext<T>.NeedsCleanup = false;
            }

            var pendingAdds = EventContext<T>.PendingAdds;
            if (pendingAdds.Count > 0)
            {
                foreach (var pendingAdd in pendingAdds)
                {
                    InsertIntoSubscribers(pendingAdd);
                }
                pendingAdds.Clear();
            }
        }
    }

    internal interface ICoCoEventSink
    {
        void Stage<T>(T value, CoCoEventAddress? to, CoCoEventAddress? replyTo);
    }

    internal interface ICoCoEventReceiver
    {
        void Accept<T>(T value, CoCoEventAddress? to, CoCoEventAddress? replyTo);
    }

    #endregion
}
