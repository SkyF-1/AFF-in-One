namespace Ao.Core.Transforms;

/// <summary>
/// 一个“变换”：把一条弧的当前值算成新的值。
/// </summary>
/// <remarks>
/// 变换只做纯计算，不联网、不写文件、不碰界面。
/// 需要新功能（旋转、缩放、镜像……）时，实现这个接口并注册到 <see cref="TransformCatalog"/> 即可，
/// 界面与写回流程都不需要修改。
/// </remarks>
public interface IArcTransform
{
    /// <summary>稳定的机器标识，用于持久化与协议。</summary>
    string Id { get; }

    /// <summary>界面显示名称。</summary>
    string DisplayName { get; }

    /// <summary>一句话说明这个变换做什么、有什么限制。</summary>
    string Description { get; }

    /// <summary>这个变换需要的参数，界面据此生成输入项。</summary>
    IReadOnlyList<TransformParameter> Parameters { get; }

    /// <summary>计算一条弧的新值。</summary>
    /// <param name="input">弧的当前值。</param>
    /// <param name="parameters">参数值，键为 <see cref="TransformParameter.Key"/>。</param>
    /// <returns>变换后的值；序号与时间保持不变。</returns>
    ArcTransformOutput Transform(ArcTransformInput input, IReadOnlyDictionary<string, double> parameters);
}

/// <summary>变换输入：一条弧的序号、时间与四个坐标。</summary>
/// <param name="Ordinal">arc 在 A+ <c>Chart.Arcs</c> 中的下标。</param>
/// <param name="Timing">起始时间（毫秒）。</param>
/// <param name="EndTiming">结束时间（毫秒）。</param>
/// <param name="XStart">起点横坐标。</param>
/// <param name="YStart">起点纵坐标。</param>
/// <param name="XEnd">终点横坐标。</param>
/// <param name="YEnd">终点纵坐标。</param>
public readonly record struct ArcTransformInput(
    int Ordinal,
    int Timing,
    int EndTiming,
    double XStart,
    double YStart,
    double XEnd,
    double YEnd);

/// <summary>变换输出：与输入同构，坐标已更新。</summary>
/// <param name="Ordinal">arc 序号。</param>
/// <param name="Timing">起始时间（不应改变）。</param>
/// <param name="EndTiming">结束时间（不应改变）。</param>
/// <param name="XStart">新的起点横坐标。</param>
/// <param name="YStart">新的起点纵坐标。</param>
/// <param name="XEnd">新的终点横坐标。</param>
/// <param name="YEnd">新的终点纵坐标。</param>
public readonly record struct ArcTransformOutput(
    int Ordinal,
    int Timing,
    int EndTiming,
    double XStart,
    double YStart,
    double XEnd,
    double YEnd);

/// <summary>参数类型：数字输入或固定选项。</summary>
public enum TransformParameterKind
{
    /// <summary>数值输入框。</summary>
    Number,

    /// <summary>下拉选项。</summary>
    Choice
}

/// <summary>一个选项及其对应值。</summary>
/// <param name="Label">显示文本。</param>
/// <param name="Value">传给变换的数值。</param>
public sealed record TransformChoice(string Label, double Value);

/// <summary>一个可编辑参数：界面用它生成输入框，变换用它取值。</summary>
/// <param name="Key">参数键，传给 <see cref="IArcTransform.Transform"/>。</param>
/// <param name="DisplayName">显示名称。</param>
/// <param name="DefaultValue">默认值。</param>
/// <param name="Minimum">最小值。</param>
/// <param name="Maximum">最大值。</param>
/// <param name="Decimals">建议显示的小数位数。</param>
/// <param name="Kind">参数类型。</param>
/// <param name="Choices">当 <paramref name="Kind"/> 为 <see cref="TransformParameterKind.Choice"/> 时的选项。</param>
public sealed record TransformParameter(
    string Key,
    string DisplayName,
    double DefaultValue,
    double Minimum,
    double Maximum,
    int Decimals,
    TransformParameterKind Kind = TransformParameterKind.Number,
    IReadOnlyList<TransformChoice>? Choices = null);
