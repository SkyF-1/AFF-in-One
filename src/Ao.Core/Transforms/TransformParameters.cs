namespace Ao.Core.Transforms;

/// <summary>编辑参数类型。</summary>
public enum TransformParameterKind
{
    /// <summary>小数输入，微调步长 0.01。</summary>
    Number,

    /// <summary>整数输入，微调步长 1。</summary>
    Integer,

    /// <summary>单选枚举，使用勾选框呈现。</summary>
    Choice,

    /// <summary>多选标志枚举，使用勾选框呈现，值为各选项按位或。</summary>
    Flags
}

/// <summary>一个枚举选项及其对应值。</summary>
/// <param name="Label">显示文本。</param>
/// <param name="Value">传给业务层的数值。</param>
/// <param name="Description">可选的补充说明。</param>
public sealed record TransformChoice(string Label, double Value, string? Description = null);

/// <summary>一个可编辑参数：界面据此生成输入项。</summary>
/// <param name="Key">参数键。</param>
/// <param name="DisplayName">显示名称。</param>
/// <param name="DefaultValue">默认值。</param>
/// <param name="Minimum">最小值。</param>
/// <param name="Maximum">最大值。</param>
/// <param name="Decimals">建议显示的小数位数。</param>
/// <param name="Kind">参数类型。</param>
/// <param name="Choices">枚举参数的可选项。</param>
public sealed record TransformParameter(
    string Key,
    string DisplayName,
    double DefaultValue,
    double Minimum,
    double Maximum,
    int Decimals,
    TransformParameterKind Kind = TransformParameterKind.Number,
    IReadOnlyList<TransformChoice>? Choices = null);

/// <summary>写回 A+ 的一条 Arc 坐标结果。</summary>
/// <param name="Id">Arc 的稳定 ID。</param>
/// <param name="Timing">起始时间。</param>
/// <param name="EndTiming">结束时间。</param>
/// <param name="XStart">起点横坐标。</param>
/// <param name="YStart">起点纵坐标。</param>
/// <param name="XEnd">终点横坐标。</param>
/// <param name="YEnd">终点纵坐标。</param>
public readonly record struct ArcTransformOutput(
    long Id,
    int Timing,
    int EndTiming,
    double XStart,
    double YStart,
    double XEnd,
    double YEnd);

/// <summary>一次 Arc 坐标写回的结果。</summary>
/// <param name="Success">A+ 是否成功应用。</param>
/// <param name="Requested">请求修改的 Arc 数量。</param>
/// <param name="Applied">A+ 实际修改的 Arc 数量。</param>
/// <param name="Error">失败原因。</param>
public sealed record TransformOutcome(bool Success, int Requested, int Applied, string? Error)
{
    /// <summary>构造失败结果。</summary>
    public static TransformOutcome Fail(string error) => new(false, 0, 0, error);
}
