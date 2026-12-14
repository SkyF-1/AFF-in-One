using Ao.Bridge.V5;

namespace Ao.Core.Navigation;

/// <summary>BPM 积分形成的可逆卷轴坐标。流速独立控制像素密度，不改变横向几何。</summary>
public sealed class OverviewScrollAxis
{
    private readonly double[] _times, _positions, _rates;
    /// <summary>建立分段线性积分索引；负 BPM 保持时间顺序，停速段使用基准 BPM 以便导航。</summary>
    public OverviewScrollAxis(IEnumerable<NavigationTiming> timings)
    {
        var sorted = timings.Where(t => double.IsFinite(t.Bpm)).GroupBy(t => t.Timing)
            .Select(g => g.Last()).OrderBy(t => t.Timing).ToArray();
        if (sorted.Length == 0) sorted = new[] { new NavigationTiming { Timing = 0, Bpm = 100 } };
        _times = sorted.Select(t => (double)t.Timing).ToArray();
        _rates = sorted.Select(t => Math.Abs(t.Bpm) > 1e-6 ? Math.Abs(t.Bpm) : 100).ToArray();
        _positions = new double[sorted.Length];
        for (int i = 1; i < sorted.Length; i++) _positions[i] = _positions[i - 1] + (_times[i] - _times[i - 1]) * _rates[i - 1];
    }
    private static int Segment(double[] values, double value)
    {
        int lo = 0, hi = values.Length;
        while (lo < hi) { int mid = (lo + hi) / 2; if (values[mid] <= value) lo = mid + 1; else hi = mid; }
        return Math.Max(0, lo - 1);
    }
    /// <summary>将毫秒时间映射到连续卷轴距离。</summary>
    public double Position(double timing) { int i = Segment(_times, timing); return _positions[i] + (timing - _times[i]) * _rates[i]; }
    /// <summary>将卷轴距离还原为毫秒时间，用于鼠标定位。</summary>
    public double Timing(double position) { int i = Segment(_positions, position); return _times[i] + (position - _positions[i]) / _rates[i]; }
    /// <summary>当前时间附近每毫秒的卷轴距离。</summary>
    public double Rate(double timing) => _rates[Segment(_times, timing)];
    /// <summary>指定区间内的 timing 边界，供长条与曲线在变速处细分。</summary>
    public IEnumerable<double> Boundaries(double start, double end) => _times.Where(t => t > start && t < end);
}
