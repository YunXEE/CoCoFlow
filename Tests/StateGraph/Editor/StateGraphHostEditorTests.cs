using System;
using System.Collections.Generic;
using CoCoFlow.Editor.StateGraph;
using CoCoFlow.Core;
using CoCoFlow.StateGraph;
using CoCoFlow.Runtime.StateGraph;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace CoCoFlow.Tests.StateGraph
{
    internal struct EditorHostIntent
    {
        public int Value;
    }

    internal sealed class EditorHostIntentSourceComponent :
        MonoBehaviour,
        IIntentFrameSource<EditorHostIntent>
    {
        public bool TrySample(
            in TickFrame tickFrame,
            out EditorHostIntent intent)
        {
            intent = default;
            return false;
        }
    }

    internal class EditorHostOperatorComponent :
        MonoBehaviour,
        IOperator
    {
        public OperatorDescriptor Descriptor => null;

        public bool TryExecute(
            in OperatorExecutionContext context,
            out OperatorOutcome outcome)
        {
            outcome = OperatorOutcome.NoOp;
            return true;
        }
    }

    internal sealed class EditorHostRecoveryOperatorComponent : EditorHostOperatorComponent,
        IHostPersistenceRestoreOperator, IHostTemporalRestoreOperator
    {
        public bool TryRestore(in HostRestoreContext context, out CoCoDiagnostic diagnostic)
        {
            diagnostic = CoCoDiagnostic.None;
            return true;
        }
    }

    internal sealed class EditorHostActorContextComponent :
        MonoBehaviour,
        IHostContextBinding
    {
        public HostContextBindingDescriptor Descriptor => null;

        public bool TryCapture(
            in HostContextCaptureContext context,
            out CoCoDiagnostic diagnostic)
        {
            diagnostic = CoCoDiagnostic.None;
            return false;
        }
    }

    internal sealed class EditorRestoreNodeComponent :
        MonoBehaviour,
        IHostRestoreBinding
    {
        public bool TryApply(
            in HostRestoreContext context,
            out CoCoDiagnostic diagnostic)
        {
            diagnostic = CoCoDiagnostic.None;
            return true;
        }
    }

    internal sealed class EditorRestoreDecoratorComponent :
        MonoBehaviour,
        IHostRestoreBinding,
        IHostRestoreDecorator
    {
        [SerializeField] private MonoBehaviour downstreamRestoreBinding;

        public MonoBehaviour DownstreamRestoreBinding => downstreamRestoreBinding;

        public bool TryApply(
            in HostRestoreContext context,
            out CoCoDiagnostic diagnostic)
        {
            diagnostic = CoCoDiagnostic.None;
            return true;
        }
    }

    public sealed class StateGraphHostEditorTests
    {
        private readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int index = _objects.Count - 1; index >= 0; index--)
            {
                if (_objects[index] != null)
                {
                    Object.DestroyImmediate(_objects[index]);
                }
            }

            _objects.Clear();
        }

        [Test]
        public void HostRetainsMainScriptIdentityAndSerializedFieldOrder()
        {
            using var serialized = new SerializedObject(CreateHost("Script Identity"));
            using SerializedProperty property = serialized.FindProperty("m_Script");
            var script = (MonoScript)property.objectReferenceValue;
            Assert.That(script.GetClass(), Is.EqualTo(typeof(StateGraphHost)));
            string path = AssetDatabase.GetAssetPath(script);
            Assert.That(path, Is.EqualTo("Packages/com.yunxee.cocoflow/Runtime/StateGraph/StateGraphHost.cs"));
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo("0553ffd170cf4879804acd568ce63a10"));

            var fields = new List<string>();
            while (property.NextVisible(false))
            {
                fields.Add(property.propertyPath);
            }

            CollectionAssert.AreEqual(new[]
            {
                "stateGraphAsset", "driver", "autoStart", "timeScale",
                "intentSources", "operators", "hostContextBinding", "operatorRecovery",
                "contextRestoreBinding", "temporalHistoryCapacity", "contextFrameCapacity",
                "eventOutboxCapacity", "traceCapacity", "eventLaneCapacity"
            }, fields);
        }

        [Test]
        public void CandidateDiscoveryUsesNearestHostAndDoesNotMutateSerialization()
        {
            StateGraphHost host = CreateHost("Outer");
            var validObject = CreateChild(host.transform, "Valid", false);
            var source = validObject.AddComponent<EditorHostIntentSourceComponent>();
            var validOperator = validObject.AddComponent<EditorHostOperatorComponent>();

            var nestedObject = CreateChild(host.transform, "Nested", false);
            nestedObject.AddComponent<StateGraphHost>();
            var nestedSource =
                nestedObject.AddComponent<EditorHostIntentSourceComponent>();
            var nestedOperator = nestedObject.AddComponent<EditorHostOperatorComponent>();

            var outsideObject = CreateObject("Outside");
            var outsideSource =
                outsideObject.AddComponent<EditorHostIntentSourceComponent>();
            var outsideOperator = outsideObject.AddComponent<EditorHostOperatorComponent>();

            var serializedHost = new SerializedObject(host);
            int sourceSize =
                serializedHost.FindProperty("intentSources").arraySize;
            var results = new List<MonoBehaviour>();
            StateGraphHostBindingCandidates.FindIntentSources(
                host,
                null,
                results);
            Assert.That(results, Has.Member(source));
            Assert.That(results, Has.No.Member(nestedSource));
            Assert.That(results, Has.No.Member(outsideSource));

            StateGraphHostBindingCandidates.FindOperators(
                host,
                null,
                results);
            Assert.That(results, Has.Member(validOperator));
            Assert.That(results, Has.No.Member(nestedOperator));
            Assert.That(results, Has.No.Member(outsideOperator));

            StateGraphHostBindingCandidates.FindIntentSources(host,
                new MonoBehaviour[] { source }, results);
            Assert.IsEmpty(results);

            serializedHost.Update();
            Assert.That(
                serializedHost.FindProperty("intentSources").arraySize,
                Is.EqualTo(sourceSize));
        }

        [TestCase("intentSources", typeof(EditorHostIntentSourceComponent))]
        [TestCase("operators", typeof(EditorHostOperatorComponent))]
        public void ExplicitBindingOrderSurvivesInspectorReopenAndUndo(string path, Type component)
        {
            StateGraphHost host = CreateHost("Serialized");
            var first = CreateChild(host.transform, "First", false).AddComponent(component);
            var second = CreateChild(host.transform, "Second", false).AddComponent(component);
            var editor = (StateGraphHostEditor)UnityEditor.Editor.CreateEditor(host);
            try
            {
                SerializedProperty bindings = editor.serializedObject.FindProperty(path);
                bindings.arraySize = 2;
                bindings.GetArrayElementAtIndex(0).objectReferenceValue = first;
                bindings.GetArrayElementAtIndex(1).objectReferenceValue = second;
                editor.serializedObject.ApplyModifiedPropertiesWithoutUndo();
                editor.CreateInspectorGUI();
                Undo.IncrementCurrentGroup();
                editor.MoveBinding(bindings, 1, 0);
                Undo.FlushUndoRecordObjects();
            }
            finally { Object.DestroyImmediate(editor); }

            AssertOrder(second, first);
            Undo.PerformUndo();
            AssertOrder(first, second);
            Undo.PerformRedo();
            AssertOrder(second, first);

            void AssertOrder(Component top, Component bottom)
            {
                using var serialized = new SerializedObject(host);
                var array = serialized.FindProperty(path);
                Assert.AreSame(top, array.GetArrayElementAtIndex(0).objectReferenceValue);
                Assert.AreSame(bottom, array.GetArrayElementAtIndex(1).objectReferenceValue);
            }
        }


        [Test]
        public void TemporalSnapshotPreservesLogicalDepthOrderAndUsage()
        {
            HostHistoryFrame newest = CreateTemporalFrame(1UL, 12UL, 3UL);
            HostHistoryFrame middle = CreateTemporalFrame(1UL, 11UL, 2UL);
            HostHistoryFrame oldest = CreateTemporalFrame(1UL, 10UL, 1UL);
            HostHistoryDebugSnapshot snapshot =
                CreateTemporalSnapshot(5, newest, middle, oldest);

            Assert.That(snapshot.Capacity, Is.EqualTo(5));
            Assert.That(snapshot.Count, Is.EqualTo(3));
            Assert.That(snapshot.GetFrame(0), Is.EqualTo(newest));
            Assert.That(snapshot.GetFrame(1), Is.EqualTo(middle));
            Assert.That(snapshot.GetFrame(2), Is.EqualTo(oldest));
        }

        [Test]
        public void RejectedRefreshRetainsLastTemporalSnapshotAsStale()
        {
            StateGraphHost host = CreateHost("Debugger");
            HostHistoryDebugSnapshot committed =
                CreateTemporalSnapshot(
                    4,
                    CreateTemporalFrame(1UL, 4UL, 4UL));
            var state = new StateGraphHostDebuggerState();
            state.ObserveIdentity(host);
            state.SeedSnapshotForTests(committed);

            Assert.That(state.TryRefresh(host), Is.False);
            Assert.That(state.Snapshot, Is.SameAs(committed));
            Assert.That(
                state.Freshness,
                Is.EqualTo(DebuggerSnapshotFreshness.RetainedStale));
            Assert.That(state.LastRefreshDiagnostic.IsError, Is.True);
        }

        [Test]
        public void HostIdentityChangeClearsDebuggerSelectionAndSnapshots()
        {
            StateGraphHost first = CreateHost("First Debugger Host");
            StateGraphHost second = CreateHost("Second Debugger Host");
            var state = new StateGraphHostDebuggerState();
            state.ObserveIdentity(first);
            state.SeedSnapshotForTests(CreateTemporalSnapshot(
                3,
                CreateTemporalFrame(1UL, 3UL, 3UL),
                CreateTemporalFrame(1UL, 2UL, 2UL)));
            state.SelectDepth(1);

            state.ObserveIdentity(second);

            Assert.That(state.Snapshot, Is.Null);
            Assert.That(state.SelectedDepth, Is.EqualTo(0));
            Assert.That(state.HasPersistedFrame, Is.False);
            Assert.That(
                state.Freshness,
                Is.EqualTo(DebuggerSnapshotFreshness.None));
        }

        [Test]
        public void PersistedFrameMatchesOnlyItsExactRingFrame()
        {
            HostHistoryFrame newest = CreateTemporalFrame(1UL, 8UL, 8UL);
            HostHistoryFrame persisted = CreateTemporalFrame(1UL, 7UL, 7UL);
            var state = new StateGraphHostDebuggerState();
            state.SeedSnapshotForTests(CreateTemporalSnapshot(
                4,
                newest,
                persisted));
            state.SeedPersistedFrameForTests(
                persisted,
                2,
                DateTimeOffset.Parse("2026-09-03T08:00:00Z"));

            Assert.That(state.FindPersistedDepth(), Is.EqualTo(1));

            state.SeedPersistedFrameForTests(
                CreateTemporalFrame(1UL, 7UL, 99UL),
                2,
                DateTimeOffset.Parse("2026-09-03T08:00:00Z"));
            Assert.That(state.FindPersistedDepth(), Is.EqualTo(-1));
        }

        [Test]
        public void PersistedFrameOutsideRingStillBuildsIndependentDetails()
        {
            var state = new StateGraphHostDebuggerState();
            state.SeedSnapshotForTests(CreateTemporalSnapshot(
                2,
                CreateTemporalFrame(1UL, 2UL, 2UL)));
            state.SeedPersistedFrameForTests(
                CreateTemporalFrame(9UL, 1UL, 1UL),
                1,
                DateTimeOffset.Parse("2026-09-03T08:00:00Z"));

            Assert.That(state.HasPersistedFrame, Is.True);
            Assert.That(state.FindPersistedDepth(), Is.EqualTo(-1));
            Assert.That(state.BuildPersistedFrameRows(), Is.Not.Empty);
        }

        [Test]
        public void PersistedFrameRowsShowUtcThenLocalWrittenTime()
        {
            DateTimeOffset writtenUtc =
                DateTimeOffset.Parse("2026-09-03T08:00:00Z");
            var state = new StateGraphHostDebuggerState();
            state.SeedPersistedFrameForTests(
                CreateTemporalFrame(1UL, 1UL, 1UL),
                1,
                writtenUtc);

            List<DebuggerKeyValueRow> rows =
                state.BuildPersistedFrameRows();

            Assert.That(rows[1].Key, Does.Contain("UTC"));
            Assert.That(
                rows[1].Value,
                Is.EqualTo("2026-09-03 08:00:00Z"));
            Assert.That(
                rows[2].Key == "Written at (Local)" ||
                rows[2].Key == "写盘时间（本地）",
                Is.True);
            Assert.That(
                rows[2].Value,
                Is.EqualTo(writtenUtc.ToLocalTime().ToString(
                    "yyyy-MM-dd HH:mm:ss zzz",
                    System.Globalization.CultureInfo.InvariantCulture)));
        }

        [Test]
        public void TemporalRingCreatesOneSelectableNodePerConfiguredSlot()
        {
            var ring = new TemporalRingElement();
            ring.SetData(
                CreateTemporalSnapshot(
                    5,
                    CreateTemporalFrame(1UL, 2UL, 2UL)),
                0,
                -1);

            Assert.That(
                ring.Query<Button>(
                        className: "ccflow-temporal-ring__slot")
                    .ToList()
                    .Count,
                Is.EqualTo(5));
        }

        [Test]
        public void SceneMarkerReadsHostTransformWithoutDirtyingIt()
        {
            StateGraphHost host = CreateHost("Marker");
            host.transform.position = new Vector3(3f, 4f, 5f);
            EditorUtility.ClearDirty(host);
            EditorUtility.ClearDirty(host.gameObject);

            Assert.That(
                StateGraphDebuggerWindow.TryGetMarkerWorldPosition(
                    host,
                    out Vector3 position),
                Is.True);
            Assert.That(position, Is.EqualTo(new Vector3(3f, 4f, 5f)));
            Assert.That(EditorUtility.IsDirty(host), Is.False);
            Assert.That(EditorUtility.IsDirty(host.gameObject), Is.False);
        }

        [Test]
        public void DebuggerResolvesHostFromSelectedGameObjectOrChild()
        {
            StateGraphHost host = CreateHost("Selected Host");
            GameObject child = CreateChild(host.transform, "Selected Child", true);
            GameObject unrelated = CreateObject("Unrelated");

            Assert.That(
                StateGraphDebuggerWindow.ResolveHost(host.gameObject),
                Is.SameAs(host));
            Assert.That(
                StateGraphDebuggerWindow.ResolveHost(host),
                Is.SameAs(host));
            Assert.That(
                StateGraphDebuggerWindow.ResolveHost(child),
                Is.SameAs(host));
            Assert.That(
                StateGraphDebuggerWindow.ResolveHost(child.transform),
                Is.SameAs(host));
            Assert.That(
                StateGraphDebuggerWindow.ResolveHost(unrelated),
                Is.Null);
        }

        [Test]
        public void FollowSelectionRetainsHostForTransientUnrelatedSelection()
        {
            StateGraphHost host = CreateHost("Retained Host");
            GameObject unrelated = CreateObject("Transient Selection");

            Assert.That(
                StateGraphDebuggerWindow.ResolveFollowTarget(
                    unrelated,
                    host),
                Is.SameAs(host));
            Assert.That(
                StateGraphDebuggerWindow.ResolveFollowTarget(null, host),
                Is.SameAs(host));
        }

        [Test]
        public void TargetLocatorRebindsEquivalentHostAfterInstanceReplacement()
        {
            string rootName =
                "CoCoDebuggerLocator-" + Guid.NewGuid().ToString("N");
            GameObject originalRoot = CreateObject(rootName);
            GameObject originalHostObject = CreateChild(
                originalRoot.transform,
                "Player",
                true);
            StateGraphHost originalHost =
                originalHostObject.AddComponent<StateGraphHost>();

            Assert.That(
                StateGraphDebuggerTargetLocator.TryCapture(
                    originalHost,
                    out StateGraphDebuggerTargetLocator locator),
                Is.True);

            string serializedLocator = JsonUtility.ToJson(locator);
            StateGraphDebuggerTargetLocator restoredLocator =
                JsonUtility.FromJson<StateGraphDebuggerTargetLocator>(
                    serializedLocator);

            Object.DestroyImmediate(originalRoot);
            GameObject replacementRoot = CreateObject(rootName);
            GameObject replacementHostObject = CreateChild(
                replacementRoot.transform,
                "Player",
                true);
            StateGraphHost replacementHost =
                replacementHostObject.AddComponent<StateGraphHost>();

            Assert.That(
                restoredLocator.TryResolve(
                    out StateGraphHost resolvedHost),
                Is.True);
            Assert.That(resolvedHost, Is.SameAs(replacementHost));
            Assert.That(resolvedHost, Is.Not.SameAs(originalHost));
        }


        [Test]
        public void IntentSourceHintsCoverNullWrongInterfaceAndBoundary()
        {
            StateGraphHost host = CreateHost("Hints");
            GameObject inside = CreateChild(host.transform, "Inside", false);
            GameObject outside = CreateObject("Outside");
            var insideSource =
                inside.AddComponent<EditorHostIntentSourceComponent>();
            var outsideSource =
                outside.AddComponent<EditorHostIntentSourceComponent>();
            var plain = inside.AddComponent<EditorHostOperatorComponent>();

            BindingHint? insideHint =
                StateGraphHostBindingRules.BuildIntentSourceHint(
                    host, insideSource);
            Assert.That(insideHint.HasValue, Is.False);

            BindingHint? nullHint =
                StateGraphHostBindingRules.BuildIntentSourceHint(host, null);
            Assert.That(nullHint.Value.Kind, Is.EqualTo(BindingHintKind.Error));

            BindingHint? wrongHint =
                StateGraphHostBindingRules.BuildIntentSourceHint(host, plain);
            Assert.That(wrongHint.Value.Kind, Is.EqualTo(BindingHintKind.Error));
            Assert.That(wrongHint.Value.Target, Is.SameAs(plain));

            BindingHint? boundaryHint =
                StateGraphHostBindingRules.BuildIntentSourceHint(
                    host, outsideSource);
            Assert.That(boundaryHint.Value.Kind, Is.EqualTo(
                BindingHintKind.Warning));
            Assert.That(boundaryHint.Value.Target, Is.SameAs(outsideSource));
        }

        [Test]
        public void OperatorHintsCoverNullWrongInterfaceAndBoundary()
        {
            StateGraphHost host = CreateHost("Operator Hints");
            GameObject inside = CreateChild(host.transform, "Inside", false);
            GameObject outside = CreateObject("Outside");
            var operatorComponent = inside.AddComponent<EditorHostOperatorComponent>();
            var outsideOperator =
                outside.AddComponent<EditorHostOperatorComponent>();
            var notOperator = inside.AddComponent<EditorHostIntentSourceComponent>();

            Assert.That(
                StateGraphHostBindingRules.BuildOperatorHint(
                    host, operatorComponent).HasValue,
                Is.False);
            Assert.That(
                StateGraphHostBindingRules.BuildOperatorHint(
                    host, null).Value.Kind,
                Is.EqualTo(BindingHintKind.Error));
            Assert.That(
                StateGraphHostBindingRules.BuildOperatorHint(
                    host, notOperator).Value.Kind,
                Is.EqualTo(BindingHintKind.Error));
            Assert.That(
                StateGraphHostBindingRules.BuildOperatorHint(
                    host, outsideOperator).Value.Kind,
                Is.EqualTo(BindingHintKind.Warning));
        }

        [Test]
        public void ActorContextHintsCoverWrongInterfaceAndBoundary()
        {
            StateGraphHost host = CreateHost("Actor Hints");
            GameObject inside = CreateChild(host.transform, "Inside", false);
            GameObject outside = CreateObject("Outside");
            var actor = inside.AddComponent<EditorHostActorContextComponent>();
            var outsideActor =
                outside.AddComponent<EditorHostActorContextComponent>();
            var notActor = inside.AddComponent<EditorHostOperatorComponent>();

            Assert.That(
                StateGraphHostBindingRules.BuildActorContextHint(
                    host, actor).HasValue,
                Is.False);
            Assert.That(
                StateGraphHostBindingRules.BuildActorContextHint(
                    host, null).HasValue,
                Is.False);
            Assert.That(
                StateGraphHostBindingRules.BuildActorContextHint(
                    host, notActor).Value.Kind,
                Is.EqualTo(BindingHintKind.Error));
            Assert.That(
                StateGraphHostBindingRules.BuildActorContextHint(
                    host, outsideActor).Value.Kind,
                Is.EqualTo(BindingHintKind.Warning));
        }

        [Test]
        public void DuplicateIndicesReportSecondAndLaterOccurrences()
        {
            StateGraphHost host = CreateHost("Duplicates");
            GameObject child = CreateChild(host.transform, "Child", false);
            var source = child.AddComponent<EditorHostIntentSourceComponent>();

            var references = new List<MonoBehaviour> { source, null, source };
            List<int> duplicates =
                StateGraphHostBindingRules.FindDuplicateIndices(references);

            Assert.That(duplicates, Is.EqualTo(new[] { 2 }));
        }


        [Test]
        public void RestoreChainPreviewStopsAtNonBindingNodeAndMarksBreak()
        {
            StateGraphHost host = CreateHost("Chain");
            GameObject rootObject = CreateObject("ChainRoot");
            rootObject.transform.SetParent(host.transform, false);
            var root = rootObject.AddComponent<EditorRestoreDecoratorComponent>();
            var plain = CreateChild(rootObject.transform, "Plain", false)
                .AddComponent<EditorHostOperatorComponent>();
            var serializedRoot = new SerializedObject(root);
            serializedRoot.FindProperty("downstreamRestoreBinding")
                .objectReferenceValue = plain;
            serializedRoot.ApplyModifiedPropertiesWithoutUndo();

            var nodes =
                new List<StateGraphHostRestoreChain.RestoreChainNode>();
            StateGraphHostRestoreChain.BuildRestoreChainPreview(
                root, host, nodes);

            Assert.That(nodes.Count, Is.EqualTo(2));
            Assert.That(nodes[0].IsRoot, Is.True);
            Assert.That(nodes[0].ImplementsContract, Is.True);
            Assert.That(nodes[1].ImplementsContract, Is.False);

            BindingHint? breakHint =
                StateGraphHostRestoreChain.BuildRestoreChainBreakHint(nodes);
            Assert.That(breakHint.HasValue, Is.True);
            Assert.That(breakHint.Value.Kind, Is.EqualTo(BindingHintKind.Error));
            Assert.That(breakHint.Value.Target, Is.SameAs(plain));
        }

        [Test]
        public void RestoreChainPreviewMarksOutOfBoundaryDownstream()
        {
            StateGraphHost host = CreateHost("BoundaryChain");
            GameObject insideObject = CreateChild(host.transform, "Inside", false);
            var inside = insideObject.AddComponent<EditorRestoreDecoratorComponent>();
            var outside = CreateObject("OutsideRestore")
                .AddComponent<EditorRestoreNodeComponent>();
            var serialized = new SerializedObject(inside);
            serialized.FindProperty("downstreamRestoreBinding")
                .objectReferenceValue = outside;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            var nodes =
                new List<StateGraphHostRestoreChain.RestoreChainNode>();
            StateGraphHostRestoreChain.BuildRestoreChainPreview(
                inside, host, nodes);

            Assert.That(nodes.Count, Is.EqualTo(2));
            Assert.That(nodes[1].IsInsideBoundary, Is.False);
            BindingHint? breakHint =
                StateGraphHostRestoreChain.BuildRestoreChainBreakHint(nodes);
            Assert.That(breakHint.Value.Kind, Is.EqualTo(BindingHintKind.Error));
            Assert.That(breakHint.Value.Target, Is.SameAs(outside));
        }

        [Test]
        public void RestoreChainPreviewGuardsAgainstCycles()
        {
            StateGraphHost host = CreateHost("Cycle");
            GameObject rootObject = CreateChild(host.transform, "CycleRoot", false);
            var root = rootObject.AddComponent<EditorRestoreDecoratorComponent>();
            var serializedRoot = new SerializedObject(root);
            serializedRoot.FindProperty("downstreamRestoreBinding")
                .objectReferenceValue = root;
            serializedRoot.ApplyModifiedPropertiesWithoutUndo();

            var nodes =
                new List<StateGraphHostRestoreChain.RestoreChainNode>();
            StateGraphHostRestoreChain.BuildRestoreChainPreview(
                root, host, nodes);

            Assert.That(nodes.Count, Is.EqualTo(2));
            Assert.That(nodes[1].IsRepeat, Is.True);
            BindingHint? breakHint =
                StateGraphHostRestoreChain.BuildRestoreChainBreakHint(nodes);
            Assert.That(breakHint.Value.Kind, Is.EqualTo(BindingHintKind.Error));
        }

        [Test]
        public void RestoreChainPreviewReportsDestroyedDownstreamWithoutThrowing()
        {
            StateGraphHost host = CreateHost("DestroyedChain");
            GameObject rootObject = CreateChild(host.transform, "Root", false);
            GameObject tailObject = CreateChild(host.transform, "Tail", false);
            var root = rootObject.AddComponent<EditorRestoreDecoratorComponent>();
            var tail = tailObject.AddComponent<EditorRestoreNodeComponent>();
            var serialized = new SerializedObject(root);
            serialized.FindProperty("downstreamRestoreBinding")
                .objectReferenceValue = tail;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Object.DestroyImmediate(tail);

            var nodes =
                new List<StateGraphHostRestoreChain.RestoreChainNode>();
            Assert.DoesNotThrow(() =>
                StateGraphHostRestoreChain.BuildRestoreChainPreview(
                    root, host, nodes));
            Assert.That(nodes.Count, Is.EqualTo(2));
            Assert.That(nodes[1].IsDestroyed, Is.True);

            BindingHint? breakHint =
                StateGraphHostRestoreChain.BuildRestoreChainBreakHint(nodes);
            Assert.That(breakHint.HasValue, Is.True);
            Assert.That(breakHint.Value.Kind, Is.EqualTo(BindingHintKind.Error));
        }

        [Test]
        public void InspectorChainPreviewRendersDestroyedDownstreamWithoutThrowing()
        {
            StateGraphHost host = CreateHost("DestroyedRender");
            GameObject rootObject = CreateChild(host.transform, "Root", false);
            GameObject tailObject = CreateChild(host.transform, "Tail", false);
            var root = rootObject.AddComponent<EditorRestoreDecoratorComponent>();
            var tail = tailObject.AddComponent<EditorRestoreNodeComponent>();
            var serializedHost = new SerializedObject(host);
            serializedHost.FindProperty("contextRestoreBinding")
                .objectReferenceValue = root;
            serializedHost.ApplyModifiedPropertiesWithoutUndo();
            var serializedRoot = new SerializedObject(root);
            serializedRoot.FindProperty("downstreamRestoreBinding")
                .objectReferenceValue = tail;
            serializedRoot.ApplyModifiedPropertiesWithoutUndo();

            Object.DestroyImmediate(tail);

            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(host);
            try
            {
                VisualElement inspectorRoot = null;
                Assert.DoesNotThrow(() =>
                {
                    inspectorRoot =
                        ((StateGraphHostEditor)editor).CreateInspectorGUI();
                });
                Assert.That(inspectorRoot, Is.Not.Null);

                System.Collections.Generic.List<Label> chainRows =
                    inspectorRoot.Query<Label>(name: "ccflow-chain-text")
                        .ToList();
                Assert.That(chainRows.Count, Is.EqualTo(2));
                Assert.That(
                    chainRows[1].style.unityFontStyleAndWeight.value,
                    Is.EqualTo(FontStyle.Bold));
                System.Collections.Generic.List<Label> diagnostics =
                    inspectorRoot.Query<Label>(
                        name: "ccflow-diagnostic-message").ToList();
                Assert.That(diagnostics, Is.Not.Empty);
            }
            finally
            {
                Object.DestroyImmediate(editor);
            }
        }

        [Test]
        public void RestoreChainCandidatesSortByHierarchyParentBeforeChild()
        {
            StateGraphHost host = CreateHost("Wire");
            var rootChild = CreateChild(host.transform, "B_Root", false);
            var deepChild = CreateChild(rootChild.transform, "A_Deep", false);
            var root = rootChild.AddComponent<EditorRestoreNodeComponent>();
            var deep = deepChild.AddComponent<EditorRestoreNodeComponent>();

            var chain = new List<MonoBehaviour>();
            StateGraphHostRestoreChain.CollectRestoreChainCandidates(host, chain);

            Assert.That(chain, Is.EqualTo(new[] { root, deep }));
        }

        [Test]
        public void WirePlanResolvesTargetsForDecoratorChainWithPlainTail()
        {
            StateGraphHost host = CreateHost("WirePlan");
            var rootChild = CreateChild(host.transform, "Root", false);
            var tailChild = CreateChild(host.transform, "Tail", false);
            var root = rootChild.AddComponent<EditorRestoreDecoratorComponent>();
            var tail = tailChild.AddComponent<EditorRestoreDecoratorComponent>();

            var chain = new List<MonoBehaviour> { root, tail };
            Assert.That(
                StateGraphHostRestoreChain.TryBuildRestoreWirePlan(
                    host, chain,
                    out StateGraphHostRestoreChain.RestoreWirePlan plan,
                    out BindingHint failure),
                Is.True,
                failure.English);
            Assert.That(plan.Root, Is.SameAs(root));
            Assert.That(plan.Upstreams.Count, Is.EqualTo(1));
            Assert.That(plan.Upstreams[0], Is.SameAs(root));
            Assert.That(plan.Downstreams[0], Is.SameAs(tail));
            Assert.That(plan.TailToClear, Is.SameAs(tail));
            Assert.That(
                StateGraphHostRestoreChain.FindDownstreamProperty(root),
                Is.Not.Null);
        }

        [Test]
        public void WirePlanRejectsNonDecoratorMidNodeWithZeroWritePlan()
        {
            StateGraphHost host = CreateHost("WirePlanBad");
            var rootChild = CreateChild(host.transform, "Root", false);
            var tailChild = CreateChild(host.transform, "Tail", false);
            var root = rootChild.AddComponent<EditorRestoreNodeComponent>();
            var tail = tailChild.AddComponent<EditorRestoreNodeComponent>();

            var chain = new List<MonoBehaviour> { root, tail };
            Assert.That(
                StateGraphHostRestoreChain.TryBuildRestoreWirePlan(
                    host, chain,
                    out StateGraphHostRestoreChain.RestoreWirePlan plan,
                    out BindingHint failure),
                Is.False);
            Assert.That(failure.Kind, Is.EqualTo(BindingHintKind.Warning));
            Assert.That(failure.Target, Is.SameAs(root));
            Assert.That(plan.Root, Is.Null);
            Assert.That(plan.Upstreams, Is.Null);
        }

        [Test]
        public void WirePlanFailsOnEmptyCandidates()
        {
            StateGraphHost host = CreateHost("EmptyWire");
            var chain = new List<MonoBehaviour>();

            Assert.That(
                StateGraphHostRestoreChain.TryBuildRestoreWirePlan(
                    host, chain,
                    out _,
                    out BindingHint failure),
                Is.False);
            Assert.That(failure.Kind, Is.EqualTo(BindingHintKind.Warning));
        }


        [Test]
        public void MenuCandidatesStayInsideBoundaryAndExcludeAssignedAndNested()
        {
            StateGraphHost host = CreateHost("SceneScan");
            GameObject inside = CreateChild(host.transform, "Inside", false);
            var insideSource =
                inside.AddComponent<EditorHostIntentSourceComponent>();
            var insideOperator =
                inside.AddComponent<EditorHostOperatorComponent>();

            var nestedObject = CreateChild(host.transform, "Nested", false);
            nestedObject.AddComponent<StateGraphHost>();
            var nestedSource =
                nestedObject.AddComponent<EditorHostIntentSourceComponent>();

            GameObject outside = CreateObject("Outside");
            outside.AddComponent<EditorHostIntentSourceComponent>();
            outside.AddComponent<EditorHostOperatorComponent>();

            var results = new List<MonoBehaviour>();
            StateGraphHostBindingCandidates.FindIntentSources(
                host,
                new[] { insideSource },
                results);
            Assert.That(results, Is.Empty);

            StateGraphHostBindingCandidates.FindIntentSources(
                host,
                null,
                results);
            Assert.That(results, Is.EqualTo(new[] { insideSource }));
            Assert.That(results, Has.No.Member(nestedSource));

            StateGraphHostBindingCandidates.FindOperators(
                host,
                new[] { insideOperator },
                results);
            Assert.That(results, Is.Empty);

            StateGraphHostBindingCandidates.FindOperators(
                host,
                null,
                results);
            Assert.That(results, Is.EqualTo(new[] { insideOperator }));
        }

        [Test]
        public void ActorContextCandidatesStayInsideBoundary()
        {
            StateGraphHost host = CreateHost("ActorScan");
            GameObject inside = CreateChild(host.transform, "Inside", false);
            GameObject outside = CreateObject("Outside");
            var insideActor =
                inside.AddComponent<EditorHostActorContextComponent>();
            outside.AddComponent<EditorHostActorContextComponent>();

            var results = new List<MonoBehaviour>();
            StateGraphHostBindingCandidates.FindActorContexts(
                host,
                null,
                results);

            Assert.That(results, Is.EqualTo(new[] { insideActor }));
        }


        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator RecoverySwitchesUseCapabilitiesAndSerializeOnlyWhenEdited()
        {
            StateGraphHost host = CreateHost("Recovery switches");
            var component = host.gameObject.AddComponent<EditorHostRecoveryOperatorComponent>();
            var serialized = new SerializedObject(host);
            var operators = serialized.FindProperty("operators");
            operators.arraySize = 1;
            operators.GetArrayElementAtIndex(0).objectReferenceValue = component;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(host);
            var window = ScriptableObject.CreateInstance<EditorWindow>();
            try
            {
                window.Show();
                VisualElement root = editor.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                for (int frame = 0; frame < 10; frame++) yield return null;
                serialized.Update();
                Assert.Zero(serialized.FindProperty("operatorRecovery").arraySize);
                Toggle persistence = root.Q<Toggle>("ccflow-recovery-persistence");
                Toggle temporal = root.Q<Toggle>("ccflow-recovery-temporal");
                Assert.NotNull(persistence);
                Assert.NotNull(temporal);
                persistence.value = true;
                for (int frame = 0; frame < 10; frame++) yield return null;
                serialized.Update();
                Assert.That(serialized.FindProperty("operatorRecovery").arraySize, Is.EqualTo(1));
                Assert.IsTrue(root.Q<Toggle>("ccflow-recovery-persistence").value);
                var entry = serialized.FindProperty("operatorRecovery").GetArrayElementAtIndex(0);
                Assert.IsTrue(entry.FindPropertyRelative("persistence").boolValue);
                Assert.IsFalse(entry.FindPropertyRelative("temporal").boolValue);
                Assert.AreEqual(component, entry.FindPropertyRelative("component").objectReferenceValue);
                Undo.PerformUndo();
                for (int frame = 0; frame < 10; frame++) yield return null;
                serialized.Update();
                Assert.Zero(serialized.FindProperty("operatorRecovery").arraySize);
                Assert.IsFalse(root.Q<Toggle>("ccflow-recovery-persistence").value);
                Undo.PerformRedo();
                for (int frame = 0; frame < 10; frame++) yield return null;
                Assert.IsTrue(root.Q<Toggle>("ccflow-recovery-persistence").value);
                root.Q<Toggle>("ccflow-recovery-temporal").value = true;
                for (int frame = 0; frame < 10; frame++) yield return null;
                Object.DestroyImmediate(editor);
                window.rootVisualElement.Clear();
                editor = UnityEditor.Editor.CreateEditor(host);
                root = editor.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                for (int frame = 0; frame < 10; frame++) yield return null;
                Assert.IsTrue(root.Q<Toggle>("ccflow-recovery-persistence").value);
                Assert.IsTrue(root.Q<Toggle>("ccflow-recovery-temporal").value);
                root.Q<Toggle>("ccflow-recovery-persistence").value = false;
                for (int frame = 0; frame < 10; frame++) yield return null;
                Assert.IsFalse(root.Q<Toggle>("ccflow-recovery-persistence").value);
                Assert.IsTrue(root.Q<Toggle>("ccflow-recovery-temporal").value);
            }
            finally { window.Close(); Object.DestroyImmediate(editor); }
        }

        private StateGraphHost CreateHost(string name)
        {
            GameObject gameObject = CreateObject(name);
            return gameObject.AddComponent<StateGraphHost>();
        }

        private GameObject CreateChild(Transform parent, string name, bool active)
        {
            GameObject child = CreateObject(name);
            child.transform.SetParent(parent, false);
            child.SetActive(active);
            return child;
        }

        private GameObject CreateObject(string name)
        {
            var gameObject = new GameObject(name);
            _objects.Add(gameObject);
            return gameObject;
        }

        private static HostHistoryDebugSnapshot
            CreateTemporalSnapshot(
                int capacity,
                params HostHistoryFrame[] frames)
        {
            return new HostHistoryDebugSnapshot(
                null,
                capacity,
                frames);
        }

        private static HostHistoryFrame CreateTemporalFrame(
            ulong graphInstance,
            ulong tick,
            ulong revision)
        {
            Assert.That(
                GraphInstanceId.TryCreate(
                    graphInstance,
                    out GraphInstanceId graphInstanceId),
                Is.True);
            Assert.That(
                TimelineId.TryCreate(
                    0x11UL,
                    0x12UL,
                    out TimelineId timelineId),
                Is.True);
            Assert.That(
                ClockDomainId.TryCreate(
                    0x13UL,
                    out ClockDomainId clockDomainId),
                Is.True);
            Assert.That(
                TimelinePosition.TryCreate(
                    tick * 0.1d,
                    out TimelinePosition position),
                Is.True);
            Assert.That(
                TickFrame.TryCreate(
                    0.1d,
                    timelineId,
                    position,
                    new TimelineTick(tick),
                    clockDomainId,
                    new ExecutionSequence(tick),
                    new TimelineEpoch(1UL),
                    out TickFrame tickFrame,
                    out CoCoDiagnostic diagnostic),
                Is.True,
                diagnostic.Message);
            return (HostHistoryFrame)Activator.CreateInstance(typeof(HostHistoryFrame),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, new object[] { graphInstanceId, tickFrame, new ContextRevision(revision), ContextFrameOrigin.Commit() }, null);
        }
    }
}
