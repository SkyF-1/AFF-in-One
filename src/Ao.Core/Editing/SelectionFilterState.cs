using Ao.Bridge.V6;

namespace Ao.Core.Editing;

/// <summary>类型筛选的时间区间和勾选状态；筛选结果不会缩小原区间。</summary>
public sealed class SelectionFilterState
{
    private string? _selectionKey;

    /// <summary>建立区间的谱面会话。</summary>
    public string ChartId { get; private set; } = "";
    /// <summary>区间起点（含）。</summary>
    public int? TimingFrom { get; private set; }
    /// <summary>区间终点（含）。</summary>
    public int? TimingTo { get; private set; }
    /// <summary>勾选的音符类型。</summary>
    public IReadOnlySet<string> Kinds { get; private set; } = new HashSet<string>();
    /// <summary>是否已建立有效区间。</summary>
    public bool HasRange => TimingFrom.HasValue && TimingTo.HasValue;

    /// <summary>是否是支持筛选的顶层音符。</summary>
    public static bool IsNote(AffObjectDto note) => note.Kind is "tap" or "hold" or "arc";

    /// <summary>音符必须完整落入闭区间；长条缺少结束时间时不纳入。</summary>
    public static bool IsContained(AffObjectDto note, int from, int to)
    {
        if (!IsNote(note) || note.Timing is not int start) return false;
        int? end = note.Kind == "tap" ? start : note.EndTiming;
        return start >= from && end is int finish && finish >= start && finish <= to;
    }

    /// <summary>忽略选择顺序，但识别物件和时间边界的变化。</summary>
    public static string SelectionKey(IEnumerable<AffObjectDto> notes)
        => string.Join("|", notes.OrderBy(n => n.Id)
            .Select(n => $"{n.Id}:{n.Kind}:{n.Timing}:{n.EndTiming}"));

    /// <summary>跟随外部选择变化重建区间和勾选状态。</summary>
    public void Observe(bool connected, string chartId, IReadOnlyList<AffObjectDto> selection)
    {
        if (!connected || ChartId != chartId)
        {
            Reset();
            if (!connected) return;
            ChartId = chartId;
        }

        string key = SelectionKey(selection);
        if (_selectionKey == key) return;
        _selectionKey = key;
        List<AffObjectDto> notes = selection.Where(IsNote).Where(n => n.Timing.HasValue).ToList();
        TimingFrom = notes.Count == 0 ? null : notes.Min(n => n.Timing!.Value);
        TimingTo = notes.Count == 0 ? null : notes.Max(n => n.EndTiming ?? n.Timing!.Value);
        Kinds = notes.Select(n => n.Kind).ToHashSet();
    }

    /// <summary>记录本工具的结果，保留原区间以及用户勾选但没有匹配物件的类型。</summary>
    public void AcceptFilteredSelection(IReadOnlyList<AffObjectDto> selection, IEnumerable<string> kinds)
    {
        _selectionKey = SelectionKey(selection);
        Kinds = kinds.ToHashSet();
    }

    /// <summary>扩展或反选后按结果重建区间，保留筛选类型以支持空结果再次反选。</summary>
    public void AcceptOperationSelection(IReadOnlyList<AffObjectDto> selection, IEnumerable<string> kinds)
    {
        List<AffObjectDto> notes = selection.Where(IsNote).Where(n => n.Timing.HasValue).ToList();
        TimingFrom = notes.Count == 0 ? null : notes.Min(n => n.Timing!.Value);
        TimingTo = notes.Count == 0 ? null : notes.Max(n => n.EndTiming ?? n.Timing!.Value);
        AcceptFilteredSelection(selection, kinds);
    }

    private void Reset()
    {
        ChartId = "";
        TimingFrom = TimingTo = null;
        Kinds = new HashSet<string>();
        _selectionKey = null;
    }
}
