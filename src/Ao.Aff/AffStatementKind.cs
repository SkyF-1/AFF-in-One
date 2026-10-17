namespace Ao.Aff;

/// <summary>
/// aff 语句类型，与 Arcade-plus 的 AffTypeChecker 判定保持一致。
/// </summary>
/// <remarks>
/// 无关键字的语句是 <see cref="Tap"/>；其余按关键字精确匹配，大小写敏感。
/// 例如 <c>Hold(...)</c> 会被视为 <see cref="Unknown"/>。
/// </remarks>
public enum AffStatementKind
{
    /// <summary>普通单点，写作 <c>(time, track);</c>，没有关键字。</summary>
    Tap = 0,

    /// <summary>长按，写作 <c>hold(start, end, track);</c>。</summary>
    Hold,

    /// <summary>BPM/小节长度变化，写作 <c>timing(time, bpm, beatsPerLine);</c>。</summary>
    Timing,

    /// <summary>弧，写作 <c>arc(...)</c>，可带方括号子事件。</summary>
    Arc,

    /// <summary>弧上单点，只能作为 arc 的子事件出现。</summary>
    ArcTap,

    /// <summary>摄像机事件。</summary>
    Camera,

    /// <summary>场景控制事件。</summary>
    SceneControl,

    /// <summary>时间组容器，内部包含一组语句。</summary>
    TimingGroup,

    /// <summary>语法上合法、但 A+ 不认识的关键字；A+ 会忽略它并给出一条警告。</summary>
    Unknown
}

/// <summary>语句类型的判定与显示辅助。</summary>
public static class AffStatementKinds
{
    /// <summary>由关键字判定语句类型；<c>null</c> 表示无关键字，即 tap。</summary>
    /// <param name="keyword">原文关键字，可为 <c>null</c>。</param>
    /// <returns>对应的语句类型；无法识别时返回 <see cref="AffStatementKind.Unknown"/>。</returns>
    public static AffStatementKind FromKeyword(string? keyword)
    {
        return keyword switch
        {
            null => AffStatementKind.Tap,
            "hold" => AffStatementKind.Hold,
            "timing" => AffStatementKind.Timing,
            "arc" => AffStatementKind.Arc,
            "arctap" => AffStatementKind.ArcTap,
            "camera" => AffStatementKind.Camera,
            "scenecontrol" => AffStatementKind.SceneControl,
            "timinggroup" => AffStatementKind.TimingGroup,
            _ => AffStatementKind.Unknown
        };
    }

    /// <summary>
    /// 是否参与全局 StatementIndex 编号。
    /// </summary>
    /// <remarks>
    /// tap/hold/arc/camera/scenecontrol/timing 以及 timinggroup 容器参与编号；
    /// arctap 属于父 arc，不单独编号；未知语句不编号，因为 A+ 会忽略它们。
    /// </remarks>
    public static bool IsAddressable(AffStatementKind kind)
    {
        return kind is AffStatementKind.Tap
            or AffStatementKind.Hold
            or AffStatementKind.Timing
            or AffStatementKind.Arc
            or AffStatementKind.Camera
            or AffStatementKind.SceneControl
            or AffStatementKind.TimingGroup;
    }

    /// <summary>与 A+ 桥协议里的 kind 字段一致。</summary>
    /// <summary>转换为桥协议中使用的类型名（小写英文）。</summary>
    /// <param name="kind">语句类型。</param>
    /// <returns>如 <c>"tap"</c>、<c>"scenecontrol"</c>；未知类型返回 <c>"unknown"</c>。</returns>
    public static string ToWireName(AffStatementKind kind)
    {
        return kind switch
        {
            AffStatementKind.Tap => "tap",
            AffStatementKind.Hold => "hold",
            AffStatementKind.Timing => "timing",
            AffStatementKind.Arc => "arc",
            AffStatementKind.ArcTap => "arctap",
            AffStatementKind.Camera => "camera",
            AffStatementKind.SceneControl => "scenecontrol",
            AffStatementKind.TimingGroup => "timinggroup",
            _ => "unknown"
        };
    }

    /// <summary>转换为界面显示用的名称。</summary>
    /// <param name="kind">语句类型。</param>
    /// <returns>如 <c>"Arc"</c>、<c>"TimingGroup"</c>。</returns>
    public static string ToDisplayName(AffStatementKind kind)
    {
        return kind switch
        {
            AffStatementKind.Tap => "Tap",
            AffStatementKind.Hold => "Hold",
            AffStatementKind.Timing => "Timing",
            AffStatementKind.Arc => "Arc",
            AffStatementKind.ArcTap => "ArcTap",
            AffStatementKind.Camera => "Camera",
            AffStatementKind.SceneControl => "SceneControl",
            AffStatementKind.TimingGroup => "TimingGroup",
            _ => "Unknown"
        };
    }
}
