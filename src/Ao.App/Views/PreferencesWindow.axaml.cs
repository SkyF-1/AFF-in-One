using Ao.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Ao.App.Views;

/// <summary>首选项对话框，关闭时还原未提交的外观预览。</summary>
public partial class PreferencesWindow : Window
{
    /// <summary>创建窗口。</summary>
    public PreferencesWindow()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is PreferencesViewModel viewModel) viewModel.OnWindowClosing();
        base.OnClosing(e);
    }

    private async void OnImportSkin(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PreferencesViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.Get("Preferences.ImportAndInstallSkin"),
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType(Loc.Get("Preferences.AOSkinPackage")) { Patterns = new[] { "*.aoskin" } } }
            });
            if (!IsVisible || files.Count == 0) return;
            using var selected = files[0];
            if (selected.TryGetLocalPath() is { Length: > 0 } path) vm.RequestSkinImport(path);
            else vm.ReportSkinImportError(Loc.Get("Preferences.ChooseALocalAoskinFile"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            vm.ReportSkinImportError(ex.Message);
        }
    }

    private void OnRemoveSkin(object? sender, RoutedEventArgs e)
        => (DataContext as PreferencesViewModel)?.RequestSkinRemoval();

    private void OnRefreshSkins(object? sender, RoutedEventArgs e)
        => (DataContext as PreferencesViewModel)?.RefreshSkins();

    private void OnConfirmSkinAction(object? sender, RoutedEventArgs e)
        => (DataContext as PreferencesViewModel)?.ConfirmSkinAction();

    private void OnCancelSkinAction(object? sender, RoutedEventArgs e)
        => (DataContext as PreferencesViewModel)?.CancelSkinAction();

    private async void OnBrowseArcadePlus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PreferencesViewModel viewModel) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Get("Preferences.SelectArcadePlusExe"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.Get("Preferences.ExecutableFiles"))
                {
                    Patterns = new[] { "*.exe" }
                }
            }
        });

        if (files.Count == 0) return;

        string? path = files[0].TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) viewModel.ArcadePlusPath = path;
    }
}
