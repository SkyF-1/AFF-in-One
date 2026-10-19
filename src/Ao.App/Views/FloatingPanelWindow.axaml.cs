using Ao.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Ao.App.Views;

/// <summary>浮动面板窗口：无系统标题栏，内容与停靠时相同。</summary>
public partial class FloatingPanelWindow : Window
{
    /// <summary>主窗口视图模型；用于复用快捷键命令。</summary>
    public MainWindowViewModel? HostViewModel { get; set; }

    /// <summary>创建浮动窗口。</summary>
    public FloatingPanelWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
        => WindowShortcuts.HandlePreviewKeyDown(e, HostViewModel);
}
