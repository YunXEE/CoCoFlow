using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CoCoFlow.Editor.StateGraph;
using CoCoFlow.Runtime.StateGraph;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace CoCoFlow.Tests.StateGraph
{
    public sealed class Sg603CanvasBench
    {
        private static readonly Vector2 Size = new Vector2(1050, 750);

        [UnityTest, Timeout(360000)]
        public IEnumerator MeasureCanvas()
        {
            foreach (int cards in new[] { 3, 18, 24 })
                yield return Sg603Graph.Run(cards, asset => RunPanel(asset, cards, false));
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator GridReuseAndViewPersistence()
        {
            yield return Sg603Graph.Run(18, asset => RunPanel(asset, 18, true));
        }

        private static IEnumerable RunPanel(StateGraphAsset asset, int cards, bool regression)
        {
            using var controller = new StateGraphEditorController(asset);
            using var canvas = new StateGraphEditorCanvas(controller);
            var window = ScriptableObject.CreateInstance<StateGraphTestPanelWindow>();
            try
            {
                window.Show();
                window.position = new Rect(new Vector2(40, 60), Size);
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                    "Packages/com.yunxee.cocoflow/Editor/StateGraph/StateGraphEditor.uss");
                Assert.NotNull(sheet);
                window.rootVisualElement.styleSheets.Add(sheet);
                canvas.style.width = Size.x;
                canvas.style.height = Size.y;
                canvas.style.flexGrow = canvas.style.flexShrink = 0;
                window.rootVisualElement.Add(canvas);
                using var sampler = new Sg603Sampler(window, canvas);
                foreach (var step in sampler.Ready(cards)) yield return step;
                Assert.AreEqual(Size, canvas.contentRect.size);
                if (regression)
                {
                    foreach (var step in CheckGrid(sampler, canvas, controller)) yield return step;
                    yield break;
                }

                foreach (Sg603Sampler.Motion motion in Enum.GetValues(typeof(Sg603Sampler.Motion)))
                    foreach (var step in sampler.Measure(cards, asset.Layers[0].Transitions.Count, motion)) yield return step;
            }
            finally
            {
                window.Close();
            }
        }

        private static IEnumerable CheckGrid(Sg603Sampler sampler, StateGraphEditorCanvas canvas,
            StateGraphEditorController controller)
        {
            var session = controller.Session;
            var layer = session.SelectedLayerId;
            string json = EditorJsonUtility.ToJson(controller.Asset);
            var grid = canvas.Q("state-graph-canvas-grid");
            Assert.AreEqual(PickingMode.Ignore, grid.pickingMode);
            Assert.IsTrue((grid.usageHints & UsageHints.DynamicTransform) != 0);
            Assert.AreEqual(new Vector2(-96, -96), grid.layout.position);
            Assert.AreEqual(Size + Vector2.one * 96, grid.layout.size);
            Assert.AreEqual(new Vector2(15.25f, 2.125f), Sg603Sampler.Translation(grid));
            Vector2 anchor = canvas.LocalToWorld(new Vector2(380, 430));
            var initial = session.GetCanvasView(layer, default);
            foreach (bool cancel in new[] { true, false })
            {
                sampler.Pointer(EventType.MouseDown, anchor);
                sampler.Pointer(EventType.MouseDrag, anchor + new Vector2(80, 30));
                Assert.IsTrue(canvas.HasPointerCapture(PointerId.mousePointerId));
                Assert.AreNotEqual(initial.Pan, session.GetCanvasView(layer, default).Pan);
                if (cancel)
                {
                    using var evt = PointerCancelEvent.GetPooled();
                    evt.target = canvas;
                    canvas.SendEvent(evt);
                }
                else
                {
                    canvas.ReleasePointer(PointerId.mousePointerId);
                    sampler.Pointer(EventType.MouseMove, anchor);
                }
                foreach (var step in sampler.Repaint()) yield return step;
                Assert.IsFalse(canvas.HasPointerCapture(PointerId.mousePointerId));
                Assert.AreEqual(initial, session.GetCanvasView(layer, default));
                Assert.AreEqual(new Vector2(15.25f, 2.125f), Sg603Sampler.Translation(grid));
            }

            sampler.Pointer(EventType.MouseDown, anchor);
            foreach (var delta in new[] { new Vector2(6.25f, 7.5f), new Vector2(-70.5f, -55.75f),
                         new Vector2(2300.5f, -2100.25f) })
            {
                int before = sampler.Draws;
                sampler.Pointer(EventType.MouseDrag, anchor + delta);
                foreach (var step in sampler.Repaint()) yield return step;
                Assert.AreEqual(before, sampler.Draws);
                Assert.AreEqual(initial.Pan + delta, session.GetCanvasView(layer, default).Pan);
                Assert.AreEqual(initial.Pan, Saved().Pan);
            }
            Assert.AreEqual(new Vector2(11.75f, 13.875f), Sg603Sampler.Translation(grid));
            sampler.Pointer(EventType.MouseUp, anchor);
            Assert.IsFalse(canvas.HasPointerCapture(PointerId.mousePointerId));
            Assert.AreEqual(session.GetCanvasView(layer, default).Pan, Saved().Pan);

            session.SetCanvasView(layer, default, new StateGraphCanvasView(new Vector2(235.375f, -185.25f), .661f));
            canvas.Refresh();
            foreach (var step in sampler.Repaint()) yield return step;
            var content = canvas.Q("state-graph-canvas-content");
            for (int i = 0; i < 3; i++)
            {
                Vector2 point = content.WorldToLocal(anchor);
                int before = sampler.Draws;
                sampler.Wheel(anchor, i == 0 ? -1 : 1);
                foreach (var step in sampler.Repaint()) yield return step;
                Assert.AreEqual(i < 2 ? 1 : 0, sampler.Draws - before);
                Assert.Less(Vector2.Distance(point, content.WorldToLocal(anchor)), .01f);
                var view = session.GetCanvasView(layer, default);
                var saved = Saved();
                Assert.Less(Vector2.Distance(view.Pan, saved.Pan), .001f);
                Assert.AreEqual(view.Zoom, saved.Zoom, .000001f);
            }

            foreach (var size in new[] { new Vector2(812, 607), Size })
            {
                int before = sampler.Draws;
                canvas.style.width = size.x;
                canvas.style.height = size.y;
                foreach (var step in sampler.Repaint()) yield return step;
                Assert.AreEqual(size, canvas.contentRect.size);
                Assert.AreEqual(size + Vector2.one * 96, grid.layout.size);
                Assert.Greater(sampler.Draws, before);
            }
            Assert.AreEqual(json, EditorJsonUtility.ToJson(controller.Asset));

            StateGraphCanvasView Saved() =>
                StateGraphEditorSessionState.Load(controller.Asset).GetCanvasView(layer, default);
        }
    }

    internal sealed class Sg603Sampler : IDisposable
    {
        internal enum Motion { Pan, WheelLow, WheelHigh }
        private static readonly Vector2 StartPan = new Vector2(-32.75f, 18.125f);
        private const float LowZoom = .56792444f;
        private readonly EditorWindow window;
        private readonly StateGraphEditorCanvas canvas;
        private readonly VisualElement grid, content, edges, zoom;
        private readonly Action<MeshGenerationContext> drawGrid;
        private readonly Event input = new Event();
        private int paints, edgeDraws;
        private long gridTicks, paintedAt;
        internal int Draws { get; private set; }

        internal Sg603Sampler(EditorWindow window, StateGraphEditorCanvas canvas)
        {
            this.window = window;
            this.canvas = canvas;
            grid = canvas.Q("state-graph-canvas-grid");
            content = canvas.Q("state-graph-canvas-content");
            edges = canvas.Q("state-graph-edges");
            zoom = canvas.Q("state-graph-canvas-zoom");
            drawGrid = grid.generateVisualContent;
            Assert.NotNull(drawGrid);
            Assert.AreSame(canvas.panel, zoom.panel);
            grid.generateVisualContent = TimeGrid;
            edges.generateVisualContent += CountEdge;
            zoom.generateVisualContent += CountPaint;
        }

        public void Dispose()
        {
            grid.generateVisualContent = drawGrid;
            edges.generateVisualContent -= CountEdge;
            zoom.generateVisualContent -= CountPaint;
        }

        private void CountEdge(MeshGenerationContext _) => edgeDraws++;
        private void CountPaint(MeshGenerationContext _) => paints++;

        private void TimeGrid(MeshGenerationContext context)
        {
            long start = Stopwatch.GetTimestamp();
            drawGrid(context);
            gridTicks += Stopwatch.GetTimestamp() - start;
            Draws++;
        }

        // 只强制刷新缩放控件，避免测量操作本身触发点阵或边层绘制。
        internal IEnumerable Repaint()
        {
            int before = paints;
            zoom.MarkDirtyRepaint();
            window.Repaint();
            double deadline = EditorApplication.timeSinceStartup + 5;
            do
            {
                yield return null;
                paintedAt = Stopwatch.GetTimestamp();
                Assert.Less(EditorApplication.timeSinceStartup, deadline, "Missing zoom repaint");
            } while (paints == before);
        }

        internal IEnumerable Ready(int cards)
        {
            foreach (var step in Repaint()) yield return step;
            Assert.Greater(Draws, 0, "Missing initial grid");
            int before = Draws;
            grid.MarkDirtyRepaint();
            foreach (var step in Repaint()) yield return step;
            Assert.Greater(Draws, before, "Missing forced grid");
            ResetView(LowZoom);
            foreach (var step in Repaint()) yield return step;
            var nodes = canvas.Query<VisualElement>("state-card").ToList();
            Assert.AreEqual(cards, nodes.Count);
            Assert.Greater(canvas.contentRect.width, 0);
            if (window is StateGraphTestPanelWindow)
                Assert.AreEqual(Math.Min(cards, 7), nodes.Count(node => node.worldBound.Overlaps(canvas.worldBound)));
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(StateGraphEditorCanvas).Assembly);
            Debug.Log($"SG603 cards={cards} viewport={canvas.contentRect} window={window.position} " +
                $"scale={EditorGUIUtility.pixelsPerPoint} backend={SystemInfo.graphicsDeviceType} " +
                $"coverage={UnityEngine.TestTools.Coverage.enabled} package={package.resolvedPath}");
        }

        internal static Vector2 Translation(VisualElement element)
        {
            var value = element.style.translate.value;
            return new Vector2(value.x.value, value.y.value);
        }

        private void ResetView(float scale)
        {
            zoom.Q<Slider>().value = scale;
            Vector2 center = canvas.worldBound.center;
            Pointer(EventType.MouseDown, center);
            Pointer(EventType.MouseDrag, center + StartPan - Translation(content));
            Pointer(EventType.MouseUp, center);
        }

        internal void Pointer(EventType kind, Vector2 position)
        {
            input.type = kind;
            input.button = 2;
            input.mousePosition = position;
            using EventBase evt = kind switch
            {
                EventType.MouseDown => PointerDownEvent.GetPooled(input),
                EventType.MouseUp => PointerUpEvent.GetPooled(input),
                _ => PointerMoveEvent.GetPooled(input)
            };
            evt.target = canvas;
            canvas.SendEvent(evt);
        }

        internal void Wheel(Vector2 position, float delta)
        {
            input.type = EventType.ScrollWheel;
            input.button = 0;
            input.mousePosition = position;
            input.delta = new Vector2(0, delta);
            using var evt = WheelEvent.GetPooled(input);
            evt.target = canvas;
            canvas.SendEvent(evt);
        }

        internal IEnumerable Measure(int cards, int transitions, Motion motion)
        {
            bool full = window is StateGraphEditorWindow;
            int count = full ? 24 : 20;
            Vector2 size = canvas.contentRect.size;
            var samples = new List<Sample>(count * 3);
            for (int round = 0; round < 3; round++)
            {
                float scale = motion == Motion.WheelHigh ? 1.12f : LowZoom;
                ResetView(scale);
                foreach (var step in Repaint()) yield return step;
                Vector2 anchor = full ? canvas.worldBound.center : canvas.LocalToWorld(new Vector2(290, 320));
                Vector2 point = (canvas.WorldToLocal(anchor) - StartPan) / scale;
                CheckView(StartPan, scale);
                if (motion == Motion.Pan) Pointer(EventType.MouseDown, anchor);
                for (int i = 0; i < count + 6; i++)
                {
                    var offset = full ? new Vector2(i * 5 - 71, i * 3 - 35)
                        : new Vector2(i * 11 % 91 - 45, i * 7 % 49 - 24);
                    float dy = i % 8 < 4 ? -1 : 1;
                    int before = Draws;
                    edgeDraws = 0;
                    gridTicks = 0;
                    long start = Stopwatch.GetTimestamp();
                    if (motion == Motion.Pan) Pointer(EventType.MouseDrag, anchor + offset);
                    else Wheel(anchor, dy);
                    long dispatched = Stopwatch.GetTimestamp();
                    // 派发期间若已同步绘制，T 只计一次这段时间。
                    long overlap = gridTicks;
                    foreach (var step in Repaint()) yield return step;
                    var sample = new Sample(round, i - 6, Translation(content), content.style.scale.value.value.x,
                        dispatched - start, gridTicks, overlap, paintedAt - start, Draws - before, edgeDraws);

                    if (motion == Motion.Pan) CheckView(StartPan + offset, scale);
                    else
                    {
                        scale *= dy < 0 ? 1.015f : 1f / 1.015f;
                        CheckView(canvas.WorldToLocal(anchor) - point * scale, scale);
                    }
                    Assert.AreEqual(size, canvas.contentRect.size);
                    if (i >= 6)
                    {
                        Assert.Zero(edgeDraws);
                        samples.Add(sample);
                    }
                }
                if (motion == Motion.Pan)
                {
                    Pointer(EventType.MouseUp, anchor);
                    Assert.IsFalse(canvas.HasPointerCapture(PointerId.mousePointerId));
                }
            }

            Assert.AreEqual(3 * count, samples.Count);
            var log = new StringBuilder("SG603,cards,edges,gesture,width,height,round,index,x,y,zoom,dispatch_us,grid_us,overlap_us,T_us,W_us,draws,edge_draws");
            foreach (var row in samples)
            {
                log.AppendLine();
                log.Append(FormattableString.Invariant($"SG603,{cards},{transitions},{motion},{size.x:R},{size.y:R},"));
                log.Append(FormattableString.Invariant($"{row.Round},{row.Index},{row.Pan.x:R},{row.Pan.y:R},{row.Zoom:R},"));
                log.Append(FormattableString.Invariant($"{row.Dispatch:F3},{row.Grid:F3},{row.Overlap:F3},{row.T:F3},{row.W:F3},{row.Draws},{row.Edges}"));
            }
            Debug.Log(log.ToString());
            Debug.Log($"SG603 {cards}/{transitions} {motion} n={samples.Count} P50/P95 (us) " +
                $"T={Percentiles(samples.Select(s => s.T))} W={Percentiles(samples.Select(s => s.W))}");
        }

        private void CheckView(Vector2 pan, float scale)
        {
            Assert.Less(Vector2.Distance(pan, Translation(content)), .01f);
            Assert.AreEqual(scale, content.style.scale.value.value.x, .00001f);
        }

        private static string Percentiles(IEnumerable<double> values)
        {
            double[] sorted = values.OrderBy(v => v).ToArray();
            int mid = sorted.Length / 2;
            double p50 = (sorted[mid - 1] + sorted[mid]) / 2;
            double p95 = sorted[(int)Math.Ceiling(sorted.Length * .95) - 1];
            return FormattableString.Invariant($"{p50:F3}/{p95:F3}");
        }

        private readonly struct Sample
        {
            internal readonly int Round, Index, Draws, Edges;
            internal readonly Vector2 Pan;
            internal readonly float Zoom;
            internal readonly double Dispatch, Grid, Overlap, W;
            internal double T => Dispatch + Grid - Overlap;

            internal Sample(int round, int index, Vector2 pan, float zoom, long dispatch, long grid,
                long overlap, long wait, int draws, int edges)
            {
                Round = round;
                Index = index;
                Pan = pan;
                Zoom = zoom;
                Dispatch = Us(dispatch);
                Grid = Us(grid);
                Overlap = Us(overlap);
                W = Us(wait);
                Draws = draws;
                Edges = edges;
            }

            private static double Us(long ticks) => ticks * (1000000d / Stopwatch.Frequency);
        }
    }
}
