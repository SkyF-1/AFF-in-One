using Ao.Bridge;
using Ao.Core.Session;
using Ao.App.Settings;
using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Analysis;
using Ao.Core.Editing;
using Ao.Core.Navigation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Threading;

string smokeConfig = Path.Combine(Path.GetTempPath(), "ao-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(smokeConfig);
Environment.SetEnvironmentVariable("AO_CONFIG_DIR", smokeConfig);

// 旧界面断言以简体中文为基准，显式切换再验证英文，避免依赖运行机器语言。
System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("zh-CN");
AppBuilder.Configure<Ao.App.App>()
    .UsePlatformDetect()
    .SetupWithClassicDesktopLifetime(Array.Empty<string>());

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

if (args is ["--skin-only", var package])
{
    SkinSmoke.Run(Check, Path.GetFullPath(package));
    return FinishTests(skinOnly: true);
}
if (args.Contains("--windows-only")) return FinishTests();
var viewModel = new MainWindowViewModel();

foreach (var diagnostic in new[] { "尚未就绪，正在加载谱面", "unknown method", "起動中", "", null })
{
    BridgeException Failure(BridgeErrorCode code) => new(new BridgeFailure { ErrorCode = code, Diagnostic = diagnostic });
    Check("启动重试由可重试状态决定，忽略诊断语言",
        MainWindowViewModel.IsEditorPending(Failure(BridgeErrorCode.EditorNotReady)) &&
        MainWindowViewModel.IsEditorPending(Failure(BridgeErrorCode.ChartLoading)) &&
        !MainWindowViewModel.IsEditorPending(Failure(BridgeErrorCode.UnknownMethod)) &&
        !MainWindowViewModel.IsEditorPending(Failure(BridgeErrorCode.UnsavedChanges)) &&
        !MainWindowViewModel.IsEditorPending(new UnknownEditResultException(Failure(BridgeErrorCode.ChartLoading).Failure)));
    Check("诊断文本不会改变用户提示", BridgeText.Describe(Failure(BridgeErrorCode.NotConnected)) ==
        BridgeText.Describe(new BridgeException(BridgeErrorCode.NotConnected)));
}
var fallbackText = BridgeText.Describe(new BridgeException(BridgeErrorCode.Unknown));
Check("所有已知桥接错误都有独立的展示映射", Enum.GetValues<BridgeErrorCode>().Where(code => code != BridgeErrorCode.Unknown)
    .All(code => BridgeText.Describe(new BridgeException(code)) is { Length: > 0 } message && message != fallbackText));

Check("标准编辑布局折叠工程和日志",
    !viewModel.HasLeftPanel &&
    viewModel.CenterPanel?.Id == "selection" &&
    viewModel.RightPanel?.Id == "edit" &&
    !viewModel.HasBottomPanel);

Check("谱面导览默认独立停靠在更右侧", viewModel.FarRightPanel?.Id == "overview");
Check("工程未打开时保留空路径", viewModel.Project.Folder == null && viewModel.Project.AffPath == null);
viewModel.Project.Folder = "(未打开工程)";
Check("文件夹名称与界面占位符相同仍按路径处理", viewModel.Project.DisplayName.Contains(viewModel.Project.Folder));
viewModel.Project.Folder = null;
foreach (var reason in Enum.GetValues<EditBlockReason>())
{
    viewModel.Edit.SetContext(false, 1, reason);
    viewModel.Edit.Report(() => "arbitrary text", false);
    Check($"编辑权限只取决于阻断状态 {reason}", viewModel.Edit.CanEdit == (reason == EditBlockReason.None)
        && viewModel.TransformEditor.ApplyCommand.CanExecute(null) == viewModel.Edit.CanEdit);
}
viewModel.Edit.SetContext(false, 0, EditBlockReason.Disconnected);
Check("平移静默规则只针对未选中 Arc", !EditMessages.ShouldLogStep(EditOutcome.Fail(EditErrorCode.NoArcSelected))
    && EditMessages.ShouldLogStep(EditOutcome.Fail(EditErrorCode.MissingReferenceObjects, "没有 Arc")));
Check("错误参数按原始业务值格式化", EditMessages.Describe(new EditError(EditErrorCode.ArcTooShort, 17L, 3L, 4)) ==
    "Arc #17 只有 3 ms，无法拆成 4 段。");
PanelViewModel overviewPanel = viewModel.Panels.Single(p => p.Id == "overview");
overviewPanel.ToggleFloatCommand.Execute(null);
Check("浮动导航保留原编辑区域", !viewModel.HasFarRightPanel && viewModel.RightPanel?.Id == "edit");
overviewPanel.ToggleFloatCommand.Execute(null);
Check("导航可以重新停靠", viewModel.FarRightPanel?.Id == "overview");

Check("编辑面板包含三个标签",
    viewModel.Edit.Categories.Count == 3 &&
    viewModel.Edit.Categories[0].Title == "变换" &&
    viewModel.Edit.Categories[1].Title == "批量细分" &&
    viewModel.Edit.Categories[2].Title == "批量吸附");
Check("变换默认是平移",
    viewModel.TransformEditor.SelectedKind == Ao.Core.Editing.TransformEditKind.Translate);
Check("切分默认是快速切分",
    viewModel.SplitEditor.SelectedKind == Ao.Core.Editing.SplitEditKind.BeatSubdivision);
Check("批量吸附默认是单基准",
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

viewModel.ApplyLayout(LayoutPreset.Full);
Check("完整工作区显示五个面板", viewModel.Panels.All(p => p.IsOpen && !p.IsFloating) &&
     viewModel.LeftPanel?.Id == "project" && viewModel.BottomPanel?.Id == "log");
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
    !viewModel.HasLeftPanel && project.Dock == DockPosition.Left && viewModel.RightPanel?.Id == "edit");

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
Check("鼠标工具默认 C、D 和 V",
    viewModel.SplitToolGesture?.Key == Key.C && viewModel.SplitToolGesture.KeyModifiers == KeyModifiers.None &&
    viewModel.EndpointToolGesture?.Key == Key.D && viewModel.EndpointToolGesture.KeyModifiers == KeyModifiers.None &&
    viewModel.SelectToolGesture?.Key == Key.V && viewModel.SelectToolGesture.KeyModifiers == KeyModifiers.None);
Check("鼠标工具支持字母单键且与剪贴板组合键区分",
    Ao.App.Shortcuts.ShortcutGestureHelper.TryParse("C", out KeyGesture? cutGesture) &&
    cutGesture?.KeyModifiers == KeyModifiers.None &&
    Ao.App.Shortcuts.ShortcutGestureHelper.TryParse("Ctrl+C", out KeyGesture? copyGesture) &&
    copyGesture?.KeyModifiers == KeyModifiers.Control);
Check("默认快捷键文本可以解析",
    Ao.App.Shortcuts.ShortcutGestureHelper.TryParse("Ctrl+Shift+C", out _) &&
    Ao.App.Shortcuts.ShortcutGestureHelper.TryParse("Ctrl+Left", out _));
foreach (var (text, key) in new[] { ("Ctrl+1", Key.D1), ("Ctrl+2", Key.D2), ("Ctrl+3", Key.D3) })
    Check($"数字快捷键解析为主键盘数字 {text}",
        Ao.App.Shortcuts.ShortcutGestureHelper.TryParse(text, out KeyGesture? numericGesture) &&
        numericGesture?.Key == key && numericGesture.KeyModifiers == KeyModifiers.Control);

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
Check("快捷键设置包含 13 项", shortcutViewModel.Rows.Count == 13);
foreach (var (action, gesture) in new[]
{
    (Ao.Core.Editing.EditShortcutCatalog.FilterTap, "Ctrl+1"),
    (Ao.Core.Editing.EditShortcutCatalog.FilterHold, "Ctrl+2"),
    (Ao.Core.Editing.EditShortcutCatalog.FilterArc, "Ctrl+3"),
    (Ao.Core.Editing.EditShortcutCatalog.SelectAll, "Ctrl+A"),
    (Ao.Core.Editing.EditShortcutCatalog.SelectSameTypes, "Ctrl+Shift+A")
})
    Check($"筛选快捷键默认值 {action}", shortcutViewModel.Rows.Single(row => row.ActionId == action).Gesture == gesture);

var filterTapRow = shortcutViewModel.Rows.Single(row => row.ActionId == Ao.Core.Editing.EditShortcutCatalog.FilterTap);
var splitToolRow = shortcutViewModel.Rows.Single(row => row.ActionId == Ao.Core.Editing.EditShortcutCatalog.SplitTool);
splitToolRow.ChangeCommand.Execute(null);
shortcutViewModel.HandleKey(Key.V, KeyModifiers.None);
Check("鼠标工具单键冲突会被拒绝", shortcutViewModel.HasError && splitToolRow.Gesture == "C");
shortcutViewModel.HandleKey(Key.K, KeyModifiers.None);
Check("鼠标工具可改绑字母单键", !shortcutViewModel.HasError && splitToolRow.Gesture == "K");
shortcutViewModel.ResetDefaultsCommand.Execute(null);
filterTapRow.ChangeCommand.Execute(null);
shortcutViewModel.HandleKey(Key.D2, KeyModifiers.Control);
Check("筛选快捷键之间的冲突会被拒绝", shortcutViewModel.HasError && filterTapRow.Gesture == "Ctrl+1");
shortcutViewModel.HandleKey(Key.Escape, KeyModifiers.None);

var quickSplitRow = shortcutViewModel.Rows
    .First(row => row.ActionId == Ao.Core.Editing.EditShortcutCatalog.QuickSplit);
quickSplitRow.ClearCommand.Execute(null);
Check("快捷键可以清除", quickSplitRow.Gesture.Length == 0);
shortcutViewModel.ResetDefaultsCommand.Execute(null);
Check("快捷键可以恢复默认", quickSplitRow.Gesture == "Ctrl+Shift+C");

var keepShortcuts = Ao.Core.Preferences.AoPreferences.CreateDefault();
keepShortcuts.Normalize();
keepShortcuts.Shortcuts.Edit[Ao.Core.Editing.EditShortcutCatalog.QuickSplit] = "Ctrl+Alt+K";
keepShortcuts.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] = "Alt+Right";
Ao.Core.Preferences.AoPreferences? kept = null;
var keepViewModel = new PreferencesViewModel(
    keepShortcuts,
    preferences => { kept = preferences; return null; },
    _ => { });
keepViewModel.ApplyCommand.Execute(null);
Check("保存首选项不会重置快捷键",
    kept?.Shortcuts.Edit[Ao.Core.Editing.EditShortcutCatalog.QuickSplit] == "Ctrl+Alt+K");
Check("保存首选项不会覆盖自定义导航手势", kept?.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] == "Alt+Right");

shortcutViewModel.Rows[1].ChangeCommand.Execute(null);
bool conflictHandled = shortcutViewModel.HandleKey(Key.Left, KeyModifiers.Control);
Check("快捷键冲突会被拒绝", conflictHandled && shortcutViewModel.HasError);
shortcutViewModel.HandleKey(Key.Escape, KeyModifiers.None);
Check("Esc 取消捕获", !shortcutViewModel.IsCapturing);

var shortcutWindow = new ShortcutSettingsWindow { DataContext = shortcutViewModel };
shortcutWindow.Opacity = 0;
shortcutWindow.ShowActivated = false;
shortcutWindow.Show();
Dispatcher.UIThread.RunJobs();
shortcutWindow.UpdateLayout();
Check("快捷键设置窗口包含 13 个更改按钮",
    shortcutWindow.GetVisualDescendants().OfType<Button>()
        .Count(button => button.Content?.ToString() == "更改") == 13);

var navRows = shortcutViewModel.NavigationRows;
Check("快捷键设置包含十项导览操作", navRows.Count == 10 && shortcutViewModel.CanSave);
Check("所有快捷键动作都有独立显示名称", navRows.All(row => row.DisplayName != row.Definition.Id)
    && shortcutViewModel.Rows.All(row => row.DisplayName != row.ActionId));
var conflictingShortcuts = viewModel.Preferences.Clone().Shortcuts;
conflictingShortcuts.Navigation[NavigationShortcutCatalog.PanView] = "Left";
var blockedShortcuts = new ShortcutSettingsViewModel(conflictingShortcuts, viewModel.CommitShortcutSettings);
Check("已存绑定冲突会阻止窗口和直接提交，原有绑定不变", !blockedShortcuts.CanSave &&
    !blockedShortcuts.OkCommand.CanExecute(null) && viewModel.CommitShortcutSettings(conflictingShortcuts) != null &&
    viewModel.Preferences.Shortcuts.Navigation[NavigationShortcutCatalog.PanView] != "Left");
var navPan = navRows.Single(r => r.Definition.Id == Ao.Core.Navigation.NavigationShortcutCatalog.PanView);
navPan.ChangeCommand.Execute(null);
shortcutViewModel.HandleNavigation(navPan, NavigationInput.Left, KeyModifiers.None);
Check("导航重复拖动绑定阻止保存并保留旧绑定", shortcutViewModel.HasError && !shortcutViewModel.CanSave && navPan.Gesture == "Middle");
shortcutViewModel.HandleNavigation(navPan, NavigationInput.Left, KeyModifiers.Alt);
Check("修饰键消除导航绑定冲突", !shortcutViewModel.HasError && shortcutViewModel.CanSave && navPan.Gesture == "Alt+Left");
shortcutViewModel.ResetDefaultsCommand.Execute(null);
Check("恢复默认同时还原导航绑定", navPan.Gesture == "Middle" && shortcutViewModel.CanSave);
var shortcutTabs = shortcutWindow.FindControl<TabControl>("ShortcutTabs")!;
shortcutTabs.SelectedIndex = 1;
Check("快捷键页与面板统一使用谱面导览", shortcutTabs.SelectedItem is TabItem { Header: "谱面导览" });
Dispatcher.UIThread.RunJobs();
shortcutWindow.UpdateLayout();
Check("导航页的更改和清除按钮复用键盘布局",
    !shortcutWindow.GetVisualDescendants().OfType<ComboBox>().Any() &&
    shortcutWindow.GetVisualDescendants().OfType<Button>().Count(b => b.Content?.ToString() == "更改") == navRows.Count &&
    shortcutWindow.GetVisualDescendants().OfType<Button>().Count(b => b.Content?.ToString() == "清除") == navRows.Count);
Check("导航页加载保留全部默认绑定", navRows.All(row => row.Gesture == row.Definition.DefaultGesture));
WindowLifecycleSmoke.Preview(shortcutWindow, "navigation-shortcuts");
ControlStyleSmoke.CheckNavigation(shortcutWindow, Check);
var originalShortcuts = viewModel.Preferences.Shortcuts;
var navSettings = new ShortcutSettingsViewModel(originalShortcuts, viewModel.CommitShortcutSettings);
var livePan = navSettings.NavigationRows.Single(r => r.Definition.Id == Ao.Core.Navigation.NavigationShortcutCatalog.PanView);
livePan.ChangeCommand.Execute(null);
navSettings.HandleNavigation(livePan, NavigationInput.Right, KeyModifiers.Alt);
Check("修改对话框不提前改变运行绑定", viewModel.Overview.MatchesNavigation(Ao.Core.Navigation.NavigationShortcutCatalog.PanView,
    Ao.Core.Navigation.NavigationInput.Middle, Ao.Core.Navigation.NavigationModifiers.None));
navSettings.OkCommand.Execute(null);
Check("保存导航绑定立即应用于运行中的导览", viewModel.Preferences.Shortcuts.Navigation[Ao.Core.Navigation.NavigationShortcutCatalog.PanView] == "Alt+Right" &&
    viewModel.Overview.MatchesNavigation(Ao.Core.Navigation.NavigationShortcutCatalog.PanView, Ao.Core.Navigation.NavigationInput.Right, Ao.Core.Navigation.NavigationModifiers.Alt));
Check("恢复原快捷键设置", viewModel.CommitShortcutSettings(originalShortcuts) == null);
shortcutTabs.SelectedIndex = 0;
shortcutWindow.Close();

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

{
    var recentViewModel = new MainWindowViewModel();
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
    WindowLifecycleSmoke.DisposeModel(recentViewModel);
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

var lateReport = new TaskCompletionSource<ChartStatisticsReport>();
var changingStatistics = new StatisticsViewModel(_ => lateReport.Task);
var firstRead = changingStatistics.RefreshAsync();
changingStatistics.ResetChart(false);
lateReport.SetResult(statisticsReport);
await firstRead;
Check("换谱后迟到的统计结果不会还原旧谱面", !changingStatistics.HasData &&
    changingStatistics.Overview.Count == 0 && changingStatistics.Tree.Rows.Count == 0 && !changingStatistics.IsBusy);
changingStatistics.ResetChart(true);
Check("新谱面就绪后重新读取统计", changingStatistics.HasData);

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
statisticsWindow.Opacity = 0;
statisticsWindow.ShowActivated = false;
statisticsWindow.Show();
Dispatcher.UIThread.RunJobs();
statisticsWindow.UpdateLayout();
WindowLifecycleSmoke.Preview(statisticsWindow, "statistics");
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
Dispatcher.UIThread.RunJobs();
statisticsWindow.UpdateLayout();
Check("切换回按语句排列（视图模型）",
    statisticsViewModel.Tree!.Rows.Any(row => row.Name == "音弧（Arc）"));
statisticsWindow.Close();

var statementWindow = new StatisticsWindow { DataContext = statisticsViewModel };
statementWindow.Measure(new Size(780, 780));
statementWindow.Arrange(new Rect(0, 0, 780, 780));
Check("按语句树可以重新渲染",
    statementWindow.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "音弧（Arc）"));

var window = new MainWindow { DataContext = viewModel };
window.Measure(new Size(1180, 760));
window.Arrange(new Rect(0, 0, 1180, 760));
MenuItem? analysisMenu = window.FindControl<MenuItem>("AnalysisMenuItem");
var pointerTools = window.FindControl<MenuItem>("PointerToolsMenuItem")!;
Check("操作方式只在编辑菜单中出现并提供 V、C、D",
    !window.FindControl<Menu>("MainMenu")!.Items.Contains(pointerTools) &&
    window.FindControl<MenuItem>("EditMenuItem")!.Items.Contains(pointerTools) &&
    pointerTools.Items.OfType<MenuItem>().Select(item => item.InputGesture?.Key).SequenceEqual(new Key?[] { Key.V, Key.C, Key.D }));
Check("主菜单包含分析", analysisMenu != null && analysisMenu.Header?.ToString() == "分析(_A)");
var fingeringItem = window.FindControl<MenuItem>("FingeringPreviewMenuItem")!;
Check("手序预览是分析菜单唯一勾选项，未连接时关闭且禁用",
    analysisMenu!.Items.OfType<MenuItem>().Single(item => item.ToggleType == MenuItemToggleType.CheckBox) == fingeringItem &&
    !fingeringItem.IsChecked && fingeringItem.Command?.CanExecute(null) == false);
MenuItem? selectionMenu = window.FindControl<MenuItem>("SelectionMenuItem");
Check("选择菜单使用不冲突的 S 访问符", selectionMenu?.Header?.ToString() == "选择(_S)");
foreach (string name in new[] { "FilterTapMenuItem", "FilterHoldMenuItem", "FilterArcMenuItem" })
{
    MenuItem? item = window.FindControl<MenuItem>(name);
    Check($"筛选复选菜单 {name}", item != null && item.ToggleType == MenuItemToggleType.CheckBox &&
        item.StaysOpenOnClick && !item.IsChecked && item.Command?.CanExecute(null) == false);
}

// 运行真实菜单绑定和点击路径；仅会连接测试桥接替身。
void PumpUntil(Func<bool> ready)
{
    var deadline = DateTime.UtcNow.AddSeconds(8);
    while (!ready() && DateTime.UtcNow < deadline)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
    Dispatcher.UIThread.RunJobs();
    if (!ready()) throw new TimeoutException("筛选菜单测试等待超时。");
}

using (var filterBridge = new SelectionFilterBridge())
{
    var sessionField = typeof(MainWindowViewModel).GetField("_session",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    var filterSession = (Ao.Core.Session.ArcadeSession)sessionField.GetValue(viewModel)!;
    bool ArcFamilySelected() => filterSession.Selection.Select(n => n.Id).ToHashSet().SetEquals(new[] { 1L, 5L, 6L });
    var connect = filterSession.ConnectAsync("127.0.0.1", filterBridge.Port, CancellationToken.None);
    PumpUntil(() => connect.IsCompleted);
    connect.GetAwaiter().GetResult();
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    var tapItem = window.FindControl<MenuItem>("FilterTapMenuItem")!;
    var arcItem = window.FindControl<MenuItem>("FilterArcMenuItem")!;
    var holdItem = window.FindControl<MenuItem>("FilterHoldMenuItem")!;
    var arcButton = window.FindControl<Button>("ArcFilterButton")!;
    var apply = window.GetVisualDescendants().OfType<EditPanelView>().Single().FindControl<Button>("ApplyEditButton")!;
    Check("工具栏筛选与菜单共用命令和选中状态", arcButton.Command == arcItem.Command &&
        arcButton.Classes.Contains("selected") && window.FindControl<Button>("TapFilterButton")!.Classes.Contains("selected") &&
        !window.FindControl<Button>("HoldFilterButton")!.Classes.Contains("selected"));
    Check("混选时应用按钮只显示可编辑的 Arc 数量", viewModel.Edit.CanEdit && apply.IsVisible &&
        apply.Command == viewModel.TransformEditor.ApplyCommand && (string?)apply.Content == "应用平移（1）");
    filterBridge.RejectEdits = true;
    apply.Command!.Execute(null);
    PumpUntil(() => !viewModel.Busy && apply.Command.CanExecute(null));
    Check("编辑失败时就地显示原因，并更新折叠日志", viewModel.Edit.Failed &&
        viewModel.Edit.Hint.Contains("谱面已改变") && viewModel.Log.Latest.Contains(viewModel.Edit.Hint));
    filterBridge.RejectEdits = false;
    apply.Command.Execute(null);
    PumpUntil(() => !viewModel.Busy && apply.Command.CanExecute(null));
    Check("重试成功后显示实际修改数量", !viewModel.Edit.Failed && viewModel.Edit.Hint.Contains("修改 1 条") &&
        viewModel.Log.Latest.Contains(viewModel.Edit.Hint));
    var unchangedRow = viewModel.Selection.Rows[1];
    var replaceSelection = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => replaceSelection.IsCompleted);
    Check("相同选择轮询后保留操作结果并复用未变化的行", viewModel.Edit.Hint.Contains("修改 1 条") &&
          viewModel.Selection.Rows[1] == unchangedRow);
    filterBridge.SelectManually(8, 2);
    replaceSelection = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => replaceSelection.IsCompleted);
    Check("更换等量 Arc 后清除旧反馈", viewModel.Edit.Hint == "" &&
          viewModel.Selection.ArcCount == 1 && viewModel.Selection.Rows.Any(row => row.Id == 8));
    filterBridge.SelectManually(1, 2);
    replaceSelection = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => replaceSelection.IsCompleted);
    viewModel.Edit.SelectedCategory = viewModel.Edit.Categories[1];
    Check("切换细分时同步应用命令和文案", apply.Command == viewModel.SplitEditor.ApplyCommand &&
        (string?)apply.Content == "执行细分（1）" && viewModel.Edit.Hint == "");
    viewModel.Edit.SelectedCategory = viewModel.Edit.Categories[2];
    Check("批量吸附未选基准时解释不可执行的原因", apply.Command == viewModel.DockEditor.ApplyCommand &&
        !apply.Command!.CanExecute(null) && viewModel.Edit.Hint.Contains("第一基准"));
    viewModel.Edit.SelectedCategory = viewModel.Edit.Categories[0];
    Check("手动混合选择同步勾选但不扩大选择",
        tapItem.IsChecked && arcItem.IsChecked && !holdItem.IsChecked && filterSession.Selection.Count == 2);
    arcButton.Command!.Execute(null);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("纯 Tap 选择禁用 Arc 编辑并给出提示", !arcButton.Classes.Contains("selected") &&
        !apply.Command!.CanExecute(null) && viewModel.Edit.Hint.Contains("选择 Arc"));
    Check("取消 arc 后即时选中区间内全部 tap",
        !arcItem.IsChecked && tapItem.IsChecked && filterSession.Selection.Count == 2 &&
        filterSession.Selection.All(n => n.Kind == "tap"));
    tapItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("取消全部菜单勾选清空选择", !tapItem.IsChecked && !arcItem.IsChecked && filterSession.Selection.Count == 0);
    arcItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("菜单勾选 Arc 连同其 ArcTap 入选并保留原区间", arcItem.IsChecked && ArcFamilySelected() && !tapItem.IsChecked);
    filterBridge.SelectManually(3);
    var refreshFilter = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => refreshFilter.IsCompleted);
    refreshFilter.GetAwaiter().GetResult();
    Check("新的手动选择重新同步复选状态",
        tapItem.IsChecked && !arcItem.IsChecked && filterSession.Selection.Single().Id == 3);
    holdItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("未完整落入区间的 hold 不被选中", holdItem.IsChecked && filterSession.Selection.Single().Id == 3);

    filterBridge.SelectManually(1, 2);
    refreshFilter = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => refreshFilter.IsCompleted);
    refreshFilter.GetAwaiter().GetResult();
    Check("筛选菜单显示三个默认快捷键",
        tapItem.InputGesture?.Key == Key.D1 && holdItem.InputGesture?.Key == Key.D2 &&
        arcItem.InputGesture?.Key == Key.D3 && arcItem.InputGesture.KeyModifiers == KeyModifiers.Control);

    void PressKey(Control target, Key key, KeyModifiers modifiers = KeyModifiers.Control)
        => target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
            Key = key, KeyModifiers = modifiers });

    void ReleaseKey(Control target, Key key)
        => target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
    var native = filterBridge.NativeEvents;
    PressKey(window, Key.Space, KeyModifiers.None);
    PressKey(window, Key.Space, KeyModifiers.None);
    ReleaseKey(window, Key.Space);
    PressKey(window, Key.Space, KeyModifiers.Shift);
    ReleaseKey(window, Key.Space);
    PumpUntil(() => native.Count >= 4);
    Check("AO 主窗按住空格不会重复触发，松键保留起始组合",
        native.SequenceEqual(new[] { "down/Play When Holding", "up/Play When Holding", "down/Preview When Holding", "up/Preview When Holding" }));
    native.Clear();
    var previousPasteMode = viewModel.Preferences.Clipboard.PasteMode;
    viewModel.Preferences.Clipboard.PasteMode = Ao.Core.Preferences.PastePreference.Clipboard;
    foreach (int count in new[] { 1, 0 })
    {
        filterBridge.PausePaste = new(TaskCreationOptions.RunContinuationsAsynchronously);
        PressKey(window, Key.V);
        ReleaseKey(window, Key.V);
        PressKey(window, Key.M);
        ReleaseKey(window, Key.M);
        PressKey(window, Key.Space, KeyModifiers.None);
        ReleaseKey(window, Key.Space);
        PumpUntil(() => filterBridge.PausePaste.Task.IsCompleted && native.Count >= 2);
        Check("等待粘贴时镜像暂缓，播放和松键立即转发",
            native.SequenceEqual(new[] { "down/Play When Holding", "up/Play When Holding" }));
        native.Clear();
        var reply = filterBridge.FinishPasteAsync(count);
        PumpUntil(() => reply.IsCompleted && viewModel.PasteCommand.CanExecute(null));
        PressKey(window, Key.S);
        ReleaseKey(window, Key.S);
        PumpUntil(() => native.Contains("up/Save"));
        Check(count == 1 ? "粘贴完成后补发镜像的按下与释放" : "未粘贴任何物件时不镜像原选择",
            native.SequenceEqual(count == 1 ? new[] { "down/Mirror", "up/Mirror", "down/Save", "up/Save" }
                : new[] { "down/Save", "up/Save" }));
        native.Clear();
    }
    filterBridge.PausePaste = null;
    viewModel.Preferences.Clipboard.PasteMode = previousPasteMode;
    var inputField = new TextBox();
    var ordinaryFloat = new FloatingPanelWindow { HostViewModel = viewModel, Content = inputField,
        Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
    ordinaryFloat.Show();
    PressKey(inputField, Key.Space, KeyModifiers.None);
    ReleaseKey(inputField, Key.Space);
    PressKey(inputField, Key.S);
    ReleaseKey(inputField, Key.S);
    PressKey(window, Key.Enter, KeyModifiers.None);
    ReleaseKey(window, Key.Enter);
    PressKey(ordinaryFloat, Key.F8, KeyModifiers.None);
    ReleaseKey(ordinaryFloat, Key.F8);
    PressKey(ordinaryFloat, Key.S);
    ReleaseKey(ordinaryFloat, Key.S);
    PumpUntil(() => native.Count >= 4);
    Check("浮窗采用 A+ 重绑键，跳过未绑定键及文本输入",
        native.SequenceEqual(new[] { "down/Play Or Pause", "up/Play Or Pause", "down/Save", "up/Save" }));
    native.Clear();
    PressKey(ordinaryFloat, Key.Space, KeyModifiers.None);
    ordinaryFloat.Close();
    PumpUntil(() => native.Count >= 2);
    Check("关闭普通浮窗主动释放尚未松开的键", native.SequenceEqual(new[] { "down/Play When Holding", "reset/" }));
    native.Clear();
    PressKey(window, Key.C, KeyModifiers.None);
    PumpUntil(() => viewModel.IsSplitTool);
    Check("AO 的工具快捷键优先于 A+ 同键绑定", native.IsEmpty);
    Check("C 通过桥接切换切分工具并同步菜单和工具栏", viewModel.IsSplitTool && !viewModel.IsSelectTool &&
        window.FindControl<Button>("SplitToolButton")!.Classes.Contains("selected") &&
        !window.FindControl<Button>("SelectToolButton")!.Classes.Contains("selected"));
    PressKey(window, Key.D, KeyModifiers.None);
    PumpUntil(() => viewModel.IsEndpointTool);
    Check("D 从切分切换到端点，菜单与工具栏互斥", viewModel.IsEndpointTool &&
        !viewModel.IsSelectTool && !viewModel.IsSplitTool &&
        window.FindControl<Button>("EndpointToolButton")!.Classes.Contains("selected") &&
        !window.FindControl<Button>("SplitToolButton")!.Classes.Contains("selected") &&
        pointerTools.Items.OfType<MenuItem>().Single(item => item.IsChecked).InputGesture?.Key == Key.D);
    PressKey(window, Key.V, KeyModifiers.None);
    PumpUntil(() => viewModel.IsSelectTool);
    Check("V 通过桥接返回普通选择", viewModel.IsSelectTool);

    PressKey(window, Key.D3);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("主窗口 Ctrl+3 切换 Arc 并立即筛选", !arcItem.IsChecked && tapItem.IsChecked &&
        filterSession.Selection.Count == 2 && filterSession.Selection.All(n => n.Kind == "tap"));
    PressKey(window, Key.D1);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("主窗口 Ctrl+1 清空最后一种类型", !tapItem.IsChecked && filterSession.Selection.Count == 0);
    PressKey(window, Key.D3);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("Ctrl+3 从原区间恢复 Arc 及其 ArcTap", arcItem.IsChecked && ArcFamilySelected() && !tapItem.IsChecked);

    var shortcutFloating = new FloatingPanelWindow { HostViewModel = viewModel };
    PressKey(shortcutFloating, Key.D2);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("浮动窗口 Ctrl+2 保留已选 Arc 及其 ArcTap", holdItem.IsChecked && ArcFamilySelected());
    var shortcutTextBox = new TextBox();
    shortcutFloating.Content = shortcutTextBox;
    PressKey(shortcutTextBox, Key.D2);
    Check("文本输入框内不触发筛选快捷键", holdItem.IsChecked && viewModel.SelectionFilter.CanFilter);

    Check("筛选快捷键设置可保存", viewModel.CommitShortcutSettings(viewModel.Preferences.Shortcuts) == null);
    PumpUntil(() => filterBridge.ShortcutBindings.Count == 13);
    Check("三个快捷键推送 A+ 为 Digit1/2/3",
        filterBridge.ShortcutBindings.Any(b => b.Action == Ao.Core.Editing.EditShortcutCatalog.FilterTap && b.Key == "Digit1" && b.Ctrl) &&
        filterBridge.ShortcutBindings.Any(b => b.Action == Ao.Core.Editing.EditShortcutCatalog.FilterHold && b.Key == "Digit2" && b.Ctrl) &&
        filterBridge.ShortcutBindings.Any(b => b.Action == Ao.Core.Editing.EditShortcutCatalog.FilterArc && b.Key == "Digit3" && b.Ctrl));
    var invokeShortcut = filterBridge.InvokeShortcutAsync(Ao.Core.Editing.EditShortcutCatalog.FilterArc);
    PumpUntil(() => invokeShortcut.IsCompleted && !viewModel.SelectionFilter.ArcChecked && viewModel.SelectionFilter.CanFilter);
    invokeShortcut.GetAwaiter().GetResult();
    Check("A+ 快捷键取消 Arc 时一并取消 ArcTap", !arcItem.IsChecked && filterSession.Selection.Count == 0);

    var remappedShortcuts = new Ao.Core.Preferences.ShortcutPreferences
    {
        Edit = new Dictionary<string, string>(viewModel.Preferences.Shortcuts.Edit)
    };
    remappedShortcuts.Edit[Ao.Core.Editing.EditShortcutCatalog.FilterArc] = "Ctrl+Alt+3";
    remappedShortcuts.Edit[Ao.Core.Editing.EditShortcutCatalog.FilterTap] = "";
    Check("可自定义和清除筛选快捷键", viewModel.CommitShortcutSettings(remappedShortcuts) == null);
    PumpUntil(() => filterBridge.ShortcutBindings.Count == 12);
    Check("筛选菜单与 A+ 配置同步更新绑定",
        tapItem.InputGesture == null && arcItem.InputGesture?.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt) &&
        !filterBridge.ShortcutBindings.Any(b => b.Action == Ao.Core.Editing.EditShortcutCatalog.FilterTap));
    Check("旧绑定立即失效", !viewModel.TryHandleEditShortcut(Key.D3, KeyModifiers.Control));
    PressKey(window, Key.D3, KeyModifiers.Control | KeyModifiers.Alt);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("自定义快捷键同样选中 Arc 及其 ArcTap", arcItem.IsChecked && ArcFamilySelected());
    filterBridge.AddSelectionOperationNotes();
    filterBridge.SelectManually(3);
    refreshFilter = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => refreshFilter.IsCompleted);
    refreshFilter.GetAwaiter().GetResult();
    var beforeItem = window.FindControl<MenuItem>("SelectBeforeMenuItem")!;
    var afterItem = window.FindControl<MenuItem>("SelectAfterMenuItem")!;
    var invertItem = window.FindControl<MenuItem>("InvertSelectionMenuItem")!;
    beforeItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("向前选择菜单保留当前选择并补入较早 Tap",
        filterSession.Selection.Select(n => n.Id).ToHashSet().SetEquals(new long[] { 2, 3, 9 }));
    afterItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("向后选择菜单以当前最晚终点扩展",
        filterSession.Selection.Select(n => n.Id).ToHashSet().SetEquals(new long[] { 2, 3, 9, 10 }));
    invertItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.InvertCommand.CanExecute(null));
    Check("反选空集时禁用向前向后，保留 Tap 条件",
        filterSession.Selection.Count == 0 && tapItem.IsChecked &&
        !beforeItem.Command!.CanExecute(null) && !afterItem.Command!.CanExecute(null));
    invertItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("反选菜单可从空集恢复全谱 Tap", filterSession.Selection.Count == 4);
    holdItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("扩展后类型筛选使用新的区间", filterSession.Selection.Count(n => n.Kind == "hold") == 3);
    filterBridge.SelectManually(1, 7);
    refreshFilter = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => refreshFilter.IsCompleted);
    refreshFilter.GetAwaiter().GetResult();
    invertItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("反选菜单将部分选中的父子组整组取消",
        filterSession.Selection.Select(n => n.Id).ToHashSet().SetEquals(new long[] { 13, 14, 15, 16 }));

    var allItem = window.FindControl<MenuItem>("SelectAllMenuItem")!;
    var sameTypesItem = window.FindControl<MenuItem>("SelectSameTypesMenuItem")!;
    var clearItem = window.FindControl<MenuItem>("ClearSelectionMenuItem")!;
    Check("全选菜单显示默认快捷键", allItem.InputGesture?.Key == Key.A &&
        allItem.InputGesture.KeyModifiers == KeyModifiers.Control && sameTypesItem.InputGesture?.Key == Key.A &&
        sameTypesItem.InputGesture.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift));
    filterBridge.SelectManually(3);
    refreshFilter = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => refreshFilter.IsCompleted);
    refreshFilter.GetAwaiter().GetResult();
    PressKey(window, Key.A, KeyModifiers.Control | KeyModifiers.Shift);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("Ctrl+Shift+A 按类型全谱选取，不受原区间限制",
        filterSession.Selection.Select(n => n.Id).ToHashSet().SetEquals(new long[] { 2, 3, 9, 10 }));
    clearItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("取消选择保留类型和区间，允许同类型全选",
        filterSession.Selection.Count == 0 && tapItem.IsChecked && !arcItem.IsChecked &&
        sameTypesItem.Command!.CanExecute(null));
    holdItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("取消后修改筛选仍使用保留的区间", filterSession.Selection.Count(n => n.Kind == "hold") == 3);
    PressKey(window, Key.A);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("Ctrl+A 全选所有类型与 ArcTap，含原区间外的音符",
        filterSession.Selection.Count == 16 && tapItem.IsChecked && holdItem.IsChecked && arcItem.IsChecked);
    clearItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    PressKey(shortcutFloating, Key.A);
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("浮动窗口 Ctrl+A 在无当前选择时也能全选", filterSession.Selection.Count == 16);
    clearItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    PressKey(shortcutTextBox, Key.A);
    PressKey(shortcutTextBox, Key.A, KeyModifiers.Control | KeyModifiers.Shift);
    Check("文本框内全选快捷键不改变谱面选择", filterSession.Selection.Count == 0);
    sameTypesItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    PumpUntil(() => viewModel.SelectionFilter.CanFilter);
    Check("同类型全选菜单可从取消状态恢复全谱选择", filterSession.Selection.Count == 16);
    filterBridge.SelectManually(3);
    refreshFilter = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => refreshFilter.IsCompleted);
    refreshFilter.GetAwaiter().GetResult();
    invokeShortcut = filterBridge.InvokeShortcutAsync(Ao.Core.Editing.EditShortcutCatalog.SelectSameTypes);
    PumpUntil(() => invokeShortcut.IsCompleted && filterSession.Selection.Count == 4 && viewModel.SelectionFilter.CanFilter);
    invokeShortcut.GetAwaiter().GetResult();
    Check("A+ 同类型全选事件使用当前勾选类型", filterSession.Selection.All(n => n.Kind == "tap"));
    invokeShortcut = filterBridge.InvokeShortcutAsync(Ao.Core.Editing.EditShortcutCatalog.SelectAll);
    PumpUntil(() => invokeShortcut.IsCompleted && filterSession.Selection.Count == 16 && viewModel.SelectionFilter.CanFilter);
    invokeShortcut.GetAwaiter().GetResult();
    Check("A+ 全选事件选中全部类型", filterSession.Selection.Count == 16);
    filterBridge.SelectManually(1);
    var buildReference = viewModel.SelectionFilter.RefreshAsync();
    PumpUntil(() => buildReference.IsCompleted && viewModel.DockEditor.AddReferenceCommand.CanExecute(null));
    viewModel.DockEditor.AddReferenceCommand.Execute(null);
    PumpUntil(() => !viewModel.Busy && viewModel.DockEditor.ReferenceGroups.Count == 1);
    var firstChart = filterSession.CurrentChart;
    var firstRow = viewModel.Selection.Rows.Single();
    var originalLayout = viewModel.Panels.Select(panel => panel.Id).ToArray();
    var originalCategory = viewModel.Edit.SelectedCategory;
    var savedRefresh = filterSession.RefreshSelectionAsync(default);
    PumpUntil(() => savedRefresh.IsCompleted);
    Check("相同谱面刷新保留吸附基准", viewModel.DockEditor.ReferenceA != null && firstChart == filterSession.CurrentChart);

    void TogglePreview() => fingeringItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    var previews = filterBridge.PreviewVersions;
    Check("已连接后手序预览默认关闭", !fingeringItem.IsChecked && fingeringItem.Command!.CanExecute(null) && previews.IsEmpty);
    filterBridge.PausePreviewReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TogglePreview();
    PumpUntil(() => previews.Count == 1);
    TogglePreview();
    filterBridge.PausePreviewReply.SetResult();
    PumpUntil(() => previews.Count == 2);
    Check("等待启用回包时仍可关闭，迟到的回包不重新勾选",
        !fingeringItem.IsChecked && previews.SequenceEqual(new long[] { 1, 0 }));
    filterBridge.RejectPreview = true;
    TogglePreview();
    PumpUntil(() => !fingeringItem.IsChecked && viewModel.Log.Text.Contains("预览不可用"));
    Check("A+ 拒绝手序预览后取消勾选并报告错误", !viewModel.IsFingeringPreview && previews.Count == 2);
    filterBridge.RejectPreview = false;
    TogglePreview();
    PumpUntil(() => previews.Count == 3);
    for (int i = 0; i < 2; i++)
    {
        filterBridge.AdvanceRevision();
        var edited = filterSession.RefreshSelectionAsync(default);
        PumpUntil(() => edited.IsCompleted);
        edited.GetAwaiter().GetResult();
    }
    PumpUntil(() => previews.Contains(3));
    Check("连续改谱只重算最后一版，保留当前选择",
        fingeringItem.IsChecked && previews.SequenceEqual(new long[] { 1, 0, 1, 3 }) && filterSession.Selection.Single().Id == 1);
    var previewFailure = filterBridge.FailPreviewAsync();
    PumpUntil(() => previewFailure.IsCompleted && !fingeringItem.IsChecked);
    Check("A+ 主动停止手序预览时同步菜单和日志", viewModel.Log.Text.Contains("皮肤加载失败"));
    TogglePreview();
    PumpUntil(() => previews.Count == 5);
    filterBridge.Reload();
    var reload = filterSession.RefreshSelectionAsync(default);
    PumpUntil(() => reload.IsCompleted && viewModel.DisplayedChart != firstChart);
    Check("换谱关闭手序预览且不向新谱发送旧指令", !fingeringItem.IsChecked && previews.Count == 5);
    Check("重载清空基准组与引用并重建同号物件行", viewModel.DockEditor.ReferenceGroups.Count == 0 &&
        viewModel.DockEditor.ReferenceA == null && viewModel.DockEditor.ReferenceB == null &&
        viewModel.DockEditor.SelectedReference == null && viewModel.Selection.Rows.Single() != firstRow);
    Check("换谱保留工作区和当前工具参数面板", viewModel.Panels.Select(panel => panel.Id).SequenceEqual(originalLayout) &&
        viewModel.Edit.SelectedCategory == originalCategory);
    TogglePreview();
    PumpUntil(() => previews.Count == 6);
    var disconnect = filterSession.DisconnectAsync();
    PumpUntil(() => disconnect.IsCompleted);
    disconnect.GetAwaiter().GetResult();
    Check("断线清除并禁用手序预览", !fingeringItem.IsChecked && fingeringItem.Command?.CanExecute(null) == false);
    Check("断开连接清除勾选并禁用筛选", !tapItem.IsChecked && !holdItem.IsChecked &&
        !arcItem.IsChecked && tapItem.Command?.CanExecute(null) == false);
    Check("断开后清空工具栏旧工程、选中物件和编辑反馈", viewModel.Project.DisplayName == "谱面库" &&
        !viewModel.Selection.Rows.Any() && !viewModel.Edit.CanEdit && !apply.IsVisible && viewModel.Edit.Hint == "");
    Check("断开连接禁用三项选择操作", !beforeItem.Command!.CanExecute(null) &&
        !afterItem.Command!.CanExecute(null) && !invertItem.Command!.CanExecute(null));
    Check("断开连接禁用全选和取消选择", !allItem.Command!.CanExecute(null) &&
        !sameTypesItem.Command!.CanExecute(null) && !clearItem.Command!.CanExecute(null));
}

shortcutViewModel.Rows[0].ChangeCommand.Execute(null);
shortcutViewModel.HandleKey(Key.S, KeyModifiers.Alt);
Check("Alt+S 保留给选择菜单", shortcutViewModel.HasError && shortcutViewModel.IsCapturing);
shortcutViewModel.HandleKey(Key.Escape, KeyModifiers.None);
viewModel.Edit.SelectedCategory = viewModel.Edit.Categories[1];
window.Measure(new Size(1180, 760));
window.Arrange(new Rect(0, 0, 1180, 760));
viewModel.Edit.SelectedCategory = viewModel.Edit.Categories[2];
window.Measure(new Size(1180, 760));
window.Arrange(new Rect(0, 0, 1180, 760));
Console.WriteLine("PASS  MainWindow 布局完成");
double overviewDockWidth = window.FindControl<Grid>("WorkspaceGrid")!.ColumnDefinitions[2].ActualWidth;
window.Width = 1500;
window.Measure(new Size(1500, 760)); window.Arrange(new Rect(0, 0, 1500, 760));
Check("主窗口拉宽后导航停靠列仍保持固定宽度", overviewDockWidth == viewModel.Overview.PanelWidth + 8 &&
    window.FindControl<Grid>("WorkspaceGrid")!.ColumnDefinitions[2].ActualWidth == overviewDockWidth);
Check("导航列不允许拖动分隔条拉宽", !window.FindControl<GridSplitter>("OverviewSplitter")!.IsEnabled);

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

Console.WriteLine();
OverviewSmoke.Run(Check, viewModel);
// 生命周期测试会结束 UI 调度器，先排空其余测试窗口的异步清理。
WindowLifecycleSmoke.DisposeModel(viewModel);
return FinishTests();

int FinishTests(bool skinOnly = false)
{
    if (!skinOnly) WindowLifecycleSmoke.Run(Check, args.Contains("--menu-exit"));
    try
    {
        Directory.Delete(smokeConfig, recursive: true);
    }
    catch
    {
        // 临时目录清理失败不影响测试结果。
    }

    Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
    return failures == 0 ? 0 : 1;
}
