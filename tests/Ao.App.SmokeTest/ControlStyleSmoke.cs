using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Navigation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ShapePath = Avalonia.Controls.Shapes.Path;

internal static class ControlStyleSmoke
{
    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void KeyDown(Control target, Key key) => target.RaiseEvent(new KeyEventArgs
    {
        RoutedEvent = InputElement.KeyDownEvent, Key = key
    });

    internal static void CheckNavigation(ShortcutSettingsWindow window, Action<string, bool> check)
    {
        TitleBarSmoke.Check(window, check);
        var vm = (ShortcutSettingsViewModel)window.DataContext!;
        var tabs = window.FindControl<TabControl>("ShortcutTabs")!;
        var pointer = new Pointer(117, PointerType.Mouse, true);
        var pan = vm.NavigationRows.Single(r => r.Definition.Id == NavigationShortcutCatalog.PanView);
        var zoom = vm.NavigationRows.Single(r => r.Definition.Id == NavigationShortcutCatalog.ZoomView);

        Border Field(BindingRowViewModel row) => window.GetVisualDescendants().OfType<Border>()
            .Single(b => b.Classes.Contains("gesture") && b.DataContext == row);
        void Change(BindingRowViewModel row)
        {
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Command == row.ChangeCommand)
                .Command!.Execute(null);
            Layout(window);
        }
        void Mouse(BindingRowViewModel row, PointerUpdateKind kind, KeyModifiers mods)
        {
            var field = Field(row);
            field.RaiseEvent(new PointerPressedEventArgs(field, pointer, field, new Point(9, 12), 1,
                new PointerPointProperties(RawInputModifiers.None, kind), mods, 1));
        }
        bool Wheel(BindingRowViewModel row, KeyModifiers mods)
        {
            var field = Field(row);
            var args = new PointerWheelEventArgs(field, pointer, field, new Point(9, 12), 2,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), mods, new Vector(0, -1));
            field.RaiseEvent(args);
            return args.Handled;
        }
        check("快捷键标题显示键盘图标，标签字号为 14", HasIcon(window, "KeyboardIcon") &&
            tabs.GetVisualDescendants().OfType<TabItem>().Count(t => t.FontSize == 14) == 2);
        check("导航绑定中文显示", pan.GestureText == "中键" && vm.NavigationRows.Any(r => r.GestureText == "Ctrl+滚轮"));
        Change(pan);
        check("等待鼠标录入时按钮切换为取消并高亮当前行", Field(pan).Classes.Contains("recording") &&
            pan.ChangeLabel == "取消" && !vm.OkCommand.CanExecute(null));
        WindowLifecycleSmoke.Preview(window, "navigation-recording");
        Mouse(zoom, PointerUpdateKind.LeftButtonPressed, KeyModifiers.Alt);
        check("点击非录入行不会改绑", pan.IsCapturing && pan.Gesture == "Middle");
        Wheel(pan, KeyModifiers.Alt);
        check("拖动操作不接受滚轮", vm.HasError && pan.IsCapturing && pan.Gesture == "Middle");
        Mouse(pan, PointerUpdateKind.LeftButtonPressed, KeyModifiers.None);
        check("拖动绑定冲突可以继续录入", vm.HasError && pan.IsCapturing && !vm.CanSave);
        KeyDown(window, Key.Escape);
        check("Esc 只取消录入并保留旧绑定", window.IsVisible && vm.CanSave && !vm.HasError && pan.Gesture == "Middle");
        Change(pan);
        Mouse(pan, PointerUpdateKind.RightButtonPressed, KeyModifiers.Control | KeyModifiers.Shift);
        check("导航行可直接录入修饰键和鼠标右键", vm.CanSave && pan.Gesture == "Ctrl+Shift+Right" &&
            pan.GestureText == "Ctrl+Shift+右键" && !vm.IsCapturing);
        Change(zoom);
        Mouse(zoom, PointerUpdateKind.MiddleButtonPressed, KeyModifiers.Alt);
        check("滚轮操作不接受鼠标按键", zoom.Gesture == "Wheel" && vm.HasError);
        check("重复滚轮绑定被拦截", Wheel(zoom, KeyModifiers.Shift) && vm.HasError && zoom.IsCapturing);
        check("导航行录入 Alt 加滚轮并拦截滚动", Wheel(zoom, KeyModifiers.Alt) && zoom.Gesture == "Alt+Wheel" &&
            vm.CanSave && !vm.HasError && !vm.IsCapturing);
        zoom.ClearCommand.Execute(null);
        check("清除后显示未设置", zoom.GestureText == "未设置" && zoom.Gesture.Length == 0);
        Change(pan);
        Change(pan);
        check("再次点击更改取消录入", !vm.IsCapturing && vm.CanSave && pan.Gesture == "Ctrl+Shift+Right");
        Change(zoom);
        tabs.SelectedIndex = 0;
        Layout(window);
        check("切换标签退出鼠标录入", !vm.IsCapturing && vm.CanSave);
        var scroll = tabs.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Content is ItemsControl);
        check("默认窗口完整显示 13 行编辑快捷键", scroll.Extent.Height <= scroll.Viewport.Height + 1);
        WindowLifecycleSmoke.Preview(window, "edit-shortcuts");
        Change(vm.Rows[0]);
        tabs.SelectedIndex = 1;
        Layout(window);
        check("切换标签退出键盘录入", !vm.IsCapturing && vm.CanSave);
        vm.ResetDefaultsCommand.Execute(null);
        check("恢复默认同时还原两页的快捷键", pan.Gesture == "Middle" && zoom.Gesture == "Wheel" && vm.CanSave);
    }

    private static bool HasIcon(Window window, string key) =>
        window.GetVisualDescendants().OfType<ShapePath>().Any(p => p.IsEffectivelyVisible && p.Data != null &&
            p.Data == window.FindResource(key));

    internal static void CheckEditor(MainWindow main, Action<string, bool> check)
    {
        var model = (MainWindowViewModel)main.DataContext!;
        var view = main.GetVisualDescendants().OfType<EditPanelView>().Single();
        check("编辑标题显示滑杆图标，标签字号为 14", HasIcon(main, "SlidersIcon") &&
            view.GetVisualDescendants().OfType<TabItem>().Count(t => t.FontSize == 14) == 3);
        model.Edit.SelectedCategory = model.Edit.Categories[2];
        Layout(main);
        var operation = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.ItemsSource == model.DockEditor.Operations);
        var popup = operation.GetVisualDescendants().OfType<Popup>().Single();
        var down = operation.GetVisualDescendants().OfType<ShapePath>().Single(p => p.Name == "Chevron");
        var pointer = new Pointer(118, PointerType.Mouse, true);
        void Click(Control target)
        {
            target.RaiseEvent(new PointerPressedEventArgs(target, pointer, target, new Point(15, 14), 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None, 1));
            target.RaiseEvent(new PointerReleasedEventArgs(target, pointer, target, new Point(15, 14), 2,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None, MouseButton.Left));
            Layout(main);
        }

        check("操作下拉框尺寸和箭头", Math.Abs(operation.Bounds.Height - 34) <= 1 &&
            down.Data == main.FindResource("ExpandIcon"));
        Click(operation);
        check("点击展开下拉框并翻转箭头", operation.IsDropDownOpen && popup.IsOpen && down.Data == main.FindResource("CollapseIcon"));
        if (popup.IsOpen && popup.Child is { } surface)
        {
            var items = surface.GetVisualDescendants().OfType<ComboBoxItem>().ToArray();
            check("弹层同宽且选中项有唯一对勾", Math.Abs(surface.Bounds.Width - operation.Bounds.Width) < 2 &&
                items.Length == 2 && items[0].IsSelected &&
                surface.GetVisualDescendants().OfType<ShapePath>().Count(p => p.Name == "Check" && p.IsVisible) == 1);
            var content = view.FindAncestorOfType<PanelHost>()!;
            var origin = content.PointToClient(surface.PointToScreen(default));
            var theme = main.ActualThemeVariant == ThemeVariant.Light ? "light" : "dark";
            check("下拉列表跟随窗口主题", surface.ActualThemeVariant == main.ActualThemeVariant);
            // 下拉列表位于独立的原生窗口，预览时按实际屏幕坐标绘制在面板上。
            using var preview = new RenderTargetBitmap(PixelSize.FromSize(content.Bounds.Size, 1));
            preview.Render(content);
            using var choices = new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size, 1));
            choices.Render(surface);
            using (var context = preview.CreateDrawingContext(clear: false))
                context.DrawImage(choices, new Rect(origin, choices.Size));
            if (items.Length > 1) Click(items[1]);
            check("点击双基准更新模型并收起", model.DockEditor.IsDual && !operation.IsDropDownOpen);
            CheckShortcutTheme(main, preview, theme, check);
        }
        operation.IsDropDownOpen = true;
        Layout(main);
        KeyDown(operation, Key.Escape);
        Layout(main);
        check("Esc 收起操作下拉框", !operation.IsDropDownOpen && !popup.IsOpen);
        operation.IsDropDownOpen = false;
        operation.SelectedIndex = 0;
        model.Edit.SelectedCategory = model.Edit.Categories[0];
        Layout(main);
    }

    private static void CheckShortcutTheme(MainWindow main, RenderTargetBitmap editor, string theme, Action<string, bool> check)
    {
        var model = (MainWindowViewModel)main.DataContext!;
        model.OpenShortcutSettingsCommand.Execute(null);
        Layout(main);
        var dialog = main.OwnedWindows.OfType<ShortcutSettingsWindow>().Single();
        var tabs = dialog.FindControl<TabControl>("ShortcutTabs")!;
        tabs.SelectedIndex = 1;
        Layout(dialog);
        check("从菜单打开的导航页复用编辑面板的主题与字号",
            main.ActualThemeVariant == dialog.ActualThemeVariant && HasIcon(dialog, "KeyboardIcon") &&
            tabs.GetVisualDescendants().OfType<TabItem>().Count(t => t.FontSize == 14) == 2);

        // 并排输出两个原生控件，方便核对图标、标签与选中态。
        var body = dialog.GetVisualChildren().OfType<Control>().First();
        using var shortcuts = new RenderTargetBitmap(PixelSize.FromSize(body.Bounds.Size, 1));
        shortcuts.Render(body);
        var size = new Size(editor.Size.Width + shortcuts.Size.Width + 48, Math.Max(editor.Size.Height, shortcuts.Size.Height) + 32);
        using var preview = new RenderTargetBitmap(PixelSize.FromSize(size, 1));
        using (var context = preview.CreateDrawingContext())
        {
            context.FillRectangle(main.Background!, new Rect(size));
            context.DrawImage(editor, new Rect(new Point(16, 16), editor.Size));
            context.DrawImage(shortcuts, new Rect(new Point(32 + editor.Size.Width, 16), shortcuts.Size));
        }
        preview.Save(Path.Combine(AppContext.BaseDirectory, $"controls-{theme}.png"));
        dialog.Close();
        Layout(main);
    }
}
