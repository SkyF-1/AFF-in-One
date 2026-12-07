using Ao.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Ao.App.Views;

/// <summary>快捷键设置对话框。</summary>
public partial class ShortcutSettingsWindow : Window
{
    /// <summary>创建窗口。</summary>
    public ShortcutSettingsWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is ShortcutSettingsViewModel viewModel &&
            viewModel.HandleKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
        }
    }
}
