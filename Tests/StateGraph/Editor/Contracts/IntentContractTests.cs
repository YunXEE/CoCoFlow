using System;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using NUnit.Framework;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class IntentContractTests
    {
        [Test]
        public void EmptyIntentLayoutFreezesAndProducesAValidEmptyFrame()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(1UL);
            var layout = new IntentFrameLayout(layoutId, 0);

            Assert.AreEqual(0, layout.Count);
            Assert.AreEqual(0, layout.Capacity);
            Assert.IsTrue(layout.Freeze(out CoCoDiagnostic freezeDiagnostic));
            Assert.IsTrue(freezeDiagnostic.IsNone);
            Assert.IsTrue(layout.TryCreateRuntime(
                GraphId(900UL),
                0,
                out IntentFrameRuntime runtime,
                out CoCoDiagnostic createDiagnostic),
                createDiagnostic.Message);
            Assert.IsTrue(runtime.FreezeBindings(out CoCoDiagnostic bindingDiagnostic));
            Assert.IsTrue(bindingDiagnostic.IsNone);
            Assert.IsTrue(runtime.TryBegin(
                IntentHeader(layoutId, 1UL, 1UL),
                out CoCoDiagnostic beginDiagnostic),
                beginDiagnostic.Message);
            Assert.IsTrue(runtime.TryFreeze(out CoCoDiagnostic frameDiagnostic));
            Assert.IsTrue(frameDiagnostic.IsNone);
            Assert.IsTrue(runtime.Frame.IsFrozen);

            runtime.Dispose();
        }

        [Test]
        public void IntentLayoutRequiresReducerAndFreezesRegistration()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(1UL);
            IntentId intentId = CreateIntentId(10UL);
            var layout = new IntentFrameLayout(layoutId, 1);

            Assert.IsFalse(layout.TryRegister(
                intentId,
                2,
                (IIntentReducerFactory<TestIntent, OrderedIntentReducer>)null,
                out IntentHandle<TestIntent> missingReducerHandle,
                out CoCoDiagnostic missingReducerDiagnostic));
            Assert.IsFalse(missingReducerHandle.IsValid);
            Assert.AreEqual(CoCoDiagnosticCode.MissingIntentReducer, missingReducerDiagnostic.Code);

            Assert.IsTrue(layout.TryRegister(
                intentId,
                3,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> handle,
                out CoCoDiagnostic registerDiagnostic));
            Assert.IsTrue(registerDiagnostic.IsNone);
            Assert.IsTrue(handle.IsValid);
            Assert.IsTrue(layout.Freeze(out CoCoDiagnostic freezeDiagnostic));
            Assert.IsTrue(freezeDiagnostic.IsNone);

            Assert.IsFalse(layout.TryRegister(
                CreateIntentId(11UL),
                1,
                new OrderedIntentReducerFactory(),
                out _,
                out CoCoDiagnostic frozenDiagnostic));
            Assert.AreEqual(CoCoDiagnosticCode.RegistryFrozen, frozenDiagnostic.Code);
        }

        [Test]
        public void IntentArbitrationUsesPresenceAndDeterministicPriorityOrder()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(2UL);
            var layout = new IntentFrameLayout(layoutId, 2);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(20UL),
                3,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> orderedHandle,
                out _));
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(21UL),
                1,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> absentHandle,
                out _));
            Assert.IsTrue(layout.Freeze(out _));

            GraphInstanceId graphInstanceId = GraphId(900UL);
            Assert.IsTrue(layout.TryCreateRuntime(
                graphInstanceId,
                3,
                out IntentFrameRuntime runtime,
                out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                orderedHandle,
                10,
                out IntentSourceRequirement<TestIntent> highRequirement));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                orderedHandle,
                0,
                out IntentSourceRequirement<TestIntent> lowRequirement));
            Assert.IsTrue(runtime.TryBindSource(
                highRequirement,
                new CountingIntentSource(3),
                out IntentSourceBinding<TestIntent> highEarlier,
                out _));
            Assert.IsTrue(runtime.TryBindSource(
                lowRequirement,
                new CountingIntentSource(1),
                out IntentSourceBinding<TestIntent> low,
                out _));
            Assert.IsTrue(runtime.TryBindSource(
                highRequirement,
                new CountingIntentSource(2),
                out IntentSourceBinding<TestIntent> highLater,
                out _));
            Assert.IsTrue(runtime.FreezeBindings(out _));
            StateFlowFrameHeader header = IntentHeader(layoutId, 1UL, 1UL);
            Assert.IsTrue(runtime.TryBegin(header, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed, runtime.TrySample(low, header.TickFrame));
            Assert.AreEqual(
                IntentSourceSampleResult.Contributed,
                runtime.TrySample(highLater, header.TickFrame));
            Assert.AreEqual(
                IntentSourceSampleResult.Contributed,
                runtime.TrySample(highEarlier, header.TickFrame));
            Assert.IsTrue(runtime.TryFreeze(out _));

            Assert.IsTrue(runtime.Frame.TryGet(orderedHandle, out TestIntent resolved));
            Assert.AreEqual(321, resolved.Value);
            Assert.IsFalse(runtime.Frame.IsPresent(absentHandle));
            Assert.IsFalse(runtime.Frame.TryGet(absentHandle, out _));
            Assert.AreEqual(header, runtime.Frame.Header);
        }

        [Test]
        public void IntentSourceBindingSamplesAtMostOncePerStartedTick()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(5UL);
            var layout = new IntentFrameLayout(layoutId, 1);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(31UL),
                1,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> handle,
                out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                handle,
                priority: 10,
                out IntentSourceRequirement<TestIntent> requirement));
            Assert.IsTrue(layout.Freeze(out _));

            var separateLayout = new IntentFrameLayout(layoutId, 1);
            Assert.IsTrue(separateLayout.TryRegister(
                CreateIntentId(31UL),
                1,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> foreignHandle,
                out _));
            Assert.IsTrue(separateLayout.Freeze(out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                foreignHandle,
                priority: 10,
                out IntentSourceRequirement<TestIntent> foreignRequirement));

            var source = new CountingIntentSource(7);
            GraphInstanceId graphInstanceId = GraphId(900UL);
            Assert.IsTrue(layout.TryCreateRuntime(
                graphInstanceId,
                2,
                out IntentFrameRuntime runtime,
                out _));
            Assert.IsFalse(layout.TryCreateRuntime(graphInstanceId, 2, out _, out _));
            Assert.IsFalse(runtime.TryBindSource(
                foreignRequirement,
                new CountingIntentSource(99),
                out _,
                out _));
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                source,
                out IntentSourceBinding<TestIntent> binding,
                out _));
            Assert.IsFalse(runtime.TryBindSource(requirement, source, out _, out _));
            Assert.IsFalse(runtime.TryBindSource(
                requirement,
                new CountingIntentSource(8),
                out _,
                out CoCoDiagnostic capacityDiagnostic));
            Assert.AreEqual(
                CoCoDiagnosticCode.InvalidIntentContribution,
                capacityDiagnostic.Code);
            Assert.IsTrue(runtime.FreezeBindings(out _));
            StateFlowFrameHeader header = IntentHeader(layoutId, 1UL, 1UL);

            Assert.AreEqual(
                IntentSourceSampleResult.ArbiterNotCollecting,
                runtime.TrySample(binding, header.TickFrame));
            Assert.AreEqual(0, source.SampleCount);

            Assert.IsTrue(runtime.TryBegin(header, out _));
            Assert.AreEqual(
                IntentSourceSampleResult.Contributed,
                runtime.TrySample(binding, header.TickFrame));
            Assert.AreEqual(
                IntentSourceSampleResult.AlreadySampled,
                runtime.TrySample(binding, header.TickFrame));
            Assert.AreEqual(1, source.SampleCount);
            Assert.IsTrue(runtime.TryFreeze(out _));
            Assert.IsTrue(runtime.Frame.TryGet(handle, out TestIntent first));
            Assert.AreEqual(7, first.Value);

            Assert.IsFalse(runtime.TryBegin(header, out _));
            Assert.IsFalse(runtime.TryBegin(IntentHeader(layoutId, 1UL, 1UL, 2UL), out _));
            Assert.IsFalse(runtime.TryBegin(IntentHeader(layoutId, 0UL, 1UL, 3UL), out _));
            header = IntentHeader(layoutId, 2UL, 1UL);
            Assert.IsTrue(runtime.TryBegin(header, out _));
            Assert.AreEqual(
                IntentSourceSampleResult.Contributed,
                runtime.TrySample(binding, header.TickFrame));
            Assert.AreEqual(2, source.SampleCount);
            Assert.IsTrue(runtime.TryFreeze(out _));

            runtime.Dispose();
            Assert.IsTrue(runtime.IsDisposed);
            Assert.IsFalse(runtime.TryBegin(IntentHeader(layoutId, 3UL, 1UL), out _));
            Assert.IsTrue(layout.TryCreateRuntime(graphInstanceId, 0, out IntentFrameRuntime replacement, out _));
            replacement.Dispose();
        }

        [Test]
        public void ReducerFactoryCreatesIndependentValueReducersPerGraphRuntime()
        {
            var factory = new StatefulReducerFactory();
            FrameLayoutId layoutId = CreateFrameLayoutId(51UL);
            var layout = new IntentFrameLayout(layoutId, 1);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(51UL),
                2,
                factory,
                out IntentHandle<TestIntent> handle,
                out _));
            Assert.IsTrue(layout.Freeze(out _));

            Assert.IsTrue(layout.TryCreateRuntime(GraphId(951UL), 2, out IntentFrameRuntime first, out _));
            Assert.IsTrue(layout.TryCreateRuntime(GraphId(952UL), 2, out IntentFrameRuntime second, out _));
            BindTwoSources(first, handle, out IntentSourceBinding<TestIntent> firstA,
                out IntentSourceBinding<TestIntent> firstB);
            BindTwoSources(second, handle, out IntentSourceBinding<TestIntent> secondA,
                out IntentSourceBinding<TestIntent> secondB);
            Assert.AreEqual(2, factory.CreateCount);

            StateFlowFrameHeader firstHeader = IntentHeader(layoutId, 1UL, 1UL, GraphId(951UL));
            Assert.IsTrue(first.TryBegin(firstHeader, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed,
                first.TrySample(firstA, firstHeader.TickFrame));
            Assert.AreEqual(IntentSourceSampleResult.Contributed,
                first.TrySample(firstB, firstHeader.TickFrame));
            Assert.IsTrue(first.TryFreeze(out _));

            StateFlowFrameHeader secondHeader = IntentHeader(layoutId, 1UL, 1UL, GraphId(952UL));
            Assert.IsTrue(second.TryBegin(secondHeader, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed, second.TrySample(secondA, secondHeader.TickFrame));
            Assert.AreEqual(IntentSourceSampleResult.Contributed, second.TrySample(secondB, secondHeader.TickFrame));
            Assert.IsTrue(second.TryFreeze(out _));

            Assert.IsTrue(first.Frame.TryGet(handle, out TestIntent firstValue));
            Assert.IsTrue(second.Frame.TryGet(handle, out TestIntent secondValue));
            Assert.AreEqual(103, firstValue.Value);
            Assert.AreEqual(103, secondValue.Value);
        }

        [Test]
        public void IntentFrameInvalidatesOnBeginCancelTimelineResetAndDispose()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(52UL);
            var layout = new IntentFrameLayout(layoutId, 1);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(52UL),
                1,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> handle,
                out _));
            Assert.IsTrue(layout.Freeze(out _));
            GraphInstanceId owner = GraphId(953UL);
            Assert.IsTrue(layout.TryCreateRuntime(owner, 1, out IntentFrameRuntime runtime, out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                handle,
                0,
                out IntentSourceRequirement<TestIntent> requirement));
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                new CountingIntentSource(7),
                out IntentSourceBinding<TestIntent> binding,
                out _));
            Assert.IsTrue(runtime.FreezeBindings(out _));

            StateFlowFrameHeader first = IntentHeader(layoutId, 1UL, 1UL, owner);
            Assert.IsTrue(runtime.TryBegin(first, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed, runtime.TrySample(binding, first.TickFrame));
            Assert.IsTrue(runtime.TryFreeze(out _));
            Assert.IsTrue(runtime.Frame.IsFrozen);

            StateFlowFrameHeader second = IntentHeader(layoutId, 2UL, 1UL, owner);
            Assert.IsTrue(runtime.TryBegin(second, out _));
            Assert.IsFalse(runtime.Frame.IsFrozen);
            Assert.IsFalse(runtime.Frame.TryGet(handle, out _));
            Assert.IsTrue(runtime.CancelCollection());
            Assert.IsFalse(runtime.Frame.IsFrozen);
            Assert.IsFalse(runtime.TryBegin(second, out _));

            StateFlowFrameHeader third = IntentHeader(layoutId, 3UL, 1UL, owner);
            Assert.IsTrue(runtime.TryBegin(third, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed, runtime.TrySample(binding, third.TickFrame));
            Assert.IsTrue(runtime.TryFreeze(out _));
            Assert.IsTrue(runtime.TryResetForTimelineChange());
            Assert.IsFalse(runtime.Frame.IsFrozen);

            runtime.Dispose();
            Assert.IsFalse(runtime.Frame.IsFrozen);
        }

        [Test]
        public void RejectedSampleOutsideCollectionPreservesFrozenIntentFrame()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(520UL);
            var layout = new IntentFrameLayout(layoutId, 1);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(520UL),
                1,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> handle,
                out _));
            Assert.IsTrue(layout.Freeze(out _));
            GraphInstanceId owner = GraphId(9520UL);
            Assert.IsTrue(layout.TryCreateRuntime(owner, 1, out IntentFrameRuntime runtime, out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                handle,
                0,
                out IntentSourceRequirement<TestIntent> requirement));
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                new CountingIntentSource(7),
                out IntentSourceBinding<TestIntent> binding,
                out _));
            Assert.IsTrue(runtime.FreezeBindings(out _));

            StateFlowFrameHeader header = IntentHeader(layoutId, 1UL, 1UL, owner);
            Assert.IsTrue(runtime.TryBegin(header, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed, runtime.TrySample(binding, header.TickFrame));
            Assert.IsTrue(runtime.TryFreeze(out _));
            Assert.IsTrue(runtime.Frame.TryGet(handle, out TestIntent before));

            Assert.AreEqual(
                IntentSourceSampleResult.ArbiterNotCollecting,
                runtime.TrySample(binding, header.TickFrame));
            Assert.IsTrue(runtime.Frame.IsFrozen);
            Assert.AreEqual(header, runtime.Frame.Header);
            Assert.IsTrue(runtime.Frame.TryGet(handle, out TestIntent after));
            Assert.AreEqual(before.Value, after.Value);
        }

        [Test]
        public void UserCallbackExceptionsCancelCollection()
        {
            FrameLayoutId sourceLayoutId = CreateFrameLayoutId(56UL);
            var sourceLayout = new IntentFrameLayout(sourceLayoutId, 1);
            Assert.IsTrue(sourceLayout.TryRegister(
                CreateIntentId(56UL),
                1,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> sourceHandle,
                out _));
            Assert.IsTrue(sourceLayout.Freeze(out _));
            GraphInstanceId sourceOwner = GraphId(968UL);
            Assert.IsTrue(sourceLayout.TryCreateRuntime(
                sourceOwner,
                1,
                out IntentFrameRuntime sourceRuntime,
                out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                sourceHandle,
                0,
                out IntentSourceRequirement<TestIntent> sourceRequirement));
            var sourceException = new InvalidOperationException("source failure");
            Assert.IsTrue(sourceRuntime.TryBindSource(
                sourceRequirement,
                new ThrowingIntentSource(sourceException),
                out IntentSourceBinding<TestIntent> sourceBinding,
                out _));
            Assert.IsTrue(sourceRuntime.FreezeBindings(out _));
            StateFlowFrameHeader sourceHeader = IntentHeader(sourceLayoutId, 1UL, 1UL, sourceOwner);
            Assert.IsTrue(sourceRuntime.TryBegin(sourceHeader, out _));
            Assert.AreSame(sourceException, Assert.Throws<InvalidOperationException>(
                () => sourceRuntime.TrySample(sourceBinding, sourceHeader.TickFrame)));
            Assert.IsFalse(sourceRuntime.IsCollecting);
            Assert.IsFalse(sourceRuntime.Frame.IsFrozen);

            FrameLayoutId reducerLayoutId = CreateFrameLayoutId(58UL);
            var reducerLayout = new IntentFrameLayout(reducerLayoutId, 1);
            Assert.IsTrue(reducerLayout.TryRegister(
                CreateIntentId(58UL),
                2,
                new ThrowOnceReducerFactory(),
                out IntentHandle<TestIntent> reducerHandle,
                out _));
            Assert.IsTrue(reducerLayout.Freeze(out _));
            GraphInstanceId reducerOwner = GraphId(971UL);
            Assert.IsTrue(reducerLayout.TryCreateRuntime(
                reducerOwner,
                2,
                out IntentFrameRuntime reducerRuntime,
                out _));
            BindTwoSources(reducerRuntime, reducerHandle,
                out IntentSourceBinding<TestIntent> reducerA,
                out IntentSourceBinding<TestIntent> reducerB);
            StateFlowFrameHeader reducerHeader = IntentHeader(reducerLayoutId, 1UL, 1UL, reducerOwner);
            Assert.IsTrue(reducerRuntime.TryBegin(reducerHeader, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed,
                reducerRuntime.TrySample(reducerA, reducerHeader.TickFrame));
            Assert.AreEqual(IntentSourceSampleResult.Contributed,
                reducerRuntime.TrySample(reducerB, reducerHeader.TickFrame));
            Assert.AreEqual("reducer failure", Assert.Throws<InvalidOperationException>(
                () => reducerRuntime.TryFreeze(out _)).Message);
            Assert.IsFalse(reducerRuntime.IsCollecting);

            StateFlowFrameHeader reducerRetry = IntentHeader(reducerLayoutId, 2UL, 1UL, reducerOwner);
            Assert.IsTrue(reducerRuntime.TryBegin(reducerRetry, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed,
                reducerRuntime.TrySample(reducerA, reducerRetry.TickFrame));
            Assert.AreEqual(IntentSourceSampleResult.Contributed,
                reducerRuntime.TrySample(reducerB, reducerRetry.TickFrame));
            Assert.AreEqual("reducer failure", Assert.Throws<InvalidOperationException>(
                () => reducerRuntime.TryFreeze(out _)).Message);
            Assert.IsFalse(reducerRuntime.IsCollecting);
            Assert.IsFalse(reducerRuntime.Frame.IsFrozen);
        }

        [Test]
        public void CallbackReentryIsRejectedAndDisposeIsDeferredUntilCallbackReturns()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(59UL);
            var layout = new IntentFrameLayout(layoutId, 1);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(59UL),
                2,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> handle,
                out _));
            Assert.IsTrue(layout.Freeze(out _));
            GraphInstanceId owner = GraphId(972UL);
            Assert.IsTrue(layout.TryCreateRuntime(owner, 2, out IntentFrameRuntime runtime, out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                handle,
                0,
                out IntentSourceRequirement<TestIntent> requirement));
            var source = new ReentrantIntentSource();
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                source,
                out IntentSourceBinding<TestIntent> binding,
                out _));
            Assert.IsTrue(runtime.FreezeBindings(out _));
            source.Runtime = runtime;
            source.ReentrantHeader = IntentHeader(layoutId, 2UL, 1UL, owner);
            source.SourceBinding = binding;
            StateFlowFrameHeader header = IntentHeader(layoutId, 1UL, 1UL, owner);
            Assert.IsTrue(runtime.TryBegin(header, out _));
            Assert.AreEqual(IntentSourceSampleResult.Contributed, runtime.TrySample(binding, header.TickFrame));
            Assert.IsFalse(source.BeginResult);
            Assert.IsFalse(source.FreezeResult);
            Assert.IsFalse(source.CancelResult);
            Assert.AreEqual(IntentSourceSampleResult.InvalidBinding, source.SampleResult);
            Assert.IsTrue(runtime.TryFreeze(out _));

            Assert.IsTrue(layout.TryCreateRuntime(GraphId(973UL), 1, out IntentFrameRuntime disposingRuntime,
                out _));
            var disposingSource = new DisposingIntentSource();
            Assert.IsTrue(disposingRuntime.TryBindSource(
                requirement,
                disposingSource,
                out IntentSourceBinding<TestIntent> disposingBinding,
                out _));
            Assert.IsTrue(disposingRuntime.FreezeBindings(out _));
            disposingSource.Runtime = disposingRuntime;
            StateFlowFrameHeader disposingHeader = IntentHeader(layoutId, 1UL, 1UL, GraphId(973UL));
            Assert.IsTrue(disposingRuntime.TryBegin(disposingHeader, out _));
            Assert.AreEqual(IntentSourceSampleResult.InvalidBinding,
                disposingRuntime.TrySample(disposingBinding, disposingHeader.TickFrame));
            Assert.IsTrue(disposingSource.ReturnedFromDispose);
            Assert.IsTrue(disposingRuntime.IsDisposed);
            Assert.IsFalse(disposingRuntime.IsCollecting);
            Assert.IsFalse(disposingRuntime.Frame.IsFrozen);
        }

        [Test]
        public void ReducerDisposeRequestStopsLaterReducersAndInvalidatesPartialFrame()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(62UL);
            var layout = new IntentFrameLayout(layoutId, 2);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(62UL),
                2,
                new DisposingReducerFactory(),
                out IntentHandle<TestIntent> disposingHandle,
                out _));
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(63UL),
                2,
                new CountingReducerFactory(),
                out IntentHandle<TestIntent> countingHandle,
                out _));
            Assert.IsTrue(layout.Freeze(out _));
            GraphInstanceId owner = GraphId(976UL);
            Assert.IsTrue(layout.TryCreateRuntime(owner, 4, out IntentFrameRuntime runtime, out _));
            BindTwoSourcesWithoutFreezing(runtime, disposingHandle,
                out IntentSourceBinding<TestIntent> disposingA,
                out IntentSourceBinding<TestIntent> disposingB);
            BindTwoSourcesWithoutFreezing(runtime, countingHandle,
                out IntentSourceBinding<TestIntent> countingA,
                out IntentSourceBinding<TestIntent> countingB);
            Assert.IsTrue(runtime.FreezeBindings(out _));

            DisposingIntentReducer.Runtime = runtime;
            DisposingIntentReducer.ReduceCount = 0;
            CountingIntentReducer.ReduceCount = 0;
            try
            {
                StateFlowFrameHeader header = IntentHeader(layoutId, 1UL, 1UL, owner);
                Assert.IsTrue(runtime.TryBegin(header, out _));
                Assert.AreEqual(IntentSourceSampleResult.Contributed,
                    runtime.TrySample(disposingA, header.TickFrame));
                Assert.AreEqual(IntentSourceSampleResult.Contributed,
                    runtime.TrySample(disposingB, header.TickFrame));
                Assert.AreEqual(IntentSourceSampleResult.Contributed,
                    runtime.TrySample(countingA, header.TickFrame));
                Assert.AreEqual(IntentSourceSampleResult.Contributed,
                    runtime.TrySample(countingB, header.TickFrame));

                Assert.IsFalse(runtime.TryFreeze(out CoCoDiagnostic diagnostic));
                Assert.AreEqual(CoCoDiagnosticCode.InvalidLifecycleTransition, diagnostic.Code);
                Assert.IsTrue(runtime.IsDisposed);
                Assert.IsFalse(runtime.IsCollecting);
                Assert.IsFalse(runtime.Frame.IsFrozen);
                Assert.AreEqual(1, DisposingIntentReducer.ReduceCount);
                Assert.AreEqual(0, CountingIntentReducer.ReduceCount);
            }
            finally
            {
                DisposingIntentReducer.Runtime = null;
                DisposingIntentReducer.ReduceCount = 0;
                CountingIntentReducer.ReduceCount = 0;
            }
        }

        [Test]
        public void ReducerFactoryReentryForTheSameGraphReturnsDeterministicDiagnostic()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(64UL);
            GraphInstanceId owner = GraphId(977UL);
            var layout = new IntentFrameLayout(layoutId, 1);
            var factory = new ReentrantReducerFactory(layout, owner);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(64UL),
                1,
                factory,
                out IntentHandle<TestIntent> handle,
                out _));
            Assert.IsTrue(handle.IsValid);
            Assert.IsTrue(layout.Freeze(out _));

            Assert.IsTrue(layout.TryCreateRuntime(owner, 0, out IntentFrameRuntime runtime, out _));
            Assert.IsFalse(factory.ReentrantCreateResult);
            Assert.AreEqual(CoCoDiagnosticCode.DuplicateIdentifier, factory.ReentrantDiagnostic.Code);
            runtime.Dispose();
        }

        [Test]
        public void IntentHotPathsAllocateNoManagedMemoryAfterWarmup()
        {
            FrameLayoutId layoutId = CreateFrameLayoutId(80UL);
            var layout = new IntentFrameLayout(layoutId, 1);
            Assert.IsTrue(layout.TryRegister(
                CreateIntentId(80UL),
                1,
                new OrderedIntentReducerFactory(),
                out IntentHandle<TestIntent> intentHandle,
                out _));
            Assert.IsTrue(layout.Freeze(out _));
            GraphInstanceId intentOwner = GraphId(900UL);
            Assert.IsTrue(layout.TryCreateRuntime(
                intentOwner,
                1,
                out IntentFrameRuntime intentRuntime,
                out _));
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                intentHandle,
                0,
                out IntentSourceRequirement<TestIntent> sourceRequirement));
            Assert.IsTrue(intentRuntime.TryBindSource(
                sourceRequirement,
                new CountingIntentSource(1),
                out IntentSourceBinding<TestIntent> sourceBinding,
                out _));
            Assert.IsTrue(intentRuntime.FreezeBindings(out _));
            var headers = new StateFlowFrameHeader[10100];
            for (int index = 0; index < headers.Length; index++)
            {
                headers[index] = IntentHeader(layoutId, (ulong)index + 1UL, 1UL);
            }

            bool succeeded = true;
            for (int index = 0; index < 100; index++)
            {
                succeeded &= RunIntentCycle(
                    intentRuntime,
                    sourceBinding,
                    headers[index],
                    intentHandle);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < 10000; index++)
            {
                succeeded &= RunIntentCycle(
                    intentRuntime,
                    sourceBinding,
                    headers[index + 100],
                    intentHandle);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.IsTrue(succeeded);
            Assert.AreEqual(0L, allocated);
        }

        private static void BindTwoSources(
            IntentFrameRuntime runtime,
            IntentHandle<TestIntent> handle,
            out IntentSourceBinding<TestIntent> first,
            out IntentSourceBinding<TestIntent> second)
        {
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                handle,
                0,
                out IntentSourceRequirement<TestIntent> requirement));
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                new CountingIntentSource(1),
                out first,
                out _));
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                new CountingIntentSource(2),
                out second,
                out _));
            Assert.IsTrue(runtime.FreezeBindings(out _));
        }

        private static void BindTwoSourcesWithoutFreezing(
            IntentFrameRuntime runtime,
            IntentHandle<TestIntent> handle,
            out IntentSourceBinding<TestIntent> first,
            out IntentSourceBinding<TestIntent> second)
        {
            Assert.IsTrue(IntentSourceRequirement<TestIntent>.TryCreate(
                handle,
                0,
                out IntentSourceRequirement<TestIntent> requirement));
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                new CountingIntentSource(1),
                out first,
                out _));
            Assert.IsTrue(runtime.TryBindSource(
                requirement,
                new CountingIntentSource(2),
                out second,
                out _));
        }

        private static bool RunIntentCycle(
            IntentFrameRuntime runtime,
            IntentSourceBinding<TestIntent> binding,
            StateFlowFrameHeader header,
            IntentHandle<TestIntent> handle)
        {
            return runtime.TryBegin(header, out _) &&
                   runtime.TrySample(binding, header.TickFrame) ==
                   IntentSourceSampleResult.Contributed &&
                   runtime.TryFreeze(out _) &&
                   runtime.Frame.TryGet(handle, out TestIntent resolved) &&
                   resolved.Value == 1;
        }

        private static StateFlowFrameHeader IntentHeader(
            FrameLayoutId layoutId,
            ulong tick,
            ulong epoch)
        {
            return IntentHeader(layoutId, tick, epoch, GraphId(900UL));
        }

        private static StateFlowFrameHeader IntentHeader(
            FrameLayoutId layoutId,
            ulong tick,
            ulong epoch,
            ulong executionSequence)
        {
            return IntentHeader(
                layoutId,
                tick,
                epoch,
                executionSequence,
                GraphId(900UL));
        }

        private static StateFlowFrameHeader IntentHeader(
            FrameLayoutId layoutId,
            ulong tick,
            ulong epoch,
            GraphInstanceId graphInstanceId)
        {
            return IntentHeader(layoutId, tick, epoch, tick, graphInstanceId);
        }

        private static StateFlowFrameHeader IntentHeader(
            FrameLayoutId layoutId,
            ulong tick,
            ulong epoch,
            ulong executionSequence,
            GraphInstanceId graphInstanceId)
        {
            Assert.IsTrue(TimelineId.TryCreate(1UL, 1UL, out TimelineId timelineId));
            Assert.IsTrue(TimelinePosition.TryCreate(tick, out TimelinePosition position));
            Assert.IsTrue(ClockDomainId.TryCreate(1UL, out ClockDomainId clockDomainId));
            Assert.IsTrue(TickFrame.TryCreate(
                1d / 60d,
                timelineId,
                position,
                new TimelineTick(tick),
                clockDomainId,
                new ExecutionSequence(executionSequence),
                new TimelineEpoch(epoch),
                out TickFrame tickFrame,
                out _));
            Assert.IsTrue(StateFlowFrameHeader.TryCreate(
                graphInstanceId,
                layoutId,
                StateFlowFrameKind.Intent,
                tickFrame,
                out StateFlowFrameHeader header));
            return header;
        }

        private static GraphInstanceId GraphId(ulong value)
        {
            Assert.IsTrue(GraphInstanceId.TryCreate(value, out GraphInstanceId id));
            return id;
        }

        private static FrameLayoutId CreateFrameLayoutId(ulong low)
        {
            Assert.IsTrue(FrameLayoutId.TryCreate(1UL, low, out FrameLayoutId id));
            return id;
        }

        private static IntentId CreateIntentId(ulong low)
        {
            Assert.IsTrue(IntentId.TryCreate(2UL, low, out IntentId id));
            return id;
        }

        private readonly struct TestIntent
        {
            public TestIntent(int value)
            {
                Value = value;
            }

            public int Value { get; }
        }

        private readonly struct OrderedIntentReducer : IIntentReducer<TestIntent>
        {
            public TestIntent Reduce(in TestIntent current, in TestIntent candidate)
            {
                return new TestIntent((current.Value * 10) + candidate.Value);
            }
        }

        private sealed class OrderedIntentReducerFactory :
            IIntentReducerFactory<TestIntent, OrderedIntentReducer>
        {
            public OrderedIntentReducer Create(GraphInstanceId graphInstanceId)
            {
                return new OrderedIntentReducer();
            }
        }

        private struct StatefulIntentReducer : IIntentReducer<TestIntent>
        {
            private int _reductionCount;

            public TestIntent Reduce(in TestIntent current, in TestIntent candidate)
            {
                _reductionCount++;
                return new TestIntent(current.Value + candidate.Value + (_reductionCount * 100));
            }
        }

        private sealed class StatefulReducerFactory :
            IIntentReducerFactory<TestIntent, StatefulIntentReducer>
        {
            public int CreateCount { get; private set; }

            public StatefulIntentReducer Create(GraphInstanceId graphInstanceId)
            {
                CreateCount++;
                return default;
            }
        }

        private struct ThrowOnceIntentReducer : IIntentReducer<TestIntent>
        {
            private bool _hasThrown;

            public TestIntent Reduce(in TestIntent current, in TestIntent candidate)
            {
                if (!_hasThrown)
                {
                    _hasThrown = true;
                    throw new InvalidOperationException("reducer failure");
                }

                return new TestIntent(current.Value + candidate.Value);
            }
        }

        private sealed class ThrowOnceReducerFactory :
            IIntentReducerFactory<TestIntent, ThrowOnceIntentReducer>
        {
            public ThrowOnceIntentReducer Create(GraphInstanceId graphInstanceId)
            {
                return default;
            }
        }

        private struct DisposingIntentReducer : IIntentReducer<TestIntent>
        {
            public static IntentFrameRuntime Runtime { get; set; }
            public static int ReduceCount { get; set; }

            public TestIntent Reduce(in TestIntent current, in TestIntent candidate)
            {
                ReduceCount++;
                Runtime.Dispose();
                return new TestIntent(current.Value + candidate.Value);
            }
        }

        private sealed class DisposingReducerFactory :
            IIntentReducerFactory<TestIntent, DisposingIntentReducer>
        {
            public DisposingIntentReducer Create(GraphInstanceId graphInstanceId)
            {
                return default;
            }
        }

        private struct CountingIntentReducer : IIntentReducer<TestIntent>
        {
            public static int ReduceCount { get; set; }

            public TestIntent Reduce(in TestIntent current, in TestIntent candidate)
            {
                ReduceCount++;
                return new TestIntent(current.Value + candidate.Value);
            }
        }

        private sealed class CountingReducerFactory :
            IIntentReducerFactory<TestIntent, CountingIntentReducer>
        {
            public CountingIntentReducer Create(GraphInstanceId graphInstanceId)
            {
                return default;
            }
        }

        private sealed class ReentrantReducerFactory :
            IIntentReducerFactory<TestIntent, OrderedIntentReducer>
        {
            private readonly IntentFrameLayout _layout;
            private readonly GraphInstanceId _graphInstanceId;

            public ReentrantReducerFactory(
                IntentFrameLayout layout,
                GraphInstanceId graphInstanceId)
            {
                _layout = layout;
                _graphInstanceId = graphInstanceId;
            }

            public bool ReentrantCreateResult { get; private set; }
            public CoCoDiagnostic ReentrantDiagnostic { get; private set; }

            public OrderedIntentReducer Create(GraphInstanceId graphInstanceId)
            {
                ReentrantCreateResult = _layout.TryCreateRuntime(
                    _graphInstanceId,
                    0,
                    out IntentFrameRuntime nested,
                    out CoCoDiagnostic diagnostic);
                ReentrantDiagnostic = diagnostic;
                nested?.Dispose();
                return default;
            }
        }

        private sealed class CountingIntentSource : IIntentFrameSource<TestIntent>
        {
            private readonly int _value;

            public CountingIntentSource(int value)
            {
                _value = value;
            }

            public int SampleCount { get; private set; }

            public bool TrySample(in TickFrame tickFrame, out TestIntent intent)
            {
                SampleCount++;
                intent = new TestIntent(_value);
                return true;
            }
        }

        private sealed class ThrowingIntentSource : IIntentFrameSource<TestIntent>
        {
            private readonly InvalidOperationException _exception;

            public ThrowingIntentSource(InvalidOperationException exception)
            {
                _exception = exception;
            }

            public bool TrySample(in TickFrame tickFrame, out TestIntent intent)
            {
                intent = default;
                throw _exception;
            }
        }

        private sealed class ReentrantIntentSource : IIntentFrameSource<TestIntent>
        {
            public IntentFrameRuntime Runtime { get; set; }
            public StateFlowFrameHeader ReentrantHeader { get; set; }
            public IntentSourceBinding<TestIntent> SourceBinding { get; set; }
            public bool BeginResult { get; private set; }
            public bool FreezeResult { get; private set; }
            public bool CancelResult { get; private set; }
            public IntentSourceSampleResult SampleResult { get; private set; }

            public bool TrySample(in TickFrame tickFrame, out TestIntent intent)
            {
                BeginResult = Runtime.TryBegin(ReentrantHeader, out _);
                FreezeResult = Runtime.TryFreeze(out _);
                CancelResult = Runtime.CancelCollection();
                SampleResult = Runtime.TrySample(SourceBinding, tickFrame);
                intent = new TestIntent(1);
                return true;
            }
        }

        private sealed class DisposingIntentSource : IIntentFrameSource<TestIntent>
        {
            public IntentFrameRuntime Runtime { get; set; }
            public bool ReturnedFromDispose { get; private set; }

            public bool TrySample(in TickFrame tickFrame, out TestIntent intent)
            {
                Runtime.Dispose();
                ReturnedFromDispose = !Runtime.IsDisposed;
                intent = new TestIntent(1);
                return true;
            }
        }

    }
}
