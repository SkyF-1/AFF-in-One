using Ao.Bridge;
using Ao.Bridge.V5;
using Ao.Core.Session;

namespace Ao.Core.Analysis.Fingering;

/// <summary>从 A+ 当前谱面读取包含未保存修改的快照，分析手序并核对结果版本。</summary>
public sealed class FingeringService
{
    private readonly ArcadeSession _session;

    /// <summary>使用已有连接进行只读分析。</summary>
    public FingeringService(ArcadeSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>在后台分析一次全谱快照。切换谱面或修改内容后不返回旧结果。</summary>
    public async Task<FingeringReport> LoadAsync(FingeringOptions? options = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_session.IsConnected) throw new BridgeException("尚未连接 Arcade-plus");
        if (_session.IsLoading) throw new BridgeException("正在加载谱面，请稍后再试。");
        ChartSession chart = _session.CurrentChart ?? throw new BridgeException("A+ 尚未加载谱面。");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, chart.Ended);
        CancellationToken token = lifetime.Token;

        NavigationSnapshot snapshot = await _session.ReadNavigationAsync<NavigationSnapshot>(
            "navigation.snapshot", null, token).ConfigureAwait(false);
        RequireCurrent();
        FingeringReport report = await Task.Run(
            () => FingeringAnalyzer.Analyze(snapshot, options, token), token).ConfigureAwait(false);

        // 本地选择轮询可能落后于快照，返回前向宿主核实同一谱面的实际版本。
        NavigationState state = await _session.ReadNavigationAsync<NavigationState>(
            "navigation.state", null, token).ConfigureAwait(false);
        RequireCurrent();
        if (!state.ChartLoaded || state.ChartId != snapshot.ChartId || state.Revision != snapshot.Revision)
            throw new BridgeException("谱面已变化，请重新分析手序。");
        return report;

        void RequireCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (!_session.IsConnected || _session.IsLoading || _session.CurrentChart != chart ||
                snapshot.ChartId != chart.ChartId || snapshot.Revision < 0 || _session.Revision > snapshot.Revision)
                throw new BridgeException("谱面已变化，请重新分析手序。");
        }
    }
}
