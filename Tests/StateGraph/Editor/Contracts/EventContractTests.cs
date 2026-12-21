using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using NUnit.Framework;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class EventContractTests
    {
        [Test]
        public void DefaultValuesNeverRepresentValidDeliveryOrSuccess()
        {
            Assert.AreEqual(EventDeliveryMode.None, default(EventDeliveryMode));
            Assert.AreEqual(EventReliability.None, default(EventReliability));
            Assert.AreEqual(InboxEnqueueResult.None, default(InboxEnqueueResult));
            Assert.IsFalse(default(GraphEventEnvelope).IsValid);
            Assert.IsFalse(default(EventPacket<int>).IsValid);
        }

        [Test]
        public void ReliablePacketKeepsItsOwnSnapshotAcrossReads()
        {
            Assert.IsTrue(EventDomainId.TryCreate(1, out var domain));
            Assert.IsTrue(EventTypeId.TryCreate(1, 1, out var type));
            Assert.IsTrue(GraphInstanceId.TryCreate(1, out var host));
            Assert.IsTrue(EventSequence.TryCreate(1, out var sequence));
            Assert.IsTrue(GraphEventEnvelope.TryCreate(type, domain, host, host, default, default, sequence,
                EventDeliveryMode.Targeted, EventReliability.Reliable, default, default, default, out var envelope));
            var tags = new List<string> { "火", "", "火" };
            Assert.IsTrue(EventPacket<List<string>>.TryCreate(envelope, tags, out var packet));
            tags.Clear();
            packet.Payload.Clear();
            CollectionAssert.AreEqual(new[] { "火", "", "火" }, packet.Payload);
        }

        [Test]
        public void OverflowInvalidatesWholeCandidateAndClearDiscardsItWithoutConsumingSequences()
        {
            var events = new StateEvents(2);
            events.Stage(1);
            events.Stage("二");
            Assert.IsTrue(events.TryReserveSequences(5, out var first, out var last, out _));
            Assert.AreEqual(6UL, first.Value);
            Assert.AreEqual(7UL, last.Value);
            Assert.IsFalse(events.HasWriteFault);
            events.Stage(3);
            Assert.IsTrue(events.HasWriteFault);
            Assert.AreEqual(2, events.Count);
            events.Clear();
            Assert.IsFalse(events.HasWriteFault);
            Assert.Zero(events.Count);
            events.Stage(4);
            Assert.IsTrue(events.TryReserveSequences(5, out first, out last, out _));
            Assert.AreEqual(6UL, first.Value);
            Assert.AreEqual(6UL, last.Value);
        }

        [Test]
        public void SequenceOverflowIsDetectedBeforeAnyDelivery()
        {
            var events = new StateEvents(2);
            events.Stage(1);
            events.Stage(2);
            Assert.IsFalse(events.TryReserveSequences(ulong.MaxValue - 1, out _, out _, out var diagnostic));
            Assert.AreEqual(CoCoDiagnosticCode.EventSequenceExhausted, diagnostic.Code);
        }

        [Test]
        public void CommittedEventsKeepCrossTypeOrderAddressAndOriginalValues()
        {
            var agent = new CoCoEventAgent();
            var received = new List<string>();
            var address = agent.Subscribe((in List<string> values) => received.AddRange(values));
            agent.Subscribe((in List<string> values) => received.Add("旁观"));
            agent.Subscribe((in int value) => received.Add(value.ToString()));
            try
            {
                var events = new StateEvents(3);
                var payload = new List<string> { "甲" };
                events.Stage(payload, address);
                payload[0] = "乙";
                events.Stage(2);
                events.Stage(payload, address);
                payload.Clear();
                Assert.IsEmpty(received);
                Assert.IsTrue(events.TryReserveSequences(0, out var first, out _, out _));
                Assert.IsTrue(GraphInstanceId.TryCreate(1, out var id));
                Assert.IsTrue(TimelineId.TryCreate(1, 47, out var timeline));
                Assert.IsTrue(ClockDomainId.TryCreate(1, out var clock));
                Assert.IsTrue(TimelinePosition.TryCreate(0.016, out var position));
                Assert.IsTrue(TickFrame.TryCreate(0.016, timeline, position, new TimelineTick(1), clock,
                    new ExecutionSequence(1), new TimelineEpoch(1), out var tick, out _));
                Assert.IsTrue(events.PublishCommitted(id, tick, first, null, default, out var diagnostic), diagnostic.Message);
                CollectionAssert.AreEqual(new[] { "甲", "2", "乙" }, received);
            }
            finally
            {
                agent.UnsubscribeAll();
            }
        }

        [Test]
        public void NumericEventsAllocateNothingAfterWarmup()
        {
            var events = new StateEvents(2);
            for (int i = 0; i < 100; ++i) StageAndDiscard();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; ++i) StageAndDiscard();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.AreEqual(0L, allocated);

            void StageAndDiscard()
            {
                events.Stage(42);
                events.Stage(0.5f);
                events.Clear();
            }
        }
    }
}
