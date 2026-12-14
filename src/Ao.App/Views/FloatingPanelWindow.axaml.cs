using Ao.App.Settings;
using Ao.App.ViewModels;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;

namespace Ao.App.Views;

/// <summary>浮动面板窗口：无系统标题栏，内容与停靠时相同。</summary>
public partial class FloatingPanelWindow : Window
{
    private OverviewViewModel? _overview;
    private IPointer? _movePointer;
    private PixelPoint _moveMouseStart, _moveWindowStart;
    private bool _moveStarted, _rightSnapped;
    private double _restingOpacity;
    private double _restoreHeight;
    private Avalonia.Platform.Screen? _snapScreen;
    internal bool IsRightSnapped => _rightSnapped;
    internal MainWindow? DockHost { get; set; }
    /// <summary>主窗口视图模型；用于复用快捷键命令。</summary>
    public MainWindowViewModel? HostViewModel { get; set; }

    /// <summary>创建浮动窗口。</summary>
    public FloatingPanelWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => BindOverview();
        Closed += (_, _) =>
        {
            CancelPanelMove();
            if (_overview != null) _overview.PropertyChanged -= OnOverviewChanged;
        };
    }

    private void BindOverview()
    {
        if (_overview != null) _overview.PropertyChanged -= OnOverviewChanged;
        _overview = (DataContext as PanelViewModel)?.Content as OverviewViewModel;
        if (_overview == null)
        {
            bool edit = DataContext is PanelViewModel { Content: EditContentViewModel };
            MinWidth = edit ? 302 : 166;
            MinHeight = edit ? 220 : 100;
            MaxWidth = double.PositiveInfinity;
            return;
        }
        _overview.PropertyChanged += OnOverviewChanged;
        FixOverviewWidth();
    }

    internal void RestorePlacement(Screen screen, FloatingWindowState? saved, bool restorePosition, int index)
    {
        var area = screen.WorkingArea;
        double scale = screen.Scaling;
        _rightSnapped = false;
        _snapScreen = null;
        double Fit(double? value, double fallback, double min, int available)
            => Math.Clamp(value is > 0 && double.IsFinite(value.Value) ? value.Value : fallback,
                min, Math.Max(min, available / scale));

        // 总览宽度随四轨/六轨变化，不能套用上次保存的宽度。
        bool compact = saved == null && DataContext is PanelViewModel { Id: "edit", IsTopmost: true };
        if (_overview == null) Width = Fit(saved?.Width, compact ? 352 : Width, MinWidth, area.Width);
        Height = Fit(saved?.Height, _overview != null ? 720 : compact ? 480 : Height, MinHeight, area.Height);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (_overview != null && saved?.RightSnapped == true)
        {
            SnapRight(screen);
            return;
        }

        int dx = Math.Max(0, area.Width - (int)Math.Ceiling(Width * scale));
        int dy = Math.Max(0, area.Height - (int)Math.Ceiling(Height * scale));
        int offset = (int)Math.Round(28 * scale * index);
        int x = restorePosition && saved != null ? saved.X : compact ? area.X + dx : area.X + dx / 2 + offset;
        int y = restorePosition && saved != null ? saved.Y : area.Y + dy / 2 + offset;
        Position = new PixelPoint(Math.Clamp(x, area.X, area.X + dx), Math.Clamp(y, area.Y, area.Y + dy));
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel) CapturePlacement();
    }

    internal void CapturePlacement()
    {
        if (DataContext is PanelViewModel panel)
            panel.FloatingWindow = new FloatingWindowState(Position.X, Position.Y, Width,
                _rightSnapped ? _restoreHeight : Height, _rightSnapped);
    }

    private void OnOverviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OverviewViewModel.ContentWidth)) FixOverviewWidth();
    }

    private void FixOverviewWidth()
    {
        if (_overview == null) return;
        double width = _overview.PanelWidth + 2;
        if (MinWidth == width && MaxWidth == width && Width == width) return;
        MaxWidth = double.PositiveInfinity; MinWidth = width; Width = width; MaxWidth = width;
        if (_rightSnapped && _snapScreen != null) SnapRight(_snapScreen);
    }

    internal void BeginPanelMove(PointerPressedEventArgs e)
    {
        _movePointer = e.Pointer; _moveMouseStart = this.PointToScreen(e.GetPosition(this));
        _moveWindowStart = Position; _moveStarted = false;
        _restingOpacity = Opacity;
    }

    internal bool ContinuePanelMove(PointerEventArgs e)
    {
        if (_movePointer != e.Pointer) return false;
        PixelPoint point = this.PointToScreen(e.GetPosition(this));
        int dx = point.X - _moveMouseStart.X, dy = point.Y - _moveMouseStart.Y;
        if (!_moveStarted && Math.Abs(dx) < 4 * RenderScaling && Math.Abs(dy) < 4 * RenderScaling) return true;
        if (!_moveStarted && _rightSnapped)
        {
            _rightSnapped = false; _snapScreen = null;
            Height = Math.Max(MinHeight, _restoreHeight);
        }
        _moveStarted = true;
        Position = new PixelPoint(_moveWindowStart.X + dx, _moveWindowStart.Y + dy);
        bool overHost = DockHost?.PreviewFloatingDrop(point) == true;
        Opacity = overHost ? _restingOpacity * 0.62 : _restingOpacity;
        return true;
    }

    internal bool EndPanelMove(PointerReleasedEventArgs e)
    {
        if (_movePointer != e.Pointer) return false;
        PixelPoint pointer = this.PointToScreen(e.GetPosition(this));
        bool moved = _moveStarted;
        var zone = moved ? DockHost?.FloatingDropAt(pointer) : null;
        CancelPanelMove();
        if (zone.HasValue && DataContext is PanelViewModel panel) HostViewModel?.MovePanel(panel, zone.Value);
        else if (moved && Screens.ScreenFromPoint(pointer) is { } screen) SnapToEdges(screen, pointer);
        return true;
    }

    internal void CancelPanelMove()
    {
        if (_moveStarted)
        {
            Opacity = _restingOpacity;
            DockHost?.ClearDropTarget();
        }
        _movePointer = null;
        _moveStarted = false;
    }

    internal void SnapToEdges(Screen screen, PixelPoint pointer)
    {
        var bounds = new PixelRect(Position, PixelSize.FromSize(new Size(Width, Height), screen.Scaling));
        if (_overview != null && OverviewWindowSnap.NearRight(screen.WorkingArea, bounds, pointer, screen.Scaling))
            SnapRight(screen);
        else
            Position = OverviewWindowSnap.SnapEdges(screen.WorkingArea, bounds, pointer, screen.Scaling);
    }

    internal void SnapRight(Avalonia.Platform.Screen screen)
    {
        if (!_rightSnapped) _restoreHeight = Height;
        var placement = OverviewWindowSnap.Placement(screen.WorkingArea, Width, screen.Scaling);
        _rightSnapped = true; _snapScreen = screen;
        Height = placement.Height; Position = placement.Position;
    }

    internal void ResizePanel(WindowEdge edge, PointerPressedEventArgs e)
    {
        _rightSnapped = false; _snapScreen = null;
        BeginResizeDrag(edge, e);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
        => WindowShortcuts.HandlePreviewKeyDown(e, HostViewModel);
}
