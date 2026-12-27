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
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 浮窗独立于主窗的最小化状态，但不能维持应用的生命周期。
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow { DataContext = new MainWindowViewModel() };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
