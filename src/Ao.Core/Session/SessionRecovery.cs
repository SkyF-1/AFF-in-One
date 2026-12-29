using System.Text.Json;
using Ao.Bridge;
using Ao.Bridge.V6;

namespace Ao.Core.Session;

/// <summary>可能已经执行的写请求没有可核对的回执。</summary>
public sealed class UnknownEditResultException(BridgeFailure failure, Exception? cause = null)
    : BridgeException(failure, Ao.Bridge.TransactionState.Unknown, cause);

/// <summary>会话向界面发出的通知。类型与动态参数独立于显示文案。</summary>
public enum SessionEvent
{
    /// <summary>连接成功。</summary>
    Connected,
    /// <summary>编辑后需要完整刷新。</summary>
    RefreshRequired,
    /// <summary>新的选择快照已就绪。</summary>
    Synchronized,
    /// <summary>当前工程或难度变化。</summary>
    ProjectChanged,
    /// <summary>宿主未能完成异步打开。</summary>
    ChartOpenFailed,
    /// <summary>事件刷新失败。</summary>
    EventSyncFailed,
    /// <summary>暂停编辑，等待新快照。</summary>
    Synchronizing,
    /// <summary>当前无法核对回执。</summary>
    ReceiptUnavailable,
    /// <summary>查询回执确认已提交。</summary>
    CommitConfirmed,
    /// <summary>已提交，尚未取得最新选择。</summary>
    AwaitingSelection,
    /// <summary>原谱面无法继续核对。</summary>
    PreviousChartUnavailable,
    /// <summary>重连核对后确认已提交。</summary>
    PreviousCommitted,
    /// <summary>重连核对后确认已拒绝。</summary>
    PreviousRejected,
    /// <summary>重连后仍无法确认操作结果。</summary>
    PreviousUnknown,
    /// <summary>连接意外断开。</summary>
    ConnectionLost,
    /// <summary>自动重连失败。</summary>
    ReconnectFailed,
}

/// <summary>会话通知。错误保留原始异常类型，调用方在显示时格式化。</summary>
public sealed record SessionNotice(SessionEvent Kind, Exception? Error = null, string? Value = null, int Number = 0);

public sealed partial class ArcadeSession
{
    private string _host = "";
    private int _port;
    private CancellationTokenSource? _recovery;
    private sealed record PendingReceipt(string Host, int Port, string ChartId, string TransactionId);
    private PendingReceipt? _outstanding;

    /// <summary>读取选择失败时暂停编辑，直到收到当前连接的新快照。</summary>
    public bool IsSynchronizing { get; private set; }

    /// <summary>意外断线后自动恢复，通知界面重新推送当前偏好。</summary>
    public event Action? Reconnected;

    private void PauseEditing(Exception error)
    {
        LastError = error;
        if (IsSynchronizing) return;
        IsSynchronizing = true;
        Log?.Invoke(new(SessionEvent.Synchronizing, error));
        RaiseState();
    }

    private async Task SendHistoryAsync(string method, CancellationToken ct)
    {
        ChartSession chart = RequireEditable();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string id = Guid.NewGuid().ToString("N");
            await WriteOnceAsync<JsonElement>(RequireCurrent(chart), chart.ChartId, method, id,
                new { chart.ChartId, TransactionId = id }, ct).ConfigureAwait(false);
        }
        finally { _op.Release(); }
    }

    // 在 _op 内完成一次写入与核对。任何不确定的结果都只读回执，不重发写请求。
    private async Task<T> WriteOnceAsync<T>(BridgeClient client, string chartId, string method, string id,
        object request, CancellationToken ct)
    {
        T result;
        try
        {
            result = await client.RequestAsync<T>(method, request, ct).ConfigureAwait(false);
        }
        catch (BridgeTransportException ex) when (ex.MayHaveBeenSent)
        {
            TransactionStatus<T>? status = null;
            _outstanding = new PendingReceipt(_host, _port, chartId, id);
            if (client.IsConnected)
            {
                using var check = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    status = await GetStatusAsync<T>(client, chartId, id, check.Token).ConfigureAwait(false);
                    _outstanding = null;
                }
                catch (Exception error) { Log?.Invoke(new(SessionEvent.ReceiptUnavailable, error)); }
            }
            if (status?.ConfirmedState == TransactionState.Rejected)
                throw new BridgeException(status, TransactionState.Rejected);
            if (status?.ConfirmedState != TransactionState.Committed)
            {
                PauseEditing(ex);
                throw new UnknownEditResultException(status?.ErrorCode != null ? status : ex.Failure, ex);
            }
            result = status.Result!;
            Log?.Invoke(new(SessionEvent.CommitConfirmed));
        }
        catch (BridgeException ex) when (ex is not BridgeTransportException &&
            !ex.Failure.IsDefiniteRejection(ex.TransactionState))
        {
            PauseEditing(ex);
            throw new UnknownEditResultException(ex.Failure, ex);
        }

        // 已确认的写入不能被后续刷新失败改判为写入失败。
        try { await ReadSelectionAsync(client, ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            PauseEditing(ex);
            Log?.Invoke(new(SessionEvent.AwaitingSelection));
        }
        return result;
    }

    private static async Task<TransactionStatus<T>> GetStatusAsync<T>(BridgeClient client, string chartId,
        string id, CancellationToken ct)
    {
        var status = await client.RequestAsync<TransactionStatus<T>>("edit.status",
            new { ChartId = chartId, TransactionId = id }, ct).ConfigureAwait(false);
        if (status.ChartId != chartId || status.TransactionId != id) throw Changed();
        return status;
    }

    private async Task CheckOutstandingAsync(BridgeClient client, string chartId, CancellationToken ct)
    {
        if (_outstanding is not { } pending) return;
        if (pending.ChartId != chartId || pending.Host != _host || pending.Port != _port)
        {
            _outstanding = null;
            Log?.Invoke(new(SessionEvent.PreviousChartUnavailable));
            return;
        }
        var status = await GetStatusAsync<JsonElement>(client, chartId, pending.TransactionId, ct).ConfigureAwait(false);
        _outstanding = null;
        Log?.Invoke(status.ConfirmedState switch
        {
            TransactionState.Committed => new(SessionEvent.PreviousCommitted),
            TransactionState.Rejected => new(SessionEvent.PreviousRejected, new BridgeException(status, status.State)),
            _ => new(SessionEvent.PreviousUnknown)
        });
    }

    private void CancelRecovery()
    {
        _recovery?.Cancel();
        _recovery = null;
    }

    private async Task OnBridgeClosedAsync(BridgeClient source)
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (source != _client || Connection != ConnectionState.Connected) return;
            StopPolling();
            await source.DisposeAsync().ConfigureAwait(false);
            await _op.WaitAsync().ConfigureAwait(false);
            try
            {
                _client = null;
                ResetConnection(true);
                Log?.Invoke(new(SessionEvent.ConnectionLost));
                CancelRecovery();
                _recovery = new CancellationTokenSource();
                _ = RecoverAsync(_recovery);
            }
            finally { _op.Release(); }
        }
        finally { _lifecycle.Release(); }
    }

    private async Task RecoverAsync(CancellationTokenSource recovery)
    {
        CancellationToken token = recovery.Token;
        try
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                await Task.Delay(500 << attempt, token).ConfigureAwait(false);
                await _lifecycle.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (_recovery != recovery) return;
                    if (_disposeTask != null) { _recovery = null; return; }
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    try { await ConnectCoreAsync(_host, _port, true, timeout.Token).ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        if (attempt < 3 && ex is not BridgeException { Code: BridgeErrorCode.ProtocolMismatch }) continue;
                        _recovery = null;
                        ResetConnection();
                        Log?.Invoke(new(SessionEvent.ReconnectFailed, ex));
                        return;
                    }
                    _recovery = null;
                    _post(() => Reconnected?.Invoke());
                    return;
                }
                finally { _lifecycle.Release(); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { recovery.Dispose(); }
    }
}
