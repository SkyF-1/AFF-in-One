using Ao.App.Settings;
using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Analysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;

string smokeConfig = Path.Combine(Path.GetTempPath(), "ao-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(smokeConfig);
Environment.SetEnvironmentVariable("AO_CONFIG_DIR", smokeConfig);

AppBuilder.Configure<Ao.App.App>()
    .UsePlatformDetect()
    .SetupWithoutStarting();

using var viewModel = new MainWindowViewModel();

int failures = 0;
void Check(string name, bool ok)
{
    if (ok)
    {
        Console.WriteLine($"PASS  {name}");
        return;
    }

    failures++;
    Console.WriteLine($"FAIL  {name}");
}

Check("测试配置目录已隔离",
    Ao.Core.Preferences.SettingsPaths.ConfigDirectory == Path.GetFullPath(smokeConfig));

Check("默认布局",
    viewModel.LeftPanel?.Id == "project" &&
    viewModel.CenterPanel?.Id == "selection" &&
    viewModel.RightPanel?.Id == "edit" &&
    viewModel.BottomPanel?.Id == "log");

Check("编辑面板包含三个标签",
    viewModel.Edit.Categories.Count == 3 &&
    viewModel.Edit.Categories[0].Title == "变换" &&
    viewModel.Edit.Categories[1].Title == "切分" &&
    viewModel.Edit.Categories[2].Title == "停靠");
Check("变换默认是平移",
    viewModel.TransformEditor.SelectedKind == Ao.Core.Editing.TransformEditKind.Translate);
Check("切分默认是快速切分",
    viewModel.SplitEditor.SelectedKind == Ao.Core.Editing.SplitEditKind.BeatSubdivision);
Check("停靠默认是单基准",
    viewModel.DockEditor.SelectedKind == Ao.Core.Editing.DockEditKind.Single);

var integerParameter = new OperationParameterViewModel(
    new Ao.Core.Transforms.TransformParameter(
        "n", "整数", 2, 1, 10, 0,
        Ao.Core.Transforms.TransformParameterKind.Integer));
integerParameter.Step(1);
Check("整数微调步长为 1", Math.Abs(integerParameter.ToDouble() - 3) < 1e-9);

var decimalParameter = new OperationParameterViewModel(
    new Ao.Core.Transforms.TransformParameter(
        "d", "小数", 0, -1, 1, 2));
Check("小数默认显示两位", decimalParameter.Text == "0.00");
decimalParameter.Step(1);
Check("小数微调步长为 0.01", Math.Abs(decimalParameter.ToDouble() - 0.01) < 1e-9);
Check("小数微调后显示两位", decimalParameter.Text == "0.01");
decimalParameter.Text = "0.5";
decimalParameter.NormalizeText();
Check("小数规范化后补足末尾零", decimalParameter.Text == "0.50");

var dragParameter = new OperationParameterViewModel(
    new Ao.Core.Transforms.TransformParameter(
        "drag", "拖拽", 0.5, -10, 10, 2));
dragParameter.SetFromDrag(dragParameter.NumericValue, 60);
Check("拖拽从当前数值继续调整", Math.Abs(dragParameter.ToDouble() - 0.6) < 1e-9);
Check("拖拽基准可解析输入框显示文本",
    OperationParameterViewModel.TryParseValue("0.42", out decimal displayed) &&
    displayed == 0.42m);

var pointerVm = new OperationParameterViewModel(
    new Ao.Core.Transforms.TransformParameter(
        "pointer", "指针拖拽", 0.50, -10, 10, 2));
var spinner = new NumericSpinner { DataContext = pointerVm };
var numericHost = new Window { Content = spinner, Width = 220, Height = 32 };
spinner.ApplyTemplate();
numericHost.Measure(new Size(220, 32));
numericHost.Arrange(new Rect(0, 0, 220, 32));
TextBox pointerBox = spinner.GetVisualDescendants().OfType<TextBox>().First();
var pointer = new Pointer(0, PointerType.Mouse, true);
var hover = new PointerEventArgs(
    InputElement.PointerMovedEvent,
    pointerBox,
    pointer,
    spinner,
    new Point(60, 0),
    0,
    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other),
    KeyModifiers.None);
pointerBox.RaiseEvent(hover);
Check("未按下时移动不会修改数值", Math.Abs(pointerVm.ToDouble() - 0.5) < 1e-9);

var pressed = new PointerPressedEventArgs(
    pointerBox,
    pointer,
    spinner,
    new Point(0, 0),
    1,
    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
    KeyModifiers.None,
    1);
pointerBox.RaiseEvent(pressed);
var dragging = new PointerEventArgs(
    InputElement.PointerMovedEvent,
    pointerBox,
    pointer,
    spinner,
    new Point(60, 0),
    2,
    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
    KeyModifiers.None);
pointerBox.RaiseEvent(dragging);
Check("按下后拖拽从当前值连续变化", Math.Abs(pointerVm.ToDouble() - 0.6) < 1e-9);

var released = new PointerReleasedEventArgs(
    pointerBox,
    pointer,
    spinner,
    new Point(60, 0),
    3,
    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
    KeyModifiers.None,
    MouseButton.Left);
pointerBox.RaiseEvent(released);
Check("释放后保留拖拽结果", Math.Abs(pointerVm.ToDouble() - 0.6) < 1e-9);

PanelViewModel logPanel = viewModel.Panels.First(p => p.Id == "log");
logPanel.CloseCommand.Execute(null);
Check("关闭日志后面板收起", !logPanel.IsOpen && !viewModel.HasBottomPanel);

viewModel.TogglePanelCommand.Execute(logPanel);
Check("从窗口菜单重新打开", logPanel.IsOpen && viewModel.HasBottomPanel);

PanelViewModel project = viewModel.Panels.First(p => p.Id == "project");
viewModel.MovePanel(project, DockPosition.Right);
Check("移动到右侧会与编辑面板互换位置",
    project.Dock == DockPosition.Right &&
    viewModel.RightPanel?.Id == "project" &&
    viewModel.LeftPanel?.Id == "edit");

viewModel.ResetLayoutCommand.Execute(null);
Check("恢复默认布局",
    viewModel.LeftPanel?.Id == "project" && viewModel.RightPanel?.Id == "edit");

PanelViewModel edit = viewModel.Panels.First(p => p.Id == "edit");
edit.ToggleFloatCommand.Execute(null);
Check("浮动后不再占据停靠区域", edit.IsFloating && !viewModel.HasRightPanel);

edit.ToggleFloatCommand.Execute(null);
Check("取消浮动后回到停靠区域", !edit.IsFloating && viewModel.RightPanel?.Id == "edit");

Check("浮动面板默认不置顶", !edit.IsTopmost);
edit.IsTopmost = true;
Check("可以设置置顶", edit.IsTopmost);
edit.IsTopmost = false;

viewModel.SetDropTarget(DockPosition.Left);
Check("拖放高亮只作用于目标区域", viewModel.IsDropLeft && !viewModel.IsDropCenter);
viewModel.SetDropTarget(null);
Check("清除拖放高亮", !viewModel.IsDropLeft && !viewModel.IsDropCenter);

Check("主题默认跟随系统", viewModel.ThemeLabel.Contains("跟随系统"));
viewModel.CycleThemeCommand.Execute(null);
Check("切换到浅色", viewModel.ThemeLabel.Contains("浅色") &&
                   Application.Current?.RequestedThemeVariant == ThemeVariant.Light);
viewModel.CycleThemeCommand.Execute(null);
Check("切换到深色", viewModel.ThemeLabel.Contains("深色") &&
                   Application.Current?.RequestedThemeVariant == ThemeVariant.Dark);
viewModel.CycleThemeCommand.Execute(null);
Check("回到跟随系统", viewModel.ThemeLabel.Contains("跟随系统") &&
                     Application.Current?.RequestedThemeVariant == ThemeVariant.Default);

// ------------------------------------------------------------ 首选项对话框

var dialogPreferences = Ao.Core.Preferences.AoPreferences.CreateDefault();
Ao.Core.Preferences.AoPreferences? committed = null;
var previewedTheme = Ao.Core.Preferences.ThemePreference.System;
var preferencesViewModel = new PreferencesViewModel(
    dialogPreferences,
    preferences =>
    {
        committed = preferences;
        return null;
    },
    theme => previewedTheme = theme);

preferencesViewModel.PortText = "70000";
Check("端口越界时禁止保存", !preferencesViewModel.CanSave);
preferencesViewModel.PortText = "40513";
Check("端口合法时允许保存", preferencesViewModel.CanSave);

Check("未启动 A+ 时不能勾选打开上次谱面",
    !preferencesViewModel.IsOpenLastChartEditable);
preferencesViewModel.OpenLastChartOnStartup = true;
Check("未启动 A+ 时忽略打开上次谱面",
    !preferencesViewModel.OpenLastChartOnStartup);

preferencesViewModel.LaunchArcadeOnStartup = true;
Check("勾选启动 A+ 会强制自动连接",
    preferencesViewModel.AutoConnect && !preferencesViewModel.IsAutoConnectEditable);
Check("勾选启动 A+ 后可以勾选打开上次谱面",
    preferencesViewModel.IsOpenLastChartEditable);
preferencesViewModel.OpenLastChartOnStartup = true;
Check("打开上次谱面已勾选", preferencesViewModel.OpenLastChartOnStartup);

preferencesViewModel.LaunchArcadeOnStartup = false;
Check("取消启动 A+ 会清除打开上次谱面",
    !preferencesViewModel.OpenLastChartOnStartup && !preferencesViewModel.IsOpenLastChartEditable);
preferencesViewModel.LaunchArcadeOnStartup = true;
preferencesViewModel.OpenLastChartOnStartup = true;

Check("勾选启动但未选路径时禁止保存", !preferencesViewModel.CanSave);

string dummyArcade = Path.Combine(smokeConfig, "Arcade-plus.exe");
File.WriteAllText(dummyArcade, "");
preferencesViewModel.ArcadePlusPath = dummyArcade;
Check("选择有效路径后允许保存", preferencesViewModel.CanSave);

preferencesViewModel.ThemeIndex = 2;
Check("切换主题会即时预览",
    previewedTheme == Ao.Core.Preferences.ThemePreference.Dark);
preferencesViewModel.ApplyCommand.Execute(null);
Check("应用会提交首选项",
    committed != null &&
    committed.Appearance.Theme == Ao.Core.Preferences.ThemePreference.Dark &&
    committed.Connection.Port == 40513 &&
    committed.Connection.LaunchArcadeOnStartup &&
    committed.Connection.OpenLastChartOnStartup &&
    committed.Connection.AutoConnect &&
    committed.Connection.ArcadePlusPath == dummyArcade);

var cancelViewModel = new PreferencesViewModel(
    dialogPreferences,
    _ => null,
    theme => previewedTheme = theme);
cancelViewModel.ThemeIndex = 1;
cancelViewModel.CancelCommand.Execute(null);
Check("取消会还原主题预览",
    previewedTheme == Ao.Core.Preferences.ThemePreference.System);

var preferencesWindow = new PreferencesWindow { DataContext = cancelViewModel };
preferencesWindow.Measure(new Size(560, 680));
preferencesWindow.Arrange(new Rect(0, 0, 560, 680));
Check("首选项窗口包含主题下拉框",
    preferencesWindow.GetVisualDescendants().OfType<ComboBox>().Any());
Check("首选项窗口包含打开上次谱面选项",
    preferencesWindow.GetVisualDescendants().OfType<CheckBox>()
        .Any(box => box.Content?.ToString()?.Contains("上次编辑的谱面") == true));
Check("默认粘贴偏好为原版",
    viewModel.Preferences.Clipboard.PasteMode == Ao.Core.Preferences.PastePreference.Native);
Check("首选项窗口包含粘贴偏好单选框",
    preferencesWindow.GetVisualDescendants().OfType<RadioButton>()
        .Any(button => button.Content?.ToString() == "原版") &&
    preferencesWindow.GetVisualDescendants().OfType<RadioButton>()
        .Any(button => button.Content?.ToString() == "剪贴版"));

Check("默认平移步长为 0.1", Math.Abs(viewModel.Preferences.Editing.TranslateStep - 0.1) < 1e-9);
Check("默认快速切分快捷键",
    viewModel.Preferences.Shortcuts.Edit[Ao.Core.Editing.EditShortcutCatalog.QuickSplit] == "Ctrl+Shift+C");
Check("默认快捷键文本可以解析",
    Ao.App.Shortcuts.ShortcutGestureHelper.TryParse("Ctrl+Shift+C", out _) &&
    Ao.App.Shortcuts.ShortcutGestureHelper.TryParse("Ctrl+Left", out _));

foreach (Key key in new[] { Key.D1, Key.F5, Key.Space, Key.Enter })
{
    string? text = Ao.App.Shortcuts.ShortcutGestureHelper.Format(key, KeyModifiers.Control);
    Check($"快捷键往返 {key}",
        text != null &&
        Ao.App.Shortcuts.ShortcutGestureHelper.TryParse(text, out KeyGesture? parsed) &&
        parsed != null && parsed.Key == key);
}

var shortcutViewModel = new ShortcutSettingsViewModel(
    viewModel.Preferences.Shortcuts,
    _ => null);
Check("快捷键设置包含 5 项", shortcutViewModel.Rows.Count == 5);

var quickSplitRow = shortcutViewModel.Rows
    .First(row => row.ActionId == Ao.Core.Editing.EditShortcutCatalog.QuickSplit);
quickSplitRow.ClearCommand.Execute(null);
Check("快捷键可以清除", quickSplitRow.Gesture.Length == 0);
shortcutViewModel.ResetDefaultsCommand.Execute(null);
Check("快捷键可以恢复默认", quickSplitRow.Gesture == "Ctrl+Shift+C");

var keepShortcuts = Ao.Core.Preferences.AoPreferences.CreateDefault();
keepShortcuts.Normalize();
keepShortcuts.Shortcuts.Edit[Ao.Core.Editing.EditShortcutCatalog.QuickSplit] = "Ctrl+Alt+K";
Ao.Core.Preferences.AoPreferences? kept = null;
var keepViewModel = new PreferencesViewModel(
    keepShortcuts,
    preferences => { kept = preferences; return null; },
    _ => { });
keepViewModel.ApplyCommand.Execute(null);
Check("保存首选项不会重置快捷键",
    kept?.Shortcuts.Edit[Ao.Core.Editing.EditShortcutCatalog.QuickSplit] == "Ctrl+Alt+K");

shortcutViewModel.Rows[1].ChangeCommand.Execute(null);
bool conflictHandled = shortcutViewModel.HandleKey(Key.Left, KeyModifiers.Control);
Check("快捷键冲突会被拒绝", conflictHandled && shortcutViewModel.HasError);
shortcutViewModel.HandleKey(Key.Escape, KeyModifiers.None);
Check("Esc 取消捕获", !shortcutViewModel.IsCapturing);

var shortcutWindow = new ShortcutSettingsWindow { DataContext = shortcutViewModel };
shortcutWindow.Measure(new Size(500, 360));
shortcutWindow.Arrange(new Rect(0, 0, 500, 360));
Check("快捷键设置窗口包含 5 个更改按钮",
    shortcutWindow.GetVisualDescendants().OfType<Button>()
        .Count(button => button.Content?.ToString() == "更改") == 5);

var recentFolder = Path.Combine(smokeConfig, "chart-folder");
Directory.CreateDirectory(recentFolder);
string recentZero = Path.Combine(recentFolder, "0.aff");
string recentTwo = Path.Combine(recentFolder, "2.aff");
File.WriteAllText(recentZero, "");
File.WriteAllText(recentTwo, "");
File.WriteAllText(Path.Combine(recentFolder, "song.aff"), "");
File.WriteAllText(Path.Combine(recentFolder, "02.aff"), "");

var recentState = new RecentChartsState();
Check("最近谱面先记录 2.aff",
    RecentChartsStore.Touch(recentState, recentTwo, DateTimeOffset.Now));
Check("最近谱面重复记录不新增条目",
    RecentChartsStore.Touch(recentState, recentTwo, DateTimeOffset.Now.AddSeconds(5)) &&
    recentState.Entries.Count == 1);
RecentChartsStore.Touch(recentState, recentZero, DateTimeOffset.Now.AddSeconds(10));
Check("最近谱面按时间倒序", recentState.Entries[0].AffPath == recentZero);
Check("最近谱面文件夹去重",
    RecentChartsStore.FolderOrder(recentState).Count == 1 &&
    RecentChartsStore.FolderOrder(recentState)[0] == recentFolder);

string recentFile = Path.Combine(smokeConfig, "recent-charts.json");
Check("最近谱面可保存", RecentChartsStore.Save(recentFile, recentState) == null);
RecentChartsState reloadedRecent = RecentChartsStore.Load(recentFile, out string? recentWarning);
Check("最近谱面往返一致",
    recentWarning == null &&
    reloadedRecent.Entries.Count == 2 &&
    reloadedRecent.Entries[0].AffPath == recentZero);

var recentFolderVm = new RecentFolderMenuItemViewModel(recentFolder, _ => { });
Check("最近谱面文件夹只列出 A+ 可打开的文件",
    recentFolderVm.Charts.Select(c => c.FileName).SequenceEqual(new[] { "0.aff", "2.aff" }));

using (var recentViewModel = new MainWindowViewModel())
{
    recentViewModel.RefreshRecentMenus();
    Check("最近谱面菜单按持久化记录生成",
        recentViewModel.RecentFolders.Any(folder =>
            folder.FullPath == recentFolder &&
            folder.Charts.Select(chart => chart.FileName).SequenceEqual(new[] { "0.aff", "2.aff" })));

    var recentWindow = new MainWindow { DataContext = recentViewModel };
    System.Reflection.MethodInfo? populate = typeof(MainWindow).GetMethod(
        "PopulateRecentChartsMenu",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    populate?.Invoke(recentWindow, null);

    MenuItem? recentMenu = recentWindow.FindControl<MenuItem>("RecentChartsMenuItem");
    Check("文件菜单生成最近谱面子菜单",
        recentMenu != null && recentMenu.Items.Count == 1);

    MenuItem? folderItem = recentMenu?.Items.OfType<MenuItem>().FirstOrDefault();
    if (folderItem != null) folderItem.IsSubMenuOpen = true;
    Check("展开文件夹子菜单不会重建最近谱面列表",
        recentMenu != null &&
        ReferenceEquals(recentMenu.Items.OfType<MenuItem>().FirstOrDefault(), folderItem) &&
        folderItem?.Items.Count > 0);
}

// ------------------------------------------------------------ 统计信息窗口

var statementTree = new StatisticsTreeNode("合计", 3, 10, new List<StatisticsTreeNode>
{
    new("音弧（Arc）", 2, 7, new List<StatisticsTreeNode>
    {
        new("实音弧（false）", 1, 5, Array.Empty<StatisticsTreeNode>()),
        new("虚音弧（true）", 1, 2, Array.Empty<StatisticsTreeNode>())
    }),
    new("单键（Tap）", 1, 3, Array.Empty<StatisticsTreeNode>())
});

var featureTree = new StatisticsTreeNode("合计", 3, 10, new List<StatisticsTreeNode>
{
    new("点击键", 2, 6, new List<StatisticsTreeNode>
    {
        new("单键（Tap）", 1, 3, Array.Empty<StatisticsTreeNode>()),
        new("音弧点（ArcTap）", 1, 3, Array.Empty<StatisticsTreeNode>())
    }),
    new("长按键", 1, 4, new List<StatisticsTreeNode>
    {
        new("音轨（Hold）", 1, 4, Array.Empty<StatisticsTreeNode>())
    })
});

var statisticsReport = new ChartStatisticsReport(
    Title: "Test",
    Artist: "Artist",
    ChartDesigner: "Designer",
    AffPath: @"C:\chart\2.aff",
    Difficulty: 2,
    ChartLength: 120000,
    AudioOffset: 0,
    TimingPointDensityFactor: 1.0,
    TimingPointCount: 2,
    TimingGroupCount: 1,
    BpmMin: 120,
    BpmMax: 180,
    TotalObjects: 3,
    TotalNoteObjects: 3,
    TotalNotes: 10,
    AverageNotesPerSecond: 0.083,
    PeakNotesPerSecond: 3,
    PeakWindowStart: 0,
    FirstObjectTiming: 0,
    LastObjectEndTiming: 120000,
    NoInputObjectCount: 0,
    NoInputExcludedNotes: 0,
    DesignantArcCount: 0,
    DesignantArcTapCount: 0,
    DesignantExcludedNotes: 0,
    StatementTree: new[] { statementTree },
    FeatureTree: new[] { featureTree },
    Distributions: new[]
    {
        new StatisticsDistribution(
            "轨道分布",
            "单键",
            "音轨",
            new[] { new StatisticsDistributionItem("轨道 0", 1, 0) })
    });

var statisticsViewModel = new StatisticsViewModel(_ => Task.FromResult(statisticsReport));
await statisticsViewModel.RefreshAsync();
Check("统计窗口加载数据",
    statisticsViewModel.HasData &&
    statisticsViewModel.Tree != null &&
    statisticsViewModel.Tree.Rows.Count > 0);

StatisticsTreeRowViewModel arcRow = statisticsViewModel.Tree!.Rows.First(row => row.Name == "音弧（Arc）");
int expandedRows = statisticsViewModel.Tree.Rows.Count;
arcRow.ToggleCommand.Execute(null);
Check("点击父行收起子树",
    statisticsViewModel.Tree.Rows.Count == expandedRows - 2 &&
    statisticsViewModel.Tree.Rows.Contains(arcRow));
arcRow.ToggleCommand.Execute(null);
Check("再次点击展开子树", statisticsViewModel.Tree.Rows.Count == expandedRows);

statisticsViewModel.SelectedTreeModeIndex = 1;
Check("切换到按特征排列",
    statisticsViewModel.Tree != null &&
    statisticsViewModel.Tree.Rows.Any(row => row.Name == "点击键"));

Check("谱面概况默认展开", statisticsViewModel.IsOverviewExpanded && statisticsViewModel.OverviewGlyph == "▾");
statisticsViewModel.ToggleOverviewCommand.Execute(null);
Check("谱面概况可以收起", !statisticsViewModel.IsOverviewExpanded && statisticsViewModel.OverviewGlyph == "▸");
statisticsViewModel.ToggleOverviewCommand.Execute(null);

Check("物件统计默认展开", statisticsViewModel.IsTreeExpanded && statisticsViewModel.TreeGlyph == "▾");
statisticsViewModel.ToggleTreeCommand.Execute(null);
Check("物件统计可以收起", !statisticsViewModel.IsTreeExpanded && statisticsViewModel.TreeGlyph == "▸");
statisticsViewModel.ToggleTreeCommand.Execute(null);

StatisticsDistributionViewModel distribution = statisticsViewModel.Distributions.First();
Check("分布默认展开", distribution.IsExpanded && distribution.Glyph == "▾");
distribution.ToggleCommand.Execute(null);
Check("分布可以收起", !distribution.IsExpanded && distribution.Glyph == "▸");
distribution.ToggleCommand.Execute(null);

var statisticsWindow = new StatisticsWindow { DataContext = statisticsViewModel };
statisticsWindow.Measure(new Size(780, 780));
statisticsWindow.Arrange(new Rect(0, 0, 780, 780));
Check("统计窗口包含排列选择",
    statisticsWindow.GetVisualDescendants().OfType<ComboBox>().Any());
Check("统计窗口显示按特征树",
    statisticsWindow.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "点击键"));
Check("统计窗口显示分布",
    statisticsWindow.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "轨道分布"));

Grid? treeHeaderGrid = statisticsWindow.FindControl<Grid>("TreeHeaderGrid");
Button? treeRowButton = statisticsWindow.GetVisualDescendants().OfType<Button>()
    .FirstOrDefault(button => button.Classes.Contains("treeItem"));
Check("统计树列宽与表头对齐",
    treeHeaderGrid != null &&
    treeRowButton != null &&
    treeHeaderGrid.Bounds.Width > 500 &&
    treeRowButton.Bounds.Width > 0 &&
    Math.Abs(treeHeaderGrid.Bounds.Width - treeRowButton.Bounds.Width) < 2);

statisticsViewModel.SelectedTreeModeIndex = 0;
statisticsWindow.UpdateLayout();
statisticsWindow.Measure(new Size(780, 780));
statisticsWindow.Arrange(new Rect(0, 0, 780, 780));
Check("切换回按语句排列（视图模型）",
    statisticsViewModel.Tree!.Rows.Any(row => row.Name == "音弧（Arc）"));

var statementWindow = new StatisticsWindow { DataContext = statisticsViewModel };
statementWindow.Measure(new Size(780, 780));
statementWindow.Arrange(new Rect(0, 0, 780, 780));
Check("按语句树可以重新渲染",
    statementWindow.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "音弧（Arc）"));

var window = new MainWindow { DataContext = viewModel };
window.Measure(new Size(1180, 760));
window.Arrange(new Rect(0, 0, 1180, 760));
MenuItem? analysisMenu = window.FindControl<MenuItem>("AnalysisMenuItem");
Check("主菜单包含分析", analysisMenu != null && analysisMenu.Header?.ToString() == "分析(_A)");
viewModel.Edit.SelectedCategory = viewModel.Edit.Categories[1];
window.Measure(new Size(1180, 760));
window.Arrange(new Rect(0, 0, 1180, 760));
viewModel.Edit.SelectedCategory = viewModel.Edit.Categories[2];
window.Measure(new Size(1180, 760));
window.Arrange(new Rect(0, 0, 1180, 760));
Console.WriteLine("PASS  MainWindow 布局完成");

var floating = new FloatingPanelWindow
{
    DataContext = viewModel.Panels.First(p => p.Id == "log"),
    HostViewModel = viewModel,
    Title = "日志"
};
floating.Measure(new Size(440, 380));
floating.Arrange(new Rect(0, 0, 440, 380));
Console.WriteLine("PASS  FloatingPanelWindow 布局完成");
Check("浮动窗口提供八个边缘拉伸区",
    floating.GetVisualDescendants().OfType<Border>().Count(b => b.Name?.StartsWith("Resize") == true) == 8);
Check("日志为可选择复制的只读文本框",
    floating.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsReadOnly && t.IsHitTestVisible));

try
{
    Directory.Delete(smokeConfig, recursive: true);
}
catch
{
    // 临时目录清理失败不影响测试结果。
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
