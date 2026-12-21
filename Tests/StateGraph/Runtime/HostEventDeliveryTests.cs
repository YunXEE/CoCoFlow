using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using NUnit.Framework;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class HostEventDeliveryTests
    {
        [Test]
        public void RetryReadsSameSealedValuesAndLaterInputWaitsForNextTick()
        {
            var events = new StateEvents(2);
            var first = Tick(1);
            var tags = new List<string> { "火", "", "火" };
            Assert.IsTrue(events.Receive(tags, null, 1));
            tags.Clear();
            Assert.IsFalse(events.Receive(tags, null, 1));
            var listener = new TagListener();
            events.Seal(first);
            Assert.IsTrue(events.Receive(tags, null, 1));
            events.Deliver(listener);
            events.Seal(first);
            events.Deliver(listener);
            events.Seal(Tick(2));
            events.Deliver(listener);
            events.Seal(Tick(3));
            events.Deliver(listener);
            CollectionAssert.AreEqual(new[] { "火,,火", "火,,火", "" }, listener.Received);
        }

        [Test]
        public void TimelineResetDiscardsOldAndPendingEventsEvenWhenTickIsReused()
        {
            var events = new StateEvents(1);
            var tick = Tick(1);
            var listener = new TagListener();
            Assert.IsTrue(events.Receive(new List<string> { "已封存" }, null, 1));
            events.Seal(tick);
            Assert.IsTrue(events.Receive(new List<string> { "未封存" }, null, 1));
            events.Invalidate();
            events.Deliver(listener);
            Assert.IsTrue(events.Receive(new List<string> { "新时间线" }, null, 1));
            events.Seal(tick);
            events.Deliver(listener);
            events.Seal(Tick(2));
            events.Deliver(listener);
            CollectionAssert.AreEqual(new[] { "新时间线" }, listener.Received);
        }

        private static TickFrame Tick(ulong tick)
        {
            Assert.IsTrue(TimelineId.TryCreate(1, 47, out var timeline));
            Assert.IsTrue(ClockDomainId.TryCreate(1, out var clock));
            Assert.IsTrue(TimelinePosition.TryCreate(tick * 0.016, out var position));
            Assert.IsTrue(TickFrame.TryCreate(0.016, timeline, position, new TimelineTick(tick), clock,
                new ExecutionSequence(tick), new TimelineEpoch(1), out var frame, out _));
            return frame;
        }

        private sealed class TagListener : ICoCoEventListener<List<string>>
        {
            internal readonly List<string> Received = new List<string>();

            public void OnEvent(in List<string> value)
            {
                Received.Add(string.Join(",", value));
                value.Clear();
            }
        }
    }
}
