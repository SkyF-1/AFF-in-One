using Ao.Bridge.V5;

namespace Ao.Core.Editing;

/// <summary>“变换”下的具体操作。</summary>
public enum TransformEditKind
{
    /// <summary>按 X/Y 偏移量平移。</summary>
    Translate,

    /// <summary>以指定毫秒为中心缩放时间。</summary>
    ScaleTime
}

/// <summary>“切分”下的具体操作。</summary>
public enum SplitEditKind
{
    /// <summary>按 A+ 当前节拍细分位置切分。</summary>
    BeatSubdivision,

    /// <summary>从起点开始按固定毫秒间隔切分。</summary>
    ByInterval,

    /// <summary>按持续时间等分。</summary>
    ByParts
}

/// <summary>“批量吸附”的基准数量。</summary>
public enum DockEditKind
{
    /// <summary>一组基准，按时间采样基准路径。</summary>
    Single,

    /// <summary>两组基准，起点和终点分别吸附。</summary>
    Dual
}

/// <summary>Arc 的端点标志。</summary>
[Flags]
public enum ArcEndpoint
{
    /// <summary>不选择任何端点。</summary>
    None = 0,

    /// <summary>起点端。</summary>
    Start = 1,

    /// <summary>终点端。</summary>
    End = 2,

    /// <summary>两端。</summary>
    Both = Start | End
}

/// <summary>双基准时两组基准的角色轮换方式。</summary>
public enum DockCycleMode
{
    /// <summary>相邻操作 Arc 的起止基准对调，在两组基准间来回跳。</summary>
    PingPong,

    /// <summary>所有操作 Arc 都从第一基准出发，到第二基准结束。</summary>
    OneWay
}

/// <summary>一次编辑操作的结果。</summary>
/// <param name="Success">A+ 是否成功应用。</param>
/// <param name="Requested">参与运算的 Arc 数量。</param>
/// <param name="Applied">实际修改或切分的 Arc 数量。</param>
/// <param name="Created">新建 Arc 数量。</param>
/// <param name="Error">失败原因。</param>
public sealed record EditOutcome(
    bool Success,
    int Requested,
    int Applied,
    int Created,
    string? Error)
{
    /// <summary>构造一个失败结果。</summary>
    /// <param name="error">失败原因。</param>
    /// <returns>失败结果。</returns>
    public static EditOutcome Fail(string error) => new(false, 0, 0, 0, error);
}

/// <summary>
/// 一组基准 Arc。列表按时间排序，且时间上不允许重叠。
/// </summary>
/// <param name="ChartId">创建基准组时的谱面加载身份。</param>
/// <param name="Name">用户可见名称。</param>
/// <param name="Arcs">加入列表时的 Arc 快照。</param>
/// <param name="ObjectIds">用于在 A+ 中重新读取和选中的稳定 ID。</param>
public sealed record DockReferenceGroup(
    string ChartId,
    string Name,
    IReadOnlyList<ArcObjectData> Arcs,
    IReadOnlyList<long> ObjectIds)
{
    /// <summary>用于列表显示的摘要。</summary>
    public string Summary
    {
        get
        {
            if (Arcs.Count == 0) return "空";
            return $"{Arcs.Count} 个 Arc · {Arcs[0].Timing}–{Arcs[^1].EndTiming} ms";
        }
    }
}

/// <summary>一次批量吸附操作的输入。</summary>
/// <param name="Kind">单基准或双基准。</param>
/// <param name="Endpoints">单基准时吸附哪些端点。</param>
/// <param name="CycleMode">双基准时两组基准的角色如何轮换。</param>
/// <param name="References">基准组；双基准时至少需要两组。</param>
public sealed record DockRequest(
    DockEditKind Kind,
    ArcEndpoint Endpoints,
    DockCycleMode CycleMode,
    IReadOnlyList<DockReferenceGroup> References);

/// <summary>一个二维坐标。</summary>
/// <param name="X">横坐标。</param>
/// <param name="Y">纵坐标。</param>
public readonly record struct ArcPoint(double X, double Y);
