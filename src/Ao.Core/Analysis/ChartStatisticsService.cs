using Ao.Bridge.V5;
using Ao.Core.Session;

namespace Ao.Core.Analysis;

/// <summary>
/// 从 Arcade-plus 读取统计快照并计算报告。
/// </summary>
/// <remarks>
/// 这一层只做协议 DTO 到统计快照的转换；真正的统计规则全部在
/// <see cref="ChartStatisticsCalculator"/> 里，界面不参与计算。
/// </remarks>
public sealed class ChartStatisticsService
{
    private readonly ArcadeSession _session;

    /// <summary>创建服务。</summary>
    /// <param name="session">已连接的 Arcade-plus 会话。</param>
    public ChartStatisticsService(ArcadeSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>读取当前谱面并计算统计报告。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>统计报告。</returns>
    /// <exception cref="Ao.Bridge.BridgeException">未连接、A+ 未加载谱面或插件版本过旧。</exception>
    public async Task<ChartStatisticsReport> LoadAsync(CancellationToken ct)
    {
        ChartStatisticsResult raw = await _session.GetChartStatisticsAsync(ct).ConfigureAwait(false);
        return ChartStatisticsCalculator.Compute(CreateSnapshot(raw));
    }

    /// <summary>把协议结果转换为统计快照；可单独用于测试或离线分析。</summary>
    /// <param name="raw">A+ 返回的协议结果。</param>
    /// <returns>统计快照。</returns>
    public static ChartStatisticsSnapshot CreateSnapshot(ChartStatisticsResult raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var timings = new List<ChartTimingSnapshot>();
        List<ChartObjectStatDto> rawObjects = raw.Objects ?? new List<ChartObjectStatDto>();
        var objects = new List<ChartObjectSnapshot>(rawObjects.Count);

        foreach (ChartObjectStatDto item in rawObjects)
        {
            ChartObjectKind kind = ParseKind(item.Kind);
            objects.Add(new ChartObjectSnapshot(
                kind,
                item.Timing,
                item.EndTiming,
                item.Track,
                item.ArcColor,
                item.LineType,
                item.CurveType,
                item.Effect,
                item.NoInput,
                item.Designant,
                item.IsVoid,
                item.IsVariousSizedArctap,
                item.JudgeTimings?.ToArray() ?? Array.Empty<int>(),
                item.ArcTapTimings?.ToArray() ?? Array.Empty<int>()));

            if (kind == ChartObjectKind.Timing)
            {
                timings.Add(new ChartTimingSnapshot(
                    item.Timing ?? 0,
                    item.Bpm ?? 0,
                    item.BeatsPerLine ?? 0));
            }
        }

        return new ChartStatisticsSnapshot(
            raw.AffPath,
            raw.Difficulty,
            raw.ChartLength,
            raw.AudioOffset,
            raw.TimingPointDensityFactor,
            raw.Metadata ?? new Dictionary<string, string>(),
            timings,
            objects);
    }

    private static ChartObjectKind ParseKind(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "tap" => ChartObjectKind.Tap,
        "hold" => ChartObjectKind.Hold,
        "arc" => ChartObjectKind.Arc,
        "timing" => ChartObjectKind.Timing,
        "camera" => ChartObjectKind.Camera,
        "scenecontrol" => ChartObjectKind.SceneControl,
        "timinggroup" => ChartObjectKind.TimingGroup,
        _ => ChartObjectKind.Unknown
    };
}
