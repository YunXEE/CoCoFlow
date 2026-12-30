using System;
using System.Collections;
using CoCoFlow.Editor.StateGraph;
using CoCoFlow.Runtime.Core.StateGraph.Tests.Fixtures;
using CoCoFlow.StateGraph;
using CoCoFlow.Runtime.StateGraph;
using NUnit.Framework;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class Sg603WindowBench
    {
        [UnityTest, Timeout(180000)]
        public IEnumerator MeasureWindow()
        {
            yield return Sg603Graph.Run(18, Measure);
        }

        private static IEnumerable Measure(StateGraphAsset asset)
        {
            var window = ScriptableObject.CreateInstance<StateGraphEditorWindow>();
            try
            {
                window.Show();
                window.position = new Rect(30, 58, 1380, 760);
                yield return null;
                var root = window.rootVisualElement;
                root.Q("state-graph-empty").Q<ObjectField>().value = asset;
                Assert.NotNull(root.Q("state-graph-tree"));
                Assert.NotNull(root.Q("state-graph-details"));
                var canvas = root.Q<StateGraphEditorCanvas>();
                using var sampler = new Sg603Sampler(window, canvas);
                foreach (var step in sampler.Ready(18)) yield return step;
                Assert.AreEqual(new Vector2(1380, 760), window.position.size);
                foreach (var step in sampler.Measure(18, asset.Layers[0].Transitions.Count, Sg603Sampler.Motion.Pan)) yield return step;
            }
            finally
            {
                window.Close();
            }
        }
    }

    // 同一份内存图用于独立画布和完整窗口。前七张卡在低倍率视口内，其余卡在视口外。
    internal static class Sg603Graph
    {
        internal static IEnumerator Run(int cards, Func<StateGraphAsset, IEnumerable> test)
        {
            var previous = StateGraphEditorCatalogProvider.Provider;
            var asset = ScriptableObject.CreateInstance<StateGraphAsset>();
            try
            {
                var catalog = StateGraphTestFactory.CreateCatalog(false);
                StateGraphEditorCatalogProvider.Provider = () => catalog;
                asset.EnsureAssetIdentity(Guid.NewGuid().ToString("N"));
                Populate(asset, cards);
                // 在同一迭代器调用栈上传播断言异常，确保外层 finally 也执行。
                foreach (var step in test(asset)) yield return step;
            }
            finally
            {
                StateGraphEditorCatalogProvider.Provider = previous;
                UnityEditor.SessionState.EraseString("CoCoFlow.StateGraph.Editor." + asset.GraphId);
                Object.DestroyImmediate(asset);
            }
        }

        private static void Populate(StateGraphAsset asset, int cards)
        {
            var layer = new StateGraphLayerRecord(new SerializedId128(1400, 1), "BaseLayer");
            var ids = new SerializedId128[cards];
            int states = cards == 3 ? cards : cards - 1;
            for (int i = 0; i < cards; i++)
            {
                var id = ids[i] = new SerializedId128(1600, (ulong)i + 1);
                bool any = i == states;
                var descriptor = any ? StateGraphTestFactory.AnyStateDescriptorId : StateGraphTestFactory.StateDescriptorId;
                var state = new StateGraphStateRecord(id, default, any ? "AnyState" : "State " + i,
                    new SerializedId128(descriptor.High, descriptor.Low), new TestStateAuthoringConfig());
                if (any) layer.AnyState = state;
                else layer.States.Add(state);
                asset.EditorLayout.SetPosition(id, i < 7
                    ? new Vector2(50 + i % 3 * 325, 80 + i / 3 * 250)
                    : new Vector2(2400 + (i - 7) % 4 * 230, 1650 + (i - 7) / 4 * 145));
            }

            layer.InitialStateId = ids[0];
            int edges = cards == 3 ? 1 : cards == 18 ? 39 : 96;
            for (int i = 0; i < edges; i++)
            {
                int from = i % cards;
                int to = (from + 1 + i / cards) % states;
                layer.Transitions.Add(new StateGraphTransitionRecord(
                    new SerializedId128(1800, (ulong)i + 1), ids[from], ids[to], i / cards));
            }
            asset.Layers.Add(layer);
        }
    }
}
