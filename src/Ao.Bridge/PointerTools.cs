namespace Ao.Bridge.V5;

/// <summary>鼠标切分请求；选择快照固定在本轮第一个切点。</summary>
public sealed class PointerSplitRequest
{
    /// <summary>本轮请求标识。</summary>
    public string RequestId { get; set; } = "";
    /// <summary>首个切点时的原始选择与谱面版本。</summary>
    public SelectionSnapshot Snapshot { get; set; } = new();
    /// <summary>所有待切分时间。</summary>
    public List<int> Timings { get; set; } = new();
}

/// <summary>同一时间只启用一种鼠标工具。</summary>
public enum PointerToolMode
{
    /// <summary>普通选择。</summary>
    Select,
    /// <summary>鼠标切分。</summary>
    Split,
    /// <summary>拖动 Arc 端点。</summary>
    Endpoint
}

/// <summary>A+ 当前鼠标工具状态。</summary>
public sealed class PointerToolState
{
    /// <summary>是否正在使用切分工具。</summary>
    public bool Splitting { get; set; }

    /// <summary>是否正在编辑端点，旧补丁不发送此字段。</summary>
    public bool EditingEndpoints { get; set; }

    /// <summary>当前工具。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PointerToolMode Mode => EditingEndpoints ? PointerToolMode.Endpoint :
        Splitting ? PointerToolMode.Split : PointerToolMode.Select;
}
