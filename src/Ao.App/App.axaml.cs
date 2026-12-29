using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Ao.App.ViewModels;
using Ao.App.Views;

namespace Ao.App;

/// <summary>Avalonia 应用入口：创建主窗口并注入视图模型。</summary>
public partial class App : Application
{
    private InterfaceSkins? _interfaceSkins;
    internal InterfaceSkins InterfaceSkins => _interfaceSkins ??= new InterfaceSkins(Resources, new());

    /// <inheritdoc />
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ApplyLanguage(Loc.SystemLanguage);
    }

    private ResourceDictionary? _languageResources;

    internal bool ApplyLanguage(string preference)
    {
        if (!Loc.Apply(preference) && _languageResources != null) return false;
        var resources = new ResourceDictionary();
        foreach (var (key, text) in Loc.Strings)
            resources.Add("Text." + key, text);
        var dictionaries = Resources.MergedDictionaries;
        if (_languageResources == null) dictionaries.Add(resources);
        else dictionaries[dictionaries.IndexOf(_languageResources)] = resources;
        _languageResources = resources;
        return true;
    }

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 浮窗独立于主窗的最小化状态，但不能维持应用的生命周期。
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var viewModel = new MainWindowViewModel();
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
