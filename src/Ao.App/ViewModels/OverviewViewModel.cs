using System.Diagnostics;
using Ao.Bridge;
using Ao.Bridge.V6;
using Ao.App.Library;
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
    private Exception? _statusError;
    private string _statusKey = "Workspace.Disconnected";

    internal void RefreshLanguage() => OnPropertyChanged(nameof(Status));
    private long _stateStamp;
    private double _height = 650, _referenceHeight = 650, _viewZoom = 1, _viewTo, _lastPosition, _lastScale;
    private OverviewScene? _viewScene;
    private bool _viewReady, _panningView, _heightMeasured;
    private volatile bool _dragging, _seeking;
    private double? _previewTime;
    private int? _pendingSeek, _pendingVelocity, _velocityPreview;
    private long _intentVersion, _ackVersion;
    private int _chartGeneration;
    internal (int From, int To)? TimeRange { get; private set; }
    internal IReadOnlyList<BeatlineMarkerDto> Grid { get; private set; } = Array.Empty<BeatlineMarkerDto>();
    internal event Action<string>? OperationFailed;
    internal event Action<PreviewSource>? PreviewRequested;

    internal async Task RequestPreviewAsync(string chartId, (int From, int To) range)
    {
        var chart = _session.CurrentChart;
        if (chart == null || chart.ChartId != chartId || State?.ChartId != chartId || _disposed) return;
        try
        {
            var info = await _session.RefreshProjectAsync(chart.Ended);
            if (info is not { ChartLoaded: true, Loading: false, AffPath: { } file } ||
                info.ChartId != chartId || chart != _session.CurrentChart || State?.ChartId != chartId ||
                Path.GetDirectoryName(file) is not { } folder || _disposed) return;
            bool independent = info.SeparateAudio ?? new[] { "ogg", "wav", "mp3" }
                .Any(ext => File.Exists(Path.Combine(folder, $"{info.Difficulty}.{ext}")));
            if (independent)
                throw new InvalidOperationException(Loc.Get("Overview.ThisDifficultyHasSeparateAudioSelect"));
            var selection = PreviewRange.FromChart(range.From, range.To, info.AudioOffset, info.ChartLength);
            int[] beats = Scene?.Snapshot.Revision == info.Revision
                ? Grid.Select(t => (long)t.Timing + info.AudioOffset).Where(t => t >= 0 && t <= info.ChartLength)
                    .Select(t => (int)t).ToArray() : [];
            PreviewRequested?.Invoke(new(folder, chartId, info.Difficulty, selection, beats, State.Playing));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_disposed) OperationFailed?.Invoke(Loc.Format("Overview.CannotSetThePreviewRange", BridgeText.Describe(ex))); }
    }
    internal Task? PendingRangeSelection { get; private set; }

    internal void SetTimeRange(int from, int to)
    {
        TimeRange = from == to ? null : (Math.Min(from, to), Math.Max(from, to));
        Changed?.Invoke();
    }

    internal async Task SelectRangeAsync(OverviewScene source, int from, int to, bool append)
    {
        if (Scene != source || from >= to || _disposed) return;
        try
        {
            var snapshot = source.Snapshot;
            PendingRangeSelection = _session.SelectRangeAsync(snapshot.ChartId, snapshot.Revision, from, to, append,
                _session.CurrentChart?.Ended ?? CancellationToken.None);
            await PendingRangeSelection;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            string message = Loc.Get("Overview.RangeSelectionFailed") + BridgeText.Describe(ex);
            if (!_disposed && Scene?.Snapshot.ChartId == source.Snapshot.ChartId) OperationFailed?.Invoke(message);
        }
    }

    internal void ResetChart()
    {
        Interlocked.Increment(ref _chartGeneration);
        Interlocked.Increment(ref _intentVersion);
        _pendingSeek = _pendingVelocity = _velocityPreview = null;
        _previewTime = null;
        _viewReady = _panningView = _dragging = false;
        _viewScene = null;
        _viewZoom = 1;
        TimeRange = null;
        Grid = Array.Empty<BeatlineMarkerDto>();
        Scene = null;
        State = null;
        SetStatus(!_session.IsConnected ? "Workspace.Disconnected" : _session.IsLoading ? "Workspace.Loading" : "Overview.NoChartOpen");
        Changed?.Invoke();
    }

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
            if (value == null || _scene?.Snapshot.ChartId != value.Snapshot.ChartId) TimeRange = null;
            if (value == null) Grid = Array.Empty<BeatlineMarkerDto>();
            _scene = value;
            OpenFullChartCommand.RaiseCanExecuteChanged();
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
    public string Status => Loc.Get(_statusKey) + (_statusError == null ? "" : BridgeText.Describe(_statusError));

    private void SetStatus(string key, Exception? error = null)
    {
        if (key == _statusKey && error == _statusError) return;
        _statusKey = key;
        _statusError = error;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(HasStatus));
    }

    /// <summary>是否有状态提示。</summary>
    public bool HasStatus => !string.IsNullOrEmpty(Status);
    /// <summary>是否仍在拖动或等待导航请求完成。</summary>
    public bool IsNavigating => _dragging || _seekTask != null || _pendingSeek != null || _pendingVelocity != null;
    /// <summary>根据播放状态外推最多 120ms，拖动时使用最新预览。</summary>
    public double CurrentTime => _previewTime ?? (State?.Timing ?? 0) + (State?.Playing == true
        ? Math.Min(120, Stopwatch.GetElapsedTime(_stateStamp).TotalMilliseconds) * State.Speed : 0);
    /// <summary>导航显示或状态变化，已派发至 UI 线程。</summary>
    public event Action? Changed;
    /// <summary>请求在工作区中打开只读的完整谱面。</summary>
    public event Action? FullChartRequested;
    /// <summary>从导览右上角展开全谱。</summary>
    public RelayCommand OpenFullChartCommand { get; }
    /// <summary>创建导航订阅与卷轴状态。</summary>
    public OverviewViewModel(ArcadeSession session)
    {
        _session = session;
        OpenFullChartCommand = new RelayCommand(() => FullChartRequested?.Invoke(), () => Scene != null);
    }
    /// <summary>调整音符密度并同步 A+ 流速，不缩放轨宽、贴图或滑块。</summary>
    public void Zoom(double factor)
    {
        if (Scene == null || State == null || !_session.CanEdit || State.ChartId != _session.CurrentChart?.ChartId ||
            !double.IsFinite(factor) || factor <= 0) return;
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
        if (Scene == null || State == null || !_session.CanEdit || State.ChartId != _session.CurrentChart?.ChartId) return;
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
        catch (Exception ex) { _pendingSeek = _pendingVelocity = _velocityPreview = null; _previewTime = null; SetStatus("Overview.OverviewActionFailed", ex); }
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
        double gridDensity = 0;
        int gridLength = 0;
        (int Timing, double Bpm)[] gridTimings = [];
        int generation = Volatile.Read(ref _chartGeneration);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int current = Volatile.Read(ref _chartGeneration);
                if (current != generation)
                {
                    generation = current;
                    chartId = ""; revision = -1;
                }
                ChartSession? chart = _session.CurrentChart;
                bool StillCurrent() => current == Volatile.Read(ref _chartGeneration) && chart == _session.CurrentChart;
                if (!_session.IsConnected || _session.IsLoading)
                {
                    chartId = ""; revision = -1;
                    if (!_session.IsConnected) skinVersion = "";
                    Publish(ct, () =>
                    {
                        if (!StillCurrent()) return;
                        Scene = null; State = null; SetStatus(_session.IsLoading ? "Workspace.Loading" : "Workspace.Disconnected");
                    });
                    await Task.Delay(250, ct);
                    continue;
                }
                try
                {
                    long intentAtRequest = Interlocked.Read(ref _intentVersion), ackAtRequest = Interlocked.Read(ref _ackVersion);
                    bool seekAtRequest = _seeking;
                    NavigationState state = await _session.ReadNavigationAsync<NavigationState>("navigation.state", null, ct);
                    if (!StillCurrent()) continue;
                    if (state.ChartLoaded && chart?.ChartId != state.ChartId)
                    {
                        await _session.RefreshSelectionAsync(ct);
                        await Task.Delay(33, ct);
                        continue;
                    }
                    if (state.NoteVelocity <= 0) throw new BridgeException(BridgeErrorCode.ProtocolMismatch);
                    Publish(ct, () =>
                    {
                        if (!StillCurrent()) return;
                        if (State?.ChartId != state.ChartId || !state.ChartLoaded)
                        {
                            Scene = null; _viewReady = false; _viewZoom = 1; _panningView = false; _referenceHeight = _height;
                            _pendingSeek = _pendingVelocity = _velocityPreview = null; _previewTime = null; _dragging = false;
                        }
                        if (!_dragging && !_seeking && !seekAtRequest && intentAtRequest == Interlocked.Read(ref _intentVersion) &&
                            ackAtRequest == Interlocked.Read(ref _ackVersion)) { _previewTime = null; _velocityPreview = null; }
                        if (State?.BeatlineDensity != state.BeatlineDensity || State?.ScrollGroup != state.ScrollGroup)
                            Grid = Array.Empty<BeatlineMarkerDto>();
                        State = state; _stateStamp = Stopwatch.GetTimestamp();
                        GeometryChanged();
                        SetStatus(state.ChartLoaded ? "" : "Overview.NoChartOpen");
                    });
                    long now = Environment.TickCount64;
                    if (!state.ChartLoaded) { chartId = ""; revision = -1; }
                    if (state.ChartLoaded && (chartId != state.ChartId || scrollGroup != state.ScrollGroup || (revision != state.Revision && now >= nextSnapshot)))
                    {
                        NavigationSnapshot snapshot = await _session.ReadNavigationAsync<NavigationSnapshot>("navigation.snapshot", null, ct);
                        if (!StillCurrent()) continue;
                        if (snapshot.LayoutVersion < 4) throw new BridgeException(BridgeErrorCode.ProtocolMismatch);
                        if (snapshot.ChartId != state.ChartId || snapshot.ScrollGroup != state.ScrollGroup) { chartId = ""; revision = -1; continue; }
                        OverviewScene scene = new(snapshot);
                        var timings = (snapshot.ScrollTimings.Count > 0 ? snapshot.ScrollTimings : snapshot.Timings)
                            .Select(t => (t.Timing, t.Bpm)).ToArray();
                        // 增删音符不会改变节拍位置。只在谱面、时间组、曲长、BPM 或细分改变时重取网格。
                        bool reuseGrid = chartId == snapshot.ChartId && scrollGroup == snapshot.ScrollGroup &&
                            gridLength == snapshot.Length && gridTimings.SequenceEqual(timings);
                        gridTimings = timings;
                        gridLength = snapshot.Length;
                        chartId = snapshot.ChartId; revision = snapshot.Revision; scrollGroup = snapshot.ScrollGroup;
                        if (!reuseGrid) gridDensity = 0;
                        nextSnapshot = Environment.TickCount64 + 150;
                        Publish(ct, () =>
                        {
                            if (!StillCurrent() || State?.ChartId != scene.Snapshot.ChartId || State.ScrollGroup != scene.Snapshot.ScrollGroup) return;
                            if (!reuseGrid) Grid = Array.Empty<BeatlineMarkerDto>();
                            Scene = scene;
                        });
                    }
                    if (gridDensity != state.BeatlineDensity) gridDensity = 0;
                    // 直接使用宿主的网格取整规则。悬停、缩放和拖动均只查本地有序数组。
                    if (state.ChartLoaded && state.BeatlineDensity > 0 && gridDensity != state.BeatlineDensity && revision == state.Revision)
                    {
                        var grid = await _session.ReadNavigationAsync<BeatlineResult>("grid.beatlines",
                            new { state.ChartId, Current = true }, ct);
                        if (!StillCurrent()) continue;
                        if (grid.ChartId == chartId && grid.Revision == revision && grid.ScrollGroup == scrollGroup &&
                            Math.Abs(grid.Density - state.BeatlineDensity) < 0.0001)
                        {
                            gridDensity = state.BeatlineDensity;
                            Publish(ct, () =>
                            {
                                if (StillCurrent() && Scene?.Snapshot.ChartId == grid.ChartId &&
                                    Scene.Snapshot.Revision == grid.Revision && Scene.Snapshot.ScrollGroup == grid.ScrollGroup)
                                    Grid = grid.Markers;
                            });
                        }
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
                                    if (asset.Version != skin.Version) throw new BridgeException(BridgeErrorCode.SkinChanged);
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
                    if (!StillCurrent()) continue;
                    Publish(ct, () => { if (StillCurrent()) { State = null; Scene = null; SetStatus("Overview.OverviewSyncFailed", ex); } });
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
