using Ao.App.Shortcuts;
using Ao.App.ViewModels;
using Ao.Core.Navigation;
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
        Deactivated += (_, _) => StopRecording();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is ShortcutSettingsViewModel viewModel &&
            viewModel.HandleKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
        }
    }

    private void OnGesturePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: NavigationShortcutRowViewModel row } field &&
            DataContext is ShortcutSettingsViewModel model)
        {
            var input = ShortcutGestureHelper.NavigationButton(e.GetCurrentPoint(field).Properties.PointerUpdateKind);
            e.Handled = model.HandleNavigation(row, input, e.KeyModifiers);
        }
    }

    private void OnGestureWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y != 0 && sender is Border { DataContext: NavigationShortcutRowViewModel row } &&
            DataContext is ShortcutSettingsViewModel model)
            e.Handled = model.HandleNavigation(row, NavigationInput.Wheel, e.KeyModifiers);
    }

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source is TabControl) StopRecording();
    }

    private void StopRecording()
    {
        if (DataContext is ShortcutSettingsViewModel { IsCapturing: true } model) model.CancelCapture();
    }
}
