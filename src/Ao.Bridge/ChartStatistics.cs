namespace Ao.Bridge.V5;

/// <summary><c>chart.statistics</c> 请求。</summary>
public sealed class ChartStatisticsRequest
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";
}

/// <summary>
/// 一个参与统计的 AFF 物件。
/// </summary>
/// <remarks>
/// 音弧点（ArcTap）不单独列出，而是挂在所属音弧的 <see cref="ArcTapTimings"/> 上，
/// 这样客户端可以直接得到音弧与音弧点的从属关系。
/// </remarks>
public sealed class ChartObjectStatDto
{
    /// <summary>对象类型：tap/hold/arc/timing/camera/scenecontrol/timinggroup。</summary>
    public string Kind { get; set; } = "";

    /// <summary>起始时间；容器对象可以为空。</summary>
    public int? Timing { get; set; }

    /// <summary>结束时间；仅 Hold、Arc 有值。</summary>
    public int? EndTiming { get; set; }

    /// <summary>轨道；仅 Tap、Hold 有值。</summary>
    public int? Track { get; set; }

    /// <summary>音弧颜色编号；仅 Arc 有值。</summary>
    public int? ArcColor { get; set; }

    /// <summary>音弧线型：false/true/designant；仅 Arc 有值。</summary>
    public string? LineType { get; set; }

    /// <summary>音弧曲线类型；仅 Arc 有值。</summary>
    public string? CurveType { get; set; }

    /// <summary>音弧特效名；仅 Arc 有值。</summary>
    public string? Effect { get; set; }

    /// <summary>时间组属性文本；仅 TimingGroup 有值。</summary>
    public string? Attributes { get; set; }

    /// <summary>BPM；仅 Timing 有值。</summary>
    public double? Bpm { get; set; }

    /// <summary>每线拍数；仅 Timing 有值。</summary>
    public double? BeatsPerLine { get; set; }

    /// <summary>所属时间组是否为无输入组。</summary>
    public bool NoInput { get; set; }

    /// <summary>是否为装饰音弧（Designant）。</summary>
    public bool Designant { get; set; }

    /// <summary>音弧是否为虚态（线型 true）。</summary>
    public bool IsVoid { get; set; }

    /// <summary>是否为特殊音弧点（A+ 会额外生成一个点击点）。</summary>
    public bool IsVariousSizedArctap { get; set; }

    /// <summary>A+ 计算出的判定点时间；仅 Hold、Arc 有值。</summary>
    public List<int> JudgeTimings { get; set; } = new();

    /// <summary>音弧上挂载的音弧点时间；仅 Arc 有值。</summary>
    public List<int> ArcTapTimings { get; set; } = new();
}

/// <summary><c>chart.statistics</c> 结果：当前谱面的原始统计快照。</summary>
public sealed class ChartStatisticsResult
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>当前修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>当前 aff 路径。</summary>
    public string? AffPath { get; set; }

    /// <summary>当前难度编号。</summary>
    public int Difficulty { get; set; } = -1;

    /// <summary>A+ 是否已经加载谱面。</summary>
    public bool ChartLoaded { get; set; }

    /// <summary>曲长（毫秒）。</summary>
    public int ChartLength { get; set; }

    /// <summary>音频偏移。</summary>
    public int AudioOffset { get; set; }

    /// <summary>判定线密度因子。</summary>
    public double TimingPointDensityFactor { get; set; } = 1;

    /// <summary>aff 中的附加元信息，例如标题、曲师、谱师。</summary>
    public Dictionary<string, string> Metadata { get; set; } = new();

    /// <summary>谱面中的全部物件。</summary>
    public List<ChartObjectStatDto> Objects { get; set; } = new();
}
