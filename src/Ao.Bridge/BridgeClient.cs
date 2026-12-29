using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Ao.Bridge;

/// <summary>
/// 与 Arcade-plus 的 AO 桥通信的客户端。
/// </summary>
/// <remarks>
/// 一个实例对应一条 TCP 连接：内部只有一条读循环，按请求 <c>Id</c> 匹配响应；
/// 服务器主动推送的事件通过 <see cref="EventReceived"/> 抛出。
/// 事件回调运行在后台线程，界面层需要自行切回 UI 线程。
/// </remarks>
public sealed class BridgeClient : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private readonly StreamReader _reader;
    private readonly NetworkStream _stream;
    private const int RequestTimeoutMs = 5000;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Task? _loop;
    private long _nextId;
    private int _closed;

    private BridgeClient(TcpClient tcp)
    {
        _tcp = tcp;
        NetworkStream stream = tcp.GetStream();
        _reader = new StreamReader(stream, new UTF8Encoding(false));
        _stream = stream;
    }

    /// <summary>收到服务器主动推送的事件时触发。</summary>
    /// <remarks>参数为事件名（如 <c>chart.changed</c>）和事件数据。回调在后台线程执行。</remarks>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>连接断开（或读循环结束）时触发。</summary>
    public event Action? Closed;

    /// <summary>当前连接是否仍然可用。</summary>
    public bool IsConnected => _closed == 0 && _tcp.Connected;

    /// <summary>连接到指定地址并启动读循环。</summary>
    /// <param name="host">主机名，通常为 <c>127.0.0.1</c>。</param>
    /// <param name="port">端口。</param>
    /// <param name="ct">连接超时/取消。</param>
    /// <returns>已连接的客户端实例。</returns>
    /// <exception cref="SocketException">无法建立连接。</exception>
    public static async Task<BridgeClient> ConnectAsync(string host, int port, CancellationToken ct)
    {
        BridgeClient client = await OpenSocketAsync(host, port, ct).ConfigureAwait(false);
        try
        {
            await client.HandshakeAsync(ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal async Task<PingInfo> HandshakeAsync(CancellationToken ct)
    {
        var ping = await RequestAsync<PingInfo>("ping", null, ct).ConfigureAwait(false);
        if (ping.Version != Wire.Version)
            throw new BridgeException(BridgeErrorCode.ProtocolMismatch, Wire.Version, ping.Version);
        return ping;
    }

    // 探测启动中的 Unity 时可在同一个套接字上重复握手，业务连接只从 ConnectAsync 返回。
    internal static async Task<BridgeClient> OpenSocketAsync(string host, int port, CancellationToken ct)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }

        var client = new BridgeClient(tcp);
        client._loop = Task.Run(client.ReadLoopAsync);
        return client;
    }

    /// <summary>发送请求并把结果反序列化为 <typeparamref name="T"/>。</summary>
    /// <typeparam name="T">结果 DTO 类型。</typeparam>
    /// <param name="method">方法名，见 <see cref="Wire"/> 中的说明。</param>
    /// <param name="args">参数对象；没有参数时传 <c>null</c>。</param>
    /// <param name="ct">取消标记；内部另有 5 秒超时。</param>
    /// <returns>服务器返回的结果。</returns>
    /// <exception cref="BridgeException">服务器返回 <c>Ok = false</c> 或连接已断开。</exception>
    /// <exception cref="OperationCanceledException">调用方取消。</exception>
    /// <exception cref="BridgeTransportException">请求超时、断线或回包不完整。</exception>
    public async Task<T> RequestAsync<T>(string method, object? args, CancellationToken ct)
    {
        JsonElement element = await RequestRawAsync(method, args, ct).ConfigureAwait(false);
        try
        {
            if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) throw new JsonException();
            return element.Deserialize<T>(Wire.Options) ?? throw new JsonException();
        }
        catch (JsonException ex)
        {
            throw new BridgeTransportException(method, true, ex);
        }
    }

    /// <summary>发送不关心返回值的请求。</summary>
    /// <param name="method">方法名。</param>
    /// <param name="args">参数对象；没有参数时传 <c>null</c>。</param>
    /// <param name="ct">取消标记；内部另有 5 秒超时。</param>
    /// <returns>请求完成的任务。</returns>
    public async Task RequestAsync(string method, object? args, CancellationToken ct)
    {
        await RequestRawAsync(method, args, ct).ConfigureAwait(false);
    }

    private async Task<JsonElement> RequestRawAsync(string method, object? args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsConnected) throw new BridgeTransportException(method, false, new IOException("Bridge disconnected"));
        long id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeoutMs);
        bool started = false;
        try
        {
            var envelope = new Dictionary<string, object?>
            {
                ["Id"] = id, ["Version"] = Wire.Version, ["Method"] = method,
                ["DeadlineUtcMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + RequestTimeoutMs
            };
            if (args != null) envelope["Params"] = args;
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, Wire.Options) + "\n");
            await _writeLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                timeout.Token.ThrowIfCancellationRequested();
                _pending[id] = tcs;
                if (!IsConnected) throw new IOException("Bridge disconnected");
                started = true;
                try { await _stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false); }
                catch
                {
                    // 行可能只发出一部分，绝不能在这条流上继续拼接请求。
                    _tcp.Close();
                    throw;
                }
            }
            finally { _writeLock.Release(); }

            return await tcs.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new BridgeTransportException(method, started, new TimeoutException(method, ex));
        }
        catch (OperationCanceledException ex) when (started &&
            method is "chart.open" or "edit.transaction" or "clipboard.cut" or "clipboard.paste" or "undo" or "redo")
        {
            throw new BridgeTransportException(method, true, ex);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            throw new BridgeTransportException(method, started, ex);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                string? line = await _reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                if (line == null) break;
                if (line.Length == 0) continue;

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }

                using (document)
                {
                    JsonElement root = document.RootElement;

                    if (root.TryGetProperty("Event", out JsonElement ev) && ev.ValueKind == JsonValueKind.String)
                    {
                        if (root.TryGetProperty("Data", out JsonElement data))
                        {
                            try
                            {
                                EventReceived?.Invoke(ev.GetString() ?? "", data.Clone());
                            }
                            catch
                            {
                                // 事件处理器的问题不应打断连接
                            }
                        }

                        continue;
                    }

                    if (root.TryGetProperty("Id", out JsonElement idEl) && idEl.TryGetInt64(out long id) &&
                        _pending.TryRemove(id, out TaskCompletionSource<JsonElement>? tcs))
                    {
                        if (root.TryGetProperty("Ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                        {
                            try
                            {
                                var failure = root.Deserialize<BridgeFailure>(Wire.Options);
                                if (failure?.ErrorCode == null) throw new JsonException();
                                tcs.TrySetException(new BridgeException(failure));
                            }
                            catch (JsonException ex)
                            {
                                // 不完整的失败包不能证明写入已被拒绝。
                                tcs.TrySetException(new IOException("Invalid bridge failure", ex));
                            }
                        }
                        else if (ok.ValueKind == JsonValueKind.True && root.TryGetProperty("Result", out JsonElement result))
                        {
                            tcs.TrySetResult(result.Clone());
                        }
                        else
                        {
                            tcs.TrySetException(new IOException("Invalid bridge response"));
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // 连接断开
        }
        finally
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                FailPending();
                try
                {
                    Closed?.Invoke();
                }
                catch
                {
                }
            }
        }
    }

    private void FailPending()
    {
        foreach (long id in _pending.Keys)
            if (_pending.TryRemove(id, out var pending)) pending.TrySetException(new IOException("Bridge disconnected"));
    }

    /// <summary>关闭连接、取消挂起请求，并等待读循环退出。</summary>
    /// <returns>释放完成的任务。</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }

            try
            {
                _tcp.Close();
            }
            catch
            {
            }

            FailPending();
        }

        if (_loop != null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        _reader.Dispose();
        // 连接关闭期间可能仍有发送者在 finally 中释放信号量。
        _tcp.Dispose();
        _cts.Dispose();
    }
}
