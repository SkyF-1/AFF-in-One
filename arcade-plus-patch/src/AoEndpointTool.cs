using System;
using Arcade.Compose;
using Arcade.Compose.Command;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using UnityEngine;
using UnityEngine.InputSystem;

namespace AFFinOne.AoBridge
{
    /// <summary>固定端点时间。Arc 命中和吸附按屏幕距离判断，坐标网格沿用 A+ 的设置。</summary>
    internal sealed class AoEndpointTool : IDisposable
    {
        private const float Reveal = 52f, Hit = 15f, Capture = 12f, Release = 20f;
        private enum SnapMode { Arc, Grid, Free }
        private readonly EndpointGrid grid = new EndpointGrid();
        private readonly EndpointGlow glow = new EndpointGlow();
        private Joint joint;
        private int side; // -1 前段尾，+1 后段头，0 联动或独立端点
        private bool split;
        private float opacity;
        private Drag drag;
        internal bool Dragging => drag != null;

        private readonly struct End
        {
            internal readonly ArcArc Arc;
            internal readonly bool Start;
            internal End(ArcArc arc, bool start) { Arc = arc; Start = start; }
            internal int Time => Start ? Arc.Timing : Arc.EndTiming;
            internal float Z => (Start ? Arc.Position : Arc.EndPosition) / -1000f;
            internal Vector2 XY => Start ? new Vector2(Arc.XStart, Arc.YStart) : new Vector2(Arc.XEnd, Arc.YEnd);
            internal void Write(ArcArc target, Vector2 xy)
            {
                if (Start) { target.XStart = xy.x; target.YStart = xy.y; }
                else { target.XEnd = xy.x; target.YEnd = xy.y; }
            }

            // A+ 的 ArcGroup 还包含近似相接的弧。仅让同层、同时间、同坐标的一对首尾联动。
            internal End Partner()
            {
                if (Arc.ArcGroup != null)
                    foreach (ArcArc other in Arc.ArcGroup)
                    {
                        if (other == Arc || !Editable(other) || other.TimingGroup != Arc.TimingGroup ||
                            other.IsVoid != Arc.IsVoid) continue;
                        End candidate = new End(other, !Start);
                        if (candidate.Time == Time && candidate.XY.Equals(XY)) return candidate;
                    }
                return this;
            }

            internal Vector2 Inward(Camera camera, Vector2 center)
            {
                float t = Start ? .12f : .88f;
                int time = Arc.Timing + (int)Math.Round((Arc.EndTiming - Arc.Timing) * t);
                float z = ArcTimingManager.Instance.CalculatePositionByTiming(time, Arc.TimingGroup) / -1000f;
                Vector2 inner = Project(camera, Sample(Arc, t), z);
                return (inner - center).normalized;
            }
        }

        private struct Joint
        {
            internal End Tail, Head;
            internal Vector2 Axis;
            internal bool Paired => Tail.Arc != Head.Arc;
        }

        private sealed class Drag
        {
            internal long Revision;
            internal string Chart;
            internal Vector2 Press, Origin, Offset;
            internal End First, Second;
            internal ArcArc FirstValues, SecondValues, Snapped;
            internal bool LeftOrigin;
            internal AdeCommandManager Commands;

            // 与 A+ 重选坐标相同的预备命令。仅首次发生位移时创建，整个拖动共用一个撤销项。
            internal void Preview(Vector2 point)
            {
                if (First.XY.Equals(point)) return;
                if (Commands == null)
                {
                    FirstValues = (ArcArc)First.Arc.Clone();
                    First.Write(FirstValues, point);
                    ICommand command = new EditArcEventCommand(First.Arc, FirstValues);
                    if (Second.Arc != null)
                    {
                        SecondValues = (ArcArc)Second.Arc.Clone();
                        Second.Write(SecondValues, point);
                        command = new BatchCommand(new[] { command, new EditArcEventCommand(Second.Arc, SecondValues) },
                            PluginText.Get("MoveEndpoint"));
                    }
                    AdeCommandManager.Instance.Prepare(command);
                    Commands = AdeCommandManager.Instance;
                    return;
                }
                Update(First, FirstValues, point);
                if (SecondValues != null) Update(Second, SecondValues, point);
            }

            private static void Update(End end, ArcArc values, Vector2 point)
            {
                end.Write(values, point);
                end.Write(end.Arc, point);
                end.Arc.Rebuild();
            }

            internal void Finish(bool commit)
            {
                if (Commands == null || Commands != AdeCommandManager.Instance) return;
                if (!commit || First.XY.Equals(Origin)) Commands.Cancel();
                else
                {
                    // A+ 重算关系会遍历整谱的 Arc 对。连续预览只重建拖动的弧，提交时再统一刷新。
                    ArcArcManager.Instance.CalculateArcRelationship();
                    Commands.Commit();
                }
            }
        }

        private static bool Editable(ArcArc arc) =>
            arc.Enable && !arc.IsVariousSizedArctap && arc.EndTiming >= arc.Timing && !arc.GroupHide();

        private static Vector2 Sample(ArcArc arc, float t)
        {
            if (t <= 0) return new Vector2(arc.XStart, arc.YStart);
            if (t >= 1) return new Vector2(arc.XEnd, arc.YEnd);
            return new Vector2(ArcAlgorithm.X(arc.XStart, arc.XEnd, t, arc.CurveType),
                ArcAlgorithm.Y(arc.YStart, arc.YEnd, t, arc.CurveType));
        }

        private static Vector3 Project(Camera camera, Vector2 point, float z) =>
            camera.WorldToScreenPoint(new Vector3(ArcAlgorithm.ArcXToWorld(point.x), ArcAlgorithm.ArcYToWorld(point.y), z));

        private static bool Visible(Camera camera, Vector3 screen) =>
            screen.z > 0 && camera.pixelRect.Contains((Vector2)screen);

        // 两个逻辑半区固定在真实端点，不读取微光的尺寸、分离进度或悬停缩放。
        private bool Locate(Camera camera, Vector2 mouse, bool alt)
        {
            float best = Reveal * Reveal;
            End nearest = default;
            Vector2 center = default;
            int now = ArcGameplayManager.Instance.ChartTiming;
            foreach (ArcArc arc in ArcArcManager.Instance.Arcs)
            {
                if (!Editable(arc)) continue;
                for (int i = 0; i < 2; ++i)
                {
                    End end = new End(arc, i == 0);
                    if (end.Time < now || Math.Abs(end.Z) > 100) continue;
                    Vector3 screen = Project(camera, end.XY, end.Z);
                    if (!Visible(camera, screen)) continue;
                    float dist = ((Vector2)screen - mouse).sqrMagnitude;
                    if (dist >= best) continue;
                    best = dist;
                    center = screen;
                    nearest = end;
                }
            }
            if (nearest.Arc == null) { ClearHover(); return false; }
            End partner = nearest.Partner();
            End tail = nearest.Start ? partner : nearest;
            End head = nearest.Start ? nearest : partner;
            if (tail.Arc != joint.Tail.Arc || head.Arc != joint.Head.Arc || tail.Start != joint.Tail.Start)
                ClearHover();
            Vector2 axis = head.Inward(camera, center);
            if (tail.Arc != head.Arc) axis -= tail.Inward(camera, center);
            joint = new Joint { Tail = tail, Head = head, Axis = axis.sqrMagnitude < .0001f ? Vector2.right : axis.normalized };
            split = joint.Paired && alt;
            opacity = Mathf.Clamp01((Reveal - (float)Math.Sqrt(best)) / (Reveal - Hit));
            bool hit = best <= Hit * Hit;
            if (!split || !hit) side = 0;
            else
            {
                float projection = Vector2.Dot(mouse - center, joint.Axis);
                if (Math.Abs(projection) >= .9f) side = projection < 0 ? -1 : 1;
            }
            return hit && (!split || side != 0);
        }

        private void Begin(Camera camera, Vector2 mouse, long revision, string chart)
        {
            End first = side > 0 ? joint.Head : joint.Tail;
            drag = new Drag
            {
                First = first, Second = joint.Paired && !split ? joint.Head : default,
                Origin = first.XY, Press = mouse, Revision = revision, Chart = chart,
                Offset = (Vector2)Project(camera, first.XY, first.Z) - mouse
            };
        }

        private Vector2 Snap(Camera camera, Vector2 screen, Vector2 free, SnapMode mode)
        {
            int time = drag.First.Time;
            float plane = drag.First.Z;
            if (!drag.LeftOrigin && (screen - (Vector2)Project(camera, drag.Origin, plane)).sqrMagnitude > Release * Release)
                drag.LeftOrigin = true;
            if (mode != SnapMode.Arc)
            {
                drag.Snapped = null;
                return mode == SnapMode.Grid ? grid.Attach(free) : free;
            }
            float best = Capture * Capture;
            ArcArc closest = null;
            Vector2 result = free;
            foreach (ArcArc arc in ArcArcManager.Instance.Arcs)
            {
                if (arc == drag.First.Arc || arc == drag.Second.Arc || time < arc.Timing || time > arc.EndTiming ||
                    !Editable(arc)) continue;
                // 不把不同滚速下仅在屏幕上相交的物件误当作同一时间平面。
                if (arc.TimingGroup != drag.First.Arc.TimingGroup &&
                    Math.Abs(ArcTimingManager.Instance.CalculatePositionByTiming(time, arc.TimingGroup) / -1000f - plane) > .001f)
                    continue;
                int duration = arc.EndTiming - arc.Timing;
                Vector2 sample = Sample(arc, duration == 0 ? 0f : (time - arc.Timing) / (float)duration);
                if (!drag.LeftOrigin && sample.Equals(drag.Origin)) continue;
                Vector3 target = Project(camera, sample, plane);
                if (!Visible(camera, target)) continue;
                float d = ((Vector2)target - screen).sqrMagnitude;
                if (arc == drag.Snapped && d <= Release * Release) return sample;
                if (d > best) continue;
                best = d;
                closest = arc;
                result = sample;
            }
            drag.Snapped = closest;
            return result;
        }

        private bool Move(Camera camera, Vector2 mouse, SnapMode mode)
        {
            if (mode == SnapMode.Grid) grid.Show(drag.First.Z);
            else grid.Hide();
            if (drag.Commands == null && (mouse - drag.Press).sqrMagnitude < 4) return true;
            Vector2 screen = mouse + drag.Offset;
            Ray ray = camera.ScreenPointToRay(screen);
            if (Math.Abs(ray.direction.z) < .00001f) return false;
            float distance = (drag.First.Z - ray.origin.z) / ray.direction.z;
            if (distance < 0) return false;
            Vector3 world = ray.GetPoint(distance);
            Vector2 free = new Vector2(ArcAlgorithm.WorldXToArc(world.x), ArcAlgorithm.WorldYToArc(world.y));
            Vector2 point = Snap(camera, screen, free, mode);
            if (mode != SnapMode.Grid && (mouse - drag.Press).sqrMagnitude < .25f) point = drag.Origin;
            drag.Preview(point);
            return true;
        }

        internal bool HandleInput(long revision, string chart)
        {
            Mouse mouse = Mouse.current;
            Keyboard keys = Keyboard.current;
            Camera camera = AdeCursorManager.Instance == null ? null : AdeCursorManager.Instance.GameplayCamera;
            bool pressed = mouse != null && mouse.leftButton.wasPressedThisFrame;
            bool consume = Dragging || (pressed && AdeGameplayContentInputHandler.InputActive);
            try
            {
                if (mouse == null || camera == null || ArcArcManager.Instance == null ||
                    ArcTimingManager.Instance == null || AdeCommandManager.Instance == null ||
                    !AdeGameplayContentInputHandler.InputActive)
                {
                    Cancel();
                    return consume;
                }
                Vector2 position = mouse.position.ReadValue();
                if (drag == null)
                {
                    if (!Locate(camera, position, keys != null && keys.altKey.isPressed) || !pressed) return consume;
                    Begin(camera, position, revision, chart);
                }
                // Alt 在按下鼠标时锁定编辑对象。之后每帧读取吸附模式，Ctrl 始终优先。
                SnapMode mode = keys != null && keys.ctrlKey.isPressed ? SnapMode.Free :
                    keys != null && keys.shiftKey.isPressed ? SnapMode.Grid : SnapMode.Arc;
                if (drag.Revision != revision || drag.Chart != chart || !Editable(drag.First.Arc) ||
                    (drag.Second.Arc != null && !Editable(drag.Second.Arc)) ||
                    (!mouse.leftButton.isPressed && !mouse.leftButton.wasReleasedThisFrame) ||
                    !Move(camera, position, mode))
                {
                    Cancel();
                    return true;
                }
                if (mouse.leftButton.wasReleasedThisFrame)
                {
                    grid.Hide();
                    drag.Finish(true);
                    drag = null;
                    Locate(camera, position, keys != null && keys.altKey.isPressed);
                }
                return true;
            }
            catch (Exception ex)
            {
                Cancel();
                if (AdeToast.Instance != null) AdeToast.Instance.Show(PluginText.Format("EndpointFailed", ex.Message));
                return true;
            }
        }

        internal void Render()
        {
            if (joint.Tail.Arc == null || AdeCursorManager.Instance == null) return;
            Camera camera = AdeCursorManager.Instance.GameplayCamera;
            if (camera == null) return;
            Vector2 tail = Project(camera, joint.Tail.XY, joint.Tail.Z);
            Vector2 head = Project(camera, joint.Head.XY, joint.Head.Z);
            glow.Show(tail, head, joint.Axis, opacity, split, side, drag?.Snapped != null);
        }

        private void ClearHover()
        {
            if (joint.Tail.Arc == null) return;
            joint = default;
            side = 0;
            split = false;
            glow.Hide();
        }

        internal void Cancel()
        {
            Drag old = drag;
            drag = null;
            ClearHover();
            try { grid.Hide(); }
            finally { old?.Finish(false); }
        }

        public void Dispose() { glow.Dispose(); }
    }
}
