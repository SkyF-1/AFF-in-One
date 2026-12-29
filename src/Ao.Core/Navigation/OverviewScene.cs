using Ao.Bridge.V6;
using Ao.Core.Transforms;

namespace Ao.Core.Navigation;

/// <summary>一个曲线采样点，包含毫秒时间、横坐标和高度。</summary>
public readonly record struct OverviewPoint(double Timing, double X, double Height);
/// <summary>原始音符与可复用的曲线采样结果。</summary>
public sealed record OverviewNote(NavigationNote Note, OverviewPoint[] Points);
/// <summary>可连续绘制的同色同组音弧链，仅在整条链首尾封口。</summary>
public sealed record OverviewArcPath(NavigationNote Style, OverviewPoint[] Points);

/// <summary>不可变的导航几何和区间树。滚动只查询相交物件，包括跨越视窗的长条。</summary>
public sealed class OverviewScene
{
    private sealed record Node(OverviewNote Value, Node? Left, Node? Right, double MaxEnd);
    private readonly Node? _root;
    private readonly NavigationWidening[] _widenings;
    private readonly Dictionary<OverviewNote, OverviewArcPath> _paths = new();
    /// <summary>获取物件所属的连续音弧链。</summary>
    public OverviewArcPath ArcPath(OverviewNote note) => _paths[note];
    /// <summary>建立当前索引时的完整谱面快照。</summary>
    public NavigationSnapshot Snapshot { get; }
    /// <summary>小节与节奏标注索引。</summary>
    public OverviewAnnotations Annotations { get; }
    /// <summary>当前时间组对应的可逆纵向卷轴。</summary>
    public OverviewScrollAxis ScrollAxis { get; }
    /// <summary>导航包含的最早时间，包含负时间。</summary>
    public double MinTime { get; }
    /// <summary>导航包含的最晚时间。</summary>
    public double MaxTime { get; }
    /// <summary>是否存在六轨场景控制；物件坐标或轨道编号不会启用扩展轨道。</summary>
    public bool HasExtendedLanes => _widenings.Length != 0;
    /// <summary>横向绘制范围的左端，只由场景控制决定。</summary>
    public double MinX => OverviewLayout.MinX(HasExtendedLanes);
    /// <summary>横向绘制范围的右端，只由场景控制决定。</summary>
    public double MaxX => OverviewLayout.MaxX(HasExtendedLanes);

    /// <summary>从完整谱面快照建立不可变几何和时间区间索引。</summary>
    public OverviewScene(NavigationSnapshot snapshot)
    {
        Snapshot = snapshot;
        Annotations = new OverviewAnnotations(snapshot);
        ScrollAxis = new OverviewScrollAxis(snapshot.ScrollTimings.Count > 0 ? snapshot.ScrollTimings : snapshot.Timings);
        _widenings = snapshot.Widenings.OrderBy(w => w.Timing).ToArray();
        OverviewNote[] notes = snapshot.Notes.Select(n => new OverviewNote(n, Sample(n)))
            .OrderBy(n => n.Note.Timing).ToArray();
        for (int index = 0; index < notes.Length; index++)
        {
            var note = notes[index];
            if (note.Note.Kind != "arc" || note.Note.EndTiming <= note.Note.Timing) continue;
            var boundaries = ScrollAxis.Boundaries(note.Note.Timing, note.Note.EndTiming).Select(t => At(note.Note,
                (t - note.Note.Timing) / (note.Note.EndTiming - note.Note.Timing)));
            notes[index] = note with { Points = note.Points.Concat(boundaries).OrderBy(p => p.Timing).Distinct().ToArray() };
        }
        BuildArcPaths(notes);
        _root = Build(notes, 0, notes.Length);
        MinTime = Math.Min(0, notes.Select(n => (double)n.Note.Timing).DefaultIfEmpty(0).Min());
        MaxTime = Math.Max(1, Math.Max(snapshot.Length,
            notes.Select(n => (double)Math.Max(n.Note.Timing, n.Note.EndTiming)).DefaultIfEmpty(0).Max()));
    }

    private void BuildArcPaths(OverviewNote[] notes)
    {
        var arcs = notes.Where(n => n.Note.Kind == "arc").ToArray();
        static (int, double, double, int, int, string) Key(NavigationNote n, bool end) =>
            (end ? n.EndTiming : n.Timing, Math.Round(end ? n.XEnd : n.XStart, 6),
                Math.Round(end ? n.YEnd : n.YStart, 6), n.Color, n.TimingGroup, n.LineType);
        var ends = arcs.GroupBy(n => Key(n.Note, true)).ToDictionary(g => g.Key, g => g.ToArray());
        var starts = arcs.GroupBy(n => Key(n.Note, false)).ToDictionary(g => g.Key, g => g.ToArray());
        var next = new Dictionary<OverviewNote, OverviewNote>();
        var previous = new HashSet<OverviewNote>();
        foreach (var n in arcs)
        {
            if (n.Note.HasHead || !ends.TryGetValue(Key(n.Note, false), out var candidates) || candidates.Length != 1 ||
                starts[Key(n.Note, false)].Length != 1 || candidates[0] == n || candidates[0].Note.EndTiming <= candidates[0].Note.Timing) continue;
            next[candidates[0]] = n; previous.Add(n);
        }
        var visited = new HashSet<OverviewNote>();
        foreach (var first in arcs.OrderBy(n => previous.Contains(n)))
        {
            if (visited.Contains(first)) continue;
            var members = new List<OverviewNote>(); var points = new List<OverviewPoint>();
            var current = first;
            do
            {
                if (!visited.Add(current)) break;
                members.Add(current);
                foreach (var point in current.Points) if (points.Count == 0 || points[^1] != point) points.Add(point);
            } while (next.TryGetValue(current, out current!));
            var path = new OverviewArcPath(first.Note, points.ToArray());
            foreach (var member in members) _paths[member] = path;
        }
    }

    /// <summary>求任意谱面时间的扩展轨道可见度，匹配 A+ 的启用、关闭和过渡行为。</summary>
    public double LaneOpacity(double timing)
    {
        int lo = 0, hi = _widenings.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_widenings[mid].Timing <= timing) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return 0;
        NavigationWidening control = _widenings[lo - 1];
        double offset = timing - control.Timing;
        if (offset <= 0) return control.Enable ? 0 : 1;
        if (offset >= control.Duration || control.Duration <= 0) return control.Enable ? 1 : 0;
        double progress = offset / control.Duration;
        return control.Enable ? progress : 1 - progress;
    }

    /// <summary>查找与可见时间范围相交的物件，包括跨界长条。</summary>
    public void Query(double from, double to, List<OverviewNote> result)
    {
        result.Clear();
        Visit(_root, from, to, result);
    }

    private static Node? Build(OverviewNote[] notes, int start, int count)
    {
        if (count == 0) return null;
        int mid = start + count / 2;
        Node? left = Build(notes, start, mid - start);
        Node? right = Build(notes, mid + 1, start + count - mid - 1);
        double end = Math.Max(notes[mid].Note.Timing, notes[mid].Note.EndTiming);
        return new Node(notes[mid], left, right, Math.Max(end, Math.Max(left?.MaxEnd ?? end, right?.MaxEnd ?? end)));
    }

    private static void Visit(Node? node, double from, double to, List<OverviewNote> result)
    {
        if (node == null || node.MaxEnd < from) return;
        Visit(node.Left, from, to, result);
        NavigationNote n = node.Value.Note;
        if (n.Timing > to) return;
        if (Math.Max(n.Timing, n.EndTiming) >= from) result.Add(node.Value);
        Visit(node.Right, from, to, result);
    }

    /// <summary>高度映射为不透明度；低处仍保留可辨认的下限。</summary>
    public static double HeightOpacity(double height) => 0.25 + 0.75 * Math.Clamp(height, 0, 1);

    /// <summary>按音弧的归一化进度采样时间、横坐标和高度。</summary>
    public static OverviewPoint At(NavigationNote note, double progress)
        => new(note.Timing + ((double)note.EndTiming - note.Timing) * progress,
            ArcGeometry.X(note.XStart, note.XEnd, progress, note.CurveType),
            ArcGeometry.Y(note.YStart, note.YEnd, progress, note.CurveType));

    private static OverviewPoint[] Sample(NavigationNote note)
    {
        if (note.Kind != "arc")
            return new[] { new OverviewPoint(note.Timing, OverviewLayout.TrackX(note.Track), 0) };
        // 不以毫秒逐点采样。按归一化空间误差细分，几何可以跨帧、跨缩放复用。
        var points = new List<OverviewPoint> { At(note, 0) };
        Subdivide(note, 0, 1, points, 0);
        return points.ToArray();
    }

    private static void Subdivide(NavigationNote note, double a, double b, List<OverviewPoint> points, int depth)
    {
        OverviewPoint first = At(note, a), last = At(note, b);
        bool split = Math.Abs(first.Height - last.Height) > 1.0 / 32;
        foreach (double fraction in new[] { 0.25, 0.5, 0.75 })
        {
            OverviewPoint actual = At(note, a + (b - a) * fraction);
            if (Math.Abs(actual.X - (first.X + (last.X - first.X) * fraction)) > 0.001 ||
                Math.Abs(actual.Height - (first.Height + (last.Height - first.Height) * fraction)) > 0.01)
                split = true;
        }
        if (split && depth < 10)
        {
            double mid = (a + b) / 2;
            Subdivide(note, a, mid, points, depth + 1);
            Subdivide(note, mid, b, points, depth + 1);
        }
        else points.Add(last);
    }
}
