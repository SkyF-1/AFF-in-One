using Ao.Core.Localization;
using Ao.Bridge;
using Ao.App.Settings;
using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Preferences;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

/// <summary>在独立配置下运行真实的桌面生命周期，唯一连接目标是本进程的测试桥。</summary>
internal static class WindowLifecycleSmoke
{
    public static void Run(Action<string, bool> check, bool menuExit)
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        var main = (MainWindow)desktop.MainWindow!;
        var model = (MainWindowViewModel)main.DataContext!;
        int exits = 0;
        desktop.Exit += (_, _) => exits++;
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
        });
        FloatingPanelWindow Floating(PanelViewModel panel) => desktop.Windows.OfType<FloatingPanelWindow>()
            .Single(w => w.DataContext == panel);

        check("主窗口控制应用生命周期", desktop.ShutdownMode == ShutdownMode.OnMainWindowClose);
        main.Show();
        Dispatcher.UIThread.RunJobs();
        main.UpdateLayout();
        var editor = main.GetVisualDescendants().OfType<EditPanelView>().Single();
        check("离线时禁用编辑，只显示连接入口", !editor.FindControl<Button>("ApplyEditButton")!.IsVisible &&
            !editor.GetVisualDescendants().OfType<TabControl>().Single().IsEnabled &&
            editor.GetVisualDescendants().OfType<Button>().Any(b => b.Command == model.ConnectCommand && b.IsVisible));
        Preview(main, "workspace-offline");
        TitleBarSmoke.Check(main, check);
        model.OpenPreferencesCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preferences = desktop.Windows.OfType<PreferencesWindow>().Single();
        preferences.UpdateLayout();
        Preview(preferences, "preferences");
        TitleBarSmoke.Check(preferences, check);

        var language = preferences.FindControl<ComboBox>("LanguagePicker")!;
        var settings = (PreferencesViewModel)preferences.DataContext!;
        var operation = model.TransformEditor.SelectedOperation;
        var parameter = model.TransformEditor.Parameters.First();
        string previousLog = model.Log.Latest;
        string originalMenu = main.FindControl<MenuItem>("FileMenuItem")!.Header!.ToString()!;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        language.SelectedItem = settings.LanguageOptions.Single(option => option.Id == Loc.English);
        check("选择语言不提前更改界面", Loc.Current == Loc.Chinese && settings.SelectedLanguage.Id == Loc.English);
        settings.ApplyCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        preferences.UpdateLayout();
        main.UpdateLayout();
        check("应用后在原窗口切换英文菜单、首选项和面板",
            Loc.Current == Loc.English && preferences.Title == "Preferences" &&
            main.FindControl<MenuItem>("FileMenuItem")!.Header?.ToString() == "_File" &&
            model.RightPanel?.Title == "Edit" && model.Overview.Status == "Disconnected" &&
            model.Project.DisplayName == "Chart library" && model.Edit.Categories.First().Title == "Transform" &&
            settings.ThemeOptions[0] == "System" && settings.SkinOptions[0].Label == "Default");
        check("语言选择持久化，保留编辑参数、区域格式和日志",
            new PreferencesStore(SettingsPaths.PreferencesFile).Load(out _).Appearance.Language == Loc.English &&
            model.TransformEditor.SelectedOperation == operation && operation?.DisplayName == "Move" &&
            model.TransformEditor.Parameters.First() == parameter && parameter.DisplayName == "X offset" &&
            culture == System.Globalization.CultureInfo.CurrentCulture && model.Log.Text.Contains(previousLog) &&
            model.Log.Latest.Contains("Preferences saved."));
        check("英文错误映射忽略原始诊断", BridgeText.Describe(new BridgeFailure
            { ErrorCode = BridgeErrorCode.NotConnected, Diagnostic = "尚未就绪" }) == "Not connected to Arcade-plus.");
        var transformTab = editor.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Transform");
        check("英文编辑标签完整", transformTab.Bounds.Width > 55);
        var skinPicker = preferences.FindControl<ComboBox>("SkinPicker")!;
        check("默认皮肤仍被选中且显示英文名称", skinPicker.SelectedIndex == 0 &&
            skinPicker.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Default"));
        Preview(main, "workspace-en");
        Preview(preferences, "preferences-en");
        language.SelectedItem = settings.LanguageOptions.Single(option => option.Id == Loc.Chinese);
        settings.ApplyCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        check("切回中文仍保留原编辑器和主题", Loc.Current == Loc.Chinese &&
            main.FindControl<MenuItem>("FileMenuItem")!.Header?.ToString() == originalMenu &&
            settings.ThemeIndex == (int)model.Preferences.Appearance.Theme && operation?.DisplayName == "平移");
        language.SelectedIndex = 0;
        settings.ApplyCommand.Execute(null);
        language.SelectedItem = settings.LanguageOptions.Single(option => option.Id == Loc.English);
        preferences.FindControl<TabControl>("PreferenceTabs")!.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        preferences.UpdateLayout();
        Preview(preferences, "preferences-edit");
        preferences.Close();
        Dispatcher.UIThread.RunJobs();
        check("关闭时放弃待提交的语言", Loc.Current == Loc.Chinese &&
            model.Preferences.Appearance.Language == Loc.SystemLanguage);
        var selection = main.GetVisualDescendants().OfType<SelectionView>().Single();
        var columns = selection.FindControl<Panel>("ColumnHeaders")!.Children;
        check("宽表格显示全部列", columns.Count == 8 && columns.All(c => c.IsVisible));
        void Toggle(string name) => main.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        LibrarySmoke.Run(main, model, desktop, check);
        var project = model.Panels.Single(p => p.Id == "project");
        model.TogglePanelCommand.Execute(project);
        Toggle("LogButton");
        Dispatcher.UIThread.RunJobs();
        main.UpdateLayout();
        check("菜单展开工程、工具栏展开日志后，表格按可用宽度收起次要列", model.HasLeftPanel && model.HasBottomPanel &&
            columns[0].IsVisible && columns[1].IsVisible && !columns[7].IsVisible &&
            columns.Last(c => c.IsVisible).Bounds.Right >= selection.Bounds.Width - 6);
        model.TogglePanelCommand.Execute(project);
        check("再次点击窗口菜单收起工程", !model.HasLeftPanel);
        LogPanelSmoke.Check(main, model, check);
        var edit = model.RightPanel!;
        var log = model.BottomPanel!;
        var overview = model.FarRightPanel!;
        edit.ToggleFloatCommand.Execute(null);
        log.ToggleFloatCommand.Execute(null);
        overview.IsTopmost = true;
        overview.ToggleFloatCommand.Execute(null);
        model.OpenStatisticsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        check("多浮窗首次打开错开位置，置顶与标题绑定有效",
            Floating(edit).Position != Floating(log).Position && Floating(overview).Topmost &&
            Floating(overview).Title == overview.Title);
        check("浮窗保持独立，统计窗口跟随主窗口", Floating(edit).Owner == null &&
            desktop.Windows.OfType<StatisticsWindow>().Single().Owner == main);
        TitleBarSmoke.Check(desktop.Windows.OfType<StatisticsWindow>().Single(), check);
        var statistics = desktop.Windows.OfType<StatisticsWindow>().Single();
        var originalSettings = model.Preferences.Clone();
        var english = originalSettings.Clone();
        english.Appearance.Language = Loc.English;
        model.CommitPreferences(english);
        Dispatcher.UIThread.RunJobs();
        check("浮窗和统计窗口即时切换", Floating(edit).Title == "Edit" &&
            ((StatisticsViewModel)statistics.DataContext!).TreeModes[0] == "By statement");
        model.CommitPreferences(originalSettings);
        Dispatcher.UIThread.RunJobs();
        LogPanelSmoke.Check(Floating(log), model, check);
        main.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
        check("最小化主窗口保留独立浮窗", Floating(overview).IsVisible &&
            Floating(overview).WindowState == WindowState.Normal && Floating(edit).IsVisible);
        main.WindowState = WindowState.Normal;

        void CancelClose(object? sender, WindowClosingEventArgs e) => e.Cancel = true;
        main.Closing += CancelClose;
        model.ExitCommand.Execute(null);
        main.Closing -= CancelClose;
        check("菜单退出可取消，取消时保留全部窗口且不写布局", desktop.Windows.Count == 5 &&
            exits == 0 && !File.Exists(SettingsPaths.WorkspaceFile));

        var editWindow = Floating(edit);
        var screen = main.Screens.ScreenFromWindow(main) ?? main.Screens.Primary!;
        editWindow.Width = 388;
        editWindow.Height = 266;
        editWindow.Position = new PixelPoint(screen.WorkingArea.X + 50, screen.WorkingArea.Y + 65);
        Dispatcher.UIThread.RunJobs();
        var position = editWindow.Position;
        editWindow.Close();
        check("系统关闭浮窗同步菜单和停靠区", !edit.IsOpen && !edit.IsFloating &&
            edit.CheckMark.Trim() == "" && !model.HasRightPanel && editWindow.HostViewModel == null);
        model.TogglePanelCommand.Execute(edit);
        check("一次菜单点击即可找回面板", model.RightPanel == edit);
        edit.ToggleFloatCommand.Execute(null);
        bool Restored(FloatingPanelWindow window) => window.Position == position &&
            Math.Abs(window.Width - 388) < 1 && Math.Abs(window.Height - 266) < 1;
        check("浮窗再次打开恢复位置和尺寸", Restored(Floating(edit)));
        edit.ToggleFloatCommand.Execute(null);
        check("回停靠区时面板仍打开", model.RightPanel == edit && edit.IsOpen && !edit.IsFloating);
        edit.ToggleFloatCommand.Execute(null);
        log.CloseCommand.Execute(null);
        check("标题栏关闭浮窗同步模型", !log.IsOpen && !log.IsFloating && !model.HasBottomPanel);
        model.TogglePanelCommand.Execute(log);
        log.ToggleFloatCommand.Execute(null);
        Floating(overview).SnapRight(screen);
        WorkspaceSmoke.Run(main, desktop, check);
        check("从自定义布局恢复多个浮窗且尺寸和置顶正确", Restored(Floating(edit)) &&
            Floating(overview).IsRightSnapped && Floating(overview).Topmost && Floating(log).IsVisible);

        main.DataContext = null;
        model.SaveWorkspace(300, 320, 220, main.Width, main.Height, main.Position.X, main.Position.Y, false);
        var layout = WorkspaceStore.Load(SettingsPaths.WorkspaceFile, out _);
        layout.Panels.Single(p => p.Id == log.Id).FloatingWindow = new(900000, -900000, 50000, 50000);
        check("写入离屏测试布局", WorkspaceStore.Save(SettingsPaths.WorkspaceFile, layout) == null);
        var replacement = new MainWindowViewModel();
        main.DataContext = replacement;
        edit.ToggleFloatCommand.Execute(null);
        edit.ToggleFloatCommand.Execute(null);
        model.ExitCommand.Execute(null);
        check("切换工作区解除旧面板和退出事件", desktop.Windows.Count == 4 && main.IsVisible &&
            desktop.Windows.OfType<FloatingPanelWindow>().All(w => w.HostViewModel == replacement));
        DisposeModel(model);
        model = replacement;
        edit = model.Panels.Single(p => p.Id == "edit");
        overview = model.Panels.Single(p => p.Id == "overview");
        var restoredLog = Floating(model.Panels.Single(p => p.Id == "log"));
        var target = main.Screens.ScreenFromWindow(restoredLog)!;
        check("离屏或过大的浮窗恢复到可用工作区", target.WorkingArea.Contains(restoredLog.Position) &&
            restoredLog.Width * target.Scaling <= target.WorkingArea.Width + 1 &&
            restoredLog.Height * target.Scaling <= target.WorkingArea.Height + 1);
        check("重新读取工作区保留位置、置顶和贴边", Restored(Floating(edit)) &&
            Floating(overview).IsRightSnapped && Floating(overview).Topmost);

        using var bridge = new SelectionFilterBridge { HoldEdits = true, Chart = LibrarySmoke.ActiveChart() };
        model.Preferences.Connection.Host = "127.0.0.1";
        model.Preferences.Connection.Port = bridge.Port;
        model.ConnectCommand.Execute(null);
        PumpUntil(() => model.IsConnected && !model.Busy && model.Overview.Scene != null);
        model.ApplyLayout(LayoutPreset.Standard);
        Dispatcher.UIThread.RunJobs();
        main.UpdateLayout();
        var table = main.GetVisualDescendants().OfType<SelectionView>().Single();
        check("连接后实际表格渲染混合选择", table.GetVisualDescendants().OfType<ListBoxItem>().Count() == 2 &&
            table.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Arc" && t.IsEffectivelyVisible) &&
            model.Project.DisplayName.Contains("Aurora") && model.Project.DisplayName.Contains("Future"));
        Preview(main, "workspace-connected");
        PumpUntil(() => bridge.UiLanguage == Loc.Chinese);
        string[] actionIds = bridge.ShortcutBindings.Select(b => b.Action).ToArray();
        var oldSettings = model.Preferences.Clone();
        var updated = oldSettings.Clone();
        updated.Appearance.Language = Loc.English;
        var firstRow = model.Selection.Rows.First();
        model.CommitPreferences(updated);
        PumpUntil(() => bridge.UiLanguage == Loc.English);
        main.UpdateLayout();
        check("连接中同步显示语言，快捷键、选区、编辑权限保持不变",
            actionIds.SequenceEqual(bridge.ShortcutBindings.Select(b => b.Action)) && model.Edit.CanEdit &&
            model.Selection.Rows.First() == firstRow && model.Selection.Summary.StartsWith("Selected:"));
        Preview(main, "workspace-connected-en");
        model.CommitPreferences(oldSettings);
        PumpUntil(() => bridge.UiLanguage == Loc.Chinese);
        LibrarySmoke.CheckActive(main, desktop, check);
        var expand = main.GetVisualDescendants().OfType<OverviewView>().Single().FindControl<Button>("ExpandChart")!;
        check("谱面导览右上角提供展开入口", expand.IsEffectivelyVisible && expand.IsEffectivelyEnabled &&
            expand.Command == model.Overview.OpenFullChartCommand);
        // 从按钮的输入处理进入 OnClick，单独广播 Click 事件不会执行绑定命令。
        void Expand() => expand.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Expand();
        Dispatcher.UIThread.RunJobs();
        var full = desktop.Windows.OfType<FullChartWindow>().Single();
        full.UpdateLayout();
        TitleBarSmoke.Check(full, check);
        Expand();
        Dispatcher.UIThread.RunJobs();
        check("重复展开只激活已有窗口并共享同一谱面", full.Title == "完整谱面" &&
            desktop.Windows.OfType<FullChartWindow>().Single() == full &&
            full.FindControl<FullChartCanvas>("Chart")!.Scene == model.Overview.Scene);
        model.PreviewTheme(ThemePreference.Dark);
        ControlStyleSmoke.CheckEditor(main, check);
        model.PreviewTheme(ThemePreference.Light);
        model.Edit.SelectedCategory = model.Edit.Categories[2];
        Dispatcher.UIThread.RunJobs();
        main.UpdateLayout();
        Preview(main, "workspace-light");
        ControlStyleSmoke.CheckEditor(main, check);
        model.PreviewTheme(model.Preferences.Appearance.Theme);
        model.ApplySavedLayout("多窗");
        Dispatcher.UIThread.RunJobs();
        model.TransformEditor.ApplyCommand.Execute(null);
        PumpUntil(() => bridge.EditReceived.Task.IsCompleted);
        check("编辑提交期间禁用重复操作", !model.Edit.CanEdit && model.Edit.ApplyLabel == "处理中…" &&
            !model.TransformEditor.ApplyCommand.CanExecute(null) && !model.UndoCommand.CanExecute(null) &&
            !model.RefreshCommand.CanExecute(null));
        model.OpenStatisticsCommand.Execute(null);
        if (menuExit) model.ExitCommand.Execute(null);
        else main.Close();
        if (main.IsVisible) main.Close();
        // BridgeClient 单次请求要等 5 秒才超时，退出必须主动取消。
        PumpUntil(() => exits == 1 && bridge.Disconnected, 4000);
        check("退出时取消在途编辑，断开桥接，重复关闭只退出一次",
            !model.IsConnected && !model.Busy && model.DisposeAsync().IsCompletedSuccessfully && exits == 1);
        check("主窗口退出无残留浮窗、全谱或统计窗口", desktop.Windows.Count == 0 && !full.IsVisible);

        var workspace = WorkspaceStore.Load(SettingsPaths.WorkspaceFile, out var warning);
        check("退出自动保存保留自定义布局", workspace.Layouts.ContainsKey("多窗"));
        var saved = workspace.Panels.Single(p => p.Id == edit.Id);
        var navigation = workspace.Panels.Single(p => p.Id == overview.Id);
        check("退出保存浮动状态、位置、尺寸和总览贴边", warning == null &&
            saved is { IsOpen: true, IsFloating: true, FloatingWindow: { } bounds } &&
            bounds.X == position.X && bounds.Y == position.Y &&
            Math.Abs(bounds.Width - 388) < 1 && Math.Abs(bounds.Height - 266) < 1 &&
            navigation is { IsFloating: true, IsTopmost: true, FloatingWindow.RightSnapped: true });
    }

    // 布局完成时，合成器可能还在使用上一帧的命中区域。
    internal static IInputElement? HitTest(Window window, Point point, Control expected)
    {
        var deadline = Environment.TickCount64 + 2000;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var hit = window.InputHitTest(point);
            if (hit == expected || (hit is Visual visual && expected.IsVisualAncestorOf(visual)) ||
                Environment.TickCount64 >= deadline) return hit;
            Thread.Sleep(10);
        }
    }

    internal static void Preview(Window main, string name)
    {
        var content = main.GetVisualChildren().OfType<Control>().First();
        using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(content.Bounds.Size, 1));
        bitmap.Render(content);
        bitmap.Save(Path.Combine(AppContext.BaseDirectory, name + ".png"));
    }

    internal static void DisposeModel(MainWindowViewModel model)
    {
        var disposed = model.DisposeAsync().AsTask();
        PumpUntil(() => disposed.IsCompleted);
        disposed.GetAwaiter().GetResult();
    }

    internal static void PumpUntil(Func<bool> condition, int timeoutMs = 8000)
    {
        var timeout = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < timeout)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        if (!condition()) throw new TimeoutException("窗口生命周期测试等待超时。");
    }
}
