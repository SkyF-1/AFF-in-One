namespace Ao.Core.Transforms;

/// <summary>
/// 横坐标平移：把弧的起点和终点同时沿 X 方向移动给定值。
/// </summary>
/// <remarks>
/// 这是当前唯一内置的变换，也是新增变换的参考实现：
/// 只实现纯计算，其余事情（取当前值、提交给 A+、写回文本）都由 <see cref="TransformService"/> 负责。
/// </remarks>
public sealed class ShiftXTransform : IArcTransform
{
    /// <summary>参数键：方向（-1 左，+1 右）。</summary>
    public const string DirectionKey = "direction";

    /// <summary>参数键：水平距离（始终为正）。</summary>
    public const string DistanceKey = "distance";

    /// <inheritdoc />
    public string Id => "shift-x";

    /// <inheritdoc />
    public string DisplayName => "横坐标平移";

    /// <inheritdoc />
    public string Description => "把选中 Arc 的起点与终点水平移动给定距离。";

    /// <inheritdoc />
    public IReadOnlyList<TransformParameter> Parameters { get; } = new[]
    {
        new TransformParameter(
            DirectionKey,
            "方向",
            1,
            0,
            0,
            0,
            TransformParameterKind.Choice,
            new[] { new TransformChoice("左", -1), new TransformChoice("右", 1) }),
        new TransformParameter(DistanceKey, "距离", 0.05, 0, 10, 4)
    };

    /// <inheritdoc />
    public ArcTransformOutput Transform(ArcTransformInput input, IReadOnlyDictionary<string, double> parameters)
    {
        double direction = parameters.TryGetValue(DirectionKey, out double d) && d < 0 ? -1d : 1d;
        double distance = parameters.TryGetValue(DistanceKey, out double value) ? Math.Abs(value) : 0d;
        double delta = direction * distance;
        return new ArcTransformOutput(
            input.Ordinal,
            input.Timing,
            input.EndTiming,
            input.XStart + delta,
            input.YStart,
            input.XEnd + delta,
            input.YEnd);
    }
}

/// <summary>内置变换的注册表。新增变换时在这里加一项即可出现在界面上。</summary>
public static class TransformCatalog
{
    /// <summary>所有可用变换，按界面显示顺序排列。</summary>
    public static IReadOnlyList<IArcTransform> All { get; } = new IArcTransform[]
    {
        new ShiftXTransform()
    };
}
