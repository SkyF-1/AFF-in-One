using Ao.Bridge;
using Ao.Bridge.V5;
using Ao.Core.Analysis.Fingering;

namespace Ao.Core.Session;

public sealed partial class ArcadeSession
{
    private bool _supportsFingeringPreview;

    /// <summary>预览期间皮肤或渲染器失效，宿主已撤销预览。</summary>
    public event Action<string>? FingeringPreviewFailed;

    /// <summary>临时预览同一版谱面的推荐手序。传 null 清除此连接的预览，不进入编辑历史。</summary>
    public async Task SetFingeringPreviewAsync(FingeringReport? report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ChartSession? chart = CurrentChart;
        if (report == null && chart == null) return;
        if (chart == null || !IsConnected) throw Changed();

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (chart != CurrentChart || chart.Ended.IsCancellationRequested) throw Changed();
            if (!_supportsFingeringPreview)
            {
                if (report == null) return;
                throw new BridgeException("手序预览需要 1.17.0 或更新的桥接补丁，请更新插件并重启 A+。");
            }

            const string method = "fingering.preview";
            if (report == null)
            {
                // 清理不依赖原分析版本，重新同步选择期间也应能关闭。
                if (IsConnected)
                    await _client!.RequestAsync(method, new { chart.ChartId, Enabled = false }, ct).ConfigureAwait(false);
                return;
            }

            BridgeClient client = RequireCurrent(chart);
            // 快照可能领先于最后一次选择轮询，宿主会在主线程再检查一次精确版本。
            if (report.ChartId != chart.ChartId || report.Revision < Revision) throw Changed();
            var notes = new List<FingeringPreviewNote>(report.Decisions.Count);
            foreach (FingeringDecision decision in report.Decisions)
            {
                ct.ThrowIfCancellationRequested();
                if (decision.Hand == Hand.Unassigned) continue;
                bool split = decision.CanUseEitherHand &&
                    decision.Contact.Kind is ContactKind.ArcTap or ContactKind.WideArcTap;
                int color = split ? 3 : decision.Hand == Hand.Left ? 1 : 2;
                foreach (ContactSegment segment in decision.Contact.Segments)
                    notes.Add(new(segment.Key.ObjectId, segment.Key.ArcTapIndex, color));
            }
            await client.RequestAsync(method, new
            {
                chart.ChartId, BaseRevision = report.Revision, Enabled = true, Notes = notes
            }, ct).ConfigureAwait(false);
        }
        finally { _op.Release(); }
    }
}
