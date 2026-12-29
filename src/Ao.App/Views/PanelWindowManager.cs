using System.ComponentModel;
using Ao.App.ViewModels;
using Avalonia;
using Avalonia.Controls;

namespace Ao.App.Views;

/// <summary>一个主窗口与当前工作区之间的浮窗映射。只在主窗口打开期间订阅面板。</summary>
internal sealed class PanelWindowManager : IDisposable
{
    private readonly MainWindow _owner;
    private readonly MainWindowViewModel _model;
    private readonly Dictionary<PanelViewModel, FloatingPanelWindow> _windows = new();
    private bool _disposed;

    internal PanelWindowManager(MainWindow owner, MainWindowViewModel model)
    {
        _owner = owner;
        _model = model;
        foreach (var panel in model.Panels)
        {
            panel.PropertyChanged += OnPanelChanged;
            Synchronize(panel);
        }
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_disposed && sender is PanelViewModel panel &&
            e.PropertyName is nameof(PanelViewModel.IsOpen) or nameof(PanelViewModel.IsFloating))
            Synchronize(panel);
    }

    private void Synchronize(PanelViewModel panel)
    {
        if (!panel.IsOpen || !panel.IsFloating)
        {
            if (_windows.TryGetValue(panel, out var existing)) existing.Close();
            return;
        }

        if (_windows.ContainsKey(panel)) return;
        var window = new FloatingPanelWindow { DataContext = panel, HostViewModel = _model, DockHost = _owner };
        var saved = panel.FloatingWindow;
        var screen = saved == null ? null :
            _owner.Screens.All.FirstOrDefault(s => s.Bounds.Contains(new PixelPoint(saved.X, saved.Y)));
        var target = screen ?? _owner.Screens.ScreenFromWindow(_owner) ?? _owner.Screens.Primary;
        if (target != null)
            window.RestorePlacement(target, saved, screen != null, _windows.Count);

        _windows.Add(panel, window);
        window.Closed += OnWindowClosed;
        // 独立浮窗可在主窗最小化时继续配合 Arcade-plus 使用。
        window.Show();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        var window = (FloatingPanelWindow)sender!;
        window.Closed -= OnWindowClosed;
        window.HostViewModel = null;
        window.DockHost = null;
        if (window.DataContext is not PanelViewModel panel || !_windows.Remove(panel)) return;

        // 系统关闭（例如 Alt+F4）没有经过面板命令。回停靠区和整组退出时保留模型的选择。
        if (!_disposed && panel.IsOpen && panel.IsFloating) _model.ClosePanel(panel);
    }

    internal void CapturePlacements()
    {
        foreach (var window in _windows.Values) window.CapturePlacement();
    }

    internal void Activate(PanelViewModel panel)
    {
        if (!_windows.TryGetValue(panel, out var window)) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal void PlaceAt(PanelViewModel panel, PixelPoint pointer)
    {
        if (!_windows.TryGetValue(panel, out var window) ||
            _owner.Screens.ScreenFromPoint(pointer) is not { } screen) return;
        var placement = new Ao.App.Settings.FloatingWindowState(
            pointer.X - (int)(72 * screen.Scaling), pointer.Y - (int)(15 * screen.Scaling),
            window.Width, panel.FloatingWindow?.Height ?? window.Height);
        window.RestorePlacement(screen, placement, true, 0);
        window.SnapToEdges(screen, pointer);
    }

    internal void RecoverWindows()
    {
        var target = _owner.Screens.ScreenFromWindow(_owner) ?? _owner.Screens.Primary;
        if (target == null) return;
        int count = 0;
        foreach (var (panel, window) in _windows)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            var rect = new PixelRect(window.Position, PixelSize.FromSize(window.ClientSize, window.RenderScaling));
            if (_owner.Screens.All.Any(s => s.WorkingArea.Contains(rect))) continue;
            window.CapturePlacement();
            window.RestorePlacement(target, panel.FloatingWindow, false, count++);
        }
        _model.Log.Append(count > 0 ? Loc.Format("Window.FloatingWindowsRecovered", count) : Loc.Get("Window.AllFloatingWindowsAreOnScreen"));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var panel in _model.Panels) panel.PropertyChanged -= OnPanelChanged;
        foreach (var window in _windows.Values.ToArray()) window.Close();
    }
}
