using System.Globalization;
using Ao.Bridge.V6;

namespace Ao.Core.Navigation;

/// <summary>一个音符时点的节奏间隔标注。</summary>
public sealed record OverviewRhythm(int Timing, string Text);

/// <summary>小节、累计 Combo 和节奏时值。参考 Yurisaki 的数学规则独立实现。</summary>
public sealed class OverviewAnnotations
{
    private readonly NavigationTiming[] _timings;
    private readonly double[] _comboTimes, _comboValues, _comboSlopes;
    /// <summary>不同有效发声时点到下一时点的音符时值。</summary>
    public IReadOnlyList<OverviewRhythm> Rhythm { get; }
    /// <summary>实际 BPM 变化，重复 BPM 不产生标注。</summary>
    public IReadOnlyList<NavigationTiming> BpmChanges { get; }

    /// <summary>按谱面快照建立只读标注索引。</summary>
    public OverviewAnnotations(NavigationSnapshot snapshot)
    {
        _timings = snapshot.Timings.OrderBy(t => t.Timing).ToArray();
        BpmChanges = _timings.Where((t, i) => i == 0 || t.Bpm != _timings[i - 1].Bpm).ToArray();
        var events = new SortedDictionary<double, (double Slope, double Jump)>();
        void Add(double time, double slope, double jump)
        {
            events.TryGetValue(time, out var current);
            events[time] = (current.Slope + slope, current.Jump + jump);
        }
        foreach (var span in snapshot.Combos)
        {
            if (span.Count <= 0) continue;
            if (span.End <= span.Start) Add(span.Start, 0, span.Count);
            else { double slope = (double)span.Count / (span.End - span.Start); Add(span.Start, slope, 0); Add(span.End, -slope, 0); }
        }
        _comboTimes = events.Keys.ToArray(); _comboValues = new double[events.Count]; _comboSlopes = new double[events.Count];
        double value = 0, rate = 0, previous = _comboTimes.FirstOrDefault();
        int index = 0;
        foreach (var entry in events)
        {
            value += (entry.Key - previous) * rate + entry.Value.Jump;
            rate += entry.Value.Slope;
            _comboValues[index] = value; _comboSlopes[index++] = rate; previous = entry.Key;
        }
        var points = new List<int>();
        foreach (var n in snapshot.Notes.Where(n => !n.NoInput))
        {
            if (n.Kind != "arc" || (n.HasHead && n.LineType == "false")) points.Add(n.Timing);
            if (n.Kind == "arc") points.AddRange(n.ArcTaps);
            if (n.Kind == "arc" && n.Color == 3 && n.Timing == n.EndTiming && n.YStart == n.YEnd && n.LineType == "false") points.Add(n.Timing);
        }
        points.Sort();
        double baseBpm = _timings.Where(t => t.Bpm > 0).GroupBy(t => t.Bpm)
            .OrderByDescending(g => g.Sum(t => Math.Max(0, NextTime(t, snapshot.Length) - t.Timing)))
            .Select(g => g.Key).FirstOrDefault(120);
        var rhythm = new List<OverviewRhythm>();
        for (int i = 0; i + 1 < points.Count; i++)
        {
            int length = points[i + 1] - points[i];
            if (length <= 3) continue;
            double bpm = _timings.LastOrDefault(t => t.Timing <= points[i])?.Bpm ?? _timings.FirstOrDefault()?.Bpm ?? baseBpm;
            string? text = NoteValue(length, bpm) ?? NoteValue(length, baseBpm);
            if (text != null) rhythm.Add(new OverviewRhythm(points[i], text));
        }
        Rhythm = rhythm;
    }

    private double NextTime(NavigationTiming timing, int length)
    {
        int i = Array.IndexOf(_timings, timing);
        return i + 1 < _timings.Length ? _timings[i + 1].Timing : length;
    }

    /// <summary>小节线只由 timing 起点、BPM 和每小节拍数决定，不使用整秒网格。</summary>
    public IEnumerable<double> Bars(double from, double to, double minimumSpacing = 0)
    {
        for (int i = 0; i < _timings.Length; i++)
        {
            var t = _timings[i];
            if (t.Bpm <= 0 || !double.IsFinite(t.Bpm) || t.BeatsPerLine <= 0 || !double.IsFinite(t.BeatsPerLine)) continue;
            double period = 60000 / t.Bpm * t.BeatsPerLine;
            double start = i == 0 ? from : Math.Max(from, t.Timing);
            double end = i + 1 < _timings.Length ? Math.Min(to, _timings[i + 1].Timing) : to;
            if (period <= 0 || !double.IsFinite(period) || start >= end) continue;
            double k = Math.Ceiling((start - t.Timing) / period - 1e-9);
            double stride = Math.Max(1, Math.Ceiling(minimumSpacing / period));
            k = Math.Ceiling(k / stride) * stride;
            for (int guard = 0; guard < 20000; guard++, k += stride)
            {
                double time = t.Timing + k * period;
                if (time >= end - 1e-6) break;
                yield return time;
            }
        }
    }

    /// <summary>小节线处累计 Combo；点击沿用 25ms 容差，长按按区间进度累积。</summary>
    public int ComboBefore(double time)
    {
        int lo = 0, hi = _comboTimes.Length;
        while (lo < hi) { int mid = (lo + hi) / 2; if (_comboTimes[mid] <= time) lo = mid + 1; else hi = mid; }
        if (lo == 0) return 0;
        int i = lo - 1;
        return (int)Math.Max(0, Math.Floor(_comboValues[i] + (time - _comboTimes[i]) * _comboSlopes[i] + 1e-7));
    }

    /// <summary>仅查询可见时段的节奏标注。</summary>
    public IEnumerable<OverviewRhythm> Rhythms(double from, double to)
    {
        int lo = 0, hi = Rhythm.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (Rhythm[mid].Timing < from) lo = mid + 1; else hi = mid; }
        for (int i = lo; i < Rhythm.Count && Rhythm[i].Timing <= to; i++) yield return Rhythm[i];
    }

    /// <summary>按全音符分数拟合节奏；3.5ms 误差、附点和分数表示与 Yurisaki 一致。</summary>
    public static string? NoteValue(double milliseconds, double bpm)
    {
        if (bpm <= 0 || !double.IsFinite(bpm) || milliseconds <= 0) return null;
        double whole = 240000 / bpm;
        if (milliseconds > whole + 3.5) return "-";
        int numerator = 0, denominator = 1;
        double error = double.PositiveInfinity;
        foreach (int divisions in new[] { 56, 64, 72, 80, 96 })
        {
            int count = (int)Math.Round(milliseconds / whole * divisions, MidpointRounding.ToEven);
            double candidate = Math.Abs(milliseconds - count * whole / divisions);
            if (count <= 0 || candidate >= error) continue;
            int divisor = Gcd(count, divisions);
            numerator = count / divisor; denominator = divisions / divisor; error = candidate;
        }
        if (error > 3.5 || numerator == 0 || numerator > 9) return null;
        if (numerator == 1) return denominator.ToString(CultureInfo.InvariantCulture);
        if (numerator == 3 && denominator > 2 && denominator % 2 == 0) return (denominator / 2) + ".";
        return denominator + "/" + numerator;
    }

    private static int Gcd(int a, int b) { while (b != 0) { int next = a % b; a = b; b = next; } return a; }

    /// <summary>以 0:00.0 格式显示谱面时间。</summary>
    public static string FormatTime(double time)
    {
        long tenth = (long)Math.Floor(Math.Abs(time) / 100 + 1e-8);
        return (time < 0 ? "−" : "") + $"{tenth / 600}:{tenth / 10 % 60:00}.{tenth % 10}";
    }
}
