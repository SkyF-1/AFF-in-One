using System.Diagnostics;
using Ao.Bridge.V5;
using Ao.Core.Analysis.Fingering;

internal static class FingeringChecks
{
    public static void Run(Action<string, bool> check)
    {
        static NavigationNote Ground(long id, int t, int lane, int duration = 0) => new()
        {
            Id = id, Kind = duration == 0 ? "tap" : "hold", Timing = t, EndTiming = t + duration, Track = lane
        };
        static NavigationNote Arc(long id, int t, int end, double x, double to, int color = 0, bool head = true) => new()
        {
            Id = id, Kind = "arc", Timing = t, EndTiming = end, Color = color, XStart = x, XEnd = to, HasHead = head
        };
        static NavigationNote Sky(long id, params int[] times) => new()
        {
            Id = id, Kind = "arc", LineType = "true", Timing = times[0], EndTiming = times[^1],
            XStart = 0.5, XEnd = 0.5, ArcTaps = [.. times]
        };
        static FingeringReport Analyze(params NavigationNote[] notes) =>
            FingeringAnalyzer.Analyze(new NavigationSnapshot { ChartId = "check", Revision = 7, Notes = [.. notes] });
        static bool Close(double x, double y) => Math.Abs(x - y) < 1e-8;

        var empty = Analyze();
        check("手序空谱保留身份，总代价为零", empty is { ChartId: "check", Revision: 7, TotalCost: 0, Decisions.Count: 0 });
        var before = Analyze(Ground(1, 0, 2));
        var after = Analyze(Ground(1, 0, 2), Ground(2, 60, 1));
        check("手序受后续影响，短间隔 21 使首键从左手改为右手", before.Decisions[0].Hand == Hand.Left &&
            after.Decisions[0].Hand == Hand.Right && after.Decisions[1].Hand == Hand.Left);
        var mirrored = Analyze(Ground(1, -250, 3), Ground(2, -190, 4));
        check("手序镜像换手、整体平移至负时间不改变成本", Close(after.TotalCost, mirrored.TotalCost) &&
            mirrored.Decisions.Zip(after.Decisions).All(p => p.First.Hand != p.Second.Hand && !p.First.IsAmbiguous));
        var pair = Analyze(Ground(3, 100, 5), Ground(2, 100, 0));
        check("手序六轨同押不受枚举顺序影响", pair.Decisions[0].Hand == Hand.Left &&
            pair.Decisions[1].Hand == Hand.Right && pair.Decisions[0].Contact.From.X == -0.75 &&
            pair.Decisions[1].Contact.From.X == 1.75);

        var trace = Arc(10, 0, 400, 0, 1);
        trace.LineType = "true";
        trace.CurveType = "siso";
        trace.YEnd = 1;
        trace.ArcTaps = [300, 200];
        var decoration = Arc(11, 0, 400, 0, 1);
        decoration.LineType = "designant";
        decoration.ArcTaps.Add(200);
        var muted = Ground(12, 200, 2);
        muted.NoInput = true;
        var children = Analyze(decoration, trace, muted);
        trace.ArcTaps.Clear();
        trace.YEnd = 7;
        var mid = children.Decisions[0].Contact;
        check("手序仅保留有效黑线天键，原始下标与双轴曲线位置独立于源对象", children.Decisions.Count == 2 &&
            mid.Kind == ContactKind.ArcTap && mid.Key == new ContactKey(10, 1) && mid.Start == 200 &&
            Close(mid.From.X, Math.Sqrt(0.5)) && Close(mid.From.Y, 1 - Math.Sqrt(0.5)));
        var wide = Analyze(Arc(10, 20, 20, 0.1, 0.9, 3));
        check("独立的中线普通和变宽天键均可单颗换手，地键保持单色", wide.Decisions.Single() is
            { Contact.Kind: ContactKind.WideArcTap, Contact.From.X: 0.5, AlternativeCostDelta: 0,
                IsAmbiguous: true, CanUseEitherHand: true } &&
            Analyze(Sky(1, 20)).Decisions.Single().CanUseEitherHand &&
            before.Decisions.Single() is { IsAmbiguous: true, CanUseEitherHand: false });
        var alternating = Analyze(Sky(1, 0, 80, 160));
        check("中线快速交互可整段互换，单独翻转首键也会增加下一键的连打成本", alternating.Decisions.Count == 3 &&
            alternating.Decisions.All(d => d.IsAmbiguous && !d.CanUseEitherHand));
        var occupied = Analyze(Arc(1, 0, 400, 0.5, 0.5, 2), Sky(2, 200));
        var skyPair = Analyze(Sky(1, 100), Arc(2, 100, 100, 0.2, 0.8, 3));
        var skyConflict = Analyze(Sky(1, 100), Ground(2, 100, 1), Ground(3, 100, 4));
        check("占用、同押和未分配天键均不允许单独换手",
            occupied.Decisions[1] is { IsAmbiguous: true, CanUseEitherHand: false } &&
            skyPair.Decisions.Count == 2 && skyPair.Decisions.All(d => d.IsAmbiguous && !d.CanUseEitherHand) &&
            skyConflict.Decisions[0] is { Hand: Hand.Unassigned, CanUseEitherHand: false });
        var offCenter = new NavigationSnapshot { Notes = [Arc(1, 0, 0, 0, 0.5, 3)] };
        check("单颗天键换手代价等于设定阈值时仍为双色",
            FingeringAnalyzer.Analyze(offCenter, new(AmbiguityMargin: 0.125)).Decisions.Single().CanUseEitherHand &&
            !FingeringAnalyzer.Analyze(offCenter, new(AmbiguityMargin: 0.124)).Decisions.Single().CanUseEitherHand);

        var one = Analyze(Arc(1, 0, 600, 0, 1), Ground(3, 300, 4));
        var split = Analyze(Arc(1, 0, 300, 0, 0.5), Arc(2, 300, 600, 0.5, 1, head: false), Ground(3, 300, 4));
        check("连弧等分不增加动作、不改变总成本，另一只手负责点击", split.Decisions.Count == 2 &&
            split.Decisions[0].Contact.Segments.Count == 2 && split.Decisions[0].Contact.At(450).X == 0.75 &&
            Close(one.TotalCost, split.TotalCost) && split.Decisions[0].Hand != split.Decisions[1].Hand);
        var jump = Analyze(Arc(1, 0, 80, 0, 0.2), Arc(2, 80, 80, 0.2, 0.8, head: false),
            Arc(3, 80, 160, 0.8, 1, head: false));
        check("零时横弧连接前后段，不产生额外触点", jump.Decisions.Count == 1 &&
            jump.Decisions[0].Contact.Segments.Count == 3 && jump.Decisions[0].Contact.At(80).X == 0.8);
        var fork = Analyze(Arc(1, 0, 200, 0.25, 0.5, 1), Arc(2, 199, 500, 0.5, 0.5, 1, false),
            Arc(3, 199, 300, 0.5, 0, 0, false));
        check("异色分叉时同色续弧的 1 ms 重叠不会误报三押", fork.Issues.Count == 0 && fork.Decisions.Count == 2 &&
            fork.Decisions[0].Contact.Segments[1].Key.ObjectId == 2 && fork.Decisions[1].Hand != fork.Decisions[0].Hand);
        var tied = Analyze(Arc(1, 0, 200, 0, 0.5), Arc(2, 200, 400, 0.5, 1, head: false),
            Arc(3, 200, 400, 0.5, 0, head: false));
        check("同色分叉无法唯一接续时保留动作和诊断", tied.Decisions.Count == 3 &&
            tied.Issues.Single().Kind == FingeringIssueKind.AmbiguousConnection);
        var separate = Arc(2, 100, 200, 0.5, 1, head: false);
        separate.TimingGroup = 1;
        check("手序不跨时间组合并", Analyze(Arc(1, 0, 100, 0, 0.5), separate).Decisions.Count == 2);

        var overload = Analyze(Ground(1, 0, 1, 300), Ground(2, 0, 4, 300), Ground(3, 100, 2), Ground(4, 300, 4));
        check("持续期间第三触点标为未分配，松手同毫秒恢复", overload.Issues.Single().Kind == FingeringIssueKind.FingerConflict &&
            overload.Decisions[2] is { Hand: Hand.Unassigned, AlternativeCostDelta: null, IsAmbiguous: false } &&
            overload.Decisions[3] is { Hand: Hand.Right, Cost.Repeat: 0 });
        var triple = Analyze(Ground(1, 0, 1, 300), Ground(2, 0, 2), Ground(3, 0, 3), Ground(4, 50, 4), Ground(5, 300, 4));
        check("冲突组不按物件顺序猜手，未解长条持续时提示上下文", triple.Decisions.Take(4).All(d => d.Hand == Hand.Unassigned) &&
            triple.Decisions[4].Hand == Hand.Right && triple.Issues.Last().Kind == FingeringIssueKind.UnresolvedHold);
        var invalid = Analyze(Ground(1, 0, -1), Arc(2, 100, 500, double.NaN, 0), Ground(3, 500, 3), Ground(3, 600, 4));
        check("手序异常轨道、坐标及重复 ID 可定位且不吞掉其它动作", invalid.Decisions.Count == 1 &&
            invalid.Issues.Count == 3 && invalid.Issues.All(i => i.Kind == FingeringIssueKind.InvalidObject));

        bool cancelled = false, rejected = false;
        try { FingeringAnalyzer.Analyze(new(), ct: new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        try { FingeringAnalyzer.Analyze(new(), new FingeringOptions(TravelWeight: double.NaN)); }
        catch (ArgumentOutOfRangeException) { rejected = true; }
        check("手序支持取消并拒绝非有限权重", cancelled && rejected);
        var dense = Enumerable.Range(0, 10000).Select(i => Ground(i + 1, i * 50, 1 + i % 4)).ToArray();
        var watch = Stopwatch.StartNew();
        var report = Analyze(dense);
        check($"手序长谱 10000 动作完整回溯（{watch.ElapsedMilliseconds} ms）", report.Decisions.Count == dense.Length &&
            report.Issues.Count == 0 && report.Decisions.All(d => d.Hand != Hand.Unassigned) &&
            Close(report.TotalCost, report.Decisions.Sum(d => d.Cost.Total)));
    }
}
