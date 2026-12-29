using Ao.App.Shortcuts;
using Ao.App.ViewModels;
using Ao.Core.Navigation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Ao.App.Views;

/// <summary>谱面导览的卷轴、可视范围滑块和鼠标操作。</summary>
public sealed partial class OverviewCanvas : Control
{
    internal ContextMenu RangeMenu { get; } = new();
    /// <summary>在已有的时间尺或段落选区上提供试听操作。</summary>
    public OverviewCanvas()
    {
        ContextRequested += (_, e) =>
        {
            if (_dragPointer != null || Model is not { TimeRange: { } range, State: { } state } model ||
                model.Scene?.Snapshot.ChartId != state.ChartId) return;
            var item = new MenuItem { Header = Loc.Format("Window.SetPreviewRangeS", (range.To - (double)range.From) / 1000) };
            item.Click += (_, _) => _ = model.RequestPreviewAsync(state.ChartId, range);
            RangeMenu.Items.Clear();
            RangeMenu.Items.Add(item);
            RangeMenu.Open(this);
            e.Handled = true;
        };
    }

    private readonly OverviewRenderer _renderer = new();
    private double _dragY, _dragOffset;
    private bool _sliderNeedsSeek;
    private bool _dragSlider, _dragView;
    private NavigationInput _dragInput;
    private IPointer? _dragPointer;
    /// <summary>当前导航的同步与浏览状态。</summary>
    public OverviewViewModel? Model { get; set; }
    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        RenderFrame(context, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, false, true);
    }
    private void RenderFrame(DrawingContext context, double dpiScale, bool continuous, bool drawViewport)
    {
        Model?.SetHeight(Bounds.Height);
        OverviewScene? scene = Model?.Scene;
        if (scene == null || Bounds.Width < 5 || Bounds.Height < 30) return;
        double width = Model!.ContentWidth;
        context.FillRectangle(new SolidColorBrush(Color.Parse("#25232B")), new Rect(0, 0, width, Bounds.Height));
        _renderer.BeginFrame(scene, Model.Skin, Model.PixelsPerUnit, dpiScale);
        _renderer.DrawRange(context, Model.WindowTo(), Bounds.Height, continuous);
        _renderer.EndFrame();
        if (drawViewport)
        {
            using var clip = context.PushClip(new Rect(Bounds.Size));
            context.DrawRectangle(new SolidColorBrush(Color.Parse("#224FC3F7")),
                new Pen(new SolidColorBrush(Color.Parse("#B083D7FF")), 1), ViewportRect());
            DrawRuler(context, Model, scene);
        }
    }

    /// <summary>在明确的输出DPI下取得画布快照；连续绘制用于检验分块边界的一致性。</summary>
    internal RenderTargetBitmap RenderSnapshot(double dpi, bool continuous = false)
    {
        var surface = new OverviewRenderer.TileSurface { Paint = context => RenderFrame(context, dpi, continuous, false) };
        surface.Measure(Bounds.Size); surface.Arrange(new Rect(Bounds.Size));
        var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(Bounds.Width * dpi),
            (int)Math.Ceiling(Bounds.Height * dpi)), new Vector(96 * dpi, 96 * dpi));
        try { bitmap.Render(surface); return bitmap; }
        catch { bitmap.Dispose(); throw; }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ResetRangeShift();
        _dragPointer?.Capture(null); _dragPointer = null; Model?.EndDrag(); Model?.EndViewDrag();
        _renderer.Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>当前可拖动高亮的屏幕区域。</summary>
    public Rect ViewportRect()
    {
        if (Model?.Scene == null) return default;
        double right = OverviewLayout.PixelX(Model.Scene.MaxX, Model.Scene.HasExtendedLanes);
        return new Rect(OverviewLayout.Left, Model.AnchorBottom - Model.ViewportHeight,
            right - OverviewLayout.Left, Model.ViewportHeight);
    }

    private void SeekDraggedPointer(double y)
    {
        if (Model?.Scene == null) return;
        double point = Model.WindowTo() - (Math.Clamp(y, 0, Bounds.Height) + _dragOffset) / Model.PixelsPerUnit;
        Model.QueueSeek(Model.Scene.ScrollAxis.Timing(point));
    }
    /// <summary>滑块和选区拖到边缘时滚动视图，框选过程不定位 A+。</summary>
    public void AdvanceDrag(double seconds)
    {
        if (_dragPointer == null || Model == null) return;
        if (_rangeDrag != null && !RangeStillValid()) { CancelRangeDrag(); return; }
        if (!_dragSlider && _rangeDrag?.Moved != true) return;
        double edge = 24;
        double speed = _dragY < edge ? Math.Clamp((edge - _dragY) / edge, 0, 2)
            : _dragY > Bounds.Height - edge ? -Math.Clamp((_dragY - Bounds.Height + edge) / edge, 0, 2) : 0;
        if (speed == 0) return;
        if (_rangeDrag != null)
        {
            Model.SetScrollValue(Model.ScrollValue - speed * Model.AxisSpan * seconds * 0.6);
            UpdateRange(_dragY);
            return;
        }
        Model.Pan(speed * Model.AxisSpan * seconds * 0.6);
        _sliderNeedsSeek = true; SeekDraggedPointer(_dragY); InvalidateVisual();
    }
    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Model?.Scene == null || _dragPointer != null) return;
        ResetRangeShift();
        var input = ShortcutGestureHelper.NavigationButton(e.GetCurrentPoint(this).Properties.PointerUpdateKind);
        if (input == NavigationInput.None || !ShortcutGestureHelper.TryNavigationModifiers(e.KeyModifiers, out var modifiers)) return;
        Point p = e.GetPosition(this);
        bool ruler = p.X < OverviewLayout.Left;
        bool called = !ruler && e.ClickCount == 2 && Model.MatchesNavigation(NavigationShortcutCatalog.SummonSlider, input, modifiers);
        bool grabbed = ViewportRect().Contains(p);
        _dragView = !called && Model.MatchesNavigation(NavigationShortcutCatalog.PanView, input, modifiers);
        _dragSlider = called || !_dragView && grabbed && Model.MatchesNavigation(NavigationShortcutCatalog.DragSlider, input, modifiers);
        bool track = !ruler && !grabbed && Model.MatchesNavigation(NavigationShortcutCatalog.DragTrack, input, modifiers);
        if (!_dragView && !_dragSlider && !track && !BeginRange(p, input, modifiers)) return;
        Focus();
        _dragY = p.Y; _dragPointer = e.Pointer; _dragInput = input;
        _dragOffset = !called && grabbed ? Model.AnchorBottom - p.Y : 0;
        _sliderNeedsSeek = called;
        if (_dragSlider) { Model.BeginDrag(); if (called) SeekDraggedPointer(p.Y); }
        else if (_dragView) Model.BeginViewDrag();
        e.Pointer.Capture(this); e.Handled = true;
        InvalidateVisual();
    }
    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UpdateRulerHover(e.GetPosition(this), e.KeyModifiers);
        if (_dragPointer != e.Pointer || Model == null) return;
        double y = e.GetPosition(this).Y;
        if (_rangeDrag != null) UpdateRange(y);
        else if (_dragSlider)
        {
            if (Math.Abs(y - _dragY) > 0.001) { _sliderNeedsSeek = true; SeekDraggedPointer(y); }
        }
        else if (_dragView) Model.PanViewByPixels(y - _dragY);
        else if (Math.Abs(y - _dragY) > 0.001) Model.ScrollByPixels(y - _dragY);
        _dragY = y; InvalidateVisual(); e.Handled = true;
    }
    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragPointer != e.Pointer || Model == null) return;
        var released = ShortcutGestureHelper.NavigationButton(e.GetCurrentPoint(this).Properties.PointerUpdateKind);
        if (released != _dragInput) return;
        double y = e.GetPosition(this).Y;
        if (_rangeDrag != null)
        {
            UpdateRulerHover(e.GetPosition(this), e.KeyModifiers);
            FinishRange(y, e.KeyModifiers);
        }
        else if (_dragSlider) { if (_sliderNeedsSeek || Math.Abs(y - _dragY) > 0.001) SeekDraggedPointer(y); Model.EndDrag(); }
        else if (_dragView) { Model.PanViewByPixels(y - _dragY); Model.EndViewDrag(); }
        else if (Math.Abs(y - _dragY) > 0.001) Model.ScrollByPixels(y - _dragY);
        _dragPointer = null; e.Pointer.Capture(null); e.Handled = true; InvalidateVisual();
    }
    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_rangeDrag != null) ResetRangeShift();
        _rangeDrag = null; _dragPointer = null; Model?.EndDrag(); Model?.EndViewDrag();
        InvalidateVisual();
    }
    /// <summary>统一处理整个导航区域的滚轮输入，包括右侧滚动条上方。</summary>
    public void HandleNavigationWheel(PointerWheelEventArgs e)
    {
        if (Model?.Scene == null || e.Delta.Y == 0) return;
        if (_rangeDrag != null) { e.Handled = true; return; }
        Focus();
        double factor = Math.Pow(1.25, -e.Delta.Y);
        if (!ShortcutGestureHelper.TryNavigationModifiers(e.KeyModifiers, out var modifiers)) return;
        if (Model.MatchesNavigation(NavigationShortcutCatalog.ChangeVelocity, NavigationInput.Wheel, modifiers)) Model.Zoom(factor);
        else if (Model.MatchesNavigation(NavigationShortcutCatalog.ScrollTime, NavigationInput.Wheel, modifiers)) Model.ScrollByPixels(e.Delta.Y * Bounds.Height / 12);
        else if (Model.MatchesNavigation(NavigationShortcutCatalog.ZoomView, NavigationInput.Wheel, modifiers)) Model.ZoomView(factor, e.GetPosition(this).Y);
        InvalidateVisual(); e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!e.Handled) HandleNavigationWheel(e);
    }
}
