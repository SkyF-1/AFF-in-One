namespace Ao.Bridge;

/// <summary>
/// 等待 Arcade-plus 桥接主线程真正就绪。
/// </summary>
/// <remarks>
/// <para>
/// 端口在插件 <c>Awake</c> 阶段就会监听，但请求要等 Unity 主线程的
/// <c>Update</c> 调用 <c>Tick</c> 后才处理。只检查 TCP 可连会造成误判：
/// 连接建立了，<c>chart.info</c> 却超时。
/// </para>
/// <para>
/// <c>ping</c> 本身走主线程队列，因此收到它的响应才代表 A+ 已经能处理请求。
/// 本类会复用同一条连接反复 ping，单次超时不重建 TCP。
/// </para>
/// </remarks>
public static class BridgeProbe
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PingTimeout = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>反复 ping，直到收到响应或超时。</summary>
    /// <param name="host">主机名。</param>
    /// <param name="port">端口。</param>
    /// <param name="timeout">总等待时间。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>就绪时的 ping 结果；超时或取消时为 <c>null</c>。</returns>
    public static async Task<PingInfo?> WaitForReadyAsync(
        string host,
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        BridgeClient? client = null;

        try
        {
            while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (client == null || !client.IsConnected)
                    {
                        await DisposeQuietlyAsync(client).ConfigureAwait(false);
                        client = null;

                        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        connectTimeout.CancelAfter(ConnectTimeout);
                        client = await BridgeClient.OpenSocketAsync(host, port, connectTimeout.Token)
                            .ConfigureAwait(false);
                    }

                    using var pingTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    pingTimeout.CancelAfter(PingTimeout);
                    return await client.HandshakeAsync(pingTimeout.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested) return null;
                    // 单次连接或 ping 超时：主线程可能还没开始 Tick，继续轮询。
                }
                catch (BridgeException ex) when (ex.Code == BridgeErrorCode.ProtocolMismatch) { throw; }
                catch
                {
                    // 连接被重置、服务端返回错误或 JSON 异常：重建连接再试。
                    await DisposeQuietlyAsync(client).ConfigureAwait(false);
                    client = null;
                }

                try
                {
                    await Task.Delay(RetryInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }

            return null;
        }
        finally
        {
            await DisposeQuietlyAsync(client).ConfigureAwait(false);
        }
    }

    private static async Task DisposeQuietlyAsync(BridgeClient? client)
    {
        if (client == null) return;

        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // 探测连接清理失败不影响调用方。
        }
    }
}
