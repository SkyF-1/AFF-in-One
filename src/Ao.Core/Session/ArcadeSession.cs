using System.Text.Json;
using Ao.Bridge.V5;
using Ao.Core.Editing;
using Ao.Core.Transforms;
using BridgeClient = Ao.Bridge.BridgeClient;
using BridgeException = Ao.Bridge.BridgeException;
using Wire = Ao.Bridge.Wire;

namespace Ao.Core.Session;

/// <summary>
/// 与 Arcade-plus 的长期会话：连接、工程信息、选择集、撤销/重做。
/// </summary>
/// <remarks>
/// <para>
/// AO 不读写 aff 文件：所有物件编辑都通过协议交给 A+ 执行，文件由 A+ 自己保存。
/// 因此这里没有“文本副本”“需要重新同步”之类的状态。
/// </para>
/// <para>
/// 所有桥接请求都在这里串行化（内部信号量），状态变化通过构造时传入的 <c>post</c>
/// 回调派发（通常是 UI 线程调度器）。
/// </para>
/// </remarks>
public sealed class ArcadeSession : IAsyncDisposable
{
    private readonly Action<Action> _post;
    private readonly SemaphoreSlim _op = new(1, 1);

    private BridgeClient? _client;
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
    public long Revision => _revision;

    /// <summary>当前连接是否可用。</summary>
    public bool IsConnected => Connection == ConnectionState.Connected && _client?.IsConnected == true;

    /// <summary>最近一次失败的原因。</summary>
    public string? LastError { get; private set; }

    /// <summary>状态（连接、工程、选择）发生变化时触发；已派发到 UI 线程。</summary>
    public event EventHandler? StateChanged;

    /// <summary>诊断日志。</summary>
    public event Action<string>? Log;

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
            await SendPointerRequestAsync("pointer.tool", new { Splitting = mode == PointerToolMode.Split }, ct)
                .ConfigureAwait(false);
            return;
        }

        // 独立请求使旧补丁明确拒绝，避免它把缺少 Splitting 的请求解释为切回选择。
        try { await SendPointerRequestAsync("pointer.endpoint", new { }, ct).ConfigureAwait(false); }
        catch (BridgeException ex) when (ex.Message.Contains("unknown method", StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeException("端点编辑需要 1.10.0 或更新的桥接补丁，请更新插件并重启 A+。");
        }
    }

    /// <summary>结束指定鼠标切分请求，并反馈失败原因。</summary>
    public Task CompletePointerSplitAsync(string requestId, string? error, CancellationToken ct)
        => SendPointerRequestAsync("pointer.complete", new { RequestId = requestId, Error = error }, ct);

    private async Task SendPointerRequestAsync(string method, object data, CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");
            await _client.RequestAsync(method, data, ct).ConfigureAwait(false);
        }
        finally { _op.Release(); }
    }

    /// <summary>连接并做一次完整刷新。</summary>
    /// <param name="host">主机名。</param>
    /// <param name="port">端口。</param>
    /// <param name="ct">取消标记。</param>
    /// <exception cref="BridgeException">无法连接或 A+ 返回错误。</exception>
    public async Task ConnectAsync(string host, int port, CancellationToken ct)
    {
        await DisconnectAsync().ConfigureAwait(false);

        Connection = ConnectionState.Connecting;
        LastError = null;
        RaiseState();

        try
        {
            BridgeClient client = await BridgeClient.ConnectAsync(host, port, ct).ConfigureAwait(false);
            client.EventReceived += OnBridgeEvent;
            client.Closed += OnBridgeClosed;
            _client = client;

            AffChartInfo info = await client.RequestAsync<AffChartInfo>("chart.info", null, ct).ConfigureAwait(false);
            _chartId = info.ChartId;
            _revision = info.Revision;
            ApplyPaths(info.AffPath, info.Difficulty);

            SelectionSnapshot snapshot = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct).ConfigureAwait(false);
            ApplySnapshot(snapshot);

            Connection = ConnectionState.Connected;
            StartPolling();
            Log?.Invoke($"已连接 {host}:{port}（协议 {Wire.Version}）");
            RaiseState();
        }
        catch (Exception ex)
        {
            BridgeClient? client = _client;
            _client = null;
            if (client != null)
            {
                client.EventReceived -= OnBridgeEvent;
                client.Closed -= OnBridgeClosed;
                try
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // 清理失败不应覆盖原始连接错误。
                }
            }

            LastError = ex.Message;
            Connection = ConnectionState.Disconnected;
            RaiseState();
            throw;
        }
    }

    /// <summary>断开连接并停止轮询；可重复调用。</summary>
    public async Task DisconnectAsync()
    {
        Task? polling = _pollTask;
        StopPolling();

        BridgeClient? client = _client;
        _client = null;
        if (client != null)
        {
            client.EventReceived -= OnBridgeEvent;
            client.Closed -= OnBridgeClosed;
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (polling != null)
        {
            try { await polling.ConfigureAwait(false); }
            catch (OperationCanceledException) { /* 轮询可能在第一次调度前即被取消。 */ }
        }

        if (Connection != ConnectionState.Disconnected)
        {
            Connection = ConnectionState.Disconnected;
            RaiseState();
        }
    }

    /// <summary>重新读取工程信息（文件夹、难度、文件路径）。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>工程信息；未连接时为 <c>null</c>。</returns>
    public async Task<AffChartInfo?> RefreshProjectAsync(CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) return null;

        AffChartInfo info = await _client.RequestAsync<AffChartInfo>("chart.info", null, ct).ConfigureAwait(false);
        _chartId = info.ChartId;
        _revision = info.Revision;
        ApplyPaths(info.AffPath, info.Difficulty);
        RaiseState();
        return info;
    }

    /// <summary>拉取一次选择集，并处理换谱面/重新载入。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>最新的选择集。</returns>
    public async Task<IReadOnlyList<AffObjectDto>> RefreshSelectionAsync(CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) return Selection;

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SelectionSnapshot snapshot = await _client.RequestAsync<SelectionSnapshot>("selection.get", null, ct).ConfigureAwait(false);
            ApplySnapshot(snapshot);
            return Selection;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>导航的只读请求独立于编辑信号量，单次响应对应一个 Unity 主线程时刻。</summary>
    public Task<T> ReadNavigationAsync<T>(string method, object? args, CancellationToken ct)
    {
        if (method is not ("navigation.state" or "navigation.snapshot" or "navigation.skin" or "navigation.asset"))
            throw new ArgumentException("仅允许导航读取", nameof(method));
        BridgeClient? client = _client;
        if (client == null || !IsConnected) throw new BridgeException("尚未连接 Arcade-plus");
        return client.RequestAsync<T>(method, args, ct);
    }

    /// <summary>移动 A+ 时间轴，不修改谱面或撤销栈。ChartId 防止拖动跨谱生效。</summary>
    public Task<NavigationState> SeekNavigationAsync(string chartId, int timing, CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !IsConnected) throw new BridgeException("尚未连接 Arcade-plus");
        return client.RequestAsync<NavigationState>("navigation.seek", new { ChartId = chartId, Timing = timing }, ct);
    }

    /// <summary>调整音符流速，不修改播放倍率、谱面版本或撤销记录。</summary>
    public Task<NavigationState> SetNavigationVelocityAsync(string chartId, int velocity, CancellationToken ct)
    {
        BridgeClient? client = _client;
        if (client == null || !IsConnected) throw new BridgeException("尚未连接 Arcade-plus");
        return client.RequestAsync<NavigationState>("navigation.velocity", new { ChartId = chartId, NoteVelocity = velocity }, ct);
    }

    /// <summary>按条件读取谱面对象。</summary>
    /// <param name="request">查询条件；ChartId 会在内部补全。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>一页对象及下一页游标。</returns>
    public async Task<QueryObjectsResult> QueryObjectsAsync(QueryObjectsRequest request, CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");

        request.ChartId = _chartId;
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            QueryObjectsResult result = await _client.RequestAsync<QueryObjectsResult>("objects.query", request, ct)
                .ConfigureAwait(false);
            _revision = result.Revision;
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>读取 A+ 当前“节拍细分”网格的时间位置。</summary>
    /// <param name="timingGroupId">时间组 ID；为空表示默认组。仅在 <paramref name="current"/> 为 false 时使用。</param>
    /// <param name="current">是否使用 A+ 编辑器中当前选中的时间组。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>细分密度、曲长与全部位置。</returns>
    public async Task<BeatlineResult> GetBeatlinesAsync(
        long? timingGroupId,
        bool current,
        CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");

        var request = new BeatlineRequest
        {
            ChartId = _chartId,
            Current = current,
            TimingGroupId = current ? null : timingGroupId
        };

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BeatlineResult result = await _client.RequestAsync<BeatlineResult>("grid.beatlines", request, ct)
                .ConfigureAwait(false);
            _revision = result.Revision;
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>请求 A+ 把当前选择集替换为指定物件。</summary>
    /// <param name="ids">要选中的稳定 ID。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>实际选中的 ID。</returns>
    public async Task<IReadOnlyList<long>> SelectObjectsAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");

        var request = new SelectionSetRequest
        {
            ChartId = _chartId,
            Ids = ids.ToList()
        };

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SelectionSetResult result = await _client.RequestAsync<SelectionSetResult>("selection.set", request, ct)
                .ConfigureAwait(false);
            _revision = result.Revision;
            return result.SelectionIds;
        }
        finally
        {
            _op.Release();
        }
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
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BridgeClient client = _client ?? throw new BridgeException("尚未连接 Arcade-plus");
            SelectionSnapshot before = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct)
                .ConfigureAwait(false);
            string expectedKey = SelectionFilterState.SelectionKey(expectedSelection);
            if (before.ChartId != chartId || SelectionFilterState.SelectionKey(before.Objects) != expectedKey)
                throw new BridgeException("选择已变化，请重新筛选。");

            var objects = new List<AffObjectDto>();
            var queryKinds = kinds.ToList();
            if (kinds.Contains("arc")) queryKinds.Add("arctap");
            QueryCursor? cursor = null;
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
                        throw new BridgeException("谱面已变化，请重新筛选。");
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
                throw new BridgeException("谱面或选择已变化，请重新筛选。");

            await client.RequestAsync<SelectionSetResult>("selection.set",
                new SelectionSetRequest { ChartId = chartId, Ids = ids.OrderBy(id => id).ToList() }, ct)
                .ConfigureAwait(false);
            SelectionSnapshot result = await client.RequestAsync<SelectionSnapshot>("selection.get", null, ct)
                .ConfigureAwait(false);
            ApplySnapshot(result);
            if (result.ChartId != chartId || !ids.SetEquals(result.Objects.Select(n => n.Id)))
                throw new BridgeException("选择已变化，请重新筛选。");
            return result.Objects;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>按稳定 ID 读取对象。</summary>
    /// <param name="ids">对象 ID。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>找到的对象与缺失 ID。</returns>
    public async Task<GetObjectsResult> GetObjectsAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");

        var request = new GetObjectsRequest
        {
            ChartId = _chartId,
            Ids = ids.ToList()
        };

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            GetObjectsResult result = await _client.RequestAsync<GetObjectsResult>("objects.get", request, ct)
                .ConfigureAwait(false);
            _revision = result.Revision;
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>读取当前谱面的统计快照。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>A+ 返回的物件与判定点数据。</returns>
    /// <exception cref="BridgeException">未连接、A+ 未加载谱面或插件版本过旧。</exception>
    public async Task<ChartStatisticsResult> GetChartStatisticsAsync(CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");

        var request = new ChartStatisticsRequest { ChartId = _chartId };

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ChartStatisticsResult result = await _client
                .RequestAsync<ChartStatisticsResult>("chart.statistics", request, ct)
                .ConfigureAwait(false);
            _revision = result.Revision;
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>把变换结果作为一组成员修改事务交给 A+ 执行。</summary>
    /// <param name="values">要写入的弧坐标。</param>
    /// <param name="description">操作名，仅用于说明。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>变换结果。</returns>
    public async Task<TransformOutcome> ApplyArcValuesAsync(
        IReadOnlyList<ArcTransformOutput> values,
        string description,
        CancellationToken ct)
    {
        _ = description;

        if (values.Count == 0) return TransformOutcome.Fail("没有需要应用的变换结果");

        var request = new EditTransactionRequest
        {
            ChartId = _chartId,
            BaseRevision = _revision,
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

        EditTransactionResult result = await ApplyTransactionAsync(request, ct).ConfigureAwait(false);
        return new TransformOutcome(true, values.Count, result.Upserted.Count, null);
    }

    /// <summary>执行一次原子对象编辑事务。</summary>
    /// <param name="request">事务内容；ChartId 为空时补全身份与版本，显式快照保留原版本供 A+ 校验。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>A+ 返回的事务结果。</returns>
    public async Task<EditTransactionResult> ApplyTransactionAsync(
        EditTransactionRequest request,
        CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");
        if (request.Operations.Count == 0) throw new BridgeException("事务不包含任何操作");

        if (string.IsNullOrEmpty(request.ChartId))
        {
            request.ChartId = _chartId;
            request.BaseRevision = _revision;
        }
        if (string.IsNullOrWhiteSpace(request.TransactionId))
        {
            request.TransactionId = Guid.NewGuid().ToString("N");
        }

        EditTransactionResult result;
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            result = await _client.RequestAsync<EditTransactionResult>("edit.transaction", request, ct)
                .ConfigureAwait(false);
            _revision = result.Revision;
        }
        finally
        {
            _op.Release();
        }

        await RefreshSelectionAsync(ct).ConfigureAwait(false);
        RaiseState();
        return result;
    }

    /// <summary>请求 A+ 撤销上一步。</summary>
    /// <param name="ct">取消标记。</param>
    public Task UndoAsync(CancellationToken ct) => SendSimpleAsync("undo", ct);

    /// <summary>请求 A+ 重做。</summary>
    /// <param name="ct">取消标记。</param>
    public Task RedoAsync(CancellationToken ct) => SendSimpleAsync("redo", ct);

    /// <summary>把当前选择拷贝到 AO 剪贴板。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>拷贝的顶层物件数量。</returns>
    public Task<ClipboardResult> CopySelectionAsync(CancellationToken ct)
        => SendClipboardAsync("clipboard.copy", ct);

    /// <summary>把当前选择剪切到 AO 剪贴板。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>剪切的顶层物件数量。</returns>
    public async Task<ClipboardResult> CutSelectionAsync(CancellationToken ct)
    {
        ClipboardResult result = await SendClipboardAsync("clipboard.cut", ct).ConfigureAwait(false);
        await RefreshSelectionAsync(ct).ConfigureAwait(false);
        RaiseState();
        return result;
    }

    /// <summary>把 AO 剪贴板内容粘贴到 A+ 当前时间轴位置。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>粘贴的物件数量与基准时间。</returns>
    public async Task<ClipboardResult> PasteSelectionAsync(CancellationToken ct)
    {
        ClipboardResult result = await SendClipboardAsync("clipboard.paste", ct).ConfigureAwait(false);
        await RefreshSelectionAsync(ct).ConfigureAwait(false);
        RaiseState();
        return result;
    }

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
        if (_client == null || !_client.IsConnected) return;

        var request = new ClipboardConfigureRequest { Mode = mode };
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _client.RequestAsync("clipboard.configure", request, ct).ConfigureAwait(false);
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
        if (_client == null || !_client.IsConnected) return;

        var request = new ConfigureShortcutsRequest { Bindings = bindings.ToList() };
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _client.RequestAsync("shortcuts.configure", request, ct).ConfigureAwait(false);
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
    /// <returns>A+ 接受的打开请求；真正的加载结果通过谱面事件反映。</returns>
    /// <exception cref="BridgeException">未连接、参数无效或 A+ 拒绝请求。</exception>
    public async Task<OpenChartResult> OpenChartAsync(string folder, int difficulty, CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");

        var request = new OpenChartRequest
        {
            Folder = folder,
            Difficulty = difficulty
        };

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _client.RequestAsync<OpenChartResult>("chart.open", request, ct).ConfigureAwait(false);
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
        await DisconnectAsync().ConfigureAwait(false);
        // 断开连接会唤醒未完成的请求；等其 finally 释放操作锁后再销毁锁。
        await _op.WaitAsync().ConfigureAwait(false);
        _op.Dispose();
    }

    // ------------------------------------------------------------ 内部

    private async Task SendSimpleAsync(string method, CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) return;
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _client.RequestAsync(method, null, ct).ConfigureAwait(false);
        }
        finally
        {
            _op.Release();
        }
    }

    private async Task<ClipboardResult> SendClipboardAsync(string method, CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");

        var request = new { ChartId = _chartId };
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _client.RequestAsync<ClipboardResult>(method, request, ct).ConfigureAwait(false);
        }
        finally
        {
            _op.Release();
        }
    }

    private void ApplySnapshot(SelectionSnapshot snapshot)
    {
        _chartId = snapshot.ChartId;
        _revision = snapshot.Revision;
        ApplyPaths(snapshot.AffPath, snapshot.Difficulty);
        Selection = snapshot.Objects;
        RaiseState();
    }

    private void ApplyPaths(string? affPath, int difficulty)
    {
        string? folder = string.IsNullOrEmpty(affPath) ? null : Path.GetDirectoryName(affPath);
        bool changed = folder != Project.Folder || difficulty != Project.Difficulty || affPath != Project.AffPath;

        Project = new ProjectState(folder, difficulty, affPath, _revision);
        if (changed) Log?.Invoke($"工程：{folder ?? "(未打开)"}，难度 {Project.DifficultyDisplay}");
    }

    private void StartPolling()
    {
        StopPolling();
        _pollCts = new CancellationTokenSource();
        CancellationToken token = _pollCts.Token;

        _pollTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(700));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        await RefreshSelectionAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (BridgeException)
                    {
                        break;
                    }
                    catch
                    {
                        // 瞬时错误留给下一轮
                    }
                }
            }
            catch (OperationCanceledException)
            {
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

    private void OnBridgeClosed()
    {
        if (Connection == ConnectionState.Disconnected) return;
        Connection = ConnectionState.Disconnected;
        Log?.Invoke("连接已断开。");
        RaiseState();
    }

    private void OnBridgeEvent(string name, JsonElement data)
    {
        if (name == "pointer.split")
        {
            PointerSplitRequest? request = data.Deserialize<PointerSplitRequest>(Wire.Options);
            if (request != null) PointerSplitRequested?.Invoke(this, request);
            return;
        }
        if (name == "pointer.tool")
        {
            PointerToolState? state = data.Deserialize<PointerToolState>(Wire.Options);
            if (state != null) PointerToolChanged?.Invoke(this, state);
            return;
        }
        if (name == "shortcut.invoked")
        {
            ShortcutInvokedEvent? invoked = data.Deserialize<ShortcutInvokedEvent>(Wire.Options);
            if (!string.IsNullOrEmpty(invoked?.Action)) ShortcutInvoked?.Invoke(this, invoked.Action);
            return;
        }

        if (name == "chart.open.failed")
        {
            ChartOpenFailed? failed = data.Deserialize<ChartOpenFailed>(Wire.Options);
            if (failed != null)
            {
                string target = string.IsNullOrEmpty(failed.Folder)
                    ? $"难度 {failed.Difficulty}"
                    : $"{failed.Folder}\\{failed.Difficulty}.aff";
                Log?.Invoke($"打开谱面失败：{target}。{failed.Error}");
            }

            return;
        }

        if (name is not ("chart.reloaded" or "chart.delta")) return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (name == "chart.reloaded")
                {
                    ChartReloaded? reloaded = data.Deserialize<ChartReloaded>(Wire.Options);
                    if (reloaded == null) return;

                    _chartId = reloaded.ChartId;
                    _revision = reloaded.Revision;
                    ApplyPaths(reloaded.AffPath, reloaded.Difficulty);
                }
                else
                {
                    ChartDelta? delta = data.Deserialize<ChartDelta>(Wire.Options);
                    if (delta == null) return;
                    if (delta.ChartId != _chartId) return;
                    _revision = delta.ToRevision;
                }

                await RefreshSelectionAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"事件处理失败：{ex.Message}");
            }
        });
    }

    private void RaiseState() => _post(() => StateChanged?.Invoke(this, EventArgs.Empty));
}
