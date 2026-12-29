using Ao.Bridge;
using Ao.Core.Analysis.Fingering;
using Ao.Core.Session;

namespace Ao.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ChartSession? _fingeringChart;
    private long _fingeringRevision;
    private CancellationTokenSource? _fingeringCancellation;
    private volatile Task _fingeringTask = Task.CompletedTask;

    /// <summary>当前谱面是否开启手序预览，包括正在计算的阶段。</summary>
    public bool IsFingeringPreview => _fingeringChart != null;

    /// <summary>在 A+ 中显示或清除当前谱面的手序。</summary>
    public RelayCommand ToggleFingeringPreviewCommand { get; }

    private bool CanToggleFingeringPreview() => !_stopping.IsCancellationRequested &&
        (IsFingeringPreview || (!Busy && _session.IsConnected && !_session.IsLoading &&
            DisplayedChart != null && DisplayedChart == _session.CurrentChart));

    private void ToggleFingeringPreview()
    {
        if (!CanToggleFingeringPreview()) return;
        QueueFingeringPreview(_fingeringChart ?? DisplayedChart!, !IsFingeringPreview);
    }

    private void SetFingeringChart(ChartSession? chart)
    {
        if (Set(ref _fingeringChart, chart, nameof(IsFingeringPreview)))
            ToggleFingeringPreviewCommand.RaiseCanExecuteChanged();
    }

    private void ResetFingeringPreview()
    {
        _fingeringCancellation?.Cancel();
        SetFingeringChart(null);
    }

    private void SynchronizeFingeringPreview()
    {
        if (_fingeringChart is not { } chart) return;
        if (!_session.IsConnected || _session.IsLoading || _session.CurrentChart != chart)
            ResetFingeringPreview();
        else if (_session.Revision > _fingeringRevision)
            QueueFingeringPreview(chart, enabled: true, debounce: true);
    }

    private void OnFingeringPreviewFailed(BridgeFailure error)
    {
        ChartSession? chart = _session.CurrentChart;
        Task source = _fingeringTask;
        PostWhileRunning(() =>
        {
            if (chart == null || chart != _session.CurrentChart || chart != _fingeringChart || source != _fingeringTask) return;
            ResetFingeringPreview();
            Log.Append(Loc.Format("Hands.HandPreviewStopped", BridgeText.Describe(error)));
        });
    }

    private void QueueFingeringPreview(ChartSession chart, bool enabled, bool debounce = false)
    {
        _fingeringCancellation?.Cancel();
        var request = CancellationTokenSource.CreateLinkedTokenSource(_stopping, chart.Ended);
        _fingeringCancellation = request;
        _fingeringRevision = _session.Revision;
        SetFingeringChart(enabled ? chart : null);
        _fingeringTask = UpdateFingeringPreviewAsync(_fingeringTask, chart, request, enabled, debounce);
    }

    private async Task UpdateFingeringPreviewAsync(Task previous, ChartSession chart,
        CancellationTokenSource request, bool enabled, bool debounce)
    {
        CancellationToken token = request.Token;
        bool Current() => !token.IsCancellationRequested && chart == _session.CurrentChart && _session.IsConnected;
        bool applying = false;
        try
        {
            // 计算可以抢先取消。已发给 A+ 的开关请求按顺序完成，避免关闭后旧请求又恢复预览。
            await previous;
            if (!Current()) return;
            FingeringReport? report = null;
            if (enabled)
            {
                if (debounce) await Task.Delay(250, token);
                report = await new FingeringService(_session).LoadAsync(ct: token);
                if (!Current()) return;
                _fingeringRevision = report.Revision;
            }
            applying = enabled;
            await _session.SetFingeringPreviewAsync(report, _stopping);
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            if (applying && ex is BridgeTransportException { MayHaveBeenSent: true })
            {
                // 宿主可能已经着色。清理请求排在启用请求之后，失败时保留可重试的关闭入口。
                try { await _session.SetFingeringPreviewAsync(null, _stopping); }
                catch (Exception clearError)
                {
                    if (Current()) Log.Append(Loc.Format("Hands.HandPreviewStatusUnknownTryClosing", BridgeText.Describe(clearError)));
                    return;
                }
                if (!Current()) return;
            }
            if (enabled && ex is BridgeException)
            {
                // A+ 可能已在发出改谱通知之前拒绝过期结果。只在确实有更新版本时重算。
                try { await _session.RefreshSelectionAsync(token); }
                catch (Exception) { /* 保留原来的预览错误。 */ }
                if (!Current()) return;
                if (_session.Revision > _fingeringRevision)
                {
                    SynchronizeFingeringPreview();
                    return;
                }
            }
            SetFingeringChart(enabled ? null : chart);
            Log.Append(enabled ? Loc.Format("Hands.HandPreviewFailed", BridgeText.Describe(ex)) : Loc.Format("Hands.CouldNotCloseHandPreviewTry", BridgeText.Describe(ex)));
        }
        finally
        {
            if (_fingeringCancellation == request) _fingeringCancellation = null;
            request.Dispose();
        }
    }
}
