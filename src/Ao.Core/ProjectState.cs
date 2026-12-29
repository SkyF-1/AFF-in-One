namespace Ao.Core;

/// <summary>Arcade-plus 当前工程与谱面的快照。</summary>
/// <param name="Folder">工程文件夹；未打开工程时为 <c>null</c>。</param>
/// <param name="Difficulty">当前难度 0–4；未知为 -1。</param>
/// <param name="AffPath">当前 aff 完整路径。</param>
/// <param name="Revision">谱面修改版本号。</param>
public sealed record ProjectState(string? Folder, int Difficulty, string? AffPath, long Revision)
{
    /// <summary>空状态，表示尚未连接或 A+ 未打开工程。</summary>
    public static readonly ProjectState Empty = new(null, -1, null, -1);

    /// <summary>形如 <c>2 (Future)</c> 的难度描述。</summary>
    public string DifficultyDisplay => DescribeDifficulty(Difficulty);

    /// <summary>格式化指定难度，保留宿主的固定名称。</summary>
    public static string DescribeDifficulty(int difficulty) =>
        difficulty < 0 ? "-" : $"{difficulty} ({Name(difficulty)})";

    /// <summary>难度编号对应的名称。</summary>
    /// <param name="difficulty">0–4。</param>
    /// <returns>Past/Present/Future/Beyond/Eternal，未知时返回 <c>?</c>。</returns>
    public static string Name(int difficulty) => difficulty switch
    {
        0 => "Past",
        1 => "Present",
        2 => "Future",
        3 => "Beyond",
        4 => "Eternal",
        _ => "?"
    };
}

/// <summary>与 Arcade-plus 的连接状态。</summary>
public enum ConnectionState
{
    /// <summary>未连接。</summary>
    Disconnected,

    /// <summary>正在建立连接。</summary>
    Connecting,

    /// <summary>已连接。</summary>
    Connected,

    /// <summary>意外断线，正在重新建立连接。</summary>
    Reconnecting
}
