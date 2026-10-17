using System.Text.Json;
using Ao.Bridge;
using Ao.Core.Transforms;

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
    private int _revision = -1;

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
    public IReadOnlyList<NoteRef> Selection { get; private set; } = Array.Empty<NoteRef>();

    /// <summary>当前连接是否可用。</summary>
    public bool IsConnected => Connection == ConnectionState.Connected && _client?.IsConnected == true;

    /// <summary>最近一次失败的原因。</summary>
    public string? LastError { get; private set; }

    /// <summary>状态（连接、工程、选择）发生变化时触发；已派发到 UI 线程。</summary>
    public event EventHandler? StateChanged;

    /// <summary>诊断日志。</summary>
    public event Action<string>? Log;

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

            ProjectInfo info = await client.RequestAsync<ProjectInfo>("project.info", null, ct).ConfigureAwait(false);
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
            LastError = ex.Message;
            Connection = ConnectionState.Disconnected;
            RaiseState();
            throw;
        }
    }

    /// <summary>断开连接并停止轮询；可重复调用。</summary>
    public async Task DisconnectAsync()
    {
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

        if (Connection != ConnectionState.Disconnected)
        {
            Connection = ConnectionState.Disconnected;
            RaiseState();
        }
    }

    /// <summary>重新读取工程信息（文件夹、难度、文件路径）。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>工程信息；未连接时为 <c>null</c>。</returns>
    public async Task<ProjectInfo?> RefreshProjectAsync(CancellationToken ct)
    {
        if (_client == null || !_client.IsConnected) return null;

        ProjectInfo info = await _client.RequestAsync<ProjectInfo>("project.info", null, ct).ConfigureAwait(false);
        _revision = info.Revision;
        ApplyPaths(info.AffPath, info.Difficulty);
        RaiseState();
        return info;
    }

    /// <summary>拉取一次选择集，并处理换谱面/重新载入。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>最新的选择集。</returns>
    public async Task<IReadOnlyList<NoteRef>> RefreshSelectionAsync(CancellationToken ct)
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

    /// <summary>把变换结果交给 A+ 执行；AO 不写任何文件。</summary>
    /// <param name="values">要写入的弧坐标。</param>
    /// <param name="description">操作名（当前由 A+ 侧统一命名为“AO: 变换”）。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>变换结果。</returns>
    public async Task<TransformOutcome> ApplyArcValuesAsync(
        IReadOnlyList<ArcTransformOutput> values,
        string description,
        CancellationToken ct)
    {
        _ = description;

        if (_client == null || !_client.IsConnected) return TransformOutcome.Fail("尚未连接 Arcade-plus");
        if (values.Count == 0) return TransformOutcome.Fail("没有需要应用的变换结果");

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var request = new
            {
                Arcs = values.Select(v => new ArcValue
                {
                    Ordinal = v.Ordinal,
                    Timing = v.Timing,
                    EndTiming = v.EndTiming,
                    XStart = v.XStart,
                    YStart = v.YStart,
                    XEnd = v.XEnd,
                    YEnd = v.YEnd
                }).ToList()
            };

            EditResult result = await _client.RequestAsync<EditResult>("edit.setArcs", request, ct).ConfigureAwait(false);
            ApplyAppliedValues(result.Arcs);
            RaiseState();
            return new TransformOutcome(result.Applied > 0, values.Count, result.Applied, null);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>请求 A+ 撤销上一步。</summary>
    /// <param name="ct">取消标记。</param>
    public Task UndoAsync(CancellationToken ct) => SendSimpleAsync("undo", ct);

    /// <summary>请求 A+ 重做。</summary>
    /// <param name="ct">取消标记。</param>
    public Task RedoAsync(CancellationToken ct) => SendSimpleAsync("redo", ct);

    /// <summary>关闭连接并释放内部资源。</summary>
    /// <returns>释放完成的任务。</returns>
    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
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

    private void ApplySnapshot(SelectionSnapshot snapshot)
    {
        _revision = snapshot.Revision;
        ApplyPaths(snapshot.AffPath, snapshot.Difficulty);
        Selection = snapshot.Notes;
        RaiseState();
    }

    private void ApplyPaths(string? affPath, int difficulty)
    {
        string? folder = string.IsNullOrEmpty(affPath) ? null : Path.GetDirectoryName(affPath);
        bool changed = folder != Project.Folder || difficulty != Project.Difficulty || affPath != Project.AffPath;

        Project = new ProjectState(folder, difficulty, affPath, _revision);
        if (changed) Log?.Invoke($"工程：{folder ?? "(未打开)"}，难度 {Project.DifficultyDisplay}");
    }

    private void ApplyAppliedValues(IReadOnlyList<ArcValue> arcs)
    {
        if (arcs.Count == 0) return;

        List<NoteRef> updated = Selection.ToList();
        foreach (ArcValue value in arcs)
        {
            NoteRef? note = updated.FirstOrDefault(n => n.Kind == "arc" && n.Ordinal == value.Ordinal);
            if (note == null) continue;
            note.XStart = value.XStart;
            note.YStart = value.YStart;
            note.XEnd = value.XEnd;
            note.YEnd = value.YEnd;
        }

        Selection = updated;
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
        if (name != "chart.reloaded") return;

        _ = Task.Run(async () =>
        {
            try
            {
                ChartReloaded? reloaded = data.Deserialize<ChartReloaded>(Wire.Options);
                if (reloaded == null) return;

                await _op.WaitAsync().ConfigureAwait(false);
                try
                {
                    _revision = reloaded.Revision;
                    ApplyPaths(reloaded.AffPath, reloaded.Difficulty);
                }
                finally
                {
                    _op.Release();
                }

                RaiseState();
            }
            catch (Exception ex)
            {
                Log?.Invoke($"事件处理失败：{ex.Message}");
            }
        });
    }

    private void RaiseState() => _post(() => StateChanged?.Invoke(this, EventArgs.Empty));
}
