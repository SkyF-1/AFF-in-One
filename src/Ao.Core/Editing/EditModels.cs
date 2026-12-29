using Ao.Bridge.V6;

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

/// <summary>编辑失败的稳定原因。面向用户的文案由调用端提供。</summary>
public enum EditErrorCode
{
    /// <summary>成功。</summary>
    None,
    /// <summary>已有编辑正在执行。</summary>
    Busy,
    /// <summary>缺少可写入的变换结果。</summary>
    NoTransformValues,
    /// <summary>未选中 Arc。</summary>
    NoArcSelected,
    /// <summary>倍率不合法。</summary>
    InvalidScaleFactor,
    /// <summary>中心时间越界。</summary>
    InvalidScaleCenter,
    /// <summary>缩放后的起止顺序无效。</summary>
    InvalidTimeRange,
    /// <summary>缩放结果超出时间上限。</summary>
    TimeOverflow,
    /// <summary>没有可切分对象。</summary>
    NoSplittableArcs,
    /// <summary>间隔不合法。</summary>
    InvalidInterval,
    /// <summary>份数不合法。</summary>
    InvalidParts,
    /// <summary>不足以均分。参数为 Arc ID、时长和份数。</summary>
    ArcTooShort,
    /// <summary>非正时长的弧无法切分。</summary>
    NonPositiveDuration,
    /// <summary>未找到内部切点。</summary>
    NoSplitPoint,
    /// <summary>子物件缺少时间。</summary>
    MissingArcTapTime,
    /// <summary>子物件位于父弧外。参数为 ArcTap、Arc ID。</summary>
    ArcTapOutsideParent,
    /// <summary>子物件快照无效。</summary>
    InvalidChildSnapshot,
    /// <summary>子物件分页不完整。</summary>
    IncompleteChildPage,
    /// <summary>鼠标切分的快照过期。</summary>
    PointerSnapshotExpired,
    /// <summary>选中物件没有跨越指定切点。</summary>
    NoCrossingNotes,
    /// <summary>没有可吸附对象。</summary>
    NoDockableArcs,
    /// <summary>未选择基准组。</summary>
    MissingReference,
    /// <summary>缺少第二组基准。</summary>
    MissingSecondReference,
    /// <summary>基准的来源已变化。</summary>
    ReferenceChartChanged,
    /// <summary>未指定吸附的端点。</summary>
    NoEndpoint,
    /// <summary>基准组为空。</summary>
    EmptyReference,
    /// <summary>两条基准弧重叠。参数为这两条弧的 ID。</summary>
    OverlappingReferences,
    /// <summary>相邻基准弧不连续。参数为这两条弧的 ID。</summary>
    DiscontinuousReferences,
    /// <summary>基准物件缺失。参数为基准组名。</summary>
    MissingReferenceObjects
}

/// <summary>错误码及未格式化的参数。</summary>
public sealed record EditError(EditErrorCode Code, params object[] Arguments);

/// <summary>编辑计算或快照校验中止，保留结构化原因。</summary>
public sealed class EditValidationException(EditError error) : InvalidOperationException(error.Code.ToString())
{
    /// <summary>可由界面翻译的原因。</summary>
    public EditError Error { get; } = error;
}

/// <summary>一次编辑操作的结果。成功与失败只由结构化原因决定。</summary>
/// <param name="Requested">参与运算的 Arc 数量。</param>
/// <param name="Applied">实际修改或切分的 Arc 数量。</param>
/// <param name="Created">新建 Arc 数量。</param>
/// <param name="Error">失败原因。</param>
public sealed record EditOutcome(int Requested, int Applied, int Created, EditError? Error = null)
{
    /// <summary>是否成功。</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(false, nameof(Error))]
    public bool Success => Error == null;

    /// <summary>编辑结果码。</summary>
    public EditErrorCode ErrorCode => Error?.Code ?? EditErrorCode.None;

    /// <summary>构造一个失败结果。</summary>
    public static EditOutcome Fail(EditErrorCode code, params object[] arguments) =>
        new(0, 0, 0, new EditError(code, arguments));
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
    IReadOnlyList<long> ObjectIds);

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
