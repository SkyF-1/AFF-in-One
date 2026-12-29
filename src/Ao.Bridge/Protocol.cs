using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ao.Bridge;

/// <summary>
/// AO 与 Arcade-plus 之间的通信约定：本地回环 TCP + 行分隔 JSON。
/// </summary>
/// <remarks>
/// <para>
/// 请求：{ "Id": 1, "Version": "ao-bridge-6", "Method": "selection.get", "Params": { ... } }
/// 响应：{ "Id": 1, "Ok": true, "Result": { ... } } / { "Id": 1, "Ok": false, "ErrorCode": "InvalidRequest", "ErrorArgs": [] }
/// 事件：{ "Event": "chart.changed", "Data": { ... } }
/// </para>
/// <para>
/// 所有消息都是一行 JSON，字段名使用 PascalCase。事件没有 <c>Id</c>，由服务器主动推送。
/// </para>
/// </remarks>
public static class Wire
{
    /// <summary>协议版本号，双方不一致时应视为不兼容。</summary>
    public const string Version = "ao-bridge-6";

    /// <summary>默认监听端口。</summary>
    public const int DefaultPort = 40513;

    /// <summary>序列化设置：保持字段名原样、忽略 <c>null</c>、反序列化时忽略大小写。</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter<BridgeErrorCode>(allowIntegerValues: false),
            new JsonStringEnumConverter<TransactionState>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };
}

/// <summary>线路错误的结构化部分，Diagnostic 只供排障。</summary>
public class BridgeFailure
{
    /// <summary>跨进程稳定标识。成功回执不携带错误。</summary>
    public BridgeErrorCode? ErrorCode { get; init; }

    /// <summary>按错误码规定的顺序传递参数。</summary>
    public string[]? ErrorArgs { get; init; }

    /// <summary>原始异常，仅供诊断。</summary>
    public string? Diagnostic { get; init; }

    /// <summary>直接失败响应的写入状态。回执另有 State。</summary>
    public TransactionState? TransactionState { get; init; }

    /// <summary>状态矛盾时以保守结果处理，避免把未确认的写入当成失败。</summary>
    public bool IsDefiniteRejection(TransactionState? state) =>
        state == Ao.Bridge.TransactionState.Rejected &&
        ErrorCode is not (null or BridgeErrorCode.Unknown or BridgeErrorCode.RollbackFailed or
            BridgeErrorCode.HistoryChanged or BridgeErrorCode.ResultUnconfirmed or BridgeErrorCode.InvalidResponse);
}

/// <summary>桥接错误。Message 用于排障，调用方只按 Code、TransactionState 和异常类型分支。</summary>
public class BridgeException : Exception
{
    /// <summary>结构化失败信息。</summary>
    public BridgeFailure Failure { get; }
    /// <summary>稳定错误码。</summary>
    public BridgeErrorCode Code => Failure.ErrorCode ?? BridgeErrorCode.Unknown;
    /// <summary>格式化所需参数。</summary>
    public IReadOnlyList<string> ErrorArgs => Failure.ErrorArgs ?? [];
    /// <summary>直接响应或回执中的写入状态。</summary>
    public TransactionState? TransactionState { get; }

    /// <summary>本地状态检查失败。</summary>
    public BridgeException(BridgeErrorCode code, params string[] args)
        : this(new BridgeFailure { ErrorCode = code, ErrorArgs = args }) { }

    /// <summary>从响应或回执中保留原始错误和状态。</summary>
    public BridgeException(BridgeFailure failure, TransactionState? state = null, Exception? cause = null)
        : base(failure.Diagnostic ?? failure.ErrorCode?.ToString() ?? nameof(BridgeErrorCode.Unknown), cause)
    {
        Failure = failure;
        TransactionState = state ?? failure.TransactionState;
    }
}

/// <summary>网络错误。写入开始后，只有宿主回执才能说明命令是否执行。</summary>
public sealed class BridgeTransportException(string method, bool sent, Exception cause)
    : BridgeException(new BridgeFailure { ErrorCode = BridgeErrorCode.TransportFailure,
        ErrorArgs = [method], Diagnostic = cause.Message }, cause: cause)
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
/// </remarks>
public sealed class PingInfo
{
    /// <summary>协议版本。</summary>
    public string Version { get; set; } = "";

    /// <summary>补丁主线程已经执行的 <c>Tick</c> 次数。</summary>
    public long Tick { get; set; }

    /// <summary>
    /// 编辑场景是否就绪（工程、选择、命令管理器都已存在）。
    /// </summary>
    public bool Ready { get; set; }
}

