using Ao.App.ViewModels;
using Ao.Core.Navigation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Ao.App.Views;

/// <summary>在 BPM 积分轴上连续分列。每列从下向上读，下一列从左列的终点接续。</summary>
internal readonly record struct FullChartLayout(double Start, double End, double Span, double ColumnWidth,
    int Columns, double PixelsPerUnit, double Fit)
{
    private const double Beat = 60000;
    private const double BeatHeight = 60;
    internal const double Margin = 12;
    internal Size Page => new(Columns * ColumnWidth, Span * PixelsPerUnit);
    internal double From(int column) => Start + column * Span;
    internal double To(int column) => Math.Min(End, From(column + 1));

    internal static FullChartLayout Create(OverviewScene scene, Size bounds)
    {
        double width = OverviewLayout.ContentWidth(scene.HasExtendedLanes);
        double w = Math.Max(1, bounds.Width - 2 * Margin), h = Math.Max(1, bounds.Height - 2 * Margin);
        // 在首尾留出标注空间。断点落在常见的十六分音符间隙，避免把短音符切成两半。
        double start = scene.ScrollAxis.Position(scene.MinTime) - Beat * 0.375;
        double end = scene.ScrollAxis.Position(scene.MaxTime) + Beat * 0.375;
        double beats = (end - start) / Beat;
        double ideal = Math.Sqrt(beats * BeatHeight * w / (width * h));
        int columns = (int)Math.Clamp(Math.Round(ideal), 1, 64);
        double beatsPerColumn = Math.Ceiling(beats / columns);
        columns = (int)Math.Ceiling(beats / beatsPerColumn);
        double span = Math.Min(beatsPerColumn * Beat, end - start);
        // 异常大的 BPM 或超长谱也不分配整谱位图，限制单列逻辑长度。
        double scale = Math.Min(BeatHeight / Beat, 8192 / span);
        double fit = Math.Min(w / (columns * width), h / (span * scale));
        return new(start, end, span, width, columns, scale, fit);
    }
}

/// <summary>只读全谱的局部放大与平移。只接收谱面和皮肤，无法修改 A+ 或导览的时间、流速和视图。</summary>
public sealed class FullChartCanvas : Control
{
    private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.Parse("#25232B"));
    private readonly OverviewRenderer _renderer = new();
    private OverviewSkin? _skin;
    private string? _chartId;
    private IPointer? _pointer;
    private Point _last;
    internal OverviewScene? Scene { get; private set; }
    internal double Zoom { get; private set; } = 1;
    internal Vector Pan { get; private set; }

    internal void SetContent(OverviewScene? scene, OverviewSkin? skin)
    {
        // 轻量播放状态的高频更新不触发重排和绘制。
        if (Scene == scene && _skin == skin) return;
        if (scene != null && scene.Snapshot.ChartId != _chartId)
        {
            _chartId = scene.Snapshot.ChartId;
            Zoom = 1;
            Pan = default;
        }
        Scene = scene;
        _skin = skin;
        if (scene == null) _renderer.Dispose();
        InvalidateVisual();
    }

    private Vector Constrain(Vector pan, FullChartLayout layout)
    {
        var size = layout.Page * (layout.Fit * Zoom);
        double x = Math.Max(0, (size.Width - Bounds.Width) / 2 + FullChartLayout.Margin);
        double y = Math.Max(0, (size.Height - Bounds.Height) / 2 + FullChartLayout.Margin);
        return new(Math.Clamp(pan.X, -x, x), Math.Clamp(pan.Y, -y, y));
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var clip = new Rect(Bounds.Size);
        context.FillRectangle(BackgroundBrush, clip);
        if (Scene == null || Bounds.Width < 30 || Bounds.Height < 30) return;
        var layout = FullChartLayout.Create(Scene, Bounds.Size);
        Pan = Constrain(Pan, layout);
        double scale = layout.Fit * Zoom;
        double dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var center = clip.Center + Pan;
        double left = center.X - layout.Page.Width * scale / 2;
        double bottomPixel = Math.Round((center.Y + layout.Page.Height * scale / 2) * dpi);
        double pixels = layout.PixelsPerUnit * scale * dpi;
        _renderer.BeginFrame(Scene, _skin, layout.PixelsPerUnit, Math.Min(4, dpi * scale));
        for (int i = 0; i < layout.Columns; i++)
        {
            double x = Math.Round((left + i * layout.ColumnWidth * scale) * dpi) / dpi;
            if (x >= clip.Right || x + layout.ColumnWidth * scale <= 0) continue;
            // 按绝对坐标对齐列的两端，避免逐列取整后漏掉或重复绘制一行像素。
            double from = Math.Round(layout.From(i) * pixels), to = Math.Round(layout.To(i) * pixels);
            double topPixel = Math.Max(0, bottomPixel - (to - from));
            double height = Math.Min(clip.Bottom * dpi, bottomPixel) - topPixel;
            if (height <= 0) continue;
            // 只绘制窗口内的分块，放大到局部时也不会渲染整列。
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, topPixel / dpi)))
                _renderer.DrawRange(context, (from + bottomPixel - topPixel) / pixels, height / (scale * dpi));
        }
        _renderer.EndFrame();
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Scene == null || e.Delta.Y == 0) return;
        var layout = FullChartLayout.Create(Scene, Bounds.Size);
        double previous = Zoom;
        Zoom = Math.Clamp(previous * Math.Pow(1.25, e.Delta.Y), 1, Math.Max(2, 3 / layout.Fit));
        double ratio = Zoom / previous;
        var mouse = e.GetPosition(this) - new Rect(Bounds.Size).Center;
        Pan = Zoom == 1 ? default : Constrain(Pan * ratio + mouse * (1 - ratio), layout);
        InvalidateVisual();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Scene == null || _pointer != null ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonPressed) return;
        _last = e.GetPosition(this);
        _pointer = e.Pointer;
        _pointer.Capture(this);
        e.Handled = true;
    }

    private void DragTo(Point point)
    {
        if (Scene != null) Pan = Constrain(Pan + (point - _last), FullChartLayout.Create(Scene, Bounds.Size));
        _last = point;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer) return;
        DragTo(e.GetPosition(this));
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Middle) return;
        DragTo(e.GetPosition(this));
        e.Pointer.Capture(null);
        _pointer = null;
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _pointer = null;
        base.OnPointerCaptureLost(e);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _pointer?.Capture(null);
        _renderer.Dispose();
        base.OnDetachedFromVisualTree(e);
    }
}
