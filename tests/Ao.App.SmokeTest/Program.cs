using Ao.App.ViewModels;
using Ao.App.Views;
using Avalonia;
using Avalonia.Styling;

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
    viewModel.RightPanel?.Id == "transform" &&
    viewModel.BottomPanel?.Id == "log");

PanelViewModel logPanel = viewModel.Panels.First(p => p.Id == "log");
logPanel.CloseCommand.Execute(null);
Check("关闭日志后面板收起", !logPanel.IsOpen && !viewModel.HasBottomPanel);

viewModel.TogglePanelCommand.Execute(logPanel);
Check("从窗口菜单重新打开", logPanel.IsOpen && viewModel.HasBottomPanel);

PanelViewModel project = viewModel.Panels.First(p => p.Id == "project");
viewModel.MovePanel(project, DockPosition.Right);
Check("移动到右侧会与变换互换位置",
    project.Dock == DockPosition.Right &&
    viewModel.RightPanel?.Id == "project" &&
    viewModel.LeftPanel?.Id == "transform");

viewModel.ResetLayoutCommand.Execute(null);
Check("恢复默认布局",
    viewModel.LeftPanel?.Id == "project" && viewModel.RightPanel?.Id == "transform");

PanelViewModel transform = viewModel.Panels.First(p => p.Id == "transform");
transform.ToggleFloatCommand.Execute(null);
Check("浮动后不再占据停靠区域", transform.IsFloating && !viewModel.HasRightPanel);

transform.ToggleFloatCommand.Execute(null);
Check("取消浮动后回到停靠区域", !transform.IsFloating && viewModel.RightPanel?.Id == "transform");

Check("浮动面板默认不置顶", !transform.IsTopmost);
transform.IsTopmost = true;
Check("可以设置置顶", transform.IsTopmost);
transform.IsTopmost = false;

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
Console.WriteLine("PASS  MainWindow 布局完成");

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
