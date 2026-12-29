using System.Text.Json;
using Ao.Bridge.V6;
using Ao.Core.Editing;
using Ao.Core.Transforms;
using Ao.Bridge;

namespace Ao.Core.Session;

/// <summary>
/// 与 Arcade-plus 的长期会话：连接、工程信息、选择集、撤销/重做。
/// </summary>
/// <remarks>
/// <para>
/// AO 不读写 aff 文件：所有物件编辑都通过协议交给 A+ 执行，文件由 A+ 自己保存。
/// 断线恢复只读取宿主当前快照与回执。
/// </para>
/// <para>
/// 编辑和选择快照通过信号量串行化，状态变化通过构造时传入的 <c>post</c>
/// 回调派发（通常是 UI 线程调度器）。
/// </para>
/// </remarks>
public sealed partial class ArcadeSession : IAsyncDisposable
{
    private readonly Action<Action> _post;
    private readonly SemaphoreSlim _op = new(1, 1);

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private volatile BridgeClient? _client;
    private BridgeClient? _queuedRefresh;
    private volatile ChartSession? _chart;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private Task? _disposeTask;
    private long _revision = -1;
    private string _chartId = "";

    /// <summary>创建会话。</summary>
    /// <param name="post">
    /// 状态通知的派发方式；界面层通常传入 <c>Dispatcher.UIThread.Post</c>。
    /// 传 <c>null</c> 表示原地执行（便于测试）。
    /// </param>
    public ArcadeSession(Action<Action>? post = null)
    {
        _post = post ?? (action => action());
    }

    /// <summary>当前连接状态。</summary>
    public ConnectionState Connection { get; private set; }

    /// <summary>当前工程与谱面信息。</summary>
    public ProjectState Project { get; private set; } = ProjectState.Empty;

    /// <summary>最近一次选择集。</summary>
    public IReadOnlyList<AffObjectDto> Selection { get; private set; } = Array.Empty<AffObjectDto>();

    /// <summary>当前谱面会话身份；重新载入谱面后变化。</summary>
    public string ChartId => _chartId;

    /// <summary>最近一次读取到的谱面修改版本。</summary>
    public long Revision => Interlocked.Read(ref _revision);

    /// <summary>当前可读取的谱面。断开或切换期间为空。</summary>
    public ChartSession? CurrentChart => _chart;

    /// <summary>等待宿主完成加载。</summary>
    public bool IsLoading { get; private set; }

    /// <summary>只有已同步的当前谱面可编辑。</summary>
    public bool CanEdit => IsConnected && !IsLoading && !IsSynchronizing && _chart != null;

    /// <summary>A+ 当前生效的原生键盘动作。</summary>
    public IReadOnlyList<ShortcutBindingDto>? NativeShortcuts { get; private set; }

    internal ChartSession RequireEditable()
    {
        if (!IsConnected) throw new BridgeException(BridgeErrorCode.NotConnected);
        if (IsSynchronizing) throw new BridgeException(BridgeErrorCode.Synchronizing);
        if (IsLoading) throw new BridgeException(BridgeErrorCode.ChartLoading);
        return _chart ?? throw new BridgeException(BridgeErrorCode.ChartNotLoaded);
    }

    private static BridgeException Changed() => new(BridgeErrorCode.ChartChanged);

    private BridgeClient RequireCurrent(ChartSession chart)
    {
        if (chart != RequireEditable() || chart.Ended.IsCancellationRequested) throw Changed();
        return _client!;
    }

    private void RequireSnapshot(EditSnapshot snapshot)
    {
        RequireCurrent(snapshot.Session);
        if (snapshot.Revision != Revision) throw Changed();
    }

    /// <summary>当前连接是否可用。</summary>
    public bool IsConnected => Connection == ConnectionState.Connected && _client?.IsConnected == true;

    /// <summary>最近一次失败的原因。</summary>
    public Exception? LastError { get; private set; }

    /// <summary>状态（连接、工程、选择）发生变化时触发；已派发到 UI 线程。</summary>
    public event EventHandler? StateChanged;

    /// <summary>诊断日志。</summary>
    public event Action<SessionNotice>? Log;

    /// <summary>A+ 前台按下了某个编辑快捷键；参数为动作标识。可能在桥接线程触发。</summary>
    public event EventHandler<string>? ShortcutInvoked;

    /// <summary>A+ 提交鼠标切点，可能在桥接线程触发。</summary>
    public event EventHandler<PointerSplitRequest>? PointerSplitRequested;
    /// <summary>A+ 鼠标工具切换。</summary>
    public event EventHandler<PointerToolState>? PointerToolChanged;

    /// <summary>切换 A+ 的鼠标工具。</summary>
    public async Task SetPointerToolAsync(PointerToolMode mode, CancellationToken ct)
    {
        if (mode != PointerToolMode.Endpoint)
        {
            await SendChartRequestAsync("pointer.tool", id => new { ChartId = id, Splitting = mode == PointerToolMode.Split }, ct)
                .ConfigureAwait(false);
            return;
        }

        await SendSimpleAsync("pointer.endpoint", ct).ConfigureAwait(false);
    }

    /// <summary>结束指定鼠标切分请求。提示内容仅供 A+ 显示。</summary>
    public Task CompletePointerSplitAsync(string requestId, string? errorCode, string? displayMessage, CancellationToken ct)
        => SendChartRequestAsync("pointer.complete", id => new
        {
            ChartId = id, RequestId = requestId, ErrorCode = errorCode, DisplayMessage = displayMessage
        }, ct);

    private async Task SendChartRequestAsync(string method, Func<string, object> parameters, CancellationToken ct)
    {
        ChartSession chart = RequireEditable();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try { await RequireCurrent(chart).RequestAsync(method, parameters(chart.ChartId), ct).ConfigureAwait(false); }
        finally { _op.Release(); }
    }

    /// <summary>连接并做一次完整刷新。</summary>
    /// <param name="host">主机名。</param>
    /// <param name="port">端口。</param>
    /// <param name="ct">取消标记。</param>
    /// <exception cref="BridgeException">无法连接或 A+ 返回错误。</exception>
    public async Task ConnectAsync(string host, int port, CancellationToken ct)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposeTask != null, this);
            CancelRecovery();
            await DisconnectCoreAsync().ConfigureAwait(false);
            await ConnectCoreAsync(host, port, false, ct).ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    private async Task ConnectCoreAsync(string host, int port, bool retry, CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Connection = retry ? ConnectionState.Reconnecting : ConnectionState.Connecting;
            LastError = null;
            RaiseState();
            BridgeClient client = await BridgeClient.ConnectAsync(host, port, ct).ConfigureAwait(false);
            _client = client;
            client.EventReceived += (name, data) => OnBridgeEvent(client, name, data);
            client.Closed += () => _ = OnBridgeClosedAsync(client);
            AffChartInfo info = await client.RequestAsync<AffChartInfo>("chart.info", null, ct).ConfigureAwait(false);
            if (!info.SessionIsolation || !info.TransactionReceipts || !info.BatchChildren || !info.FingeringPreview)
                throw new BridgeException(BridgeErrorCode.ProtocolMismatch, Wire.Version);
            NativeShortcuts = info.NativeShortcuts;
            SelectionSnapshot snapshot = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct).ConfigureAwait(false);
            if (!client.IsConnected) throw new BridgeException(BridgeErrorCode.NotConnected);
            _host = host;
            _port = port;
            await CheckOutstandingAsync(client, snapshot.ChartId, ct).ConfigureAwait(false);
            Connection = ConnectionState.Connected;
            ApplySnapshot(snapshot);
            StartPolling();
            Log?.Invoke(new(SessionEvent.Connected, Value: host, Number: port));
        }
        catch (Exception ex)
        {
            BridgeClient? client = _client;
            _client = null;
            LastError = ex;
            ResetConnection(retry);
            if (client != null) await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally { _op.Release(); }
    }

    /// <summary>断开连接并停止轮询；可重复调用。</summary>
    public async Task DisconnectAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try { CancelRecovery(); await DisconnectCoreAsync().ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    private async Task DisconnectCoreAsync()
    {
        Task? polling = _pollTask;
        StopPolling();
        BridgeClient? client = _client;
        if (client != null) await client.DisposeAsync().ConfigureAwait(false);
        await _op.WaitAsync().ConfigureAwait(false);
        try
        {
            _client = null;
            if (Connection != ConnectionState.Disconnected) ResetConnection();
        }
        finally { _op.Release(); }
        if (polling != null)
        {
            try { await polling.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private void ResetConnection(bool reconnecting = false)
    {
        Connection = reconnecting ? ConnectionState.Reconnecting : ConnectionState.Disconnected;
        IsSynchronizing = false;
        NativeShortcuts = null;
        IsLoading = false;
        ReplaceChart(null);
        _chartId = "";
        _revision = -1;
        Project = ProjectState.Empty;
        RaiseState();
    }

    /// <summary>重新读取工程信息（文件夹、难度、文件路径）。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>工程信息；未连接时为 <c>null</c>。</returns>
    public async Task<AffChartInfo?> RefreshProjectAsync(CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !IsConnected) return null;
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_client != client) return null;
            AffChartInfo info = await client.RequestAsync<AffChartInfo>("chart.info", null, ct).ConfigureAwait(false);
            NativeShortcuts = info.NativeShortcuts;
            // 工程、版本和选择必须来自同一帧，不把新版本贴到旧的选择集上。
            await ReadSelectionAsync(client, ct).ConfigureAwait(false);
            return info;
        }
        finally { _op.Release(); }
    }

    /// <summary>拉取一次选择集，并处理换谱面或重新载入。</summary>
    public async Task<IReadOnlyList<AffObjectDto>> RefreshSelectionAsync(CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !IsConnected) return Selection;
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (client != _client) return Array.Empty<AffObjectDto>();
            await ReadSelectionAsync(client, ct).ConfigureAwait(false);
            return Selection;
        }
        finally { _op.Release(); }
    }

    private async Task ReadSelectionAsync(BridgeClient client, CancellationToken ct)
    {
        SelectionSnapshot snapshot;
        try
        {
            snapshot = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && client == _client && client.IsConnected)
        {
            PauseEditing(ex);
            throw;
        }
        if (client != _client || !client.IsConnected) throw Changed();
        await CheckOutstandingAsync(client, snapshot.ChartId, ct).ConfigureAwait(false);
        ApplySnapshot(snapshot);
    }

    internal async Task<EditSnapshot> CaptureEditAsync(CancellationToken ct)
    {
        ChartSession chart = RequireEditable();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReadSelectionAsync(RequireCurrent(chart), ct).ConfigureAwait(false);
            RequireCurrent(chart);
            return new EditSnapshot(chart, Revision, Selection.ToArray());
        }
        finally { _op.Release(); }
    }

    /// <summary>从 A+ 返回 AO 时重新读取原生重绑结果。</summary>
    public async Task RefreshNativeShortcutsAsync(CancellationToken ct)
    {
        var client = _client;
        if (client == null || !CanEdit || NativeShortcuts == null) return;
        var result = await client.RequestAsync<AffChartInfo>("shortcuts.native", null, ct).ConfigureAwait(false);
        if (_client == client) NativeShortcuts = result.NativeShortcuts;
    }

    /// <summary>按键起落直接通过同一连接发送，松键不能等待编辑操作或选择轮询。</summary>
    public Task ForwardNativeShortcutAsync(ChartSession chart, string kind, ShortcutBindingDto? binding)
        => RequireCurrent(chart).RequestAsync("shortcuts.forward", new
        {
            chart.ChartId, Kind = kind, Action = binding?.Action, Key = binding?.Key,
            Ctrl = binding?.Ctrl, Shift = binding?.Shift, Alt = binding?.Alt
        }, chart.Ended);

    /// <summary>让宿主使用其原生段落选择算法，并以同一帧返回的选择更新 AO。</summary>
    public async Task SelectRangeAsync(string chartId, long revision, int from, int to, bool append, CancellationToken ct)
    {
        ChartSession chart = RequireEditable();
        if (chart.ChartId != chartId || from >= to) throw Changed();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await RequireCurrent(chart).RequestAsync<SelectionSnapshot>("selection.range", new
            {
                chart.ChartId, BaseRevision = revision, From = from, To = to, Append = append
            }, ct).ConfigureAwait(false);
            RequireCurrent(chart);
            if (result.ChartId != chartId || result.Revision != revision) throw Changed();
            ApplySnapshot(result);
        }
        finally { _op.Release(); }
    }

    /// <summary>导航的只读请求独立于编辑信号量，单次响应对应一个 Unity 主线程时刻。</summary>
    public Task<T> ReadNavigationAsync<T>(string method, object? args, CancellationToken ct)
    {
        if (method is not ("navigation.state" or "navigation.snapshot" or "navigation.skin" or "navigation.asset" or "grid.beatlines"))
            throw new ArgumentOutOfRangeException(nameof(method));
        BridgeClient? client = _client;
        if (client == null || !IsConnected) throw new BridgeException(BridgeErrorCode.NotConnected);
        return client.RequestAsync<T>(method, args, ct);
    }

    /// <summary>移动 A+ 时间轴，不修改谱面或撤销栈。ChartId 防止拖动跨谱生效。</summary>
    public Task<NavigationState> SeekNavigationAsync(string chartId, int timing, CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !CanEdit || chartId != _chart?.ChartId) throw Changed();
        return client.RequestAsync<NavigationState>("navigation.seek", new { ChartId = chartId, Timing = timing }, ct);
    }

    /// <summary>调整音符流速，不修改播放倍率、谱面版本或撤销记录。</summary>
    public Task<NavigationState> SetNavigationVelocityAsync(string chartId, int velocity, CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !CanEdit || chartId != _chart?.ChartId) throw Changed();
        return client.RequestAsync<NavigationState>("navigation.velocity", new { ChartId = chartId, NoteVelocity = velocity }, ct);
    }

    // 额外查询或选择操作只能验证初始快照，绝不修改会话版本。
    private async Task<T> RequestAtVersionAsync<T>(EditSnapshot snapshot, string method, object request,
        Func<T, (string Id, long Revision)> identity, CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            RequireSnapshot(snapshot);
            T result = await _client!.RequestAsync<T>(method, request, ct).ConfigureAwait(false);
            if (identity(result) != (snapshot.ChartId, snapshot.Revision)) throw Changed();
            return result;
        }
        finally { _op.Release(); }
    }

    private EditSnapshot CurrentVersion() => new(RequireEditable(), Revision, Array.Empty<AffObjectDto>());

    /// <summary>读取当前版本的一页物件。</summary>
    public Task<QueryObjectsResult> QueryObjectsAsync(QueryObjectsRequest request, CancellationToken ct)
        => QueryObjectsAsync(CurrentVersion(), request, ct);

    internal Task<QueryObjectsResult> QueryObjectsAsync(EditSnapshot snapshot, QueryObjectsRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(request.ChartId) && request.ChartId != snapshot.ChartId) throw Changed();
        request.ChartId = snapshot.ChartId;
        return RequestAtVersionAsync<QueryObjectsResult>(snapshot, "objects.query", request, r => (r.ChartId, r.Revision), ct);
    }

    /// <summary>读取 A+ 当前版本的节拍细分网格。</summary>
    public Task<BeatlineResult> GetBeatlinesAsync(long? timingGroupId, bool current, CancellationToken ct)
        => GetBeatlinesAsync(CurrentVersion(), timingGroupId, current, ct);

    internal Task<BeatlineResult> GetBeatlinesAsync(EditSnapshot snapshot, long? timingGroupId, bool current, CancellationToken ct)
        => RequestAtVersionAsync<BeatlineResult>(snapshot, "grid.beatlines", new BeatlineRequest
        {
            ChartId = snapshot.ChartId,
            Current = current,
            TimingGroupId = current ? null : timingGroupId
        }, r => (r.ChartId, r.Revision), ct);

    /// <summary>按来源谱面的稳定 ID 替换选择，不允许跨谱使用旧编号。</summary>
    public Task<IReadOnlyList<long>> SelectObjectsAsync(string chartId, IReadOnlyList<long> ids, CancellationToken ct)
    {
        EditSnapshot snapshot = CurrentVersion();
        if (snapshot.ChartId != chartId) throw Changed();
        return SelectObjectsAsync(snapshot, ids, ct);
    }

    internal async Task<IReadOnlyList<long>> SelectObjectsAsync(EditSnapshot snapshot, IReadOnlyList<long> ids, CancellationToken ct)
    {
        SelectionSetResult result = await RequestAtVersionAsync<SelectionSetResult>(snapshot, "selection.set",
            new SelectionSetRequest { ChartId = snapshot.ChartId, BaseRevision = snapshot.Revision, Ids = ids.ToList() },
            r => (r.ChartId, r.Revision), ct).ConfigureAwait(false);
        return result.SelectionIds;
    }

    /// <summary>在固定闭区间内筛选完整包含的音符，连同入选 Arc 的全部 ArcTap；分页读取期间避免轮询插入。</summary>
    public Task<IReadOnlyList<AffObjectDto>> FilterSelectionAsync(
        string chartId, int from, int to, IReadOnlyCollection<string> kinds,
        IReadOnlyList<AffObjectDto> expectedSelection, CancellationToken ct)
        => UpdateSelectionAsync(chartId, from, to, kinds, expectedSelection, null, ct);

    /// <summary>执行全谱选择操作；内部补齐全选类型，清空时不查询谱面物件。</summary>
    public Task<IReadOnlyList<AffObjectDto>> ChangeSelectionAsync(
        string chartId, SelectionOperation operation, IReadOnlyCollection<string> kinds,
        IReadOnlyList<AffObjectDto> expectedSelection, CancellationToken ct)
        => UpdateSelectionAsync(chartId, null, null, operation switch
        {
            SelectionOperation.All => new[] { "tap", "hold", "arc" },
            SelectionOperation.Clear => Array.Empty<string>(),
            _ => kinds
        }, expectedSelection, operation, ct);

    private async Task<IReadOnlyList<AffObjectDto>> UpdateSelectionAsync(
        string chartId, int? from, int? to, IReadOnlyCollection<string> kinds,
        IReadOnlyList<AffObjectDto> expectedSelection, SelectionOperation? operation, CancellationToken ct)
    {
        ChartSession chart = RequireEditable();
        if (chart.ChartId != chartId) throw Changed();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BridgeClient client = RequireCurrent(chart);
            SelectionSnapshot before = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct)
                .ConfigureAwait(false);
            string expectedKey = SelectionFilterState.SelectionKey(expectedSelection);
            if (before.ChartId != chartId || SelectionFilterState.SelectionKey(before.Objects) != expectedKey)
                throw new BridgeException(BridgeErrorCode.SelectionChanged);

            var objects = new List<AffObjectDto>();
            var queryKinds = kinds.ToList();
            if (kinds.Contains("arc")) queryKinds.Add("arctap");
            QueryCursor? cursor = null;
            var seen = new HashSet<long>();
            if (kinds.Count > 0)
            {
                do
                {
                    QueryObjectsResult page = await client.RequestAsync<QueryObjectsResult>("objects.query",
                        new QueryObjectsRequest
                        {
                            ChartId = chartId, Kinds = queryKinds, TimingFrom = from, TimingTo = to,
                            Limit = 2000, After = cursor
                        }, ct).ConfigureAwait(false);
                    if (page.ChartId != chartId || page.Revision != before.Revision)
                        throw new BridgeException(BridgeErrorCode.ChartChanged);
                    if (page.Objects.Any(item => !seen.Add(item.Id)) ||
                        page.Next is { } next && (page.Objects.Count == 0 || page.Objects[^1].Id != next.Id ||
                        page.Objects[^1].Timing != next.Timing))
                        throw new BridgeException(BridgeErrorCode.InvalidResponse);
                    objects.AddRange(page.Objects);
                    cursor = page.Next;
                } while (cursor != null);
            }

            // 读完全部分页后再关联父子物件；区间筛选依赖 A+ 的子点时间位于父弧内这一约束。
            HashSet<long> ids = operation is SelectionOperation action
                ? SelectionOperations.Apply(action, objects, before.Objects, kinds)
                : SelectionOperations.Filter(objects, kinds, from!.Value, to!.Value);

            SelectionSnapshot current = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct)
                .ConfigureAwait(false);
            if (current.ChartId != chartId || current.Revision != before.Revision ||
                SelectionFilterState.SelectionKey(current.Objects) != expectedKey)
                throw new BridgeException(BridgeErrorCode.SelectionChanged);

            await client.RequestAsync<SelectionSetResult>("selection.set",
                new SelectionSetRequest
                {
                    ChartId = chartId, BaseRevision = before.Revision, ExpectedIds = before.Objects.Select(n => n.Id).ToList(),
                    Ids = ids.OrderBy(id => id).ToList()
                }, ct)
                .ConfigureAwait(false);
            SelectionSnapshot result = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct)
                .ConfigureAwait(false);
            ApplySnapshot(result);
            if (result.ChartId != chartId || !ids.SetEquals(result.Objects.Select(n => n.Id)))
                throw new BridgeException(BridgeErrorCode.SelectionChanged);
            return result.Objects;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>按当前版本的稳定 ID 读取对象。</summary>
    public Task<GetObjectsResult> GetObjectsAsync(IReadOnlyList<long> ids, CancellationToken ct)
        => GetObjectsAsync(CurrentVersion(), ids, ct);

    internal Task<GetObjectsResult> GetObjectsAsync(EditSnapshot snapshot, IReadOnlyList<long> ids, CancellationToken ct)
        => RequestAtVersionAsync<GetObjectsResult>(snapshot, "objects.get",
            new GetObjectsRequest { ChartId = snapshot.ChartId, Ids = ids.ToList() }, r => (r.ChartId, r.Revision), ct);

    /// <summary>读取当前谱面的统计快照。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>A+ 返回的物件与判定点数据。</returns>
    /// <exception cref="BridgeException">未连接、A+ 未加载谱面或插件版本过旧。</exception>
    public async Task<ChartStatisticsResult> GetChartStatisticsAsync(CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException(BridgeErrorCode.NotConnected);

        ChartSession chart = _chart ?? throw new BridgeException(BridgeErrorCode.ChartNotLoaded);
        var request = new ChartStatisticsRequest { ChartId = chart.ChartId };

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (chart != _chart) throw Changed();
            ChartStatisticsResult result = await _client
                .RequestAsync<ChartStatisticsResult>("chart.statistics", request, ct)
                .ConfigureAwait(false);
            if (chart != _chart || result.ChartId != chart.ChartId) throw Changed();
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>把变换结果作为一组成员修改事务交给 A+ 执行。</summary>
    /// <param name="snapshot">读取坐标时的谱面版本。</param>
    /// <param name="values">要写入的弧坐标。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>变换结果。</returns>
    internal async Task<EditOutcome> ApplyArcValuesAsync(
        EditSnapshot snapshot,
        IReadOnlyList<ArcTransformOutput> values,
        CancellationToken ct)
    {
        if (values.Count == 0) return EditOutcome.Fail(EditErrorCode.NoTransformValues);

        var request = new EditTransactionRequest
        {
            TransactionId = Guid.NewGuid().ToString("N"),
            Selection = new SelectionPolicyDto { Mode = "preserve" },
            Operations = values.Select(v => EditOperationDto.Update(
                v.Id,
                "arc",
                new
                {
                    Data = new
                    {
                        v.XStart,
                        v.YStart,
                        v.XEnd,
                        v.YEnd
                    }
                })).ToList()
        };

        EditTransactionResult result = await ApplyTransactionAsync(snapshot, request, ct).ConfigureAwait(false);
        return new EditOutcome(values.Count, result.RefreshRequired ? values.Count : result.Upserted.Count, 0);
    }

    internal async Task<EditTransactionResult> ApplyTransactionAsync(
        EditSnapshot snapshot, EditTransactionRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Operations.Count == 0) throw new BridgeException(BridgeErrorCode.InvalidRequest);
        request.ChartId = snapshot.ChartId;
        request.BaseRevision = snapshot.Revision;
        if (string.IsNullOrWhiteSpace(request.TransactionId)) request.TransactionId = Guid.NewGuid().ToString("N");

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            RequireSnapshot(snapshot);
            BridgeClient client = _client!;
            EditTransactionResult result = await WriteOnceAsync<EditTransactionResult>(client, snapshot.ChartId,
                "edit.transaction", request.TransactionId, request, ct).ConfigureAwait(false);
            if (result.ChartId != snapshot.ChartId) throw Changed();
            if (result.RefreshRequired) Log?.Invoke(new(SessionEvent.RefreshRequired));
            return result;
        }
        finally { _op.Release(); }
    }

    /// <summary>请求 A+ 撤销上一步。</summary>
    /// <param name="ct">取消标记。</param>
    public Task UndoAsync(CancellationToken ct) => SendHistoryAsync("undo", ct);

    /// <summary>请求 A+ 重做。</summary>
    /// <param name="ct">取消标记。</param>
    public Task RedoAsync(CancellationToken ct) => SendHistoryAsync("redo", ct);

    /// <summary>把当前选择拷贝到 AO 剪贴板。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>拷贝的顶层物件数量。</returns>
    public Task<ClipboardResult> CopySelectionAsync(CancellationToken ct)
        => SendClipboardAsync("clipboard.copy", ct);

    /// <summary>把当前选择剪切到 AO 剪贴板。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>剪切的顶层物件数量。</returns>
    public Task<ClipboardResult> CutSelectionAsync(CancellationToken ct)
        => SendClipboardAsync("clipboard.cut", ct);

    /// <summary>把 AO 剪贴板内容粘贴到 A+ 当前时间轴位置。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>粘贴的物件数量与基准时间。</returns>
    public Task<ClipboardResult> PasteSelectionAsync(CancellationToken ct)
        => SendClipboardAsync("clipboard.paste", ct);

    /// <summary>调用 A+ 原生的交互复制：出现副本预览，等待用户点击时间线落点。</summary>
    /// <param name="ct">取消标记。</param>
    public async Task NativeCopyAsync(CancellationToken ct)
        => await SendClipboardAsync("clipboard.nativeCopy", ct).ConfigureAwait(false);

    /// <summary>调用 A+ 原生的交互剪切：出现副本预览，等待用户点击时间线落点。</summary>
    /// <param name="ct">取消标记。</param>
    public async Task NativeCutAsync(CancellationToken ct)
        => await SendClipboardAsync("clipboard.nativeCut", ct).ConfigureAwait(false);

    /// <summary>把粘贴偏好推送给桥接插件；未连接时忽略。</summary>
    /// <param name="mode"><c>native</c> 或 <c>clipboard</c>。</param>
    /// <param name="ct">取消标记。</param>
    public async Task ConfigureClipboardAsync(string mode, CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !IsConnected) return;

        var request = new ClipboardConfigureRequest { Mode = mode };
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (client != _client) return;
            await client.RequestAsync("clipboard.configure", request, ct).ConfigureAwait(false);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>把编辑快捷键配置推送给桥接插件；未连接时忽略。</summary>
    /// <param name="bindings">绑定列表。</param>
    /// <param name="ct">取消标记。</param>
    public async Task ConfigureShortcutsAsync(IReadOnlyList<ShortcutBindingDto> bindings, CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !IsConnected) return;

        var request = new ConfigureShortcutsRequest { UiLanguage = Loc.Current, Bindings = bindings.ToList() };
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (client != _client) return;
            await client.RequestAsync("shortcuts.configure", request, ct).ConfigureAwait(false);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>请求 A+ 打开指定文件夹下的某个难度谱面。</summary>
    /// <param name="folder">谱面文件夹。</param>
    /// <param name="difficulty">难度编号 0–4。</param>
    /// <param name="ct">取消标记。</param>
    /// <param name="baseBpm">SLST 的基准 BPM。</param>
    /// <param name="replaceBpm">明确同意覆盖的原始 BPM。</param>
    /// <param name="separateAudio">确认时是否使用独立音频。</param>
    /// <returns>A+ 接受的打开请求；真正的加载结果通过谱面事件反映。</returns>
    /// <exception cref="BridgeException">未连接、参数无效或 A+ 拒绝请求。</exception>
    public async Task<OpenChartResult> OpenChartAsync(string folder, int difficulty, CancellationToken ct,
        float? baseBpm = null, float? replaceBpm = null, bool separateAudio = false)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException(BridgeErrorCode.NotConnected);

        if (IsSynchronizing) throw new BridgeException(BridgeErrorCode.Synchronizing);
        if (IsLoading) throw new BridgeException(BridgeErrorCode.ChartLoading);
        BridgeClient client = _client;
        var request = new OpenChartRequest
        {
            BaseBpm = baseBpm, ReplaceBpm = replaceBpm, SeparateAudio = separateAudio,
            ChartId = _chartId,
            Folder = folder,
            Difficulty = difficulty
        };

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (client != _client || request.ChartId != _chartId || IsLoading || IsSynchronizing) throw Changed();
            OpenChartResult result;
            try { result = await client.RequestAsync<OpenChartResult>("chart.open", request, ct).ConfigureAwait(false); }
            catch (Ao.Bridge.BridgeTransportException ex) when (ex.MayHaveBeenSent)
            {
                PauseEditing(ex);
                throw new UnknownEditResultException(new BridgeFailure { ErrorCode = BridgeErrorCode.ResultUnconfirmed }, ex);
            }
            if (result.Accepted && result.Loading)
            {
                IsLoading = true;
                ReplaceChart(null);
                Project = ProjectState.Empty;
                RaiseState();
            }
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>关闭连接并释放内部资源。</summary>
    /// <returns>释放完成的任务。</returns>
    public ValueTask DisposeAsync() => new(_disposeTask ??= DisposeCoreAsync());

    private async Task DisposeCoreAsync()
    {
        // 断开时唤醒未完成的请求，迟到的事件仍能获取信号量并完成来源检查。
        await DisconnectAsync().ConfigureAwait(false);
    }

    // ------------------------------------------------------------ 内部

    private Task SendSimpleAsync(string method, CancellationToken ct)
        => SendChartRequestAsync(method, id => new { ChartId = id }, ct);

    private async Task<ClipboardResult> SendClipboardAsync(string method, CancellationToken ct)
    {
        ChartSession chart = RequireEditable();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BridgeClient client = RequireCurrent(chart);
            if (method is "clipboard.cut" or "clipboard.paste")
            {
                string id = Guid.NewGuid().ToString("N");
                return await WriteOnceAsync<ClipboardResult>(client, chart.ChartId, method, id,
                    new { chart.ChartId, TransactionId = id }, ct).ConfigureAwait(false);
            }
            return await client.RequestAsync<ClipboardResult>(method, new { chart.ChartId }, ct).ConfigureAwait(false);
        }
        finally { _op.Release(); }
    }

    private void ReplaceChart(ChartSession? next)
    {
        ChartSession? previous = _chart;
        _chart = next;
        Selection = Array.Empty<AffObjectDto>();
        previous?.End();
    }

    // 只有在 _op 内按顺序完成的 selection.get 能发布谱面状态。
    private void ApplySnapshot(SelectionSnapshot snapshot)
    {
        bool loaded = !snapshot.Loading && !string.IsNullOrWhiteSpace(snapshot.ChartId) &&
            snapshot.ChartLoaded;
        if (loaded && snapshot.ChartId == _chart?.ChartId && snapshot.Revision < Revision) throw Changed();
        if (!loaded) ReplaceChart(null);
        else if (_chart?.ChartId != snapshot.ChartId) ReplaceChart(new ChartSession(snapshot.ChartId));
        _chartId = snapshot.ChartId;
        _revision = snapshot.Revision;
        IsLoading = snapshot.Loading;
        ApplyPaths(loaded ? snapshot.AffPath : null, loaded ? snapshot.Difficulty : -1);
        Selection = loaded ? snapshot.Objects : Array.Empty<AffObjectDto>();
        if (IsSynchronizing)
        {
            IsSynchronizing = false;
            LastError = null;
            Log?.Invoke(new(SessionEvent.Synchronized));
        }
        RaiseState();
    }

    private void ApplyPaths(string? affPath, int difficulty)
    {
        string? folder = string.IsNullOrEmpty(affPath) ? null : Path.GetDirectoryName(affPath);
        bool changed = folder != Project.Folder || difficulty != Project.Difficulty || affPath != Project.AffPath;

        Project = new ProjectState(folder, difficulty, affPath, _revision);
        if (changed) Log?.Invoke(new(SessionEvent.ProjectChanged, Value: folder, Number: difficulty));
    }

    private void StartPolling()
    {
        StopPolling();
        _pollCts = new CancellationTokenSource();
        CancellationToken token = _pollCts.Token;

        _pollTask = Task.Run(async () =>
        {
            int failures = 0;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(700 << failures, token).ConfigureAwait(false);
                    await RefreshSelectionAsync(token).ConfigureAwait(false);
                    failures = 0;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception) when (!IsConnected) { break; }
                catch (Exception)
                {
                    if (++failures < 3) continue;
                    if (!token.IsCancellationRequested && _client is { } client)
                        _ = OnBridgeClosedAsync(client);
                    break;
                }
            }
        }, token);
    }

    private void StopPolling()
    {
        try
        {
            _pollCts?.Cancel();
            _pollCts?.Dispose();
        }
        catch
        {
        }

        _pollCts = null;
        _pollTask = null;
    }

    private void OnBridgeEvent(BridgeClient source, string name, JsonElement data)
    {
        if (source != _client) return;
        if (name is "chart.reloaded" or "chart.loading" or "chart.delta")
        {
            // 事件可能迟到，始终重新查询当前宿主，不能直接把旧事件中的身份或版本写回。
            // 同一连接排队等待编辑锁的通知合并为一次刷新，读取期间仍可排入下一次。
            if (Interlocked.Exchange(ref _queuedRefresh, source) != source)
                _ = RefreshAfterEventAsync(source);
            return;
        }

        if (name == "chart.open.failed")
        {
            ChartOpenFailed? failed = data.Deserialize<ChartOpenFailed>(Wire.Options);
            if (failed != null)
                Log?.Invoke(new(SessionEvent.ChartOpenFailed, new BridgeException(failed), failed.Folder, failed.Difficulty));
            return;
        }

        ChartSession? chart = _chart;
        if (chart == null) return;
        if (name == "fingering.failed")
        {
            if (data.TryGetProperty("ChartId", out var sourceId) && sourceId.GetString() == chart.ChartId &&
                data.Deserialize<BridgeFailure>(Wire.Options) is { } failure)
                FingeringPreviewFailed?.Invoke(failure);
            return;
        }
        if (!CanEdit) return;
        if (name == "pointer.split")
        {
            PointerSplitRequest? request = data.Deserialize<PointerSplitRequest>(Wire.Options);
            if (request?.Snapshot.ChartId == chart.ChartId) PointerSplitRequested?.Invoke(this, request);
            return;
        }
        if (!data.TryGetProperty("ChartId", out JsonElement id) || id.GetString() != chart.ChartId) return;
        if (name == "pointer.tool")
        {
            PointerToolState? state = data.Deserialize<PointerToolState>(Wire.Options);
            if (state != null) PointerToolChanged?.Invoke(this, state);
        }
        else if (name == "shortcut.invoked")
        {
            ShortcutInvokedEvent? invoked = data.Deserialize<ShortcutInvokedEvent>(Wire.Options);
            if (!string.IsNullOrEmpty(invoked?.Action)) ShortcutInvoked?.Invoke(this, invoked.Action);
        }
    }

    private async Task RefreshAfterEventAsync(BridgeClient source)
    {
        try
        {
            await _op.WaitAsync().ConfigureAwait(false);
            try
            {
                Interlocked.CompareExchange(ref _queuedRefresh, null, source);
                if (source == _client && IsConnected) await ReadSelectionAsync(source, CancellationToken.None).ConfigureAwait(false);
            }
            finally { _op.Release(); }
        }
        catch (Exception ex)
        {
            if (source == _client && IsConnected) Log?.Invoke(new(SessionEvent.EventSyncFailed, ex));
        }
    }

    private void RaiseState() => _post(() => StateChanged?.Invoke(this, EventArgs.Empty));
}
