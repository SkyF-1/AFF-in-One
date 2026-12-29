namespace Ao.Core.Analysis;

/// <summary>统计用的 AFF 物件类型。</summary>
public enum ChartObjectKind
{
    /// <summary>未知类型。</summary>
    Unknown,

    /// <summary>单键。</summary>
    Tap,

    /// <summary>音轨（长按）。</summary>
    Hold,

    /// <summary>音弧。</summary>
    Arc,

    /// <summary>时间点。</summary>
    Timing,

    /// <summary>摄像机。</summary>
    Camera,

    /// <summary>场景控制。</summary>
    SceneControl,

    /// <summary>时间组。</summary>
    TimingGroup
}

/// <summary>
/// 一个物件的统计快照。
/// </summary>
/// <remarks>
/// 音弧点不单独列出，而是通过所属音弧的 <see cref="ArcTapTimings"/> 表示。
/// 判定点时间由 A+ 计算，AO 只负责汇总。
/// </remarks>
public sealed record ChartObjectSnapshot(
    ChartObjectKind Kind,
    int? Timing,
    int? EndTiming,
    int? Track,
    int? ArcColor,
    string? LineType,
    string? CurveType,
    string? Effect,
    bool NoInput,
    bool Designant,
    bool IsVoid,
    bool IsVariousSizedArctap,
    IReadOnlyList<int> JudgeTimings,
    IReadOnlyList<int> ArcTapTimings)
{
    /// <summary>是否是可参与判定的音弧（排除无输入组与装饰音弧）。</summary>
    public bool IsJudgedArc => Kind == ChartObjectKind.Arc && !NoInput && !Designant;
}

/// <summary>一个时间点。</summary>
public sealed record ChartTimingSnapshot(int Timing, double Bpm, double BeatsPerLine);

/// <summary>统计计算所需的谱面原始快照。</summary>
public sealed record ChartStatisticsSnapshot(
    string? AffPath,
    int Difficulty,
    int ChartLength,
    int AudioOffset,
    double TimingPointDensityFactor,
    IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyList<ChartTimingSnapshot> Timings,
    IReadOnlyList<ChartObjectSnapshot> Objects);

/// <summary>树形统计中的一个节点。</summary>
/// <param name="NameKey">显示名资源键。</param>
/// <param name="ObjectCount">物件数量（AFF 语句数）。</param>
/// <param name="NoteCount">物量（A+ 判定点数量）。</param>
/// <param name="Children">子节点。</param>
public sealed record StatisticsTreeNode(
    string NameKey,
    long ObjectCount,
    long NoteCount,
    IReadOnlyList<StatisticsTreeNode> Children)
{
    /// <summary>显示名。</summary>
    public string Name => Loc.Get(NameKey);
}

/// <summary>分布表中的一行。</summary>
/// <param name="LabelKey">行名资源键或原始曲线类型。</param>
/// <param name="Primary">第一列的数值。</param>
/// <param name="Secondary">第二列的数值；没有第二列时为 <c>null</c>。</param>
/// <param name="Argument">轨道或颜色编号。</param>
/// <param name="IsLiteral">曲线类型等原始字段直接展示。</param>
public sealed record StatisticsDistributionItem(string LabelKey, long Primary, long? Secondary,
    int? Argument = null, bool IsLiteral = false)
{
    /// <summary>行名。</summary>
    public string Label => IsLiteral ? LabelKey : Argument is int value ? Loc.Format(LabelKey, value) : Loc.Get(LabelKey);
}

/// <summary>一个分布分组。</summary>
/// <param name="TitleKey">分组标题资源键。</param>
/// <param name="PrimaryLabelKey">第一列标题资源键。</param>
/// <param name="SecondaryLabelKey">第二列标题资源键；为 <c>null</c> 时不显示第二列。</param>
/// <param name="Items">数据行。</param>
public sealed record StatisticsDistribution(
    string TitleKey,
    string PrimaryLabelKey,
    string? SecondaryLabelKey,
    IReadOnlyList<StatisticsDistributionItem> Items)
{
    /// <summary>分组标题。</summary>
    public string Title => Loc.Get(TitleKey);
    /// <summary>第一列标题。</summary>
    public string PrimaryLabel => Loc.Get(PrimaryLabelKey);
    /// <summary>第二列标题。</summary>
    public string? SecondaryLabel => SecondaryLabelKey == null ? null : Loc.Get(SecondaryLabelKey);
}

/// <summary>谱面统计报告：供任意前端直接展示的不可变结果。</summary>
/// <param name="Title">谱面标题；AFF 元信息中没有时为空。</param>
/// <param name="Artist">曲师；AFF 元信息中没有时为空。</param>
/// <param name="ChartDesigner">谱师；AFF 元信息中没有时为空。</param>
/// <param name="AffPath">aff 路径。</param>
/// <param name="Difficulty">难度编号。</param>
/// <param name="ChartLength">曲长（毫秒）。</param>
/// <param name="AudioOffset">音频偏移。</param>
/// <param name="TimingPointDensityFactor">判定线密度因子。</param>
/// <param name="TimingPointCount">时间点数量。</param>
/// <param name="TimingGroupCount">时间组数量。</param>
/// <param name="BpmMin">最低 BPM；没有时间点时为 <c>null</c>。</param>
/// <param name="BpmMax">最高 BPM；没有时间点时为 <c>null</c>。</param>
/// <param name="TotalObjects">全部物件数（含控制物件）。</param>
/// <param name="TotalNoteObjects">可判定物件数（Tap/Hold/Arc/ArcTap）。</param>
/// <param name="TotalNotes">总物量。</param>
/// <param name="AverageNotesPerSecond">平均每秒物量。</param>
/// <param name="PeakNotesPerSecond">1 秒窗口内的峰值物量。</param>
/// <param name="PeakWindowStart">峰值窗口的起始毫秒。</param>
/// <param name="FirstObjectTiming">第一个可判定物件的开始时间。</param>
/// <param name="LastObjectEndTiming">最后一个可判定物件的结束时间。</param>
/// <param name="NoInputObjectCount">无输入组中的物件数（含音弧点）。</param>
/// <param name="NoInputExcludedNotes">无输入组排除的物量。</param>
/// <param name="DesignantArcCount">装饰音弧数量。</param>
/// <param name="DesignantArcTapCount">装饰音弧上的音弧点数量。</param>
/// <param name="DesignantExcludedNotes">装饰音弧排除的物量。</param>
/// <param name="StatementTree">按语句排列的树。</param>
/// <param name="FeatureTree">按特征排列的树。</param>
/// <param name="Distributions">附加分布。</param>
public sealed record ChartStatisticsReport(
    string? Title,
    string? Artist,
    string? ChartDesigner,
    string? AffPath,
    int Difficulty,
    int ChartLength,
    int AudioOffset,
    double TimingPointDensityFactor,
    int TimingPointCount,
    int TimingGroupCount,
    double? BpmMin,
    double? BpmMax,
    long TotalObjects,
    long TotalNoteObjects,
    long TotalNotes,
    double AverageNotesPerSecond,
    double PeakNotesPerSecond,
    int PeakWindowStart,
    int? FirstObjectTiming,
    int? LastObjectEndTiming,
    long NoInputObjectCount,
    long NoInputExcludedNotes,
    long DesignantArcCount,
    long DesignantArcTapCount,
    long DesignantExcludedNotes,
    IReadOnlyList<StatisticsTreeNode> StatementTree,
    IReadOnlyList<StatisticsTreeNode> FeatureTree,
    IReadOnlyList<StatisticsDistribution> Distributions)
{
    /// <summary>被排除在物量之外的判定点总数。</summary>
    public long ExcludedNoteCount => NoInputExcludedNotes + DesignantExcludedNotes;
}
