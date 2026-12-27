using Ao.Core.Navigation;
using Ao.Core.Transforms;

namespace Ao.Core.Analysis.Fingering;

/// <summary>每手一指。Unassigned 表示存在尚未解决的输入冲突。</summary>
public enum Hand
{
    /// <summary>未分配。</summary>
    Unassigned,
    /// <summary>左手。</summary>
    Left,
    /// <summary>右手。</summary>
    Right
}

/// <summary>一次触摸的类型。连弧可包含多个谱面物件。</summary>
public enum ContactKind
{
    /// <summary>地键。</summary>
    Tap,
    /// <summary>地面长条。</summary>
    Hold,
    /// <summary>实弧或连续实弧。</summary>
    Arc,
    /// <summary>普通天键。</summary>
    ArcTap,
    /// <summary>变宽天键。</summary>
    WideArcTap
}

/// <summary>仅在同一谱面版本内有效。天键使用父弧 ID 和原始下标，主体下标为 -1。</summary>
public readonly record struct ContactKey(long ObjectId, int ArcTapIndex = -1);

/// <summary>判定面上的 AFF 坐标。地面世界高度为 0，AFF 的 Y=0 对应世界高度 1。</summary>
public readonly record struct TouchPoint(double X, double Y)
{
    /// <summary>地面轨道中心，包含 0、5 轨。</summary>
    public static TouchPoint Ground(int track) => new(OverviewLayout.TrackX(track), -1.0 / 4.5);

    /// <summary>按 A+ 的世界单位比例换算，距离单位为两条地面轨道的宽度。</summary>
    public double DistanceTo(TouchPoint other)
    {
        double dx = X - other.X, dy = (Y - other.Y) * (4.5 / 8.5);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

/// <summary>不持有宿主对象的单段轨迹，起止时刻为 AFF 毫秒。仅实弧携带颜色。</summary>
public sealed record ContactSegment(ContactKey Key, int Start, int End, TouchPoint From, TouchPoint To,
    string Curve, int? Color = null)
{
    /// <summary>在本段内插值，越界时停在端点。</summary>
    public TouchPoint At(double timing)
    {
        if (timing <= Start) return From;
        if (timing >= End) return To;
        double t = (timing - Start) / ((double)End - Start);
        return new TouchPoint(ArcGeometry.X(From.X, To.X, t, Curve), ArcGeometry.Y(From.Y, To.Y, t, Curve));
    }
}

/// <summary>一次按下到松开的轨迹。连续实弧仅在开头参与分手，保留每段的来源与原曲线。</summary>
public sealed class Contact
{
    internal Contact(ContactKind kind, IReadOnlyList<ContactSegment> segments)
    {
        Kind = kind;
        Segments = Array.AsReadOnly(segments.ToArray());
        if (kind != ContactKind.Arc) return;
        // 以时长加权，等分同色音弧不应放大颜色的影响。
        double duration = 0, blue = 0, red = 0;
        foreach (var segment in Segments)
        {
            double length = (double)segment.End - segment.Start;
            duration += length;
            if (segment.Color == 0) blue += length;
            if (segment.Color == 1) red += length;
        }
        if (duration > 0) (BlueShare, RedShare) = (blue / duration, red / duration);
    }

    internal double BlueShare { get; }
    internal double RedShare { get; }

    /// <summary>动作类型。</summary>
    public ContactKind Kind { get; }
    /// <summary>按时间排序的来源物件及其轨迹。</summary>
    public IReadOnlyList<ContactSegment> Segments { get; }
    /// <summary>起始物件或子天键。</summary>
    public ContactKey Key => Segments[0].Key;
    /// <summary>按下时间。</summary>
    public int Start => Segments[0].Start;
    /// <summary>松手时间。点击与按下时间相同。</summary>
    public int End => Segments[^1].End;
    /// <summary>按下位置。</summary>
    public TouchPoint From => Segments[0].From;
    /// <summary>松手位置。</summary>
    public TouchPoint To => Segments[^1].To;

    /// <summary>求动作在给定谱面时间的位置。连弧容差产生的短空隙保持上一段末端。</summary>
    public TouchPoint At(double timing)
    {
        int lo = 0, hi = Segments.Count;
        while (lo + 1 < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Segments[mid].Start <= timing) lo = mid;
            else hi = mid;
        }
        return Segments[lo].At(timing);
    }
}

/// <summary>本次分析中需要复核的情况。</summary>
public enum FingeringIssueKind
{
    /// <summary>无法安全转换为动作的物件。</summary>
    InvalidObject,
    /// <summary>不能唯一还原的连弧关系。</summary>
    AmbiguousConnection,
    /// <summary>按完整持续时长计算，当前所需触点超过两个。</summary>
    FingerConflict,
    /// <summary>上一次冲突的持续动作仍未结束。</summary>
    UnresolvedHold
}

/// <summary>可定位的输入或模型问题。</summary>
public sealed record FingeringIssue(FingeringIssueKind Kind, int Timing, IReadOnlyList<ContactKey> Sources, string Message);

/// <summary>推荐动作的各项软代价。仅在同一套权重下有比较意义。</summary>
public readonly record struct FingeringCost(double Travel, double Repeat, double Side, double Color, double Crossing)
{
    /// <summary>选择本动作的增量代价。</summary>
    public double Total => Travel + Repeat + Side + Color + Crossing;
}

/// <summary>改用另一手时全谱最优总成本的增量。无可行替代或未分配时增量为空。</summary>
public sealed record FingeringDecision(Contact Contact, Hand Hand, FingeringCost Cost,
    double? AlternativeCostDelta, bool IsAmbiguous)
{
    /// <summary>仅用于普通或变宽天键。保持其余动作分配不变时，单独换手可行且代价增量在歧义阈值内。</summary>
    public bool CanUseEitherHand { get; init; }
}

/// <summary>与来源谱面版本绑定的分析结果。总成本只覆盖已分配动作。</summary>
public sealed record FingeringReport(string ChartId, long Revision, IReadOnlyList<FingeringDecision> Decisions,
    IReadOnlyList<FingeringIssue> Issues, double TotalCost);
