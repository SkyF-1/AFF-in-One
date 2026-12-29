using Ao.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Ao.App.Views;

/// <summary>管理当前工作区的自定义布局。</summary>
public partial class LayoutsWindow : Window
{
    private MainWindowViewModel? Model => DataContext as MainWindowViewModel;
    private string? _pendingDelete;
    private string NameToSave => LayoutName.Text?.Trim() ?? "";

    /// <summary>创建自定义布局管理对话框。</summary>
    public LayoutsWindow()
    {
        InitializeComponent();
        SavedLayouts.SelectionChanged += (_, _) =>
        {
            if (SavedLayouts.SelectedItem is string name) LayoutName.Text = name;
        };
        LayoutName.TextChanged += (_, _) => UpdateActions();
        Opened += (_, _) =>
        {
            RefreshList();
            LayoutName.Focus();
        };
    }

    private void RefreshList()
    {
        SavedLayouts.ItemsSource = Model?.Workspace.Layouts.Keys.Order().ToArray();
        Empty.IsVisible = SavedLayouts.ItemCount == 0;
        LayoutName.Text = "";
        UpdateActions();
    }

    private void UpdateActions()
    {
        _pendingDelete = null;
        Error.Text = "";
        DeleteButton.Content = Loc.Get("Layout.Delete");
        DeleteButton.IsEnabled = Model?.Workspace.Layouts.ContainsKey(NameToSave) == true;
        SaveButton.IsEnabled = NameToSave.Length > 0;
        SaveButton.Content = DeleteButton.IsEnabled ? Loc.Get("Layout.Overwrite") : Loc.Get("Layout.SaveCurrentLayout");
    }

    private void SaveLayout(object? sender, RoutedEventArgs e)
    {
        if (Owner is not MainWindow main) return;
        if (main.SaveCurrentLayout(NameToSave) is { } error) Error.Text = error;
        else Close();
    }

    private void DeleteLayout(object? sender, RoutedEventArgs e)
    {
        if (_pendingDelete != NameToSave)
        {
            _pendingDelete = NameToSave;
            DeleteButton.Content = Loc.Get("Layout.DeleteLayout");
            return;
        }
        if (Model?.DeleteLayout(NameToSave) is { } error) Error.Text = error;
        else RefreshList();
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();
}
