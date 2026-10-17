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
    private readonly StreamWriter _writer;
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
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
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
    /// <exception cref="OperationCanceledException">超时或被取消。</exception>
    public async Task<T> RequestAsync<T>(string method, object? args, CancellationToken ct)
    {
        JsonElement element = await RequestRawAsync(method, args, ct).ConfigureAwait(false);
        T? value = element.Deserialize<T>(Wire.Options);
        if (value is null) throw new BridgeException($"{method} 返回空结果");
        return value;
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
        if (!IsConnected) throw new BridgeException("未连接到 Arcade-plus");

        long id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            var envelope = new Dictionary<string, object?> { ["Id"] = id, ["Method"] = method };
            if (args != null) envelope["Params"] = args;

            string json = JsonSerializer.Serialize(envelope, Wire.Options);

            await _writeLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                await _writer.WriteAsync(json.AsMemory(), timeout.Token).ConfigureAwait(false);
                await _writer.WriteAsync("\n".AsMemory(), timeout.Token).ConfigureAwait(false);
                await _writer.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            using CancellationTokenRegistration reg = timeout.Token.Register(() => tcs.TrySetCanceled(timeout.Token));
            return await tcs.Task.ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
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
                        bool ok = !root.TryGetProperty("Ok", out JsonElement okEl) || okEl.ValueKind != JsonValueKind.False;
                        if (!ok)
                        {
                            string message = root.TryGetProperty("Error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.String
                                ? errEl.GetString() ?? "未知错误"
                                : "未知错误";
                            tcs.TrySetException(new BridgeException(message));
                        }
                        else if (root.TryGetProperty("Result", out JsonElement result))
                        {
                            tcs.TrySetResult(result.Clone());
                        }
                        else
                        {
                            tcs.TrySetResult(default);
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
                foreach (var kv in _pending)
                {
                    kv.Value.TrySetException(new BridgeException("连接已断开"));
                }

                _pending.Clear();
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

            foreach (var kv in _pending)
            {
                kv.Value.TrySetCanceled();
            }

            _pending.Clear();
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
        _writer.Dispose();
        _tcp.Dispose();
        _writeLock.Dispose();
        _cts.Dispose();
    }
}
