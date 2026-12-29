namespace Ao.Core.Analysis;

/// <summary>
/// 把 A+ 的原始统计快照汇总成可直接展示的报告。
/// </summary>
/// <remarks>
/// <para>
/// 这里不依赖 Avalonia、会话或任何界面类型，可以单独在测试、命令行或其他前端中调用。
/// </para>
/// <para>
/// 物量口径与 A+ 的 <c>ArcScoreManager</c> 一致：
/// 单键计 1；音轨和音弧使用 A+ 已经计算好的判定点；音弧点逐点计数；
/// 无输入时间组与装饰音弧不计入物量。
/// </para>
/// </remarks>
public static class ChartStatisticsCalculator
{
    private const int PeakWindowMs = 1000;

    private static readonly IReadOnlyList<StatisticsTreeNode> EmptyNodes = Array.Empty<StatisticsTreeNode>();

    /// <summary>计算谱面统计报告。</summary>
    /// <param name="snapshot">A+ 提供的原始快照。</param>
    /// <returns>不可变的统计报告。</returns>
    public static ChartStatisticsReport Compute(ChartStatisticsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        IReadOnlyList<ChartObjectSnapshot> objects = snapshot.Objects ?? Array.Empty<ChartObjectSnapshot>();
        IReadOnlyList<ChartTimingSnapshot> timings = snapshot.Timings ?? Array.Empty<ChartTimingSnapshot>();

        List<ChartObjectSnapshot> taps = objects.Where(o => o.Kind == ChartObjectKind.Tap).ToList();
        List<ChartObjectSnapshot> holds = objects.Where(o => o.Kind == ChartObjectKind.Hold).ToList();
        List<ChartObjectSnapshot> arcs = objects.Where(o => o.Kind == ChartObjectKind.Arc).ToList();

        int timingCount = objects.Count(o => o.Kind == ChartObjectKind.Timing);
        int cameraCount = objects.Count(o => o.Kind == ChartObjectKind.Camera);
        int sceneControlCount = objects.Count(o => o.Kind == ChartObjectKind.SceneControl);
        int timingGroupCount = objects.Count(o => o.Kind == ChartObjectKind.TimingGroup);

        int visibleArcCount = arcs.Count(a => !a.Designant && !a.IsVoid);
        int voidArcCount = arcs.Count(a => !a.Designant && a.IsVoid);
        int designantArcCount = arcs.Count(a => a.Designant);
        int arcTapCount = arcs.Sum(a => a.ArcTapTimings.Count);

        long tapNotes = taps.Count(t => !t.NoInput);
        long holdNotes = holds.Where(h => !h.NoInput).Sum(h => (long)h.JudgeTimings.Count);

        long visibleArcBodyNotes = arcs
            .Where(a => !a.Designant && !a.IsVoid && !a.NoInput)
            .Sum(a => (long)a.JudgeTimings.Count);
        long voidArcBodyNotes = arcs
            .Where(a => !a.Designant && a.IsVoid && !a.NoInput)
            .Sum(a => (long)a.JudgeTimings.Count);
        long judgedArcTapNotes = arcs
            .Where(a => a.IsJudgedArc)
            .Sum(a => (long)a.ArcTapTimings.Count);
        long variousArcTapNotes = arcs.Count(a => a.IsJudgedArc && a.IsVariousSizedArctap);

        long arcNotes = visibleArcBodyNotes + voidArcBodyNotes + judgedArcTapNotes + variousArcTapNotes;
        long totalNotes = tapNotes + holdNotes + arcNotes;
        long totalNoteObjects = taps.Count + holds.Count + arcs.Count + arcTapCount;
        long otherObjectCount = timingCount + cameraCount + sceneControlCount + timingGroupCount;
        long totalObjects = totalNoteObjects + otherObjectCount;

        (long noInputObjectCount, long noInputExcludedNotes) = ComputeNoInputExclusion(taps, holds, arcs);
        long designantArcTapCount = arcs.Where(a => a.Designant).Sum(a => (long)a.ArcTapTimings.Count);
        long designantExcludedNotes = arcs
            .Where(a => a.Designant && !a.NoInput)
            .Sum(a => (long)a.ArcTapTimings.Count + (a.IsVariousSizedArctap ? 1L : 0L));

        List<int> noteTimes = CollectNoteTimes(taps, holds, arcs);
        (double peakNotesPerSecond, int peakWindowStart) = ComputePeak(noteTimes);

        double averageNotesPerSecond = snapshot.ChartLength > 0
            ? totalNotes / (snapshot.ChartLength / 1000.0)
            : 0;

        int? firstObjectTiming = null;
        int? lastObjectEndTiming = null;
        foreach (ChartObjectSnapshot note in taps.Concat(holds).Concat(arcs))
        {
            if (note.Timing is int timing)
            {
                firstObjectTiming = firstObjectTiming is int first ? Math.Min(first, timing) : timing;
            }

            int? end = note.EndTiming ?? note.Timing;
            if (end is int endTiming)
            {
                lastObjectEndTiming = lastObjectEndTiming is int last ? Math.Max(last, endTiming) : endTiming;
            }
        }

        double? bpmMin = null;
        double? bpmMax = null;
        foreach (ChartTimingSnapshot timing in timings)
        {
            if (timing.Bpm == 0) continue;
            bpmMin = bpmMin is double min ? Math.Min(min, timing.Bpm) : timing.Bpm;
            bpmMax = bpmMax is double max ? Math.Max(max, timing.Bpm) : timing.Bpm;
        }

        List<StatisticsTreeNode> statementChildren = BuildStatementChildren(
            taps, holds,
            visibleArcCount, voidArcCount, designantArcCount, arcTapCount,
            tapNotes, holdNotes, visibleArcBodyNotes, voidArcBodyNotes,
            judgedArcTapNotes, variousArcTapNotes,
            timingCount, cameraCount, sceneControlCount, timingGroupCount);

        List<StatisticsTreeNode> featureChildren = BuildFeatureChildren(
            visibleArcCount, designantArcCount, voidArcCount,
            taps.Count, holds.Count, arcTapCount,
            tapNotes, holdNotes, visibleArcBodyNotes, variousArcTapNotes, judgedArcTapNotes,
            timingCount, cameraCount, sceneControlCount, timingGroupCount);

        IReadOnlyList<StatisticsDistribution> distributions = BuildDistributions(
            taps, holds, arcs,
            visibleArcCount, voidArcCount, designantArcCount,
            holdNotes, visibleArcBodyNotes, variousArcTapNotes, voidArcBodyNotes,
            noInputObjectCount, noInputExcludedNotes,
            designantArcTapCount, designantExcludedNotes);

        return new ChartStatisticsReport(
            MetadataValue(snapshot.Metadata, "title"),
            MetadataValue(snapshot.Metadata, "artist"),
            MetadataValue(snapshot.Metadata, "chartDesigner", "chart_designer", "designer"),
            snapshot.AffPath,
            snapshot.Difficulty,
            snapshot.ChartLength,
            snapshot.AudioOffset,
            snapshot.TimingPointDensityFactor,
            timings.Count,
            timingGroupCount,
            bpmMin,
            bpmMax,
            totalObjects,
            totalNoteObjects,
            totalNotes,
            averageNotesPerSecond,
            peakNotesPerSecond,
            peakWindowStart,
            firstObjectTiming,
            lastObjectEndTiming,
            noInputObjectCount,
            noInputExcludedNotes,
            designantArcCount,
            designantArcTapCount,
            designantExcludedNotes,
            new[] { new StatisticsTreeNode("Statistics.Total", totalObjects, totalNotes, statementChildren) },
            new[] { new StatisticsTreeNode("Statistics.Total", totalObjects, totalNotes, featureChildren) },
            distributions);
    }

    private static List<StatisticsTreeNode> BuildStatementChildren(
        List<ChartObjectSnapshot> taps,
        List<ChartObjectSnapshot> holds,
        int visibleArcCount,
        int voidArcCount,
        int designantArcCount,
        int arcTapCount,
        long tapNotes,
        long holdNotes,
        long visibleArcBodyNotes,
        long voidArcBodyNotes,
        long judgedArcTapNotes,
        long variousArcTapNotes,
        int timingCount,
        int cameraCount,
        int sceneControlCount,
        int timingGroupCount)
    {
        var arcChildren = new List<StatisticsTreeNode>
        {
            new("Statistics.SolidArcsFalse", visibleArcCount, visibleArcBodyNotes, EmptyNodes),
            new("Statistics.TracesTrue", voidArcCount, voidArcBodyNotes, EmptyNodes),
            new("Statistics.DecorativeArcsDesignant", designantArcCount, 0, EmptyNodes),
            new("Statistics.ArcTaps", arcTapCount, judgedArcTapNotes, EmptyNodes)
        };

        if (variousArcTapNotes > 0)
        {
            arcChildren.Add(new StatisticsTreeNode("Statistics.SpecialArcTaps", 0, variousArcTapNotes, EmptyNodes));
        }

        long arcNoteTotal = visibleArcBodyNotes + voidArcBodyNotes + judgedArcTapNotes + variousArcTapNotes;
        long arcObjectTotal = (long)visibleArcCount + voidArcCount + designantArcCount + arcTapCount;

        return new List<StatisticsTreeNode>
        {
            new("Statistics.Taps", taps.Count, tapNotes, EmptyNodes),
            new("Statistics.Holds", holds.Count, holdNotes, EmptyNodes),
            new("Statistics.Arcs", arcObjectTotal, arcNoteTotal, arcChildren),
            new("Statistics.Other", (long)timingCount + cameraCount + sceneControlCount + timingGroupCount, 0,
                BuildOtherChildren(timingCount, cameraCount, sceneControlCount, timingGroupCount))
        };
    }

    private static List<StatisticsTreeNode> BuildFeatureChildren(
        int visibleArcCount,
        int designantArcCount,
        int voidArcCount,
        int tapCount,
        int holdCount,
        int arcTapCount,
        long tapNotes,
        long holdNotes,
        long visibleArcBodyNotes,
        long variousArcTapNotes,
        long judgedArcTapNotes,
        int timingCount,
        int cameraCount,
        int sceneControlCount,
        int timingGroupCount)
    {
        long longPressNotes = visibleArcBodyNotes + variousArcTapNotes + holdNotes;
        long clickNotes = tapNotes + judgedArcTapNotes;

        return new List<StatisticsTreeNode>
        {
            new("Statistics.TapsAndArcTaps", (long)tapCount + arcTapCount, clickNotes, new List<StatisticsTreeNode>
            {
                new("Statistics.Taps", tapCount, tapNotes, EmptyNodes),
                new("Statistics.ArcTaps", arcTapCount, judgedArcTapNotes, EmptyNodes)
            }),
            new("Statistics.SustainedNotes", (long)visibleArcCount + holdCount, longPressNotes, new List<StatisticsTreeNode>
            {
                new("Statistics.SolidArcsFalse", visibleArcCount, visibleArcBodyNotes + variousArcTapNotes, EmptyNodes),
                new("Statistics.Holds", holdCount, holdNotes, EmptyNodes)
            }),
            new("Statistics.Decorations", (long)voidArcCount + designantArcCount, 0, new List<StatisticsTreeNode>
            {
                new("Statistics.TracesTrue", voidArcCount, 0, EmptyNodes),
                new("Statistics.DecorativeArcsDesignant", designantArcCount, 0, EmptyNodes)
            }),
            new("Statistics.Other", (long)timingCount + cameraCount + sceneControlCount + timingGroupCount, 0,
                BuildOtherChildren(timingCount, cameraCount, sceneControlCount, timingGroupCount))
        };
    }

    private static IReadOnlyList<StatisticsTreeNode> BuildOtherChildren(
        int timingCount,
        int cameraCount,
        int sceneControlCount,
        int timingGroupCount) => new List<StatisticsTreeNode>
    {
        new("Statistics.TimingPoints", timingCount, 0, EmptyNodes),
        new("Statistics.Camera", cameraCount, 0, EmptyNodes),
        new("Statistics.SceneControl", sceneControlCount, 0, EmptyNodes),
        new("Statistics.TimingGroups", timingGroupCount, 0, EmptyNodes)
    };

    private static IReadOnlyList<StatisticsDistribution> BuildDistributions(
        List<ChartObjectSnapshot> taps,
        List<ChartObjectSnapshot> holds,
        List<ChartObjectSnapshot> arcs,
        int visibleArcCount,
        int voidArcCount,
        int designantArcCount,
        long holdNotes,
        long visibleArcBodyNotes,
        long variousArcTapNotes,
        long voidArcBodyNotes,
        long noInputObjectCount,
        long noInputExcludedNotes,
        long designantArcTapCount,
        long designantExcludedNotes)
    {
        var distributions = new List<StatisticsDistribution>();

        var trackItems = new List<StatisticsDistributionItem>();
        for (int track = 0; track < 6; track++)
        {
            trackItems.Add(new StatisticsDistributionItem(
                "Statistics.Lane",
                taps.Count(t => t.Track == track),
                holds.Count(h => h.Track == track), track));
        }

        distributions.Add(new StatisticsDistribution("Statistics.LaneDistribution", "Statistics.TapCount", "Statistics.HoldCount", trackItems));

        distributions.Add(new StatisticsDistribution("Statistics.ArcTypes", "Statistics.ArcCount", null, new List<StatisticsDistributionItem>
        {
            new("Statistics.SolidArcsFalse", visibleArcCount, null),
            new("Statistics.TracesTrue", voidArcCount, null),
            new("Statistics.DecorativeArcsDesignant", designantArcCount, null)
        }));

        var colorItems = arcs
            .GroupBy(a => a.ArcColor ?? -1)
            .OrderBy(group => group.Key)
            .Select(group => new StatisticsDistributionItem(
                ArcColorKey(group.Key),
                group.Count(),
                null, group.Key))
            .ToList();
        distributions.Add(new StatisticsDistribution("Statistics.ArcColors", "Statistics.ArcCount", null, colorItems));

        var curveOrder = new[] { "b", "s", "si", "so", "sisi", "siso", "sosi", "soso" };
        var curveItems = arcs
            .GroupBy(a => string.IsNullOrWhiteSpace(a.CurveType) ? "s" : a.CurveType!.ToLowerInvariant())
            .OrderBy(group =>
            {
                int index = Array.IndexOf(curveOrder, group.Key);
                return index >= 0 ? index : curveOrder.Length;
            })
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new StatisticsDistributionItem(group.Key, group.Count(), null, IsLiteral: true))
            .ToList();
        distributions.Add(new StatisticsDistribution("Statistics.ArcCurves", "Statistics.ArcCount", null, curveItems));

        int nonNoneEffects = arcs.Count(a =>
            !string.IsNullOrWhiteSpace(a.Effect) &&
            !string.Equals(a.Effect, "none", StringComparison.OrdinalIgnoreCase));
        distributions.Add(new StatisticsDistribution("Statistics.ArcEffects", "Statistics.ArcCount", null, new List<StatisticsDistributionItem>
        {
            new("Statistics.HasEffect", nonNoneEffects, null),
            new("Statistics.NoneOrUnset", arcs.Count - nonNoneEffects, null)
        }));

        distributions.Add(new StatisticsDistribution("Statistics.SustainedNoteCounts", "Statistics.Objects", "Statistics.Notes", new List<StatisticsDistributionItem>
        {
            new("Statistics.Holds", holds.Count, holdNotes),
            new("Statistics.SolidArcsFalse", visibleArcCount, visibleArcBodyNotes + variousArcTapNotes),
            new("Statistics.TracesTrue", voidArcCount, voidArcBodyNotes),
            new("Statistics.DecorativeArcsDesignant", designantArcCount, 0)
        }));

        distributions.Add(new StatisticsDistribution("Statistics.SustainedNoteDuration", "Statistics.MeanMs", "Statistics.MaxMs", new List<StatisticsDistributionItem>
        {
            DurationItem("Statistics.Holds", holds),
            DurationItem("Statistics.SolidArcsFalse", arcs.Where(a => !a.Designant && !a.IsVoid)),
            DurationItem("Statistics.TracesTrue", arcs.Where(a => !a.Designant && a.IsVoid)),
            DurationItem("Statistics.DecorativeArcsDesignant", arcs.Where(a => a.Designant))
        }));

        distributions.Add(new StatisticsDistribution("Statistics.NotCounted", "Statistics.Objects", "Statistics.Excluded", new List<StatisticsDistributionItem>
        {
            new("Statistics.NoInputObjects", noInputObjectCount, noInputExcludedNotes),
            new("Statistics.DecorativeArcs", designantArcCount, designantExcludedNotes),
            new("Statistics.DecorativeArcTaps", designantArcTapCount, null)
        }));

        return distributions;
    }

    private static StatisticsDistributionItem DurationItem(
        string label,
        IEnumerable<ChartObjectSnapshot> objects)
    {
        List<long> durations = objects
            .Where(o => o.Timing is int timing && o.EndTiming is int endTiming && endTiming >= timing)
            .Select(o => (long)(o.EndTiming!.Value - o.Timing!.Value))
            .ToList();

        if (durations.Count == 0) return new StatisticsDistributionItem(label, 0, 0);

        return new StatisticsDistributionItem(
            label,
            (long)Math.Round(durations.Average()),
            durations.Max());
    }

    private static (long ObjectCount, long ExcludedNotes) ComputeNoInputExclusion(
        List<ChartObjectSnapshot> taps,
        List<ChartObjectSnapshot> holds,
        List<ChartObjectSnapshot> arcs)
    {
        long objectCount = 0;
        long excludedNotes = 0;

        foreach (ChartObjectSnapshot tap in taps)
        {
            if (!tap.NoInput) continue;
            objectCount++;
            excludedNotes++;
        }

        foreach (ChartObjectSnapshot hold in holds)
        {
            if (!hold.NoInput) continue;
            objectCount++;
            excludedNotes += hold.JudgeTimings.Count;
        }

        foreach (ChartObjectSnapshot arc in arcs)
        {
            if (!arc.NoInput) continue;
            objectCount += 1 + arc.ArcTapTimings.Count;
            excludedNotes += arc.JudgeTimings.Count
                             + arc.ArcTapTimings.Count
                             + (arc.IsVariousSizedArctap ? 1 : 0);
        }

        return (objectCount, excludedNotes);
    }

    private static List<int> CollectNoteTimes(
        List<ChartObjectSnapshot> taps,
        List<ChartObjectSnapshot> holds,
        List<ChartObjectSnapshot> arcs)
    {
        var times = new List<int>();

        foreach (ChartObjectSnapshot tap in taps)
        {
            if (tap.NoInput || tap.Timing is not int timing) continue;
            times.Add(timing);
        }

        foreach (ChartObjectSnapshot hold in holds)
        {
            if (hold.NoInput) continue;
            times.AddRange(hold.JudgeTimings);
        }

        foreach (ChartObjectSnapshot arc in arcs)
        {
            if (!arc.IsJudgedArc) continue;
            times.AddRange(arc.JudgeTimings);
            times.AddRange(arc.ArcTapTimings);
            if (arc.IsVariousSizedArctap && arc.Timing is int timing) times.Add(timing);
        }

        return times;
    }

    private static (double Peak, int WindowStart) ComputePeak(List<int> times)
    {
        if (times.Count == 0) return (0, 0);

        times.Sort();
        int left = 0;
        int peak = 0;
        int peakStart = times[0];

        for (int right = 0; right < times.Count; right++)
        {
            while (times[right] - times[left] >= PeakWindowMs) left++;

            int count = right - left + 1;
            if (count <= peak) continue;

            peak = count;
            peakStart = times[left];
        }

        return (peak, peakStart);
    }

    private static string ArcColorKey(int color) => color switch
    {
        0 => "Statistics.Blue0",
        1 => "Statistics.Red1",
        2 => "Statistics.Green2",
        3 => "Statistics.Special3",
        -1 => "Common.Unassigned",
        _ => "Statistics.Color"
    };

    private static string? MetadataValue(IReadOnlyDictionary<string, string> metadata, params string[] keys)
    {
        if (metadata == null) return null;

        foreach (string key in keys)
        {
            foreach (KeyValuePair<string, string> pair in metadata)
            {
                if (!string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(pair.Value)) return pair.Value.Trim();
            }
        }

        return null;
    }
}
