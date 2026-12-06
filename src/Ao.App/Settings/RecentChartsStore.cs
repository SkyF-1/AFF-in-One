using Ao.Core.Preferences;

namespace Ao.App.Settings;

/// <summary>
/// 最近打开过的谱面：只保存路径与时间，不保存谱面内容。
/// </summary>
/// <remarks>
/// 菜单里的次级列表会在打开菜单时重新扫描文件夹，因此即使不做版本迁移，
/// 新增或删除的 aff 文件也会立即反映出来；这里保存的条目只用于决定
/// 哪些文件夹应该出现在“最近所用谱面”里。
/// </remarks>
public sealed class RecentChartsState
{
    /// <summary>当前结构版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>结构版本。</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>按最近使用时间倒序排列的谱面路径。</summary>
    public List<RecentChartEntry> Entries { get; set; } = new();
}

/// <summary>一条最近使用记录。</summary>
public sealed class RecentChartEntry
{
    /// <summary>aff 文件的完整路径。</summary>
    public string AffPath { get; set; } = "";

    /// <summary>最近一次在 A+ 中载入的时间。</summary>
    public DateTimeOffset LastUsed { get; set; }
}

/// <summary>最近谱面列表的读写与排序。</summary>
public static class RecentChartsStore
{
    /// <summary>最多保留的记录数。</summary>
    public const int MaxEntries = 50;

    /// <summary>读取并规范化记录；文件损坏时沿用 <see cref="JsonFile{T}"/> 的备份行为。</summary>
    /// <param name="path">文件路径。</param>
    /// <param name="warning">需要显示给用户的警告；正常时为 <c>null</c>。</param>
    /// <returns>最近谱面状态。</returns>
    public static RecentChartsState Load(string path, out string? warning)
    {
        RecentChartsState state = JsonFile<RecentChartsState>.Load(path, out warning);
        state.Entries ??= new List<RecentChartEntry>();

        state.Entries = state.Entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.AffPath))
            .GroupBy(entry => entry.AffPath.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(entry => entry.LastUsed).First())
            .OrderByDescending(entry => entry.LastUsed)
            .Take(MaxEntries)
            .ToList();

        return state;
    }

    /// <summary>保存最近谱面列表。</summary>
    /// <param name="path">文件路径。</param>
    /// <param name="state">状态。</param>
    /// <returns>成功时为 <c>null</c>，失败时为错误说明。</returns>
    public static string? Save(string path, RecentChartsState state)
        => JsonFile<RecentChartsState>.Save(path, state);

    /// <summary>记录一次使用：同一路径只保留一条，并移到最前。</summary>
    /// <param name="state">状态。</param>
    /// <param name="affPath">aff 文件路径。</param>
    /// <param name="lastUsed">使用时间。</param>
    /// <returns>记录是否有变化。</returns>
    public static bool Touch(RecentChartsState state, string affPath, DateTimeOffset lastUsed)
    {
        if (string.IsNullOrWhiteSpace(affPath)) return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(affPath);
        }
        catch
        {
            return false;
        }

        int existing = state.Entries.FindIndex(entry =>
            string.Equals(entry.AffPath, fullPath, StringComparison.OrdinalIgnoreCase));

        if (existing >= 0) state.Entries.RemoveAt(existing);
        state.Entries.Insert(0, new RecentChartEntry { AffPath = fullPath, LastUsed = lastUsed });

        if (state.Entries.Count > MaxEntries)
        {
            state.Entries.RemoveRange(MaxEntries, state.Entries.Count - MaxEntries);
        }

        return true;
    }

    /// <summary>按最近使用时间返回出现过的文件夹。</summary>
    /// <param name="state">状态。</param>
    /// <returns>去重后的文件夹完整路径，最近使用的在前。</returns>
    public static IReadOnlyList<string> FolderOrder(RecentChartsState state)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (RecentChartEntry entry in state.Entries.OrderByDescending(entry => entry.LastUsed))
        {
            string? folder = Path.GetDirectoryName(entry.AffPath);
            if (string.IsNullOrEmpty(folder)) continue;
            if (seen.Add(folder)) result.Add(folder);
        }

        return result;
    }
}
