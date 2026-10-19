using Ao.Bridge.V5;

namespace Ao.Core.Transforms;

/// <summary>一段拆分后的 Arc 几何。</summary>
/// <param name="Timing">起点时间。</param>
/// <param name="EndTiming">终点时间。</param>
/// <param name="XStart">起点 X。</param>
/// <param name="YStart">起点 Y。</param>
/// <param name="XEnd">终点 X。</param>
/// <param name="YEnd">终点 Y。</param>
public sealed record ArcSplitSegment(
    int Timing,
    int EndTiming,
    double XStart,
    double YStart,
    double XEnd,
    double YEnd);

/// <summary>Arc 曲线采样与等分计算。</summary>
public static class ArcGeometry
{
    /// <summary>按时间把 Arc 等分，并从原曲线采样切点坐标。</summary>
    /// <param name="arc">原 Arc。</param>
    /// <param name="parts">份数。</param>
    /// <returns>依次排列的分段。</returns>
    public static IReadOnlyList<ArcSplitSegment> Split(ArcObjectData arc, int parts)
    {
        if (parts < 1) throw new ArgumentOutOfRangeException(nameof(parts), "份数必须大于 0。");
        if (arc.EndTiming <= arc.Timing) throw new InvalidOperationException("Arc 的持续时间必须大于 0。");

        int duration = arc.EndTiming - arc.Timing;
        if (parts > duration)
        {
            throw new InvalidOperationException($"Arc #{arc.Id} 只有 {duration} ms，无法拆成 {parts} 段。");
        }

        int[] cuts = new int[parts + 1];
        for (int i = 0; i <= parts; i++)
        {
            cuts[i] = arc.Timing + (int)Math.Round((double)duration * i / parts, MidpointRounding.AwayFromZero);
        }

        cuts[0] = arc.Timing;
        cuts[parts] = arc.EndTiming;
        for (int i = 1; i <= parts; i++)
        {
            if (cuts[i] <= cuts[i - 1])
            {
                throw new InvalidOperationException($"Arc #{arc.Id} 的持续时间不足以形成 {parts} 个非空段。");
            }
        }

        return BuildSegments(arc, cuts);
    }

    /// <summary>
    /// 按给定的切分时间点拆分 Arc。切点可以是无序、重复或位于端点上的；
    /// 位于端点上的切点会被忽略，只会保留严格位于 Arc 内部的位置。
    /// </summary>
    /// <param name="arc">原 Arc。</param>
    /// <param name="cutTimings">切分时间点。</param>
    /// <returns>依次排列的分段；没有内部切点时返回原 Arc 对应的单段。</returns>
    public static IReadOnlyList<ArcSplitSegment> SplitAt(
        ArcObjectData arc,
        IEnumerable<int> cutTimings)
    {
        if (arc.EndTiming <= arc.Timing) throw new InvalidOperationException("Arc 的持续时间必须大于 0。");
        ArgumentNullException.ThrowIfNull(cutTimings);

        List<int> interior = cutTimings
            .Where(timing => timing > arc.Timing && timing < arc.EndTiming)
            .Distinct()
            .OrderBy(timing => timing)
            .ToList();

        int[] cuts = new int[interior.Count + 2];
        cuts[0] = arc.Timing;
        for (int i = 0; i < interior.Count; i++) cuts[i + 1] = interior[i];
        cuts[cuts.Length - 1] = arc.EndTiming;
        return BuildSegments(arc, cuts);
    }

    private static IReadOnlyList<ArcSplitSegment> BuildSegments(ArcObjectData arc, int[] cuts)
    {
        int duration = arc.EndTiming - arc.Timing;
        for (int i = 1; i < cuts.Length; i++)
        {
            if (cuts[i] <= cuts[i - 1])
            {
                throw new InvalidOperationException($"Arc #{arc.Id} 的持续时间不足以形成非空段。");
            }
        }

        var result = new List<ArcSplitSegment>(cuts.Length - 1);
        for (int i = 0; i < cuts.Length - 1; i++)
        {
            double t0 = (double)(cuts[i] - arc.Timing) / duration;
            double t1 = (double)(cuts[i + 1] - arc.Timing) / duration;
            result.Add(new ArcSplitSegment(
                cuts[i],
                cuts[i + 1],
                X(arc.XStart, arc.XEnd, t0, arc.CurveType),
                Y(arc.YStart, arc.YEnd, t0, arc.CurveType),
                X(arc.XStart, arc.XEnd, t1, arc.CurveType),
                Y(arc.YStart, arc.YEnd, t1, arc.CurveType)));
        }

        return result;
    }

    /// <summary>按 A+ 的曲线算法计算 X。</summary>
    public static double X(double start, double end, double t, string curveType)
    {
        return curveType.ToLowerInvariant() switch
        {
            "b" => B(start, end, t),
            "si" or "sisi" or "siso" => I(start, end, t),
            "so" or "sosi" or "soso" => O(start, end, t),
            _ => S(start, end, t)
        };
    }

    /// <summary>按 A+ 的曲线算法计算 Y。</summary>
    public static double Y(double start, double end, double t, string curveType)
    {
        return curveType.ToLowerInvariant() switch
        {
            "b" => B(start, end, t),
            "sisi" or "sosi" => I(start, end, t),
            "siso" or "soso" => O(start, end, t),
            _ => S(start, end, t)
        };
    }

    private static double S(double start, double end, double t) => (1 - t) * start + end * t;

    private static double I(double start, double end, double t)
        => start + (end - start) * Math.Sin(Math.PI / 2 * t);

    private static double O(double start, double end, double t)
        => start + (end - start) * (1 - Math.Cos(Math.PI / 2 * t));

    private static double B(double start, double end, double t)
    {
        double o = 1 - t;
        return Math.Pow(o, 3) * start
            + 3 * Math.Pow(o, 2) * t * start
            + 3 * o * Math.Pow(t, 2) * end
            + Math.Pow(t, 3) * end;
    }
}
