using Avalonia.Controls;
using Avalonia.Input;
using Ao.App.ViewModels;

namespace Ao.App.Views;

/// <summary>批量吸附操作控制面板。</summary>
public partial class DockEditorView : UserControl
{
    /// <summary>创建控件。</summary>
    public DockEditorView()
    {
        InitializeComponent();
    }

    private void OnReferenceDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is DockEditorViewModel vm && vm.SelectReferenceCommand.CanExecute(null))
        {
            vm.SelectReferenceCommand.Execute(null);
            e.Handled = true;
        }
    }
}
