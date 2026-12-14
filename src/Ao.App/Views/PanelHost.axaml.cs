using Ao.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Ao.App.Views;

/// <summary>面板外框：标题栏按钮 + 内容；拖动标题栏可换停靠区或移动浮动窗口。</summary>
public partial class PanelHost : UserControl
{
    private PanelViewModel? _dragPanel;
    private Point _dragStart;
    private bool _dragging;

    /// <summary>创建面板外框。</summary>
    public PanelHost()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            var panel = DataContext as PanelViewModel;
            string? key = panel?.Id switch
            {
                "project" => "ProjectIcon",
                "selection" => "SelectionIcon",
                "edit" => "SlidersIcon",
                "log" => "LogIcon",
                "overview" => "OverviewIcon",
                _ => null
            };
            HeaderIcon.Data = key == null ? null : this.FindResource(key) as Geometry;
        };
        HeaderBar.PointerPressed += OnHeaderPointerPressed;
        HeaderBar.PointerMoved += OnHeaderPointerMoved;
        HeaderBar.PointerReleased += OnHeaderPointerReleased;
        HeaderBar.PointerCaptureLost += (_, _) =>
        {
            this.FindAncestorOfType<FloatingPanelWindow>()?.CancelPanelMove();
            this.FindAncestorOfType<MainWindow>()?.ClearDropTarget();
            _dragPanel = null;
            _dragging = false;
        };
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;

        // 标题栏上的按钮不参与拖动
        if (e.Source is Control source &&
            (source is Button || source is ToggleButton || source.FindAncestorOfType<Button>() != null))
        {
            return;
        }

        if (DataContext is not PanelViewModel panel) return;
        if (e.ClickCount == 2)
        {
            panel.ToggleFloatCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // 浮动窗口：拖动标题栏移动窗口
        if (this.FindAncestorOfType<FloatingPanelWindow>() is { } floating)
        {
            floating.BeginPanelMove(e);
            e.Pointer.Capture(HeaderBar);
            e.Handled = true;
            return;
        }

        _dragPanel = panel;
        _dragStart = e.GetPosition(this);
        _dragging = false;
        e.Pointer.Capture(HeaderBar);
    }

    private void OnHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (this.FindAncestorOfType<FloatingPanelWindow>()?.ContinuePanelMove(e) == true) { e.Handled = true; return; }
        if (_dragPanel == null) return;

        Point position = e.GetPosition(this);
        if (!_dragging)
        {
            if (Math.Abs(position.X - _dragStart.X) < 4 && Math.Abs(position.Y - _dragStart.Y) < 4) return;
            _dragging = true;
        }

        if (this.FindAncestorOfType<MainWindow>() is { } main)
        {
            main.UpdateDropTarget(e.GetPosition(main), _dragPanel);
        }
    }

    private void OnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (this.FindAncestorOfType<FloatingPanelWindow>()?.EndPanelMove(e) == true)
        { e.Pointer.Capture(null); e.Handled = true; return; }
        if (_dragPanel == null) return;

        if (this.FindAncestorOfType<MainWindow>() is { } main)
        {
            if (_dragging) main.CommitDrop(_dragPanel, e.GetPosition(main));
            main.ClearDropTarget();
        }

        e.Pointer.Capture(null);
        _dragPanel = null;
        _dragging = false;
    }

    private void OnResizeGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (this.FindAncestorOfType<FloatingPanelWindow>() is not { } floating) return;
        if (sender is not Control control) return;

        WindowEdge edge = control.Name switch
        {
            "ResizeNorth" => WindowEdge.North,
            "ResizeSouth" => WindowEdge.South,
            "ResizeWest" => WindowEdge.West,
            "ResizeEast" => WindowEdge.East,
            "ResizeNorthWest" => WindowEdge.NorthWest,
            "ResizeNorthEast" => WindowEdge.NorthEast,
            "ResizeSouthWest" => WindowEdge.SouthWest,
            "ResizeSouthEast" => WindowEdge.SouthEast,
            _ => WindowEdge.SouthEast
        };
        floating.ResizePanel(edge, e);
        e.Handled = true;
    }
}
