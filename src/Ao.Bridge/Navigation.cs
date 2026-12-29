namespace Ao.Bridge.V6;

/// <summary>导航的轻量运行状态；时间统一为 AFF 谱面时间，不是音频时间。</summary>
public sealed class NavigationState
{
    /// <summary>当前 A+ 节拍吸附开关。</summary>
    public bool BeatlineEnabled { get; set; }
    /// <summary>当前细分密度，为零时不请求网格。</summary>
    public double BeatlineDensity { get; set; }
    /// <summary>A+ 音符流速设置，30 对应 1.0；与播放倍率无关。</summary>
    public int NoteVelocity { get; set; }
    /// <summary>A+ 距离换算使用的基准 BPM。</summary>
    public double BaseBpm { get; set; } = 100;
    /// <summary>判定线前方的原生剔除距离。</summary>
    public double ForwardDistance { get; set; } = 100000;
    /// <summary>用于导航纵向卷轴的当前时间组。</summary>
    public string ScrollGroup { get; set; } = "";
    /// <summary>当前时间组音符剔除区间的开始；无界时为空。</summary>
    public double? VisibleFrom { get; set; }
    /// <summary>当前时间组音符剔除区间的结束；无界时为空。</summary>
    public double? VisibleTo { get; set; }
    /// <summary>当前谱面载入会话的标识。</summary>
    public string ChartId { get; set; } = "";
    /// <summary>谱面修改版本。</summary>
    public long Revision { get; set; }
    /// <summary>A+ 是否已加载谱面。</summary>
    public bool ChartLoaded { get; set; }
    /// <summary>AFF 谱面时间，单位毫秒。</summary>
    public int Timing { get; set; }
    /// <summary>扣除谱面音频偏移后的曲长，单位毫秒。</summary>
    public int Length { get; set; }
    /// <summary>A+ 是否正在播放。</summary>
    public bool Playing { get; set; }
    /// <summary>A+ 当前播放速度倍率。</summary>
    public double Speed { get; set; } = 1;
}

/// <summary>同一主线程时刻取得的导航快照，包含未保存的修改。</summary>
public sealed class NavigationSnapshot
{
    /// <summary>导航布局数据版本；4 包含当前时间组的卷轴速度映射。</summary>
    public int LayoutVersion { get; set; }
    /// <summary>当前谱面载入会话的标识。</summary>
    public string ChartId { get; set; } = "";
    /// <summary>谱面修改版本。</summary>
    public long Revision { get; set; }
    /// <summary>扣除谱面音频偏移后的曲长，单位毫秒。</summary>
    public int Length { get; set; }
    /// <summary>导航所需的全谱音符。</summary>
    public List<NavigationNote> Notes { get; set; } = new();
    /// <summary>默认时间组的 BPM 标记。</summary>
    public List<NavigationTiming> Timings { get; set; } = new();
    /// <summary>当前时间组的纵向距离映射，独立于默认组的小节标注。</summary>
    public List<NavigationTiming> ScrollTimings { get; set; } = new();
    /// <summary>当前卷轴时间组标识。</summary>
    public string ScrollGroup { get; set; } = "";
    /// <summary>按 A+ 原生时序解释的扩展轨道场景控制。</summary>
    public List<NavigationWidening> Widenings { get; set; } = new();
    /// <summary>用于累计 Combo 的点击与长按区间。</summary>
    public List<NavigationComboSpan> Combos { get; set; } = new();
}

/// <summary>Combo 累积区间：点击在 Start 生效，长按在 Start 至 End 按进度累积。</summary>
public sealed class NavigationComboSpan
{
    /// <summary>开始时间；点击包含 Yurisaki 的 25ms 延迟。</summary>
    public int Start { get; set; }
    /// <summary>结束时间，点击与开始相等。</summary>
    public int End { get; set; }
    /// <summary>该区间的总 Combo。</summary>
    public int Count { get; set; }
}

/// <summary>一条 enwidenlanes 的运行时参数。</summary>
public sealed class NavigationWidening
{
    /// <summary>场景控制开始时间，单位毫秒。</summary>
    public int Timing { get; set; }
    /// <summary>A+ 运行时使用的过渡持续时间，与 ChartTiming 单位一致。</summary>
    public double Duration { get; set; }
    /// <summary>启用为 true，关闭为 false。</summary>
    public bool Enable { get; set; }
}

/// <summary>俯视导航的音符数据；空中键归属父音弧。</summary>
public sealed class NavigationNote
{
    /// <summary>防止跨时间组连接音弧的原生组标识。</summary>
    public int TimingGroup { get; set; }
    /// <summary>谱面会话内稳定的物件 ID。</summary>
    public long Id { get; set; }
    /// <summary>物件类型：tap、hold 或 arc。</summary>
    public string Kind { get; set; } = "tap";
    /// <summary>AFF 谱面时间，单位毫秒。</summary>
    public int Timing { get; set; }
    /// <summary>物件结束时间，单位毫秒。</summary>
    public int EndTiming { get; set; }
    /// <summary>地键所在轨道，包含扩展轨道。</summary>
    public int Track { get; set; }
    /// <summary>音弧起点横坐标。</summary>
    public double XStart { get; set; }
    /// <summary>音弧终点横坐标。</summary>
    public double XEnd { get; set; }
    /// <summary>音弧起点高度。</summary>
    public double YStart { get; set; }
    /// <summary>音弧终点高度。</summary>
    public double YEnd { get; set; }
    /// <summary>A+ 原生曲线类型。</summary>
    public string CurveType { get; set; } = "s";
    /// <summary>音弧线型：false、true 或 designant。</summary>
    public string LineType { get; set; } = "false";
    /// <summary>A+ 音弧颜色编号。</summary>
    public int Color { get; set; }
    /// <summary>是否为特效音弧。</summary>
    public bool Sfx { get; set; }
    /// <summary>是否来自无输入时间组。</summary>
    public bool NoInput { get; set; }
    /// <summary>是否为实音弧的独立弧头。</summary>
    public bool HasHead { get; set; }
    /// <summary>音弧上的空中键时间，单位毫秒。</summary>
    public List<int> ArcTaps { get; set; } = new();
}

/// <summary>默认时间组的节拍标记。</summary>
public sealed class NavigationTiming
{
    /// <summary>AFF 谱面时间，单位毫秒。</summary>
    public int Timing { get; set; }
    /// <summary>每分钟节拍数。</summary>
    public double Bpm { get; set; }
    /// <summary>每小节拍数。</summary>
    public double BeatsPerLine { get; set; } = 4;
}

/// <summary>当前实际生效的皮肤。版本不变时只返回 Version。</summary>
public sealed class NavigationSkin
{
    /// <summary>运行时皮肤资源与配色的版本标识。</summary>
    public string Version { get; set; } = "";
    /// <summary>当前皮肤中可以导出的贴图名称。</summary>
    public List<string> Assets { get; set; } = new();
    /// <summary>当前实际生效的音弧配色。</summary>
    public Dictionary<string, string> Colors { get; set; } = new();
    /// <summary>当前音符实际宽度，已由 Unity 世界单位转换为 AFF 横坐标单位。</summary>
    public Dictionary<string, double> Widths { get; set; } = new();
    /// <summary>轨道贴图在 A+ 中实际占用的横向区间。</summary>
    public List<NavigationTrackPart> TrackParts { get; set; } = new();
}

/// <summary>一个实际轨道 Sprite 的贴图名称和 AFF 范围。</summary>
public sealed class NavigationTrackPart
{
    /// <summary>贴图用途名称。</summary>
    public string Asset { get; set; } = "track";
    /// <summary>实际左边缘。</summary>
    public double Left { get; set; }
    /// <summary>实际右边缘。</summary>
    public double Right { get; set; }
}

/// <summary>从 Unity 当前纹理导出的有界 PNG；不携带 Shader 或光照效果。</summary>
public sealed class NavigationAsset
{
    /// <summary>运行时皮肤资源与配色的版本标识。</summary>
    public string Version { get; set; } = "";
    /// <summary>皮肤贴图的用途名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>有界 PNG 图像的 Base64 数据。</summary>
    public string Png { get; set; } = "";
}
