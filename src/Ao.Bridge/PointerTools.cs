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

/// <summary>A+ 当前鼠标工具状态。</summary>
public sealed class PointerToolState
{
    /// <summary>是否正在使用切分工具。</summary>
    public bool Splitting { get; set; }
}
