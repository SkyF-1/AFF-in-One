using Ao.App.Settings;
using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Preferences;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

internal static class WorkspaceSmoke
{
    internal static void Run(MainWindow main, IClassicDesktopStyleApplicationLifetime desktop, Action<string, bool> check)
    {
        var model = (MainWindowViewModel)main.DataContext!;
        var edit = model.Panels.Single(p => p.Id == "edit");
        var mainPosition = main.Position;
        var grid = main.FindControl<Grid>("DockGrid")!;
        var workspace = main.FindControl<Grid>("WorkspaceGrid")!;
        var guide = main.FindControl<Canvas>("DockGuide")!;
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
        }
        MenuItem OpenMenu(string name)
        {
            var menu = main.FindControl<MenuItem>(name)!;
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            return menu;
        }
        void Apply(object key)
        {
            var item = OpenMenu("LayoutsMenuItem").Items.OfType<MenuItem>().Single(i =>
                Equals(i.CommandParameter, key));
            item.Header = "Translated label";
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Layout();
        }
        void WindowAction(string name)
        {
            var item = OpenMenu("WindowMenuItem").Items.OfType<MenuItem>().Single(i => (string?)i.Header == name);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Layout();
        }
        LayoutsWindow Manage()
        {
            OpenMenu("LayoutsMenuItem").Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Layout();
            return desktop.Windows.OfType<LayoutsWindow>().Single();
        }
        FloatingPanelWindow EditWindow() => desktop.Windows.OfType<FloatingPanelWindow>().Single(w => w.DataContext == edit);

        // 此时仍是隔离目录中的首次启动，尚未保存任何布局。
        File.WriteAllText(SettingsPaths.WorkspaceFile, """
            { "schemaVersion": 1, "leftWidth": 328, "panels": [
                { "id": "project", "dock": "Left", "isOpen": true },
                { "id": "selection", "dock": "Center", "isOpen": true },
                { "id": "edit", "dock": "Right", "isOpen": true, "isFloating": true, "isTopmost": true },
                { "id": "log", "dock": "Bottom", "isOpen": true }
            ] }
            """);
        var previous = new MainWindowViewModel();
        check("历史工作区保留工程、日志、浮动编辑和分隔条，新面板使用默认位置", previous.Workspace.LeftWidth == 328 &&
            previous.HasLeftPanel && previous.HasBottomPanel && previous.FarRightPanel?.Id == "overview" &&
            previous.Panels.Single(p => p.Id == "edit") is { IsFloating: true, IsTopmost: true } &&
            previous.Workspace.Layouts.Count == 0);
        WindowLifecycleSmoke.DisposeModel(previous);

        check("拒绝空白布局名", main.SaveCurrentLayout(" ") != null);
        string sameName = MainWindowViewModel.PresetName(LayoutPreset.Standard);
        check("同名预设和自定义布局可以共存", main.SaveCurrentLayout(sameName) == null);
        Apply(LayoutPreset.Standard);
        check("预设命令独立于标题和同名自定义布局", !edit.IsFloating && !model.HasLeftPanel);
        Apply(sameName);
        check("同名自定义布局可以单独应用和删除", edit.IsFloating && model.DeleteLayout(sameName) == null);
        var save = Manage();
        WindowLifecycleSmoke.Preview(save, "workspace-layouts");
        save.FindControl<TextBox>("LayoutName")!.Text = "  多窗  ";
        Layout();
        save.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout();
        var saved = WorkspaceStore.Load(SettingsPaths.WorkspaceFile, out var warning);
        check("对话框立即保存命名布局，包含正在显示的浮窗位置", !save.IsVisible && warning == null &&
            saved.Layouts["多窗"].Panels.Count(p => p.IsFloating && p.FloatingWindow != null) == 3);

        Apply(LayoutPreset.Full);
        check("完整工作区收回浮窗，保留主窗口位置", !desktop.Windows.OfType<FloatingPanelWindow>().Any() &&
            model.Panels.All(p => p.IsOpen && !p.IsFloating) && main.Position == mainPosition);
        var areaGrid = main.FindControl<Grid>("DockArea")!;
        grid.ColumnDefinitions[0].Width = new GridLength(800);
        grid.ColumnDefinitions[4].Width = new GridLength(900);
        areaGrid.RowDefinitions[2].Height = new GridLength(900);
        Layout();
        check("大屏分隔条在窄窗口恢复时仍保留中央表格和编辑区",
            grid.ColumnDefinitions[2].ActualWidth >= 165 && grid.ColumnDefinitions[4].ActualWidth >= 301 &&
            grid.ColumnDefinitions.Sum(c => c.ActualWidth) <= areaGrid.Bounds.Width + 2 &&
            areaGrid.RowDefinitions[0].ActualHeight >= 219 && areaGrid.RowDefinitions[2].ActualHeight >= 89);
        grid.ColumnDefinitions[0].Width = new GridLength(300);
        areaGrid.RowDefinitions[2].Height = new GridLength(220);
        grid.ColumnDefinitions[4].Width = new GridLength(369);
        check("保存自定义分隔条", main.SaveCurrentLayout("A") == null);
        Apply(LayoutPreset.Standard);
        check("标准编辑还原默认宽度并收起工程与日志", grid.ColumnDefinitions[4].Width.Value == 320 &&
              !model.HasLeftPanel && !model.HasBottomPanel);
        Apply("A");
        check("重新应用命名布局恢复分隔条", grid.ColumnDefinitions[4].Width.Value == 369 && model.HasLeftPanel);
        Apply(LayoutPreset.Compact);
        var compact = EditWindow();
        WindowLifecycleSmoke.Preview(compact, "workspace-compact");
        var pin = compact.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Classes.Contains("panelButton"));
        check("紧凑工具仅保留选中物件和置顶编辑浮窗", compact.Topmost && pin.IsChecked == true &&
            model.Panels.Count(p => p.IsOpen) == 2 && model.CenterPanel?.Id == "selection" && !model.HasRightPanel);
        pin.IsChecked = false;
        check("图钉切换置顶同步模型和窗口", !compact.Topmost && !edit.IsTopmost);
        compact.Position = new PixelPoint(-90000, -90000);
        WindowAction("找回屏幕外窗口");
        check("手动找回离屏浮窗", main.Screens.All.Any(screen => screen.WorkingArea.Contains(compact.Position)));
        WindowAction("收回全部浮窗");
        check("一键收回浮窗", model.RightPanel == edit && !compact.IsVisible);

        var pointer = new Pointer(90, PointerType.Mouse, true);
        var press = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var header = main.GetVisualDescendants().OfType<PanelHost>().Single(h => h.DataContext == edit).FindControl<Grid>("HeaderBar")!;
        header.RaiseEvent(new PointerPressedEventArgs(header, pointer, header, new Point(10, 12), 1, press, KeyModifiers.None, 2));
        Layout();
        check("双击标题栏切换为浮窗", edit.IsFloating && edit.FloatLabel == "停靠到主窗口");
        var floating = EditWindow();
        var center = workspace.PointToScreen(new Point(workspace.Bounds.Width * 0.4, workspace.Bounds.Height * 0.42));
        floating.BeginPanelMove(new PointerPressedEventArgs(floating, pointer, floating, new Point(20, 15), 2,
            press, KeyModifiers.None, 1));
        floating.ContinuePanelMove(new PointerEventArgs(InputElement.PointerMovedEvent, floating, pointer, floating,
            floating.PointToClient(center), 3, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
            KeyModifiers.None));
        Layout();
        check("拖回主窗口显示五个停靠目标，指向中央时仅高亮中央", guide.IsVisible && guide.Children.Count == 5 &&
            guide.Children.Count(c => c.Classes.Contains("selected")) == 1 && model.IsDropCenter);
        WindowLifecycleSmoke.Preview(main, "workspace-docking");
        floating.EndPanelMove(new PointerReleasedEventArgs(floating, pointer, floating, floating.PointToClient(center), 4,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        Layout();
        check("松开时与中央面板交换，清除停靠提示", !guide.IsVisible && !model.IsDropCenter && !floating.IsVisible &&
            model.CenterPanel == edit && model.RightPanel?.Id == "selection");
        main.CommitDrop(edit, new Point(-10, 100));
        check("拖出主窗口转为浮动面板", edit.IsFloating && EditWindow().IsVisible);
        var area = new PixelRect(-1920, 100, 1920, 1080);
        check("跨屏缩放时可吸附四边，远离边缘可自由摆放",
            OverviewWindowSnap.SnapEdges(area, new PixelRect(-1896, 124, 300, 200), new PixelPoint(-1860, 139), 1.5) ==
                new PixelPoint(-1920, 100) &&
            OverviewWindowSnap.SnapEdges(area, new PixelRect(-320, 960, 300, 200), new PixelPoint(-250, 984), 1.5) ==
                new PixelPoint(-300, 980) &&
            OverviewWindowSnap.SnapEdges(area, new PixelRect(-820, 510, 300, 200), new PixelPoint(-750, 525), 1.5) ==
                new PixelPoint(-820, 510));
        check("同名覆盖忽略大小写且不影响其他布局", main.SaveCurrentLayout("a") == null &&
            model.Workspace.Layouts.Count == 2 && model.Workspace.Layouts["A"].Panels.Single(p => p.Id == "edit").IsFloating);
        var dialog = Manage();
        TitleBarSmoke.Check(dialog, check);
        dialog.FindControl<ListBox>("SavedLayouts")!.SelectedItem = "A";
        Layout();
        var delete = dialog.FindControl<Button>("DeleteButton")!;
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check("管理布局删除需再次确认", (string?)delete.Content == "确认删除" && model.Workspace.Layouts.ContainsKey("A"));
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.Close();
        check("删除只影响指定布局", WorkspaceStore.Load(SettingsPaths.WorkspaceFile, out _).Layouts.Keys.SequenceEqual(new[] { "多窗" }));
        Apply("多窗");
    }
}
