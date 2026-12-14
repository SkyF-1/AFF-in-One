using Ao.Bridge.V5;

namespace Ao.Core.Editing;

/// <summary>谱面选择操作。</summary>
public enum SelectionOperation
{
    /// <summary>向时间较早的一侧扩展。</summary>
    Before,
    /// <summary>向时间较晚的一侧扩展。</summary>
    After,
    /// <summary>在勾选类型的全谱范围内反选。</summary>
    Invert,
    /// <summary>全选谱面音符。</summary>
    All,
    /// <summary>选中全谱中勾选类型的物件。</summary>
    SameTypes,
    /// <summary>清空选择。</summary>
    Clear
}

/// <summary>基于快照计算选择集，Arc 与其子 ArcTap 始终成组处理。</summary>
public static class SelectionOperations
{
    /// <summary>计算区间筛选结果。</summary>
    public static HashSet<long> Filter(IReadOnlyList<AffObjectDto> objects,
        IReadOnlyCollection<string> kinds, int from, int to)
    {
        var ids = objects.Where(n => kinds.Contains(n.Kind) && SelectionFilterState.IsContained(n, from, to))
            .Select(n => n.Id).ToHashSet();
        var arcs = objects.Where(n => n.Kind == "arc" && ids.Contains(n.Id)).Select(n => n.Id).ToHashSet();
        ids.UnionWith(objects.Where(n => n.Kind == "arctap" && n.ParentId is long parent && arcs.Contains(parent))
            .Select(n => n.Id));
        return ids;
    }

    /// <summary>扩展保留原选择；反选只交换勾选类型，组内任一成员已选即视为整组已选。</summary>
    public static HashSet<long> Apply(SelectionOperation operation, IReadOnlyList<AffObjectDto> objects,
        IReadOnlyList<AffObjectDto> selection, IReadOnlyCollection<string> kinds)
    {
        if (operation == SelectionOperation.Clear) return new HashSet<long>();
        if (operation is SelectionOperation.All or SelectionOperation.SameTypes)
            return Filter(objects, operation == SelectionOperation.All ? new[] { "tap", "hold", "arc" } : kinds,
                int.MinValue, int.MaxValue);
        var selected = selection.Select(n => n.Id).ToHashSet();
        var result = selected.ToHashSet();
        var anchors = selection.Where(SelectionFilterState.IsNote).Where(n => n.Timing.HasValue).ToList();
        if (operation != SelectionOperation.Invert && anchors.Count == 0) return result;
        int start = anchors.Count == 0 ? 0 : anchors.Min(n => n.Timing!.Value);
        int end = anchors.Count == 0 ? 0 : anchors.Max(n => n.EndTiming ?? n.Timing!.Value);
        var children = objects.Where(n => n.Kind == "arctap" && n.ParentId.HasValue)
            .ToLookup(n => n.ParentId!.Value, n => n.Id);

        foreach (AffObjectDto note in objects.Where(n => SelectionFilterState.IsNote(n) && kinds.Contains(n.Kind)))
        {
            var group = new List<long> { note.Id };
            if (note.Kind == "arc") group.AddRange(children[note.Id]);
            bool alreadySelected = group.Any(selected.Contains);
            if (operation == SelectionOperation.Invert)
            {
                if (alreadySelected) result.ExceptWith(group);
                else result.UnionWith(group);
            }
            else if (alreadySelected || (operation == SelectionOperation.Before
                ? SelectionFilterState.IsContained(note, int.MinValue, start)
                : SelectionFilterState.IsContained(note, end, int.MaxValue)))
            {
                result.UnionWith(group);
            }
        }
        return result;
    }
}
