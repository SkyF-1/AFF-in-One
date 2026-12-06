using Ao.App.ViewModels;
using Avalonia.Input;

namespace Ao.App.Views;

/// <summary>主窗口与其浮动窗口共用的全局快捷键。</summary>
internal static class WindowShortcuts
{
    /// <summary>在隧道阶段处理快捷键，优先于文本框等控件。</summary>
    /// <param name="e">键盘事件。</param>
    /// <param name="viewModel">主窗口视图模型。</param>
    public static void HandlePreviewKeyDown(KeyEventArgs e, MainWindowViewModel? viewModel)
    {
        if (viewModel == null) return;

        if (e.Key == Key.F5)
        {
            if (viewModel.ConnectCommand.CanExecute(null))
            {
                viewModel.ConnectCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if ((e.KeyModifiers & KeyModifiers.Control) == 0) return;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;

        switch (e.Key)
        {
            case Key.Z when shift && viewModel.RedoCommand.CanExecute(null):
                viewModel.RedoCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Z when viewModel.UndoCommand.CanExecute(null):
                viewModel.UndoCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.OemComma:
                viewModel.OpenPreferencesCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.O:
                viewModel.RequestOpenChartFile();
                e.Handled = true;
                break;
            case Key.Y when viewModel.RedoCommand.CanExecute(null):
                viewModel.RedoCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.R when viewModel.RefreshCommand.CanExecute(null):
                viewModel.RefreshCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
