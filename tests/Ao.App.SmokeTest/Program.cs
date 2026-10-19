using Ao.App.ViewModels;
using Ao.App.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;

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

var window = new MainWindow { DataContext = viewModel };
window.Measure(new Size(1180, 760));
window.Arrange(new Rect(0, 0, 1180, 760));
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

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
