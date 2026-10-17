namespace Ao.Core.Transforms;

/// <summary>一次变换的结果。</summary>
/// <param name="Success">A+ 是否成功应用了修改。</param>
/// <param name="Requested">参与计算的 arc 数量。</param>
/// <param name="Applied">A+ 实际修改的 arc 数量。</param>
/// <param name="Error">失败时的说明。</param>
public sealed record TransformOutcome(bool Success, int Requested, int Applied, string? Error)
{
    /// <summary>构造一个失败结果。</summary>
    /// <param name="error">失败原因。</param>
    /// <returns>失败结果。</returns>
    public static TransformOutcome Fail(string error) => new(false, 0, 0, error);
}

/// <summary>
/// 变换的业务入口：取当前选择 → 让变换计算 → 交给 A+ 执行 → 写回文本。
/// </summary>
/// <remarks>
/// 这里不出现任何界面代码，也不接触 aff 文件；界面只负责选择变换、填参数、调用 <see cref="ApplyAsync"/>。
/// 新增变换时不需要修改这个类。
/// </remarks>
public sealed class TransformService
{
    private readonly Session.ArcadeSession _session;

    /// <summary>用给定的会话创建服务。</summary>
    /// <param name="session">与 A+ 的会话。</param>
    public TransformService(Session.ArcadeSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>对当前选中的 arc 应用一次变换。</summary>
    /// <param name="transform">要应用的变换。</param>
    /// <param name="parameters">参数值，键为 <see cref="TransformParameter.Key"/>。</param>
    /// <param name="ct">取消标记。</param>
    /// <returns>变换结果。</returns>
    public async Task<TransformOutcome> ApplyAsync(
        IArcTransform transform,
        IReadOnlyDictionary<string, double> parameters,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transform);

        // 先取一次最新值，避免用过期快照计算。
        IReadOnlyList<Bridge.NoteRef> selection = await _session.RefreshSelectionAsync(ct).ConfigureAwait(false);

        var inputs = new List<ArcTransformInput>(selection.Count);
        foreach (Bridge.NoteRef note in selection)
        {
            if (note.Kind != "arc" || note.Ordinal < 0) continue;
            inputs.Add(new ArcTransformInput(
                note.Ordinal,
                note.Timing,
                note.EndTiming,
                note.XStart,
                note.YStart,
                note.XEnd,
                note.YEnd));
        }

        if (inputs.Count == 0)
        {
            return TransformOutcome.Fail("当前选中里没有可变换的 Arc（Tap / Hold / ArcTap 没有横坐标）。");
        }

        var outputs = new List<ArcTransformOutput>(inputs.Count);
        foreach (ArcTransformInput input in inputs)
        {
            outputs.Add(transform.Transform(input, parameters));
        }

        return await _session.ApplyArcValuesAsync(outputs, transform.DisplayName, ct).ConfigureAwait(false);
    }
}
