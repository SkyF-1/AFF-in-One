using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ao.Bridge;

/// <summary>
/// AO 与 Arcade-plus 之间的通信约定：本地回环 TCP + 行分隔 JSON。
/// </summary>
/// <remarks>
/// <para>
/// 请求：{ "Id": 1, "Method": "selection.get", "Params": { ... } }
/// 响应：{ "Id": 1, "Ok": true, "Result": { ... } } / { "Id": 1, "Ok": false, "Error": "..." }
/// 事件：{ "Event": "chart.changed", "Data": { ... } }
/// </para>
/// <para>
/// 所有消息都是一行 JSON，字段名使用 PascalCase。事件没有 <c>Id</c>，由服务器主动推送。
/// </para>
/// </remarks>
public static class Wire
{
    /// <summary>协议版本号，双方不一致时应视为不兼容。</summary>
    public const string Version = "ao-bridge-5";

    /// <summary>默认监听端口。</summary>
    public const int DefaultPort = 40513;

    /// <summary>序列化设置：保持字段名原样、忽略 <c>null</c>、反序列化时忽略大小写。</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>服务器返回 <c>Ok = false</c> 时抛出的异常，消息内容即服务器给出的原因。</summary>
public class BridgeException : Exception
{
    /// <summary>用服务器返回的错误文本构造异常。</summary>
    /// <param name="message">错误说明。</param>
    public BridgeException(string message) : base(message)
    {
    }

    /// <summary>保留底层异常，方便判断网络请求的失败阶段。</summary>
    protected BridgeException(string message, Exception cause) : base(message, cause) { }
}

/// <summary>网络错误。写入开始后，只有宿主回执才能说明命令是否执行。</summary>
public sealed class BridgeTransportException(string message, bool sent, Exception cause)
    : BridgeException(message, cause)
{
    /// <summary>发送已开始，无法排除宿主已经收到请求。</summary>
    public bool MayHaveBeenSent { get; } = sent;
    /// <summary>请求达到内部等待时限。</summary>
    public bool TimedOut => InnerException is TimeoutException;
}

/// <summary>
/// <c>ping</c> 的结果：判断 Arcade-plus 的主线程是否已经开始处理请求。
/// </summary>
/// <remarks>
/// <para>
/// 桥接端口在插件 <c>Awake</c> 阶段就会监听，但请求要等 Unity 主线程的
/// <c>Update</c> 调用 <c>Tick</c> 后才处理。因此只检查 TCP 可连会造成误判；
/// 能成功收到 <c>ping</c> 响应才说明主线程已经就绪。
/// </para>
/// <para>
/// <see cref="Tick"/> 与 <see cref="Ready"/> 是后加字段。旧版补丁不返回它们，
/// 反序列化结果为 <c>null</c>，调用方仍可把“收到响应”本身当作就绪信号。
/// </para>
/// </remarks>
public sealed class PingInfo
{
    /// <summary>协议版本。</summary>
    public string Version { get; set; } = "";

    /// <summary>补丁主线程已经执行的 <c>Tick</c> 次数；旧版补丁为 <c>null</c>。</summary>
    public long? Tick { get; set; }

    /// <summary>
    /// 编辑场景是否就绪（工程、选择、命令管理器都已存在）；旧版补丁为 <c>null</c>。
    /// </summary>
    public bool? Ready { get; set; }
}

