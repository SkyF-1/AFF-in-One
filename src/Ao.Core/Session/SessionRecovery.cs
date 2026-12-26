using System.Text.Json;
using Ao.Bridge;
using Ao.Bridge.V5;

namespace Ao.Core.Session;

/// <summary>可能已经执行的写请求没有可核对的回执。</summary>
public sealed class UnknownEditResultException(string reason)
    : BridgeException($"操作结果尚未确认，请先核对 A+ 谱面，避免重复操作。{reason}");

public sealed partial class ArcadeSession
{
    private string _host = "";
    private int _port;
    private CancellationTokenSource? _recovery;
    private bool _supportsReceipts;
    private sealed record PendingReceipt(string Host, int Port, string ChartId, string TransactionId);
    private PendingReceipt? _outstanding;

    internal bool SupportsBatchChildren { get; private set; }

    /// <summary>读取选择失败时暂停编辑，直到收到当前连接的新快照。</summary>
    public bool IsSynchronizing { get; private set; }

    /// <summary>意外断线后自动恢复，通知界面重新推送当前偏好。</summary>
    public event Action? Reconnected;

    private void PauseEditing(string error)
    {
        LastError = error;
        if (IsSynchronizing) return;
        IsSynchronizing = true;
        Log?.Invoke($"等待重新同步谱面。{error}");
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
            if (_supportsReceipts)
            {
                _outstanding = new PendingReceipt(_host, _port, chartId, id);
                if (client.IsConnected)
                {
                    using var check = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        status = await GetStatusAsync<T>(client, chartId, id, check.Token).ConfigureAwait(false);
                        _outstanding = null;
                    }
                    catch (Exception error) { Log?.Invoke($"暂时无法核对事务。{error.Message}"); }
                }
            }
            if (status?.State == "rejected") throw new BridgeException(status.Error ?? "A+ 已拒绝操作。");
            if (status?.State != "committed" || status.Result is null)
            {
                PauseEditing(ex.Message);
                throw new UnknownEditResultException(status?.Error ?? ex.Message);
            }
            result = status.Result;
            Log?.Invoke("已通过 A+ 回执确认操作完成。");
        }
        catch (BridgeException ex) when (ex.Message.StartsWith("rollback_failed:") || ex.Message.StartsWith("history_changed:"))
        {
            PauseEditing(ex.Message);
            throw new UnknownEditResultException(ex.Message);
        }

        // 已确认的写入不能被后续刷新失败改判为写入失败。
        try { await ReadSelectionAsync(client, ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            PauseEditing(ex.Message);
            Log?.Invoke("A+ 已完成操作，正在等待最新选择。");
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
        if (!_supportsReceipts || pending.ChartId != chartId || pending.Host != _host || pending.Port != _port)
        {
            _outstanding = null;
            Log?.Invoke("原谱面的操作结果无法确认，请在 A+ 中核对。未重发操作。");
            return;
        }
        var status = await GetStatusAsync<JsonElement>(client, chartId, pending.TransactionId, ct).ConfigureAwait(false);
        _outstanding = null;
        Log?.Invoke(status.State switch
        {
            "committed" => "已核对断线前的操作，A+ 已完成。",
            "rejected" => $"已核对断线前的操作，A+ 已拒绝。{status.Error}",
            _ => "未找到有效回执，请核对 A+ 谱面。未重发操作。"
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
                Log?.Invoke("与 A+ 的连接中断，正在尝试重新连接。");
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
                        if (attempt < 3) continue;
                        _recovery = null;
                        ResetConnection();
                        Log?.Invoke($"自动重连未成功，可手动连接。{ex.Message}");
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
