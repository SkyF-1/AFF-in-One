namespace Ao.Core.Analysis.Fingering;

/// <summary>双指模型的启发式参数，均为非负数。默认值用于比较候选手序，尚未按实打数据校准。</summary>
public sealed record FingeringOptions(
    double TravelWeight = 1,
    double RepeatWeight = 4,
    double SideWeight = 0.5,
    double ColorWeight = 1.25,
    double CrossingWeight = 0.8,
    double AmbiguityMargin = 0.15)
{
    internal void Validate()
    {
        foreach (double value in new[] { TravelWeight, RepeatWeight, SideWeight, ColorWeight, CrossingWeight, AmbiguityMargin })
            if (!double.IsFinite(value) || value < 0)
                throw new ArgumentOutOfRangeException(nameof(FingeringOptions), Loc.Get("Fingering.HandAssignmentParametersMustBeFinite"));
    }
}

/// <summary>对已满足占用约束的一次分手评分，供求解与独立复核共用。</summary>
public static class FingeringScoring
{
    // 手空闲足够久后可重新摆位，此后保留更早的物件对结果没有影响。
    internal const int RestMs = 500;
    private const double RepeatMs = 210;
    private const double TransitionMs = 35;

    /// <summary>
    /// previous 为同手上一次动作。other 为另一手同时开始的动作，若无则传其最近动作。
    /// 两手同时按下时，各分担一半交叉成本。时间均为谱面毫秒。
    /// </summary>
    public static FingeringCost Evaluate(FingeringOptions options, Contact current, Hand hand,
        Contact? previous, Contact? other)
    {
        if (hand is not (Hand.Left or Hand.Right)) throw new ArgumentOutOfRangeException(nameof(hand));
        bool left = hand == Hand.Left;
        double direction = left ? 1 : -1;
        double side = Math.Max(0, direction * (current.From.X - 0.5));
        double color = left ? current.RedShare : current.BlueShare;
        double travel = 0, repeat = 0, crossing = 0;
        if (previous != null)
        {
            double gap = (double)current.Start - previous.End;
            if (gap < 0 || previous.Start == current.Start)
                throw new ArgumentException(Loc.Get("Fingering.OneHandCannotStartTwoActions"), nameof(previous));
            if (gap < RestMs)
            {
                double distance = current.From.DistanceTo(previous.To);
                // 位移只能从松手开始。35 ms 的平滑项避免在同毫秒交接处除以零。
                double speed = distance * 100 / (gap + TransitionMs);
                travel = (1 - gap / RestMs) * (0.6 * distance + speed * speed);
                // 连打负担取决于两次发力的间隔。长条末端本身没有再次按下。
                double onsetGap = (double)current.Start - previous.Start;
                double pressure = Math.Max(0, 1 - onsetGap / RepeatMs);
                repeat = pressure * pressure;
            }
        }

        if (other != null)
        {
            double idle = Math.Max(0, (double)current.Start - other.End);
            if (idle < RestMs)
            {
                double otherX = other.At(current.Start).X;
                crossing = Math.Max(0, direction * (current.From.X - otherX)) * (1 - idle / RestMs);
                if (other.Start == current.Start) crossing *= 0.5;
            }
        }
        return new FingeringCost(options.TravelWeight * travel, options.RepeatWeight * repeat,
            options.SideWeight * side, options.ColorWeight * color, options.CrossingWeight * crossing);
    }
}
