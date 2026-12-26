using Ao.Bridge.V5;

namespace Ao.Core.Session;

/// <summary>
/// 一次连接内的一次谱面加载。切难度、重载或失去连接都会结束此对象的生命周期。
/// 撤销、重做和保存保留身份。异步操作按实例核对，不能仅比较文件路径或物件编号。
/// </summary>
public sealed class ChartSession
{
    private readonly CancellationTokenSource _lifetime = new();

    internal ChartSession(string chartId)
    {
        ChartId = chartId;
        Ended = _lifetime.Token;
    }

    /// <summary>由当前宿主在载入时分配。</summary>
    public string ChartId { get; }

    /// <summary>供仍在计算的操作尽早结束。</summary>
    public CancellationToken Ended { get; }

    internal void End()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

/// <summary>一次编辑从读取到提交始终使用同一个会话和版本。</summary>
internal sealed record EditSnapshot(ChartSession Session, long Revision, IReadOnlyList<AffObjectDto> Objects)
{
    internal string ChartId => Session.ChartId;
}
