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
    public const string Version = "ao-bridge-3";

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

/// <summary><c>project.info</c> 的结果：当前工程与谱面的位置。</summary>
public sealed class ProjectInfo
{
    /// <summary>工程文件夹（Arcade-plus 当前打开的自制谱目录）。</summary>
    public string? Folder { get; set; }

    /// <summary>当前难度编号 0–4；未打开工程时为 -1。</summary>
    public int Difficulty { get; set; } = -1;

    /// <summary>当前难度对应的 aff 完整路径。</summary>
    public string? AffPath { get; set; }

    /// <summary>A+ 是否已经加载了谱面。</summary>
    public bool ChartLoaded { get; set; }

    /// <summary>谱面载入版本号；每次 A+ 重新载入谱面都会递增。</summary>
    public int Revision { get; set; }
}

/// <summary>一个被选中的物件在 A+ 侧的身份与当前值。</summary>
public sealed class NoteRef
{
    /// <summary>该物件在 A+ 对应列表中的序号（arc/tap/hold）；arctap 为父 arc 的序号。</summary>
    public int Ordinal { get; set; } = -1;

    /// <summary>物件类型：<c>tap</c>/<c>hold</c>/<c>arc</c>/<c>arctap</c>。</summary>
    public string Kind { get; set; } = "unknown";

    /// <summary>起始时间（毫秒）。</summary>
    public int Timing { get; set; }

    /// <summary>结束时间（毫秒）；非长条等于 <see cref="Timing"/>。</summary>
    public int EndTiming { get; set; }

    /// <summary>轨道 0–5；非 tap/hold 为 -1。</summary>
    public int Track { get; set; }

    /// <summary>起点横坐标；仅 arc 有效。</summary>
    public double XStart { get; set; }

    /// <summary>起点纵坐标；仅 arc 有效。</summary>
    public double YStart { get; set; }

    /// <summary>终点横坐标；仅 arc 有效。</summary>
    public double XEnd { get; set; }

    /// <summary>终点纵坐标；仅 arc 有效。</summary>
    public double YEnd { get; set; }

    /// <summary>是否有可用的序号（能否在文本中定位）。</summary>
    public bool Mapped { get; set; }
}

/// <summary><c>selection.get</c> 的结果：当前选择集与谱面位置。</summary>
public sealed class SelectionSnapshot
{
    /// <summary>谱面载入版本号。</summary>
    public int Revision { get; set; }

    /// <summary>当前 aff 路径。</summary>
    public string? AffPath { get; set; }

    /// <summary>当前难度编号。</summary>
    public int Difficulty { get; set; }

    /// <summary>选中的物件，顺序与 A+ 选择集一致。</summary>
    public List<NoteRef> Notes { get; set; } = new();
}

/// <summary>一条 arc 的序号、时间与横坐标。</summary>
public sealed class ArcValue
{
    /// <summary>该 arc 在 A+ <c>Chart.Arcs</c> 中的下标。</summary>
    public int Ordinal { get; set; }

    /// <summary>起始时间（毫秒），用于身份校验。</summary>
    public int Timing { get; set; }

    /// <summary>结束时间（毫秒），用于身份校验。</summary>
    public int EndTiming { get; set; }

    /// <summary>起点横坐标。</summary>
    public double XStart { get; set; }

    /// <summary>起点纵坐标。</summary>
    public double YStart { get; set; }

    /// <summary>终点横坐标。</summary>
    public double XEnd { get; set; }

    /// <summary>终点纵坐标。</summary>
    public double YEnd { get; set; }
}

/// <summary><c>chart.arcs</c> 的结果：整份谱面的 arc 数值表。</summary>
public sealed class ArcTable
{
    /// <summary>谱面载入版本号。</summary>
    public int Revision { get; set; }

    /// <summary>所有 arc 的当前值。</summary>
    public List<ArcValue> Arcs { get; set; } = new();
}

/// <summary><c>edit.shiftX</c> 的结果。</summary>
public sealed class EditResult
{
    /// <summary>实际应用了修改的 arc 数量。</summary>
    public int Applied { get; set; }

    /// <summary>因没有序号而被跳过的物件数量。</summary>
    public int Skipped { get; set; }

    /// <summary>修改后的 arc 数值，AO 用它回写文本。</summary>
    public List<ArcValue> Arcs { get; set; } = new();
}

/// <summary><c>chart.changed</c> 事件：A+ 内存中发生变化的 arc（只含变化的项）。</summary>
public sealed class ChartChanged
{
    /// <summary>谱面载入版本号。</summary>
    public int Revision { get; set; }

    /// <summary>发生变化的 arc。</summary>
    public List<ArcValue> Arcs { get; set; } = new();
}

/// <summary><c>chart.reloaded</c> 事件：A+ 换了谱面或重新载入了同一份谱面。</summary>
public sealed class ChartReloaded
{
    /// <summary>新的谱面载入版本号。</summary>
    public int Revision { get; set; }

    /// <summary>当前 aff 路径。</summary>
    public string? AffPath { get; set; }

    /// <summary>当前难度编号。</summary>
    public int Difficulty { get; set; } = -1;
}

/// <summary><c>ping</c> 的结果。</summary>
public sealed class Pong
{
    /// <summary>服务器报告的协议版本。</summary>
    public string Version { get; set; } = "";
}
