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
public sealed class BridgeException : Exception
{
    /// <summary>用服务器返回的错误文本构造异常。</summary>
    /// <param name="message">错误说明。</param>
    public BridgeException(string message) : base(message)
    {
    }
}

