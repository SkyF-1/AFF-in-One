using Ao.Bridge.V6;
using Ao.Core.Analysis.Fingering;

internal static class FingeringOracleChecks
{
    public static void Run(Action<string, bool> check)
    {
        int count = 0;
        bool futureChangedChoice = false;
        foreach (var notes in Samples())
        {
            var snapshot = new NavigationSnapshot { ChartId = "oracle", Revision = 1, Length = 10000, Notes = notes };
            for (int i = 0; i < notes.Count; i++) notes[i].Id = i + 1;
            count++;
            string? failure = Compare(snapshot, ref futureChangedChoice);
            if (failure != null)
            {
                check($"手序穷举对照第 {count} 谱，{failure}", false);
                return;
            }
        }
        check($"手序全谱最优值、推荐路径、逐键左右成本和单颗天键换手判断与穷举一致（{count} 谱）", true);
        check("穷举样本包含为降低后续成本而放弃局部最优的手序", futureChangedChoice);
    }

    private static string? Compare(NavigationSnapshot snapshot, ref bool futureChangedChoice)
    {
        var options = new FingeringOptions();
        var report = FingeringAnalyzer.Analyze(snapshot, options);
        var decisions = report.Decisions.OrderBy(d => d.Contact.Start).ToArray();
        int n = decisions.Length;
        if (n != snapshot.Notes.Count || decisions.Any(d => d.Hand == Hand.Unassigned))
            return "可行谱面有遗漏或未分配动作";

        var contacts = decisions.Select(d => d.Contact).ToArray();
        int chosen = 0;
        for (int i = 0; i < n; i++)
            if (decisions[i].Hand == Hand.Right) chosen |= 1 << i;

        var bestPrefix = Enumerable.Repeat(double.PositiveInfinity, n).ToArray();
        var bestByHand = Enumerable.Repeat(double.PositiveInfinity, 2 * n).ToArray();
        var costByMask = Enumerable.Repeat(double.PositiveInfinity, 1 << n).ToArray();
        double best = double.PositiveInfinity;
        bool chosenValid = false;
        // 一个位掩码代表一条完整手序。直接扫描此前和同刻的动作，不合并状态、不剪枝。
        for (int mask = 0; mask < (1 << n); mask++)
        {
            double sum = 0;
            bool feasible = true;
            for (int i = 0; i < n; i++)
            {
                int bit = (mask >> i) & 1;
                Contact current = contacts[i];
                Contact? previous = null, other = null;
                for (int j = 0; j < n && contacts[j].Start <= current.Start; j++)
                {
                    if (i == j) continue;
                    Contact candidate = contacts[j];
                    if (((mask >> j) & 1) != bit) other = candidate;
                    else if (candidate.Start == current.Start || candidate.End > current.Start)
                    {
                        feasible = false;
                        break;
                    }
                    else previous = candidate;
                }
                if (!feasible) break;
                var hand = bit == 0 ? Hand.Left : Hand.Right;
                double cost = FingeringScoring.Evaluate(options, current, hand, previous, other).Total;
                if (mask == chosen && !Close(cost, decisions[i].Cost.Total))
                    return $"{current.Start}ms 推荐动作成本不符";
                sum += cost;
                bestPrefix[i] = Math.Min(bestPrefix[i], sum);
            }
            if (!feasible) continue;
            costByMask[mask] = sum;
            if (mask == chosen) chosenValid = true;
            best = Math.Min(best, sum);
            for (int i = 0; i < n; i++)
            {
                int index = 2 * i + ((mask >> i) & 1);
                bestByHand[index] = Math.Min(bestByHand[index], sum);
            }
        }

        if (!chosenValid) return "推荐路径有同手重叠";
        if (!Close(report.TotalCost, best)) return $"全谱成本 {report.TotalCost}，穷举最优 {best}";
        double prefix = 0;
        for (int i = 0; i < n; i++)
        {
            var d = decisions[i];
            prefix += d.Cost.Total;
            if (i + 1 < n && contacts[i + 1].Start > d.Contact.Start && prefix > bestPrefix[i] + 1e-8)
                futureChangedChoice = true;
            int bit = (chosen >> i) & 1;
            double alternative = bestByHand[2 * i + 1 - bit];
            bool alternativeMatches = d.AlternativeCostDelta is double delta
                ? Close(best + delta, alternative)
                : double.IsPositiveInfinity(alternative);
            if (!Close(bestByHand[2 * i + bit], best) || !alternativeMatches)
                return $"{d.Contact.Start}ms 条件最优成本不符，另一手增量 {d.AlternativeCostDelta}，穷举 {alternative - best}";
            // 仅改变推荐手序的一位。无效路径的成本保持正无穷，包含同押或被持续动作占用。
            double flipDelta = costByMask[chosen ^ (1 << i)] - costByMask[chosen];
            bool either = d.Contact.Kind is (ContactKind.ArcTap or ContactKind.WideArcTap)
                && flipDelta <= options.AmbiguityMargin;
            if (d.CanUseEitherHand != either)
                return $"{d.Contact.Start}ms 单颗换手判断不符，穷举增量 {flipDelta}";
        }
        return Close(prefix, best) ? null : "推荐路径成本之和与全谱最优值不符";
    }

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-8;

    private static IEnumerable<List<NavigationNote>> Samples()
    {
        static NavigationNote Ground(int start, int track, int duration = 0) => new()
        {
            Timing = start, EndTiming = start + duration, Track = track, Kind = duration == 0 ? "tap" : "hold"
        };
        static NavigationNote Arc(int start, int duration, int color) => new()
        {
            Timing = start, EndTiming = start + duration, Kind = "arc", Color = color, HasHead = true,
            XStart = color, XEnd = 1 - color, YStart = 0.2, YEnd = 0.8, CurveType = "siso"
        };

        // 2 轨单看倾向左手，但紧接 1 轨时右起更省力。
        yield return [Ground(0, 2), Ground(60, 1)];
        yield return [Ground(0, 2), Arc(80, 320, 0), Ground(160, 4), Ground(400, 1, 160),
            Ground(400, 4), Ground(480, 3), Ground(560, 2)];
        yield return [Ground(0, 1), Ground(499, 3), Ground(999, 2), Ground(1500, 4), Arc(1550, 700, 1),
            Ground(1550, 1, 600), Ground(2150, 2), Ground(2250, 3)];

        var random = new Random(62317);
        int[] gaps = [50, 80, 120, 160, 250, 499, 500, 501];
        for (int sample = 0; sample < 64; sample++)
        {
            var notes = new List<NavigationNote>();
            int time = 0;
            while (notes.Count < 9)
            {
                int available = 2 - notes.Count(n => n.EndTiming > time);
                int count = Math.Min(9 - notes.Count, available == 2 && random.Next(4) != 0 ? 1 : available);
                int track = random.Next(1, 5);
                for (int i = 0; i < count; i++)
                {
                    int lane = i == 0 ? track : 5 - track;
                    int duration = random.Next(1, 6) * 80;
                    notes.Add(random.Next(5) switch
                    {
                        0 => Arc(time, duration, lane < 3 ? 0 : 1),
                        1 => Ground(time, lane, duration),
                        _ => Ground(time, lane)
                    });
                }
                time += gaps[random.Next(gaps.Length)];
            }
            yield return notes;
            // 保留同一组时序和占用，把地面点击改为普通、变宽天键，验证逐颗翻手。
            var skyNotes = new List<NavigationNote>();
            foreach (var note in notes)
            {
                if (note.Kind != "tap")
                {
                    skyNotes.Add(note);
                    continue;
                }
                bool wide = skyNotes.Count % 2 == 0;
                double x = (note.Track * 2 - 1) / 8d;
                skyNotes.Add(new NavigationNote
                {
                    Kind = "arc", Timing = note.Timing, EndTiming = note.Timing,
                    LineType = wide ? "false" : "true", Color = wide ? 3 : 0,
                    XStart = wide ? x - 0.125 : x, XEnd = wide ? x + 0.125 : x,
                    ArcTaps = wide ? [] : [note.Timing]
                });
            }
            yield return skyNotes;
        }
    }
}
