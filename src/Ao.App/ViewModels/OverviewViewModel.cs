using System.Diagnostics;
using Ao.Bridge;
using Ao.Bridge.V5;
using Ao.Core.Navigation;
using Ao.Core.Session;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Ao.App.ViewModels;

/// <summary>导航订阅与合并时间轴定位。没有可见视图时取消请求；换谱和重连均抛弃旧快照。</summary>
public sealed class OverviewViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private readonly ArcadeSession _session;
    private CancellationTokenSource? _subscription;
    private Task _polling = Task.CompletedTask;
    private bool _disposed;
    private int _readers;
    private string _status = "未连接";
    private long _stateStamp;
    private double _height = 650, _referenceHeight = 650, _viewZoom = 1, _viewTo, _lastPosition, _lastScale;
    private OverviewScene? _viewScene;
    private bool _viewReady, _panningView, _heightMeasured;
    private volatile bool _dragging, _seeking;
    private double? _previewTime;
    private int? _pendingSeek, _pendingVelocity, _velocityPreview;
    private long _intentVersion, _ackVersion;
    private Task? _seekTask;
    private OverviewScene? _scene;
    private Dictionary<string, string> _navigation = NavigationShortcutCatalog.Normalize(null);
    /// <summary>应用已保存的导航绑定，不改变当前谱面或视图。</summary>
    public void ConfigureNavigation(IReadOnlyDictionary<string, string>? bindings) => _navigation = NavigationShortcutCatalog.Normalize(bindings);
    /// <summary>匹配导航范围内的鼠标组合。</summary>
    public bool MatchesNavigation(string action, NavigationInput input, NavigationModifiers modifiers)
        => _navigation.TryGetValue(action, out var text) && NavigationGesture.TryParse(text, out var gesture) &&
            gesture.Input != NavigationInput.None && gesture.Input == input && gesture.Modifiers == modifiers;
    /// <summary>最近一次完整同步得到的导航场景。</summary>
    public OverviewScene? Scene
    {
        get => _scene;
        private set
        {
            if (_scene == value) return;
            _scene = value;
            OnPropertyChanged(nameof(Scene)); OnPropertyChanged(nameof(ContentWidth)); OnPropertyChanged(nameof(PanelWidth));
        }
    }
    /// <summary>横向始终采用原生比例，纵向观察倍率与流速均不改变画布宽度。</summary>
    public double ContentWidth => OverviewLayout.ContentWidth(Scene?.HasExtendedLanes == true);
    /// <summary>导航停靠和浮动窗口的固定宽度。</summary>
    public double PanelWidth => OverviewLayout.ContentWidth(Scene?.HasExtendedLanes == true) + 16;
    /// <summary>一维卷轴的纵向观察倍率。</summary>
    public double VisualZoom => _viewZoom;
    /// <summary>当前音符流速设置；30 对应 A+ 的 1.0。</summary>
    public int NoteVelocity => _velocityPreview ?? Math.Clamp(State?.NoteVelocity ?? 30, 30, 195);
    /// <summary>显示 A+ 原生流速值。</summary>
    public string VelocityText => (NoteVelocity / 30.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>滑块的显示高度，仅随观察倍率变化；初始覆盖约 3.5 个前方可视距离。</summary>
    public double ViewportHeight => _referenceHeight / 3.5 * _viewZoom;
    /// <summary>滑块下边缘即判定线，可因独立浏览而位于视图外。</summary>
    public double AnchorBottom { get { double top = WindowTo(); return (top - _lastPosition) * PixelsPerUnit; } }
    /// <summary>每单位 BPM 积分距离的像素数，与 A+ 流速和前方剔除距离匹配。</summary>
    public double PixelsPerUnit => ViewportHeight / Math.Max(1, State?.ForwardDistance ?? 100000) *
        (NoteVelocity / 3 * 2.65) / Math.Max(1, State?.BaseBpm ?? 100);
    /// <summary>整个卷轴窗口的积分距离跨度。</summary>
    public double AxisSpan => _height / PixelsPerUnit;
    /// <summary>当前窗口覆盖的毫秒跨度。</summary>
    public double Span => Scene == null ? 20000 : Scene.ScrollAxis.Timing(WindowTo()) - Scene.ScrollAxis.Timing(WindowTo() - AxisSpan);
    /// <summary>最近收到的轻量播放状态。</summary>
    public NavigationState? State { get; private set; }
    /// <summary>已解码的当前皮肤资源。</summary>
    public OverviewSkin? Skin { get; private set; }
    /// <summary>需要展示的连接或同步状态。</summary>
    public string Status { get => _status; private set { if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); } }
    /// <summary>是否需要显示状态提示。</summary>
    public bool HasStatus => !string.IsNullOrEmpty(Status);
    /// <summary>是否仍在拖动或等待导航请求完成。</summary>
    public bool IsNavigating => _dragging || _seekTask != null || _pendingSeek != null || _pendingVelocity != null;
    /// <summary>根据播放状态外推最多 120ms，拖动时使用最新预览。</summary>
    public double CurrentTime => _previewTime ?? (State?.Timing ?? 0) + (State?.Playing == true
        ? Math.Min(120, Stopwatch.GetElapsedTime(_stateStamp).TotalMilliseconds) * State.Speed : 0);
    /// <summary>导航显示或状态变化，已派发至 UI 线程。</summary>
    public event Action? Changed;
    /// <summary>创建导航订阅与卷轴状态。</summary>
    public OverviewViewModel(ArcadeSession session) => _session = session;
    /// <summary>调整音符密度并同步 A+ 流速，不缩放轨宽、贴图或滑块。</summary>
    public void Zoom(double factor)
    {
        if (Scene == null || State == null || !_session.IsConnected || !double.IsFinite(factor) || factor <= 0) return;
        int target = (int)Math.Clamp(Math.Round(NoteVelocity / factor / 3) * 3, 30, 195);
        if (target == NoteVelocity) return;
        _pendingVelocity = target; _velocityPreview = target; Interlocked.Increment(ref _intentVersion);
        GeometryChanged();
        if (_seekTask == null) _seekTask = SeekLoopAsync();
    }
    /// <summary>以毫秒定位 A+；卷轴在固定滑块下方滚动。</summary>
    public void Browse(double delta) => QueueSeek(CurrentTime + delta);
    /// <summary>滚轮移动固定像素距离，经过变速点时仍保持连续。</summary>
    public void ScrollByPixels(double pixels)
    {
        if (Scene != null) QueueSeek(Scene.ScrollAxis.Timing(Scene.ScrollAxis.Position(CurrentTime) + pixels / PixelsPerUnit));
    }
    private void GeometryChanged()
    {
        OnPropertyChanged(nameof(VelocityText)); OnPropertyChanged(nameof(ContentWidth));
        OnPropertyChanged(nameof(PanelWidth)); Changed?.Invoke();
    }
    /// <summary>首次测量校准默认比例；之后调整窗口只改变可观察范围。</summary>
    public void SetHeight(double height)
    {
        if (height > 0 && !_heightMeasured) { _referenceHeight = height; _heightMeasured = true; }
        if (height <= 0 || Math.Abs(_height - height) < 0.01) return;
        WindowTo(); _height = height; WindowTo();
    }
    /// <summary>只改变观察比例，以鼠标所在的谱面位置为缩放中心。</summary>
    public void ZoomView(double factor, double mouseY)
    {
        if (Scene == null || !double.IsFinite(factor) || factor <= 0) return;
        double point = WindowTo() - mouseY / PixelsPerUnit;
        _viewZoom = Math.Clamp(_viewZoom / factor, 0.025, 4);
        _lastScale = PixelsPerUnit; _viewTo = point + mouseY / PixelsPerUnit;
        _lastPosition = Scene.ScrollAxis.Position(CurrentTime);
        GeometryChanged();
    }
    /// <summary>当前时间至前方可视距离；实际范围不受视图缩放影响。</summary>
    public (double From, double To) VisibleRange => (CurrentTime,
        Scene?.ScrollAxis.Timing((Scene?.ScrollAxis.Position(CurrentTime) ?? 0) + ViewportHeight / PixelsPerUnit) ?? CurrentTime);
    /// <summary>视图上边界，独立于滑块位置。播放与Shift滚轮保持当前相对偏移。</summary>
    public double WindowTo()
    {
        double position = Scene?.ScrollAxis.Position(CurrentTime) ?? 0, scale = PixelsPerUnit;
        if (!_viewReady) { _viewTo = position + _height * 0.72 / scale; _viewReady = true; }
        else if (_viewScene != Scene || _lastScale != scale)
            _viewTo = position + (_viewTo - _lastPosition) * _lastScale / scale;
        else if (!_dragging && !_panningView) _viewTo += position - _lastPosition;
        _lastScale = scale; _lastPosition = position; _viewScene = Scene;
        return _viewTo;
    }
    /// <summary>开始独立拖动视图，不移动谱面时间。</summary>
    public void BeginViewDrag() { WindowTo(); _panningView = true; }
    /// <summary>结束视图拖动，保留任意视图偏移，不强制找回滑块。</summary>
    public void EndViewDrag() { WindowTo(); _panningView = false; Changed?.Invoke(); }
    /// <summary>按像素拖动视图，轨道与可视区域在谱面中的位置不变。</summary>
    public void PanViewByPixels(double pixels)
    {
        _viewTo = WindowTo() + pixels / PixelsPerUnit;
        Changed?.Invoke();
    }
    /// <summary>双击后开始拖动滑块；轨道视图保持原位。</summary>
    public void BeginDrag() { WindowTo(); _dragging = true; }
    /// <summary>滑块松开后保留新位置，后续播放继续沿用当前视图偏移。</summary>
    public void EndDrag() { WindowTo(); _dragging = false; Changed?.Invoke(); }
    /// <summary>双击滑块拖到边缘时，平移当前视图。</summary>
    public void Pan(double distance) { _viewTo = WindowTo() + distance; Changed?.Invoke(); }
    /// <summary>滚动条最高端对应的视图上边界，包含谱尾留白。</summary>
    private double ScrollTop => Math.Max(ScrollBottom, (Scene?.ScrollAxis.Position(Scene.MaxTime) ?? 0) + AxisSpan * 0.28);
    private double ScrollBottom => (Scene?.ScrollAxis.Position(Scene.MinTime) ?? 0) + AxisSpan * 0.72;
    /// <summary>右侧滚动条的范围，包含谱首与谱尾留白。</summary>
    public double ScrollMaximum => Math.Max(0, ScrollTop - ScrollBottom);
    /// <summary>右侧滚动条中小滑块所代表的观察范围。</summary>
    public double ScrollViewport => AxisSpan;
    /// <summary>从谱尾向谱首递增的观察位置，独立于A+当前时间。</summary>
    public double ScrollValue => Math.Clamp(ScrollTop - WindowTo(), 0, ScrollMaximum);
    /// <summary>拖动全谱滚动条，仅移动视图，不向A+发送定位。</summary>
    public void SetScrollValue(double value)
    {
        WindowTo(); _viewTo = ScrollTop - Math.Clamp(value, 0, ScrollMaximum); Changed?.Invoke();
    }
    /// <summary>合并定位请求，不阻塞鼠标事件或写入撤销栈。</summary>
    public void QueueSeek(double timing)
    {
        if (Scene == null || State == null || !_session.IsConnected) return;
        double max = State.Length > 0 ? State.Length : Scene.MaxTime;
        int target = (int)Math.Round(Math.Clamp(timing, Scene.MinTime, Math.Max(Scene.MinTime, max)));
        _pendingSeek = target; _previewTime = target; Interlocked.Increment(ref _intentVersion);
        Changed?.Invoke();
        if (_seekTask == null) _seekTask = SeekLoopAsync();
    }
    private async Task SeekLoopAsync()
    {
        var ct = _subscription?.Token ?? CancellationToken.None;
        await Task.Yield();
        _seeking = true;
        try
        {
            while ((_pendingSeek != null || _pendingVelocity != null) && !ct.IsCancellationRequested)
            {
                string chart = State?.ChartId ?? "";
                long version = Interlocked.Read(ref _intentVersion);
                if (_pendingVelocity is int velocity)
                {
                    _pendingVelocity = null;
                    var result = await _session.SetNavigationVelocityAsync(chart, velocity, ct);
                    if (ct.IsCancellationRequested) break;
                    Interlocked.Increment(ref _ackVersion);
                    if (State?.ChartId == chart && version == Interlocked.Read(ref _intentVersion)) _velocityPreview = result.NoteVelocity;
                }
                else if (_pendingSeek is int timing)
                {
                    _pendingSeek = null;
                    var result = await _session.SeekNavigationAsync(chart, timing, ct);
                    if (ct.IsCancellationRequested) break;
                    Interlocked.Increment(ref _ackVersion);
                    if (State?.ChartId == chart && version == Interlocked.Read(ref _intentVersion)) _previewTime = result.Timing;
                }
                if (_pendingSeek != null || _pendingVelocity != null) await Task.Delay(30, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _pendingSeek = _pendingVelocity = _velocityPreview = null; _previewTime = null; Status = "导航操作失败：" + ex.Message; }
        finally { _seeking = false; _seekTask = null; Changed?.Invoke(); }
    }

    /// <summary>增加可见视图引用；首个视图启动导航订阅。</summary>
    public void Attach()
    {
        if (_disposed || ++_readers != 1) return;
        _subscription = new CancellationTokenSource();
        CancellationToken token = _subscription.Token;
        var polling = Task.Run(() => PollAsync(token));
        // 停靠与浮动切换时，前一个视图的轮询可能还在取消。
        _polling = _polling.IsCompletedSuccessfully ? polling : Task.WhenAll(_polling, polling);
    }
    /// <summary>移除可见视图引用；最后一个视图停止导航订阅。</summary>
    public void Detach()
    {
        if (_readers == 0 || --_readers != 0) return;
        _subscription?.Cancel();
        _pendingSeek = _pendingVelocity = _velocityPreview = null; _previewTime = null; _dragging = false;
        _panningView = false;
        _subscription?.Dispose();
        _subscription = null;
    }
    private void Publish(CancellationToken ct, Action action)
        => Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested) { action(); Changed?.Invoke(); } });

    private async Task PollAsync(CancellationToken ct)
    {
        string chartId = "", skinVersion = "", scrollGroup = "";
        long revision = -1;
        long nextSkin = 0, nextSnapshot = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!_session.IsConnected)
                {
                    chartId = ""; revision = -1; skinVersion = "";
                    Publish(ct, () => { Scene = null; State = null; Status = "未连接"; });
                    await Task.Delay(250, ct);
                    continue;
                }
                try
                {
                    long intentAtRequest = Interlocked.Read(ref _intentVersion), ackAtRequest = Interlocked.Read(ref _ackVersion);
                    bool seekAtRequest = _seeking;
                    NavigationState state = await _session.ReadNavigationAsync<NavigationState>("navigation.state", null, ct);
                    if (state.NoteVelocity <= 0) throw new BridgeException("请更新桥接补丁并重启 A+（需要导航布局版本 4）");
                    Publish(ct, () =>
                    {
                        if (State?.ChartId != state.ChartId || !state.ChartLoaded)
                        {
                            Scene = null; _viewReady = false; _viewZoom = 1; _panningView = false; _referenceHeight = _height;
                            _pendingSeek = _pendingVelocity = _velocityPreview = null; _previewTime = null; _dragging = false;
                        }
                        if (!_dragging && !_seeking && !seekAtRequest && intentAtRequest == Interlocked.Read(ref _intentVersion) &&
                            ackAtRequest == Interlocked.Read(ref _ackVersion)) { _previewTime = null; _velocityPreview = null; }
                        State = state; _stateStamp = Stopwatch.GetTimestamp();
                        GeometryChanged();
                        Status = state.ChartLoaded ? "" : "未打开谱面";
                    });
                    long now = Environment.TickCount64;
                    if (!state.ChartLoaded) { chartId = ""; revision = -1; }
                    if (state.ChartLoaded && (chartId != state.ChartId || scrollGroup != state.ScrollGroup || (revision != state.Revision && now >= nextSnapshot)))
                    {
                        NavigationSnapshot snapshot = await _session.ReadNavigationAsync<NavigationSnapshot>("navigation.snapshot", null, ct);
                        if (snapshot.LayoutVersion < 4) throw new BridgeException("请更新桥接补丁并重启 A+（需要导航布局版本 4）");
                        if (snapshot.ChartId != state.ChartId || snapshot.ScrollGroup != state.ScrollGroup) { chartId = ""; revision = -1; continue; }
                        OverviewScene scene = new(snapshot);
                        chartId = snapshot.ChartId; revision = snapshot.Revision; scrollGroup = snapshot.ScrollGroup;
                        nextSnapshot = Environment.TickCount64 + 150;
                        Publish(ct, () => { if (State?.ChartId == scene.Snapshot.ChartId && State.ScrollGroup == scene.Snapshot.ScrollGroup) Scene = scene; });
                    }
                    if (now >= nextSkin)
                    {
                        NavigationSkin skin = await _session.ReadNavigationAsync<NavigationSkin>("navigation.skin", new { Version = skinVersion }, ct);
                        if (skin.Version != skinVersion)
                        {
                            var images = new Dictionary<string, Bitmap>();
                            try
                            {
                                foreach (string name in skin.Assets)
                                {
                                    NavigationAsset asset = await _session.ReadNavigationAsync<NavigationAsset>("navigation.asset",
                                        new { Version = skin.Version, Name = name }, ct);
                                    if (asset.Version != skin.Version) throw new BridgeException("skin_changed");
                                    using var stream = new MemoryStream(Convert.FromBase64String(asset.Png));
                                    images[name] = new Bitmap(stream);
                                }
                                var loaded = new OverviewSkin(skin, images);
                                // Ownership transfers only inside the UI callback. A cancelled callback frees the textures.
                                await Dispatcher.UIThread.InvokeAsync(() =>
                                {
                                    if (ct.IsCancellationRequested) { loaded.Dispose(); return; }
                                    Skin?.Dispose(); Skin = loaded; Changed?.Invoke();
                                });
                                images = new();
                                skinVersion = skin.Version;
                            }
                            finally { foreach (Bitmap bitmap in images.Values) bitmap.Dispose(); }
                        }
                        nextSkin = Environment.TickCount64 + 750;
                    }
                    await Task.Delay(33, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    string message = ex.Message.Contains("unknown method", StringComparison.OrdinalIgnoreCase)
                        ? "请更新桥接补丁并重启 A+" : "导航同步失败：" + ex.Message;
                    Publish(ct, () => { State = null; Scene = null; Status = message; });
                    // Force a coherent reload after interruption, while preserving the last successfully decoded skin.
                    chartId = ""; revision = -1;
                    await Task.Delay(1500, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _subscription?.Cancel(); _subscription?.Dispose(); _subscription = null;
        _readers = 0; Skin?.Dispose(); Skin = null;
    }

    /// <summary>退出时等待导航轮询和最后一次定位完成。</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return new ValueTask(Task.WhenAll(_polling, _seekTask ?? Task.CompletedTask));
    }
}

/// <summary>导航使用的不可变皮肤资源及其生命周期。</summary>
public sealed class OverviewSkin : IDisposable
{
    /// <summary>当前皮肤的资源描述和配色。</summary>
    public NavigationSkin Info { get; }
    /// <summary>已解码且可复用的皮肤位图。</summary>
    public IReadOnlyDictionary<string, Bitmap> Images { get; }
    /// <summary>导航使用的不可变皮肤资源及其生命周期。</summary>
    public OverviewSkin(NavigationSkin info, IReadOnlyDictionary<string, Bitmap> images) { Info = info; Images = images; }
    /// <inheritdoc />
    public void Dispose() { foreach (Bitmap bitmap in Images.Values) bitmap.Dispose(); }
}
