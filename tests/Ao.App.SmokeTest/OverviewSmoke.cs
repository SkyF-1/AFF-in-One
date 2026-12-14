using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Bridge;
using Ao.Bridge.V5;
using Ao.Core.Session;
using Ao.Core.Navigation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

internal static class OverviewSmoke
{
    private static void Pump(Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        while (!ready() && watch.ElapsedMilliseconds < 10000) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        if (!ready()) throw new TimeoutException("导航测试等待超时");
    }

    public static void Run(Action<string, bool> check, MainWindowViewModel owner)
    {
        CheckArcLayers(check);
        using var bridge = new NavigationBridge();
        var session = new ArcadeSession();
        Task connect = session.ConnectAsync("127.0.0.1", bridge.Port, CancellationToken.None);
        Pump(() => connect.IsCompleted); connect.GetAwaiter().GetResult();
        using var model = new OverviewViewModel(session);
        model.Attach();
        Pump(() => model.Scene != null && model.Skin?.Images.Count == 4);
        check("导航通过桥接读取未保存谱面和当前皮肤", model.Scene!.Snapshot.ChartId == "overview-1" && model.Skin!.Info.Version == "skin-1");
        check("没有六轨SC时不会因Arc配置显示六轨", model.ContentWidth == 260 && !model.Scene.HasExtendedLanes);
        check("初始卷轴覆盖3.5个判定线前方剔除范围", Math.Abs(model.Span / (model.VisibleRange.To - model.VisibleRange.From) - 3.5) < 1e-8);
        int snapshotReads = bridge.SnapshotReads, assetReads = bridge.AssetReads;
        int stateReads = bridge.StateReads;
        Pump(() => bridge.StateReads > stateReads + 8);
        check("滚动只读取轻量状态，不重复传输全谱和贴图", bridge.SnapshotReads == snapshotReads && bridge.AssetReads == assetReads);
        bridge.Timing = 5000;
        Pump(() => model.State?.Timing == 5000);
        check("拖动 A+ 时间轴会同步导航位置", model.CurrentTime == 5000);
        bridge.Playing = true; bridge.Speed = 0.5;
        Pump(() => model.State?.Playing == true && model.State.Speed == 0.5 && model.CurrentTime > 5000);
        check("播放位置按 A+ 倍速平滑外推且限制过期外推", model.CurrentTime <= 5060);
        bridge.Playing = false; bridge.Timing = 12000;
        Pump(() => model.State?.Playing == false && model.State.Timing == 12000);

        var canvas = new OverviewCanvas { Model = model };
        canvas.Measure(new Size(260, 650)); canvas.Arrange(new Rect(0, 0, 260, 650));
        using (var target = new RenderTargetBitmap(new PixelSize(260, 650)))
        {
            target.Render(canvas);
            string path = Path.Combine(AppContext.BaseDirectory, "overview-preview.png");
            target.Save(path);
            check("导航可绘制皮肤、曲线与高度透明度", new FileInfo(path).Length > 1000);
            Console.WriteLine("INFO  导航预览：" + path);
            var original = Pixels(target);
            canvas.Measure(new Size(520, 650)); canvas.Arrange(new Rect(0, 0, 520, 650));
            using var wideTarget = new RenderTargetBitmap(new PixelSize(520, 650));
            wideTarget.Render(canvas);
            var wide = Pixels(wideTarget);
            bool equal = true;
            for (int y = 0; y < 650; y++)
                equal &= original.AsSpan(y * 260 * 4, 260 * 4).SequenceEqual(wide.AsSpan(y * 520 * 4, 260 * 4));
            check("窗口加宽后轨道和音符的逐像素尺寸保持一致", equal);
        }
        using (var target = new RenderTargetBitmap(new PixelSize(520, 650))) target.Render(canvas);
        Rect stationary = canvas.ViewportRect();
        double resizeScale = model.PixelsPerUnit, resizeHeight = model.ViewportHeight, resizeSpan = model.AxisSpan;
        model.SetHeight(1300);
        check("窗口增高只扩大观察范围，不改变谱面比例或滑块长度", model.PixelsPerUnit == resizeScale &&
            model.ViewportHeight == resizeHeight && model.AxisSpan == resizeSpan * 2);
        model.SetHeight(650);
        double oldTop = model.WindowTo();
        bridge.Playing = true; bridge.Timing = 12500;
        Pump(() => model.State?.Timing == 12500 && model.State.Playing);
        using (var target = new RenderTargetBitmap(new PixelSize(520, 650))) target.Render(canvas);
        check("播放时轨道向下经过固定滑块，判定线不漂移", Math.Abs(canvas.ViewportRect().Y - stationary.Y) < 1e-6 && Math.Abs(canvas.ViewportRect().Height - stationary.Height) < 1e-6 && model.WindowTo() > oldTop);
        bridge.Playing = false; bridge.Timing = 12000;
        Pump(() => model.State?.Timing == 12000 && model.State.Playing == false);
        model.Browse(1000);
        Pump(() => bridge.Timing == 13000 && model.State?.Timing == 13000);
        using (var target = new RenderTargetBitmap(new PixelSize(520, 650))) target.Render(canvas);
        check("滚轮滚动轨道而滑块保持固定", Math.Abs(canvas.ViewportRect().Y - stationary.Y) < 1e-6 && Math.Abs(canvas.ViewportRect().Height - stationary.Height) < 1e-6 && model.WindowTo() > oldTop);
        check("滑块下边缘表达当前时间，范围不包含过去", model.VisibleRange.From == model.CurrentTime &&
            Math.Abs((model.WindowTo() - model.Scene!.ScrollAxis.Position(model.CurrentTime)) * model.PixelsPerUnit - stationary.Bottom) < 1e-8);
        double oldSpan = model.Span;
        int beforeVelocitySnapshots = bridge.SnapshotReads;
        model.Zoom(0.5);
        Pump(() => bridge.NoteVelocity == 60 && model.State?.NoteVelocity == 60 && !model.IsNavigating);
        using (var target = new RenderTargetBitmap(new PixelSize(520, 650))) target.Render(canvas);
        check("Ctrl缩放仅改变密度，滑块轨宽与贴图比例固定", Math.Abs(model.Span - oldSpan / 2) < 1e-8 &&
            model.VisualZoom == 1 && model.ContentWidth == 260 && Math.Abs(canvas.ViewportRect().Y - stationary.Y) < 1e-6 && Math.Abs(canvas.ViewportRect().Height - stationary.Height) < 1e-6);
        check("流速改变不重复取得全谱或改变播放倍率", bridge.SnapshotReads == beforeVelocitySnapshots && model.State!.Speed == 0.5);
        model.Zoom(2);
        Pump(() => bridge.NoteVelocity == 30 && model.State?.NoteVelocity == 30 && !model.IsNavigating);
        bridge.NoteVelocity = 90;
        Pump(() => model.NoteVelocity == 90);
        using (var target = new RenderTargetBitmap(new PixelSize(520, 650))) target.Render(canvas);
        check("A+流速反向同步密度，滑块大小不变", Math.Abs(model.Span - oldSpan / 3) < 1e-8 && Math.Abs(canvas.ViewportRect().Y - stationary.Y) < 1e-6 && Math.Abs(canvas.ViewportRect().Height - stationary.Height) < 1e-6);
        bridge.NoteVelocity = 30;
        Pump(() => model.NoteVelocity == 30);

        // 滑块内直接拖动定位；滑块外拖动视图；双击呼叫。
        using (var frame = new RenderTargetBitmap(new PixelSize(520, 650))) frame.Render(canvas);
        Rect highlight = canvas.ViewportRect();
        var dragPointer = new Pointer(81, PointerType.Mouse, true);
        Point grab = new(highlight.Left + 20, highlight.Center.Y);
        int initialTiming = bridge.Timing, beforePanSeeks = bridge.SeekReads;
        double topBeforeDrag = model.WindowTo();
        Press(canvas, dragPointer, grab, 1); Release(canvas, dragPointer, grab);
        check("单击不呼叫滑块或定位A+", bridge.SeekReads == beforePanSeeks && model.CurrentTime == initialTiming);
        Point trackStart = new(highlight.Left + 20, 100), trackEnd = new(trackStart.X, 145);
        double trackAnchor = model.AnchorBottom;
        Press(canvas, dragPointer, trackStart, 1); Move(canvas, dragPointer, trackEnd); Release(canvas, dragPointer, trackEnd);
        Pump(() => !model.IsNavigating && bridge.Timing == model.State?.Timing);
        check("左键拖动轨道复用时间滚动，滑块保持原位", bridge.Timing > initialTiming && Math.Abs(model.AnchorBottom - trackAnchor) < 1e-6);
        initialTiming = bridge.Timing; beforePanSeeks = bridge.SeekReads; topBeforeDrag = model.WindowTo();
        Press(canvas, dragPointer, grab, 1, NavigationInput.Middle);
        // 释放其它按键不会结束正在进行的中键拖动。
        Release(canvas, dragPointer, grab);
        Point middleMoved = new(grab.X, grab.Y + 50);
        Move(canvas, dragPointer, middleMoved); Release(canvas, dragPointer, middleMoved, NavigationInput.Middle);
        check("中键在滑块内部也能拖动视图且不改变A+时间", Math.Abs(model.WindowTo() - topBeforeDrag - 50 / model.PixelsPerUnit) < 1e-6 && bridge.SeekReads == beforePanSeeks);
        model.PanViewByPixels(-50);
        grab = trackStart;
        Press(canvas, dragPointer, grab, 1, NavigationInput.Middle);
        Point moved = new(grab.X, grab.Y + 800);
        Move(canvas, dragPointer, moved); Release(canvas, dragPointer, moved, NavigationInput.Middle);
        using (var frame = new RenderTargetBitmap(new PixelSize(520, 650))) frame.Render(canvas);
        check("中键拖动可将滑块移出屏幕且不改变谱面时间", model.WindowTo() > topBeforeDrag &&
            canvas.ViewportRect().Top > 650 && bridge.Timing == initialTiming && bridge.SeekReads == beforePanSeeks);
        model.PanViewByPixels(-800);
        double mouseY = 300, mousePoint = model.WindowTo() - mouseY / model.PixelsPerUnit;
        double originalRange = model.VisibleRange.To - model.VisibleRange.From;
        Wheel(canvas, dragPointer, new Point(100, mouseY), KeyModifiers.None, 1);
        using (var frame = new RenderTargetBitmap(new PixelSize(520, 650))) frame.Render(canvas);
        check("普通滚轮以鼠标为中心只缩放纵向，不定位A+", model.VisualZoom == 1.25 && model.ContentWidth == 260 && bridge.Timing == initialTiming &&
            bridge.SeekReads == beforePanSeeks && Math.Abs(model.WindowTo() - mouseY / model.PixelsPerUnit - mousePoint) < 1e-6);
        check("视图缩放改变滑块显示长度但不改变A+可视跨度", Math.Abs(canvas.ViewportRect().Height - 650 / 3.5 * 1.25) < 1e-6 &&
            Math.Abs(model.VisibleRange.To - model.VisibleRange.From - originalRange) < 1e-6 && model.PanelWidth == 276);
        Wheel(canvas, dragPointer, new Point(100, mouseY), KeyModifiers.None, -1);
        double beforeShiftAnchor = model.AnchorBottom;
        Wheel(canvas, dragPointer, new Point(100, mouseY), KeyModifiers.Shift, 1);
        Pump(() => !model.IsNavigating && model.State?.Timing == bridge.Timing);
        check("Shift滚轮滚动A+时间并保持滑块相对位置", bridge.Timing > initialTiming && model.VisualZoom == 1 &&
            Math.Abs(model.AnchorBottom - beforeShiftAnchor) < 1e-6);
        Wheel(canvas, dragPointer, new Point(100, mouseY), KeyModifiers.Control, 1);
        Pump(() => bridge.NoteVelocity > 30 && !model.IsNavigating && model.State?.NoteVelocity == bridge.NoteVelocity);
        check("Ctrl滚轮只改变流速，不改变视图倍率", model.VisualZoom == 1 && model.NoteVelocity == bridge.NoteVelocity);
        Wheel(canvas, dragPointer, new Point(100, mouseY), KeyModifiers.Control, -1);
        Pump(() => bridge.NoteVelocity == 30 && !model.IsNavigating && model.NoteVelocity == 30);
        using (var frame = new RenderTargetBitmap(new PixelSize(520, 650))) frame.Render(canvas);
        Rect beforeGrab = canvas.ViewportRect();
        Point directGrab = new(beforeGrab.Left + 20, beforeGrab.Center.Y);
        double directTop = model.WindowTo(), grabOffset = beforeGrab.Bottom - directGrab.Y;
        int directSeeks = bridge.SeekReads;
        Press(canvas, dragPointer, directGrab, 1);
        check("按下滑块不立即跳转到鼠标所在时点", bridge.SeekReads == directSeeks);
        Point directMoved = new(directGrab.X, directGrab.Y - 35);
        int directExpected = (int)Math.Round(model.Scene!.ScrollAxis.Timing(directTop - (directMoved.Y + grabOffset) / model.PixelsPerUnit));
        Move(canvas, dragPointer, directMoved); Release(canvas, dragPointer, directMoved);
        Pump(() => bridge.Timing == directExpected && model.State?.Timing == directExpected && !model.IsNavigating);
        check("直接拖动滑块保留抓取偏移，轨道视图保持原位", Math.Abs(model.WindowTo() - directTop) < 1e-6 &&
            Math.Abs(model.AnchorBottom - beforeGrab.Bottom + 35) < 0.1);
        double frozen = model.WindowTo();
        Point summon = new(100, 300);
        int called = (int)Math.Round(model.Scene!.ScrollAxis.Timing(frozen - summon.Y / model.PixelsPerUnit));
        Press(canvas, dragPointer, summon, 2);
        Pump(() => bridge.Timing == called);
        check("双击第二击按下即呼叫滑块至鼠标位置", Math.Abs(model.AnchorBottom - summon.Y) < 0.1);
        moved = new Point(100, 260);
        int expected = (int)Math.Round(model.Scene.ScrollAxis.Timing(frozen - moved.Y / model.PixelsPerUnit));
        Move(canvas, dragPointer, moved); Release(canvas, dragPointer, moved);
        Pump(() => bridge.Timing == expected && model.State?.Timing == expected && !model.IsNavigating);
        check("第二击保持按住可继续拖动滑块，轨道视图不跳动", Math.Abs(model.WindowTo() - frozen) < 1e-6 && !bridge.Playing);
        Point edge = new(100, 1);
        Press(canvas, dragPointer, edge, 2);
        double beforePan = model.WindowTo(); canvas.AdvanceDrag(0.25);
        check("双击滑块拖到边缘持续滚动视图", model.WindowTo() > beforePan);
        Release(canvas, dragPointer, edge);
        Pump(() => !model.IsNavigating && model.State?.Timing == bridge.Timing);
        bridge.Timing = 12000;
        Pump(() => model.State?.Timing == 12000 && model.CurrentTime == 12000);

        CheckRenderMatrix(check, canvas, model, bridge);
        CheckCustomBindings(check, canvas, model, bridge, dragPointer);
        var fixedPanel = new PanelViewModel("overview-test", "谱面总览", model, DockPosition.FarRight, owner);
        var fixedFloat = new FloatingPanelWindow { DataContext = fixedPanel };
        check("四轨浮动导航锁定紧凑宽度", fixedFloat.Width == 278 && fixedFloat.MinWidth == fixedFloat.MaxWidth);
        bridge.Extended = true; bridge.Revision = 2;
        Pump(() => model.Scene?.Snapshot.Revision == 2 && model.ContentWidth == 340);
        check("六轨SC扩展画布但不改变每轨比例", fixedFloat.Width == 358 && model.Scene!.LaneOpacity(5000) == 0 &&
            model.Scene.LaneOpacity(12000) == 1 && model.Scene.LaneOpacity(25000) == 0);
        using (var target = new RenderTargetBitmap(new PixelSize(340, 650)))
        {
            canvas.Measure(new Size(340, 650)); canvas.Arrange(new Rect(0, 0, 340, 650)); target.Render(canvas);
            target.Save(Path.Combine(AppContext.BaseDirectory, "overview-six-lanes.png"));
            var pixels = Pixels(target);
            check("六轨渲染保持固定滑块且下边缘是判定线", Math.Abs(canvas.ViewportRect().Height - 650 / 3.5) < 1e-8);
        }
        bridge.Extended = false; bridge.Revision = 3;
        Pump(() => model.Scene?.Snapshot.Revision == 3 && model.ContentWidth == 260);
        check("移除六轨SC后恢复四轨宽度", fixedFloat.Width == 278 && !model.Scene!.HasExtendedLanes);
        CheckWindowSnap(check, fixedFloat);
        fixedFloat.Close();
        model.SetHeight(650);

        bridge.SeekDelay = 80;
        int beforeSeeks = bridge.SeekReads;
        model.BeginDrag(); model.QueueSeek(14000);
        Pump(() => bridge.SeekReads > beforeSeeks);
        for (int i = 0; i <= 100; i++) model.QueueSeek(15000 + i * 10);
        check("旧状态回复不会覆盖最新拖动预览", model.CurrentTime == 16000);
        model.EndDrag();
        Pump(() => bridge.Timing == 16000 && model.State?.Timing == 16000);
        check("连续拖动合并请求并提交最后位置", bridge.SeekReads - beforeSeeks <= 3);
        bridge.SeekDelay = 0;

        bridge.Revision = 4;
        Pump(() => model.Scene?.Snapshot.Revision == 4);
        check("编辑后按版本刷新导航", bridge.SnapshotReads > snapshotReads);
        int groupReads = bridge.SnapshotReads;
        bridge.ScrollGroup = "test-group";
        Pump(() => model.Scene?.Snapshot.ScrollGroup == "test-group");
        check("切换编辑时间组会刷新卷轴映射", bridge.SnapshotReads > groupReads);
        bridge.ChartId = "overview-2";
        Pump(() => model.Scene?.Snapshot.ChartId == "overview-2");
        check("换谱清除旧缓存并显示新谱", model.Scene!.Snapshot.ChartId == model.State!.ChartId);
        bridge.ReloadDuringSnapshot = true; bridge.Revision++;
        Pump(() => model.Scene?.Snapshot.ChartId == "overview-raced");
        check("快照途中换谱会重试而非留下空白视图", model.Scene!.Snapshot.ChartId == model.State!.ChartId);
        bridge.SkinVersion = "skin-2";
        Pump(() => model.Skin?.Info.Version == "skin-2");
        check("切换皮肤重新取得并缓存贴图", bridge.AssetReads == assetReads * 2);

        bridge.Loaded = false;
        Pump(() => model.Scene == null && model.Status == "未打开谱面");
        bridge.Loaded = true;
        Pump(() => model.Scene != null);
        check("暂时卸载后同一谱面版本也能恢复快照", model.Scene!.Snapshot.ChartId == bridge.ChartId);

        model.Detach();
        int detached = bridge.StateReads;
        var deadline = DateTime.UtcNow.AddMilliseconds(150);
        while (DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        check("隐藏导航后停止高频读取", bridge.StateReads <= detached + 1);
        model.Attach();
        Pump(() => bridge.StateReads > detached + 2);
        check("重新打开导航恢复同步", model.Scene != null);
        model.Detach();

        // 透明测试窗口验证真实视觉树的显示/隐藏，而不打断桌面操作。
        var view = new OverviewView { DataContext = model };
        var holder = new Border { Child = view };
        var host = new Window { Content = holder, Width = model.PanelWidth, Height = 650, Opacity = 0,
            ShowInTaskbar = false, ShowActivated = false };
        host.Show();
        int beforeShow = bridge.StateReads;
        Pump(() => bridge.StateReads > beforeShow + 2);
        check("实际导航视图显示时自动订阅", model.Scene != null);
        var measuredCanvas = view.FindControl<OverviewCanvas>("Canvas")!;
        check("滚动容器内导航画布保留完整高度和缩放宽度", measuredCanvas.Bounds.Height > 300 &&
            measuredCanvas.Bounds.Width == model.ContentWidth);
        var fullScroll = view.FindControl<ScrollBar>("ChartScroll")!;
        Console.WriteLine($"INFO  右侧滚动条逻辑宽度 {fullScroll.Bounds.Width:0.###}，缩放 {host.RenderScaling:0.##}");
        check("全谱滚动条占据独立右侧栏且始终显示", Math.Abs(fullScroll.Bounds.Width - 16) < 1 && fullScroll.IsVisible && !fullScroll.AllowAutoHide);
        int beforeBarSeeks = bridge.SeekReads, beforeBarTime = bridge.Timing;
        fullScroll.Value = 0;
        check("右侧滚动条可移至谱尾而不定位A+", Math.Abs(model.ScrollValue) < 1e-6 &&
            bridge.SeekReads == beforeBarSeeks && bridge.Timing == beforeBarTime && model.AnchorBottom > measuredCanvas.Bounds.Height);
        fullScroll.Value = fullScroll.Maximum;
        check("右侧滚动条可移至谱首", Math.Abs(model.ScrollValue - model.ScrollMaximum) < 1e-6);
        var barPointer = new Pointer(89, PointerType.Mouse, true);
        fullScroll.RaiseEvent(new PointerWheelEventArgs(fullScroll, barPointer, fullScroll, new Point(7, 100), 10,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, 1)));
        check("滚动条上方的普通滚轮也只缩放视图", model.VisualZoom == 1.25 && bridge.SeekReads == beforeBarSeeks);
        fullScroll.RaiseEvent(new PointerWheelEventArgs(fullScroll, barPointer, fullScroll, new Point(7, 100), 11,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, -1)));
        Dispatcher.UIThread.RunJobs();
        using (var preview = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(view.Bounds.Width), (int)Math.Ceiling(view.Bounds.Height))))
        {
            preview.Render(view); preview.Save(Path.Combine(AppContext.BaseDirectory, "overview-usability.png"));
        }
        check("导航工具按钮已移除", !view.GetVisualDescendants().OfType<Button>().Any(b => b.Content is string text &&
            (text == "复位" || text == "＋" || text == "−")));
        holder.IsVisible = false;
        Dispatcher.UIThread.RunJobs();
        int beforeHide = bridge.StateReads;
        deadline = DateTime.UtcNow.AddMilliseconds(150);
        while (DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        check("祖先容器隐藏时停止导航订阅", bridge.StateReads <= beforeHide + 1);
        holder.IsVisible = true;
        Pump(() => bridge.StateReads > beforeHide + 3);
        check("祖先容器重新显示时恢复导航订阅", model.Scene != null);
        host.Close();
        Dispatcher.UIThread.RunJobs();
        bridge.Unsupported = true;
        model.Attach();
        Pump(() => model.Status.Contains("更新桥接补丁"));
        check("旧版桥接明确提示更新而不影响其他功能", model.Scene == null && model.HasStatus);
        model.Detach();
        bridge.ExpectingDisconnect = true;
        Task disconnect = session.DisconnectAsync(); Pump(() => disconnect.IsCompleted); disconnect.GetAwaiter().GetResult();
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void CheckRenderMatrix(Action<string, bool> check, OverviewCanvas canvas, OverviewViewModel model, NavigationBridge bridge)
    {
        double originalScroll = model.ScrollValue;
        int maxDifference = 0, cases = 0;
        foreach (var configuration in new[] { (Velocity: 30, View: 1.0), (Velocity: 60, View: 0.5), (Velocity: 90, View: 1.25) })
        {
            bridge.NoteVelocity = configuration.Velocity;
            Pump(() => model.NoteVelocity == configuration.Velocity);
            model.ZoomView(model.VisualZoom / configuration.View, 300);
            foreach (double dpi in new[] { 1.0, 1.25, 1.3, 1.5, 2.0 })
            foreach (double fraction in new[] { 0.25, 0.75 })
            {
                model.SetScrollValue(model.ScrollMaximum * 0.4);
                double pixels = model.WindowTo() * model.PixelsPerUnit * dpi;
                model.PanViewByPixels((Math.Floor(pixels) + fraction - pixels) / dpi);
                using var cached = canvas.RenderSnapshot(dpi);
                using var reference = canvas.RenderSnapshot(dpi, true);
                byte[] actual = Pixels(cached), expected = Pixels(reference);
                int width = cached.PixelSize.Width;
                int difference = 0, worstX = 0, worstY = 0;
                for (int y = 2; y < cached.PixelSize.Height - 2; y++)
                for (int x = (int)(64 * dpi); x < (int)(216 * dpi); x++)
                for (int channel = 0; channel < 4; channel++)
                {
                    int index = (y * width + x) * 4 + channel;
                    int delta = Math.Abs(actual[index] - expected[index]);
                    if (delta > difference) { difference = delta; worstX = x; worstY = y; }
                }
                maxDifference = Math.Max(maxDifference, difference); cases++;
                if (difference > 4)
                {
                    int pixel = (worstY * width + worstX) * 4;
                    Console.WriteLine($"INFO  对照差异 flow={configuration.Velocity} view={configuration.View} dpi={dpi} offset={fraction}: {difference} @ {worstX},{worstY} actual={string.Join(',', actual.Skip(pixel).Take(4))} expected={string.Join(',', expected.Skip(pixel).Take(4))}");
                    if (configuration.Velocity == 30 && dpi == 1.5 && fraction == 0.25) { cached.Save(Path.Combine(AppContext.BaseDirectory, "tile-fault-cached.png")); reference.Save(Path.Combine(AppContext.BaseDirectory, "tile-fault-reference.png")); }
                }
                if (cases == 1) { cached.Save(Path.Combine(AppContext.BaseDirectory, "tile-cached.png")); reference.Save(Path.Combine(AppContext.BaseDirectory, "tile-reference.png")); }
            }
        }
        Console.WriteLine($"INFO  缓存/连续绘制对照 {cases} 组，最大通道差 {maxDifference}");
        check("不同DPI、滚动偏移、流速和纵向倍率下的分块结果与连续绘制一致", maxDifference <= 4);
        bridge.NoteVelocity = 30; Pump(() => model.NoteVelocity == 30);
        model.ZoomView(model.VisualZoom, 300); model.SetScrollValue(originalScroll);
        using var first = canvas.RenderSnapshot(1);
        model.ZoomView(0.5, 300); bridge.NoteVelocity = 30;
        model.SetScrollValue(model.ScrollMaximum * 0.4);
        using var viewScaled = canvas.RenderSnapshot(1);
        bridge.NoteVelocity = 60; Pump(() => model.NoteVelocity == 60);
        model.ZoomView(2, 300); model.SetScrollValue(model.ScrollMaximum * 0.4);
        using var velocityScaled = canvas.RenderSnapshot(1);
        check("相同最终纵向密度得到相同物件图像，不分别缩放贴图", Pixels(viewScaled).SequenceEqual(Pixels(velocityScaled)));
        CheckNoteGeometry(check, canvas, model, bridge);
        bridge.NoteVelocity = 30; Pump(() => model.NoteVelocity == 30); model.SetScrollValue(originalScroll);
    }

    private static void CheckNoteGeometry(Action<string, bool> check, OverviewCanvas canvas, OverviewViewModel model, NavigationBridge bridge)
    {
        var metrics = new List<(int TapWidth, int TapHeight, int HoldWidth, int HoldHeight)>();
        foreach (var configuration in new[] { (Velocity: 30, View: 0.5), (Velocity: 30, View: 1.0), (Velocity: 30, View: 2.0), (Velocity: 60, View: 1.0) })
        {
            bridge.NoteVelocity = configuration.Velocity; Pump(() => model.NoteVelocity == configuration.Velocity);
            model.ZoomView(model.VisualZoom / configuration.View, 300);
            double pointY = (model.WindowTo() - model.Scene!.ScrollAxis.Position(15000)) * model.PixelsPerUnit;
            model.PanViewByPixels(350 - pointY);
            using var image = canvas.RenderSnapshot(1);
            byte[] pixels = Pixels(image);
            (int Width, int Height) Measure(bool hold)
            {
                int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
                for (int y = hold ? 0 : 325; y < (hold ? 650 : 375); y++)
                for (int x = hold ? 60 : 50; x < (hold ? 100 : 110); x++)
                {
                    int i = (y * image.PixelSize.Width + x) * 4;
                    bool match = hold ? pixels[i] < 30 && pixels[i + 1] > 230 && pixels[i + 2] < 30
                        : pixels[i] > 230 && pixels[i + 1] > 230 && pixels[i + 2] > 230;
                    if (!match) continue;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
                return maxX < 0 ? (0, 0) : (maxX - minX + 1, maxY - minY + 1);
            }
            var tap = Measure(false); var hold = Measure(true);
            metrics.Add((tap.Width, tap.Height, hold.Width, hold.Height));
        }
        check("Tap贴图宽高及Hold宽度不随两种纵向缩放改变", metrics.All(m => m.TapWidth > 30 && m.TapHeight > 8 && m.HoldWidth > 30) &&
            metrics.Max(m => m.TapWidth) - metrics.Min(m => m.TapWidth) <= 1 &&
            metrics.Max(m => m.TapHeight) - metrics.Min(m => m.TapHeight) <= 1 &&
            metrics.Max(m => m.HoldWidth) - metrics.Min(m => m.HoldWidth) <= 1);
        check("Hold长度由最终纵向密度决定，流速与视图倍率等效", Math.Abs(metrics[0].HoldHeight * 2 - metrics[1].HoldHeight) <= 2 &&
            Math.Abs(metrics[1].HoldHeight * 2 - metrics[2].HoldHeight) <= 2 && Math.Abs(metrics[2].HoldHeight - metrics[3].HoldHeight) <= 1);
        Console.WriteLine("INFO  音符像素尺寸 " + string.Join("; ", metrics));
        bridge.NoteVelocity = 30; Pump(() => model.NoteVelocity == 30); model.ZoomView(model.VisualZoom, 300);
    }

    private static RawInputModifiers ButtonFlags(NavigationInput input) => input switch {
        NavigationInput.Middle => RawInputModifiers.MiddleMouseButton, NavigationInput.Right => RawInputModifiers.RightMouseButton, _ => RawInputModifiers.LeftMouseButton };
    private static void Press(OverviewCanvas canvas, IPointer pointer, Point point, int clicks, NavigationInput input = NavigationInput.Left, KeyModifiers modifiers = KeyModifiers.None) =>
        canvas.RaiseEvent(new PointerPressedEventArgs(canvas, pointer, canvas, point, 1,
            new PointerPointProperties(ButtonFlags(input), input switch { NavigationInput.Middle => PointerUpdateKind.MiddleButtonPressed,
                NavigationInput.Right => PointerUpdateKind.RightButtonPressed, _ => PointerUpdateKind.LeftButtonPressed }), modifiers, clicks));
    private static void Move(OverviewCanvas canvas, IPointer pointer, Point point) =>
        canvas.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, canvas, pointer, canvas, point, 2,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
    private static void Release(OverviewCanvas canvas, IPointer pointer, Point point, NavigationInput input = NavigationInput.Left) =>
        canvas.RaiseEvent(new PointerReleasedEventArgs(canvas, pointer, canvas, point, 3,
            new PointerPointProperties(RawInputModifiers.None, input switch { NavigationInput.Middle => PointerUpdateKind.MiddleButtonReleased,
                NavigationInput.Right => PointerUpdateKind.RightButtonReleased, _ => PointerUpdateKind.LeftButtonReleased }), KeyModifiers.None,
            input switch { NavigationInput.Middle => MouseButton.Middle, NavigationInput.Right => MouseButton.Right, _ => MouseButton.Left }));
    private static void Wheel(OverviewCanvas canvas, IPointer pointer, Point point, KeyModifiers modifiers, double delta) =>
        canvas.RaiseEvent(new PointerWheelEventArgs(canvas, pointer, canvas, point, 4,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), modifiers, new Vector(0, delta)));
    private static void CheckCustomBindings(Action<string, bool> check, OverviewCanvas canvas, OverviewViewModel model, NavigationBridge bridge, IPointer pointer)
    {
        var bindings = NavigationShortcutCatalog.Normalize(null);
        bindings[NavigationShortcutCatalog.PanView] = "Alt+Right";
        bindings[NavigationShortcutCatalog.DragTrack] = "Middle";
        bindings[NavigationShortcutCatalog.DragSlider] = "Ctrl+Left";
        bindings[NavigationShortcutCatalog.SummonSlider] = "Right";
        bindings[NavigationShortcutCatalog.ZoomView] = "Alt+Wheel";
        bindings[NavigationShortcutCatalog.ScrollTime] = "Ctrl+Shift+Wheel";
        check("导航自定义组合按命中区域无冲突", NavigationShortcutCatalog.FindConflict(bindings) == null);
        model.ConfigureNavigation(bindings);
        using (var frame = new RenderTargetBitmap(new PixelSize(520, 650))) frame.Render(canvas);
        int timing = bridge.Timing, seeks = bridge.SeekReads; double top = model.WindowTo();
        var start = new Point(120, 300); var moved = new Point(120, 330);
        Press(canvas, pointer, start, 1, NavigationInput.Right, KeyModifiers.Alt);
        Move(canvas, pointer, moved); Release(canvas, pointer, moved, NavigationInput.Right);
        check("自定义Alt右键拖动立即应用于视图", Math.Abs(model.WindowTo() - top - 30 / model.PixelsPerUnit) < 1e-6 && bridge.Timing == timing && bridge.SeekReads == seeks);
        double zoom = model.VisualZoom;
        Wheel(canvas, pointer, start, KeyModifiers.None, 1);
        check("重绑定后旧滚轮组合不再生效", model.VisualZoom == zoom && bridge.SeekReads == seeks);
        Wheel(canvas, pointer, start, KeyModifiers.Alt, 1);
        check("自定义修饰键滚轮控制视图缩放", model.VisualZoom == zoom * 1.25);
        Wheel(canvas, pointer, start, KeyModifiers.Alt, -1);
        Wheel(canvas, pointer, start, KeyModifiers.Control | KeyModifiers.Shift, 1);
        Pump(() => !model.IsNavigating && model.State?.Timing == bridge.Timing);
        check("自定义滚轮组合控制A+时间", bridge.Timing > timing);
        model.ConfigureNavigation(null);
    }

    private static void CheckWindowSnap(Action<string, bool> check, FloatingPanelWindow window)
    {
        var work = new PixelRect(-2560, 120, 2560, 1440);
        var placement = OverviewWindowSnap.Placement(work, 276, 1.5);
        check("右侧吸附按目标显示器DPI和工作区计算", placement.Position == new PixelPoint(-414, 120) && placement.Height == 960);
        check("右侧吸附识别窗边与鼠标贴边，不误吸附屏幕中央", OverviewWindowSnap.NearRight(work,
            new PixelRect(-420, 300, 414, 570), new PixelPoint(-200, 310), 1.5) && !OverviewWindowSnap.NearRight(work,
            new PixelRect(-1600, 300, 414, 570), new PixelPoint(-1500, 310), 1.5));
        window.Content = new Border(); window.Opacity = 0; window.ShowInTaskbar = false; window.ShowActivated = false;
        window.Show(); Dispatcher.UIThread.RunJobs();
        if (window.Screens.Primary is { } screen)
        {
            double height = window.Height;
            window.SnapRight(screen);
            check("实际浮动窗口右侧贴边并填满工作区", window.IsRightSnapped &&
                Math.Abs(window.Height * screen.Scaling - screen.WorkingArea.Height) < 1 &&
                Math.Abs(window.Position.X + window.Width * screen.Scaling - screen.WorkingArea.Right) < 1);
            var pointer = new Pointer(88, PointerType.Mouse, true);
            window.BeginPanelMove(new PointerPressedEventArgs(window, pointer, window, new Point(20, 15), 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            window.ContinuePanelMove(new PointerEventArgs(InputElement.PointerMovedEvent, window, pointer, window, new Point(20, 45), 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            check("从吸附状态拖走会恢复原高度", !window.IsRightSnapped && window.Height == height);
            window.CancelPanelMove();
        }
    }

    private sealed class ArcLayerSurface : Control
    {
        public ArcStroke[] Strokes = Array.Empty<ArcStroke>();
        public double Dpi = 1;
        public override void Render(DrawingContext context) => context.Custom(new ArcLayerDrawing(Strokes, new Rect(0, 0, 120, 120), Dpi));
    }
    private static RenderTargetBitmap RenderArcs(ArcStroke[] strokes, double dpi = 1)
    {
        var control = new ArcLayerSurface { Strokes = strokes, Dpi = dpi };
        control.Measure(new Size(120, 120)); control.Arrange(new Rect(0, 0, 120, 120));
        var image = new RenderTargetBitmap(new PixelSize((int)(120 * dpi), (int)(120 * dpi)), new Vector(96 * dpi, 96 * dpi));
        image.Render(control); return image;
    }
    private static void CheckArcLayers(Action<string, bool> check)
    {
        Color color = Color.FromArgb(102, 20, 200, 180);
        ArcStroke Stroke(double from, double to) => new(new[] { (new Point(60, from), color), (new Point(60, to), color) }, 8, true, true);
        var full = Stroke(10, 110);
        using var single = RenderArcs(new[] { full });
        using var duplicate = RenderArcs(new[] { full, full, full });
        check("同色Arc重复覆盖逐像素一致，不累积颜色或透明度", Pixels(single).SequenceEqual(Pixels(duplicate)));
        using var joined = RenderArcs(new[] { Stroke(10, 60), Stroke(60, 110) });
        byte[] pixels = Pixels(joined);
        check("相邻Arc端帽接缝与弧身透明度一致", Math.Abs(pixels[(60 * 120 + 60) * 4 + 3] - 102) <= 1 &&
            Math.Abs(pixels[(40 * 120 + 60) * 4 + 3] - pixels[(60 * 120 + 60) * 4 + 3]) <= 1);
        using var gradient = RenderArcs(new[] { new ArcStroke(new[] {
            (new Point(60, 10), Color.FromArgb(64, 20, 200, 180)),
            (new Point(60, 110), Color.FromArgb(240, 20, 200, 180)) }, 8, true, true) });
        pixels = Pixels(gradient);
        check("分层合成仍保留逐点高度透明度", pixels[(30 * 120 + 60) * 4 + 3] < pixels[(90 * 120 + 60) * 4 + 3]);
        using var highDpi = RenderArcs(new[] { full }, 2);
        using var repeatedDpi = RenderArcs(new[] { full, full }, 2);
        check("高DPI同色重叠也不会加深", Pixels(highDpi).SequenceEqual(Pixels(repeatedDpi)));
        var dense = Enumerable.Range(0, 250).Select(i => new ArcStroke(new[] {
            (new Point(5, 5 + i % 10), color), (new Point(115, 110 - i % 10), color) }, 6.7, true, true)).ToArray();
        var watch = Stopwatch.StartNew();
        using var denseImage = RenderArcs(dense, 2);
        Console.WriteLine($"INFO  250条交叉Arc覆盖层高DPI首次绘制 {watch.Elapsed.TotalMilliseconds:0.0} ms（分块缓存前）");
        joined.Save(Path.Combine(AppContext.BaseDirectory, "arc-seam-check.png"));
    }
    private static byte[] Pixels(Bitmap bitmap)
    {
        int stride = bitmap.PixelSize.Width * 4;
        byte[] result = new byte[stride * bitmap.PixelSize.Height];
        IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(result.Length);
        try
        {
            bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), buffer, result.Length, stride);
            System.Runtime.InteropServices.Marshal.Copy(buffer, result, 0, result.Length);
            return result;
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
    }

    private sealed class NavigationBridge : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly string _png, _tapPng, _holdPng;
        private TcpClient? _client;
        public string ChartId = "overview-1", SkinVersion = "skin-1";
        public long Revision = 1;
        public volatile bool Loaded = true;
        public volatile bool Unsupported;
        public volatile bool ExpectingDisconnect;
        public volatile bool Extended;
        public volatile bool ReloadDuringSnapshot;
        public volatile int Timing = 12000;
        public volatile bool Playing;
        public double Speed = 1;
        public volatile int NoteVelocity = 30;
        public string ScrollGroup = "default";
        public int StateReads, SnapshotReads, AssetReads, SeekReads;
        public volatile int SeekDelay;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        private static string SolidPng(byte red, byte green, byte blue)
        {
            using var image = new WriteableBitmap(new PixelSize(32, 32), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            using (ILockedFramebuffer frame = image.Lock())
            {
                byte[] bytes = new byte[frame.RowBytes * frame.Size.Height];
                for (int i = 0; i < bytes.Length; i += 4)
                { bytes[i] = red; bytes[i + 1] = green; bytes[i + 2] = blue; bytes[i + 3] = 255; }
                System.Runtime.InteropServices.Marshal.Copy(bytes, 0, frame.Address, bytes.Length);
            }
            using var output = new MemoryStream(); image.Save(output); return Convert.ToBase64String(output.ToArray());
        }
        public NavigationBridge()
        {
            _png = SolidPng(135, 120, 195); _tapPng = SolidPng(245, 245, 245); _holdPng = SolidPng(10, 250, 10);
            _listener.Start(); _loop = Task.Run(Serve);
        }
        private async Task Serve()
        {
            try
            {
                _client = await _listener.AcceptTcpClientAsync(_stop.Token);
                using var reader = new StreamReader(_client.GetStream(), Encoding.UTF8);
                using var writer = new StreamWriter(_client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
                while (!_stop.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(_stop.Token); if (line == null) break;
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement request = doc.RootElement;
                    string method = request.GetProperty("Method").GetString()!;
                    if (Unsupported && method.StartsWith("navigation."))
                    {
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new { Id = request.GetProperty("Id").GetInt64(),
                            Ok = false, Error = "unknown method: " + method }, Wire.Options));
                        continue;
                    }
                    object result;
                    switch (method)
                    {
                        case "chart.info": result = new AffChartInfo { ChartId = ChartId, Revision = Revision }; break;
                        case "selection.get": result = new SelectionSnapshot { ChartId = ChartId, Revision = Revision }; break;
                        case "navigation.state":
                            Interlocked.Increment(ref StateReads);
                            result = new NavigationState { ChartId = ChartId, Revision = Revision, ChartLoaded = Loaded,
                                Timing = Timing, Playing = Playing, Speed = Speed, Length = 30000,
                                NoteVelocity = NoteVelocity, BaseBpm = 100, ScrollGroup = ScrollGroup,
                                VisibleFrom = Timing - 1000, VisibleTo = Timing + 100000 / (NoteVelocity / 3 * 2.65 / 100 * 180) };
                            break;
                        case "navigation.velocity":
                            NoteVelocity = request.GetProperty("Params").GetProperty("NoteVelocity").GetInt32();
                            result = new NavigationState { ChartId = ChartId, NoteVelocity = NoteVelocity };
                            break;
                        case "navigation.seek":
                            Interlocked.Increment(ref SeekReads);
                            if (SeekDelay > 0) await Task.Delay(SeekDelay, _stop.Token);
                            Timing = request.GetProperty("Params").GetProperty("Timing").GetInt32();
                            result = new NavigationState { ChartId = ChartId, Timing = Timing };
                            break;
                        case "navigation.snapshot":
                            Interlocked.Increment(ref SnapshotReads);
                            if (ReloadDuringSnapshot) { ReloadDuringSnapshot = false; ChartId = "overview-raced"; }
                            var notes = new List<NavigationNote>();
                            for (int i = 0; i < 40; i++) notes.Add(new NavigationNote { Id = i, Timing = i * 750, EndTiming = i * 750, Track = i % 4 + 1 });
                            notes.Add(new NavigationNote { Id = 83, Kind = "hold", Timing = 13800, EndTiming = 14200, Track = 1 });
                            notes.Add(new NavigationNote { Id = 80, Kind = "hold", Timing = 8000, EndTiming = 14000, Track = 2 });
                            notes.Add(new NavigationNote { Id = 81, Kind = "arc", Timing = 0, EndTiming = 30000, XStart = 0, XEnd = 1,
                                YStart = 0, YEnd = 1, CurveType = "siso", Color = 0, ArcTaps = new() { 9000, 12000, 17000 } });
                            notes.Add(new NavigationNote { Id = 82, Kind = "arc", Timing = 0, EndTiming = 30000, XStart = 1, XEnd = 0,
                                YStart = 1, YEnd = 0, CurveType = "sosi", Color = 1 });
                            result = new NavigationSnapshot { LayoutVersion = 4, ScrollGroup = ScrollGroup, ChartId = ChartId, Revision = Revision, Length = 30000, Notes = notes,
                                Combos = notes.Where(n => n.Kind == "tap").Select(n => new NavigationComboSpan {
                                    Start = n.Timing + 25, End = n.Timing + 25, Count = 1 }).Concat(new[] {
                                        new NavigationComboSpan { Start = 0, End = 30000, Count = 60 } }).ToList(),
                                Widenings = Extended ? new() {
                                    new NavigationWidening { Timing = 8000, Duration = 1000, Enable = true },
                                    new NavigationWidening { Timing = 20000, Duration = 1000, Enable = false } } : new(),
                                Timings = new() { new NavigationTiming { Timing = 0, Bpm = 180 } } };
                            break;
                        case "navigation.skin":
                            bool known = request.GetProperty("Params").GetProperty("Version").GetString() == SkinVersion;
                            result = new NavigationSkin { Version = SkinVersion, Assets = known ? new() : new() { "track", "tap", "hold", "arctap" },
                                Widths = new() { ["tap"] = 0.4446, ["hold"] = 0.4446, ["arctap"] = 0.525 } };
                            break;
                        case "navigation.asset":
                            Interlocked.Increment(ref AssetReads);
                            string assetName = request.GetProperty("Params").GetProperty("Name").GetString()!;
                            result = new NavigationAsset { Version = SkinVersion, Name = assetName, Png = assetName == "tap" ? _tapPng : assetName == "hold" ? _holdPng : _png };
                            break;
                        default: throw new InvalidOperationException(method);
                    }
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { Id = request.GetProperty("Id").GetInt64(), Ok = true, Result = result }, Wire.Options));
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) when (_stop.IsCancellationRequested) { }
            // Windows 在主动断开时可能以连接中止或重置结束挂起的读取。
            catch (IOException ex) when (ExpectingDisconnect && ex.InnerException is SocketException
                { SocketErrorCode: SocketError.ConnectionAborted or SocketError.ConnectionReset }) { }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { }
        }
        public void Dispose()
        {
            _stop.Cancel(); _client?.Dispose(); _listener.Stop(); _loop.GetAwaiter().GetResult(); _stop.Dispose();
        }
    }
}
