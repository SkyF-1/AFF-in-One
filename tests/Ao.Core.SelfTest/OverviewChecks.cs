using System.Diagnostics;
using Ao.Bridge.V5;
using Ao.Core.Navigation;

internal static class OverviewChecks
{
    public static void Run(Action<string, bool> check)
    {
        var snapshot = new NavigationSnapshot { Length = 180000 };
        snapshot.Notes.Add(new NavigationNote { Id = 1, Kind = "hold", Timing = -3000, EndTiming = 60000, Track = 1 });
        snapshot.Notes.Add(new NavigationNote { Id = 2, Kind = "arc", Timing = 0, EndTiming = 150000,
            XStart = -0.3, XEnd = 1.2, YStart = 0, YEnd = 1, CurveType = "s" });
        snapshot.Notes.Add(new NavigationNote { Id = 3, Kind = "arc", Timing = 1000, EndTiming = 1000,
            XStart = 0, XEnd = 1, YStart = 0, YEnd = 1 });
        for (int i = 0; i < 20000; i++)
            snapshot.Notes.Add(new NavigationNote { Id = i + 4, Timing = i * 9, EndTiming = i * 9, Track = i % 6 });
        var watch = Stopwatch.StartNew();
        var scene = new OverviewScene(snapshot);
        double buildMs = watch.Elapsed.TotalMilliseconds;
        var visible = new List<OverviewNote>();
        scene.Query(50000, 51000, visible);
        check("导航包含起点在视窗外的长 Hold 和 Arc", visible.Any(n => n.Note.Id == 1) && visible.Any(n => n.Note.Id == 2));
        bool equivalent = true;
        watch.Restart();
        for (int i = 0; i < 100; i++)
        {
            int from = i * 1700, to = from + 1300;
            scene.Query(from, to, visible);
            var expected = snapshot.Notes.Where(n => n.Timing <= to && Math.Max(n.Timing, n.EndTiming) >= from).Select(n => n.Id).ToHashSet();
            equivalent &= expected.SetEquals(visible.Select(n => n.Note.Id));
        }
        check("导航区间树查询与全谱相交结果一致", equivalent);
        scene.Query(1000, 1000, visible);
        OverviewNote zero = visible.Single(n => n.Note.Id == 3);
        check("零时横弧保留完整横向范围及连续高度", zero.Points.Length > 16 && zero.Points[0].X == 0 &&
            zero.Points[^1].X == 1 && zero.Points.All(p => p.Timing == 1000));
        OverviewNote rising = visible.Single(n => n.Note.Id == 2);
        check("直线升降弧也分段表达高度透明度", rising.Points.Length > 16 &&
            rising.Points.Zip(rising.Points.Skip(1)).All(p => p.Second.Height - p.First.Height <= 1.0 / 32 + 1e-9));
        check("高度越高越不透明且保留最低可见度", OverviewScene.HeightOpacity(-1) > 0 &&
            OverviewScene.HeightOpacity(0) < OverviewScene.HeightOpacity(0.5) &&
            OverviewScene.HeightOpacity(0.5) < OverviewScene.HeightOpacity(1) && OverviewScene.HeightOpacity(2) == 1);
        check("无六轨 SC 时固定为四轨范围，扩展轨音符不扩大画布",
            scene.MinTime == -3000 && scene.MinX == -0.5 && scene.MaxX == 1.5 && !scene.HasExtendedLanes && scene.LaneOpacity(50000) == 0);
        check("地面轨道中心与 A+ 原生坐标一致", Enumerable.Range(0, 6)
            .Select(OverviewLayout.TrackX).SequenceEqual(new[] { -0.75, -0.25, 0.25, 0.75, 1.25, 1.75 }));
        check("四轨总宽为160，Arc的0到1只占中间两轨",
            OverviewLayout.PixelX(1.5, false) - OverviewLayout.PixelX(-0.5, false) == 160 &&
            OverviewLayout.PixelX(1, false) - OverviewLayout.PixelX(0, false) == 80);
        check("基础轨宽不变，左右保留Combo时间与时值标注空间", OverviewLayout.ContentWidth(false) == 260 &&
            OverviewLayout.ContentWidth(true) == 340 && OverviewLayout.TrackX(4) - OverviewLayout.TrackX(3) == 0.5);
        check("主动缩放统一改变轨道比例，与窗口尺寸无关",
            OverviewLayout.PixelX(1.5, false, 2) - OverviewLayout.PixelX(-0.5, false, 2) == 320);
        var customSkin = new NavigationSkin { Widths = new() { ["tap"] = 0.375, ["arctap"] = 0.6 } };
        check("音符横向尺寸按A+实际资源换算，地键和空中键可有不同宽度",
            OverviewLayout.NoteWidth(customSkin, "tap") == 30 && OverviewLayout.NoteWidth(customSkin, "arctap") == 48);
        var outliers = new OverviewScene(new NavigationSnapshot { Notes = new() {
            new NavigationNote { Kind = "arc", XStart = -30, XEnd = 30, EndTiming = 1000 } } });
        check("极端越界Arc不会压缩其他物件或启用六轨", outliers.MinX == -0.5 && outliers.MaxX == 1.5 && !outliers.HasExtendedLanes);
        var extended = new OverviewScene(new NavigationSnapshot { Widenings = new() {
            new NavigationWidening { Timing = 5000, Duration = 500, Enable = false },
            new NavigationWidening { Timing = 2000, Duration = 1000, Enable = true } } });
        check("六轨SC决定扩展范围，主轨比例不变", extended.HasExtendedLanes && extended.MinX == -1 && extended.MaxX == 2 &&
            OverviewLayout.PixelX(1.5, true) - OverviewLayout.PixelX(-0.5, true) == 160);
        check("六轨SC启用前不显示，按原生持续时间渐入", extended.LaneOpacity(1999) == 0 &&
            extended.LaneOpacity(2000) == 0 && extended.LaneOpacity(2500) == 0.5 && extended.LaneOpacity(3000) == 1);
        check("六轨SC关闭时渐出，关闭后不再显示", extended.LaneOpacity(4999) == 1 &&
            extended.LaneOpacity(5000) == 1 && extended.LaneOpacity(5250) == 0.5 && extended.LaneOpacity(5500) == 0 && extended.LaneOpacity(10000) == 0);
        check("时值识别四分、八分、附点和分数节奏", OverviewAnnotations.NoteValue(500, 120) == "4" &&
            OverviewAnnotations.NoteValue(250, 120) == "8" && OverviewAnnotations.NoteValue(375, 120) == "8." &&
            OverviewAnnotations.NoteValue(312.5, 120) == "32/5");
        check("零BPM不产生伪时值，长于全音符显示横线", OverviewAnnotations.NoteValue(250, 0) == null &&
            OverviewAnnotations.NoteValue(2500, 120) == "-");
        var annotations = new OverviewAnnotations(new NavigationSnapshot {
            Length = 10000, Timings = new() { new() { Timing = 125, Bpm = 120, BeatsPerLine = 3 },
                new() { Timing = 5000, Bpm = 240, BeatsPerLine = 4 } },
            Combos = new() { new() { Start = 1025, End = 1025, Count = 1 }, new() { Start = 0, End = 2000, Count = 8 } } });
        check("小节线按拍号、BPM和timing相位生成，不按整秒",
            annotations.Bars(0, 7000).SequenceEqual(new double[] { 125, 1625, 3125, 4625, 5000, 6000 }));
        check("累计Combo保留25ms点击延迟与长条进度", annotations.ComboBefore(1000) == 4 &&
            annotations.ComboBefore(1025) == 5 && annotations.ComboBefore(3000) == 9);
        check("时间标注精确到十分之一秒", OverviewAnnotations.FormatTime(12599) == "0:12.5" &&
            OverviewAnnotations.FormatTime(61234) == "1:01.2");
        var filtered = new OverviewAnnotations(new NavigationSnapshot { Timings = new() { new() { Bpm = 120 } }, Notes = new() {
            new() { Timing = 0 }, new() { Timing = 0 }, new() { Timing = 125, NoInput = true },
            new() { Kind = "arc", Timing = 125, HasHead = false }, new() { Timing = 250 } } });
        check("同时音符不重复标注，无输入与连续弧接点不插入节奏", filtered.Rhythm.Count == 1 &&
            filtered.Rhythm[0].Timing == 0 && filtered.Rhythm[0].Text == "8");
        var axis = new OverviewScrollAxis(new[] { new NavigationTiming { Timing = 0, Bpm = 120 },
            new NavigationTiming { Timing = 1000, Bpm = 240 }, new NavigationTiming { Timing = 3000, Bpm = 0 },
            new NavigationTiming { Timing = 4000, Bpm = -120 } });
        check("卷轴按BPM积分并保持变速边界连续", axis.Position(2000) - axis.Position(1000) ==
            2 * (axis.Position(1000) - axis.Position(0)) && axis.Position(1000) == 120000);
        check("卷轴反查跨变速、停速和负BPM时仍可定位", new double[] { -500, 0, 999, 1000, 2500, 3500, 4500 }
            .All(t => Math.Abs(axis.Timing(axis.Position(t)) - t) < 1e-8));
        var chainScene = new OverviewScene(new NavigationSnapshot { ScrollTimings = new() {
            new() { Timing = 0, Bpm = 120 }, new() { Timing = 500, Bpm = 240 } }, Notes = new() {
            new() { Id = 100, Kind = "arc", Timing = 0, EndTiming = 1000, XEnd = 0.5, HasHead = true },
            new() { Id = 101, Kind = "arc", Timing = 1000, EndTiming = 2000, XStart = 0.5, XEnd = 1 },
            new() { Id = 102, Kind = "arc", Timing = 2000, EndTiming = 3000, XStart = 1, Color = 1 },
            new() { Id = 103, Kind = "arc", Timing = 1000, EndTiming = 2000, XStart = 0.5, XEnd = 1, TimingGroup = 1 } } });
        chainScene.Query(0, 4000, visible);
        var chainA = chainScene.ArcPath(visible.Single(n => n.Note.Id == 100));
        var chainB = chainScene.ArcPath(visible.Single(n => n.Note.Id == 101));
        check("连续同色同组Arc合成同一几何链，变速点补入采样", ReferenceEquals(chainA, chainB) &&
            chainA.Points.Any(p => p.Timing == 500) && chainA.Points.Count(p => p.Timing == 1000) == 1);
        check("异色与不同时间组Arc不会错误连接", !ReferenceEquals(chainB, chainScene.ArcPath(visible.Single(n => n.Note.Id == 102))) &&
            !ReferenceEquals(chainB, chainScene.ArcPath(visible.Single(n => n.Note.Id == 103))));
        Console.WriteLine($"INFO  导航 20003 物件建索引 {buildMs:0.0} ms（本机自检，非 A+ 帧率测试）");
    }
}
