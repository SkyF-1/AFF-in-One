using Ao.Core.Localization;
using Ao.Core.Transforms;
using Ao.Core.Editing;
using Ao.Core.Analysis;
using Ao.Core.Preferences;
using Ao.Core.Navigation;
using Ao.Bridge.V6;

int failures = 0;

void Check(string name, bool ok, string? detail = null)
{
    if (ok)
    {
        Console.WriteLine($"PASS  {name}");
        return;
    }

    failures++;
    Console.WriteLine($"FAIL  {name}{(detail == null ? "" : "  ->  " + detail)}");
}

StatisticsTreeNode? FindNode(IReadOnlyList<StatisticsTreeNode> nodes, string name)
{
    foreach (StatisticsTreeNode node in nodes)
    {
        if (node.Name == name) return node;

        StatisticsTreeNode? child = FindNode(node.Children, name);
        if (child != null) return child;
    }

    return null;
}

bool TreeSumsMatch(StatisticsTreeNode node)
{
    if (node.Children.Count == 0) return true;

    return node.Children.Sum(child => child.ObjectCount) == node.ObjectCount
           && node.Children.Sum(child => child.NoteCount) == node.NoteCount
           && node.Children.All(TreeSumsMatch);
}

var arc = new ArcObjectData(42, 0, 1000, 0.0, 0.0, 1.0, 1.0, "s", 0, "none", "false", null);
IReadOnlyList<ArcSplitSegment> segments = ArcGeometry.Split(arc, 4);
Check("Arc 等分为四段", segments.Count == 4);
Check("切点时间均匀",
    segments[0].Timing == 0 &&
    segments[0].EndTiming == 250 &&
    segments[3].Timing == 750 &&
    segments[3].EndTiming == 1000);
Check("相邻段共享切点",
    Math.Abs(segments[0].XEnd - segments[1].XStart) < 1e-9 &&
    Math.Abs(segments[0].YEnd - segments[1].YStart) < 1e-9);
Check("第一段从原起点开始", Math.Abs(segments[0].XStart) < 1e-9);
Check("最后一段到原终点结束", Math.Abs(segments[3].XEnd - 1.0) < 1e-9);

bool tooManyRejected = false;
try
{
    ArcGeometry.Split(arc, 1001);
}
catch (EditValidationException ex)
{
    tooManyRejected = ex.Error.Code == EditErrorCode.ArcTooShort && ex.Error.Arguments is [42L, 1000, 1001];
}
Check("份数超过毫秒数时拒绝", tooManyRejected);

IReadOnlyList<ArcSplitSegment> cutSegments = ArcGeometry.SplitAt(
    arc,
    new[] { 500, 500, 0, 1000, 250, 750 });
Check("按时间点切分会去重并忽略端点",
    cutSegments.Count == 4 &&
    cutSegments[0].Timing == 0 &&
    cutSegments[0].EndTiming == 250 &&
    cutSegments[1].EndTiming == 500 &&
    cutSegments[2].EndTiming == 750 &&
    cutSegments[3].EndTiming == 1000);
Check("按时间点切分共享切点",
    Math.Abs(cutSegments[0].XEnd - cutSegments[1].XStart) < 1e-9 &&
    Math.Abs(cutSegments[1].YEnd - cutSegments[2].YStart) < 1e-9);
Check("没有内部切点时保留单段",
    ArcGeometry.SplitAt(arc, Array.Empty<int>()).Count == 1);

var referenceA = new ArcObjectData(
    1, 0, 100, 0, 0, 1, 1, "s", 0, "none", "false", null);
var referenceB = new ArcObjectData(
    2, 100, 200, 1, 1, 2, 2, "s", 0, "none", "false", null);
Check("基准组首尾相接且坐标连续时合法",
    EditService.ValidateReferenceGroup(new[] { referenceA, referenceB }) == null);

var disconnected = referenceB with { XStart = 9, YStart = 9 };
Check("基准组首尾相接但坐标不连续时拒绝",
    EditService.ValidateReferenceGroup(new[] { referenceA, disconnected }) is
        { Code: EditErrorCode.DiscontinuousReferences, Arguments: [1L, 2L] });

var overlapping = new ArcObjectData(
    3, 50, 150, 0, 0, 1, 1, "s", 0, "none", "false", null);
Check("基准组时间重叠时拒绝",
    EditService.ValidateReferenceGroup(new[] { referenceA, overlapping }) is
        { Code: EditErrorCode.OverlappingReferences, Arguments: [1L, 3L] });

// ------------------------------------------------------------ 选择筛选

var filterState = new SelectionFilterState();
var filterArc = new AffObjectDto { Id = 10, Kind = "arc", Timing = 100, EndTiming = 1000 };
var filterTap = new AffObjectDto { Id = 11, Kind = "tap", Timing = 500 };
filterState.Observe(true, "chart-a", new[] { filterArc, filterTap });
Check("筛选：手动选择确定区间并识别类型",
    filterState.TimingFrom == 100 && filterState.TimingTo == 1000 &&
    filterState.Kinds.SetEquals(new[] { "tap", "arc" }));
Check("筛选：闭区间包含两端的 Tap",
    SelectionFilterState.IsContained(TapAt(100), 100, 1000) &&
    SelectionFilterState.IsContained(TapAt(1000), 100, 1000));
Check("筛选：完整包含的 Arc 纳入", SelectionFilterState.IsContained(filterArc, 100, 1000));
Check("筛选：跨越任一边界的长条排除",
    !SelectionFilterState.IsContained(new AffObjectDto { Kind = "hold", Timing = 99, EndTiming = 500 }, 100, 1000) &&
    !SelectionFilterState.IsContained(new AffObjectDto { Kind = "arc", Timing = 500, EndTiming = 1001 }, 100, 1000));
Check("筛选：ArcTap 不作为独立类型纳入",
    !SelectionFilterState.IsContained(new AffObjectDto { Kind = "arctap", Timing = 500 }, 100, 1000));
filterState.AcceptFilteredSelection(new[] { filterTap }, new[] { "tap" });
filterState.Observe(true, "chart-a", new[] { filterTap });
Check("筛选：自身筛选结果不缩小区间", filterState.TimingFrom == 100 && filterState.TimingTo == 1000);
filterState.AcceptFilteredSelection(Array.Empty<AffObjectDto>(), Array.Empty<string>());
filterState.Observe(true, "chart-a", Array.Empty<AffObjectDto>());
Check("筛选：全部取消后仍保留区间", filterState.HasRange && filterState.Kinds.Count == 0);
filterState.AcceptFilteredSelection(Array.Empty<AffObjectDto>(), new[] { "hold" });
filterState.Observe(true, "chart-a", Array.Empty<AffObjectDto>());
Check("筛选：无匹配音符仍保留用户勾选", filterState.Kinds.Contains("hold"));
filterState.Observe(true, "chart-a", new[] { filterTap });
Check("筛选：新的手动选择重建区间与勾选",
    filterState.TimingFrom == 500 && filterState.TimingTo == 500 && filterState.Kinds.SetEquals(new[] { "tap" }));
filterState.Observe(true, "chart-b", new[] { filterArc });
Check("筛选：换谱后重新建立区间", filterState.ChartId == "chart-b" && filterState.TimingTo == 1000);
filterState.Observe(false, "chart-b", new[] { filterArc });
Check("筛选：断开连接清除状态", !filterState.HasRange && filterState.Kinds.Count == 0);

AffObjectDto TapAt(int timing) => new() { Id = 11, Kind = "tap", Timing = timing };

// ------------------------------------------------------------ 扩展与反选

AffObjectDto SelectionNote(long id, string kind, int time, int? end = null, long? parent = null)
    => new() { Id = id, Kind = kind, Timing = time, EndTiming = end, ParentId = parent };
var selectionObjects = new[]
{
    SelectionNote(1, "tap", 0), SelectionNote(2, "tap", 100), SelectionNote(3, "hold", 100, 500),
    SelectionNote(4, "hold", 0, 100), SelectionNote(5, "hold", 50, 150), SelectionNote(6, "tap", 500),
    SelectionNote(7, "hold", 450, 550), SelectionNote(8, "hold", 500, 600),
    SelectionNote(9, "arc", -200, 100), SelectionNote(10, "arctap", 50, parent: 9),
    SelectionNote(11, "arc", 500, 800), SelectionNote(12, "arctap", 600, parent: 11),
    SelectionNote(13, "arc", 50, 150), SelectionNote(14, "arctap", 100, parent: 13)
};
var selectionAnchors = selectionObjects.Where(n => n.Id is 2 or 3).ToList();
var allSelectionKinds = new[] { "tap", "hold", "arc" };
Check("向前选择保留原选择、包含边界并排除跨界长条",
    SelectionOperations.Apply(SelectionOperation.Before, selectionObjects, selectionAnchors, allSelectionKinds)
        .SetEquals(new long[] { 1, 2, 3, 4, 9, 10 }));
Check("向后选择以最晚终点为界并连同 ArcTap 入选",
    SelectionOperations.Apply(SelectionOperation.After, selectionObjects, selectionAnchors, allSelectionKinds)
        .SetEquals(new long[] { 2, 3, 6, 8, 11, 12 }));
Check("扩展仅补入勾选类型，保留原选择",
    SelectionOperations.Apply(SelectionOperation.Before, selectionObjects, selectionAnchors, new[] { "tap" })
        .SetEquals(new long[] { 1, 2, 3 }));
var partialFamily = selectionObjects.Where(n => n.Id is 3 or 10).ToList();
Check("反选将只选中子点的 Arc 组视为已选，并保留范围外类型",
    SelectionOperations.Apply(SelectionOperation.Invert, selectionObjects, partialFamily, new[] { "arc" })
        .SetEquals(new long[] { 3, 11, 12, 13, 14 }));
Check("无选择时扩展不产生新选择",
    SelectionOperations.Apply(SelectionOperation.Before, selectionObjects, Array.Empty<AffObjectDto>(), allSelectionKinds).Count == 0);
var selectedTaps = selectionObjects.Where(n => n.Kind == "tap").ToList();
Check("全选后反选得到空集",
    SelectionOperations.Apply(SelectionOperation.Invert, selectionObjects, selectedTaps, new[] { "tap" }).Count == 0);
Check("空集反选可恢复勾选类型的全谱全集",
    SelectionOperations.Apply(SelectionOperation.Invert, selectionObjects, Array.Empty<AffObjectDto>(), new[] { "tap" })
        .SetEquals(new long[] { 1, 2, 6 }));
filterState.Observe(true, "chart-c", selectionAnchors);
filterState.AcceptOperationSelection(selectedTaps, new[] { "tap" });
filterState.Observe(true, "chart-c", selectedTaps);
Check("扩展后筛选区间重建到新的选择范围", filterState.TimingFrom == 0 && filterState.TimingTo == 500);
filterState.AcceptOperationSelection(Array.Empty<AffObjectDto>(), new[] { "tap" });
filterState.Observe(true, "chart-c", Array.Empty<AffObjectDto>());
Check("反选空结果保留类型以供再次反选", !filterState.HasRange && filterState.Kinds.Contains("tap"));
Check("全选忽略当前类型并选中全部音符父子组",
    SelectionOperations.Apply(SelectionOperation.All, selectionObjects, Array.Empty<AffObjectDto>(), new[] { "tap" })
        .SetEquals(selectionObjects.Select(n => n.Id)));
Check("同类型全选忽略当前时间范围并替换选择集",
    SelectionOperations.Apply(SelectionOperation.SameTypes, selectionObjects, partialFamily, new[] { "tap" })
        .SetEquals(new long[] { 1, 2, 6 }));
Check("同类型全选 Arc 连同全部 ArcTap",
    SelectionOperations.Apply(SelectionOperation.SameTypes, selectionObjects, selectionAnchors, new[] { "arc" })
        .SetEquals(new long[] { 9, 10, 11, 12, 13, 14 }));
Check("取消选择清空全部类型",
    SelectionOperations.Apply(SelectionOperation.Clear, selectionObjects, selectionAnchors, allSelectionKinds).Count == 0);
filterState.AcceptOperationSelection(selectionAnchors, new[] { "tap", "hold" });
filterState.AcceptFilteredSelection(Array.Empty<AffObjectDto>(), new[] { "tap", "hold" });
filterState.Observe(true, "chart-c", Array.Empty<AffObjectDto>());
Check("取消选择保留区间和类型", filterState.TimingFrom == 100 && filterState.TimingTo == 500 &&
    filterState.Kinds.SetEquals(new[] { "tap", "hold" }));

// ------------------------------------------------------------ 谱面统计

var statisticsObjects = new List<ChartObjectSnapshot>
{
    new(ChartObjectKind.Tap, 1000, null, 0, null, null, null, null,
        false, false, false, false, Array.Empty<int>(), Array.Empty<int>()),
    new(ChartObjectKind.Tap, 2000, null, 1, null, null, null, null,
        true, false, false, false, Array.Empty<int>(), Array.Empty<int>()),
    new(ChartObjectKind.Hold, 0, 4000, 0, null, null, null, null,
        false, false, false, false, new[] { 0, 1000, 2000, 3000 }, Array.Empty<int>()),
    new(ChartObjectKind.Arc, 1000, 5000, null, 0, "false", "s", "none",
        false, false, false, false, new[] { 1000, 2000, 3000, 4000, 5000 }, new[] { 1500, 2500 }),
    new(ChartObjectKind.Arc, 2000, 6000, null, 0, "true", "s", "none",
        false, false, true, false, Array.Empty<int>(), new[] { 2500, 3500, 4500 }),
    new(ChartObjectKind.Arc, 3000, 7000, null, 0, "designant", "s", "none",
        false, true, true, false, Array.Empty<int>(), new[] { 4000, 5000 }),
    new(ChartObjectKind.Arc, 8000, 8000, null, 3, "false", "s", "none",
        false, false, false, true, Array.Empty<int>(), Array.Empty<int>()),
    new(ChartObjectKind.Arc, 10000, 12000, null, 0, "false", "s", "none",
        true, false, false, false, new[] { 10000, 11000 }, new[] { 10500 }),
    new(ChartObjectKind.Timing, 0, null, null, null, null, null, null,
        false, false, false, false, Array.Empty<int>(), Array.Empty<int>()),
    new(ChartObjectKind.Timing, 60000, null, null, null, null, null, null,
        false, false, false, false, Array.Empty<int>(), Array.Empty<int>()),
    new(ChartObjectKind.TimingGroup, null, null, null, null, null, null, null,
        false, false, false, false, Array.Empty<int>(), Array.Empty<int>()),
    new(ChartObjectKind.Camera, 0, null, null, null, null, null, null,
        false, false, false, false, Array.Empty<int>(), Array.Empty<int>())
};

var statisticsSnapshot = new ChartStatisticsSnapshot(
    "test.aff",
    2,
    120000,
    0,
    1.0,
    new Dictionary<string, string>
    {
        ["title"] = "Test",
        ["artist"] = "Artist",
        ["chartDesigner"] = "Designer"
    },
    new[]
    {
        new ChartTimingSnapshot(0, 120, 4),
        new ChartTimingSnapshot(60000, 180, 4)
    },
    statisticsObjects);

ChartStatisticsReport statistics = ChartStatisticsCalculator.Compute(statisticsSnapshot);

Check("统计：标题与作者", statistics.Title == "Test" && statistics.Artist == "Artist");
Check("统计：物件与物量总数",
    statistics.TotalNoteObjects == 16 &&
    statistics.TotalObjects == 20 &&
    statistics.TotalNotes == 16,
    $"objects={statistics.TotalObjects}, noteObjects={statistics.TotalNoteObjects}, notes={statistics.TotalNotes}");
Check("统计：BPM 范围与时间点",
    statistics.TimingPointCount == 2 &&
    statistics.TimingGroupCount == 1 &&
    statistics.BpmMin == 120 &&
    statistics.BpmMax == 180);
Check("统计：首末时间",
    statistics.FirstObjectTiming == 0 &&
    statistics.LastObjectEndTiming == 12000);
Check("统计：峰值密度", statistics.PeakNotesPerSecond == 4, statistics.PeakNotesPerSecond.ToString());
Check("统计：无输入排除",
    statistics.NoInputObjectCount == 3 &&
    statistics.NoInputExcludedNotes == 4,
    $"objects={statistics.NoInputObjectCount}, notes={statistics.NoInputExcludedNotes}");
Check("统计：装饰音弧排除",
    statistics.DesignantArcCount == 1 &&
    statistics.DesignantArcTapCount == 2 &&
    statistics.DesignantExcludedNotes == 2 &&
    statistics.ExcludedNoteCount == 6,
    $"arcs={statistics.DesignantArcCount}, arcTaps={statistics.DesignantArcTapCount}, excluded={statistics.ExcludedNoteCount}");

StatisticsTreeNode? statementArc = FindNode(statistics.StatementTree, "音弧（Arc）");
Check("按语句：音弧合计",
    statementArc != null &&
    statementArc.ObjectCount == 13 &&
    statementArc.NoteCount == 11);
Check("按语句：实/虚/装饰分开",
    FindNode(statistics.StatementTree, "实音弧（false）") is { ObjectCount: 3, NoteCount: 5 } &&
    FindNode(statistics.StatementTree, "虚音弧（true）") is { ObjectCount: 1, NoteCount: 0 } &&
    FindNode(statistics.StatementTree, "装饰音弧（designant）") is { ObjectCount: 1, NoteCount: 0 } &&
    FindNode(statistics.StatementTree, "音弧点（ArcTap）") is { ObjectCount: 8, NoteCount: 5 } &&
    FindNode(statistics.StatementTree, "特殊音弧点") is { ObjectCount: 0, NoteCount: 1 });
Check("按语句树父子合计一致", statistics.StatementTree.All(TreeSumsMatch));

Check("按特征：点击键",
    FindNode(statistics.FeatureTree, "点击键") is { ObjectCount: 10, NoteCount: 6 });
Check("按特征：长按键",
    FindNode(statistics.FeatureTree, "长按键") is { ObjectCount: 4, NoteCount: 10 });
Check("按特征：装饰",
    FindNode(statistics.FeatureTree, "装饰") is { ObjectCount: 2, NoteCount: 0 });
Check("按特征树父子合计一致", statistics.FeatureTree.All(TreeSumsMatch));
Check("两套树总物量一致",
    statistics.StatementTree[0].NoteCount == statistics.FeatureTree[0].NoteCount);

Check("系统语言回退及显式选择", Loc.Resolve("system", new("zh-TW")) == "zh-Hans" &&
    Loc.Resolve("system", new("ja-JP")) == "en" && Loc.Resolve("en", new("zh-CN")) == "en" &&
    Loc.Resolve("zh-Hans", new("en-US")) == "zh-Hans" && Loc.Normalize("bad") == "system");
var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
var translationKeys = Loc.Strings.Keys.Order(StringComparer.Ordinal).ToArray();
foreach (var message in Loc.Strings.Values) System.Text.CompositeFormat.Parse(message);
Loc.Apply(Loc.English);
foreach (var message in Loc.Strings.Values) System.Text.CompositeFormat.Parse(message);
Check("内嵌资源键完全一致，未知键可回退", Loc.Strings.Keys.Order(StringComparer.Ordinal).SequenceEqual(translationKeys) &&
    Loc.Get("Missing.Test") == "Missing.Test");
Check("切换语言时统计快照仍有效且数字与元数据不变",
    statistics.StatementTree[0].Name == "Total" && statistics.TotalNotes == 16 && statistics.Title == "Test" &&
    statistics.Distributions[0].Items[0].Label == "Lane 0" &&
    System.Globalization.CultureInfo.CurrentCulture == originalCulture);
Loc.Apply(Loc.Chinese);

var mappedRaw = new ChartStatisticsResult
{
    ChartLength = 1000,
    Objects =
    {
        new ChartObjectStatDto { Kind = "timing", Timing = 0, Bpm = 120, BeatsPerLine = 4 },
        new ChartObjectStatDto { Kind = "tap", Timing = 100, Track = 0 }
    }
};
ChartStatisticsSnapshot mappedSnapshot = ChartStatisticsService.CreateSnapshot(mappedRaw);
Check("统计：协议快照映射",
    mappedSnapshot.Timings.Count == 1 &&
    mappedSnapshot.Timings[0].Bpm == 120 &&
    mappedSnapshot.Objects.Count == 2 &&
    mappedSnapshot.Objects[0].Kind == ChartObjectKind.Timing &&
    mappedSnapshot.Objects[1].Kind == ChartObjectKind.Tap);

// ------------------------------------------------------------ 首选项存取

string tempRoot = Path.Combine(Path.GetTempPath(), "ao-preferences-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);

try
{
    string preferencesPath = Path.Combine(tempRoot, "preferences.json");
    var store = new PreferencesStore(preferencesPath);

    AoPreferences initial = store.Load(out string? missingWarning);
    Check("首选项文件不存在时使用默认值",
        missingWarning == null &&
        initial.Connection.Host == "127.0.0.1" &&
        initial.Connection.Port == Ao.Bridge.Wire.DefaultPort &&
        initial.Appearance.Theme == ThemePreference.System);

    initial.Appearance.Theme = ThemePreference.Dark;
    initial.Connection.Host = " 192.168.1.2 ";
    initial.Connection.Port = 50000;
    initial.Connection.LaunchArcadeOnStartup = true;
    initial.Connection.OpenLastChartOnStartup = true;
    initial.Connection.ArcadePlusPath = @"C:\Games\Arcade-plus\Arcade-plus.exe";
    initial.Editing.TranslateX = 3.5;
    initial.Logs.MaxLines = 1200;
    initial.Shortcuts.Edit[EditShortcutCatalog.FilterTap] = "Ctrl+Alt+1";
    initial.Shortcuts.Edit[EditShortcutCatalog.FilterHold] = "";
    initial.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] = "Alt+Right";
    initial.Shortcuts.Navigation[NavigationShortcutCatalog.ZoomView] = "";
    Check("首选项保存成功", store.Save(initial) == null);
    Check("保存后不残留临时文件", !File.Exists(preferencesPath + ".tmp"));

    AoPreferences loaded = store.Load(out string? loadWarning);
    Check("筛选快捷键保存自定义值与清除状态",
        loaded.Shortcuts.Edit[EditShortcutCatalog.FilterTap] == "Ctrl+Alt+1" &&
        loaded.Shortcuts.Edit[EditShortcutCatalog.FilterHold] == "" &&
        loaded.Shortcuts.Edit[EditShortcutCatalog.FilterArc] == "Ctrl+3");
    Check("导航绑定保存自定义组合与禁用状态", loaded.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] == "Alt+Right" &&
        loaded.Shortcuts.Navigation[NavigationShortcutCatalog.ZoomView] == "");
    var navigationClone = loaded.Clone(); navigationClone.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] = "Middle";
    Check("首选项副本不会修改原导航绑定", loaded.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] == "Alt+Right");
    Check("首选项往返一致",
        loadWarning == null &&
        loaded.Appearance.Theme == ThemePreference.Dark &&
        loaded.Connection.Host == "192.168.1.2" &&
        loaded.Connection.Port == 50000 &&
        loaded.Connection.LaunchArcadeOnStartup &&
        loaded.Connection.OpenLastChartOnStartup &&
        loaded.Connection.ArcadePlusPath == @"C:\Games\Arcade-plus\Arcade-plus.exe" &&
        Math.Abs(loaded.Editing.TranslateX - 3.5) < 1e-9 &&
        loaded.Logs.MaxLines == 1200);

    var dependentPreference = new AoPreferences();
    dependentPreference.Connection.LaunchArcadeOnStartup = false;
    dependentPreference.Connection.OpenLastChartOnStartup = true;
    dependentPreference.Normalize();
    Check("未启动 A+ 时清除打开上次谱面",
        !dependentPreference.Connection.OpenLastChartOnStartup);

    File.WriteAllText(preferencesPath, "{ \"connection\": { \"port\": 1234 } }");
    AoPreferences partial = store.Load(out _);
    Check("旧配置自动补齐端点工具", partial.Shortcuts.Edit[EditShortcutCatalog.EndpointTool] == "D");
    var occupied = partial.Clone();
    occupied.Shortcuts.Edit.Remove(EditShortcutCatalog.EndpointTool);
    occupied.Shortcuts.Edit[EditShortcutCatalog.SplitTool] = "D";
    occupied.Normalize();
    Check("升级不抢占用户已配置的 D 键", occupied.Shortcuts.Edit[EditShortcutCatalog.SplitTool] == "D" &&
        occupied.Shortcuts.Edit[EditShortcutCatalog.EndpointTool] == "");
    Check("旧配置自动补齐导航默认绑定", partial.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] == "Middle" &&
        partial.Shortcuts.Navigation[NavigationShortcutCatalog.DragTrack] == "Left" && partial.Shortcuts.Navigation[NavigationShortcutCatalog.ScrollTime] == "Shift+Wheel");
    Check("轨道和滑块共用左键不冲突", NavigationShortcutCatalog.FindConflict(partial.Shortcuts.Navigation) == null);
    var migrated = NavigationShortcutCatalog.Normalize(new Dictionary<string, string> { [NavigationShortcutCatalog.DragSlider] = "Shift+Left" });
    Check("新增段落绑定不覆盖用户已设置的滑块手势", migrated[NavigationShortcutCatalog.SelectRange] == "" &&
        migrated[NavigationShortcutCatalog.DragSlider] == "Shift+Left" && NavigationShortcutCatalog.FindConflict(migrated) == null);
    migrated[NavigationShortcutCatalog.SelectRange] = "Shift+Left";
    Check("段落框选覆盖滑块，返回冲突的两个动作 ID", NavigationShortcutCatalog.FindConflict(migrated) is
        { First.Id: NavigationShortcutCatalog.DragSlider, Second.Id: NavigationShortcutCatalog.SelectRange });
    var collision = NavigationShortcutCatalog.Normalize(null); collision[NavigationShortcutCatalog.PanView] = "Left";
    Check("覆盖整画布的重复拖动绑定会报告冲突", NavigationShortcutCatalog.FindConflict(collision) is
        { First.Id: NavigationShortcutCatalog.PanView, Second.Id: NavigationShortcutCatalog.DragTrack });
    collision = NavigationShortcutCatalog.Normalize(null); collision[NavigationShortcutCatalog.ZoomView] = "Shift+Wheel";
    Check("重复滚轮组合会报告冲突", NavigationShortcutCatalog.FindConflict(collision) is
        { First.Id: NavigationShortcutCatalog.ZoomView, Second.Id: NavigationShortcutCatalog.ScrollTime });
    collision[NavigationShortcutCatalog.ZoomView] = "";
    Check("禁用后的滚轮组合不冲突", NavigationShortcutCatalog.FindConflict(collision) == null);
    collision[NavigationShortcutCatalog.PanView] = "Wheel";
    Check("非法输入类型回退默认", NavigationShortcutCatalog.Normalize(collision)[NavigationShortcutCatalog.PanView] == "Middle");
    Check("旧配置自动补齐三个筛选快捷键",
        partial.Shortcuts.Edit[EditShortcutCatalog.FilterTap] == "Ctrl+1" &&
        partial.Shortcuts.Edit[EditShortcutCatalog.FilterHold] == "Ctrl+2" &&
        partial.Shortcuts.Edit[EditShortcutCatalog.FilterArc] == "Ctrl+3");
    Check("旧配置自动补齐全选快捷键",
        partial.Shortcuts.Edit[EditShortcutCatalog.SelectAll] == "Ctrl+A" &&
        partial.Shortcuts.Edit[EditShortcutCatalog.SelectSameTypes] == "Ctrl+Shift+A");
    Check("缺字段时按默认值补齐",
        partial.Appearance.Theme == ThemePreference.System &&
        partial.Connection.Host == "127.0.0.1" &&
        partial.Connection.Port == 1234 &&
        !partial.Connection.LaunchArcadeOnStartup &&
        partial.Connection.ArcadePlusPath == "" &&
        partial.Logs.MaxLines == 500);

    File.WriteAllText(preferencesPath,
        "{ \"connection\": { \"host\": \"  \", \"port\": 99999, \"timeoutMs\": 5 }, " +
        "\"editing\": { \"scaleFactor\": 99 }, \"logs\": { \"maxLines\": 5 } }");
    AoPreferences clamped = store.Load(out _);
    Check("越界值被限制到合法范围",
        clamped.Connection.Host == "127.0.0.1" &&
        clamped.Connection.Port == 65535 &&
        clamped.Connection.TimeoutMs == 100 &&
        Math.Abs(clamped.Editing.ScaleFactor - 10) < 1e-9 &&
        clamped.Logs.MaxLines == 100);

    File.WriteAllText(preferencesPath, "{ 这不是 JSON");
    AoPreferences corrupt = store.Load(out string? corruptWarning);
    Check("损坏配置回退默认值",
        corruptWarning != null &&
        corrupt.Appearance.Theme == ThemePreference.System &&
        corrupt.Connection.Port == Ao.Bridge.Wire.DefaultPort);
    Check("损坏配置已备份",
        Directory.GetFiles(tempRoot, "preferences.json.bak.*").Length == 1);

    File.WriteAllText(preferencesPath, "{ \"schemaVersion\": 1, \"future\": { \"x\": 1 } }");
    AoPreferences tolerant = store.Load(out string? tolerantWarning);
    Check("未知字段不影响加载",
        tolerantWarning == null && tolerant.Appearance.Theme == ThemePreference.System);
}
finally
{
    Directory.Delete(tempRoot, recursive: true);
}

Console.WriteLine();
OverviewChecks.Run((name, ok) => Check(name, ok));
SkinChecks.Run((name, ok) => Check(name, ok));
FingeringChecks.Run((name, ok) => Check(name, ok));
FingeringOracleChecks.Run((name, ok) => Check(name, ok));
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
